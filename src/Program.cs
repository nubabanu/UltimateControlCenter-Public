using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using UltimateControlCenter.Endpoints;
using UltimateControlCenter.Services;

namespace UltimateControlCenter;

internal static class Program
{
    private const string MutexName = @"Local\UltimateControlCenter_SingleInstance_Mutex";
    private const string ShowEventName = @"Local\UltimateControlCenter_ShowWindow_Event";

    internal static (string MutexName, string ShowEventName) ResolveSingleInstanceNames(bool isolatedTest, int fixedPort)
    {
        bool useScoped = isolatedTest;
        if (useScoped)
        {
            string suffix = fixedPort > 0 ? fixedPort.ToString() : Environment.ProcessId.ToString();
            return ($@"Local\UltimateControlCenter_Isolated_{suffix}", $@"Local\UltimateControlCenter_ShowWindow_{suffix}");
        }
        return (MutexName, ShowEventName);
    }

    internal static int ActiveLoopbackPort { get; private set; }
    internal static bool EnableHostFeatures { get; private set; }

    internal static string ResolveWebView2UserDataFolder(string gameToolsDir, bool portableUsbMode, int port, bool enableHostFeatures = false)
    {
        if (portableUsbMode)
            return Path.Combine(Path.GetTempPath(), "UCC-Portable-WebView2", Environment.ProcessId.ToString());
        return Path.Combine(gameToolsDir, "ControlCenter", "WebView2Data");
    }

    internal static bool ShouldSkipHostBootSideEffects(bool noBootSideEffectsArg, bool isolatedTest, bool enableHostFeatures = false)
    {
        return noBootSideEffectsArg || isolatedTest;
    }


