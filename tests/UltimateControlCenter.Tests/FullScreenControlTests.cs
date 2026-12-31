using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class FullScreenControlTests
{
    [Fact]
    public void SdrWhiteLevel_MathRoundTripsCleanly()
    {
        Assert.Equal(80, FullScreenControlService.SdrWhiteLevelUnitsToNits(1000));
        Assert.Equal(200, FullScreenControlService.SdrWhiteLevelUnitsToNits(2500));
        Assert.Equal(240, FullScreenControlService.SdrWhiteLevelUnitsToNits(3000));
        Assert.Equal(1000u, FullScreenControlService.NitsToSdrWhiteLevelUnits(80));
        Assert.Equal(2500u, FullScreenControlService.NitsToSdrWhiteLevelUnits(200));
        Assert.Equal(3000u, FullScreenControlService.NitsToSdrWhiteLevelUnits(240));
        Assert.Equal(6000u, FullScreenControlService.NitsToSdrWhiteLevelUnits(999));
    }

    [Fact]
    public void DpiScale_MapsRelativeStepsAccurately()
    {
        // Recommended = 150% (index 2 => minRel = -2)
        Assert.Equal(100, FullScreenControlService.ComputeDpiPercentFromRel(-2, -2));
        Assert.Equal(150, FullScreenControlService.ComputeDpiPercentFromRel(-2, 0));
        Assert.Equal(200, FullScreenControlService.ComputeDpiPercentFromRel(-2, 2));
        Assert.Equal(0, FullScreenControlService.ComputeDpiRelFromPercent(-2, 4, 150));
        Assert.Equal(-2, FullScreenControlService.ComputeDpiRelFromPercent(-2, 4, 100));
        Assert.Equal(2, FullScreenControlService.ComputeDpiRelFromPercent(-2, 4, 200));
    }

    [Fact]
    public void NightLight_CloudStoreBytesRoundTripOnOffAndSchedule()
    {
        var stOn = FullScreenControlService.BuildNightLightStateBytes(null, enable: true);
        var stOff = FullScreenControlService.BuildNightLightStateBytes(stOn, enable: false);
        var cfgOn = FullScreenControlService.BuildNightLightSettingsBytes(null, scheduleEnabled: true, 22, 30, 6, 15, 70);
        var cfgOff = FullScreenControlService.BuildNightLightSettingsBytes(cfgOn, scheduleEnabled: false, 21, 0, 7, 0, 30);

        var decOn = FullScreenControlService.DecodeNightLightState(stOn, cfgOn);
        Assert.True(decOn.Active);
        Assert.True(decOn.ScheduleEnabled);
        Assert.Equal(22, decOn.StartHour);
        Assert.Equal(30, decOn.StartMin);
        Assert.Equal(6, decOn.EndHour);
        Assert.Equal(15, decOn.EndMin);
        Assert.InRange(decOn.StrengthPct, 68, 72);

        var decOff = FullScreenControlService.DecodeNightLightState(stOff, cfgOff);
        Assert.False(decOff.Active);
        Assert.False(decOff.ScheduleEnabled);
        Assert.Equal(21, decOff.StartHour);
        Assert.Equal(7, decOff.EndHour);
    }

    [Fact]
    public void PowercfgAndVrrFlagHelpers_ParseLocaleIndependently()
    {
        string germanOut = "Minimum: 0x00000000\nMaximum: 0xffffffff\nSchritt: 0x00000001\nAC: 0x00000258\nDC: 0x000000b4\n";
        Assert.Equal(10, FullScreenControlService.ParsePowercfgVideoIdleMinutes(germanOut));

        string neverOut = "Min: 0x00000000\nMax: 0xffffffff\nInc: 0x00000001\nAC: 0x00000000\nDC: 0x000000b4\n";
        Assert.Equal(0, FullScreenControlService.ParsePowercfgVideoIdleMinutes(neverOut));

        string updated = FullScreenControlService.UpdateDirectXGlobalFlag("AutoHDREnable=1;VRROptimizeEnable=1;", "VRROptimizeEnable", "0");
        Assert.Contains("AutoHDREnable=1;", updated);
        Assert.Contains("VRROptimizeEnable=0;", updated);
        Assert.DoesNotContain("VRROptimizeEnable=1;", updated);
    }
}
