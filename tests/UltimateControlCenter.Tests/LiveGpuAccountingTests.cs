using UltimateControlCenter.Services;
using Xunit;
using static UltimateControlCenter.Services.LiveGpuAccounting;
using static UltimateControlCenter.Services.LiveGpuAccounting.Metric;

namespace UltimateControlCenter.Tests;

public sealed class LiveGpuAccountingTests
{
    private const string Card = "luid_0x00000000_0x0000abcd_phys_0";
    private const string Other = "luid_0x00000000_0x0000abcd_phys_1";
    private const string Integrated = "luid_0x00000000_0x00001234_phys_0";
    private const double MiB = 1024d * 1024;
    private static readonly DateTime Now = new(2026, 12, 31, 12, 30, 0, DateTimeKind.Utc);
    [Fact]
    public void MissingPrimaryCountersNeverBorrowIntegratedMemory()
    {
        Assert.Null(NativeGpuTelemetryReader.AdapterBytes([(Integrated,700)],Card[..26]));
        Assert.Null(NativeGpuTelemetryReader.AdapterBytes([(Integrated,700),(Card,20)],""));
        Assert.Null(NativeGpuTelemetryReader.AdapterBytes([(Other,700),(Card,20)],Card[..26]));
        Assert.Null(NativeGpuTelemetryReader.AdapterBytes([(Card,-1)],Card[..26]));
        Assert.Equal(0L,NativeGpuTelemetryReader.AdapterBytes([(Integrated,700),(Card,0)],Card[..26]));
        Assert.Equal(42L,NativeGpuTelemetryReader.AdapterBytes([(Integrated,700),(Card,42)],Card[..26].ToUpperInvariant()));
        Assert.Equal(7L,NativeGpuTelemetryReader.AdapterBytes([(Integrated,7)],""));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PanelShowsFreshNativeEdgeWithoutGivingRegistryHotspotFreshness(bool amd)
    {
        var s=new OverlayLiveSnapshot
        {
            NativeReadTick=100,SampledAtTick=0,GpuHotSpot=119,
            NativeReading=new NativeGpuSnapshot {AdlConnected=amd,NvmlConnected=!amd,GpuEdgeTemp=100,GpuPowerW=182}
        };
        var reading=Assert.IsType<NativeGpuSnapshot>(s.PanelReading(3100));
        Assert.Equal(100,reading.GpuEdgeTemp);
        Assert.Equal(182,reading.GpuPowerW);
        Assert.Null(reading.GpuHotSpotTemp);
        Assert.Null(s.PanelReading(3101));
        Assert.Null(s.PanelReading(99));
        Assert.Equal(0,GameMetricsOverlayService.FreshGpuTick(100,150,reading.GpuEdgeTemp,reading.GpuHotSpotTemp,true));
        s.NativeReading=new NativeGpuSnapshot();
        Assert.Null(s.PanelReading(130));
    }

    [Fact]
    public void AdapterNamesFollowLuidRatherThanEnrollmentOrder()
    {
        LiveGpuAdapter card=new(Card,200,30,0,""), igpu=new(Integrated,20,1,1,""), second=new(Other,5,0,1,"");
        (string Name,long DedicatedVramBytes,uint VendorId,string Luid)[] names=[
            ("Integrated",512L*1048576,1,Integrated[..26]),("Discrete",16384L*1048576,1,Card[..26])];
        var selected=NameAdapter(card,[igpu,card],names);
        Assert.Equal("Discrete",selected.Name);
        Assert.Equal(16384d,selected.CapacityMb);
        Assert.Null(NameAdapter(card,[card,second],names).CapacityMb);
        Assert.Null(NameAdapter(card,[card],[]).Name);
        Assert.Equal("Integrated",NameAdapter(igpu,[card,igpu],names).Name);
    }

    private static LiveGpuSnapshot Combine(params Sample[] data) =>
        Aggregate(data, Now, Now.AddSeconds(-1), _ => Now.AddMinutes(-3));

    [Fact]
    public void SeparatesPhysicalAdaptersAndTakesBoardMemoryOnlyFromWindows()
    {
        var result = Combine(
            new(AdapterDedicated, Card, 16 * MiB),
            new(AdapterShared, Card, 6 * MiB),
            new(ProcessDedicated, $"pid_41_{Card}", 11 * MiB),
            new(ProcessDedicated, $"pid_41_{Card}#1", 11 * MiB),
            new(ProcessDedicated, $"pid_42_{Card}", 11 * MiB),
            new(ProcessShared, $"pid_41_{Card}", 5 * MiB),
            new(ProcessShared, $"pid_42_{Card}", 5 * MiB),
            new(ProcessShared, $"pid_41_{Other}", 8 * MiB),
            new(ProcessDedicated, $"pid_41_{Integrated}", 2 * MiB));
        Assert.Equal(3, result.Adapters.Count);
        Assert.Equal(4, result.Processes.Count);
        Assert.Equal(16, result.Adapters.Single(a => a.Device == Card).DedicatedMb);
        Assert.Equal(6, result.Adapters.Single(a => a.Device == Card).SharedMb);
        Assert.Null(result.Adapters.Single(a => a.Device == Other).SharedMb);
        Assert.Null(result.Adapters.Single(a => a.Device == Integrated).DedicatedMb);
        Assert.Equal(11, result.Processes.Single(p => p.Device == Card && p.Pid == 41).DedicatedMb);
        Assert.Equal(8, result.Processes.Single(p => p.Device == Other).SharedMb);
        Assert.False(result.RatesReady);
    }

    [Fact]
    public void SumsSlicesOfOnePhysicalEngineAndUsesMaximumAcrossIndependentEngines()
    {
        var result = Combine(
            new(EngineBusy, $"pid_51_{Card}_eng_0_engtype_3D", 21.5),
            new(EngineBusy, $"pid_51_{Card}_eng_0_engtype_3D#2", 21.5),
            new(EngineBusy, $"pid_67_{Card}_eng_0_engtype_3D", 46.25),
            new(EngineBusy, $"pid_51_{Card}_eng_1_engtype_3D", 28),
            new(EngineBusy, $"pid_51_{Card}_eng_7_engtype_Video Decode 1", 56),
            new(EngineBusy, $"pid_51_{Other}_eng_0_engtype_Copy", 92));
        Assert.Equal(4, result.Engines.Count);
        var board = result.Adapters.Single(a => a.Device == Card);
        Assert.Equal(67.75, board.BusyPct);
        Assert.Equal("3D", board.Engine);
        Assert.Equal(92, result.Adapters.Single(a => a.Device == Other).BusyPct);
        var process = result.Processes.Single(p => p.Pid == 51 && p.Device == Card);
        Assert.Equal(56, process.BusyPct);
        Assert.Equal("Video Decode 1", process.Engine);
        Assert.True(result.RatesReady);
    }

    [Fact]
    public void CapsRoundingOverflowButDistinguishesZeroFromUnknown()
    {
        var result = Combine(
            new(EngineBusy, $"pid_51_{Card}_eng_0_engtype_3D", 70.7),
            new(EngineBusy, $"pid_52_{Card}_eng_0_engtype_3D", 29.4),
            new(EngineBusy, $"pid_52_{Other}_eng_2_engtype_Copy", 0),
            new(AdapterShared, Other, 0),
            new(AdapterDedicated, Integrated, 0));
        Assert.Equal(100, result.Adapters.Single(a => a.Device == Card).BusyPct);
        Assert.Equal(0, result.Adapters.Single(a => a.Device == Other).BusyPct);
        Assert.Null(result.Adapters.Single(a => a.Device == Integrated).BusyPct);
        Assert.Equal(0, result.Adapters.Single(a => a.Device == Other).SharedMb);
        Assert.Null(result.Adapters.Single(a => a.Device == Other).DedicatedMb);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-2)]
    public void ColdStaleOrReversedSamplesKeepOnlyGauges(int? age)
    {
        var result = Aggregate([
            new(ProcessDedicated, $"pid_90_{Card}", 2.5 * MiB),
            new(EngineBusy, $"pid_90_{Card}_eng_0_engtype_3D", 97)],
            Now, age is null ? null : Now.AddSeconds(-age.Value), _ => Now.AddMinutes(-2));
        Assert.False(result.RatesReady);
        Assert.Empty(result.Engines);
        var process = Assert.Single(result.Processes);
        Assert.Equal(2.5, process.DedicatedMb);
        Assert.Null(process.BusyPct);
        Assert.Null(Assert.Single(result.Adapters).BusyPct);
    }

