using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace UltimateControlCenter.Services;

// Each read uses one process table. No per-PID handles, command lines or paths.
// The working set includes shared pages and must never be summed as unique RAM.
internal static class LiveProcessAccounting
{
    internal sealed record Row(int Pid,string Name,DateTime? StartedUtc,long? PrivateResidentBytes,
        long? WorkingSetBytes,long? PrivateCommitBytes,double? CpuPct);
    internal sealed record Snapshot
    {
        public bool Ok=>Processes.Length>0;
        public string Message {get;init;}="";
        public DateTimeOffset CheckedUtc {get;init;}
        public int LogicalCores {get;init;}
        public double? SampleMs {get;init;}
        public double? CpuPct {get;init;}
        public long? TotalBytes {get;init;}
        public long? AvailableBytes {get;init;}
        public long? InUseBytes=>TotalBytes>=AvailableBytes?TotalBytes-AvailableBytes:null;
        public long? CommitBytes {get;init;}
        public long? CommitLimitBytes {get;init;}
        public long? CacheBytes {get;init;}
        public long? PagedPoolBytes {get;init;}
        public long? NonPagedPoolBytes {get;init;}
        public long? StandbyBytes {get;init;}
        public long? ModifiedBytes {get;init;}
        public long? FreeBytes {get;init;}
        public Row[] Processes {get;init;}=[];
    }

    internal readonly record struct Times(long Idle,long Kernel,long User);
    internal sealed record Reading(int Pid,string Name,DateTime? StartedUtc,long? PrivateResidentBytes,
        long? WorkingSetBytes,long? PrivateCommitBytes,long? CpuTicks);
    private sealed record Sample(long At,Times? System,Dictionary<int,Reading> Processes,Snapshot Result);
    private static readonly Lock Gate=new();
    private static Sample? _sample;
    private static int _capacity=1024*1024;
    private const int MaxTable=64*1024*1024;

    internal static Snapshot Read()
    {
        lock(Gate)
        {
            var old=_sample;
            if(old!=null && Stopwatch.GetElapsedTime(old.At).TotalMilliseconds<500)return old.Result;
            var summary=Memory();
            int cores=Environment.ProcessorCount;
            Times? times=null;
            try
            {
                uint active=GetActiveProcessorCount(ushort.MaxValue);
                if(active is >0 and <=int.MaxValue)cores=(int)active;
                // GetSystemTimes is scoped to the calling processor group on very large hosts.
                if(cores<=64 && GetSystemTimes(out long idle,out long kernel,out long user))
                    times=new(idle,kernel,user);
            }
            catch(Exception e) when(Unavailable(e)){}
            long now=Stopwatch.GetTimestamp();
            Dictionary<int,Reading> processes;
            try{processes=Capture();}
            catch(Exception e) when(Unavailable(e)){processes=[];}
            TimeSpan elapsed=old!=null?Stopwatch.GetElapsedTime(old.At,now):TimeSpan.Zero;
            if(old!=null && (elapsed.TotalSeconds>10 || old.Result.LogicalCores!=cores || !old.Result.Ok))old=null;
            var rows=processes.Values.Select(p=>Describe(p,old?.Processes.GetValueOrDefault(p.Pid),elapsed,cores)).ToArray();
            var result=summary with
            {
                CheckedUtc=DateTimeOffset.UtcNow,LogicalCores=cores,Processes=rows,
                SampleMs=old==null?null:Math.Round(elapsed.TotalMilliseconds,1),
                CpuPct=BusyPercent(old?.System,times),
                Message=rows.Length==0?"Windows process counters are unavailable.":
                    summary.TotalBytes==null?"Windows physical memory totals are unavailable.":""
            };
            _sample=new(now,times,processes,result);
            return result;
        }
    }

    internal static Row Describe(Reading current,Reading? old,TimeSpan elapsed,int cores)
    {
        double? cpu=null;
        if(old!=null && old.Pid==current.Pid && current.StartedUtc!=null && current.StartedUtc==old.StartedUtc &&
            current.CpuTicks is long end && old.CpuTicks is long start && start>=0 && end>=start &&
            elapsed.TotalSeconds is >0 and <=10 && cores>0)
            cpu=Math.Round(Math.Clamp((end-start)*100d/elapsed.Ticks/cores,0,100),2);
        string name=Path.GetFileName(current.Name);
        if(string.IsNullOrWhiteSpace(name))name=current.Pid==4?"System":$"PID {current.Pid}";
        return new(current.Pid,name,current.StartedUtc,current.PrivateResidentBytes,current.WorkingSetBytes,
            current.PrivateCommitBytes,cpu);
    }

    internal static double? BusyPercent(Times? before,Times? after)
    {
        if(before is not {} a || after is not {} b || a.Idle<0 || a.Kernel<0 || a.User<0 ||
            b.Idle<a.Idle || b.Kernel<a.Kernel || b.User<a.User)return null;
        // Windows kernel time already includes idle time.
        double total=(double)(b.Kernel-a.Kernel)+(b.User-a.User);
        long idle=b.Idle-a.Idle;
        return total>0 && idle<=total?Math.Round(100*(total-idle)/total,2):null;
    }

    private static bool Unavailable(Exception e)=>e is DllNotFoundException or EntryPointNotFoundException or
        BadImageFormatException or PlatformNotSupportedException or OverflowException or InvalidDataException or
        ArgumentException or UnauthorizedAccessException;
    internal static long? Bytes(ulong pages,ulong pageSize)=>pageSize>0 && pages<=long.MaxValue/pageSize
        ?(long)(pages*pageSize):null;

