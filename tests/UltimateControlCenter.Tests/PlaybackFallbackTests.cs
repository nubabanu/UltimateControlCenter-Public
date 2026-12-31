using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class PlaybackFallbackTests
{
    [Fact]
    public void GuardReportsOnlyConfirmedAdapterOutage()
    {
        var bad=new HardwareAndTvService.AdapterState("Test","1",43);
        Assert.Contains("Code 43",HardwareAndTvService.PlaybackDriverFault([bad,bad with {Code=22}]));
        Assert.Null(HardwareAndTvService.PlaybackDriverFault([bad,bad with {Code=0}]));
        Assert.Null(HardwareAndTvService.PlaybackDriverFault([]));
    }

    [Fact]
    public void SoftwarePresentationOverridesVulkanAndDirectFlip()
    {
        var p=new AvProfile {Presentation="software"};
        Assert.True(p.Valid());
        string args=CinemaAndSystemService.PresentationOptions(p,true);
        Assert.Contains("--d3d11-warp=yes",args);
        Assert.Contains("--d3d11-flip=no",args);
        Assert.Contains("--hwdec=no",args);
        Assert.DoesNotContain("vulkan",args);
        Assert.DoesNotContain("warp=yes",CinemaAndSystemService.PresentationOptions(new()));
    }
}
