using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class UniversalPeripheralEngineTests
{
    [Theory]
    [InlineData((byte)0x04, 1u)]
    [InlineData((byte)0x05, 1u)]
    [InlineData((byte)0x06, 1u)]
    [InlineData((byte)0x08, 1u)]
    [InlineData((byte)0x0A, 1u)]
    public void ValidateSafeDdcVcp_BlocksMonitorFactoryResetCodes(byte vcp, uint val)
    {
        var (safe, reason) = UniversalPeripheralEngineService.ValidateSafeDdcVcp(vcp, val);
        Assert.False(safe);
        Assert.Contains("blocked", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData((byte)0x10, 0u, true)]
    [InlineData((byte)0x10, 75u, true)]
    [InlineData((byte)0x10, 100u, true)]
    [InlineData((byte)0x10, 101u, false)]
    [InlineData((byte)0x12, 50u, true)]
    [InlineData((byte)0x12, 150u, false)]
    [InlineData((byte)0xD6, 1u, true)]
    [InlineData((byte)0xD6, 4u, true)]
    [InlineData((byte)0xD6, 9u, false)]
    [InlineData((byte)0x60, 0x0Fu, true)]
    public void ValidateSafeDdcVcp_EnforcesSafeRanges(byte vcp, uint val, bool expectedSafe)
    {
        var (safe, _) = UniversalPeripheralEngineService.ValidateSafeDdcVcp(vcp, val);
        Assert.Equal(expectedSafe, safe);
    }

    [Theory]
    [InlineData("dp1", 0x0Fu)]
    [InlineData("DisplayPort 2", 0x10u)]
    [InlineData("hdmi1", 0x11u)]
    [InlineData("HDMI-2", 0x12u)]
    [InlineData("usbc", 0x1Bu)]
    [InlineData("0x13", 0x13u)]
    public void EncodeAndDecodeVcpInputSource_RoundTripsCleanly(string input, uint expectedCode)
    {
        bool ok = UniversalPeripheralEngineService.TryEncodeVcpInputSource(input, out uint code);
        Assert.True(ok);
        Assert.Equal(expectedCode, code);
        string decoded = UniversalPeripheralEngineService.DecodeVcpInputSource(code);
        Assert.False(string.IsNullOrWhiteSpace(decoded));
    }

    [Theory]
    [InlineData("#38BDF8", true, "38BDF8")]
    [InlineData("e07828", true, "E07828")]
    [InlineData("#f0a", true, "FF00AA")]
    [InlineData("000000", true, "000000")]
    [InlineData("not-a-color", false, "")]
    [InlineData("#12345", false, "")]
    [InlineData("#123456;calc", false, "")]
    public void ValidateSafeRgbHex_ValidatesAndNormalizesStrictly(string raw, bool expectedOk, string expectedHex)
    {
        var (ok, hex) = UniversalPeripheralEngineService.ValidateSafeRgbHex(raw);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedHex, hex);
    }

    [Theory]
    [InlineData("GamingCyan.orp", true)]
    [InlineData("OLED_Dark-Room 1.orp", true)]
    [InlineData("../evil.orp", false)]
    [InlineData("C:\\Windows\\win.ini", false)]
    [InlineData("bad/path.orp", false)]
    [InlineData("bad;cmd.orp", false)]
    public void IsSafeProfileFileName_RejectsPathTraversalAndShellInjection(string name, bool expectedSafe)
    {
        Assert.Equal(expectedSafe, UniversalPeripheralEngineService.IsSafeProfileFileName(name));
    }

    [Theory]
    [InlineData("Thrustmaster TX Racing Wheel", 0x044F, 0xB669, 4u, 13u, "Racing Wheel")]
    [InlineData("T500 RS Gear Shift", 0x044F, 0xB660, 0u, 8u, "Gear Shifter")]
    [InlineData("Thrustmaster T-LCM Pedals", 0x044F, 0xB371, 3u, 0u, "Pedals / Handbrake")]
    [InlineData("DualSense Wireless Controller", 0x054C, 0x0CE6, 6u, 14u, "PlayStation Controller")]
    [InlineData("Controller (Xbox One For Windows)", 0x045E, 0x02FF, 5u, 10u, "Gamepad")]
    [InlineData("MOZA R9 Direct Drive Base", 0x346E, 0x0002, 4u, 16u, "Racing Wheel")]
    public void ClassifyJoystickHardware_IdentifiesSimGearAndControllers(string name, ushort vid, ushort pid, uint axes, uint btns, string expectedClass)
    {
        string cls = UniversalPeripheralEngineService.ClassifyJoystickHardware(name, vid, pid, axes, btns);
        Assert.Equal(expectedClass, cls);
    }

    [Theory]
    [InlineData("Gear Shifter", new[] { 1 }, "1st Gear")]
    [InlineData("Gear Shifter", new[] { 6 }, "6th Gear")]
    [InlineData("Gear Shifter", new[] { 8 }, "Reverse (R)")]
    [InlineData("Racing Wheel", new[] { 1 }, "")]
    public void DetectShifterGear_MapsButtonsToHPatternGears(string cls, int[] btns, string expectedGear)
    {
        Assert.Equal(expectedGear, UniversalPeripheralEngineService.DetectShifterGear(cls, btns));
    }
}
