using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class PcPilotNativeBridgesTests
{
    [Theory]
    [InlineData(-1920, 0, -1920, 0, 5760, 2160, 0, 0)]
    [InlineData(0, 1080, -1920, 0, 5760, 2160, 21849, 32783)]
    [InlineData(3839, 2159, -1920, 0, 5760, 2160, 65535, 65535)]
    public void NormalizeVirtualDesktopCoordinates_MapsMultiMonitorNegativeOriginsAccurately(
        int x, int y, int vLeft, int vTop, int vW, int vH, int expectedX, int expectedY)
    {
        var (nx, ny) = Win32InputActuator.NormalizeVirtualDesktopCoordinates(x, y, vLeft, vTop, vW, vH);
        Assert.InRange(nx, expectedX - 2, expectedX + 2);
        Assert.InRange(ny, expectedY - 2, expectedY + 2);
        // Verify exact Win32 SendInput pixel round-trip: floor(norm * dim / 65536) + origin == exact pixel
        Assert.Equal(x, (int)Math.Floor(nx * (double)vW / 65536.0) + vLeft);
        Assert.Equal(y, (int)Math.Floor(ny * (double)vH / 65536.0) + vTop);
    }

    [Fact]
    public void FormatCompactTree_CapsAt4000Chars_AndRedactsPasswordValues()
    {
        var snap = new UiSnapshot { WindowTitle = "Settings", ProcessName = "app" };
        for (int i = 1; i <= 150; i++)
        {
            snap.Elements.Add(new UiaElementNode
            {
                Id = i,
                ControlType = i == 1 ? "Edit" : "Button",
                Name = i == 1 ? "Master Password" : $"Very Long Control Name Entry Number {i} With Extra Description Text",
                Value = i == 1 ? "SuperSecret123!" : "",
                IsPassword = i == 1,
                X = i * 10,
                Y = 50,
                Width = 120,
                Height = 30,
                IsEnabled = true
            });
        }

        var bridge = new WindowsUiaBridge();
        string compact = bridge.FormatCompactTree(snap, maxChars: 4000);
        Assert.True(compact.Length <= 4000, $"Expected <= 4000 chars, got {compact.Length}");
        Assert.DoesNotContain("SuperSecret123!", compact);
        Assert.Contains("[PASSWORD_REDACTED]", compact);
    }

    [Fact]
    public void Win32InputActuator_RefusesInputOnProtectedAntiCheatProcess()
    {
        var actuator = new Win32InputActuator();
        var r1 = actuator.ClickAbsolute(500, 500, "left", false, "EasyAntiCheat_EOS");
        Assert.False(r1.Ok);
        Assert.Contains("anti-cheat", r1.Message, StringComparison.OrdinalIgnoreCase);

        var r2 = actuator.TypeUnicodeText("hello", "VALORANT-Win64-Shipping");
        Assert.False(r2.Ok);
    }

    [Fact]
    public void WindowsUiaBridge_ListTopLevelWindows_ReturnsWithoutThrowing()
    {
        var bridge = new WindowsUiaBridge();
        var wins = bridge.ListTopLevelWindows();
        Assert.NotNull(wins);
    }
}
