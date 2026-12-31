using System.Text;
using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class StateAwareDiagnosticsAndReadinessTests
{
    [Theory]
    [InlineData("DWM.EXE", "")]
    [InlineData("dwm.exe", @"C:\Windows\System32\dwm.exe")]
    [InlineData("other.exe", @"C:\Windows\System32\other.exe")]
    public void SystemComponentIsNeverTreatedAsAGame(string name, string path)
    {
        var classification = SystemCrashAndSelfDoctorService.ClassifyCrashTargetKind(name, path, DateTime.UtcNow);
        Assert.Equal("windows_component", classification.TargetKind);
        Assert.Equal("PC Stability", classification.Domain);
        var record = SystemCrashAndSelfDoctorService.ClassifyApplicationCrash(name, path, "dwmcore.dll", "", "0x889800D2", classification.TargetKind, DateTime.UtcNow);
        Assert.Empty(record.FixAction);
        Assert.DoesNotContain("shader", record.Cause, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SmartCrashClassifier_SeparatesDevCli_OldAppBuilds_DesktopApps_AndRealGames()
    {
        DateTime currentBuildUtc = new(2026, 12, 29, 20, 30, 0, DateTimeKind.Utc);

        // 1. CLI test executable (verify_apis.exe + 0xE0434352) -> Dev / CLI Tool, zero fake shader-cache advice
        var (cliKind, cliDomain, cliSup) = SystemCrashAndSelfDoctorService.ClassifyCrashTargetKind(
            "verify_apis.exe",
            @"C:\Temp\verify_apis.exe",
            currentBuildUtc.AddMinutes(-15),
            currentBuildUtc);
        Assert.Equal("dev_cli", cliKind);
        Assert.Equal("Dev / CLI Tool", cliDomain);
        Assert.False(cliSup);
        var cliCause = SystemCrashAndSelfDoctorService.ClassifyApplicationCrash(
            "verify_apis.exe", @"C:\Temp\verify_apis.exe", "KERNELBASE.dll", @"C:\Windows\System32\KERNELBASE.dll", "0xE0434352", cliKind, currentBuildUtc);
        Assert.DoesNotContain("shader cache", cliCause.Cause, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PCGamingWiki", cliCause.Cause, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", cliCause.FixAction);

        // 2. Python / PyTorch script crash (python.exe + torch_cpu.dll + 0xC0000005) -> Dev / CLI Tool, accurate ML explanation
        var (pyKind, pyDomain, _) = SystemCrashAndSelfDoctorService.ClassifyCrashTargetKind(
            "python.exe",
            @"C:\Python312\python.exe",
            currentBuildUtc.AddHours(-4),
            currentBuildUtc);
        Assert.Equal("dev_cli", pyKind);
        Assert.Equal("Dev / CLI Tool", pyDomain);
        var pyCause = SystemCrashAndSelfDoctorService.ClassifyApplicationCrash(
            "python.exe", @"C:\Python312\python.exe", "torch_cpu.dll", @"C:\Python312\Lib\site-packages\torch\lib\torch_cpu.dll", "0xC0000005", pyKind, currentBuildUtc);
        Assert.Contains("torch_cpu.dll", pyCause.Cause, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("shader cache", pyCause.Cause, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", pyCause.FixAction);

        // 3. Older UltimateControlCenter.exe crash BEFORE current binary build -> Superseded automatically!
        var (oldUccKind, oldUccDomain, oldUccSup) = SystemCrashAndSelfDoctorService.ClassifyCrashTargetKind(
            "UltimateControlCenter.exe",
            @"D:\Apps\UltimateControlCenter.exe",
            currentBuildUtc.AddHours(-11),
            currentBuildUtc);
        Assert.Equal("ucc_resolved_build", oldUccKind);
        Assert.Equal("App Update (Resolved)", oldUccDomain);
        Assert.True(oldUccSup);
        var oldUccCause = SystemCrashAndSelfDoctorService.ClassifyApplicationCrash(
            "UltimateControlCenter.exe", @"D:\Apps\UltimateControlCenter.exe", "KERNELBASE.dll", "", "0xE0434352", oldUccKind, currentBuildUtc);
        Assert.Contains("superseded", oldUccCause.Cause, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", oldUccCause.FixAction);

        // 4. Current UltimateControlCenter.exe build crash AFTER build timestamp -> App Self-Health + self_heal_app_caches
        var (curUccKind, curUccDomain, curUccSup) = SystemCrashAndSelfDoctorService.ClassifyCrashTargetKind(
            "UltimateControlCenter.exe",
            @"D:\Apps\UltimateControlCenter.exe",
            currentBuildUtc.AddMinutes(10),
            currentBuildUtc);
        Assert.Equal("ucc_current_build", curUccKind);
        Assert.Equal("App Self-Health", curUccDomain);
        Assert.False(curUccSup);
        var curUccCause = SystemCrashAndSelfDoctorService.ClassifyApplicationCrash(
            "UltimateControlCenter.exe", @"D:\Apps\UltimateControlCenter.exe", "KERNELBASE.dll", "", "0xE0434352", curUccKind, currentBuildUtc);
        Assert.Equal("self_heal_app_caches", curUccCause.FixAction);

        // 5. Real 3D game crash inside GPU driver -> Game Crash + gpu_safe_and_clear_shaders
        var (gameKind, gameDomain, gameSup) = SystemCrashAndSelfDoctorService.ClassifyCrashTargetKind(
            "Cyberpunk2077.exe",
            @"D:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe",
            currentBuildUtc.AddHours(-2),
            currentBuildUtc);
        Assert.Equal("game", gameKind);
        Assert.Equal("Game Crash", gameDomain);
        Assert.False(gameSup);
        var gameCause = SystemCrashAndSelfDoctorService.ClassifyApplicationCrash(
            "Cyberpunk2077.exe", @"D:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "amdxc64.dll", @"C:\Windows\System32\amdxc64.dll", "0xC0000005", gameKind, currentBuildUtc);
        Assert.Equal("gpu_safe_and_clear_shaders", gameCause.FixAction);
    }

    [Fact]
    public void OptimizationReadinessAudit_Exposes6UserModeAnd8HardwareAdminChecks()
    {
        var standardBp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint("AMD Ryzen 5 7600X", "AMD Radeon RX 6950 XT");
        var auditObj = PerformanceDriversService.BuildLiveOptimizationReadinessAudit(
            standardBp,
            "e9a42b02-d5df-448d-aa00-03f14749eb61",
            "Ultimate Performance",
            gameModeOn: true,
            gameDvrOff: true,
            hagsValue: 2,
            usbSleepEnabledCount: 0,
            hwInfoSilentTaskReady: true,
            hasUserBackup: true,
            hasUsbBackup: false);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(auditObj));
        var user = doc.RootElement.GetProperty("userModePreset");
        var admin = doc.RootElement.GetProperty("hardwareAdminUnlock");
        Assert.Equal(6, user.GetProperty("totalCount").GetInt32());
        Assert.Equal(6, user.GetProperty("checks").GetArrayLength());
        Assert.Equal(8, admin.GetProperty("totalCount").GetInt32());
        Assert.Equal(8, admin.GetProperty("checks").GetArrayLength());

        // Dual-CCD asymmetric X3D blueprint expects Balanced plan for 3D V-Cache core parking
        var dualX3dBp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint("AMD Ryzen 9 9950X3D", "NVIDIA GeForce RTX 5090");
        var x3dAuditObj = PerformanceDriversService.BuildLiveOptimizationReadinessAudit(
            dualX3dBp,
            "381b4222-f694-41f0-9685-ff5bb260df2e",
            "Balanced",
            gameModeOn: true,
            gameDvrOff: true,
            hagsValue: 2,
            usbSleepEnabledCount: 0,
            hwInfoSilentTaskReady: true,
            hasUserBackup: false,
            hasUsbBackup: false);
        using var x3dDoc = JsonDocument.Parse(JsonSerializer.Serialize(x3dAuditObj));
        var powerChk = x3dDoc.RootElement.GetProperty("userModePreset").GetProperty("checks")[0];
        Assert.Equal("power_plan", powerChk.GetProperty("id").GetString());
        Assert.True(powerChk.GetProperty("active").GetBoolean());
    }

    [Fact]
    public void TeardownAndLoadFreezeFilter_StripsExitAndMapLoadFreezes_WithoutHidingRealGameplayChop()
    {
        // 3,600 frames of smooth ~300 FPS gameplay (3.33 ms) + 2 isolated 277 ms map-load freezes + 5 240 ms Alt+F4 exit frames
        var frames = new List<double>(3610);
        for (int i = 0; i < 1800; i++) frames.Add(3.33);
        frames.Add(277.8); // isolated round-load pause
        for (int i = 0; i < 1800; i++) frames.Add(3.35);
        frames.Add(265.0); // isolated round-load pause
        for (int i = 0; i < 100; i++) frames.Add(3.33);
        for (int i = 0; i < 5; i++) frames.Add(240.0); // final window exit teardown (< 1.2s tail)

        var clean = GameMetricsOverlayService.FilterTeardownAndLoadFreezeFrames(frames, out int removedFreezes);
        Assert.Equal(2, removedFreezes);
        Assert.DoesNotContain(clean, x => x >= 180.0);

        // Verify a genuinely choppy 30 FPS session (median ~33 ms) is NOT scrubbed
        var choppy = Enumerable.Repeat(33.3, 400).Concat(Enumerable.Repeat(210.0, 15)).ToList();
        var keptChoppy = GameMetricsOverlayService.FilterTeardownAndLoadFreezeFrames(choppy, out int choppyRemoved);
        Assert.Equal(0, choppyRemoved);
        Assert.Contains(keptChoppy, x => x >= 180.0);
    }

    [Fact]
    public void InspectLiveGameFixState_ParsesMultiModeRtssLimitsAndDetectsPostRunFixes()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ucc_rtss_fixstate_{Guid.NewGuid():N}");
        string sysState = Path.Combine(tempRoot, "SystemState");
        Directory.CreateDirectory(sysState);
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProf = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;

        try
        {
            string capsFile = Path.Combine(sysState, "rtss-caps.json");
            File.WriteAllText(capsFile, """
            {
              "schema": 1,
              "caps": [
                {
                  "file": "STRAFTAT.exe.cfg",
                  "game": "STRAFTAT",
                  "limits": { "4K240": 230, "FHD480": 460, "TV120": 116 }
                }
              ]
            }
            """, new UTF8Encoding(false));
            File.SetLastWriteTime(capsFile, new DateTime(2026, 12, 29, 17, 32, 0, DateTimeKind.Local));

            PcProfileManager.Initialize(tempRoot, tempRoot, Path.Combine(tempRoot, "pc-profile.json"), isolatedMode: true);

            var state = GameMetricsOverlayService.InspectLiveGameFixState("STRAFTAT.exe", "2026-12-28 19:39");
            Assert.True(state.HasRtssVrrCap);
            Assert.Equal(230, state.PrimaryCap);
            Assert.Equal("230 / 460 / 116 FPS", state.CapSummary);
            Assert.True(state.FixAppliedAfterLastRun);
        }
        finally
        {
            PcProfileManager.Initialize(prevGt, prevWs, string.IsNullOrWhiteSpace(prevProf) ? null : prevProf, prevIso);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
