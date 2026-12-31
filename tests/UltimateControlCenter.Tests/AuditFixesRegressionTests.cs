using System.Text;
using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class AuditFixesRegressionTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate ControlCenter repo root.");
    }

    [Fact]
    public void ShortcutRepair_UpdatesTargetWorkingDirectoryAndArguments_RoundTrip()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"ucc_lnk_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            string psExe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(psExe)) return;

            string lnkPath = Path.Combine(tmpDir, "TestGameToolsHook.lnk");
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return;

            dynamic sc = shell.CreateShortcut(lnkPath);
            sc.TargetPath = psExe;
            sc.WorkingDirectory = Environment.SystemDirectory;
            sc.Arguments = "-NoProfile -File \"LegacyRoot\\GameTools\\Toggle-Test.ps1\"";
            sc.Save();

            string newWorkDir = tmpDir;
            string newArgs = $"-NoProfile -File \"{Path.Combine(tmpDir, "Toggle-Test.ps1")}\"";
            bool ok = UniversalPlatformResolver.RepairWindowsShortcut(lnkPath, psExe, newWorkDir, newArgs);
            Assert.True(ok);

            var (target, wd, args) = UniversalPlatformResolver.InspectWindowsShortcut(lnkPath);
            Assert.Equal(psExe, target, ignoreCase: true);
            Assert.Equal(newWorkDir, wd, ignoreCase: true);
            Assert.Equal(newArgs, args);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void LocalDlcToggle_TogglesAllowedAddonFiles_AndStrictlyBlocksBinariesAndDrmFiles()
    {
        string tmpGameDir = Path.Combine(Path.GetTempPath(), $"ucc_dlc_toggle_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpGameDir);
        try
        {
            var svc = new DlcAndIntegrityService(new ProcessRunner());

            // 1) Allowed non-executable addon (.esp) toggles off -> .ucc_disabled and back on
            string addonFile = Path.Combine(tmpGameDir, "ExpansionQuestPack.esp");
            File.WriteAllText(addonFile, "addon-data");

            var disableRes = JsonSerializer.SerializeToElement(
                svc.ToggleInstalledLocalDlcFile("test_game", "ExpansionQuestPack.esp", enabled: false, gameDirOverride: tmpGameDir));
            Assert.True(disableRes.GetProperty("ok").GetBoolean());
            Assert.False(File.Exists(addonFile));
            Assert.True(File.Exists(addonFile + ".ucc_disabled"));

            var enableRes = JsonSerializer.SerializeToElement(
                svc.ToggleInstalledLocalDlcFile("test_game", "ExpansionQuestPack.esp", enabled: true, gameDirOverride: tmpGameDir));
            Assert.True(enableRes.GetProperty("ok").GetBoolean());
            Assert.True(File.Exists(addonFile));
            Assert.False(File.Exists(addonFile + ".ucc_disabled"));

            // 2) Store/DRM binaries, executables, and unlocker files are strictly refused
            foreach (string forbidden in new[] { "steam_api64.dll", "EOSSDK-Win64-Shipping.dll", "Game.exe", "cream_api.ini" })
            {
                File.WriteAllText(Path.Combine(tmpGameDir, forbidden), "binary");
                var blocked = JsonSerializer.SerializeToElement(
                    svc.ToggleInstalledLocalDlcFile("test_game", forbidden, enabled: false, gameDirOverride: tmpGameDir));
                Assert.False(blocked.GetProperty("ok").GetBoolean());
                Assert.True(blocked.GetProperty("blockedBySafetyPolicy").GetBoolean());
            }
        }
        finally
        {
            try { Directory.Delete(tmpGameDir, true); } catch { }
        }
    }

    [Fact]
    public async Task AiHybridRouter_AutoFallsBackToZeroKeyCloudTurbo_WhenLocalAiUnloaded()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"ucc_router_fb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tmp, "ControlCenter"));
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProf = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;
        try
        {
            PcProfileManager.Initialize(tmp, tmp, Path.Combine(tmp, "pc-profile.json"), isolatedMode: true);
            var router = new AiHybridRouterAndVisionService(new ProcessRunner());

            using var cfgDoc = JsonDocument.Parse("""
            {
                "routingMode": "auto_hybrid",
                "cloudRoutingEnabled": false,
                "autoFallbackToCloudTurboWhenLocalUnloaded": true
            }
            """);
            router.UpdateConfig(cfgDoc.RootElement);

            // Even with CloudRoutingEnabled=false and zero manual room token, when local llama-server is unloaded,
            // autoFallbackToCloudTurboWhenLocalUnloaded keeps Copilot alive via deterministic zero-key ucc_cloud_turbo!
            var routes = await router.ResolveOrderedTargetsAsync("chat", 18080, hasLocalLlamaReady: false);
            Assert.NotEmpty(routes);
            Assert.Equal("ucc_cloud_turbo", routes[0].ProviderId);
            Assert.Contains("/turbo/chat/completions", routes[0].ChatEndpointUrl);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(prevGt))
                PcProfileManager.Initialize(prevGt, prevWs, string.IsNullOrWhiteSpace(prevProf) ? null : prevProf, prevIso);
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void AuditCategoriesAD_FrontendAndWorkerWiringGuardrails()
    {
        string repo = FindRepoRoot();

        // 1) appStore.js: /api/undo/revert (no /api/undo/restore), custom_tweak_undo, all 10 popup categories, refreshTargets
        string appStore = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "stores", "appStore.js"));
        Assert.DoesNotContain("/api/undo/restore", appStore);
        Assert.Contains("/api/undo/revert", appStore);
        Assert.Contains("custom_tweak_undo", appStore);
        foreach (string cat in new[] { "path_healed", "vram_unloaded", "storage_thermal", "portable_sync" })
            Assert.Contains(cat, appStore);

        // 2) FriendsPartyView.vue: LiveKit SFU + per-peer WebRTC map (no single '__room__' peer connection bug)
        string friendsVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "FriendsPartyView.vue"));
        Assert.Contains("livekit-client", friendsVue);
        Assert.DoesNotContain("getOrCreatePeerConn('__room__')", friendsVue);
        Assert.Contains("/api/party/pending-uri", friendsVue);

        string shell = File.ReadAllText(Path.Combine(repo, "src", "Program.cs"));
        int pause = shell.IndexOf("private void PauseWebViewRecovery", StringComparison.Ordinal);
        int init = shell.IndexOf("private async Task InitOrRecreateWebViewAsync", StringComparison.Ordinal);
        Assert.True(pause >= 0 && init > pause);
        Assert.Contains("_wvWatchdog.Stop()", shell[pause..init]);
        Assert.Contains("_wvReady = false", shell[pause..init]);
        Assert.Contains("browser.Click +=", shell[pause..init]);
        Assert.DoesNotContain("LaunchDetached", shell[init..shell.IndexOf("protected override void WndProc", init, StringComparison.Ordinal)]);

        // 3) GameStudioModal.vue: ownedDlcs Paradox binding, anticheat tab target, Advanced OptiScaler & local DLC toggle
        string studioVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "GameStudioModal.vue"));
        Assert.Contains("ownedDlcs", studioVue);
        Assert.Contains("'anticheat'", studioVue);
        Assert.Contains("/api/games/optiscaler-advanced", studioVue);
        Assert.Contains("await reviewFiles(", studioVue);
        string dlcActions = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "composables", "dlcActions.js"));
        Assert.Contains("/api/dlc-integrity/toggle-local-dlc", dlcActions);
        Assert.Contains("preview: true", dlcActions);
        Assert.Contains("token: plan.token", dlcActions);

        // 4) Jukebox + Karaoke live instrumental switcher & filePath preservation
        string jukeboxJs = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "composables", "useJukebox.js"));
        Assert.Contains("switchCurrentTrackStem", jukeboxJs);
        Assert.Contains("filePath", jukeboxJs);

        // 5) Worker hot-config security lockdown + scoped friend token table
        string workerJs = File.ReadAllText(Path.Combine(repo, "cloud-relay", "worker.js"));
        Assert.Contains("verifyHotConfigAdminToken", workerJs);
        Assert.Contains("CREATE TABLE IF NOT EXISTS friend_tokens", workerJs);

        // 6) Dedicated 7-Studio Universal Interactive Manual section (tab-manual + F1)
        string manualVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "InteractiveManualView.vue"));
        Assert.Contains("Try It Live Right From Here", manualVue);
        Assert.Contains("Universal Rig Matrix (Any PC)", manualVue);
        Assert.Contains("Step-by-Step Playbooks", manualVue);
        Assert.Contains("Interactive Keybind &amp; Controller Chord Tester", manualVue);
        Assert.Contains("Run Live Diagnostic Probe", manualVue);
        Assert.Contains("Bugs Solved &amp; Guardrails", manualVue);
        Assert.Contains("/api/diagnostics/self-test", manualVue);
        string appVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "App.vue"));
        Assert.Contains("'tab-manual': InteractiveManualView", appVue);
        Assert.Contains("e.key === 'F1'", appVue);

        // 7) Multi-shard GGUF download expander, Full System Prompt Override & KV-Cache-Safe AI flags
        Assert.NotEmpty(AiAssistantService.DefaultBaseSystemPrompt);
        var shards = AiAssistantService.ExpandMultiShardDownloadList(
            "Qwen4-35B-A3B-Uncensored-Heretic-v3-UD-IQ4_XS-00001-of-00002.gguf",
            "https://huggingface.co/OS-Software/Qwen4-35B-A3B-Uncensored-Heretic-v3-GGUF/resolve/main/Qwen4-35B-A3B-Uncensored-Heretic-v3-UD-IQ4_XS-00001-of-00002.gguf");
        Assert.Equal(2, shards.Count);
        Assert.Equal("Qwen4-35B-A3B-Uncensored-Heretic-v3-UD-IQ4_XS-00002-of-00002.gguf", shards[1].ShardFileName);
        Assert.EndsWith("-00002-of-00002.gguf", shards[1].ShardUrl);
    }

    [Fact]
    public void SupersededAiModels_PreservesActiveWhisperLargeInLegacyFolderAndFlagsOnlyBase()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"ucc_whisper_sup_{Guid.NewGuid():N}");
        string wDir = Path.Combine(tmp, "whisper");
        Directory.CreateDirectory(wDir);
        try
        {
            string baseBin = Path.Combine(wDir, "ggml-base.bin");
            string largeBin = Path.Combine(wDir, "ggml-large-v3-turbo-q5_0.bin");
            File.WriteAllBytes(baseBin, new byte[1024]);
            using (var fs = File.Create(largeBin)) fs.SetLength(120L * 1024 * 1024);

            var flagged = UniversalCleanupService.EnumerateSupersededLocalAiPaths(tmp);
            Assert.Contains(baseBin, flagged);
            Assert.DoesNotContain(wDir, flagged);
            Assert.DoesNotContain(largeBin, flagged);
        }
        finally
        {
            try { Directory.Delete(tmp, recursive: true); } catch { }
        }
    }

    [Fact]
    public void WholePcMaximumPerformanceDefaults_AntiEcoQosTimerAndParallelismVerified()
    {
        // 1) Reversible session boosts are separate from persistent PC and GPU locks.
        var eqCfg = new EqCinemaWatcherConfig();
        Assert.False(eqCfg.LockMaxPerformancePowerPlan);
        Assert.Equal(UniversalPlatformResolver.IsDualCcdAsymmetricX3dProcessor()?"balanced":"ultimate", eqCfg.LockedPowerPlanTarget);
        Assert.False(eqCfg.LockGpuTuned24x7);
        Assert.Equal(!UniversalPlatformResolver.IsModernCppcProcessor(), eqCfg.CpuMinState100PctWhenLocked);
        Assert.True(eqCfg.BoostActiveGameCpuAndTimer);

        // 2) Win32 user-mode HighQoS (Anti-EcoQoS) must apply cleanly to the active process
        Assert.True(UniversalPlatformResolver.DisableProcessEcoQosAndBoostCurrentProcess());

        // 3) 1 ms High-Precision Multimedia Timer toggles cleanly ON and OFF
        try
        {
            UniversalPlatformResolver.SetHighPrecisionMultimediaTimer(true);
            Assert.True(UniversalPlatformResolver.IsHighPrecisionTimerActive);
        }
        finally
        {
            UniversalPlatformResolver.SetHighPrecisionMultimediaTimer(false);
        }
        Assert.False(UniversalPlatformResolver.IsHighPrecisionTimerActive);

        // 4) Heavy compute worker & kernel anti-cheat safety classifiers + multi-core thread scaling
        Assert.True(UniversalPlatformResolver.IsHeavyComputeWorkerBinary(Path.Combine(Path.GetTempPath(), "llama-server.exe")));
        Assert.True(UniversalPlatformResolver.IsHeavyComputeWorkerBinary("7z.exe"));
        Assert.True(UniversalPlatformResolver.IsHeavyComputeWorkerBinary("ffmpeg"));
        Assert.False(UniversalPlatformResolver.IsHeavyComputeWorkerBinary("notepad.exe"));

        Assert.True(UniversalPlatformResolver.HasActiveKernelAntiCheat(new[] { "steam", "EasyAntiCheat_EOS" }));
        Assert.False(UniversalPlatformResolver.HasActiveKernelAntiCheat(new[] { "steam", "Cyberpunk2077" }));

        var (phys, logical) = UniversalPlatformResolver.GetOptimalComputeThreadCounts();
        Assert.True(phys >= 2 && logical >= phys);
        Assert.True(UniversalPlatformResolver.GetOptimalIoParallelism(null, yieldToActiveGame: false) >= 8);

        // 5) Multi-Rig Friend-PC Hardware Blueprint Verification (Owner Rig, Dual-CCD X3D + RTX 4090, Friend Radeon, Intel SpeedShift, Arc, Unplugged Laptop)
        var ownerBp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(
            "AMD Ryzen 5 7600X 6-Core Processor", "AMD Radeon RX 6950 XT", 32, hasBatteryOverride: false, onBatteryOverride: false);
        Assert.True(ownerBp.IsOwner6950XtSilicon);
        Assert.False(ownerBp.IsDualCcdAsymmetricX3D);
        Assert.True(ownerBp.IsModernCppcOrSpeedShift);
        Assert.Equal("ultimate", ownerBp.TargetPowerPlan);
        Assert.True(ownerBp.UnparkAllCores);
        Assert.Equal(5, ownerBp.MinProcessorStatePct);
        Assert.False(ownerBp.RecommendedHagsEnabled); // RDNA 2 keeps HAGS off

        var dualX3dRtx40 = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(
            "AMD Ryzen 9 7950X3D 16-Core Processor", "NVIDIA GeForce RTX 4090", 64, hasBatteryOverride: false, onBatteryOverride: false);
        Assert.True(dualX3dRtx40.IsDualCcdAsymmetricX3D);
        Assert.Equal("balanced", dualX3dRtx40.TargetPowerPlan);
        Assert.False(dualX3dRtx40.UnparkAllCores); // Must leave Core Parking ON for 3D V-Cache CCD1 parking!
        Assert.True(dualX3dRtx40.KeepGameBarPresenceWriter);
        Assert.True(dualX3dRtx40.RecommendedHagsEnabled);
        Assert.True(dualX3dRtx40.AutoEnableHagsInAdmin); // Mandatory for DLSS 3/4 Frame Generation!

        var friendRadeon = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(
            "AMD Ryzen 7 7800X3D 8-Core Processor", "AMD Radeon RX 7800 XT", 32, hasBatteryOverride: false, onBatteryOverride: false);
        Assert.False(friendRadeon.IsOwner6950XtSilicon); // Never run 6950 XT 347W OC curve on friend Radeon!
        Assert.False(friendRadeon.IsDualCcdAsymmetricX3D); // Single-CCD 7800X3D safely uses Ultimate + 100% Unpark!
        Assert.Equal("ultimate", friendRadeon.TargetPowerPlan);
        Assert.True(friendRadeon.RecommendedHagsEnabled);

        var intel10thGen = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(
            "Intel(R) Core(TM) i7-10700K CPU @ 3.80GHz", "NVIDIA GeForce RTX 3070", 16, hasBatteryOverride: false, onBatteryOverride: false);
        Assert.True(intel10thGen.IsModernCppcOrSpeedShift); // 10th Gen Intel SpeedShift detected!
        Assert.Equal(5, intel10thGen.MinProcessorStatePct);
        Assert.Equal(12288, intel10thGen.RecommendedPagefileInitialMb);

        var unpluggedLaptop = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(
            "AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", "AMD Radeon 780M Graphics", 16, hasBatteryOverride: true, onBatteryOverride: true);
        Assert.Equal("battery_preserved", unpluggedLaptop.TargetPowerPlan);
        Assert.False(unpluggedLaptop.UnparkAllCores);

        var lowDiskPf = UniversalPlatformResolver.ComputeOptimalPagefileSizesMb(32, 60.0);
        Assert.False(lowDiskPf.Eligible); // Refuses to relocate pagefile onto drives with < 80 GB free
    }

    [Fact]
    public void UnifiedPerformanceLabAndDriversSeparation_BeforeAfterScientificComparatorVerified()
    {
        // 1) 15s Warmup Trim strips early menu/shader spikes when session >= 30s
        var rawFrames = new List<double>();
        for (int i = 0; i < 60; i++) rawFrames.Add(250.0); // 15s of heavy 4 FPS loading spikes
        for (int i = 0; i < 2000; i++) rawFrames.Add(8.33); // ~16.6s of smooth 120 FPS gameplay
        var trimmed = GameMetricsOverlayService.TrimWarmupFrames(rawFrames, 15.0, out bool wasTrimmed);
        Assert.True(wasTrimmed);
        Assert.True(trimmed.Count <= 2010 && trimmed.Average() < 10.0);

        // 2) Scientific Before/After Game Session Comparator: Verified Faster & Smoother vs VRR-Capped Smoothness vs Regression
        var before = new GamePerfSession
        {
            SessionId = "base01", Label = "Baseline", AvgFps = 100.0, Low1Fps = 72.0, Low01Fps = 55.0,
            AvgFrameMs = 10.0, P99Ms = 16.5, StuttersPerMin = 4.2, AvgGpuPower = 310, FpsPerWatt = 0.323,
            PeakGpuHotSpot = 88, GpuProfile = "Quiet", PowerPlan = "Balanced", Resolution = "3840×2160",
            RefreshHz = 240, RtssVrrCap = 230, TopBgProcesses = new List<string> { "firefox (600 MB)" }
        };
        var afterFaster = new GamePerfSession
        {
            SessionId = "opt02", Label = "Optimized", AvgFps = 118.5, Low1Fps = 94.0, Low01Fps = 79.0,
            AvgFrameMs = 8.44, P99Ms = 11.1, StuttersPerMin = 0.4, AvgGpuPower = 335, FpsPerWatt = 0.354,
            PeakGpuHotSpot = 86, GpuProfile = "Tuned", PowerPlan = "Ultimate Performance", Resolution = "3840×2160",
            RefreshHz = 240, RtssVrrCap = 230, HighQosAnd1MsTimer = true
        };
        var cmpWin = System.Text.Json.JsonSerializer.SerializeToElement(
            PerformanceBenchmarkLabService.CompareTwoGameSessionsCore("Cyberpunk2077.exe", "Cyberpunk 2077", before, afterFaster));
        Assert.Equal("Verified Faster & Smoother", cmpWin.GetProperty("verdictBadge").GetString());
        Assert.False(cmpWin.GetProperty("regressed").GetBoolean());

        // VRR-Capped comparison: both runs at 229.5 FPS on a 230 FPS VRR cap, but 1% Low improved from 140 -> 198 FPS!
        var cappedA = new GamePerfSession { SessionId = "capA", AvgFps = 229.2, Low1Fps = 142.0, P99Ms = 9.2, Resolution = "3840×2160", RtssVrrCap = 230 };
        var cappedB = new GamePerfSession { SessionId = "capB", AvgFps = 229.8, Low1Fps = 198.0, P99Ms = 5.4, Resolution = "3840×2160", RtssVrrCap = 230 };
        var cmpCap = System.Text.Json.JsonSerializer.SerializeToElement(
            PerformanceBenchmarkLabService.CompareTwoGameSessionsCore("DoomEternal.exe", "DOOM Eternal", cappedA, cappedB));
        Assert.True(cmpCap.GetProperty("bothPinnedAtVrrCap").GetBoolean());
        Assert.Equal("Smoother 1% Lows at VRR Cap", cmpCap.GetProperty("verdictBadge").GetString());

        // Regression detection: 1% Low drops from 94 -> 76 FPS (-19%)
        var regressedRun = new GamePerfSession { SessionId = "reg03", AvgFps = 112.0, Low1Fps = 76.0, P99Ms = 17.8, StuttersPerMin = 6.5, Resolution = "3840×2160", RtssVrrCap = 230 };
        var cmpReg = System.Text.Json.JsonSerializer.SerializeToElement(
            PerformanceBenchmarkLabService.CompareTwoGameSessionsCore("Cyberpunk2077.exe", "Cyberpunk 2077", afterFaster, regressedRun));
        Assert.True(cmpReg.GetProperty("regressed").GetBoolean());
        Assert.Equal("Regression Detected", cmpReg.GetProperty("verdictBadge").GetString());

        // Short <15s splash-screen quit stub must NEVER trigger a false Regression Detected alert!
        var splashQuit = new GamePerfSession { SessionId = "splash4s", DurationSec = 4.5, AvgFps = 53.2, Low1Fps = 2.1, P99Ms = 73.7 };
        var cmpSplash = System.Text.Json.JsonSerializer.SerializeToElement(
            PerformanceBenchmarkLabService.CompareTwoGameSessionsCore("SOR4.exe", "SOR4", afterFaster, splashQuit));
        Assert.False(cmpSplash.GetProperty("regressed").GetBoolean());
        Assert.Contains("<15s", cmpSplash.GetProperty("verdictBadge").GetString() ?? "");

        // 3) UI Guardrails: Performance & Benchmarks separated from Drivers & System Updates (tab-drivers)
        string repo = FindRepoRoot();
        string appVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "App.vue"));
        Assert.Contains("'tab-drivers': DriversSystemUpdatesView", appVue);
        string sidebarVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "SidebarNav.vue"));
        Assert.Contains("tab-drivers", sidebarVue);
        Assert.Contains("Performance & Benchmarks", sidebarVue);
        Assert.True(File.Exists(Path.Combine(repo, "ui-src", "src", "components", "PerformanceBenchmarkLabPanel.vue")));
        Assert.True(File.Exists(Path.Combine(repo, "ui-src", "src", "views", "DriversSystemUpdatesView.vue")));
    }
}
