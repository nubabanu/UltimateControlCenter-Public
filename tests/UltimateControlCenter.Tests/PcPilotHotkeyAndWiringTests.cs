using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class PcPilotHotkeyAndWiringTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void ShouldRegisterHotkeys_OnlyTrueWhenEnabledAndInteractive(bool enabled, bool headless, bool expected)
    {
        Assert.Equal(expected, PcPilotQuickHudController.ShouldRegisterHotkeys(enabled, headless));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, true)]
    [InlineData(4, 4, 0, 0, true)]
    [InlineData(5, 0, 0, 0, false)]
    [InlineData(-1920, 2, -1920, 0, true)]
    public void IsCornerAbortPosition_DetectsTopLeft4x4VirtualCorner(int x, int y, int vLeft, int vTop, bool expected)
    {
        Assert.Equal(expected, PcPilotQuickHudController.IsCornerAbortPosition(x, y, vLeft, vTop));
    }

    [Fact]
    public void ActiveStripCreateParams_IsClickThroughTopmostNonActivating()
    {
        int exStyle = PcPilotActiveStripForm.ComputeExStyleFlags();
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;
        Assert.Equal(WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            exStyle & (WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
    }
}
