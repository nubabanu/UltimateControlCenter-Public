using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;
using Accounting=UltimateControlCenter.Services.LiveProcessAccounting;

namespace UltimateControlCenter.Tests;

public sealed class LiveProcessAccountingTests
{
    private static readonly DateTime Start=new(2026,1,1,12,0,0,DateTimeKind.Utc);
    private static readonly Accounting.Reading Before=new(111,"sample.exe",Start,10,20,30,100);

    [Fact]
    public void OneBusyCoreIsOneEighthOfAnEightCoreComputer()
    {
        var after=Before with {CpuTicks=Before.CpuTicks+TimeSpan.TicksPerSecond};
        Assert.Equal(12.5,Accounting.Describe(after,Before,TimeSpan.FromSeconds(1),8).CpuPct);
        Assert.Equal(6.25,Accounting.Describe(after,Before,TimeSpan.FromSeconds(2),8).CpuPct);
        Assert.Equal(0d,Accounting.Describe(Before,Before,TimeSpan.FromSeconds(1),8).CpuPct);
        Assert.Equal(100d,Accounting.Describe(after,Before,TimeSpan.FromMilliseconds(999),1).CpuPct);
    }

    [Fact]
    public void RecycledPidMissingSamplesOrLongPausesCannotInheritCpuUsage()
    {
        var second=TimeSpan.FromSeconds(1);
        foreach(var prior in new Accounting.Reading?[]{null,Before with {StartedUtc=Start.AddDays(-1)},
            Before with {Pid=112},Before with {CpuTicks=null},Before with {CpuTicks=101},Before with {CpuTicks=-1}})
            Assert.Null(Accounting.Describe(Before,prior,second,12).CpuPct);
        foreach(var current in new[]{Before with {StartedUtc=null},Before with {CpuTicks=null}})
            Assert.Null(Accounting.Describe(current,Before,second,12).CpuPct);
        Assert.Null(Accounting.Describe(Before,Before,second,0).CpuPct);
        Assert.Null(Accounting.Describe(Before,Before,TimeSpan.Zero,12).CpuPct);
        Assert.Null(Accounting.Describe(Before,Before,TimeSpan.FromSeconds(11),12).CpuPct);
    }

    [Fact]
    public void BusyCpuExcludesIdleWhichKernelAlreadyIncludes()
    {
        var old=new Accounting.Times(100,300,200);
        Assert.Equal(25d,Accounting.BusyPercent(old,new(175,380,220)));
        Assert.Equal(100d,Accounting.BusyPercent(old,new(100,300,220)));
        Assert.Equal(0d,Accounting.BusyPercent(old,new(180,380,200)));
        Assert.Null(Accounting.BusyPercent(null,old));
        Assert.Null(Accounting.BusyPercent(old,null));
        Assert.Null(Accounting.BusyPercent(old,old));
        Assert.Null(Accounting.BusyPercent(old,new(90,380,220)));
        Assert.Null(Accounting.BusyPercent(old,new(200,301,201)));
    }

    [Fact]
    public void OnlyTheExecutableNameIsShownAndMemoryCountersStaySeparate()
    {
        var entry=Before with {Name="folder/subfolder/sample.exe"};
        var row=Accounting.Describe(entry,null,TimeSpan.Zero,12);
        Assert.Equal("sample.exe",row.Name);
        Assert.Equal(10L,row.PrivateResidentBytes);
        Assert.Equal(20L,row.WorkingSetBytes);
        Assert.Equal(30L,row.PrivateCommitBytes);
        Assert.Equal(Start,row.StartedUtc);
        Assert.DoesNotContain("folder",JsonSerializer.Serialize(row,UccJson.Web));
        var invalid=Accounting.Describe(Before with {Name="",PrivateResidentBytes=null},null,TimeSpan.Zero,12);
        Assert.Equal("PID 111",invalid.Name);
        Assert.Null(invalid.PrivateResidentBytes);
    }

    [Fact]
    public void PhysicalUseComesFromAvailabilityWithoutAddingOverlappingCacheAndPools()
    {
        var snapshot=new Accounting.Snapshot
        {
            TotalBytes=100,AvailableBytes=30,CacheBytes=38,StandbyBytes=24,FreeBytes=6,
            CommitBytes=145,CommitLimitBytes=200,PagedPoolBytes=13,NonPagedPoolBytes=9
        };
        Assert.Equal(70L,snapshot.InUseBytes);
        Assert.Null((snapshot with {AvailableBytes=null}).InUseBytes);
        Assert.Null((snapshot with {TotalBytes=null}).InUseBytes);
        Assert.Null((snapshot with {AvailableBytes=101}).InUseBytes);
        Assert.Equal(8192L,Accounting.Bytes(2,4096));
        Assert.Null(Accounting.Bytes(100,0));
        Assert.Null(Accounting.Bytes(ulong.MaxValue,4096));
    }
}
