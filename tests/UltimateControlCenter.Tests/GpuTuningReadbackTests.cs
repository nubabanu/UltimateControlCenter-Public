using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class GpuTuningReadbackTests
{
    [Fact]
    public void AmbiguousSensorMappingsAreNeverSelectedByIndex()
    {
        Assert.Equal(-1,GpuTuningReadback.SelectSensorIndex([]));
        Assert.Equal(5,GpuTuningReadback.SelectSensorIndex([(5,6,0,0),(6,6,0,0)]));
        Assert.Equal(-1,GpuTuningReadback.SelectSensorIndex([(0,2,0,0),(7,6,0,0)]));
        Assert.Equal(-1,GpuTuningReadback.SelectSensorIndex([(0,-1,0,0),(3,-1,0,0)]));
    }
    // Synthetic ADL tables. These tests never load the graphics driver.
    private static (int[] Init, int[] Current) Factory()
    {
        const int count = 77;
        var init = new int[2 + 4 * count];
        var current = new int[1 + count];
        init[0] = current[0] = count;
        void Set(int i, int min, int max, int value)
        {
            int offset = 2 + i * 4;
            init[offset] = 1;
            init[offset + 1] = min;
            init[offset + 2] = max;
            init[offset + 3] = current[i + 1] = value;
        }
        Set(0, 500, 3000, 2629);
        Set(1, 500, 3000, 500);
        Set(8, 2000, 2500, 2248);
        Set(9, -10, 20, 0);
        Set(15, 0, 1, 1);
        Set(37, 800, 1200, 1200);
        int[] curve = [30, 15, 50, 28, 65, 41, 81, 54, 91, 80];
        for (int p = 0; p < curve.Length; p++)
            Set(19 + p, 20, 100, curve[p]);
        return (init, current);
    }

    [Fact]
    public void ReportsActualLimitsEvenWhenFactoryWasRequested()
    {
        var (init, current) = Factory();
        var stock = Assert.IsType<GpuTuningSnapshot>(GpuTuningReadback.Decode(init, current));
        Assert.True(stock.IsFactory);
        Assert.True(stock.IsFactoryPowerAndClocks);
        Assert.Equal(stock.Defaults, stock.Current);
        Assert.Contains("0%", stock.Profile);
        current[1] = 2800;
        current[2] = 2500;
        current[9] = 2360;
        current[10] = 20;
        current[16] = 0;
        current[38] = 1120;
        int[] fan = [25, 24, 63, 26, 81, 40, 95, 51, 100, 100];
        fan.CopyTo(current, 20);
        var active = Assert.IsType<GpuTuningSnapshot>(GpuTuningReadback.Decode(init, current));
        Assert.False(active.IsFactory);
        Assert.False(active.IsFactoryPowerAndClocks);
        Assert.Equal(stock.Current, active.Defaults);
        Assert.Equal(0, active.ZeroRpm);
        Assert.Contains("95°C 51%", active.FanCurve);
        Assert.Contains("2500–2800 MHz", active.Profile);
        Assert.Contains("2360 MHz", active.Profile);
        Assert.Contains("1120 mV", active.Profile);
        Assert.Contains("+20%", active.Profile);
        Assert.NotEqual(stock.Key, active.Key);
    }

    [Theory]
    [InlineData(0, 2700, false)]
    [InlineData(1, 2300, false)]
    [InlineData(8, 2360, false)]
    [InlineData(9, -8, false)]
    [InlineData(15, 0, true)]
    [InlineData(19, 35, true)]
    [InlineData(28, 100, true)]
    [InlineData(37, 1175, false)]
    public void AChangeInAnyLimitOrFanSettingSeparatesBenchmarkEvidence(int index, int changed, bool stockLimits)
    {
        var (init, current) = Factory();
        var stock = Assert.IsType<GpuTuningSnapshot>(GpuTuningReadback.Decode(init, current));
        current[index + 1] = changed;
        var profile = Assert.IsType<GpuTuningSnapshot>(GpuTuningReadback.Decode(init, current));
        Assert.NotEqual(stock.Key, profile.Key);
        Assert.Equal(profile.Key, GpuTuningReadback.Decode(init, current)?.Key);
        Assert.False(profile.IsFactory);
        Assert.Equal(stockLimits, profile.IsFactoryPowerAndClocks);
    }

    [Fact]
    public void FailsClosedOnPartialOrUnsupportedTables()
    {
        var (init, current) = Factory();
        Assert.Null(GpuTuningReadback.Decode([], []));
        Assert.Null(GpuTuningReadback.Decode(init[..^1], current));
        Assert.Null(GpuTuningReadback.Decode(init, current[..^1]));
        current[0]--;
        Assert.Null(GpuTuningReadback.Decode(init, current));
        current[0]++;
        init[2 + 4 * 37] = 0;
        Assert.Null(GpuTuningReadback.Decode(init, current));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 2650)]
    [InlineData(9, 21)]
    [InlineData(19, 86)]
    [InlineData(20, 101)]
    [InlineData(37, -50)]
    public void RejectsImplausibleOrOutOfRangeReadings(int index, int value)
    {
        var (init, current) = Factory();
        current[index + 1] = value;
        Assert.Null(GpuTuningReadback.Decode(init, current));
    }

    [Theory]
    [InlineData(0x1002, "AMD Radeon RX 6950 XT", true)]
    [InlineData(1002, "AMD Radeon RX 6950 XT ", true)]
    [InlineData(0x1002, "AMD Radeon(TM) Graphics", false)]
    [InlineData(0x1002, "AMD Radeon RX 6950 XT Mobile", false)]
    [InlineData(0x1002, "AMD Radeon RX 6900 XT", false)]
    [InlineData(0x10de, "AMD Radeon RX 6950 XT", false)]
    [InlineData(0x1002, null, false)]
    public void ChecksTheActualAdapter(int vendorId, string? name, bool expected) =>
        Assert.Equal(expected, GpuTuningReadback.MatchesAdapter(vendorId, name));
}