    [STAThread]
    static void Main(string[] args)
    {
        StartupTimeline.Mark("Managed entry");
        bool headlessTest = args.Any(a => a.Equals("--headless-server", StringComparison.OrdinalIgnoreCase));
        bool noBootSideEffectsArg = args.Any(a => a.Equals("--no-boot-side-effects", StringComparison.OrdinalIgnoreCase));
        bool isolatedTest = args.Any(a => a.Equals("--isolated-test", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--isolated-portable", StringComparison.OrdinalIgnoreCase));
        bool enableHostFeatures = args.Any(a => a.Equals("--enable-host-features", StringComparison.OrdinalIgnoreCase));
        EnableHostFeatures = enableHostFeatures;
        bool noBootSideEffects = ShouldSkipHostBootSideEffects(noBootSideEffectsArg, isolatedTest, enableHostFeatures);
        noBootSideEffects |= headlessTest;
        PcProfileManager.SuppressHosting = isolatedTest || noBootSideEffects;
        bool startMinimized = args.Any(a => a.Equals("--start-minimized", StringComparison.OrdinalIgnoreCase)
            || a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        bool shadowReadOnlyCatalog = false;
        int fixedPort = 0;
        string? gameToolsArg = null;
        string? workspaceArg = null;
        string? profileArg = null;
        string? incomingProtocolUri = args.FirstOrDefault(a =>
            a.StartsWith("ucc-party://", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("ucc-pack://", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("ucc-cloud://", StringComparison.OrdinalIgnoreCase));
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--port" && int.TryParse(args[i + 1], out int p)) fixedPort = p;
            else if (args[i] == "--gametools-dir") gameToolsArg = args[i + 1];
            else if (args[i] == "--workspace-dir") workspaceArg = args[i + 1];
            else if (args[i] == "--profile") profileArg = args[i + 1];
        }

        // Initialize portable PC profile BEFORE any service static fields read ProcessRunner.GameToolsDir
        string settingsRoot = PcProfileManager.ResolveGameToolsRoot(gameToolsArg, isolatedTest);
        bool safeMode = MaintenanceCenter.IsSafeLaunch(args, settingsRoot);
        string pendingUriFile = Path.Combine(settingsRoot, "ControlCenter", "pending-protocol-uri.txt");
        if (!safeMode && !string.IsNullOrWhiteSpace(incomingProtocolUri) && !isolatedTest)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pendingUriFile)!);
                File.WriteAllText(pendingUriFile, incomingProtocolUri.Trim(), new System.Text.UTF8Encoding(false));
            }
            catch { }
        }

        var (instanceMutexName, instanceShowEventName) = ResolveSingleInstanceNames(isolatedTest, fixedPort);
        bool waitExistingExit = args.Any(a => a.Equals("--wait-existing-exit", StringComparison.OrdinalIgnoreCase));
        Mutex? mutex = new Mutex(true, instanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance && waitExistingExit && !headlessTest)
        {
            // Clean handoff when relaunching elevated: wait up to 5s for the non-elevated instance to release the mutex
            try
            {
                if (mutex.WaitOne(5000))
                    isFirstInstance = true;
            }
            catch (AbandonedMutexException)
            {
                isFirstInstance = true;
            }
        }
        if (!isFirstInstance && !headlessTest)
        {
            // Retry briefly in case the existing instance is still finishing initial startup before creating ShowEvent
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    using var evt = EventWaitHandle.OpenExisting(instanceShowEventName);
                    evt.Set();
                    break;
                }
                catch
                {
                    Thread.Sleep(200);
                }
            }
            try { mutex.Dispose(); } catch { }
            return;
        }

        // Queue a second click while startup work is still in progress.
        using var showEvent=new EventWaitHandle(false,EventResetMode.AutoReset,headlessTest?null:instanceShowEventName);
        if (safeMode)
            PcProfileManager.PrepareRecovery(settingsRoot, isolatedTest);
        else
            PcProfileManager.Initialize(gameToolsArg, workspaceArg, profileArg, isolatedTest, shadowReadOnlyCatalog);
        SubsystemFaultBus.InstallGlobalTraps();
        StartupTimeline.Mark("Profile loaded");
        if (!safeMode && !noBootSideEffects) UniversalPlatformResolver.DisableProcessEcoQosAndBoostCurrentProcess();

        if (safeMode)
        {
            try { MaintenanceCenter.RunRecovery(headlessTest); }
            finally
            {
                if (isFirstInstance) mutex.ReleaseMutex();
                mutex.Dispose();
            }
            return;
        }

        // iGPU pinning is now evaluated after UserCustomizationAndRulesService loads so BootPinUccToIgpu is respected!

        int port = fixedPort > 0 ? fixedPort : FindFreeLoopbackPort();
        ActiveLoopbackPort = port;
        string sessionToken = Guid.NewGuid().ToString("N");

        var webApp = BuildLocalWebServer(port, sessionToken, headlessTest || isolatedTest);
        webApp.StartAsync().GetAwaiter().GetResult();
        StartupTimeline.Mark("Local API ready");

        var runner = webApp.Services.GetRequiredService<ProcessRunner>();
        var hwTv = webApp.Services.GetRequiredService<HardwareAndTvService>();
        var audioMic = webApp.Services.GetRequiredService<AudioAndMicService>();
        var gamesCoop = webApp.Services.GetRequiredService<GamesCoopAndOverlaysService>();
        var musicQobuz = webApp.Services.GetRequiredService<MusicAndQobuzService>();
        var autoOpt = webApp.Services.GetRequiredService<AutoOptimizerAndNotificationsService>();
        var hdrGuard = webApp.Services.GetRequiredService<HdrGuardAndModUpdaterService>();
        var autoAudio = webApp.Services.GetRequiredService<AudioAutomationAndRemoteService>();
        var occSvc = webApp.Services.GetRequiredService<OccasionsAndEncyclopediaService>();
        var achPopups = webApp.Services.GetRequiredService<AchievementPopupOverlayService>();
        var watchers = webApp.Services.GetRequiredService<NativeAutomationWatchersService>();
        var gameOverlay = webApp.Services.GetRequiredService<GameMetricsOverlayService>();
        _ = webApp.Services.GetRequiredService<GameAutoDiagnosticsService>(); // attaches auto before/after fix verifier
        var perfBenchLab = webApp.Services.GetRequiredService<PerformanceBenchmarkLabService>();
        var nativeRouter = webApp.Services.GetRequiredService<NativeAudioRouterService>();
        nativeRouter.AttachWatchers(watchers);
        var metaEnrich = webApp.Services.GetRequiredService<MetadataEnrichmentService>();
        var tasteSpace = webApp.Services.GetRequiredService<TasteDiscoveryAndSpaceService>();
        var tvSvc = webApp.Services.GetRequiredService<TvSeriesService>();
        var cinemaSys = webApp.Services.GetRequiredService<CinemaAndSystemService>();
        var universalMusic = webApp.Services.GetRequiredService<CollectionsAndMusicDlService>();
        var pcgwSvc = webApp.Services.GetRequiredService<OptimizedGuideImportAndPcgwService>();
        var coupleTaste = webApp.Services.GetRequiredService<CoupleTasteEngineV2>();
        var selfDoctor = webApp.Services.GetRequiredService<SystemCrashAndSelfDoctorService>();
        var liveBist = webApp.Services.GetRequiredService<LiveSubsystemBistService>();
        var workbench = webApp.Services.GetRequiredService<SelfTroubleshootingWorkbenchService>();
        liveBist.AttachRuntimeContext(selfDoctor, port, sessionToken, headlessTest || isolatedTest);
        selfDoctor.AttachLiveBist(liveBist, achPopups, watchers);
        SubsystemFaultBus.OnFaultRecorded += rf =>
        {
            runner.Log("Fault Bus", $"[{rf.Subsystem}] {rf.Operation}: {rf.ExceptionType} — {rf.Message}", rf.Hint, true);
            selfDoctor.InvalidateCache();
        };
        SubsystemFaultBus.OnAutoHealRecorded += ah =>
        {
            runner.Log("Auto-Heal", $"[{ah.Subsystem}] {ah.Message}");
            selfDoctor.InvalidateCache();
        };
        var playniteParity = webApp.Services.GetRequiredService<PlayniteParityService>();
        var hydraParity = webApp.Services.GetRequiredService<HydraParityService>();
        var dlcIntegrity = webApp.Services.GetRequiredService<DlcAndIntegrityService>();
        var gameUpdater = webApp.Services.GetRequiredService<UniversalGameUpdaterService>();
        var hydraSteam = webApp.Services.GetRequiredService<HydraAndSteamService>();
        var dlTracker = webApp.Services.GetRequiredService<DownloadsTrackerService>();
        var pinnedOverlay = webApp.Services.GetRequiredService<PinnedOverlayWindowsService>();
        var steamParity = webApp.Services.GetRequiredService<SteamParityService>();
        var friendsParty = webApp.Services.GetRequiredService<FriendsAndPartyService>();
        var drmFreeMp = webApp.Services.GetRequiredService<DrmFreeMultiplayerService>();
        var userCustom = webApp.Services.GetRequiredService<UserCustomizationAndRulesService>();
        var companionSetup = webApp.Services.GetRequiredService<CompanionSetupService>();
        companionSetup.AttachUserCustomization(userCustom);
        companionSetup.AttachHardwareService(hwTv);
        var universalAutoOpt = webApp.Services.GetRequiredService<UniversalAutoOptimizerService>();
        var aiHybridRouter = webApp.Services.GetRequiredService<AiHybridRouterAndVisionService>();
        var sentryUpdater = webApp.Services.GetRequiredService<SentryTelemetryAndUpdaterService>();
        var householdProfiles = webApp.Services.GetRequiredService<HouseholdProfilesService>();
        var cloudPartySync = webApp.Services.GetRequiredService<CloudPartyAndSyncService>();
        sentryUpdater.AttachCloudParty(cloudPartySync);
        var wave3Packs = webApp.Services.GetRequiredService<Wave3PartyPacksAndStreamingService>();
        wave3Packs.AttachLocalLoopbackContext(port, sessionToken);
        var wave4Svc = webApp.Services.GetRequiredService<Wave4SemanticMediaAndHardwareService>();
        var wave5Svc = webApp.Services.GetRequiredService<Wave5CloudPerksAndEcosystemService>();
        var wave7Svc = webApp.Services.GetRequiredService<Wave7PortabilityAndSelfHealingService>();
        var mobileRemoteVoice = webApp.Services.GetRequiredService<MobileRemoteAndVoiceAlertsService>();
        mobileRemoteVoice.AttachCloudParty(cloudPartySync);
        mobileRemoteVoice.AttachWave5Perks(wave5Svc);
        aiHybridRouter.AttachCloudPartyAndGameContext(
            () =>
            {
                var c = cloudPartySync.GetRelayCredentials();
                return (c.PrimaryRelay, c.RoomId, c.RoomToken);
            },
            () => gameOverlay.GetLiveSnapshot().IsGameActive);
        var mediaDealsBridge = webApp.Services.GetRequiredService<MediaBridgeAndDealsService>();
        var liveEventBus = webApp.Services.GetRequiredService<LiveEventBusService>();
        var liveLibHwWatcher = webApp.Services.GetRequiredService<LiveLibraryAndHardwareWatcherService>();
        _ = webApp.Services.GetRequiredService<UniversalSmartTvAndCastService>();
        liveEventBus.AttachRuntimeBridges(gameOverlay, mediaDealsBridge);
        var aiAssistant = webApp.Services.GetRequiredService<AiAssistantService>();
        aiAssistant.AttachCloudParty(cloudPartySync);
        var aiOsControl = webApp.Services.GetRequiredService<AiOsAndDeviceControlService>();
        aiAssistant.AttachHybridRouter(aiHybridRouter);
        aiHybridRouter.AttachLocalLlamaResolver(() => aiAssistant.GetLocalLlamaServerStatus());
        var pcPilot = webApp.Services.GetRequiredService<PcPilotService>();
        mobileRemoteVoice.AttachPcPilot(pcPilot);
        aiHybridRouter.OnAiSpanRecorded += (op, prov, ms, ok, msg) =>
            sentryUpdater.RecordSpanOrFault("ai_span", op, prov, ms, ok, msg);
        SubsystemFaultBus.OnFaultRecorded += rf =>
        {
            sentryUpdater.RecordSpanOrFault("crash_fault", rf.Operation, rf.Subsystem, 0, false, $"{rf.ExceptionType}: {rf.Message}");
            if (!isolatedTest)
            {
                LiveEventBus.Emit(
                    category: "error_warning",
                    title: $"Background Fault: {rf.Subsystem}",
                    summary: $"{rf.Operation}: {rf.Message}",
                    severity: "error",
                    refreshTargets: new[] { "dashboard" },
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-doctor", SubTab = "doctor", Label = "Inspect in Doctor" },
                    source: rf.Subsystem);
            }
        };
        friendsParty.AttachMobileAndCloudServices(mobileRemoteVoice, cloudPartySync);
        mobileRemoteVoice.AttachServices(hwTv, audioMic, gameOverlay, occSvc, hdrGuard, steamParity, hydraParity, aiAssistant, companionSetup, achPopups, port, friendsParty.ActualBoundP2pPort);
        mobileRemoteVoice.AttachFriendsParty(friendsParty);
        var devCtrl = webApp.Services.GetRequiredService<DeviceControlAndDiagnosticsService>();
        devCtrl.AttachOverlayService(gameOverlay);
        mediaDealsBridge.AttachServices(universalMusic, musicQobuz, tasteSpace, householdProfiles, achPopups);
        householdProfiles.AttachTasteSpace(tasteSpace);
        cloudPartySync.OnSyncFilesRestored += _ =>
        {
            try { userCustom.ReloadFromDisk(); } catch { }
            try { hydraParity.ReloadSaveSnapshotsFromDisk(); } catch { }
        };
        AchievementPopupOverlayService.SoundConfigChangedStatic += (style, vol) => mediaDealsBridge.SyncFromAchievementPopupConfig(style, vol);

        // Live Event Triggers -> Away Alerts (with cooldown & per-trigger toggles) + Event Sound Themes + Real-Time LiveEventBus Popups
        dlTracker.DownloadCompleted += (title, path) =>
        {
            string dom = liveLibHwWatcher.HandleCompletedDownloadImmediately(title, path);
            var targets = new List<string> { "downloads", "quickhub" };
            if (dom != "downloads") targets.Add(dom);
            LiveEventBus.Emit(
                category: "download_finished",
                title: $"Download Finished: {title}",
                summary: $"Saved cleanly to {path} & added to library",
                severity: "success",
                details: new[] { $"File: {title}", $"Location: {path}", $"Refreshed: {string.Join(", ", targets)}" },
                refreshTargets: targets,
                jumpTarget: LiveEventBus.BuildJumpForDomain(dom),
                source: "Downloads",
                soundSlot: "download_complete");
            if (!headlessTest && !isolatedTest)
            {
                _ = mobileRemoteVoice.NotifyRigEventAsync("download_complete", "Download Complete", $"Finished downloading: {title}");
                if (dom is "cinema" or "tv")
                {
                    _ = Task.Run(async () =>
                    {
                        try { await cinemaSys.TriggerJellyfinLibraryRefreshAsync(); } catch { }
                        try { await cinemaSys.TriggerKodiLibraryScanAsync(); } catch { }
                    });
                }
            }
        };
        gameUpdater.UnifiedUpdateCompleted += summary =>
        {
            gamesCoop.InvalidateGamesCache();
            tasteSpace.InvalidateEnrichedCaches();
            LiveEventBus.Emit(
                category: "download_finished",
                title: "Game Updates Finished",
                summary: summary,
                severity: "success",
                details: new[] { summary, "Auto-refreshed Games Library & Update Center" },
                refreshTargets: new[] { "downloads", "updates", "games", "quickhub" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-games", Label = "Open Games" },
                source: "Game Updater",
                soundSlot: "download_complete");
            if (!headlessTest && !isolatedTest)
                _ = mobileRemoteVoice.NotifyRigEventAsync("game_update", "Game Updates Finished", summary);
        };
        occSvc.OccasionExecuted += title =>
        {
            LiveEventBus.Emit(
                category: "scene_autotune",
                title: $"Scene Applied: {title}",
                summary: $"Activated occasion scene '{title}' and synced display/audio/GPU state.",
                severity: "success",
                refreshTargets: new[] { "dashboard", "audio", "perf" },
                undo: new LiveEventUndoAction { Kind = "undo_last_switch", Label = "Undo Scene" },
                source: "Occasion Scenes",
                soundSlot: "scene_switch");
        };
        if (!headlessTest && !isolatedTest)
        {
            gameOverlay.ThermalSampleObserved += (appName, gpuHotC, cpuC) =>
            {
                double peak = Math.Max(gpuHotC, cpuC);
                if (mobileRemoteVoice.ShouldTriggerRigAlert("thermal_spike", peak))
                {
                    LiveEventBus.Emit(
                        category: "error_warning",
                        title: "High Temperature Alert",
                        summary: $"{appName}: GPU Hot Spot {gpuHotC:0.#}°C • CPU {cpuC:0.#}°C",
                        severity: "warn",
                        refreshTargets: new[] { "perf", "dashboard" },
                        jumpTarget: new LiveEventJumpTarget { Tab = "tab-perf", Label = "Open Telemetry" },
                        source: "Thermal Watch",
                        soundSlot: "thermal_alert");
                    _ = mobileRemoteVoice.NotifyRigEventAsync("thermal_spike", "High Temperature Alert",
                        $"{appName}: GPU Hot Spot {gpuHotC:0.#}°C • CPU {cpuC:0.#}°C", peak);
                }
            };
            cloudPartySync.OnFriendOnlineOrInviteEvent += (kind, msg) =>
            {
                LiveEventBus.Emit(
                    category: "scene_autotune",
                    title: kind == "watch_invite" ? "Watch Party Started" : "Friend Online",
                    summary: msg,
                    severity: "info",
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-friends", Label = "Open Party Hub" },
                    source: "Cloud Party",
                    soundSlot: "friend_online");
                _ = mobileRemoteVoice.NotifyRigEventAsync(kind == "watch_invite" ? "watch_party_invite" : "friend_online",
                    kind == "watch_invite" ? "Watch Party Started" : "Friend Online", msg);
            };
        }
        universalAutoOpt.AttachLibraryServices(tasteSpace, gamesCoop, playniteParity);
        gamesCoop.AttachUniversalAutoOptimizer(universalAutoOpt);
        audioMic.AttachIntentionalSwitchNotifier(sec => universalAutoOpt.NotifyIntentionalAudioSwitch(sec));
        aiAssistant.AttachUniversalAutoOptimizer(universalAutoOpt);
        aiAssistant.AttachSelfDoctor(selfDoctor);
        aiAssistant.AttachTroubleshootingServices(liveBist, workbench);
        aiAssistant.AttachOsAndDeviceControl(aiOsControl);
        aiAssistant.AttachPlayniteParity(playniteParity);
        aiAssistant.AttachHydraSteam(hydraSteam);
        aiAssistant.AttachGameUpdater(gameUpdater);
        aiAssistant.AttachFriendsParty(friendsParty);
        aiAssistant.AttachUserCustomization(userCustom);
        aiAssistant.AttachMultiplayerAndDlc(drmFreeMp, dlcIntegrity);
        friendsParty.AttachServices(tasteSpace, cinemaSys, tvSvc, gameUpdater, hydraParity, steamParity, gameOverlay);
        drmFreeMp.AttachServices(tasteSpace, friendsParty, gameUpdater);
        workbench.AttachOptionalServices(tasteSpace, gamesCoop, gameUpdater, drmFreeMp);
        playniteParity.AttachServices(gamesCoop, tasteSpace, universalMusic, gameOverlay);
        playniteParity.AttachHydraParity(hydraParity);
        hydraParity.AttachServices(playniteParity, tasteSpace, hydraSteam, achPopups);
        hydraParity.AttachDownloadAndCustomServices(dlTracker, userCustom);
        cinemaSys.AttachPlaybackHardware(audioMic,hdrGuard);
        cinemaSys.AttachUserCustomization(userCustom);
        userCustom.AttachCinemaService(cinemaSys);
        hydraParity.AttachPostInstallOptimizer((name, dir, exe) =>
            universalAutoOpt.OptimizeSingleGameFolderOnDemand(name, dir, exe, "Hydra Vault", respectPolicyAndExclusions: true));
        dlcIntegrity.AttachServices(hydraSteam, tasteSpace);
        hydraSteam.AttachHydraParity(hydraParity);
        hydraSteam.AttachDownloadsTracker(dlTracker);
        dlTracker.AttachHydraParity(hydraParity);
        dlTracker.AttachUserCustomization(userCustom);
        tasteSpace.AttachUserCustomization(userCustom);
        tvSvc.AttachUserCustomization(userCustom);
        userCustom.AttachServices(hwTv, audioMic, occSvc, friendsParty, gameOverlay, watchers, autoAudio, playniteParity, metaEnrich, achPopups, companionSetup, hdrGuard);
        userCustom.AttachCloudAndWave5Services(cloudPartySync, wave5Svc);
        steamParity.AttachServices(tasteSpace, playniteParity, hydraSteam, hydraParity, gameOverlay, achPopups);
        achPopups.AchievementUnlocked += ev =>
        {
            if (!headlessTest && !isolatedTest)
                hydraParity.CaptureGameScreenshot(souvenirEvent: ev);
        };
        gamesCoop.AttachPlayniteParity(playniteParity);
        gamesCoop.AttachHydraParity(hydraParity);
        gamesCoop.AttachAudioService(audioMic);
        gamesCoop.AttachUniversalUpdater(gameUpdater);
        tasteSpace.AttachPlayniteParity(playniteParity);
        metaEnrich.AttachServices(tasteSpace, tvSvc, gamesCoop, cinemaSys, musicQobuz, universalMusic, pcgwSvc, webApp.Services.GetRequiredService<AchievementsAndJournalService>());
        tasteSpace.AttachMetadataEnrichment(metaEnrich);
        hydraSteam.AttachMetadataEnrichment(metaEnrich, tasteSpace);
        tvSvc.AttachMetadataEnrichment(metaEnrich);
        musicQobuz.AttachMetadataEnrichment(metaEnrich);
        universalMusic.AttachMetadataEnrichment(metaEnrich);
        tasteSpace.AttachCoupleTasteV2(coupleTaste);
        cinemaSys.AttachCoupleTasteV2(coupleTaste);
        tvSvc.AttachCoupleTasteV2(coupleTaste);
        coupleTaste.AttachServices(cinemaSys, tvSvc, tasteSpace, metaEnrich);
        coupleTaste.AttachGames(gamesCoop);
        achPopups.SetHeadlessMode(headlessTest);
        var devicesSvc = webApp.Services.GetRequiredService<DevicesAndHistoryService>();
        devicesSvc.AttachLiveDeviceServices(audioMic, hdrGuard);
        hwTv.AttachAudioService(audioMic);
        hwTv.AttachDevicesService(devicesSvc);
        hwTv.AttachGameOverlay(gameOverlay);
        hwTv.AttachUndoService(autoAudio);
        audioMic.AttachDevicesService(devicesSvc);
        audioMic.AttachUndoService(autoAudio);
        autoOpt.AttachUndoService(autoAudio);
        autoAudio.AttachOccasionRunner(occSvc.ExecuteOccasionAsync);
        wave4Svc.AttachServices(tasteSpace, tvSvc, musicQobuz, universalMusic, occSvc, cinemaSys, audioMic);
        wave4Svc.AttachCloudParty(cloudPartySync);
        cinemaSys.AttachWave4Semantic(wave4Svc);
        cinemaSys.AttachCloudPartyForSubtitles(cloudPartySync);
        wave4Svc.StartIdleModelAutoDownloadWatcher(
            isolatedTest || noBootSideEffects || headlessTest,
            () => gameOverlay.GetLiveSnapshot().IsGameActive);
        if (!headlessTest && !isolatedTest)
        {
            userCustom.AttachAwayAlertNotifier((title, msg) =>
                _ = mobileRemoteVoice.NotifyRigEventAsync("automation_rule", title, msg));
        }
        var periphEngine = webApp.Services.GetRequiredService<UniversalPeripheralEngineService>();
        watchers.AttachPeripheralEngine(periphEngine);
        wave7Svc.AttachServices(gameOverlay, cloudPartySync, gamesCoop, cinemaSys, tvSvc, dlTracker);
        wave7Svc.AttachOwnedChat(aiAssistant);
        wave7Svc.StartBackgroundGuardians(isolatedTest || noBootSideEffects || headlessTest);
        occSvc.AttachWave4Semantic(wave4Svc);
        autoOpt.AttachRuntimeLifecycleServices(gameOverlay, hdrGuard);
        autoOpt.LoadNotifPolicy(); // Ensure silent notification defaults on first boot
        if (!isolatedTest && !noBootSideEffects)
        {
            NativeAutomationWatchersService.EnsureRtssCapsTableSeeded();
        }
        if (!noBootSideEffects && !isolatedTest)
        {
            var svcFlags = userCustom.GetRawStateSnapshot().Services;
            // An unmarked Windows graphics preference may belong to the user.
            // Customization offers a separate confirmed reset. Startup never clears it.
            try
            {
                string exePath = Environment.ProcessPath ?? "";
                if (!string.IsNullOrEmpty(exePath))
                {
                    if (svcFlags.BootPinUccToIgpu)
                        UserCustomizationAndRulesService.ApplyUccIgpuPinRegistry(true);

                }
            }
            catch { }
            // Run boot audio/HDR health guards on a background MTA thread so MainShellForm appears immediately
            // (and CoreAudio enumeration never runs on the WinForms [STAThread]!).
            bool runRealtek = svcFlags.BootRealtekMultiStream;
            bool runSanitizer = svcFlags.BootAudioSanitizer;
            _ = Task.Run(() =>
            {
                try { universalAutoOpt.RunSilentBootUserModeOptimization(); } catch { }
                try { if (runRealtek) audioMic.EnsureRealtekMultiStreamEnabled(force: true); } catch { }
                try { if (runSanitizer) audioMic.SanitizeBootAudioHealthNonDestructive(); } catch { }
                try { if (hdrGuard.LoadNitsConfig().AutoHdrGuardOnBoot) hdrGuard.FixAllAutoHdrConflicts(quiet: true); } catch { }
            });
            if (metaEnrich.GetAutoEnrichOnStartup()) metaEnrich.ScheduleStartupAutoEnrich();
        }

        watchers.AttachPerGameAutoPilot(
            () => tasteSpace.GetEnrichedGames(false),
            () =>
            {
                var snap = gameOverlay.GetLiveSnapshot();
                return (snap.IsGameActive, snap.ActiveExe ?? "", snap.ActiveApp ?? "");
            },
            () => hwTv.GetCurrentGpuProfile(),
            async mode => { await hwTv.SetGpuProfileAsync(mode, fromAutomation: true); },
            audioMic.SetSessionCompatibility);

        string bootVer = SentryTelemetryAndUpdaterService.GetCurrentAppVersion();
        runner.Log("System", $"Ultimate Control Center v{bootVer} Online (http://127.0.0.1:{port}) [Profile: {PcProfileManager.Current.MachineName}]");
        if (!isolatedTest) FlightRecorder.RecordEvent("System", "AppStart", $"Ultimate Control Center v{bootVer} online ({(headlessTest ? "headless" : "desktop")})");

        // Pre-warm views & caches in the background ONLY when BootAutoPrewarmCaches is enabled (configurable in Customization Studio!)
        bool allowPrewarm = userCustom.GetRawStateSnapshot().Services.BootAutoPrewarmCaches;
        _ = Task.Run(async () =>
        {
            try
            {
                if (NativeAutomationWatchersService.IsAnyGameActiveStatic)
                    Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                if (!noBootSideEffects && !isolatedTest)
                {
                    ProcessRunner.CleanupStaleTempScripts();
                    try { await userCustom.ApplyBundledFriendOnboardingIfPresentAsync(); } catch { }
                }

                if (!isolatedTest && !headlessTest && !noBootSideEffects)
                {
                    // Opt-in Cloud Party Auto-Connect on boot
                    if (cloudPartySync.GetRawConfig().AutoConnectOnBoot && !cloudPartySync.IsConnected)
                    {
                        try { await cloudPartySync.ConnectCloudRoomAsync(); } catch { }
                    }
                    // Quiet first-boot owned Cloud Library sync (merges any extra public Steam / Legendary titles without requiring Playnite or a manual click)
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(8000);
                        try { await playniteParity.EnsureFirstBootBackgroundCloudSyncAsync(); } catch { }
                    });
                    // Opt-in Self-Updater Quiet Startup Check (honors Mode: notify | auto)
                    if (sentryUpdater.ShouldAutoCheckOnStartup())
                    {
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(12000);
                            try
                            {
                                var upd = await sentryUpdater.CheckForUpdateAsync();
                                if (upd.Ok && upd.UpdateAvailable)
                                {
                                    runner.Log("Updater", $"Update available: v{upd.LatestVersion} (current v{upd.CurrentVersion}) via {upd.SourceUsed}");
                                    if (sentryUpdater.GetUpdaterMode().Equals("auto", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(upd.DownloadUrl))
                                    {
                                        await sentryUpdater.ApplyStagedUpdateAsync(null, upd.DownloadUrl, upd.ExpectedSha256, dryRunOnly: true);
                                    }
                                }
                            }
                            catch { }
                        });
                    }
                }

                if (!allowPrewarm) return;
                var devicesSvc = webApp.Services.GetRequiredService<DevicesAndHistoryService>();
                var setupSvc = webApp.Services.GetRequiredService<CompanionSetupService>();
                var aiSvc = webApp.Services.GetRequiredService<AiAssistantService>();
                var perfSvc = webApp.Services.GetRequiredService<PerformanceDriversService>();
                var cleanupSvc = webApp.Services.GetRequiredService<UniversalCleanupService>();

                audioMic.GetActiveRenderDeviceSummaries();
                devicesSvc.GetFastConnectedInputSummary();
                tasteSpace.GetEnrichedGames(false);
                cinemaSys.GetFilms(false, false, false);

                if (!isolatedTest)
                {
                    try { audioMic.GetFullAudioAndMicState(); } catch { }
                    try { audioMic.GetActiveAudioAppSessions(); } catch { }
                    try { devicesSvc.GetAllDevicesAndHistory(false); } catch { }
                    try { setupSvc.GetCompanionsState(); } catch { }
                    try { setupSvc.BuildPcReadinessReport(aiSvc, gameOverlay, hwTv, gamesCoop, universalMusic); } catch { }
                    try { selfDoctor.GetFullDiagnosticReport(false); } catch { }
                    try { await cinemaSys.GetScheduledTasksAndRollbacksAsync(false); } catch { }
                    try { await perfSvc.GetOverviewAsync(false); } catch { }
                    try { steamParity.GetStorageManagerOverview(false); } catch { }
                    try { gameUpdater.GetInstalledGamesUpdateInventory("all"); } catch { }
                    try { await drmFreeMp.GetDashboardAsync(false); } catch { }
                }
            }
            catch { }
        });

        if (headlessTest)
        {
            audioMic.AttachKeyboardMediaTargets(cinemaSys);
            gameOverlay.Start(true);
            steamParity.StartBackgroundLoops(true);
            watchers.AttachHotkeyActions(
                mode => NativeDisplaySwitchHelper.ToggleOrSwitchAsync(mode, PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, runner, audioMic, hdrGuard),
                mode => audioMic.SetAudioMatrixModeAsync(mode),
                mode => NativeDisplaySwitchHelper.ToggleMonitorDualModeAsync(mode, runner, hdrGuard),
                null,
                audioMic.ToggleDefaultMicMute,
                async prof => (object)await hwTv.SetGpuProfileAsync(prof),
                () => gameOverlay.ToggleOverlay(),
                () => gameOverlay.CycleMode(),
                () => hydraParity.CaptureGameScreenshot(),
                () => steamParity.ToggleRecordingFromHotkey(),
                () => steamParity.HandleBookmarkOrReplayHotkey(),
                () => steamParity.TogglePinnedOverlayVisibility(),
                () => steamParity.TogglePinnedClickThrough(),
                () => _ = mobileRemoteVoice.ToggleVoiceCopilotFromHotkeyOrChordAsync("hotkey"),
                () => perfBenchLab.ToggleInGameBenchmarkFromHotkey());
            watchers.Start(true);
            Console.WriteLine($"HEADLESS_READY http://127.0.0.1:{port} TOKEN={sessionToken}");
            Console.Out.Flush();
            Thread.Sleep(Timeout.Infinite);
            return;
        }

        ApplicationConfiguration.Initialize();
        string shellStartUrl = $"http://127.0.0.1:{port}/?token={sessionToken}";
        using (var form = new MainShellForm(shellStartUrl, showEvent, runner, hwTv, audioMic, gamesCoop, musicQobuz, occSvc, gameOverlay, webApp.Environment.WebRootPath, startMinimized))
        {
            form.VisibleChanged += (_, _) =>
            {
                if (form.Visible && form.WindowState != FormWindowState.Minimized)
                    StartupTimeline.Mark("Window shown");
            };
            liveEventBus.AttachTrayToastCallback(ev => form.ShowDesktopEventToast(ev));
            form.AttachDeviceChangeCallback(wParam => liveLibHwWatcher.NotifyWindowsDeviceChange(wParam));
            liveLibHwWatcher.Start(isolatedTest || noBootSideEffects);
            audioMic.AttachKeyboardMediaTargets(
                cinemaSys,
                jsAction => form.DispatchGlobalMediaKeyToWebView(jsAction),
                () => form.IsShellWindowForeground());
            gameOverlay.Start(isolatedTest || noBootSideEffects);
            steamParity.StartBackgroundLoops(isolatedTest || noBootSideEffects);
            playniteParity.StartSessionMonitor(isolatedTest || noBootSideEffects);
            userCustom.StartRulesEngine(isolatedTest || noBootSideEffects);
            universalAutoOpt.StartBackgroundGuardians(isolatedTest || noBootSideEffects);
            autoOpt.StartSessionRestoreMonitor(isolatedTest || noBootSideEffects);
            liveBist.StartAutoWatchdog(isolatedTest || noBootSideEffects);
            mediaDealsBridge.StartFreebiesAutoWatcher(isolatedTest || noBootSideEffects, (t, m) =>
                _ = mobileRemoteVoice.NotifyRigEventAsync("freebie_drop", t, m));
            watchers.AttachHotkeyActions(
                mode => NativeDisplaySwitchHelper.ToggleOrSwitchAsync(mode, PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch, runner, audioMic, hdrGuard),
                mode => audioMic.SetAudioMatrixModeAsync(mode),
                mode => NativeDisplaySwitchHelper.ToggleMonitorDualModeAsync(mode, runner, hdrGuard),
                () => form.ToggleVisibilityFromHotkey(),
                audioMic.ToggleDefaultMicMute,
                async prof => (object)await hwTv.SetGpuProfileAsync(prof),
                () => gameOverlay.ToggleOverlay(),
                () => gameOverlay.CycleMode(),
                () => hydraParity.CaptureGameScreenshot(),
                () => steamParity.ToggleRecordingFromHotkey(),
                () => steamParity.HandleBookmarkOrReplayHotkey(),
                () => steamParity.TogglePinnedOverlayVisibility(),
                () => steamParity.TogglePinnedClickThrough(),
                () => _ = mobileRemoteVoice.ToggleVoiceCopilotFromHotkeyOrChordAsync("hotkey_or_chord"),
                () => perfBenchLab.ToggleInGameBenchmarkFromHotkey());
            watchers.Start(isolatedTest || noBootSideEffects);
            if (!isolatedTest && !noBootSideEffects) StartupTimeline.Mark("Watchers initialized");
            using var pilotHud = new PcPilotQuickHudController(
                pcPilot,
                mobileRemoteVoice,
                webApp.Services.GetRequiredService<IDesktopInputActuator>(),
                noBootSideEffects || isolatedTest);
            MaintenanceCenter.RestartRequested += form.CloseForInstaller;
            try { Application.Run(form); }
            finally { MaintenanceCenter.RestartRequested -= form.CloseForInstaller; }
        }

        // Release ShowEvent and Single-Instance Mutex IMMEDIATELY after the UI exits so re-clicking the app icon
        // launches cleanly right away even while background services finish flushing!
        try { showEvent.Dispose(); } catch { }
        try { mutex.ReleaseMutex(); } catch { }
        try { mutex.Dispose(); } catch { }

        // Hard 3.5-second shutdown watchdog: guarantees no stuck COM/audio driver or socket can EVER leave
        // a zombie background UltimateControlCenter.exe process behind!
        _ = Task.Run(async () =>
        {
            await Task.Delay(3500);
            Environment.Exit(0);
        });

        try { universalAutoOpt.Dispose(); } catch { }
        try { audioMic.Dispose(); } catch { }
        try { userCustom.Dispose(); } catch { }
        try { steamParity.Dispose(); } catch { }
        try { pinnedOverlay.Dispose(); } catch { }
        try { hydraParity.Dispose(); } catch { }
        try { playniteParity.Dispose(); } catch { }
        try { gameOverlay.Dispose(); } catch { }
        try { nativeRouter.Dispose(); } catch { }
        try { watchers.Stop(); } catch { }
        // Cleanly stop & dispose all remaining singleton services + Kestrel webApp (zero leaked sockets, watchers, or handles on exit!)
        // Opt-in Encrypted Cloud Sync Push on clean app exit
        if (!isolatedTest && !headlessTest && cloudPartySync.GetRawConfig().AutoPushEncryptedSyncOnExit)
        {
            try { cloudPartySync.PushEncryptedSyncBundleAsync("coop_bundle").Wait(2500); } catch { }
        }
        try { webApp.Services.GetService<Wave7PortabilityAndSelfHealingService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<Wave3PartyPacksAndStreamingService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<FriendsAndPartyService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<CloudPartyAndSyncService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<MediaBridgeAndDealsService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<AudioAutomationAndRemoteService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<AchievementPopupOverlayService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<AiAssistantService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<DrmFreeMultiplayerService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<UniversalGameUpdaterService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<LiveSubsystemBistService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<UniversalSmartTvAndCastService>()?.Dispose(); } catch { }
        try { webApp.Services.GetService<LiveLibraryAndHardwareWatcherService>()?.Dispose(); } catch { }
        try
        {
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            webApp.StopAsync(stopCts.Token).GetAwaiter().GetResult();
            webApp.DisposeAsync().AsTask().Wait(1500);
        }
        catch { }
    }

    internal static int FindFreeLoopbackPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    internal static WebApplication BuildLocalWebServer(
        int port,
        string token,
        bool headlessOrIsolated = false
        )
    {
        string wwwRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (!Directory.Exists(wwwRoot))
            wwwRoot = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\src\wwwroot");
        if (!Directory.Exists(wwwRoot))
        {
            wwwRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            Directory.CreateDirectory(wwwRoot);
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            WebRootPath = wwwRoot
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");

        builder.Services.AddResponseCompression(opts =>
        {
            opts.EnableForHttps = true;
            opts.Providers.Add<ZstandardCompressionProvider>();
            opts.Providers.Add<BrotliCompressionProvider>();
            opts.Providers.Add<GzipCompressionProvider>();
            opts.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[] { "application/json", "image/svg+xml" });
        });
        builder.Services.Configure<ZstandardCompressionProviderOptions>(opts => opts.CompressionOptions.Quality = 3);
        builder.Services.Configure<BrotliCompressionProviderOptions>(opts => opts.Level = CompressionLevel.Fastest);
        builder.Services.Configure<GzipCompressionProviderOptions>(opts => opts.Level = CompressionLevel.Fastest);

        // ASP.NET Core 11 Dependency Injection Container — Clean, Modular & Easily Expandable
        builder.Services.AddSingleton<ProcessRunner>();
        builder.Services.AddSingleton<CompanionSetupService>();
        builder.Services.AddSingleton<DevicesAndHistoryService>();
        builder.Services.AddSingleton<InputTuningService>();
        builder.Services.AddSingleton<DeviceControlAndDiagnosticsService>();
        builder.Services.AddSingleton<NativeAutomationWatchersService>();
        builder.Services.AddSingleton<OptimizedGuideImportAndPcgwService>();
        builder.Services.AddSingleton<AchievementsAndJournalService>();
        builder.Services.AddSingleton<AchievementPopupOverlayService>();
        builder.Services.AddSingleton<HdrGuardAndModUpdaterService>();
        builder.Services.AddSingleton<HardwareAndTvService>();
        builder.Services.AddSingleton<FullScreenControlService>();
        builder.Services.AddSingleton<UniversalPeripheralEngineService>();
        builder.Services.AddSingleton<NativeAudioRouterService>();
        builder.Services.AddSingleton<AudioAndMicService>();
        builder.Services.AddSingleton<HydraAndSteamService>();
        builder.Services.AddSingleton<DownloadsTrackerService>();
        builder.Services.AddSingleton<GameLaunchersService>();
        builder.Services.AddSingleton<GamesCoopAndOverlaysService>();
        builder.Services.AddSingleton<CinemaAndSystemService>();
        builder.Services.AddSingleton<TvSeriesService>();
        builder.Services.AddSingleton<MusicAndQobuzService>();
        builder.Services.AddSingleton<CollectionsAndMusicDlService>();
        builder.Services.AddSingleton<QuickHubService>();
        builder.Services.AddSingleton<MusicImportService>();
        builder.Services.AddSingleton<VortexAndModsService>();
        builder.Services.AddSingleton<TasteDiscoveryAndSpaceService>();
builder.Services.AddSingleton<UniversalCleanupService>();
        builder.Services.AddSingleton<AudioAutomationAndRemoteService>();
        builder.Services.AddSingleton<OccasionsAndEncyclopediaService>();
        builder.Services.AddSingleton<AutoOptimizerAndNotificationsService>();
        builder.Services.AddSingleton<LiveEventBusService>();
        builder.Services.AddSingleton<PerformanceDriversService>();
        builder.Services.AddSingleton<GameMetricsOverlayService>();
        builder.Services.AddSingleton<GameAutoDiagnosticsService>();
        builder.Services.AddSingleton<SystemCrashAndSelfDoctorService>();
        builder.Services.AddSingleton<LiveSubsystemBistService>();
        builder.Services.AddSingleton<SelfTroubleshootingWorkbenchService>();
        builder.Services.AddSingleton<PlayniteParityService>();
        builder.Services.AddSingleton<HydraParityService>();
        builder.Services.AddSingleton<DlcAndIntegrityService>();
        builder.Services.AddSingleton<UniversalGameUpdaterService>();
        builder.Services.AddSingleton<MaintainerDevOpsAndCloudDeployService>();
        builder.Services.AddSingleton<PinnedOverlayWindowsService>();
        builder.Services.AddSingleton<SteamParityService>();
        builder.Services.AddSingleton(sp => new FriendsAndPartyService(sp.GetRequiredService<ProcessRunner>(), headlessOrIsolated));
        builder.Services.AddSingleton<DrmFreeMultiplayerService>();
        builder.Services.AddSingleton<UserCustomizationAndRulesService>();
        builder.Services.AddSingleton<UniversalAutoOptimizerService>();
        builder.Services.AddSingleton<AiOsAndDeviceControlService>();
        builder.Services.AddSingleton<AiHybridRouterAndVisionService>();
        builder.Services.AddSingleton<SentryTelemetryAndUpdaterService>();
        builder.Services.AddSingleton<HouseholdProfilesService>();
        builder.Services.AddSingleton<CloudPartyAndSyncService>();
        builder.Services.AddSingleton<Wave3PartyPacksAndStreamingService>();
        builder.Services.AddSingleton<Wave4SemanticMediaAndHardwareService>();
        builder.Services.AddSingleton<Wave5CloudPerksAndEcosystemService>();
        builder.Services.AddSingleton<Wave6OpenMediaAndProtocolsService>();
        builder.Services.AddSingleton<Wave7PortabilityAndSelfHealingService>();
        builder.Services.AddSingleton<MobileRemoteAndVoiceAlertsService>();
        builder.Services.AddSingleton<MediaBridgeAndDealsService>();
        builder.Services.AddSingleton<AiAssistantService>();
        builder.Services.AddSingleton<IDesktopUiaProvider, WindowsUiaBridge>();
        builder.Services.AddSingleton<IDesktopInputActuator, Win32InputActuator>();
        builder.Services.AddSingleton<IPilotLlmClient, DesktopVisionAnnotator>();
        builder.Services.AddSingleton<PcPilotPowerTools>();
        builder.Services.AddSingleton<PcPilotService>();
        builder.Services.AddSingleton<GameOptimizationEngineService>();
        builder.Services.AddSingleton<LimitlessEngineOptimizerService>();
        builder.Services.AddSingleton<PerformanceBenchmarkLabService>();
        builder.Services.AddSingleton<MetadataEnrichmentService>();
        builder.Services.AddSingleton<CoupleTasteEngineV2>();
        builder.Services.AddSingleton<UniversalSmartTvAndCastService>();
        builder.Services.AddSingleton<LiveLibraryAndHardwareWatcherService>();
        builder.Services.AddSingleton<SystemControlPlaneService>();

        var app = builder.Build();
        app.UseResponseCompression();

        var fp = new PhysicalFileProvider(wwwRoot);
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fp });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = fp });

        // Local CSRF Token Guard on all /api/* endpoints (accepts X-UCC-Token header OR ?token= for <img>/<audio> media streams)
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                string? hdr = ctx.Request.Headers["X-UCC-Token"];
                string? qry = ctx.Request.Query["token"].FirstOrDefault();
                if (hdr != token && qry != token)
                {
                    ctx.Response.StatusCode = 403;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, message = "Forbidden: invalid local session token." });
                    return;
                }
            }
            await next();
        });

        app.Use((HttpContext context, Func<Task> next) => MaintenanceCenter.CaptureBeforeChange(context, next));

        // Universal /api/* Activity Logger (skips noisy polls/media/log routes, never logs request bodies or secrets)
        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.StartsWithSegments("/api") || ShouldSkipApiLog(ctx.Request.Path))
            {
                await next();
                return;
            }
            var runner = ctx.RequestServices.GetRequiredService<ProcessRunner>();
            var doctor = ctx.RequestServices.GetRequiredService<SystemCrashAndSelfDoctorService>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string method = ctx.Request.Method;
            string path = ctx.Request.Path.Value ?? "/api";
            string querySummary = BuildSafeQuerySummary(ctx.Request.Query);
            try
            {
                await next();
                sw.Stop();
                int status = ctx.Response.StatusCode;
                bool isErr = status >= 400;
                if (!path.Equals("/api/diagnostics/ui-error", StringComparison.OrdinalIgnoreCase))
                    doctor.RecordApiTiming(method, path, status, sw.ElapsedMilliseconds);
                string cacheTag = ctx.Response.Headers["X-UCC-Cache"].FirstOrDefault() ?? "";
                string cacheSuffix = !string.IsNullOrEmpty(cacheTag) ? $" [cache:{cacheTag}]" : "";
                string? extra = ctx.Items.TryGetValue("ucc.logDetail", out var ld) ? ld?.ToString() : null;
                var detailParts = new List<string>(2);
                if (!string.IsNullOrEmpty(querySummary)) detailParts.Add(querySummary);
                if (!string.IsNullOrEmpty(extra)) detailParts.Add(extra);
                runner.Log(
                    ClassifyApiCategory(path, isErr),
                    $"{method} {path} -> {status} ({sw.ElapsedMilliseconds} ms){cacheSuffix}",
                    string.Join(" • ", detailParts),
                    isErr);
            }
            catch (Exception ex)
            {
                sw.Stop();
                string detail = string.IsNullOrEmpty(querySummary) ? ex.Message : $"{querySummary} • {ex.Message}";
                doctor.RecordApiTiming(method, path, 500, sw.ElapsedMilliseconds, ex.Message);
                runner.Log("API Error", $"{method} {path} -> EXCEPTION ({sw.ElapsedMilliseconds} ms)", detail, true);
                throw;
            }
        });

        // Modular Endpoint Groups
        app.MapHardwareAndAudioEndpoints();
        app.MapFullScreenControlEndpoints();
        app.MapLibraryAndModsEndpoints();
        app.MapIntelligenceAndAutoTuneEndpoints();
        app.MapSuperFeaturesEndpoints();
        app.MapLimitlessEndpoints();
        app.MapWatchersEndpoints();
        app.MapDevicesEndpoints();
        app.MapCompanionSetupEndpoints();
        app.MapDownloadsEndpoints();
        app.MapCollectionsAndUniversalMusicEndpoints();
        app.MapPerformanceDriversEndpoints();
        app.MapPerformanceBenchmarksEndpoints();
        app.MapGameMetricsEndpoints();
        app.MapAiAssistantEndpoints();
        app.MapPcPilotEndpoints();
        app.MapMetadataEnrichmentEndpoints();
        app.MapSelfDoctorEndpoints();
        app.MapPlayniteParityEndpoints();
        app.MapHydraParityEndpoints();
        app.MapDlcAndIntegrityEndpoints();
        app.MapUniversalGameUpdaterEndpoints();
        app.MapSteamParityEndpoints();
        app.MapFriendsPartyEndpoints();
        app.MapDrmFreeMultiplayerEndpoints();
        app.MapUserCustomizationEndpoints();
        app.MapUniversalAutoOptimizerEndpoints();
        app.MapEcosystemHubEndpoints();
        app.MapLiveEventsEndpoints();
        app.MapSmartTvAndCastEndpoints();
        app.MapWave4Endpoints();
        app.MapWave5Endpoints();
        app.MapWave6Endpoints();
        app.MapWave7Endpoints();
        app.MapSystemControlPlaneEndpoints();
        app.MapMaintenance();

        app.MapGet("/healthz", () => "ok").ShortCircuit();

        app.MapGet("/api/party/pending-uri", () =>
        {
            string uri = ConsumePendingProtocolUri();
            return Results.Json(new { ok = true, hasUri = !string.IsNullOrEmpty(uri), uri });
        });

        return app;
    }

    internal static string ProtocolRegistrationState(bool exists,bool protocol,string? command,string? pending,string expected)
    {
        if (!exists) return "Missing";
        if (!string.IsNullOrWhiteSpace(command) && protocol)
            return string.Equals(command,expected,StringComparison.OrdinalIgnoreCase)
                ? "This installation" : "Existing handler preserved";
        return command==null && string.Equals(pending,expected,StringComparison.OrdinalIgnoreCase)
            ? "Incomplete UCC registration" : "Incomplete handler preserved";
    }

    internal static object UserProtocolStatus(bool registerMissing = false)
    {
        if (PcProfileManager.LocalOnly || PcProfileManager.Current.PortableUsbMode || Environment.ProcessPath is not { } exePath)
            return new {ok=false, rows=Array.Empty<object>(), message="Windows link registration is disabled in this session."};
        var rows = new List<object>();
        bool ok = true;
        string rootArg = Path.TrimEndingDirectorySeparator(ProcessRunner.GameToolsDir);
        if (rootArg.EndsWith(Path.DirectorySeparatorChar)) rootArg += ".";
        string hostArgs = $" --gametools-dir \"{rootArg}\"";

        string expected = $"\"{exePath}\"{hostArgs} \"%1\"";
        foreach (var (scheme, desc) in new[]
        {
            ("ucc-party", "URL:UCC Party Invite Protocol"),
            ("ucc-pack", "URL:UCC Encrypted Co-Op & Mod Pack Protocol"),
            ("ucc-cloud", "URL:UCC Cloud Room Protocol")
        })
        {
            string status;
            try
            {
                string key = $@"Software\Classes\{scheme}";
                using var registered = Registry.ClassesRoot.OpenSubKey(scheme);
                using var user = Registry.CurrentUser.OpenSubKey(key);
                using var existing = (user ?? registered)?.OpenSubKey(@"shell\open\command");
                const string pending = "UccPendingHandler";
                status=ProtocolRegistrationState(user!=null || registered!=null,
                    (user ?? registered)?.GetValue("URL Protocol") is string,
                    existing?.GetValue("") as string,user?.GetValue(pending) as string,expected);
                if (registerMissing && (status is "Missing" or "Incomplete UCC registration"))
                {
                    using var root = Registry.CurrentUser.CreateSubKey(key);
                    if (status=="Missing")
                    {
                        if (root.ValueCount!=0 || root.SubKeyCount!=0)
                            throw new IOException("Registration changed. Check again.");
                        // Keep a resumable marker until the command passes readback.
                        root.SetValue(pending,expected,RegistryValueKind.String);
                    }
                    using var icon = root.CreateSubKey("DefaultIcon");
                    using var cmd = root.CreateSubKey(@"shell\open\command");
                    string expectedIcon=$"\"{exePath}\",0";
                    if (!string.Equals(root.GetValue(pending) as string,expected,StringComparison.OrdinalIgnoreCase) ||
                        root.GetValue("") is object currentDesc && !Equals(currentDesc,desc) ||
                        icon.GetValue("") is object currentIcon && !Equals(currentIcon,expectedIcon) ||
                        cmd.GetValue("")!=null || cmd.GetValue("DelegateExecute")!=null)
                        throw new IOException("Registration changed. No handler replaced.");
                    root.SetValue("", desc, RegistryValueKind.String);
                    root.SetValue("URL Protocol", "", RegistryValueKind.String);
                    icon.SetValue("",expectedIcon,RegistryValueKind.String);
                    cmd.SetValue("",expected,RegistryValueKind.String);
                    if (cmd.GetValue("") as string!=expected || root.GetValue("URL Protocol") is not string)
                        throw new IOException("Registration was not verified.");
                    root.DeleteValue(pending,throwOnMissingValue:false);
                    status = "This installation";
                }
                if (status is "Incomplete UCC registration" or "Incomplete handler preserved") ok=false;
            }
            catch { status = "Could not verify"; ok=false; }
            rows.Add(new {scheme, status});
        }
        return new {ok, rows, message = ok ? "Link handlers checked. Existing assignments are unchanged." : "One or more handlers could not be verified."};
    }

    internal static string ConsumePendingProtocolUri()
    {
        try
        {
            string f = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "pending-protocol-uri.txt");
            if (!File.Exists(f)) return "";
            string val = (File.ReadAllText(f) ?? "").Trim();
            try { File.Delete(f); } catch { }
            return val;
        }
        catch
        {
            return "";
        }
    }

    internal static void BroadcastPendingProtocolUriIfPresent()
    {
        try
        {
            string f = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "pending-protocol-uri.txt");
            if (!File.Exists(f)) return;
            string val = (File.ReadAllText(f) ?? "").Trim();
            if (string.IsNullOrEmpty(val)) return;
            bool isPack = val.StartsWith("ucc-pack://", StringComparison.OrdinalIgnoreCase);
            LiveEventBus.Emit(
                category: "scene_autotune",
                title: isPack ? "Co-Op / Mod Pack Link Opened" : "Party Invite Link Opened",
                summary: $"Routing '{(val.Length > 64 ? val[..64] + "…" : val)}' into Friends & Party Hub.",
                severity: "info",
                refreshTargets: new[] { "party" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-friends", Label = "Open Party Hub" },
                source: "Protocol Router");
        }
        catch { }
    }

    private static readonly HashSet<string> SkippedLogPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/dashboard",
        "/api/diagnostics/faults",
        "/api/controllers/battery",
        "/api/undo/state",
        "/api/setup/status",
        "/api/downloads/status",
        "/api/audio/router/status",
        "/api/audio/keyboard-media",
        "/api/audio/jukebox-state",
        "/api/devices/controller-live",
        "/api/devices/sim-live",
        "/api/metadata/status",
        "/api/perf/driver-install-status",
        "/api/perf/job-status",
        "/api/perf/hwinfo-sensors",
        "/api/benchmarks/game-capture/status",
        "/api/experience/live-resources",
        "/api/overlay/status",
        "/api/watchers/status",
        "/api/music/universal/downloads",
        "/api/games/art",
        "/api/hydra-parity/screenshots/image",
        "/api/updates/dashboard",
        "/api/updates/inventory",
        "/api/steam-parity/recording/stream",
        "/api/steam-parity/recording/dashboard",
        "/api/party/dashboard",
        "/api/party/pending-uri",
        "/api/multiplayer/dashboard",
        "/api/assistant/chat-stream",
        "/api/ecosystem/voice/mic-status",
        "/api/music/universal/file-stream",
        "/api/music/universal/online-stream",
        "/api/music/stream",
        "/api/events/stream",
        "/api/events/history",
        "/api/system-control/telemetry",
        "/api/pilot/events",
        "/api/pilot/status"
    };

    private static readonly HashSet<string> RedactedQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "api_key", "apikey", "key", "secret", "password", "passwd", "auth", "authorization", "cookie", "access_token"
    };

    private static bool ShouldSkipApiLog(PathString path)
    {
        string p = path.Value ?? "";
        if (SkippedLogPaths.Contains(p)) return true;
        return p.StartsWith("/api/logs", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("/api/cinema/poster/", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("/api/music/cover/", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("/api/music/universal/cover/", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("/api/music/universal/stream/", StringComparison.OrdinalIgnoreCase);
    }

    private static string ClassifyApiCategory(string path, bool isError)
    {
        if (isError) return "API Error";
        if (path.StartsWith("/api/discover", StringComparison.OrdinalIgnoreCase)) return "Discover";
        if (path.StartsWith("/api/hydra", StringComparison.OrdinalIgnoreCase)) return "Hydra";
        if (path.StartsWith("/api/updates", StringComparison.OrdinalIgnoreCase)) return "Updates";
        if (path.StartsWith("/api/multiplayer", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/party", StringComparison.OrdinalIgnoreCase)) return "Multiplayer";
        if (path.StartsWith("/api/metadata", StringComparison.OrdinalIgnoreCase)) return "Metadata";
        if (path.StartsWith("/api/games", StringComparison.OrdinalIgnoreCase)) return "Games";
        if (path.StartsWith("/api/cinema", StringComparison.OrdinalIgnoreCase)) return "Movies";
        if (path.StartsWith("/api/tvseries", StringComparison.OrdinalIgnoreCase)) return "TV Series";
        if (path.StartsWith("/api/music", StringComparison.OrdinalIgnoreCase)) return "Music";
        if (path.StartsWith("/api/collections", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/library", StringComparison.OrdinalIgnoreCase)) return "Library";
        if (path.StartsWith("/api/autotune", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/auto-optimizer", StringComparison.OrdinalIgnoreCase)) return "AutoTune";
        if (path.StartsWith("/api/audio", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/mic", StringComparison.OrdinalIgnoreCase)) return "Audio";
        if (path.StartsWith("/api/display", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/tv", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/oled", StringComparison.OrdinalIgnoreCase)) return "Display";
        if (path.StartsWith("/api/watchers/shortcuts", StringComparison.OrdinalIgnoreCase)) return "Shortcuts";
        if (path.StartsWith("/api/perf", StringComparison.OrdinalIgnoreCase)) return "Perf";
        if (path.StartsWith("/api/system", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/tools", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api/setup", StringComparison.OrdinalIgnoreCase)) return "System";
        return "API";
    }

    private static string BuildSafeQuerySummary(IQueryCollection query)
    {
        if (query.Count == 0) return "";
        var parts = new List<string>(query.Count);
        foreach (var kv in query)
        {
            if (RedactedQueryKeys.Contains(kv.Key)) continue;
            string val = ProcessRunner.SanitizeSingleLine(kv.Value.FirstOrDefault() ?? "", 60);
            if (!string.IsNullOrEmpty(val))
                parts.Add($"{kv.Key}={val}");
        }
        string joined = string.Join("&", parts);
        return joined.Length > 220 ? joined[..220] + "…" : joined;
    }
}

internal sealed class MainShellForm : Form
{
    internal void CloseForInstaller()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed || Disposing) return;
                _allowRealExit = true;
                Close();
            }));
        }
        catch (InvalidOperationException) { /* Already closing. */ }
    }

    private WebView2? _webView;
    private CoreWebView2SharedBuffer? _sharedTelemetryBuffer;
    private long _sharedTelemetrySeq;
    private readonly System.Windows.Forms.Timer _sharedTelemetryTimer;
    private readonly NotifyIcon _trayIcon;
    private readonly EventWaitHandle _showEvent;
    private readonly string _appUrl;
    private readonly string _wwwRoot;
    private readonly ProcessRunner _runner;
    private readonly GameMetricsOverlayService _gameOverlay;
    private readonly System.Windows.Forms.Timer _wvWatchdog;
    private bool _allowRealExit;
    private bool _suppressInitialShow;
    private bool _initialStartupStarted;
    private bool _pendingOpenTvMode;
    private volatile bool _isShuttingDown;
    private bool _wvInitializing;
    private bool _wvReady;
    private int _wvRecoveryAttempts;
    private Panel? _recoveryPanel;
    private DateTime _lastRecoveryUtc = DateTime.MinValue;
    private Action<int>? _onDeviceChange;

    public void AttachDeviceChangeCallback(Action<int> callback) => _onDeviceChange = callback;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_NCCALCSIZE = 0x0083;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 0x0002;
    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;
    private const int WS_THICKFRAME = 0x00040000;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint ABM_GETSTATE = 0x00000004;
    private const uint ABM_GETTASKBARPOS = 0x00000005;
    private const int ABS_AUTOHIDE = 0x00000001;
    private const uint ABE_LEFT = 0;
    private const uint ABE_TOP = 1;
    private const uint ABE_RIGHT = 2;
    private const uint ABE_BOTTOM = 3;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int HOTKEY_ID_TOGGLE = 9101;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint VK_SPACE = 0x20;

    public MainShellForm(
        string appUrl,
        EventWaitHandle showEvent,
        ProcessRunner runner,
        HardwareAndTvService hwTv,
        AudioAndMicService audioMic,
        GamesCoopAndOverlaysService gamesCoop,
        MusicAndQobuzService musicQobuz,
        OccasionsAndEncyclopediaService occSvc,
        GameMetricsOverlayService gameOverlay,
        string? wwwRoot,
        bool startMinimized = false)
    {
        _showEvent = showEvent;
        _appUrl = appUrl;
        _runner = runner;
        _gameOverlay = gameOverlay;
        _wwwRoot = !string.IsNullOrWhiteSpace(wwwRoot) && Directory.Exists(wwwRoot)
            ? Path.GetFullPath(wwwRoot)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        _suppressInitialShow = startMinimized;
        string appTitleVer = $"Ultimate Control Center v{SentryTelemetryAndUpdaterService.GetCurrentAppVersion()}";
        Text = appTitleVer;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(6, 8, 13);
        ForeColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;

        var screenArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Width = Math.Min(1720, (int)(screenArea.Width * 0.92));
        Height = Math.Min(1040, (int)(screenArea.Height * 0.92));
        MinimumSize = new Size(740, 480);
        RestoreSavedWindowBounds(screenArea);
        Resize += (_, _) =>
        {
            NotifyWebViewWindowState();
            SaveCurrentWindowBounds();
        };
        LocationChanged += (_, _) => SaveCurrentWindowBounds();
        // Maximized bounds are computed per-monitor in WM_GETMINMAXINFO (including auto-hide taskbar gap).

        Icon appIcon = LoadAppIcon();
        Icon = appIcon;

        // Apply Windows 11 Native Dark + Rounded Corners (frameless — TopBar.vue renders our single custom title bar)
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        int cornerPref = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        // All global hotkeys (including Ctrl+Shift+Space) are managed dynamically by NativeAutomationWatchersService

        // System Tray Quick-Menu (dynamically reflects user-customized Scenes, Recent Games & 10-Foot Console Mode!)
        var menu = new ContextMenuStrip();
        menu.Items.Add($"Open {appTitleVer} (Tools & Hotkeys)", null, (_, _) => BringToFrontAndShow());
        menu.Items.Add("Open 10-Foot Couch Console Mode (Fullscreen)", null, (_, _) => OpenTvFullscreenMode());
        var quickScenesMenu = new ToolStripMenuItem("Scenes & Custom Presets");
        menu.Items.Add(quickScenesMenu);
        var quickGamesMenu = new ToolStripMenuItem("Quick-Launch Recent & Favorite Games");
        menu.Items.Add(quickGamesMenu);
        menu.Opening += (_, _) =>
        {
            try
            {
                quickScenesMenu.DropDownItems.Clear();
                foreach (var occ in occSvc.GetOccasions().Where(o => !o.Hidden))
                {
                    string oid = occ.Id;
                    quickScenesMenu.DropDownItems.Add($"{occ.Title} ({occ.Badge})", null, async (_, _) =>
                    {
                        try { await occSvc.ExecuteOccasionAsync(oid); } catch { }
                    });
                }

                quickGamesMenu.DropDownItems.Clear();
                var topGames = gamesCoop.GetAllGames(false)
                    .Where(g => (g["isInstalled"]?.GetValue<bool>() ?? false) && !(g["isHidden"]?.GetValue<bool>() ?? false))
                    .OrderByDescending(g => g["lastPlayedTs"]?.GetValue<long>() ?? 0)
                    .ThenByDescending(g => g["isFavorite"]?.GetValue<bool>() ?? false)
                    .ThenByDescending(g => g["playtimeHours"]?.GetValue<double>() ?? 0)
                    .Take(10)
                    .ToList();
                if (topGames.Count == 0)
                {
                    quickGamesMenu.DropDownItems.Add(new ToolStripMenuItem("No installed games found") { Enabled = false });
                }
                else
                {
                    foreach (var gObj in topGames)
                    {
                        string gTitle = gObj["name"]?.GetValue<string>() ?? "Game";
                        string gSrc = gObj["source"]?.GetValue<string>() ?? "PC";
                        bool fav = gObj["isFavorite"]?.GetValue<bool>() ?? false;
                        var clonedJson = System.Text.Json.JsonSerializer.SerializeToElement(gObj);
                        quickGamesMenu.DropDownItems.Add($"{(fav ? "★ " : "")}{gTitle} ({gSrc})", null, async (_, _) =>
                        {
                            try { await gamesCoop.ExecuteGameActionAsync("launch", clonedJson); } catch { }
                        });
                    }
                }
            }
            catch { }
        };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Switch Primary <-> Secondary Display (Ctrl+Alt+T)", null, async (_, _) => { try { await hwTv.ToggleSystemFeatureAsync("switchDisplay"); } catch { } });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Audio 1: Solo Primary Headset (Ctrl+Alt+1)", null, async (_, _) => { try { await audioMic.SetAudioMatrixModeAsync("SoloHeadphone1"); } catch { } });
        menu.Items.Add("Audio 2: Two Headphones SAME Audio (Ctrl+Alt+2)", null, async (_, _) => { try { await audioMic.SetAudioMatrixModeAsync("DualHeadphonesSame"); } catch { } });
        menu.Items.Add("Audio 3: Desk Speakers Only (Ctrl+Alt+3)", null, async (_, _) => { try { await audioMic.SetAudioMatrixModeAsync("SoloSpeakers"); } catch { } });
        menu.Items.Add("Audio 4: ALL Outputs Together (Ctrl+Alt+4)", null, async (_, _) => { try { await audioMic.SetAudioMatrixModeAsync("AllTogether"); } catch { } });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("GPU: Tuned Performance Profile", null, async (_, _) => { try { await hwTv.SetGpuProfileAsync("Tuned"); } catch { } });
        menu.Items.Add("GPU: Quiet Efficiency Profile", null, async (_, _) => { try { await hwTv.SetGpuProfileAsync("Quiet"); } catch { } });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit Control Center Completely", null, (_, _) => { _allowRealExit = true; Close(); });

        _trayIcon = new NotifyIcon
        {
            Icon = appIcon,
            Text = appTitleVer.Length <= 63 ? appTitleVer : appTitleVer[..63],
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => BringToFrontAndShow();
        _trayIcon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) BringToFrontAndShow(); };
        _trayIcon.BalloonTipClicked += (_, _) => BringToFrontAndShow();

        Task.Run(() =>
        {
            while (!_isShuttingDown && !IsDisposed)
            {
                try
                {
                    if (_showEvent.WaitOne(1000) && !_isShuttingDown && !IsDisposed)
                    {
                        if (IsHandleCreated)
                        {
                            try
                            {
                                BeginInvoke(new Action(() =>
                                {
                                    BringToFrontAndShow();
                                    Program.BroadcastPendingProtocolUriIfPresent();
                                }));
                            }
                            catch { }
                        }
                        else
                        {
                            try { _showEvent.Set(); Thread.Sleep(250); } catch { }
                        }
                    }
                }
                catch { break; }
            }
        });

        _wvWatchdog = new System.Windows.Forms.Timer { Interval = 4000 };
        _wvWatchdog.Tick += async (_, _) =>
        {
            if (_isShuttingDown || IsDisposed || _wvInitializing || !_wvReady) return;
            if (!IsWebViewBrowserAlive())
                await InitOrRecreateWebViewAsync("Watchdog detected dead WebView2 browser process", forceRecreate: true);
        };

        _sharedTelemetryTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _sharedTelemetryTimer.Tick += (_, _) => WriteSharedTelemetrySnapshot();

        Load += async (_, _) =>
        {
            await EnsureInitialStartupAsync();
        };

        FormClosing += (_, e) =>
        {
            if (!_allowRealExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide(); // Zero intrusive tray balloon popups!
                NotifyWebViewWindowState();
            }
            else
            {
                _isShuttingDown = true;
                _sharedTelemetryTimer.Stop();
                _sharedTelemetryTimer.Dispose();
                DisposeSharedTelemetryBuffer();
                _wvWatchdog.Stop();
                _wvWatchdog.Dispose();
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                if (PcProfileManager.Current.PortableUsbMode && !string.IsNullOrEmpty(_portableTempWebViewDir))
                {
                    try { _webView?.Dispose(); _webView = null; } catch { }
                    string dirToClean = _portableTempWebViewDir;
                    Task.Run(async () =>
                    {
                        await Task.Delay(250);
                        try { if (Directory.Exists(dirToClean)) Directory.Delete(dirToClean, true); } catch { }
                    });
                }
            }
        };
    }

    private string _portableTempWebViewDir = "";

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint STILL_ACTIVE = 259;

    private bool IsWebViewBrowserAlive()
    {
        uint bpid;
        try
        {
            if (_webView == null || _webView.IsDisposed || _webView.CoreWebView2 == null)
                return false;
            bpid = _webView.CoreWebView2.BrowserProcessId;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
        if (bpid == 0) return false;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, bpid);
        if (hProc == IntPtr.Zero) return false;
        try
        {
            return GetExitCodeProcess(hProc, out uint exitCode) && exitCode == STILL_ACTIVE;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    private void DisposeSharedTelemetryBuffer()
    {
        var buf = Interlocked.Exchange(ref _sharedTelemetryBuffer, null);
        if (buf != null)
        {
            try { buf.Dispose(); } catch { }
        }
    }

    private void WriteSharedTelemetrySnapshot()
    {
        var buf = _sharedTelemetryBuffer;
        if (buf == null || _isShuttingDown || IsDisposed) return;
        try
        {
            var snap = _gameOverlay.GetLiveSnapshot();
            bool minimizedOrHidden = !Visible || WindowState == FormWindowState.Minimized;
            Span<double> slots = stackalloc double[16];
            slots[0] = Interlocked.Increment(ref _sharedTelemetrySeq);
            slots[1] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            slots[2] = snap.LiveFps;
            slots[3] = snap.FrameMs;
            slots[4] = snap.CpuUtil ?? snap.SysCpuPct;
            slots[5] = snap.GpuUtil ?? 0.0;
            slots[6] = snap.VramUsedGb * 1024.0;
            slots[7] = snap.SysRamUsedGb;
            slots[8] = 0.0;
            slots[9] = snap.IsGameActive ? 1.0 : 0.0;
            slots[10] = minimizedOrHidden ? 1.0 : 0.0;

            using var stream = buf.OpenStream();
            stream.Position = 0;
            stream.Write(MemoryMarshal.AsBytes(slots));
        }
        catch { }
    }

    private static string ResolveStaticAssetContentType(string filePath) =>
        Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".js" or ".mjs" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".ico" => "image/x-icon",
            ".woff2" => "font/woff2",
            ".json" => "application/json; charset=utf-8",
            _ => "application/octet-stream"
        };

    // Terminal failures need an explicit user choice. Never spawn browsers from a repeating timer.
    private void PauseWebViewRecovery(string reason)
    {
        if (_recoveryPanel != null || _isShuttingDown || IsDisposed) return;
        _wvReady = false;
        _wvWatchdog.Stop();
        _sharedTelemetryTimer.Stop();
        _runner.Log("WebView2", "Recovery paused. Choose Retry or Open in browser.", reason, true);
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Color.FromArgb(8, 17, 26),
            ForeColor = Color.White, Padding = new Padding(28), AutoScroll = true,
            FlowDirection = FlowDirection.TopDown, WrapContents = false
        };
        _recoveryPanel = panel;
        panel.Controls.Add(new Label
        {
            Text = "UCC could not keep its embedded window open.\r\nAutomatic retries paused. The local service is still running.\r\n" + reason,
            AutoSize = true, Padding = new Padding(0, 0, 0, 14), MaximumSize = new Size(640, 0)
        });
        var retry = new Button { Text = "Retry embedded window", AutoSize = true, ForeColor = Color.Black, BackColor = Color.White };
        var browser = new Button { Text = "Open in browser", AutoSize = true, ForeColor = Color.Black, BackColor = Color.White };
        var exit = new Button { Text = "Exit UCC", AutoSize = true, ForeColor = Color.Black, BackColor = Color.White };
        panel.Controls.AddRange(new Control[] { retry, browser, exit });
        try
        {
            if(string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString()))OfferRuntime();
        }
        catch(WebView2RuntimeNotFoundException){OfferRuntime();}
        catch(Exception ex){_runner.Log("WebView2","Runtime detection unavailable.",ex.GetType().Name,true);}
        void OfferRuntime()
        {
            var runtime=new Button {Text="Get WebView2 from Microsoft",AutoSize=true,ForeColor=Color.Black,BackColor=Color.White};
            runtime.Click+=(_,_)=>_runner.LaunchDetached("https://developer.microsoft.com/microsoft-edge/webview2/#download");
            panel.Controls.Add(runtime);
        }
        Controls.Add(panel);
        panel.BringToFront();
        retry.Click += async (_, _) =>
        {
            if (_wvInitializing || _recoveryPanel != panel) return;
            _recoveryPanel = null;
            Controls.Remove(panel);
            panel.Dispose();
            _wvRecoveryAttempts = 0;
            await InitOrRecreateWebViewAsync("Manual recovery", true);
            if (_wvReady && !_isShuttingDown && !IsDisposed) _wvWatchdog.Start();
        };
        browser.Click += (_, _) =>
        {
            try
            {
                string edge = UniversalPlatformResolver.ResolveEdgeBrowserExe();
                if (File.Exists(edge)) _runner.LaunchDetached(edge, $"--app=\"{_appUrl}\"");
                else _runner.LaunchDetached(_appUrl);
                Hide();
            }
            catch (Exception e) { browser.Text = "Open failed · " + e.GetType().Name + " · retry"; }
        };
        exit.Click += (_, _) => { _allowRealExit = true; Close(); };
    }

    private async Task InitOrRecreateWebViewAsync(string reason, bool forceRecreate)
    {
        if (_isShuttingDown || IsDisposed || _wvInitializing || _recoveryPanel != null) return;

        if (DateTime.UtcNow - _lastRecoveryUtc > TimeSpan.FromMinutes(2))
            _wvRecoveryAttempts = 0;

        if (forceRecreate)
        {
            _wvRecoveryAttempts++;
            _lastRecoveryUtc = DateTime.UtcNow;
            if (_wvRecoveryAttempts > 4)
            {
                PauseWebViewRecovery("Retry limit reached · " + reason);
                return;
            }
            _runner.Log("WebView2", $"Recreating WebView2 ({reason}) [attempt {_wvRecoveryAttempts}/4]", "", true);
        }

        _wvInitializing = true;
        _wvReady = false;
        try
        {
            if (_webView != null)
            {
                var old = _webView;
                _webView = null;
                _sharedTelemetryTimer.Stop();
                DisposeSharedTelemetryBuffer();
                Controls.Remove(old);
                try { old.Dispose(); } catch { }
                // Give the old browser process time to release the user data directory.
                if (forceRecreate) await Task.Delay(500 * Math.Max(1, _wvRecoveryAttempts));
                if (_isShuttingDown || IsDisposed) return;
            }

            var wv = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(6, 8, 13)
            };
            _webView = wv;
            Controls.Add(wv);
            wv.BringToFront();

            string userDataFolder = Program.ResolveWebView2UserDataFolder(
                ProcessRunner.GameToolsDir,
                PcProfileManager.Current.PortableUsbMode,
                Program.ActiveLoopbackPort,
                Program.EnableHostFeatures);
            if (PcProfileManager.Current.PortableUsbMode)
            {
                if (string.IsNullOrEmpty(_portableTempWebViewDir))
                    _portableTempWebViewDir = userDataFolder;
                else
                    userDataFolder = _portableTempWebViewDir;
                Directory.CreateDirectory(userDataFolder);
            }
            else
            {
                Directory.CreateDirectory(userDataFolder);
            }
            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            if (_isShuttingDown || IsDisposed || _webView != wv) return;

            await wv.EnsureCoreWebView2Async(env);
            StartupTimeline.Mark("WebView ready");
            if (_isShuttingDown || IsDisposed || _webView != wv) return;

            wv.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            wv.CoreWebView2.Settings.IsStatusBarEnabled = false;

            // Map wwwroot as a native WebView2 virtual host AND serve immutable /assets/* chunks directly
            // from in-process ReadOnlyMemoryStream so 0 of Chromium's 6 HTTP/1.1 loopback sockets are consumed!
            if (Directory.Exists(_wwwRoot))
            {
                try
                {
                    wv.CoreWebView2.SetVirtualHostNameToFolderMapping(
                        "appassets.ucc.local",
                        _wwwRoot,
                        CoreWebView2HostResourceAccessKind.Allow);
                }
                catch { }

                string assetsRoot = Path.GetFullPath(Path.Combine(_wwwRoot, "assets"));
                if (Directory.Exists(assetsRoot))
                {
                    string assetsPrefix = assetsRoot.EndsWith(Path.DirectorySeparatorChar)
                        ? assetsRoot
                        : assetsRoot + Path.DirectorySeparatorChar;
                    wv.CoreWebView2.AddWebResourceRequestedFilter("http://127.0.0.1:*/assets/*", CoreWebView2WebResourceContext.All);
                    wv.CoreWebView2.WebResourceRequested += (_, wre) =>
                    {
                        try
                        {
                            if (!string.Equals(wre.Request.Method, "GET", StringComparison.OrdinalIgnoreCase))
                                return;
                            if (!Uri.TryCreate(wre.Request.Uri, UriKind.Absolute, out var reqUri)
                                || reqUri.Scheme!=Uri.UriSchemeHttp || reqUri.Host!="127.0.0.1"
                                || reqUri.Port!=Program.ActiveLoopbackPort || new Uri(_appUrl).Port!=Program.ActiveLoopbackPort)
                                return;
                            const string marker = "/assets/";
                            int idx = reqUri.AbsolutePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                            if (idx < 0) return;
                            string relAsset = Uri.UnescapeDataString(reqUri.AbsolutePath[(idx + marker.Length)..])
                                .Replace('/', Path.DirectorySeparatorChar);
                            string candidate = Path.GetFullPath(Path.Combine(assetsRoot, relAsset));
                            if (!candidate.StartsWith(assetsPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
                                return;

                            byte[] rawBytes = File.ReadAllBytes(candidate);
                            var zeroCopyStream = new ReadOnlyMemoryStream(rawBytes);
                            string headers = $"Content-Type: {ResolveStaticAssetContentType(candidate)}\r\nCache-Control: public, max-age=31536000, immutable\r\nAccess-Control-Allow-Origin: *";
                            wre.Response = env.CreateWebResourceResponse(zeroCopyStream, 200, "OK", headers);
                        }
                        catch { }
                    };
                }
            }
            wv.CoreWebView2.PermissionRequested += (_, pe) =>
            {
                if (pe.PermissionKind == CoreWebView2PermissionKind.Microphone
                    && pe.Uri.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase))
                {
                    pe.State = CoreWebView2PermissionState.Allow;
                    pe.Handled = true;
                }
            };
            wv.CoreWebView2.ProcessFailed += (_, pf) =>
            {
                if (_webView != wv || _recoveryPanel != null || _wvInitializing || !_wvReady) return;
                _runner.Log("WebView2", $"ProcessFailed: {pf.ProcessFailedKind}", pf.Reason.ToString(), true);
                if (_isShuttingDown || IsDisposed || !IsHandleCreated) return;

                bool needsFullRecreate = pf.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
                if (needsFullRecreate)
                {
                    try
                    {
                        BeginInvoke(new Action(async () =>
                        {
                            if (_webView == wv && _wvReady) await InitOrRecreateWebViewAsync("Browser process exited", true);
                        }));
                    }
                    catch { }
                }
                else if (pf.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited
                      || pf.ProcessFailedKind == CoreWebView2ProcessFailedKind.FrameRenderProcessExited)
                {
                    try
                    {
                        BeginInvoke(new Action(async () =>
                        {
                            try
                            {
                                if (_webView != wv || !_wvReady || _recoveryPanel != null) return;
                                if (_webView?.CoreWebView2 != null) _webView.CoreWebView2.Reload();
                                else await InitOrRecreateWebViewAsync($"ProcessFailed:{pf.ProcessFailedKind}", forceRecreate: true);
                            }
                            catch
                            {
                                await InitOrRecreateWebViewAsync($"ReloadFailed:{pf.ProcessFailedKind}", forceRecreate: true);
                            }
                        }));
                    }
                    catch { }
                }
            };
            wv.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                string msg = e.TryGetWebMessageAsString();
                if (msg == "UCC_FIRST_FRAME" && Uri.TryCreate(e.Source, UriKind.Absolute, out var from)
                    && from.GetLeftPart(UriPartial.Authority).Equals(new Uri(_appUrl).GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                    StartupTimeline.Mark("First app frame");
                else if (msg == "QUIT_APP")
                {
                    _allowRealExit = true;
                    Close();
                }
                else if (msg == "MINIMIZE_TRAY")
                {
                    Hide();
                    NotifyWebViewWindowState();
                }
                else if (msg == "MINIMIZE_WINDOW")
                {
                    WindowState = FormWindowState.Minimized;
                    NotifyWebViewWindowState();
                }
                else if (msg == "TOGGLE_MAXIMIZE")
                {
                    WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                }
                else if (msg == "DRAG_WINDOW")
                {
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
                }
                else if (msg.StartsWith("RESIZE_WINDOW:", StringComparison.Ordinal))
                {
                    if (WindowState == FormWindowState.Maximized) return;
                    int ht = msg["RESIZE_WINDOW:".Length..] switch
                    {
                        "LEFT" => HTLEFT,
                        "RIGHT" => HTRIGHT,
                        "TOP" => HTTOP,
                        "TOPLEFT" => HTTOPLEFT,
                        "TOPRIGHT" => HTTOPRIGHT,
                        "BOTTOM" => HTBOTTOM,
                        "BOTTOMLEFT" => HTBOTTOMLEFT,
                        "BOTTOMRIGHT" => HTBOTTOMRIGHT,
                        _ => 0
                    };
                    if (ht != 0)
                    {
                        ReleaseCapture();
                        SendMessage(Handle, WM_NCLBUTTONDOWN, ht, 0);
                    }
                }
            };

            wv.CoreWebView2.NavigationCompleted += (_, navArgs) =>
            {
                if (navArgs.IsSuccess)
                {
                    if (wv.Source?.GetLeftPart(UriPartial.Authority) == new Uri(_appUrl).GetLeftPart(UriPartial.Authority))
                        StartupTimeline.Mark("Page loaded");
                    try
                    {
                        DisposeSharedTelemetryBuffer();
                        var sb = env.CreateSharedBuffer(128);
                        _sharedTelemetryBuffer = sb;
                        WriteSharedTelemetrySnapshot();
                        wv.CoreWebView2?.PostSharedBufferToScript(
                            sb,
                            CoreWebView2SharedBufferAccess.ReadOnly,
                            "{\"schema\":\"ucc-telemetry-f64-v1\",\"slots\":16}");
                        _sharedTelemetryTimer.Start();
                    }
                    catch { }
                }
                NotifyWebViewWindowState();
                if (_pendingOpenTvMode)
                {
                    _pendingOpenTvMode = false;
                    try { _ = wv.CoreWebView2?.ExecuteScriptAsync("window.dispatchEvent(new CustomEvent('ucc-open-tv-mode'));"); } catch { }
                }
            };
            wv.Source = new Uri(_appUrl);
            _wvReady = true;
        }
        catch (Exception ex)
        {
            _runner.Log("WebView2", $"WebView2 init error ({reason})", ex.Message, true);
            if (!forceRecreate && _wvRecoveryAttempts < 2)
            {
                _wvInitializing = false;
                await Task.Delay(600);
                await InitOrRecreateWebViewAsync("Retry after init error", forceRecreate: true);
                return;
            }

            // Recovery stays in the app. No repeated boot-time installer prompts.
            PauseWebViewRecovery("WebView2 initialization failed · " + ex.GetType().Name);
        }
        finally
        {
            _wvInitializing = false;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCCALCSIZE)
        {
            // Keep 100% borderless client area while preserving WS_THICKFRAME native side/corner drag-resizing & Windows 11 Snap!
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            base.WndProc(ref m);
            int lp = m.LParam.ToInt32();
            int sx = (short)(lp & 0xFFFF);
            int sy = (short)((lp >> 16) & 0xFFFF);
            Point pt = PointToClient(new Point(sx, sy));
            const int grip = 7;
            const int corner = 14;
            bool left = pt.X >= 0 && pt.X < grip;
            bool right = pt.X <= ClientSize.Width && pt.X > ClientSize.Width - grip;
            bool top = pt.Y >= 0 && pt.Y < grip;
            bool bottom = pt.Y <= ClientSize.Height && pt.Y > ClientSize.Height - grip;
            bool cLeft = pt.X >= 0 && pt.X < corner;
            bool cRight = pt.X <= ClientSize.Width && pt.X > ClientSize.Width - corner;
            bool cTop = pt.Y >= 0 && pt.Y < corner;
            bool cBottom = pt.Y <= ClientSize.Height && pt.Y > ClientSize.Height - corner;

            if ((top && cLeft) || (left && cTop)) { m.Result = (IntPtr)HTTOPLEFT; return; }
            if ((top && cRight) || (right && cTop)) { m.Result = (IntPtr)HTTOPRIGHT; return; }
            if ((bottom && cLeft) || (left && cBottom)) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
            if ((bottom && cRight) || (right && cBottom)) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
            if (left) { m.Result = (IntPtr)HTLEFT; return; }
            if (right) { m.Result = (IntPtr)HTRIGHT; return; }
            if (top) { m.Result = (IntPtr)HTTOP; return; }
            if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
            return;
        }
        if (m.Msg == LiveLibraryAndHardwareWatcherService.WM_DEVICECHANGE)
        {
            try { _onDeviceChange?.Invoke(m.WParam.ToInt32()); } catch { }
        }
        if (m.Msg == 0x0312 && m.WParam.ToInt32() == HOTKEY_ID_TOGGLE)
        {
            if (Visible && WindowState != FormWindowState.Minimized)
                Hide();
            else
                BringToFrontAndShow();
            return;
        }
        if (m.Msg == WM_GETMINMAXINFO)
        {
            base.WndProc(ref m);
            ApplyMaximizedBounds(m.LParam);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    private void ApplyMaximizedBounds(IntPtr lParam)
    {
        try
        {
            IntPtr monitor = MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return;

            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref mi)) return;

            var work = mi.rcWork;
            var mon = mi.rcMonitor;
            int left = work.left - mon.left;
            int top = work.top - mon.top;
            int width = work.right - work.left;
            int height = work.bottom - work.top;

            // Frameless maximized windows that match Monitor.Bounds pixel-for-pixel make Windows
            // classify the app as fullscreen and suppress hover-to-reveal on an auto-hide taskbar.
            // Reserve 2 physical px along the auto-hide taskbar edge so hovering always reveals it.
            if (work.left == mon.left && work.top == mon.top &&
                work.right == mon.right && work.bottom == mon.bottom &&
                IsTaskbarAutoHide(out uint edge))
            {
                const int gap = 2;
                switch (edge)
                {
                    case ABE_LEFT:   left += gap; width -= gap; break;
                    case ABE_TOP:    top += gap;  height -= gap; break;
                    case ABE_RIGHT:  width -= gap; break;
                    case ABE_BOTTOM: height -= gap; break;
                }
            }

            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMaxPosition.x = left;
            mmi.ptMaxPosition.y = top;
            mmi.ptMaxSize.x = width;
            mmi.ptMaxSize.y = height;
            mmi.ptMaxTrackSize.x = width;
            mmi.ptMaxTrackSize.y = height;
            Marshal.StructureToPtr(mmi, lParam, true);
        }
        catch { }
    }

    private static bool IsTaskbarAutoHide(out uint edge)
    {
        edge = ABE_BOTTOM;
        try
        {
            var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
            int state = SHAppBarMessage(ABM_GETSTATE, ref abd).ToInt32();
            if ((state & ABS_AUTOHIDE) == 0) return false;

            var posData = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>() };
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref posData) != IntPtr.Zero)
                edge = posData.uEdge;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private string WindowBoundsPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "window-bounds.json");
    private bool _restoringBounds;

    private void RestoreSavedWindowBounds(Rectangle fallbackWorkArea)
    {
        if (PcProfileManager.PortableIsolatedMode) return;
        _restoringBounds = true;
        try
        {
            if (!File.Exists(WindowBoundsPath)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(WindowBoundsPath));
            var r = doc.RootElement;
            int w = r.TryGetProperty("width", out var we) && we.TryGetInt32(out int wv) ? wv : Width;
            int h = r.TryGetProperty("height", out var he) && he.TryGetInt32(out int hv) ? hv : Height;
            int x = r.TryGetProperty("left", out var xe) && xe.TryGetInt32(out int xv) ? xv : -99999;
            int y = r.TryGetProperty("top", out var ye) && ye.TryGetInt32(out int yv) ? yv : -99999;
            bool max = r.TryGetProperty("maximized", out var me) && me.ValueKind == System.Text.Json.JsonValueKind.True;

            w = Math.Clamp(w, MinimumSize.Width, Math.Max(MinimumSize.Width, fallbackWorkArea.Width));
            h = Math.Clamp(h, MinimumSize.Height, Math.Max(MinimumSize.Height, fallbackWorkArea.Height));
            var candidate = new Rectangle(x, y, w, h);
            bool visibleOnAnyScreen = x != -99999 && y != -99999 && Screen.AllScreens.Any(s =>
            {
                var inter = Rectangle.Intersect(s.WorkingArea, candidate);
                return inter.Width >= 140 && inter.Height >= 100;
            });

            if (visibleOnAnyScreen)
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = candidate;
            }
            else
            {
                Width = w;
                Height = h;
            }
            if (max) WindowState = FormWindowState.Maximized;
        }
        catch { }
        finally { _restoringBounds = false; }
    }

    private void SaveCurrentWindowBounds()
    {
        if (_restoringBounds || _isShuttingDown || IsDisposed || !Visible || PcProfileManager.PortableIsolatedMode) return;
        if (WindowState == FormWindowState.Minimized) return;
        try
        {
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            if (b.Width < MinimumSize.Width || b.Height < MinimumSize.Height) return;
            string json = System.Text.Json.JsonSerializer.Serialize(new
            {
                left = b.Left,
                top = b.Top,
                width = b.Width,
                height = b.Height,
                maximized = WindowState == FormWindowState.Maximized
            });
            Directory.CreateDirectory(Path.GetDirectoryName(WindowBoundsPath)!);
            AtomicJsonStore.WriteText(WindowBoundsPath, json);
        }
        catch { }
    }

    private void NotifyWebViewWindowState()
    {
        try
        {
            WriteSharedTelemetrySnapshot();
            if (_webView?.CoreWebView2 == null) return;
            bool isMax = WindowState == FormWindowState.Maximized;
            bool isMinOrHidden = !Visible || WindowState == FormWindowState.Minimized;
            string minJs = isMinOrHidden ? "true" : "false";
            _ = _webView.CoreWebView2.ExecuteScriptAsync(
                $"window.__uccWindowMinimized={minJs};window.dispatchEvent(new CustomEvent('ucc-window-visibility',{{detail:{{minimized:{minJs}}}}}));window.dispatchEvent(new CustomEvent('ucc-window-state',{{detail:{{maximized:{(isMax ? "true" : "false")},minimized:{minJs}}}}}));");
        }
        catch { }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // Restore Windows taskbar minimize/restore, Aero Snap & native side/corner resizing on a frameless Form
            cp.Style |= 0x00020000; // WS_MINIMIZEBOX
            cp.Style |= 0x00010000; // WS_MAXIMIZEBOX
            cp.Style |= WS_THICKFRAME; // Native Win32 8-direction side/corner resize & Windows 11 Snap
            return cp;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SW_RESTORE = 9;

    public void ToggleVisibilityFromHotkey()
    {
        if (_isShuttingDown || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (Visible && WindowState != FormWindowState.Minimized) Hide();
                else BringToFrontAndShow();
            }));
        }
        catch { }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public bool IsShellWindowForeground()
    {
        if (_isShuttingDown || IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return false;
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (fg == Handle) return true;
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid == (uint)Environment.ProcessId) return true;
            if (_webView?.CoreWebView2 != null && pid == _webView.CoreWebView2.BrowserProcessId) return true;
        }
        catch { }
        return false;
    }

    public void ShowDesktopEventToast(LiveAppEvent ev)
    {
        if (_isShuttingDown || IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_isShuttingDown || IsDisposed) return;
                    // Only show native Windows tray balloon when UCC is minimized/hidden in tray
                    if (Visible && WindowState != FormWindowState.Minimized) return;
                    string title = string.IsNullOrWhiteSpace(ev.Title) ? "Ultimate Control Center" : ev.Title;
                    if (title.Length > 63) title = title[..60] + "...";
                    string body = !string.IsNullOrWhiteSpace(ev.BeforeValue) && !string.IsNullOrWhiteSpace(ev.AfterValue)
                        ? $"{ev.BeforeValue} -> {ev.AfterValue}" + (string.IsNullOrWhiteSpace(ev.Summary) ? "" : $" • {ev.Summary}")
                        : (string.IsNullOrWhiteSpace(ev.Summary) ? ev.Source : ev.Summary);
                    if (body.Length > 240) body = body[..237] + "...";
                    var icon = ev.Severity switch
                    {
                        "error" => ToolTipIcon.Error,
                        "warn" => ToolTipIcon.Warning,
                        _ => ToolTipIcon.Info
                    };
                    _trayIcon.ShowBalloonTip(4000, title, body, icon);
                }
                catch { }
            }));
        }
        catch { }
    }

    public void OpenTvFullscreenMode()
    {
        if (!_wvReady) _pendingOpenTvMode = true;
        BringToFrontAndShow();
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_wvReady && _webView?.CoreWebView2 != null)
                    {
                        _pendingOpenTvMode = false;
                        _ = _webView.CoreWebView2.ExecuteScriptAsync("window.dispatchEvent(new CustomEvent('ucc-open-tv-mode'));");
                    }
                }
                catch { }
            }));
        }
        catch { }
    }

    public void DispatchGlobalMediaKeyToWebView(string jsAction)
    {
        if (_isShuttingDown || IsDisposed || !IsHandleCreated) return;
        if(jsAction is not ("prev" or "next" or "stop" or "playPause"))return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_wvReady && _webView?.CoreWebView2 != null)
                        _ = _webView.CoreWebView2.ExecuteScriptAsync("window.__uccDrainMediaKeys?.();");
                }
                catch { }
            }));
        }
        catch { }
    }

    private async Task EnsureInitialStartupAsync()
    {
        if (_initialStartupStarted || _isShuttingDown || IsDisposed) return;
        _initialStartupStarted = true;
        await InitOrRecreateWebViewAsync("Initial startup", forceRecreate: false);
        if (_wvReady && !_isShuttingDown && !IsDisposed)
            _wvWatchdog.Start();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_suppressInitialShow && value)
        {
            // Keep the Form hidden on --start-minimized WITHOUT toggling ShowInTaskbar
            // (toggling ShowInTaskbar calls RecreateHandle(), destroying the HWND mid-WebView2 init and causing 0x80004004 E_ABORT).
            // WebView2 initializes cleanly on the first real visible Show() via Load -> EnsureInitialStartupAsync().
            _suppressInitialShow = false;
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
            return;
        }
        base.SetVisibleCore(value);
    }

    private void BringToFrontAndShow()
    {
        if (_isShuttingDown || IsDisposed) return;

        if (!ShowInTaskbar) ShowInTaskbar = true;
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
            ShowWindow(Handle, SW_RESTORE);
        }
        Activate();
        BringToFront();
        if (GetForegroundWindow() != Handle)
        {
            bool prevTop = TopMost;
            TopMost = true;
            TopMost = prevTop;
            SetForegroundWindow(Handle);
        }
        NotifyWebViewWindowState();

        if (_wvReady && !_wvInitializing && !IsWebViewBrowserAlive())
        {
            try { BeginInvoke(new Action(async () => await InitOrRecreateWebViewAsync("BringToFrontAndShow detected dead WebView2", forceRecreate: true))); } catch { }
        }
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(icoPath))
                return new Icon(icoPath);
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                var ex = Icon.ExtractAssociatedIcon(exePath);
                if (ex != null) return ex;
            }
        }
        catch { }
        return GenerateNeonIcon();
    }

    private static Icon GenerateNeonIcon()
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bgBrush = new LinearGradientBrush(new Rectangle(2, 2, 60, 60), Color.FromArgb(14, 20, 34), Color.FromArgb(6, 8, 14), 45f);
            using var borderPen = new Pen(Color.FromArgb(0, 229, 255), 3.5f);
            using var accentPen = new Pen(Color.FromArgb(255, 51, 102), 3.5f);

            var rect = new Rectangle(4, 4, 56, 56);
            g.FillEllipse(bgBrush, rect);
            g.DrawEllipse(borderPen, rect);

            g.DrawArc(accentPen, 17, 17, 30, 30, 0, 180);
            g.DrawLine(borderPen, 17, 18, 17, 33);
            g.DrawLine(borderPen, 47, 18, 47, 33);
            using var dotBrush = new SolidBrush(Color.FromArgb(0, 229, 255));
            g.FillEllipse(dotBrush, 28, 22, 8, 8);
        }

        string icoFile = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "app.ico");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(icoFile)!);
            IntPtr hIcon = bmp.GetHicon();
            using var ic = (Icon)Icon.FromHandle(hIcon).Clone();
            using var fs = File.Create(icoFile);
            ic.Save(fs);
            return (Icon)ic.Clone();
        }
        catch
        {
            return Icon.FromHandle(bmp.GetHicon());
        }
    }
}