    private static Snapshot Memory()
    {
        var result=new Snapshot();
        try
        {
            if(!GetPerformanceInfo(out var info,(uint)Marshal.SizeOf<PerformanceInfo>()) || info.PageSize==0)
                return result;
            long? B(ulong pages)=>Bytes(pages,info.PageSize);
            result=result with
            {
                TotalBytes=B(info.PhysicalTotal),AvailableBytes=B(info.PhysicalAvailable),
                CommitBytes=B(info.CommitTotal),CommitLimitBytes=B(info.CommitLimit),
                CacheBytes=B(info.SystemCache),PagedPoolBytes=B(info.KernelPaged),NonPagedPoolBytes=B(info.KernelNonpaged)
            };
            // Optional Windows memory lists. Standby is part of both cache and available.
            int size=22*IntPtr.Size;
            var buffer=Marshal.AllocHGlobal(size);
            try
            {
                if(NtQuerySystemInformation(80,buffer,size,out int used)!=0 || used<13*IntPtr.Size)return result;
                ulong Pages(int i)=>checked((ulong)Marshal.ReadIntPtr(buffer,i*IntPtr.Size).ToInt64());
                ulong free=checked(Pages(0)+Pages(1)),modified=Pages(2),standby=0;
                for(int i=5;i<13;i++)standby=checked(standby+Pages(i));
                if(checked(free+modified+standby)<=info.PhysicalTotal)
                    result=result with {StandbyBytes=B(standby),FreeBytes=B(free),ModifiedBytes=B(modified)};
            }
            finally{Marshal.FreeHGlobal(buffer);}
        }
        catch(Exception e) when(Unavailable(e)){}
        return result;
    }

    private static Dictionary<int,Reading> Capture()
    {
        // SystemProcessInformation is variable length and may grow between calls.
        const int InfoLengthMismatch=unchecked((int)0xc0000004),BufferTooSmall=unchecked((int)0xc0000023);
        for(int attempt=0;attempt<5;attempt++)
        {
            int capacity=_capacity;
            var buffer=Marshal.AllocHGlobal(capacity);
            try
            {
                int status=NtQuerySystemInformation(5,buffer,capacity,out int used);
                if(status==0 && used>0 && used<=capacity)return Decode(buffer,used);
                if(status is not (InfoLengthMismatch or BufferTooSmall) || capacity>=MaxTable || used>MaxTable)break;
                _capacity=Math.Min(MaxTable,Math.Max(capacity*2,used+65536));
            }
            finally{Marshal.FreeHGlobal(buffer);}
        }
        return [];
    }

    private static Dictionary<int,Reading> Decode(IntPtr buffer,int size)
    {
        int header=Marshal.SizeOf<ProcessInfo>();
        var readings=new Dictionary<int,Reading>();
        int offset=0;
        while(true)
        {
            if(size-offset<header)throw new InvalidDataException();
            var entry=Marshal.PtrToStructure<ProcessInfo>(buffer+offset);
            int length=entry.Next==0?size-offset:entry.Next;
            if(length<header || length>size-offset)throw new InvalidDataException();
            // PID zero represents unused CPU time, not an application.
            if(entry.Pid!=0)
            {
                int pid=checked((int)entry.Pid);
                string image="";
                int bytes=entry.NameLength;
                long location=entry.Name.ToInt64()-buffer.ToInt64();
                if(bytes>0 && bytes%2==0 && bytes<=entry.MaxNameLength &&
                    location>=offset+header && location<=offset+length-bytes)
                    image=Marshal.PtrToStringUni(entry.Name,bytes/2)??"";
                DateTime? started=entry.Born is >0 and <=2650467743999999999L
                    ? DateTime.FromFileTimeUtc(entry.Born):null;
                long? ticks=entry.User>=0 && entry.Kernel>=0 && entry.User<=long.MaxValue-entry.Kernel
                    ?entry.User+entry.Kernel:null;
                long? working=Bytes(entry.WorkingSet,1);
                long? resident=entry.PrivateResident>=0 && entry.PrivateResident<=working?entry.PrivateResident:null;
                readings.Add(pid,new(pid,image,started,resident,working,Bytes(entry.PrivateCommit,1),ticks));
            }
            if(entry.Next==0)return readings;
            offset+=length;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInfo
    {
        public uint Size;
        public nuint CommitTotal,CommitLimit,CommitPeak,PhysicalTotal,PhysicalAvailable,SystemCache,
            KernelTotal,KernelPaged,KernelNonpaged,PageSize;
        public uint Handles,Processes,Threads;
    }

    // Windows SYSTEM_PROCESS_INFORMATION prefix through PrivatePageCount.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public int Next,Threads;
        public long PrivateResident;
        public uint Faults,PeakThreads;
        public ulong Cycles;
        public long Born,User,Kernel;
        public ushort NameLength,MaxNameLength;
        public IntPtr Name;
        public int Priority;
        public nint Pid,ParentPid;
        public uint Handles,SessionId;
        public nuint Key,PeakVirtual,Virtual;
        public uint PageFaults;
        public nuint PeakWorkingSet,WorkingSet,PeakPaged,Paged,PeakNonpaged,Nonpaged,PageFile,PeakPageFile,PrivateCommit;
    }

    [DllImport("ntdll.dll",ExactSpelling=true)]
    private static extern int NtQuerySystemInformation(int kind,IntPtr buffer,int size,out int used);
    [DllImport("psapi.dll",ExactSpelling=true)]
    private static extern bool GetPerformanceInfo(out PerformanceInfo info,uint size);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern uint GetActiveProcessorCount(ushort group);
}
