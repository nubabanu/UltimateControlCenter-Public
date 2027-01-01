using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UltimateControlCenter.Services;

// A bounded sample of ordinary, pageable process memory. No locked pages, drivers,
// firmware access, background schedule, or claim that all DIMMs have been tested.
internal static class MemorySpotCheck
{
    internal sealed record Request(int MiB, int Passes, bool Confirmed);
    internal sealed record Report(bool Ok, string State, DateTime CheckedUtc, int MiB, int Passes,
        int Completed, long VerifiedBytes, long ElapsedMs, int? FailedPass=null, long? OffsetBytes=null);

    private const int Block = 1024*1024;
    private static int _running;
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size, Load;
        public ulong Physical, Available, Commit, AvailableCommit, Virtual, AvailableVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private static ulong? AvailableBytes()
    {
        var status=new MemoryStatus { Size=(uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? Math.Min(status.Available,status.AvailableCommit) : null;
    }

    internal static string? BlockReason(Request request, ulong? available)
    {
        if(!request.Confirmed || request.MiB is not (64 or 256 or 512 or 1024) ||
            request.Passes is not (2 or 4 or 6))return "invalid";
        if(!available.HasValue)return "unavailable";
        // Keep two GiB available plus the worker buffer. Windows may still page memory.
        if(available.Value < (ulong)(request.MiB+2048+2)*Block)return "low-memory";
        return null;
    }

    internal static int Pattern(int pass,int address) => pass switch
    {
        0 => 0,
        1 => -1,
        2 => address,
        3 => ~address,
        4 => 0x55555555,
        5 => ~0x55555555,
        _ => throw new ArgumentOutOfRangeException(nameof(pass))
    };

    internal static int FirstMismatch(ReadOnlySpan<int> data,int pass,int first)
    {
        for(int i=0;i<data.Length;i++)
            if(data[i]!=Pattern(pass,first+i))return i;
        return -1;
    }

    private static Report NoResult(Request request,string state) =>
        new(false,state,DateTime.UtcNow,request.MiB,request.Passes,0,0,0);

    internal static Task<Report> StartAsync(Request request,CancellationToken cancel)
    {
        if(Interlocked.CompareExchange(ref _running,1,0)!=0)return Task.FromResult(NoResult(request,"busy"));
        try
        {
            var pending=new TaskCompletionSource<Report>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker=new Thread(() =>
            {
                Report result;
                try { result=Measure(request,cancel); }
                catch(OutOfMemoryException) { result=NoResult(request,"low-memory"); }
                catch(Exception) { result=NoResult(request,"unavailable"); }
                finally { Volatile.Write(ref _running,0); }
                pending.TrySetResult(result);
            }) {IsBackground=true, Priority=ThreadPriority.Lowest, Name="UCC memory sample"};
            worker.Start();
            return pending.Task;
        }
        catch
        {
            Volatile.Write(ref _running,0);
            throw;
        }
    }

    private static Report Measure(Request request,CancellationToken cancel)
    {
        if(cancel.IsCancellationRequested)return NoResult(request,"cancelled");
        if(BlockReason(request,AvailableBytes()) is string reason)return NoResult(request,reason);
        var clock=Stopwatch.StartNew();
        long verified=0;
        int completed=0;
        Report Finish(string state,int? pass=null,long? offset=null)=>
            new(state=="sample-clear",state,DateTime.UtcNow,request.MiB,request.Passes,completed,
                verified,clock.ElapsedMilliseconds,pass,offset);
        int[] buffer=new int[Block/sizeof(int)];
        IntPtr memory=Marshal.AllocHGlobal(checked(request.MiB*Block));
        try
        {
            for(int pass=0;pass<request.Passes;pass++)
            {
                // Touch the entire range before reading it back. A rolling per-block
                // write/read could hide an addressing problem elsewhere in the sample.
                for(int phase=0;phase<2;phase++)
                {
                    for(int block=0;block<request.MiB;block++)
                    {
                        if(cancel.IsCancellationRequested)return Finish("cancelled");
                        if(clock.ElapsedMilliseconds>30000)return Finish("timeout");
                        if((block&63)==0)
                        {
                            var free=AvailableBytes();
                            if(!free.HasValue)return Finish("unavailable");
                            if(free.Value<2048UL*Block)return Finish("low-memory");
                        }
                        int first=block*buffer.Length;
                        IntPtr location=IntPtr.Add(memory,block*Block);
                        if(phase==0)
                        {
                            for(int i=0;i<buffer.Length;i++)buffer[i]=Pattern(pass,first+i);
                            Marshal.Copy(buffer,0,location,buffer.Length);
                        }
                        else
                        {
                            Marshal.Copy(location,buffer,0,buffer.Length);
                            int bad=FirstMismatch(buffer,pass,first);
                            if(bad>=0)
                            {
                                verified+=bad*sizeof(int);
                                return Finish("mismatch",pass+1,(long)block*Block+bad*sizeof(int));
                            }
                            verified+=Block;
                        }
                    }
                }
                completed++;
            }
            return Finish("sample-clear");
        }
        finally { Marshal.FreeHGlobal(memory); }
    }
}
