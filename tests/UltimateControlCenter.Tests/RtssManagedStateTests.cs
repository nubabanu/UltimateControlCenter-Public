using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class RtssManagedStateTests
{
    [Theory]
    [InlineData("VRR_64HZ", false, true)]
    [InlineData("VRR_0064HZ", false, true)]
    [InlineData("VRR_164HZ", false, false)]
    [InlineData("CUSTOM_64FPS", false, false)]
    [InlineData("CUSTOM_64FPS", true, true)]
    [InlineData("4K240", true, true)]
    [InlineData("FHD480", true, true)]
    [InlineData("TV120", false, false)]
    public void GuardManagedWritesAndFallbackRefresh(string mode, bool managed, bool useTask)
        => Assert.Equal(useTask, NativeAutomationWatchersService.RequiresRtssTask(mode, managed));
}
