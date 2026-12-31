using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

/// <summary>
/// Comprehensive v10.16 Bi-Directional Parity Test Suite:
/// Verifies BOTH Bulk -> Individual AND Individual -> Bulk (plus Undo/Reset)
/// across all 4 app pillars, plus permanent regression guards for all 6 audit bugs.
/// </summary>
[Collection("IsolatedPcProfile")]
public sealed class BiDirectionalParityTests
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

    private static readonly JsonSerializerOptions CamelOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static JsonElement ParseJson(object obj)
    {
        string raw = JsonSerializer.Serialize(obj, CamelOpts);
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    private static JsonElement ParseJsonText(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    private static void WithIsolatedProfile(Action<string, ProcessRunner> action)
    {
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProfilePath = PcProfileManager.ProfilePath;
        bool prevIsolated = PcProfileManager.PortableIsolatedMode;

        string root = Path.Combine(Path.GetTempPath(), $"ucc_bidir_test_{Guid.NewGuid():N}");
        string gt = Path.Combine(root, "GameTools");
        string ws = Path.Combine(root, "Workspace");
        Directory.CreateDirectory(Path.Combine(gt, "ControlCenter"));
        Directory.CreateDirectory(ws);

        try
        {
            PcProfileManager.Initialize(gt, ws, Path.Combine(gt, "pc-profile.json"), isolatedMode: true);
            var runner = new ProcessRunner();
            action(gt, runner);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(prevGt))
            {
                try { PcProfileManager.Initialize(prevGt, prevWs, string.IsNullOrWhiteSpace(prevProfilePath) ? null : prevProfilePath, prevIsolated); } catch { }
            }
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static async Task WithIsolatedProfileAsync(Func<string, ProcessRunner, Task> action)
    {
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProfilePath = PcProfileManager.ProfilePath;
        bool prevIsolated = PcProfileManager.PortableIsolatedMode;

        string root = Path.Combine(Path.GetTempPath(), $"ucc_bidir_test_{Guid.NewGuid():N}");
        string gt = Path.Combine(root, "GameTools");
        string ws = Path.Combine(root, "Workspace");
        Directory.CreateDirectory(Path.Combine(gt, "ControlCenter"));
        Directory.CreateDirectory(ws);

        try
        {
            PcProfileManager.Initialize(gt, ws, Path.Combine(gt, "pc-profile.json"), isolatedMode: true);
            var runner = new ProcessRunner();
            await action(gt, runner);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(prevGt))
            {
                try { PcProfileManager.Initialize(prevGt, prevWs, string.IsNullOrWhiteSpace(prevProfilePath) ? null : prevProfilePath, prevIsolated); } catch { }
            }
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // PILLAR 1: HARDWARE, AUDIO, DEVICES & PERIPHERALS + AUDIT BUG GUARDS #1–#4
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Pillar1_DevicesLedger_SupportsIndividualAndBulkHideResetAndForget()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            string ledgerPath = Path.Combine(gt, "ControlCenter", "devices-history.json");
            File.WriteAllText(ledgerPath, """
            [
              { "Id": "dev-a", "Name": "Test Mouse A", "Category": "Mouse", "IsConnectedNow": false, "Hidden": false, "Nickname": "Desk Mouse" },
              { "Id": "dev-b", "Name": "Test Headset B", "Category": "Audio", "IsConnectedNow": false, "Hidden": false, "Nickname": "Studio Cans" },
              { "Id": "dev-c", "Name": "Live Monitor C", "Category": "Monitor", "IsConnectedNow": true, "Hidden": false, "Nickname": "Primary OLED" }
            ]
            """);

            var svc = new DevicesAndHistoryService(runner);

            // Bulk hide subset
            var hideRes = ParseJson(svc.ExecuteBulkDeviceLedgerAction("hide_selected", new List<string> { "dev-a", "dev-b" }));
            Assert.True(hideRes.GetProperty("ok").GetBoolean());
            Assert.Equal(2, hideRes.GetProperty("affected").GetInt32());

            // Individual unhide subset (only dev-a)
            var unhideOne = ParseJson(svc.ExecuteBulkDeviceLedgerAction("unhide_selected", new List<string> { "dev-a" }));
            Assert.Equal(1, unhideOne.GetProperty("affected").GetInt32());

            // Bulk unhide remaining hidden devices (dev-b)
            var unhideAll = ParseJson(svc.ExecuteBulkDeviceLedgerAction("unhide_all", null));
            Assert.Equal(1, unhideAll.GetProperty("affected").GetInt32());

            // Bulk reset all custom profiles (nicknames/roles/notes)
            var resetProf = ParseJson(svc.ExecuteBulkDeviceLedgerAction("reset_all_custom_profiles", null));
            Assert.Equal(3, resetProf.GetProperty("affected").GetInt32());

            // Bulk forget selected (skips connected dev-c, removes disconnected dev-a)
            var forgetRes = ParseJson(svc.ExecuteBulkDeviceLedgerAction("forget_selected", new List<string> { "dev-a", "dev-c" }));
            Assert.Equal(1, forgetRes.GetProperty("affected").GetInt32());

            // Bulk forget remaining disconnected (dev-b)
            var forgetAllDisc = ParseJson(svc.ExecuteBulkDeviceLedgerAction("forget_all_disconnected", null));
            Assert.Equal(1, forgetAllDisc.GetProperty("affected").GetInt32());
        });
    }

    [Fact]
    public void Pillar1_AuditBugGuards_DdcIndex_AppAudioClear_MicTarget_HidHideRealState()
    {
        string repo = FindRepoRoot();

        // Bug #1: DeviceWorkbenchPanel must pass selected monitor index (no hardcoded monitorIndex: 0)
        string dwp = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "DeviceWorkbenchPanel.vue"));
        Assert.DoesNotContain("monitorIndex: 0", dwp);

        // Bug #2: AudioAndMicService "System Default" must clear per-app pin via IntPtr.Zero
        string audioSrc = File.ReadAllText(Path.Combine(repo, "src", "Services", "AudioAndMicService.cs"));
        Assert.Contains("IntPtr.Zero", audioSrc);

        // Bug #3: AudioAndMicService TryGetOrSetMicHardwareBoostDb must inspect targetDeviceName
        Assert.Contains("targetDeviceName", audioSrc);

        // Bug #4: UniversalPeripheralEngineService HidHide must parse real --dev-list (never hardcode isHidden = false)
        string periphSrc = File.ReadAllText(Path.Combine(repo, "src", "Services", "UniversalPeripheralEngineService.cs"));
        Assert.Contains("--dev-list", periphSrc);
        Assert.Contains("isHidden = isHid", periphSrc);
    }

    [Fact]
    public void Pillar1_Occasions_SingleSceneResetAndBulkUnhideAll()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            var svc = new OccasionsAndEncyclopediaService(runner, null!, null!, null!, null!, null!, null!);
            var scenes = svc.GetOccasions();
            Assert.True(scenes.Count >= 2);
            string firstId = scenes[0].Id;
            string origTitle0 = scenes[0].Title;
            string secondId = scenes[1].Id;

            // Customize two scenes and hide both
            scenes[0].Title = "Custom Renamed Scene 0";
            scenes[0].Hidden = true;
            scenes[1].Title = "Custom Renamed Scene 1";
            scenes[1].Hidden = true;
            svc.SaveOccasions(scenes);

            // Reset ONLY scene 0 -> scene 1 keeps its custom rename!
            var resetOne = ParseJson(svc.ResetSingleDefaultOccasion(firstId));
            Assert.True(resetOne.GetProperty("ok").GetBoolean());
            var afterOne = svc.GetOccasions();
            Assert.Equal(origTitle0, afterOne.First(s => s.Id == firstId).Title);
            Assert.Equal("Custom Renamed Scene 1", afterOne.First(s => s.Id == secondId).Title);
            Assert.True(afterOne.First(s => s.Id == secondId).Hidden);

            // Bulk Unhide All makes scene 1 visible again without reverting its rename!
            var unhide = ParseJson(svc.UnhideAllOccasions());
            Assert.True(unhide.GetProperty("ok").GetBoolean());
            Assert.Equal(1, unhide.GetProperty("unhidden").GetInt32());
            Assert.False(svc.GetOccasions().First(s => s.Id == secondId).Hidden);
        });
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // PILLAR 2: GAMES, AUTO-OPTIMIZER & AUTO-TUNE BI-DIRECTIONAL PARITY
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Pillar2_UniversalAutoOptimizer_ExclusionSingleUndoAndCategoryUndo()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            string game1Dir = Path.Combine(gt, "MockGames", "GameAlpha");
            string game2Dir = Path.Combine(gt, "MockGames", "GameBeta");
            Directory.CreateDirectory(Path.Combine(game1Dir, "GameAlpha_Data"));
            Directory.CreateDirectory(Path.Combine(game2Dir, "GameBeta_Data"));

            string bc1 = Path.Combine(game1Dir, "GameAlpha_Data", "boot.config");
            string bc2 = Path.Combine(game2Dir, "GameBeta_Data", "boot.config");
            File.WriteAllText(bc1, "gfx-enable-gfx-jobs=1\n");
            File.WriteAllText(bc1 + ".ucc_boot_bak", "wait-for-native-debugger=0\n");
            File.WriteAllText(bc2, "gfx-enable-gfx-jobs=1\n");
            File.WriteAllText(bc2 + ".ucc_boot_bak", "wait-for-native-debugger=0\n");

            // Seed ledger with both Unity boot configs before constructing service
            string ledgerPath = Path.Combine(gt, "ControlCenter", "auto-optimizer-ledger.json");
            File.WriteAllText(ledgerPath, JsonSerializer.Serialize(new
            {
                UnityBootConfigs = new[] { bc1, bc2 }
            }));

            var opt = new UniversalAutoOptimizerService(runner, null!, null!, null!);

            // Individual game exclusion toggle ON & OFF
            var exOn = ParseJson(opt.ToggleGameExclusion(game1Dir, true));
            Assert.True(exOn.GetProperty("ok").GetBoolean());
            Assert.True(exOn.GetProperty("excluded").GetBoolean());
            var led1 = ParseJson(opt.GetLedgerEntries());
            Assert.Contains(game1Dir, led1.GetProperty("excludedGames").EnumerateArray().Select(e => e.GetString()));

            var exOff = ParseJson(opt.ToggleGameExclusion(game1Dir, false));
            Assert.False(exOff.GetProperty("excluded").GetBoolean());

            // Individual single-game undo restores ONLY GameAlpha, leaving GameBeta untouched!
            var singleUndo = ParseJson(opt.UndoSingleGameAutoOptimization(game1Dir));
            Assert.Equal(1, singleUndo.GetProperty("restoredUnity").GetInt32());
            Assert.Equal("wait-for-native-debugger=0\n", File.ReadAllText(bc1));
            Assert.False(File.Exists(bc1 + ".ucc_boot_bak"));
            Assert.Equal("gfx-enable-gfx-jobs=1\n", File.ReadAllText(bc2));

            // Category-wide bulk undo restores remaining GameBeta!
            var catUndo = ParseJson(opt.UndoCategoryAutoOptimization("unity_jobs"));
            Assert.True(catUndo.GetProperty("ok").GetBoolean());
            Assert.Equal(1, catUndo.GetProperty("restored").GetInt32());
            Assert.Equal("wait-for-native-debugger=0\n", File.ReadAllText(bc2));
            Assert.False(File.Exists(bc2 + ".ucc_boot_bak"));
        });
    }

    [Fact]
    public void Pillar2_AutoTuneOverrides_ResetSingleDomainOrAllDomains()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            string overridesPath = Path.Combine(gt, "ControlCenter", "per-item-optimal-overrides.json");
            File.WriteAllText(overridesPath, """
            {
              "Games": { "hades": { "gpuProfile": "Tuned" } },
              "Films": { "dune": { "hdrMode": "NativeHDR" } },
              "TvSeries": { "andor": { "hdrMode": "NativeHDR" } },
              "Music": { "album1": { "audioMode": "Stereo" } }
            }
            """);

            var svc = new AutoOptimizerAndNotificationsService(
                runner, null!, null!, null!, null!, null!, null!, null!, null!);

            var before = ParseJson(svc.GetAllCustomOverridesSummary());
            Assert.Equal(4, before.GetProperty("totalCount").GetInt32());

            // Reset single domain (music) leaves Games/Films/TV intact
            var resetMusic = ParseJson(svc.ResetAllAutoTuneOverrides("music"));
            Assert.Equal(1, resetMusic.GetProperty("clearedCount").GetInt32());
            var mid = ParseJson(svc.GetAllCustomOverridesSummary());
            Assert.Equal(0, mid.GetProperty("musicCount").GetInt32());
            Assert.Equal(3, mid.GetProperty("totalCount").GetInt32());

            // Reset all remaining domains
            var resetAll = ParseJson(svc.ResetAllAutoTuneOverrides("all"));
            Assert.Equal(3, resetAll.GetProperty("clearedCount").GetInt32());
            var after = ParseJson(svc.GetAllCustomOverridesSummary());
            Assert.Equal(0, after.GetProperty("totalCount").GetInt32());
        });
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // PILLAR 3: DOWNLOADS, MEDIA, COLLECTIONS, TV SERIES & METADATA
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Pillar3_MusicCollections_RetainRecordingIdentityAfterReloadAndAlbumReordering()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            var service = new CollectionsAndMusicDlService(runner);
            string id = service.CreateCollectionInternal("Recording identity", "music", "indigo", "", "");
            string first = CinemaAndSystemService.AvKey("music", Path.Combine(gt, "first.flac"));
            string second = CinemaAndSystemService.AvKey("music", Path.Combine(gt, "second.flac"));
            JsonElement Change(string action, string key, string itemId = "album::1") =>
                ParseJson(service.MutateCollectionItem(ParseJson(new
                {
                    collectionId = id, action, domain = "music", itemId,
                    source = "ost", experienceKey = key, trackIndex = 1, title = "Same title"
                })));

            Assert.True(Change("add", first).GetProperty("ok").GetBoolean());
            Assert.True(Change("add", second).GetProperty("ok").GetBoolean());
            Assert.False(Change("add", "invalid").GetProperty("ok").GetBoolean());
            Assert.True(Change("add", first, "album::8").GetProperty("alreadyExists").GetBoolean());

            service = new CollectionsAndMusicDlService(runner);
            var snapshot = ParseJson(service.GetCollectionsSnapshot());
            var items = snapshot.GetProperty("collections").EnumerateArray()
                .Single(c => c.GetProperty("id").GetString() == id).GetProperty("items");
            Assert.Equal(2, items.GetArrayLength());
            Assert.Equal(first, items[0].GetProperty("experienceKey").GetString());
            Assert.Equal(second, items[1].GetProperty("experienceKey").GetString());

            Assert.False(Change("remove", "").GetProperty("ok").GetBoolean());
            var moved = Change("up", second).GetProperty("collection").GetProperty("items");
            Assert.Equal(second, moved[0].GetProperty("experienceKey").GetString());
            var remaining = Change("remove", first, "album::8").GetProperty("collection").GetProperty("items");
            Assert.Equal(1, remaining.GetArrayLength());
            Assert.Equal(second, remaining[0].GetProperty("experienceKey").GetString());
        });
    }

    [Fact]
    public void Pillar3_Collections_SortClearExportAndNonDestructiveMergeImport()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            var svc = new CollectionsAndMusicDlService(runner);

            string colId = svc.CreateCollectionInternal("Evening Chill", "music", "#38bdf8", "Test", "");
            svc.MutateCollectionItem(ParseJson(new { collectionId = colId, action = "add", domain = "music", itemId = "t-z", title = "Zelda Lullaby" }));
            svc.MutateCollectionItem(ParseJson(new { collectionId = colId, action = "add", domain = "music", itemId = "t-a", title = "Aerith Theme" }));

            // Bulk Sort A-Z
            var sorted = ParseJson(svc.MutateCollectionItem(ParseJson(new { collectionId = colId, action = "sort", sortBy = "title" })));
            Assert.True(sorted.GetProperty("ok").GetBoolean());
            var items = sorted.GetProperty("collection").GetProperty("items");
            Assert.Equal("Aerith Theme", items[0].GetProperty("title").GetString());
            Assert.Equal("Zelda Lullaby", items[1].GetProperty("title").GetString());

            // Export snapshot before clearing
            var exported = ParseJson(svc.ExportUserDataBundle());

            // Bulk Clear items
            var cleared = ParseJson(svc.MutateCollectionItem(ParseJson(new { collectionId = colId, action = "clear" })));
            Assert.Equal(2, cleared.GetProperty("cleared").GetInt32());

            // Create a second local collection and import with merge: true — must preserve BOTH!
            string col2 = svc.CreateCollectionInternal("Keep Me Local", "games", "#22c55e", "", "");
            var mergedPayload = ParseJson(new
            {
                merge = true,
                collectionsStore = new
                {
                    collections = new[]
                    {
                        new
                        {
                            id = "imported-col-1",
                            name = "Friend Shared Picks",
                            domain = "films",
                            items = new[] { new { domain = "films", itemId = "f1", title = "Arrival" } }
                        }
                    }
                }
            });
            var mergeRes = ParseJson(svc.ImportUserDataBundle(mergedPayload));
            Assert.True(mergeRes.GetProperty("ok").GetBoolean());

            var snap = ParseJson(svc.GetCollectionsSnapshot());
            var colNames = snap.GetProperty("collections").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();
            Assert.Contains("Keep Me Local", colNames);
            Assert.Contains("Friend Shared Picks", colNames);
            Assert.NotNull(exported.GetProperty("exportedAt").GetString());
        });
    }

    [Fact]
    public void Pillar3_MetadataEnrichment_PerDomainAutoToggleAndSingleVsBulkCacheClear()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            string ccDir = Path.Combine(gt, "ControlCenter");
            string filmsCache = Path.Combine(ccDir, "cinema-imdb-db.json");
            File.WriteAllText(filmsCache, """
            {
              "matrix_1999": { "title": "The Matrix", "imdbRating": 8.7 },
              "arrival_2016": { "title": "Arrival", "imdbRating": 7.9 }
            }
            """);

            var meta = new MetadataEnrichmentService(runner);

            // Configure per-domain startup auto-enrich independently
            var saved = ParseJson(meta.SaveMetaConfig(ParseJson(new
            {
                autoEnrichOnStartup = true,
                autoEnrichFilms = true,
                autoEnrichGames = false,
                autoEnrichTv = true,
                autoEnrichMusic = false,
                autoEnrichDelaySec = 25,
                autoEnrichMaxPerBoot = 80
            })));
            Assert.True(saved.GetProperty("ok").GetBoolean());
            var doms = saved.GetProperty("autoEnrichDomains");
            Assert.True(doms.GetProperty("films").GetBoolean());
            Assert.False(doms.GetProperty("games").GetBoolean());
            Assert.True(doms.GetProperty("tv").GetBoolean());
            Assert.False(doms.GetProperty("music").GetBoolean());

            // Clear SINGLE key first (matrix_1999) — arrival_2016 stays cached!
            var clearOne = ParseJson(meta.ClearMetadataCache("films", "matrix_1999"));
            Assert.Equal(1, clearOne.GetProperty("removed").GetInt32());
            string remainingText = File.ReadAllText(filmsCache);
            Assert.DoesNotContain("matrix_1999", remainingText);
            Assert.Contains("arrival_2016", remainingText);

            // Clear ENTIRE domain (films) — clears remaining entry!
            var clearDomain = ParseJson(meta.ClearMetadataCache("films", null));
            Assert.Equal(1, clearDomain.GetProperty("removed").GetInt32());
            Assert.DoesNotContain("arrival_2016", File.ReadAllText(filmsCache));

            // Save & mask optional SteamGridDB key, ensure partial auto-enrich update preserves it, and clear cleanly
            string fakeSgdb = "sgdb_unit_test_0123456789abcdef";
            var sgSaved = ParseJson(meta.SaveMetaConfig(ParseJson(new { steamGridDbApiKey = fakeSgdb })));
            Assert.True(sgSaved.GetProperty("hasSteamGridDbKey").GetBoolean());
            Assert.Equal("sgdb...cdef", sgSaved.GetProperty("maskedSteamGridDbKey").GetString());
            var partialToggle = ParseJson(meta.SaveMetaConfig(ParseJson(new { autoEnrichMusic = true })));
            Assert.True(partialToggle.GetProperty("hasSteamGridDbKey").GetBoolean());
            var sgCleared = ParseJson(meta.SaveMetaConfig(ParseJson(new { clearSteamGridDbKey = true })));
            Assert.False(sgCleared.GetProperty("hasSteamGridDbKey").GetBoolean());
        });
    }

    [Fact]
    public void Pillar3_TvSeries_BatchSeasonWatchedAndIndividualEpisodeUnwatch()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            var tv = new TvSeriesService(runner, null!);

            // Bulk mark Season 1 episodes 1..3 watched in one atomic call
            var batchAdd = ParseJson(tv.AddOrUpdateTrackedSeries(ParseJson(new
            {
                title = "Andor",
                year = 2022,
                episodeWatched = true,
                batchEpisodes = new[] { "S01E01", "S01E02", "S01E03" }
            })));
            Assert.True(batchAdd.GetProperty("ok").GetBoolean());
            var watched1 = batchAdd.GetProperty("series").GetProperty("watchedEpisodes").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Equal(3, watched1.Count);
            Assert.Contains("S01E02", watched1);

            // Individual unmark S01E02 while leaving E01 & E03 watched
            var unmarkOne = ParseJson(tv.AddOrUpdateTrackedSeries(ParseJson(new
            {
                title = "Andor",
                toggleEpisode = "S01E02",
                episodeWatched = false
            })));
            var watched2 = unmarkOne.GetProperty("series").GetProperty("watchedEpisodes").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Equal(2, watched2.Count);
            Assert.DoesNotContain("S01E02", watched2);

            // Bulk unmark whole Season 1
            var batchClear = ParseJson(tv.AddOrUpdateTrackedSeries(ParseJson(new
            {
                title = "Andor",
                episodeWatched = false,
                batchEpisodes = new[] { "S01E01", "S01E02", "S01E03" }
            })));
            Assert.Empty(batchClear.GetProperty("series").GetProperty("watchedEpisodes").EnumerateArray());
        });
    }

    [Fact]
    public void Pillar3_AuditBugGuards_DownloadsCenterAndLegendaryResume()
    {
        string repo = FindRepoRoot();
        string dlVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "DownloadsCenterView.vue"));
        // Bug #5: historyRows must never exist (replaced with finishedRows)
        Assert.DoesNotContain("historyRows", dlVue);
        Assert.Contains("finishedRows", dlVue);

        // Bug #6: Epic Legendary resume must be supported in HydraParityService
        string hydraSrc = File.ReadAllText(Path.Combine(repo, "src", "Services", "HydraParityService.cs"));
        Assert.Contains("legendary://", hydraSrc);
        Assert.Contains("RunLegendaryWorkerAsync", hydraSrc);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // PILLAR 4: AI ROUTER, CLOUD SYNC, SOUNDS, CUSTOMIZATION & SELF-DOCTOR
    // ═══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Pillar4_AiHybridRouter_SingleResetAllResetAndRestoreDefaults()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            var svc = new AiHybridRouterAndVisionService(runner);

            // Mutate config (flip routingMode & disable lemonade & enable cloud)
            svc.UpdateConfig(ParseJson(new { routingMode = "cloud_first", lemonadeEnabled = false, cloudRoutingEnabled = true }));
            var st1 = svc.GetRawConfigSnapshot();
            Assert.Equal("cloud_first", st1.RoutingMode);
            Assert.False(st1.LemonadeEnabled);
            Assert.True(st1.CloudRoutingEnabled);

            // Single provider cooldown reset
            var resetOne = ParseJson(svc.ResetCircuitBreakers("openrouter"));
            Assert.True(resetOne.GetProperty("ok").GetBoolean());

            // Bulk all-provider cooldown reset
            var resetAll = ParseJson(svc.ResetCircuitBreakers(null));
            Assert.True(resetAll.GetProperty("ok").GetBoolean());

            // Full defaults reset restores built-in defaults
            var defRes = ParseJson(svc.ResetHybridDefaults());
            Assert.True(defRes.GetProperty("ok").GetBoolean());
            var st2 = svc.GetRawConfigSnapshot();
            Assert.Equal("auto_hybrid", st2.RoutingMode);
            Assert.True(st2.LemonadeEnabled);
            Assert.False(st2.CloudRoutingEnabled);
        });
    }

    [Fact]
    public async Task Pillar4_CloudSync_PerSlotEncryptedPushPullAndBackupRestore()
    {
        await WithIsolatedProfileAsync(async (gt, runner) =>
        {
            string ccDir = Path.Combine(gt, "ControlCenter");
            string journalPath = Path.Combine(gt, "couple-journal.json");
            string tastePath = Path.Combine(ccDir, "couple-taste-model-v2.json");
            File.WriteAllText(journalPath, "{\"hades\":{\"notes\":\"Original Journal\"}}");
            File.WriteAllText(tastePath, "{\"husband\":9,\"wife\":9}");

            var svc = new CloudPartyAndSyncService(runner);
            svc.UpdateConfig(ParseJson(new
            {
                syncBackend = "local_vault",
                roomId = "test-slot-room",
                encryptionPassphrase = "StrongPassphrase#2026"
            }));

            // Push ONLY individual slot 'coop_journals' to local E2E encrypted vault
            var pushOne = ParseJson(await svc.PushEncryptedSyncBundleAsync("coop_journals"));
            Assert.True(pushOne.GetProperty("ok").GetBoolean());
            Assert.Equal("coop_journals", pushOne.GetProperty("slot").GetString());

            // Mutate local journal file, then Pull ONLY 'coop_journals' -> creates .ucc_sync_bak and restores snapshot
            File.WriteAllText(journalPath, "{\"hades\":{\"notes\":\"Local Unsaved Edit\"}}");
            var pullOne = ParseJson(await svc.PullEncryptedSyncBundleAsync("coop_journals", previewOnly: false));
            Assert.True(pullOne.GetProperty("ok").GetBoolean());
            Assert.Contains("Original Journal", File.ReadAllText(journalPath));
            Assert.True(File.Exists(journalPath + ".ucc_sync_bak"));

            // Restore ONLY 'coop_journals' backup -> recovers 'Local Unsaved Edit' without touching tastePath!
            var undoOne = ParseJson(svc.RestoreSyncBackups("coop_journals"));
            Assert.True(undoOne.GetProperty("ok").GetBoolean());
            Assert.Equal(1, undoOne.GetProperty("restoredCount").GetInt32());
            Assert.Contains("Local Unsaved Edit", File.ReadAllText(journalPath));
        });
    }

    [Fact]
    public void Pillar4_SoundThemes_BulkApplyMuteResetAndCustomFileDelete()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            var svc = new MediaBridgeAndDealsService(runner);

            // Bulk Apply All 5 slots to 'xbox'
            var applyAll = ParseJson(svc.ApplySoundThemeBulk("apply_all", "xbox"));
            Assert.True(applyAll.GetProperty("ok").GetBoolean());
            var ov1 = applyAll.GetProperty("config").GetProperty("config").GetProperty("eventSoundOverrides");
            Assert.Equal("xbox", ov1.GetProperty("achievement").GetString());
            Assert.Equal("xbox", ov1.GetProperty("scene_switch").GetString());

            // Bulk Mute All 5
            var muteAll = ParseJson(svc.ApplySoundThemeBulk("mute_all"));
            var ov2 = muteAll.GetProperty("config").GetProperty("config").GetProperty("eventSoundOverrides");
            Assert.Equal("silent", ov2.GetProperty("download_complete").GetString());
            Assert.Equal("silent", ov2.GetProperty("thermal_alert").GetString());

            // Bulk Reset All 5 to defaults
            var resetAll = ParseJson(svc.ApplySoundThemeBulk("reset_all"));
            var ov3 = resetAll.GetProperty("config").GetProperty("config").GetProperty("eventSoundOverrides");
            Assert.Equal("ps5", ov3.GetProperty("achievement").GetString());
            Assert.Equal("zen_bell", ov3.GetProperty("friend_online").GetString());

            // Custom sound file delete
            string soundDir = Path.Combine(gt, "ControlCenter", "sound-themes");
            Directory.CreateDirectory(soundDir);
            string customWav = Path.Combine(soundDir, "custom_ping.wav");
            File.WriteAllBytes(customWav, new byte[] { 0x52, 0x49, 0x46, 0x46 });
            var delRes = ParseJson(svc.DeleteCustomSoundFile("custom_ping.wav"));
            Assert.True(delRes.GetProperty("ok").GetBoolean());
            Assert.False(File.Exists(customWav));
        });
    }

    [Fact]
    public void Pillar4_CustomizationStudio_IndependentTopBarAndUtilityBeltScopedReset()
    {
        WithIsolatedProfile((gt, runner) =>
        {
            var svc = new UserCustomizationAndRulesService(runner);
            var initial = svc.GetRawStateSnapshot();
            int defaultTopCount = initial.TopBarButtons.Count;
            int defaultUtilCount = initial.UtilityBeltButtons.Count;

            // Customize BOTH TopBar and Utility Belt
            svc.SaveButtonsLayout(ParseJson(new
            {
                topBarButtons = new[] { new { id = "custom_top_only", label = "MyTop", visible = true, order = 0 } },
                utilityBeltButtons = new[] { new { id = "custom_util_only", label = "MyUtil", visible = true, order = 0 } }
            }));
            var mid = svc.GetRawStateSnapshot();
            Assert.Single(mid.TopBarButtons);
            Assert.Single(mid.UtilityBeltButtons);

            // Reset ONLY TopBar — Utility Belt stays customized!
            svc.SaveButtonsLayout(ParseJson(new { resetScope = "topbar" }));
            var afterTop = svc.GetRawStateSnapshot();
            Assert.Equal(defaultTopCount, afterTop.TopBarButtons.Count);
            Assert.Single(afterTop.UtilityBeltButtons);
            Assert.Equal("custom_util_only", afterTop.UtilityBeltButtons[0].Id);

            // Now customize TopBar again and reset ONLY Utility Belt — TopBar stays customized!
            svc.SaveButtonsLayout(ParseJson(new
            {
                topBarButtons = new[] { new { id = "custom_top_2", label = "MyTop2", visible = true, order = 0 } }
            }));
            svc.SaveButtonsLayout(ParseJson(new { resetScope = "utility" }));
            var afterUtil = svc.GetRawStateSnapshot();
            Assert.Single(afterUtil.TopBarButtons);
            Assert.Equal("custom_top_2", afterUtil.TopBarButtons[0].Id);
            Assert.Equal(defaultUtilCount, afterUtil.UtilityBeltButtons.Count);
        });
    }

    [Fact]
    public void Pillar4_SubsystemFaultBus_IndividualResolveByIdAndDismissById()
    {
        SubsystemFaultBus.ClearAll(true);
        try
        {
            var f1 = SubsystemFaultBus.Record("Audio", "ProbeA", new InvalidOperationException("Err A"), "warn");
            var f2 = SubsystemFaultBus.Record("Display", "ProbeB", new InvalidOperationException("Err B"), "error");
            Assert.Equal(2, SubsystemFaultBus.GetUnresolvedCount());

            // Resolve ONLY f1 by ID — f2 remains unresolved!
            Assert.True(SubsystemFaultBus.ResolveById(f1.Id, "Verified fixed"));
            Assert.Equal(1, SubsystemFaultBus.GetUnresolvedCount());

            // Dismiss ONLY f2 by ID — f2 removed completely, 0 unresolved remain!
            Assert.True(SubsystemFaultBus.DismissById(f2.Id));
            Assert.Equal(0, SubsystemFaultBus.GetUnresolvedCount());
            var snap = ParseJson(SubsystemFaultBus.GetSnapshot(includeResolved: true));
            var faults = snap.GetProperty("faults").EnumerateArray().ToList();
            Assert.DoesNotContain(faults, f => f.GetProperty("id").GetString() == f2.Id);
            Assert.Contains(faults, f => f.GetProperty("id").GetString() == f1.Id && f.GetProperty("resolved").GetBoolean());
        }
        finally
        {
            SubsystemFaultBus.ClearAll(true);
        }
    }

    [Fact]
    public async Task Pillar1_Watchers_MaxPerformancePowerLockToggleAndSectionReset()
    {
        await WithIsolatedProfileAsync(async (gt, runner) =>
        {
            using var svc = new NativeAutomationWatchersService(runner);
            var st0 = ParseJson(await svc.GetStatusAsync(false));
            var eq0 = st0.GetProperty("config").GetProperty("eqCinema");
            Assert.False(eq0.GetProperty("lockMaxPerformancePowerPlan").GetBoolean());
            Assert.Equal(UniversalPlatformResolver.IsDualCcdAsymmetricX3dProcessor()?"balanced":"ultimate", eq0.GetProperty("lockedPowerPlanTarget").GetString());
            Assert.False(eq0.GetProperty("lockGpuTuned24x7").GetBoolean());

            // User can explicitly opt in (use 24/7 locks or switch target to "high")
            var cfg = JsonSerializer.Deserialize<WatchersConfig>(st0.GetProperty("config").GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            cfg.EqCinema.LockMaxPerformancePowerPlan = true;
            cfg.EqCinema.LockedPowerPlanTarget = "high";
            cfg.EqCinema.LockGpuTuned24x7 = true;
            svc.UpdateConfig(cfg);

            var st1 = ParseJson(await svc.GetStatusAsync(false));
            var eq1 = st1.GetProperty("config").GetProperty("eqCinema");
            Assert.True(eq1.GetProperty("lockMaxPerformancePowerPlan").GetBoolean());
            Assert.Equal("high", eq1.GetProperty("lockedPowerPlanTarget").GetString());
            Assert.True(eq1.GetProperty("lockGpuTuned24x7").GetBoolean());
            Assert.True(NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic);

            // Reset ONLY eqCinema section -> restores conservative defaults without overwriting unrelated preferences
            svc.ResetWatcherSection("eqCinema");
            var st2 = ParseJson(await svc.GetStatusAsync(false));
            var eq2 = st2.GetProperty("config").GetProperty("eqCinema");
            Assert.False(eq2.GetProperty("lockMaxPerformancePowerPlan").GetBoolean());
            Assert.Equal(UniversalPlatformResolver.IsDualCcdAsymmetricX3dProcessor()?"balanced":"ultimate", eq2.GetProperty("lockedPowerPlanTarget").GetString());
            Assert.False(eq2.GetProperty("lockGpuTuned24x7").GetBoolean());
            Assert.False(NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic);
        });
    }

    [Fact]
    public void Pillar1_DeepStorageBloat_SafetyGuardsDriveHeadroomAndSteamVdfParser()
    {
        // 1. NVMe/SSD SLC headroom tier evaluation
        Assert.Equal("critical", UniversalCleanupService.EvaluateDriveHeadroom(42.0, 8.2).Tier);
        Assert.Equal("tight", UniversalCleanupService.EvaluateDriveHeadroom(487.2, 13.1).Tier);
        Assert.Equal("healthy", UniversalCleanupService.EvaluateDriveHeadroom(374.4, 39.3).Tier);

        // 2. Strict archive extension & protected-path allowlist (NEVER flags movies, game .pak/.bdt, AI .gguf, or OS files!)
        Assert.True(UniversalCleanupService.IsAllowedDeepArchiveFile(@"D:\Downloads\GameRepack.iso"));
        Assert.True(UniversalCleanupService.IsAllowedDeepArchiveFile(@"K:\Spiele\OldArchive.7z"));
        Assert.True(UniversalCleanupService.IsAllowedDeepArchiveFile(@"D:\Downloads\Setup.part01.exe"));
        Assert.False(UniversalCleanupService.IsAllowedDeepArchiveFile(@"K:\Spiele\Resident Evil 4\re_chunk_000.pak"));
        Assert.False(UniversalCleanupService.IsAllowedDeepArchiveFile(@"E:\films\Movie.mkv"));
        Assert.False(UniversalCleanupService.IsAllowedDeepArchiveFile(@"D:\Downloads\WeddingVideo.mp4"));
        Assert.False(UniversalCleanupService.IsAllowedDeepArchiveFile(@"D:\gpu-runs\models\gemma-4.gguf"));
        Assert.False(UniversalCleanupService.IsAllowedDeepArchiveFile(@"C:\Windows\System32\driver.cab"));
        Assert.False(UniversalCleanupService.IsAllowedDeepArchiveFile(@"D:\$Recycle.Bin\old.zip"));
        Assert.False(UniversalCleanupService.IsAllowedDeepArchiveFile(@"C:\Tools\ControlCenter\app\bundle.zip"));

        // 3. Steam libraryfolders.vdf parser
        const string sampleVdf = """
        "libraryfolders"
        {
            "0" { "path" "C:\\Program Files (x86)\\Steam" }
            "1" { "path" "D:\\SteamLibrary" }
            "2" { "path" "K:\\SteamLibrary" }
        }
        """;
        var libs = UniversalCleanupService.ParseSteamLibraryFoldersVdf(sampleVdf);
        Assert.Equal(3, libs.Count);
        Assert.Contains(@"D:\SteamLibrary", libs);
        Assert.Contains(@"K:\SteamLibrary", libs);
    }

    [Fact]
    public void Pillar1_LiveStutterBloatRadar_RgbConflictsScoreAndIgnoreList()
    {
        // 1. Competing RGB / LampArray conflict detector
        Assert.Equal("ok", PerformanceDriversService.EvaluateRgbConflicts(Array.Empty<string>()).Severity);
        Assert.Equal("ok", PerformanceDriversService.EvaluateRgbConflicts(new[] { "OpenRGB" }).Severity);
        Assert.Equal("warn", PerformanceDriversService.EvaluateRgbConflicts(new[] { "Razer Synapse / Chroma", "OpenRGB" }).Severity);
        var crit = PerformanceDriversService.EvaluateRgbConflicts(new[] { "Razer Synapse / Chroma", "OpenRGB", "Logitech LampArray / G HUB", "Windows Dynamic Lighting" });
        Assert.Equal("critical", crit.Severity);
        Assert.Equal(4, crit.ConflictCount);

        // 2. Stutter Readiness Score comparison (clean vs bloated)
        var clean = PerformanceDriversService.ComputeStutterReadinessScore(0.8, 16.0, 35.0, 50.0, 1, 0, 0, mpoDisabled: true, gameDvrOff: true, vbsHvciActive: false);
        Assert.Equal(100, clean.Score);
        Assert.Equal("Tournament Clean", clean.Tier);

        var bloated = PerformanceDriversService.ComputeStutterReadinessScore(8.7, 16.0, 88.0, 1440.0, 4, 3, 6, mpoDisabled: true, gameDvrOff: true, vbsHvciActive: false);
        Assert.True(bloated.Score < 45, $"Expected <45 for bloated PC, got {bloated.Score}");
        Assert.Equal("High Stutter Risk", bloated.Tier);

        // 3. Process category classifier
        Assert.Equal("AI Server", PerformanceDriversService.ClassifyProcessCategory("llama-server"));
        Assert.Equal("Browser", PerformanceDriversService.ClassifyProcessCategory("chrome"));
        Assert.Equal("RGB / Peripheral", PerformanceDriversService.ClassifyProcessCategory("RazerAppEngine"));
        Assert.Equal("Capture / Overlay", PerformanceDriversService.ClassifyProcessCategory("AMDRSSrcExt"));
        Assert.Equal("VPN / Network", PerformanceDriversService.ClassifyProcessCategory("CloudflareWARP"));

        // 4. Individual & bulk Ignore List persistence inside isolated profile
        WithIsolatedProfile((gt, runner) =>
        {
            var perf = new PerformanceDriversService(runner, null!);

            var r1 = ParseJson(perf.SetBloatRadarIgnore("svc:Tailscale", true));
            Assert.True(r1.GetProperty("ok").GetBoolean());
            Assert.Single(r1.GetProperty("ignoredIds").EnumerateArray());

            var r2 = ParseJson(perf.SetBloatRadarIgnore("svc:SunshineService", true));
            Assert.Equal(2, r2.GetProperty("ignoredIds").GetArrayLength());

            var r3 = ParseJson(perf.SetBloatRadarIgnore("svc:Tailscale", false));
            Assert.Single(r3.GetProperty("ignoredIds").EnumerateArray());

            var r4 = ParseJson(perf.SetBloatRadarIgnore("*", false));
            Assert.Empty(r4.GetProperty("ignoredIds").EnumerateArray());
        });
    }

    [Fact]
    public void Pillar4_FriendOutOfTheBox_BestDrivePickerAndHardwareMatchedMpvTiers()
    {
        // 1. Smart largest-drive selection for brand-new Friend PCs (prefers >=100GB free non-OS drive, skips Z:, falls back on single-drive laptop)
        const long GB = 1024L * 1024 * 1024;
        string bestDual = PcProfileManager.PickBestMediaDriveRoot(
            new[] { (@"C:\", 180 * GB), (@"D:\", 1200 * GB), (@"Z:\", 2000 * GB) },
            @"C:\Users\Friend",
            sysDriveRoot: @"C:\",
            isMechanicalDrive: root => root.Equals(@"Z:\", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(@"D:\", bestDual);

        string singleDriveLaptop = PcProfileManager.PickBestMediaDriveRoot(
            new[] { (@"C:\", 420 * GB) },
            @"C:\Users\Friend",
            sysDriveRoot: @"C:\");
        Assert.Equal(@"C:\Users\Friend", singleDriveLaptop);

        // 2. GPU VRAM-matched mpv shader tiers (prevents 4GB laptop slideshows while giving 10+GB GPUs full neural 4K HDR)
        Assert.Equal("ultra", CompanionSetupService.SelectMpvQualityTier(16, true));
        Assert.Equal("balanced", CompanionSetupService.SelectMpvQualityTier(8, true));
        Assert.Equal("smooth_laptop", CompanionSetupService.SelectMpvQualityTier(4, true));
        Assert.Equal("smooth_laptop", CompanionSetupService.SelectMpvQualityTier(8, false)); // iGPU
        Assert.Equal("ultra", CompanionSetupService.SelectMpvQualityTier(4, false, "ultra")); // user override works!

        string ultraConf = CompanionSetupService.BuildHardwareMatchedMpvConfig("ultra", 1200);
        Assert.Contains("FSRCNNX_x2_16-0-4-1.glsl", ultraConf);
        Assert.Contains("fbo-format=rgba16f", ultraConf);
        Assert.Contains("d3d11-flip=yes", ultraConf);
        Assert.Contains("video-sync=audio", ultraConf);
        Assert.Contains("interpolation=no", ultraConf);

        string balConf = CompanionSetupService.BuildHardwareMatchedMpvConfig("balanced", 400);
        Assert.Contains("KrigBilateral.glsl", balConf);
        Assert.DoesNotContain("FSRCNNX_x2_16-0-4-1.glsl", balConf);
        Assert.Contains("d3d11-flip=yes", balConf);
        Assert.Contains("video-sync=audio", balConf);

        string laptopConf = CompanionSetupService.BuildHardwareMatchedMpvConfig("smooth_laptop", 400);
        Assert.Contains("profile=fast", laptopConf);
        Assert.Contains("hwdec=d3d11va", laptopConf);
        Assert.DoesNotContain("glsl-shaders=", laptopConf);
        Assert.Contains("d3d11-flip=yes", laptopConf);
        Assert.Contains("video-sync=audio", laptopConf);

        // 2b. Verify PatchMpvConfForZeroFlash240Hz heals legacy VRR-strobing mpv.conf without clobbering user settings
        string tmpMpvDir = Path.Combine(Path.GetTempPath(), "ucc_mpv_heal_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpMpvDir);
        try
        {
            string tmpConf = Path.Combine(tmpMpvDir, "mpv.conf");
            File.WriteAllText(tmpConf, "vo=gpu-next\ngpu-api=d3d11\ntarget-colorspace-hint=yes\ntarget-peak=1200\nvideo-sync=display-resample\nalang=de,en\nslang=tr,en\n");
            Assert.True(CinemaAndSystemService.PatchMpvConfForZeroFlash240Hz(tmpConf));
            string healed = File.ReadAllText(tmpConf);
            Assert.Contains("d3d11-flip=no", healed);
            Assert.Contains("video-sync=audio", healed);
            Assert.Contains("target-colorspace-hint=auto", healed);
            Assert.Contains("target-peak=1200", healed);
            Assert.Contains("alang=de,en", healed);
            Assert.Contains("slang=tr,en", healed);
            Assert.False(CinemaAndSystemService.PatchMpvConfForZeroFlash240Hz(tmpConf));

            // 2c. Verify RTSS media-player exclusion helper writes EnableHooking=0 profiles cleanly
            int rtssWrote = NativeAutomationWatchersService.EnsureMediaPlayerRtssExclusionsInDir(tmpMpvDir);
            Assert.Equal(NativeAutomationWatchersService.MediaPlayerRtssExclusions.Length, rtssWrote);
            Assert.Contains("EnableHooking=0", File.ReadAllText(Path.Combine(tmpMpvDir, "mpv.exe.cfg")));
            Assert.Contains("EnableHooking=0", File.ReadAllText(Path.Combine(tmpMpvDir, "vlc.exe.cfg")));
            Assert.Contains("EnableHooking=0", File.ReadAllText(Path.Combine(tmpMpvDir, "mpc-hc64.exe.cfg")));
            Assert.Contains("EnableHooking=0", File.ReadAllText(Path.Combine(tmpMpvDir, "kodi.exe.cfg")));
            Assert.Equal(0, NativeAutomationWatchersService.EnsureMediaPlayerRtssExclusionsInDir(tmpMpvDir));
        }
        finally
        {
            try { Directory.Delete(tmpMpvDir, true); } catch { }
        }

        // 2d. Verify Set-RtssCaps.ps1 and Set-OledMode.ps1 contain zero-flash cinema guards
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string rtssPs = File.ReadAllText(Path.Combine(repoRoot, "scripts", "Set-RtssCaps.ps1"));
        Assert.Contains("mpv.exe.cfg", rtssPs);
        Assert.Contains("vlc.exe.cfg", rtssPs);
        Assert.Contains("mpc-hc64.exe.cfg", rtssPs);
        Assert.Contains("EnableHooking=0", rtssPs);
        string oledPs = File.ReadAllText(Path.Combine(repoRoot, "scripts", "Set-OledMode.ps1"));
        Assert.Contains("'Cinema'", oledPs);
        Assert.Contains("'CoolWhite7500'", oledPs);
        Assert.Contains("Set-AmdDeskColorTemp", oledPs);

        // 2e. Verify HDR hardware-drift detector flags TV 800-nit poisoning on a 1300-nit Desk OLED
        Assert.True(SystemControlPlaneService.IsHdrPeakNitsDriftFromHardware(800, 1300));
        Assert.False(SystemControlPlaneService.IsHdrPeakNitsDriftFromHardware(1300, 1300));
        Assert.False(SystemControlPlaneService.IsHdrPeakNitsDriftFromHardware(1200, 1300));
        Assert.False(SystemControlPlaneService.IsHdrPeakNitsDriftFromHardware(800, 0));

        // 2f. Verify first-boot friend HDR DXGI peak-nits seeding + Kelvin->DDC preset mapping
        Assert.Equal(1000, PcProfileManager.ResolveRecommendedDeskPeakNits("Dell G3223Q", 1000, 1200));
        Assert.Equal(1300, PcProfileManager.ResolveRecommendedDeskPeakNits("ASUS OLED", 1300, 400));
        Assert.Equal(400, PcProfileManager.ResolveRecommendedDeskPeakNits("Standard IPS", null, 1200));
        Assert.Equal(400, PcProfileManager.ResolveRecommendedDeskPeakNits("Standard IPS", 0, 1200));
        Assert.Equal(5, HardwareAndTvService.MapKelvinToDdcColorTempPreset(6500));
        Assert.Equal(6, HardwareAndTvService.MapKelvinToDdcColorTempPreset(7500));
        Assert.Equal(7, HardwareAndTvService.MapKelvinToDdcColorTempPreset(8200));
        Assert.Equal(4, HardwareAndTvService.MapKelvinToDdcColorTempPreset(5000));

        // 3. Isolated Friend profile guarantees writable Games/Movies/TV/Music folders + 400-nit non-OLED safe default
        WithIsolatedProfile((gt, _) =>
        {
            Assert.True(Directory.Exists(PcProfileManager.Current.PrimaryGameVault));
            Assert.True(Directory.Exists(PcProfileManager.Current.PrimaryFilmDir));
            Assert.NotEmpty(PcProfileManager.Current.SeriesRoots);
            Assert.True(Directory.Exists(PcProfileManager.Current.SeriesRoots[0]));
            Assert.True(Directory.Exists(PcProfileManager.Current.MusicLibraryDir));
            Assert.Equal(400, PcProfileManager.Current.PeakNitsDesk4k);
        });
    }
}