    [Fact]
    public void PidReuseAndProtectedProcessesDoNotCorruptUnrelatedResults()
    {
        var lookups = new List<int>();
        var result = Aggregate([
            new(EngineBusy, $"pid_11_{Card}_eng_0_engtype_3D", 20),
            new(EngineBusy, $"pid_12_{Card}_eng_0_engtype_3D", 21),
            new(EngineBusy, $"pid_13_{Card}_eng_0_engtype_3D", 22),
            new(EngineBusy, $"pid_14_{Card}_eng_0_engtype_3D", 23),
            new(ProcessShared, $"pid_11_{Card}", MiB),
            new(ProcessShared, $"pid_11_{Other}", MiB)],
            Now, Now.AddSeconds(-1), pid =>
            {
                lookups.Add(pid);
                return pid switch
                {
                    11 => Now.AddMilliseconds(-500),
                    12 => throw new UnauthorizedAccessException(),
                    13 => Now.AddMilliseconds(10),
                    _ => Now.AddSeconds(-3)
                };
            });
        Assert.Equal(4, lookups.Count);
        Assert.Equal(3, result.Processes.Count);
        Assert.Equal(86, result.Adapters.Single(a => a.Device == Card).BusyPct);
        Assert.Null(result.Processes.Single(p => p.Pid == 11 && p.Device == Card).BusyPct);
        Assert.Equal(23, result.Processes.Single(p => p.Pid == 14).BusyPct);
        Assert.DoesNotContain(result.Processes, p => p.Pid is 12 or 13);
    }

