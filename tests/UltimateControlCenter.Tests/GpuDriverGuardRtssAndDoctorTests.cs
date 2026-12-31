using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public class GpuDriverGuardRtssAndDoctorTests
{
    [Fact]
    public void EvaluateGpuDriverGuard_FlagsMismatchWhenDriverDiffers()
    {
        var g = HardwareAndTvService.EvaluateGpuDriverGuard("32.0.21045.29003", "32.0.21045.35002", false, "Validated");
        Assert.True(g.DriverMismatch);
        Assert.Equal("32.0.21045.29003", g.SavedDriverVersion);
        Assert.Equal("32.0.21045.35002", g.LiveDriverVersion);
        Assert.Contains("32.0.21045.29003", g.Message);
        Assert.Contains("32.0.21045.35002", g.Message);
    }

    [Fact]
    public void EvaluateGpuDriverGuard_PassesWhenDriversMatchOrMissing()
    {
        var match = HardwareAndTvService.EvaluateGpuDriverGuard("32.0.21045.29003", "32.0.21045.29003", false, "Validated");
        Assert.False(match.DriverMismatch);
        Assert.Empty(match.Message);

        var missing = HardwareAndTvService.EvaluateGpuDriverGuard("", "32.0.21045.35002", false, "Validated");
        Assert.False(missing.DriverMismatch);
    }

    [Fact]
    public void ApplyRtssProfileHookLines_DisablesHookOsdAndLimitPreservingOtherKeys()
    {
        string raw = "[OSD]\r\nEnableOSD=1\r\nZoomRatio=2\r\n[Framerate]\r\nLimit=230\r\nPassiveWait=0\r\n[Hooking]\r\nEnableHooking=1\r\nHookDirect3D12=1\r\n";
        string disabled = GameMetricsOverlayService.ApplyRtssProfileHookLines(raw, enableHook: false, zeroLimitWhenDisabling: true);

        Assert.Contains("EnableOSD=0", disabled);
        Assert.Contains("ZoomRatio=2", disabled);
        Assert.Contains("Limit=0", disabled);
        Assert.Contains("PassiveWait=0", disabled);
        Assert.Contains("EnableHooking=0", disabled);
        Assert.Contains("HookDirect3D12=1", disabled);

        string reEnabled = GameMetricsOverlayService.ApplyRtssProfileHookLines(disabled, enableHook: true, zeroLimitWhenDisabling: true);
        Assert.Contains("EnableHooking=1", reEnabled);
        Assert.Contains("EnableOSD=1", reEnabled);
        Assert.Contains("HookDirect3D12=1", reEnabled);
    }

    [Fact]
    public void ApplyRtssProfileHookLines_CreatesMissingSectionsCleanly()
    {
        string created = GameMetricsOverlayService.ApplyRtssProfileHookLines("", enableHook: false, zeroLimitWhenDisabling: true);
        Assert.Contains("[Hooking]", created);
        Assert.Contains("EnableHooking=0", created);
        Assert.Contains("[OSD]", created);
        Assert.Contains("EnableOSD=0", created);
        Assert.Contains("[Framerate]", created);
        Assert.Contains("Limit=0", created);
    }

    [Fact]
    public void CrashDoctor_RecognizesDwm0x889800d2AndAmdBsod0xA0000001()
    {
        Assert.True(SystemCrashAndSelfDoctorService.IsDwmCompositionCrashEvent(1000, "Application Error", "Faulting application: dwm.exe, module: dwmcore.dll, code: 0x889800d2"));
        Assert.True(SystemCrashAndSelfDoctorService.IsDwmCompositionCrashEvent(0, "Dwminit", "Exit code: 0x889800d2"));
        Assert.False(SystemCrashAndSelfDoctorService.IsDwmCompositionCrashEvent(1000, "Application Error", "Faulting application: notepad.exe, code: 0xc0000005"));
        Assert.False(SystemCrashAndSelfDoctorService.IsDwmCompositionCrashEvent(1000, "Application Error", "Faulting application: dwm.exe, code: 0xc0000005"));

        Assert.True(SystemCrashAndSelfDoctorService.IsAmdDriverBugcheckEvent(1001, "0xa0000001 (0x0, 0x0, 0x0, 0x0)"));
        Assert.False(SystemCrashAndSelfDoctorService.IsAmdDriverBugcheckEvent(1001, "0x00000116"));
        Assert.False(SystemCrashAndSelfDoctorService.IsAmdDriverBugcheckEvent(6008, "0xa0000001"));
    }
}
