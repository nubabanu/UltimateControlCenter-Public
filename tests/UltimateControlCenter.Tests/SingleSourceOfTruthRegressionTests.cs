using System.Text;
using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

/// <summary>
/// Regression tests verifying v10.17.7 single-source-of-truth unification fixes:
/// - SteamID64 -> SteamID3 normalization (ActiveSteamUserId never corrupted)
/// - Section-scoped watcher patching & Ctrl+Alt+T toggle sync
/// - UniversalAutoOptimizer ExcludedGames preservation across policy toggles
/// - Canonical Cloud Sync filenames (no plural/non-existent JSON targets)
/// - Hardware-matched mpv.conf alang/slang persistence
/// - Mobile Remote PWA TelemetryRefreshMs injection
/// - Unified default Movies / TV Series folder names
/// - Static source guards preventing regression of broken Vue data bindings
/// </summary>
[CollectionDefinition("IsolatedPcProfile", DisableParallelization = true)]
public sealed class IsolatedPcProfileCollectionDefinition { }

[Collection("IsolatedPcProfile")]
public sealed class SingleSourceOfTruthRegressionTests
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
    public void NormalizeSteamUserIdToId3_Converts64BitAndPreserves32Bit()
    {
        Assert.Equal("52079950", PcProfileManager.NormalizeSteamUserIdToId3("76561198012345678"));
        Assert.Equal("52079950", PcProfileManager.NormalizeSteamUserIdToId3("52079950"));
        Assert.Equal("", PcProfileManager.NormalizeSteamUserIdToId3("   "));
        Assert.Equal("", PcProfileManager.NormalizeSteamUserIdToId3(null));
    }

    [Fact]
    public void DefaultMediaDirs_UseCanonicalMoviesAndTvSeriesNames()
    {
        var dirs = PcProfileManager.GetDefaultMediaDirs(@"C:\Users\Friend");
        Assert.EndsWith(@"Videos\Movies", dirs.MoviesDir, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(@"Videos\TV Series", dirs.TvSeriesDir, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(@"Music\UCC Library", dirs.MusicDir, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(@"\Games", dirs.GamesDir, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(@"\Downloads", dirs.DownloadsDir, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildHardwareMatchedMpvConfig_IncludesCanonicalAlangAndSlang()
    {
        string ultra = CompanionSetupService.BuildHardwareMatchedMpvConfig("ultra", 1200, false, "en", "tr");
        Assert.Contains("alang=en,eng", ultra);
        Assert.Contains("slang=tr,tur", ultra);
        Assert.Contains("target-peak=1200", ultra);

        string smooth = CompanionSetupService.BuildHardwareMatchedMpvConfig("smooth_laptop", 400, false, "de", "en");
        Assert.Contains("alang=de,ger,deu,en,eng", smooth);
        Assert.Contains("slang=en,eng", smooth);
    }

    [Fact]
    public void BuildMobileRemoteHtml_RespectsConfiguredTelemetryRefreshMs()
    {
        string html = MobileRemoteAndVoiceAlertsService.BuildMobileRemoteHtml("", 3200);
        Assert.Contains("setInterval(poll, 3200);", html);
        Assert.DoesNotContain("{{REFRESH_MS}}", html);

        string clampedLow = MobileRemoteAndVoiceAlertsService.BuildMobileRemoteHtml("", 100);
        Assert.Contains("setInterval(poll, 750);", clampedLow);
    }

    [Fact]
    public void Guardrail_CloudSyncTargetsRealCanonicalFilenames()
    {
        string path = Path.Combine(FindRepoRoot(), "src", "Services", "CloudPartyAndSyncService.cs");
        string code = File.ReadAllText(path);

        // Must NOT reference the 5 old non-existent filenames
        Assert.DoesNotContain("couple-taste-profile.json", code);
        Assert.DoesNotContain("game-journals.json", code);
        Assert.DoesNotContain("watched-diary.json", code);
        Assert.DoesNotContain("user-customizations.json", code);
        Assert.DoesNotContain("save-vault-index.json", code);

        // Must reference the real canonical filenames
        Assert.Contains("couple-taste-model-v2.json", code);
        Assert.Contains("couple-journal.json", code);
        Assert.Contains("cinema-user-state.json", code);
        Assert.Contains("tv-series-tracker.json", code);
        Assert.Contains("user-customization.json", code);
        Assert.Contains("hydra-save-snapshots.json", code);
    }

    [Fact]
    public void Guardrail_FixedVueBindingsNeverRegress()
    {
        string uiRoot = Path.Combine(FindRepoRoot(), "ui-src", "src");

        string perfPanel = File.ReadAllText(Path.Combine(uiRoot, "components", "PerformanceDriversPanel.vue"));
        Assert.DoesNotContain("va.pinnedToIgpu", perfPanel);
        Assert.DoesNotContain("va.name", perfPanel);
        Assert.Contains("va.offloadedToIgpu", perfPanel);
        Assert.Contains("va.label", perfPanel);

        string hybridPanel = File.ReadAllText(Path.Combine(uiRoot, "components", "AiHybridVisionAndHfPanel.vue"));
        Assert.DoesNotContain("hybrid.activeCooldowns", hybridPanel);
        Assert.Contains("hybrid.cooldowns?.[p.id]", hybridPanel);

        string rgbPanel = File.ReadAllText(Path.Combine(uiRoot, "components", "UniversalPeripheralStudioPanel.vue"));
        Assert.Contains("deviceIndex: overrides.deviceIndex ?? rgbTargetDeviceIndex.value", rgbPanel);

        string tvPanel = File.ReadAllText(Path.Combine(uiRoot, "components", "TvSeriesPanel.vue"));
        Assert.Contains("const dlLang = ref('');", tvPanel);
        Assert.Contains("effectiveDlLang", tvPanel);

        string musicView = File.ReadAllText(Path.Combine(uiRoot, "views", "MusicQobuzView.vue"));
        Assert.DoesNotContain("useViewPref('music', 'uSaveDir'", musicView);

        string discView = File.ReadAllText(Path.Combine(uiRoot, "views", "CloudDiscoveryView.vue"));
        Assert.DoesNotContain("&lang=en`", discView);

        string appVue = File.ReadAllText(Path.Combine(uiRoot, "App.vue"));
        Assert.Contains("watch(persistedUiMode", appVue);
    }

    [Fact]
    public void Guardrail_WatchersConfigPatch_UpdatesCtrlAltTAndPreservesUntouchedSections()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "ucc_test_watchers_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        string prevGt = PcProfileManager.Current.GameToolsDir;
        try
        {
            PcProfileManager.Initialize(gameToolsOverride: tmp, isolatedMode: true);
            var runner = new ProcessRunner();
            using var watchers = new NativeAutomationWatchersService(runner);

            // 1. Set a custom keyboard media step
            var kb = watchers.GetKeyboardMediaConfigSnapshot();
            kb.VolumeStepPct = 7;
            watchers.UpdateKeyboardMediaConfig(kb);

            // 2. Patch ONLY OLED section toggling Ctrl+Alt+T OFF (must sync shortcuts[toggle_tv] AND preserve VolumeStepPct=7)
            using var patchDoc = JsonDocument.Parse("{\"oled\":{\"enabled\":true,\"ctrlAltTToggleEnabled\":false,\"desktopIdleSeconds\":300}}");
            watchers.UpdateConfigPatch(patchDoc.RootElement);

            var snap = watchers.GetConfigSnapshot();
            Assert.False(snap.Oled.CtrlAltTToggleEnabled);
            var tvShortcut = (snap.Shortcuts ?? new List<GlobalShortcutBinding>()).FirstOrDefault(s => s.Id == "toggle_tv");
            Assert.NotNull(tvShortcut);
            Assert.False(tvShortcut!.Enabled);
            Assert.Equal(7, snap.KeyboardMedia.VolumeStepPct);

            // 3. Patch ONLY controller section (must NOT revert OLED or KeyboardMedia)
            using var ctrlDoc = JsonDocument.Parse("{\"controller\":{\"enabled\":true,\"mouseChord\":\"Start+L3\",\"tvToggleHoldSeconds\":2.5}}");
            watchers.UpdateConfigPatch(ctrlDoc.RootElement);
            var snap2 = watchers.GetConfigSnapshot();
            Assert.Equal("Start+L3", snap2.Controller.MouseChord);
            Assert.Equal("Start+L3", watchers.GetMouseChord());
            Assert.False(snap2.Oled.CtrlAltTToggleEnabled);
            Assert.Equal(7, snap2.KeyboardMedia.VolumeStepPct);
        }
        finally
        {
            PcProfileManager.Initialize(gameToolsOverride: prevGt, isolatedMode: false);
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void Guardrail_UniversalAutoOptimizer_UpdateConfigPreservesExcludedGames()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "ucc_test_autoopt_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        string prevGt = PcProfileManager.Current.GameToolsDir;
        try
        {
            PcProfileManager.Initialize(gameToolsOverride: tmp, isolatedMode: true);
            var runner = new ProcessRunner();
            using var watchers = new NativeAutomationWatchersService(runner);
            using var router = new NativeAudioRouterService(runner);
            var hdrGuard = new HdrGuardAndModUpdaterService(runner);
            var hwTv = new HardwareAndTvService(runner, hdrGuard, watchers);
            var audioMic = new AudioAndMicService(runner, watchers, router);
            var perfSvc = new PerformanceDriversService(runner, hwTv);
            using var autoOpt = new UniversalAutoOptimizerService(runner, hwTv, audioMic, perfSvc);

            autoOpt.ToggleGameExclusion("Elden Ring", true);
            var beforeJson = JsonSerializer.Serialize(autoOpt.GetStatus());
            Assert.Contains("Elden Ring", beforeJson);

            // Simulate Vue UniversalAutoOptimizerPanel posting booleans without excludedGames
            var incoming = new UniversalAutoOptimizerConfig { AutoOptimizeNewGamesOnScan = false };
            autoOpt.UpdateConfig(incoming);

            var afterJson = JsonSerializer.Serialize(autoOpt.GetStatus());
            Assert.Contains("Elden Ring", afterJson);
            using var doc = JsonDocument.Parse(afterJson);
            Assert.False(doc.RootElement.GetProperty("config").GetProperty("AutoOptimizeNewGamesOnScan").GetBoolean());
        }
        finally
        {
            PcProfileManager.Initialize(gameToolsOverride: prevGt, isolatedMode: false);
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void Guardrail_V10_17_8_P0AndFrontendFixes()
    {
        string repo = FindRepoRoot();
        string uiRoot = Path.Combine(repo, "ui-src", "src");

        string custView = File.ReadAllText(Path.Combine(uiRoot, "components", "CustomizationStudioView.vue"));
        Assert.Contains("async function saveServicesMatrix(changes)", custView);
        Assert.Contains("api('/api/customization/services-matrix', changes)", custView);
        Assert.DoesNotContain("api('/api/customization/services-matrix', { ...servicesForm })",custView);

        string gamesView = File.ReadAllText(Path.Combine(uiRoot, "views", "GamesStudioView.vue"));
        Assert.DoesNotContain("/api/playnite/settings", gamesView);
        Assert.Contains("/api/playnite-parity/settings", gamesView);

        string playniteEp = File.ReadAllText(Path.Combine(repo, "src", "Endpoints", "PlayniteParityEndpoints.cs"));
        Assert.Contains("MapGet(\"/api/playnite-parity/settings\"", playniteEp);
        Assert.Contains("MapPost(\"/api/playnite-parity/settings\"", playniteEp);

        string devPanel = File.ReadAllText(Path.Combine(uiRoot, "components", "DeviceWorkbenchPanel.vue"));
        Assert.Contains("let isUnmounted = false;", devPanel);
        Assert.Contains("if (isUnmounted) return;", devPanel);

        string discView = File.ReadAllText(Path.Combine(uiRoot, "views", "CloudDiscoveryView.vue"));
        Assert.Contains("onUnmounted(() =>", discView);
        Assert.Contains("stopPreview();", discView);

        string appStore = File.ReadAllText(Path.Combine(uiRoot, "stores", "appStore.js"));
        Assert.Contains("householdProfiles: null,", appStore);

        string jukebox = File.ReadAllText(Path.Combine(uiRoot, "composables", "useJukebox.js"));
        Assert.Contains("!applyRes?.skippedForGame", jukebox);
    }

    [Fact]
    public void Guardrail_V10_17_8_BackendCorrectnessAndHygiene()
    {
        string svcRoot = Path.Combine(FindRepoRoot(), "src", "Services");

        string achSvc = File.ReadAllText(Path.Combine(svcRoot, "AchievementPopupOverlayService.cs"));
        Assert.Contains("_watchedKeys.Clear();", achSvc);
        Assert.Contains("_steamStatsWatched = false;", achSvc);
        Assert.Contains("_nemirtingasWatched = false;", achSvc);

        string cloudSvc = File.ReadAllText(Path.Combine(svcRoot, "CloudPartyAndSyncService.cs"));
        Assert.Contains("_wsSendLock", cloudSvc);
        Assert.Contains("OnSyncFilesRestored", cloudSvc);

        string hydraSvc = File.ReadAllText(Path.Combine(svcRoot, "HydraParityService.cs"));
        Assert.Contains("forceMode.Equals(\"embedded\"", hydraSvc);
        Assert.Contains("emulatorId = e.EmulatorId, label = e.Label, path = e.Path", hydraSvc);

        string periphSvc = File.ReadAllText(Path.Combine(svcRoot, "UniversalPeripheralEngineService.cs"));
        Assert.Contains("CamelJsonOpts", periphSvc);
        Assert.Contains("SerializeToNode(allObj, CamelJsonOpts)", periphSvc);

        string wbSvc = File.ReadAllText(Path.Combine(svcRoot, "SelfTroubleshootingWorkbenchService.cs"));
        Assert.Contains("CamelJsonOpts", wbSvc);
        Assert.Contains("aiNode?[\"llamaInstalled\"]", wbSvc);
        Assert.Contains("inv?[\"totalInstalled\"]", wbSvc);

        string playniteSvc = File.ReadAllText(Path.Combine(svcRoot, "PlayniteParityService.cs"));
        Assert.Contains("_metricsOverlay.GetLiveSnapshot()", playniteSvc);

        string dlSvc = File.ReadAllText(Path.Combine(svcRoot, "DownloadsTrackerService.cs"));
        Assert.Contains("body.Equals(\"Ok.\", StringComparison.OrdinalIgnoreCase)", dlSvc);
    }

    [Fact]
    public void Guardrail_V10_17_8_FreshPcLangAndOledResetDoesNotClobberGpuLock()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "ucc_test_v10178_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        string prevGt = PcProfileManager.Current.GameToolsDir;
        try
        {
            PcProfileManager.Initialize(gameToolsOverride: tmp, isolatedMode: true);
            var runner = new ProcessRunner();

            // Fresh PC without cinema-user-state.json must not hard-force German ("de")
            var cinema = new CinemaAndSystemService(runner);
            var (ca, cs) = cinema.GetGlobalLanguages();
            Assert.Equal("", ca);
            Assert.Equal("", cs);

            // Resetting OLED section must NOT clear IsGpuTuned24x7LockedStatic when EqCinema.LockGpuTuned24x7 is true
            using var watchers = new NativeAutomationWatchersService(runner);
            using var eqDoc = JsonDocument.Parse("{\"eqCinema\":{\"enabled\":true,\"lockGpuTuned24x7\":true}}");
            watchers.UpdateConfigPatch(eqDoc.RootElement);
            Assert.True(NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic);

            watchers.ResetWatcherSection("oled");
            Assert.True(NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic);
        }
        finally
        {
            PcProfileManager.Initialize(gameToolsOverride: prevGt, isolatedMode: false);
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void LiveEventBus_EmitAndUnifiedLedgerBridge_TracksBeforeAfterAndUndo()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "ucc_test_events_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        string prevGt = PcProfileManager.Current.GameToolsDir;
        try
        {
            PcProfileManager.Initialize(gameToolsOverride: tmp, isolatedMode: true);
            var runner = new ProcessRunner();
            var autoOpt = new AutoOptimizerAndNotificationsService(runner, null!, null!, null!, null!, null!, null!, null!, null!);
            using var busSvc = new LiveEventBusService(runner, autoOpt);
            busSvc.AttachRuntimeBridges();

            LiveEventBus.ClearHistory();
            long baseSeq = LiveEventBus.GetLatestSeq();

            var ev1 = LiveEventBus.Emit(
                "download_finished",
                "Download Finished: Hollow Knight",
                "Extracted & registered cleanly.",
                severity: "success",
                afterValue: "Ready",
                details: new[] { "Saved to K:\\Games\\Hollow Knight", "Auto-refreshed Games library" },
                refreshTargets: new[] { "downloads", "games", "quickhub" },
                jumpTarget: LiveEventBus.BuildJumpForDomain("games"),
                source: "UnitTest");

            Assert.True(ev1.Seq > baseSeq);
            Assert.Equal("download_finished", ev1.Category);
            Assert.Contains("games", ev1.RefreshTargets);
            Assert.Equal("tab-games", ev1.JumpTarget?.Tab);

            // UnifiedChangeLedger bridge must automatically emit an action_applied event with Before -> After & Undo!
            var ledger = UnifiedChangeLedger.RecordChange(
                "Display",
                "HDR Toggle",
                "Disabled",
                "Enabled",
                "restore_display",
                new Dictionary<string, string> { ["mode"] = "Desk" });

            var since = LiveEventBus.GetEventsSince(ev1.Seq);
            var bridged = since.FirstOrDefault(e => e.Undo?.LedgerEntryId == ledger.Id);
            Assert.NotNull(bridged);
            Assert.Equal("Disabled", bridged!.BeforeValue);
            Assert.Equal("Enabled", bridged.AfterValue);
            Assert.Equal("revert_ledger", bridged.Undo!.Kind);
            Assert.False(bridged.Undone);

            UnifiedChangeLedger.MarkReverted(ledger.Id);
            var afterUndo = LiveEventBus.GetHistory("all", 20).FirstOrDefault(e => e.Id == bridged.Id);
            Assert.NotNull(afterUndo);
            Assert.True(afterUndo!.Undone);
        }
        finally
        {
            PcProfileManager.Initialize(gameToolsOverride: prevGt, isolatedMode: false);
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void NotificationPolicy_V10_18_DefaultsCategoryTogglesAndSchemaMigration()
    {
        string tmp = Path.Combine(Path.GetTempPath(), "ucc_test_notif18_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        string prevGt = PcProfileManager.Current.GameToolsDir;
        bool prevSilence = AutoOptimizerAndNotificationsService.IsGlobalSilenceActiveStatic;
        try
        {
            AutoOptimizerAndNotificationsService.IsGlobalSilenceActiveStatic = false;
            PcProfileManager.Initialize(gameToolsOverride: tmp, isolatedMode: true);
            var runner = new ProcessRunner();

            // 1. Fresh install defaults to rich_popup ON with all 6 categories ON
            var svc1 = new AutoOptimizerAndNotificationsService(runner, null!, null!, null!, null!, null!, null!, null!, null!);
            var pol1 = svc1.LoadNotifPolicy();
            Assert.Equal("rich_popup", pol1.UiMode);
            Assert.True(pol1.PopupsMasterEnabled);
            Assert.True(pol1.DesktopToastWhenMinimized);
            Assert.True(pol1.AutoRefreshRelatedViews);
            Assert.True(svc1.IsPopupCategoryEnabled("download_started"));
            Assert.True(svc1.IsPopupCategoryEnabled("download_finished"));
            Assert.True(svc1.IsPopupCategoryEnabled("action_applied"));
            Assert.True(svc1.IsPopupCategoryEnabled("scene_autotune"));
            Assert.True(svc1.IsPopupCategoryEnabled("hardware_audio_display"));
            Assert.True(svc1.IsPopupCategoryEnabled("error_warning"));

            // 2. Toggle single category OFF while keeping others ON
            using (var patchDoc = JsonDocument.Parse("{\"categories\":{\"downloadStarted\":false}}"))
            {
                svc1.UpdateNotificationsPolicy(patchDoc.RootElement);
            }
            Assert.False(svc1.IsPopupCategoryEnabled("download_started"));
            Assert.True(svc1.IsPopupCategoryEnabled("download_finished"));

            // 3. Master switch OFF disables all categories, ON restores them
            using (var offDoc = JsonDocument.Parse("{\"popupsMasterEnabled\":false}"))
            {
                svc1.UpdateNotificationsPolicy(offDoc.RootElement);
            }
            Assert.False(svc1.IsPopupCategoryEnabled("download_finished"));
            Assert.False(svc1.IsPopupCategoryEnabled("error_warning"));

            using (var onDoc = JsonDocument.Parse("{\"popupsMasterEnabled\":true}"))
            {
                svc1.UpdateNotificationsPolicy(onDoc.RootElement);
            }
            Assert.True(svc1.IsPopupCategoryEnabled("download_finished"));
            Assert.False(svc1.IsPopupCategoryEnabled("download_started")); // individual preference preserved!

            // 4. Schema v1 (pre-v10.18 silent_inline without GlobalSilenceActive) auto-migrates to rich_popup ON
            string polPath = Path.Combine(tmp, "ControlCenter", "notification-policy.json");
            File.WriteAllText(polPath, "{\"UiMode\":\"silent_inline\",\"SuppressScriptPopups\":true,\"GlobalSilenceActive\":false}");
            var svc2 = new AutoOptimizerAndNotificationsService(runner, null!, null!, null!, null!, null!, null!, null!, null!);
            var migrated = svc2.LoadNotifPolicy();
            Assert.Equal(2, migrated.PopupsSchemaVersion);
            Assert.Equal("rich_popup", migrated.UiMode);
            Assert.True(migrated.PopupsMasterEnabled);
        }
        finally
        {
            AutoOptimizerAndNotificationsService.IsGlobalSilenceActiveStatic = prevSilence;
            PcProfileManager.Initialize(gameToolsOverride: prevGt, isolatedMode: false);
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void Guardrail_V10_18_LiveEventPopupsSseDrawerAndAutoRefresh()
    {
        string repo = FindRepoRoot();
        string uiRoot = Path.Combine(repo, "ui-src", "src");

        string ep = File.ReadAllText(Path.Combine(repo, "src", "Endpoints", "LiveEventsEndpoints.cs"));
        Assert.Contains("MapGet(\"/api/events/stream\"", ep);
        Assert.Contains("MapGet(\"/api/events/history\"", ep);
        Assert.Contains("MapPost(\"/api/events/test\"", ep);

        string store = File.ReadAllText(Path.Combine(uiRoot, "stores", "appStore.js"));
        Assert.Contains("startLiveEventStream", store);
        Assert.Contains("triggerAutoRefreshes", store);
        Assert.Contains("executeLiveEventUndo", store);
        Assert.Contains("toggleMasterPopupsQuick", store);

        string popups = File.ReadAllText(Path.Combine(uiRoot, "components", "LiveEventPopups.vue"));
        Assert.Contains("executeLiveEventJump", popups);
        Assert.Contains("executeLiveEventUndo", popups);
        Assert.Contains("muteThisCategory", popups);

        string drawer = File.ReadAllText(Path.Combine(uiRoot, "components", "AppliedEventsDrawer.vue"));
        Assert.Contains("Pop-Up Toggles &amp; Test", drawer);
        Assert.Contains("popupsMasterEnabled", drawer);

        string appVue = File.ReadAllText(Path.Combine(uiRoot, "App.vue"));
        Assert.Contains("<LiveEventPopups />", appVue);
        Assert.Contains("<AppliedEventsDrawer", appVue);
        Assert.Contains("startLiveEventStream()", appVue);

        string dlView = File.ReadAllText(Path.Combine(uiRoot, "views", "DownloadsCenterView.vue"));
        Assert.Contains("ucc-refresh-downloads", dlView);

        string tvPanel = File.ReadAllText(Path.Combine(uiRoot, "components", "TvSeriesPanel.vue"));
        Assert.Contains("ucc-refresh-tv", tvPanel);
    }

    [Fact]
    public void Guardrail_V10_18_1_NoCoreAudioShutdownDeadlockOrZombieMutex()
    {
        string repo = FindRepoRoot();
        string audioSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "AudioAndMicService.cs"));
        string autoOptSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "UniversalAutoOptimizerService.cs"));
        string programCs = File.ReadAllText(Path.Combine(repo, "src", "Program.cs"));

        // 1. AudioAndMicService must offload OnDefaultVolumeNotification off CoreAudio's RPC callback thread,
        //    coalesce volume wheel steps, and implement IDisposable with bounded shutdown wait.
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(UltimateControlCenter.Services.AudioAndMicService)));
        Assert.Contains("DrainDeferredVolumeSyncLoop", audioSvc);
        Assert.Contains("DrainCoalescedVolumeWheelAsync", audioSvc);
        Assert.Contains("unsub.Wait(400);", audioSvc);

        // 2. UniversalAutoOptimizerService must bind CoreAudio notification on MTA Task.Run (never STA)
        //    and bound UnregisterEndpointNotificationCallback on Dispose.
        Assert.Contains("MUST be created on an MTA background thread", autoOptSvc);
        Assert.Contains("unreg.Wait(400);", autoOptSvc);

        // 3. Program.cs must release showEvent + single-instance mutex immediately after Application.Run,
        //    arm a hard shutdown watchdog, and open on single left-click on the tray icon.
        Assert.Contains("mutex.ReleaseMutex();", programCs);
        Assert.Contains("Environment.Exit(0);", programCs);
        Assert.Contains("e.Button == MouseButtons.Left", programCs);
    }

    [Fact]
    public void Guardrail_V10_18_2_PerGameOfficialDlcSelectionAndParadoxToggle()
    {
        string repo = FindRepoRoot();
        string modal = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "GameStudioModal.vue"));
        Assert.Contains("selectedFreeDlcIds", modal);
        Assert.Contains("claimFreeDlcsBatch", modal);
        Assert.Contains("Manage Owned in Steam", modal);
        Assert.Contains("toggleGameParadoxDlc", modal);
        Assert.Contains("toggleAllGameParadoxDlcs", modal);
    }

    [Fact]
    public void Updater_V10_18_3_StrictlySeparatesDeltaPatchesFromFullRedownloads()
    {
        // True delta patches
        Assert.True(UniversalGameUpdaterService.IsDeltaPatchCandidate("hydra-patch", "Cyberpunk 2077 Update v2.12 to v2.13", true));
        Assert.True(UniversalGameUpdaterService.IsDeltaPatchCandidate("hydra", "Elden Ring Update v1.16-ElAmigos", false));
        Assert.True(UniversalGameUpdaterService.IsDeltaPatchCandidate("hydra", "Factorio Patch Only v2.1.28", false));
        Assert.True(UniversalGameUpdaterService.IsDeltaPatchCandidate("hydra", "Hades II v1.0.1 -> v1.0.2", false));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate("gog-official", "Factorio GOG Build 2.1.28", false));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate("legendary-epic", "Control (1.30)", false));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate("github-release", "OpenRCT2 v0.4.18", false));

        // Full-game re-downloads MUST NOT be classified as delta patches!
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate("hydra-full", "Kingdom Come Deliverance II v1.5.58 (GOG)", false));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate("hydra-full", "Streets.of.Rage.4.v07.Incl.ALL.DLCs", false));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate("hydra", "Resident Evil 4 v1.5.9.0 Portable", false));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate("hydra", "Persona 5 Royal v1.3B Complete Edition Repack", false));

        // ClassifyUpdateDelivery separates delta_patch vs full_redownload vs patch_announced
        var fullOnly = new CachedUpstreamCheckResult
        {
            UpdateAvailable = true,
            Candidates = new List<UpstreamUpdateCandidate>
            {
                new()
                {
                    Kind = "hydra-full",
                    ReleaseTitle = "Tainted Grail v1.32",
                    FileSize = "26.37 GB",
                    IsPatchOnly = false,
                    IsNewerThanLocal = true,
                    Links = new List<UpstreamLinkOption> { new() { Uri = "https://example.com/full.7z", IsDirectInApp = true } }
                }
            }
        };
        var dFull = UniversalGameUpdaterService.ClassifyUpdateDelivery("DRM-Free", false, true, fullOnly);
        Assert.Equal("full_redownload", dFull.Type);
        Assert.False(dFull.HasDeltaPatch);
        Assert.True(dFull.HasFullRedownload);
        Assert.Equal("26.37 GB", dFull.FullBuildSize);

        var deltaAvail = new CachedUpstreamCheckResult
        {
            UpdateAvailable = true,
            Candidates = new List<UpstreamUpdateCandidate>
            {
                new()
                {
                    Kind = "hydra-patch",
                    ReleaseTitle = "Tainted Grail Update v1.25 to v1.32-ElAmigos",
                    FileSize = "480 MB",
                    IsPatchOnly = true,
                    IsNewerThanLocal = true,
                    Links = new List<UpstreamLinkOption> { new() { Uri = "https://example.com/patch.rar", IsDirectInApp = true } }
                }
            }
        };
        var dDelta = UniversalGameUpdaterService.ClassifyUpdateDelivery("DRM-Free", false, true, deltaAvail);
        Assert.Equal("delta_patch", dDelta.Type);
        Assert.True(dDelta.HasDeltaPatch);
        Assert.Equal("480 MB", dDelta.DeltaPatchSize);

        var announcedOnly = new CachedUpstreamCheckResult
        {
            UpdateAvailable = true,
            // Even when older/same-version archives exist in Candidates, IsNewerThanLocal == false MUST stay patch_announced!
            Candidates = new List<UpstreamUpdateCandidate>
            {
                new()
                {
                    Kind = "hydra-full",
                    ReleaseTitle = "Happy Wheels v1.99.2",
                    FileSize = "368.6 MB",
                    IsPatchOnly = false,
                    IsNewerThanLocal = false,
                    Links = new List<UpstreamLinkOption> { new() { Uri = "https://example.com/old.zip", IsDirectInApp = true } }
                }
            }
        };
        var dAnn = UniversalGameUpdaterService.ClassifyUpdateDelivery("DRM-Free", false, true, announcedOnly);
        Assert.Equal("patch_announced", dAnn.Type);
        Assert.False(dAnn.HasDeltaPatch);
        Assert.False(dAnn.HasFullRedownload);

        // UI & API guardrail
        string repo = FindRepoRoot();
        string modal = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "GameUpdateCenterModal.vue"));
        string dlView = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "DownloadsCenterView.vue"));
        Assert.Contains("Review patch packages", modal);
        Assert.Contains("FULL RE-DOWNLOAD", modal);
        Assert.Contains("Review patch packages", dlView);
        Assert.Contains("Review source", dlView);
    }

    [Fact]
    public void OfflineCloud_SteamBinaryVdfAndUserStats_DiscoversOwnedGamesFiltersDlcsToolsAndRevoked()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ucc-v1019-steam-" + Guid.NewGuid().ToString("N")[..8]);
        string tempTools = Path.Combine(tempRoot, "GameTools");
        string tempSteam = Path.Combine(tempRoot, "Steam");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempSteam, "appcache", "appinfo"));
            Directory.CreateDirectory(Path.Combine(tempSteam, "steamapps"));
            Directory.CreateDirectory(Path.Combine(tempSteam, "userdata", "123456", "config"));
            Directory.CreateDirectory(Path.Combine(tempSteam, "userdata", "123456", "7", "remote"));
            PcProfileManager.Initialize(tempTools, tempTools, null, isolatedMode: true);

            // Mark AppID 570 as already installed on disk so offline cloud scanner does not emit a duplicate cloud card
            File.WriteAllText(Path.Combine(tempSteam, "steamapps", "appmanifest_570.acf"), "\"AppState\"\n{\n\t\"appid\"\t\"570\"\n}\n");

            // Write localconfig.vdf (2430 min = 40.5 hrs on AppID 620) & sharedconfig.vdf (favorite on 620)
            File.WriteAllText(Path.Combine(tempSteam, "userdata", "123456", "config", "localconfig.vdf"),
                "\"UserLocalConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"apps\"\n\t\t\t\t{\n\t\t\t\t\t\"620\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"Playtime\"\t\t\"2430\"\n\t\t\t\t\t\t\"LastPlayed\"\t\t\"1760000000\"\n\t\t\t\t\t}\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n");
            File.WriteAllText(Path.Combine(tempSteam, "userdata", "123456", "7", "remote", "sharedconfig.vdf"),
                "\"UserRoamingConfigStore\"\n{\n\t\"Software\"\n\t{\n\t\t\"Valve\"\n\t\t{\n\t\t\t\"Steam\"\n\t\t\t{\n\t\t\t\t\"apps\"\n\t\t\t\t{\n\t\t\t\t\t\"620\"\n\t\t\t\t\t{\n\t\t\t\t\t\t\"tags\"\n\t\t\t\t\t\t{\n\t\t\t\t\t\t\t\"0\"\t\t\"favorite\"\n\t\t\t\t\t\t}\n\t\t\t\t\t}\n\t\t\t\t}\n\t\t\t}\n\t\t}\n\t}\n}\n");

            // Build synthetic packageinfo.vdf (Binary VDF v28 = 0x06565528):
            // - pkgId 0 (anonymous base package with 4000 -> ignored)
            // - pkgId 1001 (status 0 active owned package -> 620 Portal 2, 621 DLC, 570 Installed, 228980 Redist)
            // - pkgId 1002 (status 2 revoked free-weekend package -> 999 -> ignored!)
            using (var pms = new MemoryStream())
            using (var pw = new BinaryWriter(pms, Encoding.UTF8, leaveOpen: true))
            {
                static void WriteCStr(BinaryWriter w, string s) { w.Write(Encoding.UTF8.GetBytes(s)); w.Write((byte)0); }
                static void WritePkg(BinaryWriter w, uint pkgId, int status, uint[] appIds)
                {
                    w.Write(pkgId);
                    w.Write(new byte[32]); // 20B SHA1 + 4B change + 8B token
                    w.Write((byte)0x00); WriteCStr(w, pkgId.ToString());
                    w.Write((byte)0x02); WriteCStr(w, "status"); w.Write(status);
                    w.Write((byte)0x00); WriteCStr(w, "appids");
                    for (int i = 0; i < appIds.Length; i++)
                    {
                        w.Write((byte)0x02); WriteCStr(w, i.ToString()); w.Write((int)appIds[i]);
                    }
                    w.Write((byte)0x08); // end appids
                    w.Write((byte)0x08); // end pkg map
                    w.Write((byte)0x08); // end root entry
                }

                pw.Write(0x06565528u);
                pw.Write(1u);
                WritePkg(pw, 0u, 0, new uint[] { 4000u });
                WritePkg(pw, 1001u, 0, new uint[] { 620u, 621u, 570u, 228980u });
                WritePkg(pw, 1002u, 2, new uint[] { 999u });
                pw.Write(0xFFFFFFFFu);
                pw.Flush();
                File.WriteAllBytes(Path.Combine(tempSteam, "appcache", "packageinfo.vdf"), pms.ToArray());
            }

            // Build synthetic sharded appinfo_00.vdf (Binary VDF v29 = 0x0756442A)
            string[] strTable = { "appinfo", "appid", "common", "name", "type", "metacritic_score", "steam_release_date", "associations", "0", "developer" };
            byte[] BuildAppPayload(uint appId, string name, string appType, string dev, int mc, int relTs)
            {
                using var ems = new MemoryStream();
                using var ew = new BinaryWriter(ems, Encoding.UTF8, leaveOpen: true);
                ew.Write(new byte[20]); // 20-byte SHA1 prefix
                ew.Write((byte)0x00); ew.Write(0); // appinfo
                ew.Write((byte)0x02); ew.Write(1); ew.Write((int)appId);
                ew.Write((byte)0x00); ew.Write(2); // common
                ew.Write((byte)0x01); ew.Write(3); ew.Write(Encoding.UTF8.GetBytes(name)); ew.Write((byte)0);
                ew.Write((byte)0x01); ew.Write(4); ew.Write(Encoding.UTF8.GetBytes(appType)); ew.Write((byte)0);
                if (mc > 0) { ew.Write((byte)0x02); ew.Write(5); ew.Write(mc); }
                if (relTs > 0) { ew.Write((byte)0x02); ew.Write(6); ew.Write(relTs); }
                if (!string.IsNullOrEmpty(dev))
                {
                    ew.Write((byte)0x00); ew.Write(7); // associations
                    ew.Write((byte)0x00); ew.Write(8); // "0"
                    ew.Write((byte)0x01); ew.Write(4); ew.Write(Encoding.UTF8.GetBytes("developer")); ew.Write((byte)0);
                    ew.Write((byte)0x01); ew.Write(3); ew.Write(Encoding.UTF8.GetBytes(dev)); ew.Write((byte)0);
                    ew.Write((byte)0x08); // end "0"
                    ew.Write((byte)0x08); // end associations
                }
                ew.Write((byte)0x08); // end common
                ew.Write((byte)0x08); // end appinfo
                ew.Write((byte)0x08); // end entry
                ew.Flush();
                return ems.ToArray();
            }

            var appPayloads = new (uint AppId, byte[] Data)[]
            {
                (570u, BuildAppPayload(570u, "Dota 2", "game", "Valve", 90, 1373328000)),
                (620u, BuildAppPayload(620u, "Portal 2", "game", "Valve", 95, 1303171200)),
                (621u, BuildAppPayload(621u, "Portal 2 Soundtrack", "dlc", "Valve", 0, 0)),
                (999u, BuildAppPayload(999u, "Revoked Weekend Game", "game", "Studio", 80, 0)),
                (4000u, BuildAppPayload(4000u, "Source Dedicated Tool", "tool", "Valve", 0, 0)),
                (228980u, BuildAppPayload(228980u, "Steamworks Common Redistributables", "game", "Valve", 0, 0))
            };

            byte[] strBytesArr;
            using (var sms = new MemoryStream())
            {
                foreach (var s in strTable)
                {
                    var b = Encoding.UTF8.GetBytes(s);
                    sms.Write(b, 0, b.Length);
                    sms.WriteByte(0);
                }
                strBytesArr = sms.ToArray();
            }

            using (var ams = new MemoryStream())
            using (var aw = new BinaryWriter(ams, Encoding.UTF8, leaveOpen: true))
            {
                uint entryCount = (uint)appPayloads.Length;
                uint dirBytes = entryCount * 80u;
                uint totalPayBytes = (uint)appPayloads.Sum(x => x.Data.Length);

                aw.Write(0x0756442Au); // magic
                aw.Write(1u);          // universe
                aw.Write(0u);          // reserved
                aw.Write(256u);        // shard count
                aw.Write(entryCount);  // off=16
                aw.Write(dirBytes);    // off=20
                aw.Write((uint)strTable.Length); // off=24
                aw.Write((uint)strBytesArr.Length); // off=28
                aw.Write(totalPayBytes); // off=32
                aw.Write(0u);          // off=36
                aw.Write(0u);          // off=40 -> 44-byte header!

                uint curOff = 0;
                foreach (var ap in appPayloads)
                {
                    aw.Write(ap.AppId);
                    aw.Write(curOff);
                    aw.Write((uint)ap.Data.Length);
                    aw.Write(new byte[68]); // pad to 80-byte directory stride
                    curOff += (uint)ap.Data.Length;
                }
                aw.Write(strBytesArr);
                foreach (var ap in appPayloads)
                    aw.Write(ap.Data);
                aw.Flush();
                File.WriteAllBytes(Path.Combine(tempSteam, "appcache", "appinfo", "appinfo_00.vdf"), ams.ToArray());
            }

            var runner = new ProcessRunner();
            var ach = new AchievementsAndJournalService(runner);
            using var parity = new PlayniteParityService(runner, ach);

            var cloudCards = parity.ScanSteamOwnedCloudOffline(forceReload: true, steamRootOverride: tempSteam);
            Assert.Single(cloudCards);

            var p2 = cloudCards[0];
            Assert.Equal("620", p2["steamAppId"]?.GetValue<string>());
            Assert.Equal("Portal 2", p2["name"]?.GetValue<string>());
            Assert.Equal("Steam", p2["source"]?.GetValue<string>());
            Assert.False(p2["isInstalled"]?.GetValue<bool>() ?? true);
            Assert.Equal(40.5, p2["playtimeHours"]?.GetValue<double>());
            Assert.True(p2["isFavorite"]?.GetValue<bool>() ?? false);
            Assert.Equal("Valve", p2["snapshotDeveloper"]?.GetValue<string>());
            Assert.Equal(2011, p2["releaseYear"]?.GetValue<int>());
            Assert.Equal(95, p2["criticScore"]?.GetValue<int>());
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void OfflineCloud_EpicLegendaryHeroicAndEaParsers_FilterDlcsAndEnginesAndResolveArt()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ucc-v1019-stores-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempDir);

            // 1. Epic catcache.bin (Base64-encoded UTF-8 JSON array)
            string epicJson = """
            [
              {
                "id": "cat_aw2",
                "title": "Alan Wake 2",
                "developer": "Remedy Entertainment",
                "categories": [{ "path": "games" }, { "path": "applications" }],
                "releaseInfo": [{ "appId": "dc9d2e595d0e4650b35d659f90d41059" }],
                "keyImages": [{ "type": "DieselGameBoxTall", "url": "https://cdn1.epicgames.com/aw2_tall.jpg" }]
              },
              {
                "id": "cat_aw2_dlc",
                "title": "Alan Wake 2 Expansion Pass",
                "mainGameItem": { "id": "cat_aw2" },
                "categories": [{ "path": "games" }, { "path": "addons" }],
                "releaseInfo": [{ "appId": "aw2_dlc_id" }]
              },
              {
                "id": "cat_ue5",
                "title": "Unreal Engine 5.4",
                "categories": [{ "path": "engines" }],
                "releaseInfo": [{ "appId": "UE_5.4" }]
              }
            ]
            """;
            string catCachePath = Path.Combine(tempDir, "catcache.bin");
            File.WriteAllText(catCachePath, Convert.ToBase64String(Encoding.UTF8.GetBytes(epicJson)));

            var epicGames = PlayniteParityService.ParseEpicCatCacheBin(catCachePath);
            Assert.Single(epicGames);
            Assert.Equal("Alan Wake 2", epicGames[0].Title);
            Assert.Equal("dc9d2e595d0e4650b35d659f90d41059", epicGames[0].AppName);
            Assert.Equal("Remedy Entertainment", epicGames[0].Developer);
            Assert.Equal("https://cdn1.epicgames.com/aw2_tall.jpg", epicGames[0].CoverUrl);

            // 2. Legendary metadata/*.json
            string legMeta = Path.Combine(tempDir, "legendary_meta");
            Directory.CreateDirectory(legMeta);
            File.WriteAllText(Path.Combine(legMeta, "Calluna.json"), """
            {
              "app_name": "Calluna",
              "app_title": "Control",
              "metadata": {
                "developer": "Remedy",
                "categories": [{ "path": "games" }],
                "keyImages": [{ "type": "OfferImageTall", "url": "https://cdn1.epicgames.com/control_tall.jpg" }]
              }
            }
            """);
            File.WriteAllText(Path.Combine(legMeta, "CallunaDlc.json"), """
            {
              "app_name": "CallunaDlc",
              "app_title": "Control Foundation",
              "metadata": {
                "mainGameItem": { "id": "parent" },
                "categories": [{ "path": "games" }]
              }
            }
            """);
            var legGames = PlayniteParityService.ParseLegendaryMetadataDir(legMeta);
            Assert.Single(legGames);
            Assert.Equal("Control", legGames[0].Title);
            Assert.Equal("Calluna", legGames[0].AppName);

            // 3. Heroic store_cache/gog_library.json
            string heroicGog = Path.Combine(tempDir, "gog_library.json");
            File.WriteAllText(heroicGog, """
            {
              "library": [
                { "app_name": "1423049311", "title": "Cyberpunk 2077", "is_installed": false, "is_dlc": false, "art_square": "https://images.gog.com/cp2077.jpg" },
                { "app_name": "9999999999", "title": "Phantom Liberty", "is_installed": false, "is_dlc": true }
              ]
            }
            """);
            var gogHeroic = PlayniteParityService.ParseHeroicStoreCacheLibrary(heroicGog, "GOG");
            Assert.Single(gogHeroic);
            Assert.Equal("Cyberpunk 2077", gogHeroic[0].Title);
            Assert.Equal("GOG", gogHeroic[0].Source);

            // 4. EA Desktop InstallData & Origin LocalContent
            Directory.CreateDirectory(Path.Combine(tempDir, "EA Desktop", "InstallData", "BFH", "base-Origin.SFT.50.0000189"));
            Directory.CreateDirectory(Path.Combine(tempDir, "Origin", "LocalContent", "Mass Effect Legendary Edition"));
            File.WriteAllText(Path.Combine(tempDir, "Origin", "LocalContent", "Mass Effect Legendary Edition", "Origin.OFR.50.0004047.mfst"), "");

            var eaGames = PlayniteParityService.ParseEaOfflineEntitlements(tempDir);
            Assert.Equal(2, eaGames.Count);
            Assert.Contains(eaGames, x => x.Title == "Battlefield Hardline" && x.OfferId == "Origin.SFT.50.0000189");
            Assert.Contains(eaGames, x => x.Title == "Mass Effect Legendary Edition" && x.OfferId == "Origin.OFR.50.0004047");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task InstallGame_WhenStoreLauncherMissing_FallsBackCleanlyToBuiltInHydra()
    {
        string tempTools = Path.Combine(Path.GetTempPath(), "ucc-v1019-install-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            PcProfileManager.Initialize(tempTools, tempTools, null, isolatedMode: true);
            var runner = new ProcessRunner();
            var hydraSteam = new HydraAndSteamService(runner);
            var ach = new AchievementsAndJournalService(runner);
            var hdr = new HdrGuardAndModUpdaterService(runner);
            var watchers = new NativeAutomationWatchersService(runner);
            var hwTv = new HardwareAndTvService(runner, hdr, watchers);
            var guideImport = new OptimizedGuideImportAndPcgwService(runner);
            var opt = new GameOptimizationEngineService(runner, hwTv, guideImport);
            var svc = new GamesCoopAndOverlaysService(runner, hydraSteam, ach, hdr, watchers, opt);

            using var doc = JsonDocument.Parse("""
            {
              "action": "installGame",
              "id": "mock_hades2",
              "name": "Hades II",
              "source": "UninstalledMockLauncher",
              "storeGameId": "hades2_id",
              "playniteId": ""
            }
            """);

            var res = await svc.ExecuteGameActionAsync("installGame", doc.RootElement);
            string json = JsonSerializer.Serialize(res);
            using var parsed = JsonDocument.Parse(json);
            Assert.True(parsed.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(parsed.RootElement.GetProperty("fallbackToHydra").GetBoolean());
            Assert.Equal("Hades II", parsed.RootElement.GetProperty("fallbackQuery").GetString());

            // Verify frontend wiring routes fallbackToHydra directly to jumpToHydraDownload
            string repo = FindRepoRoot();
            string appStore = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "stores", "appStore.js"));
            string studioView = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "GamesStudioView.vue"));
            Assert.Contains("r?.fallbackToHydra", appStore);
            Assert.Contains("Hydra (No Launcher)", studioView);
        }
        finally
        {
            try { if (Directory.Exists(tempTools)) Directory.Delete(tempTools, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ClearAllFilters_PresentAndWiredAcrossEveryFilterablePageAndUniversalFacetBar()
    {
        string repo = FindRepoRoot();
        string uiSrc = Path.Combine(repo, "ui-src", "src");

        string facetBar = File.ReadAllText(Path.Combine(uiSrc, "components", "UniversalFacetBar.vue"));
        Assert.Contains("Clear All Filters", facetBar);
        Assert.Contains("externalActiveCount", facetBar);
        Assert.Contains("emit('reset')", facetBar);

        string discover = File.ReadAllText(Path.Combine(uiSrc, "views", "CloudDiscoveryView.vue"));
        Assert.Contains("clearAllFilmDiscoverFilters", discover);
        Assert.Contains("clearAllTvDiscoverFilters", discover);
        Assert.Contains("clearAllGameDiscoverFilters", discover);
        Assert.Contains("clearAllMusicDiscoverFilters", discover);

        var requiredPages = new (string RelPath, string ExpectedHandlerOrToken)[]
        {
            (@"views\GamesStudioView.vue", "clearAllGamesLibraryFilters"),
            (@"views\CinemaTheaterView.vue", "clearAllCinemaLibraryFilters"),
            (@"components\TvSeriesPanel.vue", "clearAllTvLibraryFilters"),
            (@"views\MusicQobuzView.vue", "clearAllMusicLibraryFilters"),
            (@"views\CoopLoungeView.vue", "clearAllCoopFilters"),
            (@"views\HydraSteamView.vue", "Clear All Filters"),
            (@"views\CollectionsHubView.vue", "clearAllCollectionsFilters"),
            (@"views\DownloadsCenterView.vue", "clearAllDownloadsFilters"),
            (@"components\GameUpdateCenterModal.vue", "clearAllUpdaterFilters"),
            (@"views\AllDevicesView.vue", "clearAllDeviceFilters"),
            (@"views\ToolsDirectoryView.vue", "clearAllToolsFilters"),
            (@"components\WatchedDiaryPanel.vue", "clearAllDiaryFilters"),
            (@"views\QuickContinueView.vue", "clearAllQuickHubFilters"),
            (@"components\AppliedEventsDrawer.vue", "Clear All Filters")
        };

        foreach (var (relPath, token) in requiredPages)
        {
            string content = File.ReadAllText(Path.Combine(uiSrc, relPath));
            Assert.Contains("Clear All Filters", content);
            Assert.Contains(token, content);
        }
    }

    [Fact]
    public void HydraSteamTagResolver_MapsTagNamesAndNumericIdsWithoutStringValidationErrors()
    {
        var ids = HydraAndSteamService.ResolveSteamTagIds(new[] { "Souls-like", "co-op", "Open World", "29482", "  " });
        Assert.Contains(29482, ids);
        Assert.Contains(1685, ids);
        Assert.Contains(1695, ids);
        Assert.Equal(3, ids.Length);
    }

    [Fact]
    public void DiscoverFilters_FacetEngineAutoHydrationAndToggleableInfiniteScroll_AreWiredAndGuarded()
    {
        string repo = FindRepoRoot();
        string facetEngine = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "utils", "facetEngine.js"));
        Assert.Contains("function findRangeGetter(schema, ...keys)", facetEngine);
        Assert.Contains("Array.isArray(ranges)", facetEngine);
        Assert.Contains("if (mode === 'severe_only') return rank === 3;", facetEngine);
        Assert.Contains("if (mode === 'has_any') return rank >= 1;", facetEngine);
        Assert.Contains("digits.length > 0 ? Number(digits) : NaN", facetEngine);

        string discover = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "CloudDiscoveryView.vue"));
        Assert.Contains("useViewPref('discover', 'infiniteScroll', true)", discover);
        Assert.Contains("MAX_SPARSE_AUTO_PAGES = 12", discover);
        Assert.Contains("MIN_VIEWPORT_CARDS = 24", discover);
        Assert.Contains("closest('.main-content')", discover);
        Assert.Contains("new IntersectionObserver", discover);
        Assert.Contains("maybeAutoHydrateSection", discover);
        Assert.Contains("stateNeedsHydration", discover);
        Assert.Contains("dedupeMerge", discover);
        Assert.Contains("watch(filmServerParams", discover);
        Assert.Contains("Auto-Scroll: ON", discover);
        Assert.Contains("content-visibility: auto", discover);

        string tvSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "TvSeriesService.cs"));
        Assert.Contains("if (minRating > 0 && rating < minRating) continue;", tvSvc);
        Assert.Contains("EnsureTvMazeBrowsePoolAsync", tvSvc);

        string metaSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "MetadataEnrichmentService.cs"));
        Assert.Contains("SaveDiscoverFilmEntry", metaSvc);
        Assert.Contains("SaveDiscoverFilmEntriesBatch", metaSvc);
        Assert.Contains("FetchImdbRichMetadataBatchAsync", metaSvc);
        Assert.Contains("SaveDiscoverGameEntry", metaSvc);
    }

    [Fact]
    public void DeleteFilmSafely_ProtectsLibraryRoots_AndMatchesOnlyFilmSpecificSidecars()
    {
        Assert.True(CinemaAndSystemService.IsProtectedLibraryRoot(@"C:\"));
        Assert.True(CinemaAndSystemService.IsProtectedLibraryRoot(@"C:\Users"));
        Assert.True(CinemaAndSystemService.IsProtectedLibraryRoot(@"D:\films"));
        string myVideos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (!string.IsNullOrWhiteSpace(myVideos))
            Assert.True(CinemaAndSystemService.IsProtectedLibraryRoot(myVideos));
        Assert.False(CinemaAndSystemService.IsProtectedLibraryRoot(@"D:\films\One Day (2011) [1080p]"));

        string tempTools = Path.Combine(Path.GetTempPath(), "ucc_film_del_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempTools);
        try
        {
            var runner = new ProcessRunner();
            var svc = new CinemaAndSystemService(runner);

            // 1. Raw folder delete on a protected root without a specific film file MUST be blocked
            var blocked = svc.DeleteFilmSafely("", @"C:\Users", "folder");
            using var blockedDoc = JsonDocument.Parse(JsonSerializer.Serialize(blocked));
            Assert.False(blockedDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Contains("Safety blocked deleting protected library root", blockedDoc.RootElement.GetProperty("message").GetString());

            // 2. Sidecar matcher in a shared flat root folder matches ONLY the target film's .srt/.nfo sidecars, never neighbor movies
            string targetMkv = Path.Combine(tempTools, "Love Actually 2003 Remastered 1080p.mkv");
            string targetDeSrt = Path.Combine(tempTools, "Love Actually 2003 Remastered 1080p.de.srt");
            string targetEnSrt = Path.Combine(tempTools, "Love Actually 2003 Remastered 1080p.srt");
            string neighborMkv = Path.Combine(tempTools, "Benedetta 2021 French 1080p.mkv");
            string neighborSrt = Path.Combine(tempTools, "Benedetta 2021 French 1080p.en.srt");
            File.WriteAllText(targetMkv, "vid");
            File.WriteAllText(targetDeSrt, "sub1");
            File.WriteAllText(targetEnSrt, "sub2");
            File.WriteAllText(neighborMkv, "vid2");
            File.WriteAllText(neighborSrt, "sub3");

            var sidecars = CinemaAndSystemService.FindMatchingSidecarsInDirectory(targetMkv);
            Assert.Equal(2, sidecars.Count);
            Assert.Contains(targetDeSrt, sidecars);
            Assert.Contains(targetEnSrt, sidecars);
            Assert.DoesNotContain(neighborMkv, sidecars);
            Assert.DoesNotContain(neighborSrt, sidecars);

            // 3. UI & Enriched Film payload expose hasDedicatedFolder + fileAndSidecars
            string repo = FindRepoRoot();
            string theater = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "CinemaTheaterView.vue"));
            string dossier = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "FilmDossierModal.vue"));
            Assert.Contains("hasDedicatedFolder", theater);
            Assert.Contains("fileAndSidecars", theater);
            Assert.Contains("hasDedicatedFolder", dossier);
            Assert.Contains("fileAndSidecars", dossier);
        }
        finally
        {
            try { if (Directory.Exists(tempTools)) Directory.Delete(tempTools, recursive: true); } catch { }
        }
    }

    [Fact]
    public void TvDisplaySwitch_PowerOffAndLanBroadcastAndTopologyNormalization_AreUnifiedAndConfigurable()
    {
        // 1. Tailscale (100.64.0.0/10), VirtualBox Host-Only (192.168.56.x), APIPA, and Loopback are rejected for LAN Broadcast / Subnet Sweep
        Assert.False(PcProfileManager.IsPrivateLanIpv4("100.64.0.22"));
        Assert.False(PcProfileManager.IsPrivateLanIpv4("192.168.56.1", excludeVirtualBoxHostOnly: true));
        Assert.False(PcProfileManager.IsPrivateLanIpv4("127.0.0.1"));
        Assert.False(PcProfileManager.IsPrivateLanIpv4("169.254.10.20"));
        Assert.True(PcProfileManager.IsPrivateLanIpv4("192.168.2.100"));
        Assert.True(PcProfileManager.IsPrivateLanIpv4("10.0.0.25"));
        Assert.True(PcProfileManager.IsPrivateLanIpv4("172.20.5.9"));

        Assert.True(PcProfileManager.IsBogusBroadcastIp("100.64.0.22"));
        Assert.True(PcProfileManager.IsBogusBroadcastIp("192.168.56.255"));
        Assert.True(PcProfileManager.IsBogusBroadcastIp("127.255.255.255"));
        Assert.False(PcProfileManager.IsBogusBroadcastIp("192.168.2.255"));

        // 2. Display topology aliases normalize cleanly to NativeDisplaySwitchHelper modes (zero legacy DisplaySwitch.exe /internal or /external)
        Assert.Equal("Desk", DevicesAndHistoryService.NormalizeDisplayTopologyMode("internal"));
        Assert.Equal("Desk", DevicesAndHistoryService.NormalizeDisplayTopologyMode("Desk"));
        Assert.Equal("TV", DevicesAndHistoryService.NormalizeDisplayTopologyMode("external"));
        Assert.Equal("TV", DevicesAndHistoryService.NormalizeDisplayTopologyMode("tv"));
        Assert.Equal("Extend", DevicesAndHistoryService.NormalizeDisplayTopologyMode("extend"));
        Assert.Equal("Extend", DevicesAndHistoryService.NormalizeDisplayTopologyMode("both"));
        Assert.Equal("Clone", DevicesAndHistoryService.NormalizeDisplayTopologyMode("duplicate"));
        Assert.Equal("Toggle", DevicesAndHistoryService.NormalizeDisplayTopologyMode("toggle"));
        Assert.Null(DevicesAndHistoryService.NormalizeDisplayTopologyMode("invalid_mode"));

        // 3. Direct LG WebOS SSAP registration packet carries exact client-key
        string regJson = NativeDisplaySwitchHelper.BuildWebOsSsapRegisterPacket("test_session_key_32");
        using var regDoc = JsonDocument.Parse(regJson);
        Assert.Equal("register", regDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("test_session_key_32", regDoc.RootElement.GetProperty("payload").GetProperty("client-key").GetString());

        // 4. Verify backend & frontend wiring for AutoPowerOffTvOnDeskSwitch, AdhereDisplayTopology separation, and auto-closing store.tvMode
        string repo = FindRepoRoot();
        string devSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "DevicesAndHistoryService.cs"));
        Assert.DoesNotContain("\"/internal\"", devSvc);
        Assert.DoesNotContain("\"/external\"", devSvc);

        string nativeHelper = File.ReadAllText(Path.Combine(repo, "src", "Services", "NativeDisplaySwitchHelper.cs"));
        Assert.Contains("PowerOffLgTvReliableAsync", nativeHelper);
        Assert.Contains("ResolveLiveLgTvIpAsync", nativeHelper);
        Assert.Contains("ssap://system/turnOff", nativeHelper);

        string hwTv = File.ReadAllText(Path.Combine(repo, "src", "Services", "HardwareAndTvService.cs"));
        Assert.Contains("SwitchDisplayModeAsync", hwTv);
        Assert.Contains("syncWithDisplayTopology", hwTv);
        Assert.Contains("wakeOnEveryPcBoot", hwTv);

        string displaysView = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "DisplaysTvView.vue"));
        Assert.Contains("Auto Power-Off TV When Switching Back to Desk", displaysView);
        Assert.Contains("Desk Only (Keep TV On)", displaysView);
        // Manual display switching and background boot/sleep sync are independent settings.
        Assert.Contains("saveTvBoot({ autoPowerOffOnDeskSwitch: $event.target.checked })", displaysView);
        Assert.Contains("saveTvBoot({ syncWithDisplayTopology: $event.target.checked })", displaysView);
        Assert.Contains("syncWithDisplayTopology: patch.syncWithDisplayTopology ?? !!tv.deviceEnabled", displaysView);

        string appStore = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "stores", "appStore.js"));
        Assert.Contains("autoCloseTvConsoleOnDeskSwitch", appStore);
        Assert.Contains("store.tvMode = false", appStore);
        Assert.Contains("castMediaToSmartTv", appStore);
    }

    [Fact]
    public void UniversalSmartTvAndWirelessCast_ParsesMultiBrandUpnpDlnaAndSubtitles_AndSupportsNoHdmiStreaming()
    {
        // 1. Multi-brand Smart TV classification (LG webOS, Samsung Tizen, Roku/TCL/Hisense, Sony Bravia, Google TV, generic DLNA)
        Assert.Equal("lg_webos", UniversalSmartTvAndCastService.ClassifySmartTvBrand("LG Electronics", "OLED55C3", "[LG] webOS TV"));
        Assert.Equal("samsung_tizen", UniversalSmartTvAndCastService.ClassifySmartTvBrand("Samsung Electronics", "QN90C", "Samsung 65 TV"));
        Assert.Equal("roku_ecp", UniversalSmartTvAndCastService.ClassifySmartTvBrand("TCL", "55R646", "55\" TCL Roku TV"));
        Assert.Equal("sony_bravia", UniversalSmartTvAndCastService.ClassifySmartTvBrand("Sony Corporation", "XR-65A80L", "BRAVIA 4K VH2"));
        Assert.Equal("google_cast", UniversalSmartTvAndCastService.ClassifySmartTvBrand("Google", "Chromecast", "Living Room Google TV"));
        Assert.Equal("dlna_renderer", UniversalSmartTvAndCastService.ClassifySmartTvBrand("Hisense", "U8K", "Living Room MediaRenderer"));

        // 2. UPnP MediaRenderer XML parser extracts AVTransport + RenderingControl URLs & rejects InternetGatewayDevice routers
        string tvXml = """
        <?xml version="1.0"?>
        <root xmlns="urn:schemas-upnp-org:device-1-0">
          <device>
            <deviceType>urn:schemas-upnp-org:device:MediaRenderer:1</deviceType>
            <friendlyName>[Samsung] QN90C 65 TV</friendlyName>
            <manufacturer>Samsung Electronics</manufacturer>
            <modelName>QE65QN90C</modelName>
            <serviceList>
              <service>
                <serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType>
                <controlURL>/upnp/control/AVTransport1</controlURL>
              </service>
              <service>
                <serviceType>urn:schemas-upnp-org:service:RenderingControl:1</serviceType>
                <controlURL>/upnp/control/RenderingControl1</controlURL>
              </service>
            </serviceList>
          </device>
        </root>
        """;
        var parsedTv = UniversalSmartTvAndCastService.ParseUpnpDeviceXml(tvXml, "192.168.1.44", "http://192.168.1.44:9197/dmr");
        Assert.NotNull(parsedTv);
        Assert.Equal("samsung_tizen", parsedTv!.Brand);
        Assert.Equal("http://192.168.1.44:9197/upnp/control/AVTransport1", parsedTv.AvTransportUrl);
        Assert.Equal("http://192.168.1.44:9197/upnp/control/RenderingControl1", parsedTv.RenderingControlUrl);
        Assert.True(parsedTv.SupportsDlnaPush);
        Assert.True(parsedTv.SupportsLanPower);

        string routerXml = """
        <?xml version="1.0"?>
        <root xmlns="urn:schemas-upnp-org:device-1-0">
          <device>
            <deviceType>urn:schemas-upnp-org:device:InternetGatewayDevice:1</deviceType>
            <friendlyName>Vodafone Station Gateway</friendlyName>
            <manufacturer>Vodafone</manufacturer>
            <modelName>Router</modelName>
          </device>
        </root>
        """;
        Assert.Null(UniversalSmartTvAndCastService.ParseUpnpDeviceXml(routerXml, "192.168.2.1", "http://192.168.2.1:49000/igd.xml"));

        // 3. DIDL-Lite XML includes stream URI & Samsung/LG subtitle sidecar tags, and SRT -> WebVTT converts comma timestamps
        string didl = UniversalSmartTvAndCastService.BuildDlnaDidlLiteXml(
            "http://192.168.1.10:56470/media/abc/movie.mkv",
            "Dune: Part Two (2024)",
            "video/x-matroska",
            "video",
            "http://192.168.1.10:56470/subs/abc/sub.srt");
        Assert.Contains("Dune: Part Two (2024)", didl);
        Assert.Contains("CaptionInfoEx", didl);
        Assert.Contains("sub.srt", didl);

        string vtt = UniversalSmartTvAndCastService.ConvertSrtToWebVtt("1\r\n00:01:12,450 --> 00:01:15,900\r\nHello wireless TV!");
        Assert.StartsWith("WEBVTT", vtt);
        Assert.Contains("00:01:12.450 --> 00:01:15.900", vtt);

        // 4. Verify No-HDMI UI panel, 1-click Wi-Fi Cast buttons, and Friend-PC WinGet Jellyfin discovery
        string repo = FindRepoRoot();
        string panel = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "UniversalWirelessTvPanel.vue"));
        Assert.Contains("/api/smart-tv/discover", panel);
        Assert.Contains("/api/smart-tv/miracast", panel);
        Assert.Contains("Open Cinema on TV Browser", panel);

        string jfScript = File.ReadAllText(Path.Combine(repo, "scripts", "Start-JellyfinCinemaServer.ps1"));
        Assert.Contains(@"Jellyfin\Server\jellyfin.exe", jfScript);
    }

    [Fact]
    public async Task FriendPcReportedIssues_AiParser_CloudInviteBridge_IsolatedSubDubStudio_AndAutoIngest_WorkCleanly()
    {
        // 1. AI Tool-Call Parser: handles Guest's exact malformed <action{...}</action> (missing '>') AND Qwen 3/3.5 <tool_call><function=action>{...}</function></tool_call> + XML <parameter=...>
        string malformedActionMsg = """
        I will start by inspecting your network adapters to find your correct Tailscale address for you.

        <action{"tool":"inspect_os_subsystem","label":"Inspect Network Adapters","summary":"Checking network interfaces to identify the active Tailscale IP address.","args":{"target":"network","filter":"Tailscale","limit":5}}</action>
        """;
        var p1 = AiAssistantService.ExtractActionProposal(malformedActionMsg, out string clean1);
        Assert.NotNull(p1);
        Assert.Equal("inspect_os_subsystem", p1!.Tool);
        Assert.Equal("network", p1.Args["target"].GetString());
        Assert.Equal("Tailscale", p1.Args["filter"].GetString());
        Assert.DoesNotContain("<action", clean1, StringComparison.OrdinalIgnoreCase);

        string qwenFnJsonMsg = """
        Let me search for "Felek - Kıvırcık Ali" in your music library and online to find the correct track.

        <tool_call>
        <function=action>
        {"tool":"search_library","label":"Search Music Library","summary":"Search for 'Felek Kıvırcık Ali' across all media domains","args":{"query":"Felek Kıvırcık Ali","domain":"music"}}
        </function>
        </tool_call>
        """;
        var p2 = AiAssistantService.ExtractActionProposal(qwenFnJsonMsg, out string clean2);
        Assert.NotNull(p2);
        Assert.Equal("search_library", p2!.Tool);
        Assert.Equal("Felek Kıvırcık Ali", p2.Args["query"].GetString());
        Assert.Equal("music", p2.Args["domain"].GetString());
        Assert.DoesNotContain("<tool_call>", clean2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<function=", clean2, StringComparison.OrdinalIgnoreCase);

        string qwenXmlParamMsg = """
        Checking library now.
        <tool_call>
        <function=search_library>
        <parameter=query>Felek Kıvırcık Ali</parameter>
        <parameter=domain>music</parameter>
        </function>
        </tool_call>
        """;
        var p3 = AiAssistantService.ExtractActionProposal(qwenXmlParamMsg, out string clean3);
        Assert.NotNull(p3);
        Assert.Equal("search_library", p3!.Tool);
        Assert.Equal("Felek Kıvırcık Ali", p3.Args["query"].GetString());
        Assert.DoesNotContain("<parameter=", clean3, StringComparison.OrdinalIgnoreCase);

        // 2. Zero-Tailscale Deterministic Cloud Party Room ID & Internet Invite Link from legacy P2P room key
        string roomKey = "b6774f2ea775439eac5c";
        string detRoom = CloudPartyAndSyncService.DeriveDeterministicCloudRoomId(roomKey);
        Assert.Equal("rm_b6774f2ea775", detRoom);
        var runner = new ProcessRunner();
        using var cloudSvc = new CloudPartyAndSyncService(runner);
        string internetInvite = cloudSvc.BuildInternetInviteFromP2pKey(roomKey, "guest");
        Assert.StartsWith("ucc-cloud://", internetInvite, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/rm_b6774f2ea775?", internetInvite);
        Assert.Contains($"token={roomKey}", internetInvite);
        Assert.Contains("nick=guest", internetInvite);

        // 3. Shared-folder Subtitle & Dubbing Sidecar Isolation + Turkish Windows-1254 .ZIP Subtitle Import + Dub Audio Attach + Live Download Domain Classification + Loose TV Episode Scan
        string tempSharedDir = Path.Combine(Path.GetTempPath(), $"ucc_subdub_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempSharedDir);
        try
        {
            string movieA = Path.Combine(tempSharedDir, "The.Wrestler.2008.1080p.mkv");
            string movieB = Path.Combine(tempSharedDir, "1900.Novecento.1976.1080p.mkv");
            string looseTvA = Path.Combine(tempSharedDir, "Severance.S02E01.1080p.WEB-DL.mkv");
            string looseTvB = Path.Combine(tempSharedDir, "Andor.S01E03.1080p.mkv");
            string flacSong = Path.Combine(tempSharedDir, "Kivircik_Ali_Felek.flac");

            await File.WriteAllBytesAsync(movieA, new byte[4096]);
            await File.WriteAllBytesAsync(movieB, new byte[4096]);
            await File.WriteAllBytesAsync(looseTvA, new byte[4096]);
            await File.WriteAllBytesAsync(looseTvB, new byte[4096]);
            await File.WriteAllBytesAsync(flacSong, new byte[4096]);

            // Place an English .srt ONLY for MovieA inside the shared multi-movie folder
            await File.WriteAllTextAsync(Path.Combine(tempSharedDir, "The.Wrestler.2008.1080p.en.srt"), "1\r\n00:00:01,000 --> 00:00:03,000\r\nHello!\r\n");

            var subsA = CinemaAndSystemService.DetectFilmSubtitleLanguages(movieA);
            var subsB = CinemaAndSystemService.DetectFilmSubtitleLanguages(movieB);
            Assert.Contains("EN", subsA);
            Assert.Empty(subsB); // Neighbor MovieA's .srt MUST NOT false-match MovieB!

            // Build an in-memory .ZIP containing a Turkish Windows-1254 encoded .SRT and import it onto MovieB
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            var win1254 = System.Text.Encoding.GetEncoding(1254);
            string turkishSrt = "1\r\n00:00:02,000 --> 00:00:05,000\r\nŞampiyon güneş ışığında yürüyor — ğüşiöçĞÜŞİÖÇ!\r\n";
            byte[] zipBytes;
            using (var zms = new MemoryStream())
            {
                using (var za = new System.IO.Compression.ZipArchive(zms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                {
                    var entry = za.CreateEntry("Novecento_1976_TR.srt");
                    await using var es = entry.Open();
                    byte[] trBytes = win1254.GetBytes(turkishSrt);
                    await es.WriteAsync(trBytes);
                }
                zipBytes = zms.ToArray();
            }

            var cinemaSvc = new CinemaAndSystemService(runner);
            var subRes = await cinemaSvc.ImportFilmSubtitleAsync(movieB, "tr", "Novecento_TR_Sub.zip", zipBytes);
            string subJson = System.Text.Json.JsonSerializer.Serialize(subRes);
            Assert.Contains("\"ok\":true", subJson);

            var subsBAfter = CinemaAndSystemService.DetectFilmSubtitleLanguages(movieB);
            Assert.Contains("TR", subsBAfter);
            string savedTrSrt = File.ReadAllText(Path.Combine(tempSharedDir, "1900.Novecento.1976.1080p.tr.srt"));
            Assert.Contains("ğüşiöçĞÜŞİÖÇ", savedTrSrt);

            // Attach an external Turkish dubbing audio stream (.ac3) onto MovieB
            byte[] fakeAc3 = new byte[8192];
            Array.Fill(fakeAc3, (byte)0x0B);
            using var dubMs = new MemoryStream(fakeAc3);
            var dubRes = await cinemaSvc.ImportFilmDubAudioAsync(movieB, "tr", "novecento_turkce_dublaj.ac3", dubMs);
            string dubJson = System.Text.Json.JsonSerializer.Serialize(dubRes);
            // Headerless bytes must not pass as audio or persist a preference.
            Assert.Contains("\"ok\":false", dubJson);
            Assert.Empty(CinemaAndSystemService.DetectFilmDubAudioFiles(movieB));
            // Exercise the file scanner separately from the stream verifier.
            File.WriteAllBytes(Path.ChangeExtension(movieB, "tr.dub.ac3"), fakeAc3);
            var dubsB = CinemaAndSystemService.DetectFilmDubAudioFiles(movieB);
            Assert.Single(dubsB);
            Assert.Equal("tr", dubsB[0].Lang);
            Assert.Empty(CinemaAndSystemService.DetectFilmDubAudioFiles(movieA)); // Isolated from MovieA!

            // Verify LiveEventBus.InferDomainFromPath classifies Downloads\ items accurately
            Assert.Equal("films", LiveEventBus.InferDomainFromPath(movieA));
            Assert.Equal("tv", LiveEventBus.InferDomainFromPath(looseTvA));
            Assert.Equal("music", LiveEventBus.InferDomainFromPath(flacSong));

            // Verify TvSeriesService.ScanEpisodesForSeries isolates Severance from Andor in a shared folder
            string origDownloads = PcProfileManager.Current.DownloadsDir;
            try
            {
                PcProfileManager.Current.DownloadsDir = tempSharedDir;
                var sev = new TrackedTvSeries { Id = "local_severance", Title = "Severance", LocalFolder = tempSharedDir };
                var sevEps = TvSeriesService.ScanEpisodesForSeries(sev);
                Assert.Single(sevEps);
                Assert.Equal("S02E01", sevEps[0].Code);
            }
            finally
            {
                PcProfileManager.Current.DownloadsDir = origDownloads;
            }
        }
        finally
        {
            try { Directory.Delete(tempSharedDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task MultilingualVoiceCopilot_WhisperDiscovery_LanguageDetection_Hotkeys_ControllerChord_AndTrilingualCommands_WorkCleanly()
    {
        // 1. Multilingual Text Language Detector (Turkish, German, English + English reply overriding a TR/DE prompt hint)
        Assert.Equal("tr", MobileRemoteAndVoiceAlertsService.DetectTextLanguage("Merhaba, kütüphanemde Türkçe dublajlı hangi filmler var?"));
        Assert.Equal("tr", MobileRemoteAndVoiceAlertsService.DetectTextLanguage("Bugün hangi oyunu oynamalıyım?"));
        Assert.Equal("tr", MobileRemoteAndVoiceAlertsService.DetectTextLanguage("Merhaba bugun hangi oyunu oynayalim"));
        Assert.Equal("de", MobileRemoteAndVoiceAlertsService.DetectTextLanguage("Bitte schalte die Anzeige auf den Fernseher um und prüfe die Einstellungen."));
        Assert.Equal("de", MobileRemoteAndVoiceAlertsService.DetectTextLanguage("Hallo, die deutsche Sprachausgabe ist bereit."));
        Assert.Equal("en", MobileRemoteAndVoiceAlertsService.DetectTextLanguage("Check my GPU temperature and recommend a couch co-op game."));
        Assert.Equal("en", MobileRemoteAndVoiceAlertsService.DetectTextLanguage("Here are the top three installed co-op games in your library.", "tr"));
        Assert.Equal("tr", MobileRemoteAndVoiceAlertsService.DetectTextLanguage("Tamam!", "tr"));

        // 2. Whisper Hallucination Scrubber & Speech Markdown Cleaner
        Assert.Equal("", MobileRemoteAndVoiceAlertsService.ScrubWhisperTranscript("[BLANK_AUDIO]"));
        Assert.Equal("", MobileRemoteAndVoiceAlertsService.ScrubWhisperTranscript("(music) [silence]"));
        Assert.Equal("", MobileRemoteAndVoiceAlertsService.ScrubWhisperTranscript("Thank you."));
        Assert.Equal("", MobileRemoteAndVoiceAlertsService.ScrubWhisperTranscript("Altyazı M.K."));
        Assert.Equal("", MobileRemoteAndVoiceAlertsService.ScrubWhisperTranscript("Untertitel im Auftrag des ZDF"));
        Assert.Equal(
            "Şampiyon güneş ışığında yürüyor!",
            MobileRemoteAndVoiceAlertsService.ScrubWhisperTranscript("[00:00.000]  Şampiyon güneş ışığında yürüyor! (background noise)"));

        string cleanedSpeech = MobileRemoteAndVoiceAlertsService.CleanTextForSpeech("Check **Portal 2** at [SteamDB](https://steamdb.info/app/620/) with `120 FPS` ```json\n{\"a\":1}\n``` now.");
        Assert.Contains("Check Portal 2 at SteamDB with 120 FPS", cleanedSpeech);
        Assert.DoesNotContain("https://", cleanedSpeech);
        Assert.DoesNotContain("**", cleanedSpeech);
        Assert.DoesNotContain("```", cleanedSpeech);

        // 3. Global Hotkey (Ctrl+Alt+V -> voiceCopilot) & Controller Voice Chord (LB+RB+Back) defaults
        var defaults = NativeAutomationWatchersService.CreateDefaultShortcuts();
        var voiceHk = defaults.FirstOrDefault(s => s.Id == "voice_copilot");
        Assert.NotNull(voiceHk);
        Assert.Equal("Ctrl+Alt+V", voiceHk!.Hotkey);
        Assert.Equal("voiceCopilot", voiceHk.ActionType);
        Assert.True(voiceHk.Enabled);

        var padCfg = new ControllerWatcherConfig();
        Assert.True(padCfg.VoiceChordEnabled);
        Assert.Equal(350, padCfg.VoiceChordHoldMs);

        // 4. Trilingual Deterministic Voice Commands (TR / DE / EN) execute cleanly without throwing
        string tempTools = Path.Combine(Path.GetTempPath(), $"ucc_voice_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempTools);
        try
        {
            PcProfileManager.Initialize(tempTools, tempTools, null, isolatedMode: true);
            var runner = new ProcessRunner();
            var voiceSvc = new MobileRemoteAndVoiceAlertsService(runner);

            var trOverlay = await voiceSvc.ExecuteVoiceCommandAsync("FPS göster", speakReply: false);
            Assert.True(trOverlay.Ok);
            Assert.Equal("deterministic", trOverlay.Route);
            Assert.Equal("overlay:toggle", trOverlay.ActionTaken);
            Assert.Equal("FPS göstergesi değiştirildi.", trOverlay.ReplyText);

            var deClip = await voiceSvc.ExecuteVoiceCommandAsync("Clip speichern", speakReply: false);
            Assert.True(deClip.Ok);
            Assert.Equal("deterministic", deClip.Route);
            Assert.Equal("capture:replay", deClip.ActionTaken);
            Assert.Equal("Sofortwiederholung gespeichert.", deClip.ReplyText);

            var enOverlay = await voiceSvc.ExecuteVoiceCommandAsync("Toggle performance overlay", speakReply: false);
            Assert.True(enOverlay.Ok);
            Assert.Equal("deterministic", enOverlay.Route);
            Assert.Equal("overlay:toggle", enOverlay.ActionTaken);
            Assert.Equal("Toggled performance overlay.", enOverlay.ReplyText);
        }
        finally
        {
            try { Directory.Delete(tempTools, recursive: true); } catch { }
        }

        // 5. Verify AI Copilot & Ecosystem Hub Voice UI + Mobile Remote TR/DE/EN selector wiring
        string repo = FindRepoRoot();
        string aiView = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "AiAssistantView.vue"));
        Assert.Contains("/api/ecosystem/voice/mic-start", aiView);
        Assert.Contains("/api/ecosystem/voice/mic-stop", aiView);
        Assert.Contains("/api/ecosystem/voice/speak", aiView);
        Assert.Contains("/api/ecosystem/voice/stop-speaking", aiView);
        Assert.Contains("/api/ecosystem/voice/install-whisper", aiView);

        string ecoView = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "EcosystemHubPanel.vue"));
        Assert.Contains("neural_auto", ecoView);
        Assert.Contains("voiceLanguage", ecoView);
        Assert.Contains("/api/ecosystem/voice/install-whisper", ecoView);

        string mobileHtml = MobileRemoteAndVoiceAlertsService.BuildMobileRemoteHtml("1234", 2000);
        Assert.Contains("id=\"voiceLang\"", mobileHtml);
        Assert.Contains("tr-TR", mobileHtml);
        Assert.Contains("de-DE", mobileHtml);
        Assert.Contains("en-US", mobileHtml);

        // 6. Real llama-server --list-devices parser avoids false Vulkan1 selection on Ryzen 7000/9000 + Radeon RX desktops while picking dGPU on hybrid laptops
        string desktopSingleVk = "Available devices:\n  Vulkan0: AMD Radeon RX 6950 XT (16368 MiB, 15569 MiB free)\n";
        Assert.Equal("Vulkan0", AiAssistantService.PickBestLlamaDeviceFromListOutput(desktopSingleVk, "Vulkan", "auto"));
        Assert.Equal("Vulkan0", AiAssistantService.PickBestLlamaDeviceFromListOutput(desktopSingleVk, "Vulkan", "Vulkan1")); // invalid Vulkan1 falls back safely to Vulkan0!

        string hybridLaptopVk = "Available devices:\n  Vulkan0: Intel(R) Iris(R) Xe Graphics (2048 MiB, 1800 MiB free)\n  Vulkan1: NVIDIA GeForce RTX 4070 Laptop GPU (8188 MiB, 7900 MiB free)\n";
        Assert.Equal("Vulkan1", AiAssistantService.PickBestLlamaDeviceFromListOutput(hybridLaptopVk, "Vulkan", "auto"));
    }
}