    [Fact]
    public void InvalidDataIsAbsentInsteadOfInventingZero()
    {
        var result = Combine(
            new(AdapterDedicated, Card, -1),
            new(ProcessDedicated, Card, MiB),
            new(AdapterShared, $"pid_10_{Card}", MiB),
            new(EngineBusy, $"pid_42_{Card}_eng_0_engtype_3D", double.NaN),
            new(EngineBusy, $"pid_42_{Card}_eng_0_engtype_Copy", double.PositiveInfinity),
            new(ProcessDedicated, $"pid_10_{Card}_eng_1_engtype_Copy", MiB));
        Assert.Empty(result.Adapters);
        Assert.Empty(result.Processes);
        Assert.Empty(result.Engines);
    }

    [Fact]
    public void ParsesRealWindowsShapeCaseInsensitively()
    {
        Assert.True(TryParse("PID_765_LUID_0x00000000_0x0000ABCD_PHYS_0_eng_12_engtype_High Priority 3D#1",
            out int pid, out string device, out int engineIndex, out string engine));
        Assert.Equal(765, pid);
        Assert.Equal(Card, device);
        Assert.Equal(12, engineIndex);
        Assert.Equal("High Priority 3D", engine);
    }

    [Theory]
    [InlineData("")]
    [InlineData("_Total")]
    [InlineData("pid_0_" + Card)]
    [InlineData("pid_-1_" + Card)]
    [InlineData("pid_2147483648_" + Card)]
    [InlineData("luid_0x00000000_0x00000xyz_phys_0")]
    [InlineData("pid_3_" + Card + "_eng_0_engtype_")]
    [InlineData("pid_3_" + Card + "_eng_-2_engtype_3D")]
    [InlineData(Card + "_eng_1_engtype_Copy")]
    public void RejectsMalformedNames(string name) =>
        Assert.False(TryParse(name, out _, out _, out _, out _));
}
