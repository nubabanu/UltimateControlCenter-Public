using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class SuperFeaturesEndpoints
{
    private static async Task<JsonElement?> TryReadOptionalJsonAsync(HttpRequest req)
    {
        if (req.ContentLength == 0) return null;
        try
        {
            using var doc = await JsonDocument.ParseAsync(req.Body);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadJsonScalarAsString(JsonElement obj, params string[] keys)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var k in keys)
        {
            if (!obj.TryGetProperty(k, out var el)) continue;
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Number => el.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };
        }
        return null;
    }

    private static bool? ReadOptionalBool(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var el))
            return null;
        if (el.ValueKind == JsonValueKind.True) return true;
        if (el.ValueKind == JsonValueKind.False) return false;
        if (el.ValueKind == JsonValueKind.String && bool.TryParse(el.GetString(), out bool b)) return b;
        return null;
    }

    public static void MapSuperFeaturesEndpoints(this IEndpointRouteBuilder app)
    {
        // 1. Multi-Source Achievements (Steam BVDF + Public SSR Schema + RUNE/CODEX/Goldberg/GSE/OnlineFix + SuccessStory)
        app.MapGet("/api/achievements", async (HttpRequest req, AchievementsAndJournalService achSvc) =>
        {
            string appId = req.Query["appId"].FirstOrDefault() ?? "";
            string name = req.Query["name"].FirstOrDefault() ?? "";
            string dir = req.Query["dir"].FirstOrDefault() ?? "";
            string playniteId = req.Query["playniteId"].FirstOrDefault() ?? "";
            bool refresh = req.Query["refresh"] == "1";
            return Results.Json(await achSvc.GetGameAchievementsAsync(appId, name, dir, playniteId, refresh));
        });

        // 1b. Live OLED Trophy Pop-Up Overlay (FileSystemWatcher + Click-Through Toast + Synthesized Chime)
        app.MapGet("/api/achievements/popup-config", (AchievementPopupOverlayService popups) =>
            Results.Json(popups.GetState()));

        app.MapPost("/api/achievements/popup-config", (AchievementPopupConfig cfg, AchievementPopupOverlayService popups) =>
            Results.Json(popups.UpdateConfig(cfg)));

        app.MapPost("/api/achievements/popup-test", async (JsonElement body, AchievementPopupOverlayService popups) =>
        {
            string? appId = body.TryGetProperty("appId", out var a) ? a.GetString() : null;
            string? title = body.TryGetProperty("title", out var t) ? t.GetString() : null;
            return Results.Json(await popups.TriggerTestPopupAsync(appId, title));
        });

        app.MapPost("/api/achievements/sync-schemas", async (JsonElement body, AchievementsAndJournalService achSvc, GamesCoopAndOverlaysService gamesCoop) =>
        {
            int max = body.TryGetProperty("maxLookups", out var m) && m.ValueKind == JsonValueKind.Number ? Math.Clamp(m.GetInt32(), 5, 150) : 50;
            var targets = gamesCoop.GetAllGames(false)
                .Where(g => g["isInstalled"]?.GetValue<bool>() != false)
                .Select(g => (
                    Name: g["name"]?.GetValue<string>() ?? "",
                    Dir: g["dir"]?.GetValue<string>() ?? "",
                    AppId: g["steamAppId"]?.GetValue<string>() ?? ""))
                .Where(t => !string.IsNullOrWhiteSpace(t.Name))
                .ToList();
            return Results.Json(await achSvc.SyncNonSteamSchemasAsync(targets, max));
        });

        app.MapPost("/api/achievements/sync-community", async (JsonElement body, AchievementsAndJournalService achSvc, GamesCoopAndOverlaysService gamesCoop, TasteDiscoveryAndSpaceService tasteSpace, CancellationToken ct) =>
        {
            int max = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("maxApps", out var m) && m.ValueKind == JsonValueKind.Number
                ? Math.Clamp(m.GetInt32(), 5, 120) : 50;
            bool force = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("forceRefresh", out var f) && f.ValueKind == JsonValueKind.True;
            var targets = gamesCoop.GetAllGames(false)
                .Select(g => (
                    AppId: g["steamAppId"]?.GetValue<string>() ?? "",
                    Hours: g["playtimeHours"]?.GetValue<double>() ?? 0))
                .Where(x => !string.IsNullOrWhiteSpace(x.AppId) && x.AppId.All(char.IsDigit) && x.Hours > 0)
                .OrderByDescending(x => x.Hours)
                .ToList();
            int improved = await achSvc.SyncSteamCommunityAchievementsAsync(targets, max, force, ct);
            gamesCoop.GetAllGames(true);
            tasteSpace.InvalidateEnrichedCaches();
            return Results.Json(new { ok = true, improved, scanned = Math.Min(max, targets.Count), message = $"Synced Steam Community achievements ({improved} game(s) updated)!" });
        });

        // 1c. Offline GOG Achievements Enabler (NemirtingasGalaxyEmu — 1-click reversible Galaxy64.dll/Galaxy.dll swap)
        app.MapGet("/api/achievements/gog-offline/status", (HttpRequest req, AchievementsAndJournalService achSvc) =>
        {
            string dir = req.Query["dir"].FirstOrDefault() ?? "";
            string name = req.Query["name"].FirstOrDefault() ?? "";
            string appId = req.Query["appId"].FirstOrDefault() ?? "";
            var st = AchievementsAndJournalService.InspectGogOfflineStatus(dir, name, appId);
            return Results.Json(new { ok = true, status = st });
        });

        app.MapPost("/api/achievements/gog-offline/enable", async (JsonElement body, AchievementsAndJournalService achSvc, AchievementPopupOverlayService popups, UserCustomizationAndRulesService custom) =>
        {
            string dir = body.TryGetProperty("dir", out var d) ? (d.GetString() ?? "") : "";
            string name = body.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
            string appId = body.TryGetProperty("appId", out var a) ? (a.GetString() ?? "") : "";
            string user = custom.GetRawStateSnapshot().Profile.PrimaryUserName;
            var res = await achSvc.EnableOfflineGogAchievementsAsync(dir, name, appId, user);
            popups.EnsureNemirtingasWatcherStarted();
            return Results.Json(res);
        });

        app.MapPost("/api/achievements/gog-offline/disable", (JsonElement body, AchievementsAndJournalService achSvc) =>
        {
            string dir = body.TryGetProperty("dir", out var d) ? (d.GetString() ?? "") : "";
            string name = body.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
            return Results.Json(achSvc.DisableOfflineGogAchievements(dir, name));
        });

        app.MapPost("/api/achievements/gog-offline/enable-all", async (AchievementsAndJournalService achSvc, GamesCoopAndOverlaysService gamesCoop, AchievementPopupOverlayService popups, UserCustomizationAndRulesService custom) =>
        {
            var targets = gamesCoop.GetAllGames(false)
                .Where(g => g["isInstalled"]?.GetValue<bool>() != false)
                .Select(g => (
                    Name: g["name"]?.GetValue<string>() ?? "",
                    Dir: g["dir"]?.GetValue<string>() ?? "",
                    AppId: g["steamAppId"]?.GetValue<string>() ?? ""))
                .Where(t => !string.IsNullOrWhiteSpace(t.Dir))
                .ToList();
            string user = custom.GetRawStateSnapshot().Profile.PrimaryUserName;
            var res = await achSvc.EnableOfflineGogAchievementsBatchAsync(targets, user);
            popups.EnsureNemirtingasWatcherStarted();
            return Results.Json(res);
        });

        app.MapPost("/api/achievements/gog-offline/disable-all", (AchievementsAndJournalService achSvc, GamesCoopAndOverlaysService gamesCoop) =>
        {
            var targets = gamesCoop.GetAllGames(false)
                .Where(g => g["isInstalled"]?.GetValue<bool>() != false)
                .Select(g => (Name: g["name"]?.GetValue<string>() ?? "", Dir: g["dir"]?.GetValue<string>() ?? ""))
                .Where(t => !string.IsNullOrWhiteSpace(t.Dir))
                .ToList();
            return Results.Json(achSvc.DisableOfflineGogAchievementsBatch(targets));
        });

        app.MapPost("/api/achievements/gog-offline/install-emu", async (AchievementsAndJournalService achSvc, AchievementPopupOverlayService popups) =>
        {
            var res = await achSvc.InstallNemirtingasGalaxyEmuAsync();
            popups.RefreshDynamicWatchers();
            return Results.Json(res);
        });

        // 2. Couple Co-Op Journal ("Where we left off", Boss Checklist, Shared Ratings)
        app.MapGet("/api/journal", (HttpRequest req, AchievementsAndJournalService achSvc) =>
        {
            string gameId = req.Query["gameId"].FirstOrDefault() ?? "";
            string name = req.Query["name"].FirstOrDefault() ?? "";
            return Results.Json(new { ok = true, entry = achSvc.GetJournal(gameId, name) });
        });

        app.MapGet("/api/journal/all", (AchievementsAndJournalService achSvc) =>
            Results.Json(new { ok = true, journals = achSvc.GetAllJournals() }));

        app.MapPost("/api/journal/save", (CoupleJournalEntry entry, AchievementsAndJournalService achSvc) =>
            Results.Json(achSvc.SaveJournal(entry)));

        // 3. HDR Conflict Auto-Guard, Vulkan Layer Audit & Display-Aware Peak-Nits Sync
        app.MapGet("/api/hdr/audit", (HdrGuardAndModUpdaterService hdr) =>
            Results.Json(hdr.GetHdrAudit()));

        app.MapPost("/api/hdr/fix-autohdr", (HttpRequest req, HdrGuardAndModUpdaterService hdr) =>
        {
            string? onlyExe = req.Query["exePath"].FirstOrDefault();
            bool restore = req.Query["restore"].FirstOrDefault() == "1";
            return Results.Json(hdr.FixAllAutoHdrConflicts(quiet: false, onlyExePath: onlyExe, restoreAutoHdr: restore));
        });

        app.MapPost("/api/mods/restore-hdr-bak", (JsonElement body, HdrGuardAndModUpdaterService hdr) =>
        {
            string? localPath = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("localPath", out var lp) ? lp.GetString() : null;
            return Results.Json(hdr.RestoreHdrAddonBackups(localPath));
        });

        app.MapGet("/api/hdr/nits", (HdrGuardAndModUpdaterService hdr) =>
            Results.Json(new { ok = true, config = hdr.LoadNitsConfig() }));

        app.MapPost("/api/hdr/nits-config", (HdrNitsConfig cfg, HdrGuardAndModUpdaterService hdr) =>
            Results.Json(new { ok = true, config = hdr.SaveNitsConfig(cfg), message = "Saved HDR Peak-Nits sync settings." }));

        app.MapPost("/api/hdr/sync-nits", (JsonElement body, HdrGuardAndModUpdaterService hdr) =>
        {
            string target = body.TryGetProperty("targetDisplay", out var t) ? (t.GetString() ?? "Desk") : "Desk";
            int? overrideNits = body.TryGetProperty("peakNits", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : null;
            return Results.Json(hdr.SyncPeakNitsForDisplay(target, overrideNits));
        });

        // 4. Co-Op Save Vault (Versioned Pre-Launch Backups & Safe Restore)
        app.MapGet("/api/vault/status", (HdrGuardAndModUpdaterService hdr) =>
            Results.Json(hdr.GetVaultStatus()));

        app.MapPost("/api/vault/backup", (JsonElement body, HdrGuardAndModUpdaterService hdr) =>
        {
            bool all = body.TryGetProperty("all", out var a) && a.GetBoolean();
            if (all) return Results.Json(hdr.BackupAllVaultTargets());
            string key = body.TryGetProperty("gameKey", out var k) ? (k.GetString() ?? "") : "";
            string label = body.TryGetProperty("label", out var l) ? (l.GetString() ?? "manual") : "manual";
            return Results.Json(hdr.BackupGameSaves(key, label));
        });

        app.MapPost("/api/vault/restore", (JsonElement body, HdrGuardAndModUpdaterService hdr) =>
        {
            string key = body.TryGetProperty("gameKey", out var k) ? (k.GetString() ?? "") : "";
            string bid = body.TryGetProperty("backupId", out var b) ? (b.GetString() ?? "") : "";
            return Results.Json(hdr.RestoreBackup(key, bid));
        });

        // 5. In-App Co-Op & HDR Mod Updater
        app.MapGet("/api/mods/updates", async (HttpRequest req, HdrGuardAndModUpdaterService hdr) =>
        {
            bool refresh = req.Query["refresh"].FirstOrDefault() is "1" or "true";
            return Results.Json(await hdr.CheckModUpdatesAsync(forceRefresh: refresh));
        });

        app.MapPost("/api/mods/coop-stamp", (JsonElement body, HdrGuardAndModUpdaterService hdr) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string ver = body.TryGetProperty("version", out var v) ? (v.GetString() ?? "") : "";
            return Results.Json(hdr.StampCoopModInstalledVersion(id, ver));
        });

        app.MapPost("/api/mods/update-apply", async (JsonElement body, HdrGuardAndModUpdaterService hdr) =>
        {
            string localPath = body.TryGetProperty("localPath", out var p) ? (p.GetString() ?? "") : "";
            string sourceUrl = body.TryGetProperty("sourceUrl", out var u) ? (u.GetString() ?? "") : "";
            return Results.Json(await hdr.ApplyHdrAddonUpdateAsync(localPath, sourceUrl));
        });

        app.MapPost("/api/mods/update-all-hdr", async (HdrGuardAndModUpdaterService hdr) =>
            Results.Json(await hdr.ApplyAllHdrAddonUpdatesDeduplicatedAsync()));

        // 6. Persistent Per-App Audio Auto-Routing Rules & Saved Custom Audio Matrix Scenes
        app.MapGet("/api/audio/rules", (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(new { ok = true, rules = autoAud.GetAppRules() }));

        app.MapPost("/api/audio/rules/save", (JsonElement body, AudioAutomationAndRemoteService autoAud) =>
        {
            string exe = body.TryGetProperty("exeName", out var e) ? (e.GetString() ?? "") : "";
            string rId = body.TryGetProperty("renderDeviceId", out var r) ? (r.GetString() ?? "") : "";
            string cId = body.TryGetProperty("captureDeviceId", out var c) ? (c.GetString() ?? "") : "";
            bool en = !body.TryGetProperty("enabled", out var eb) || eb.GetBoolean();
            return Results.Json(autoAud.SaveAppRule(exe, rId, cId, en));
        });

        app.MapPost("/api/audio/rules/delete", (JsonElement body, AudioAutomationAndRemoteService autoAud) =>
        {
            string exe = body.TryGetProperty("exeName", out var e) ? (e.GetString() ?? "") : "";
            return Results.Json(autoAud.DeleteAppRule(exe));
        });

        app.MapPost("/api/audio/rules/apply-now", (AudioAutomationAndRemoteService autoAud) =>
        {
            int n = autoAud.ApplyMatchingRulesOnce();
            return Results.Json(new { ok = true, applied = n, message = $"Applied saved auto-routing rules to {n} active process(es)." });
        });

        app.MapGet("/api/audio/scenes", (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(new { ok = true, scenes = autoAud.GetAudioScenes() }));

        app.MapPost("/api/audio/scenes/save", (SavedAudioScene scene, AudioAutomationAndRemoteService autoAud) =>
            Results.Json(autoAud.SaveAudioScene(scene)));

        app.MapPost("/api/audio/scenes/delete", (JsonElement body, AudioAutomationAndRemoteService autoAud) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(autoAud.DeleteAudioScene(id));
        });

        app.MapPost("/api/audio/scenes/apply", async (JsonElement body, AudioAutomationAndRemoteService autoAud) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(await autoAud.ApplyAudioSceneAsync(id));
        });

        // 7. Voice Ducking, Couch Push-to-Mute Chord & Live Dual-Controller Battery
        app.MapGet("/api/audio/voice-automation", (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(autoAud.GetVoiceAutomationState()));

        app.MapPost("/api/audio/voice-automation", (VoiceAutomationConfig cfg, AudioAutomationAndRemoteService autoAud) =>
            Results.Json(autoAud.UpdateVoiceAutomationConfig(cfg)));

        app.MapPost("/api/audio/mic-toggle", (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(autoAud.ToggleDefaultMicMute("UI")));

        app.MapGet("/api/controllers/battery", (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(new { ok = true, controllers = autoAud.GetControllerBatteryState() }));

        // 8. "Undo Last Switch" & "Back to Desk Solo" Panic Button
        app.MapGet("/api/undo/state", (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(autoAud.GetUndoState()));

        app.MapPost("/api/undo/revert", async (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(await autoAud.RevertLastSwitchAsync()));

        app.MapPost("/api/undo/restore", async (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(await autoAud.RevertLastSwitchAsync()));

        app.MapPost("/api/undo/desk-solo", async (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(await autoAud.PanicBackToDeskSoloAsync()));

        // 9. Opt-In Local Wi-Fi Phone / Tablet Couch Remote (PIN + QR Code)
        app.MapGet("/api/remote/state", (AudioAutomationAndRemoteService autoAud) =>
            Results.Json(autoAud.GetLanRemoteState()));

        app.MapPost("/api/remote/configure", async (JsonElement body, AudioAutomationAndRemoteService autoAud) =>
        {
            bool enabled = body.TryGetProperty("enabled", out var e) && e.GetBoolean();
            bool regen = body.TryGetProperty("regeneratePin", out var r) && r.GetBoolean();
            int? port = body.TryGetProperty("port", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : null;
            bool boot = body.TryGetProperty("startWithUcc",out var opt) && opt.ValueKind==JsonValueKind.True;
            return Results.Json(await autoAud.ConfigureLanRemoteAsync(enabled, regen, port, boot));
        });

        // 10. v6.1 Ultimate Per-Game Adaptive Tuning Engine (Hardware Tier, VRAM Writer, CapFrameX 1% Lows, Zero-Blur & QoL)
        app.MapGet("/api/tuning/hardware-tier", (HardwareAndTvService hwTv) =>
            Results.Json(new { ok = true, hardware = hwTv.GetHardwareTierProfile() }));

        app.MapGet("/api/tuning/telemetry", (HttpRequest req, GameOptimizationEngineService opt) =>
        {
            string? gameName = req.Query["gameName"].FirstOrDefault();
            string? exe = req.Query["exe"].FirstOrDefault();
            string? dir = req.Query["dir"].FirstOrDefault();
            return Results.Json(opt.GetCapFrameXTelemetry(gameName, exe, dir));
        });

        app.MapGet("/api/tuning/game-qol", (HttpRequest req, GameOptimizationEngineService opt) =>
        {
            string gid = req.Query["gameId"].FirstOrDefault() ?? "";
            string name = req.Query["name"].FirstOrDefault() ?? "";
            string dir = req.Query["dir"].FirstOrDefault() ?? "";
            string exe = req.Query["exe"].FirstOrDefault() ?? "";
            string eng = req.Query["engine"].FirstOrDefault() ?? "";
            string? nuc = req.Query["nucleus"].FirstOrDefault();
            string? appId = req.Query["appId"].FirstOrDefault();
            return Results.Json(opt.InspectGameQol(gid, name, dir, exe, eng, nuc, appId));
        });

        app.MapPost("/api/tuning/game-apply", (PerGameTuneRequest req, GameOptimizationEngineService opt) =>
            Results.Json(opt.ApplyPerGameTune(req)));

        app.MapPost("/api/tuning/game-revert", (JsonElement body, GameOptimizationEngineService opt) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            return Results.Json(opt.RevertPerGameTune(gid));
        });

        app.MapPost("/api/tuning/zero-blur-global", (JsonElement body, GameOptimizationEngineService opt) =>
        {
            bool dryRun = !body.TryGetProperty("dryRun", out var d) || d.GetBoolean();
            string? ovLocal = body.TryGetProperty("overrideLocalAppData", out var ol) ? ol.GetString() : null;
            string? ovReg = body.TryGetProperty("overrideRegSubKey", out var orKey) ? orKey.GetString() : null;
            return Results.Json(opt.RunGlobalZeroBlur(dryRun, ovLocal, ovReg));
        });

        app.MapPost("/api/tuning/zero-blur-undo", (GameOptimizationEngineService opt) =>
            Results.Json(opt.UndoGlobalZeroBlur()));

        // 11. v6.2 OptiScaler 0.9.5 Smart Recommendation & 1-Click Live Switcher (Zero FG)
        app.MapGet("/api/tuning/upscaler", (HttpRequest req, GameOptimizationEngineService opt) =>
        {
            string gid = req.Query["gameId"].FirstOrDefault() ?? "";
            string name = req.Query["name"].FirstOrDefault() ?? "";
            string dir = req.Query["dir"].FirstOrDefault() ?? "";
            string exe = req.Query["exe"].FirstOrDefault() ?? "";
            bool is480 = req.Query["is480"].FirstOrDefault() is "1" or "true";
            string? ovIni = req.Query["overrideIni"].FirstOrDefault();
            string? ovVendor = req.Query["overrideVendor"].FirstOrDefault();
            double? ovFps = double.TryParse(req.Query["overrideAvgFps"].FirstOrDefault(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double f) ? f : null;
            return Results.Json(opt.GetUpscalerState(gid, name, dir, exe, is480, ovIni, ovVendor, ovFps));
        });

        app.MapPost("/api/tuning/upscaler-apply", (JsonElement body, GameOptimizationEngineService opt) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            string name = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            string dir = body.TryGetProperty("gameDir", out var d) ? (d.GetString() ?? "") : "";
            string exe = body.TryGetProperty("exeName", out var e) ? (e.GetString() ?? "") : "";
            string mode = body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "") : "";
            string? ovIni = body.TryGetProperty("overrideIni", out var oi) ? oi.GetString() : null;
            return Results.Json(opt.ApplyUpscalerMode(gid, name, dir, exe, mode, ovIni));
        });

        app.MapPost("/api/tuning/upscaler-revert", (JsonElement body, GameOptimizationEngineService opt) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            return Results.Json(opt.RevertUpscalerMode(gid));
        });

        // 12. v6.5 Global High-FPS 200+ Sweep (all UE games, Keep Ultra Textures + Medium Heavy Settings + Fog/CSM Boost)
        app.MapPost("/api/tuning/high-fps-global", (JsonElement body, GameOptimizationEngineService opt) =>
        {
            bool dryRun = !body.TryGetProperty("dryRun", out var d) || d.GetBoolean();
            string? ovLocal = body.TryGetProperty("overrideLocalAppData", out var ol) ? ol.GetString() : null;
            return Results.Json(opt.RunGlobalHighFpsSweep(dryRun, ovLocal));
        });

        app.MapPost("/api/tuning/high-fps-undo", (GameOptimizationEngineService opt) =>
            Results.Json(opt.UndoGlobalHighFpsSweep()));

        // 13. v6.7 Curated Per-Game Optimized Settings Database (DF / HUB / BenchmarKing)
        app.MapGet("/api/tuning/optimized-db", () =>
            Results.Json(new { ok = true, items = GameOptimizationEngineService.GetOptimizedDb() }));

        app.MapPost("/api/tuning/optimized-apply", (PerGameTuneRequest req, GameOptimizationEngineService opt) =>
            Results.Json(opt.ApplyOptimizedProfile(req)));

        // 14. v6.8 Live PCGamingWiki Official API + Paste-Guide Optimized Settings Importer
        app.MapGet("/api/tuning/pcgw-info", async (HttpRequest req, OptimizedGuideImportAndPcgwService svc) =>
        {
            string name = req.Query["name"].FirstOrDefault() ?? "";
            bool mock = req.Query["mock"].FirstOrDefault() is "1" or "true";
            return Results.Json(await svc.FetchPcgwInfoAsync(name, mock));
        });

        app.MapPost("/api/tuning/optimized-import", (JsonElement body, OptimizedGuideImportAndPcgwService svc) =>
        {
            string name = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            string raw = body.TryGetProperty("rawText", out var r) ? (r.GetString() ?? "") : "";
            string? src = body.TryGetProperty("sourceLabel", out var s) ? s.GetString() : null;
            return Results.Json(svc.ImportOptimizedGuide(name, raw, src));
        });

        app.MapPost("/api/tuning/optimized-clear", (JsonElement body, OptimizedGuideImportAndPcgwService svc) =>
        {
            string name = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            return Results.Json(svc.ClearCustomOverride(name));
        });

        // 15. Unified Live Solo Cinema Player Bidirectional IPC & Remote (mpv \\.\pipe\ucc-mpv + MPC-HC :13579 + VLC :8080)
        app.MapGet("/api/cinema/live-player", async (CinemaAndSystemService cinemaSys) =>
            Results.Json(await cinemaSys.GetLiveSoloCinemaPlayerStateAsync()));

        app.MapPost("/api/cinema/live-player/control", async (HttpRequest req, CinemaAndSystemService cinemaSys) =>
        {
            var body = await TryReadOptionalJsonAsync(req);
            string cmd = (body.HasValue ? ReadJsonScalarAsString(body.Value, "command", "action") : null)
                      ?? req.Query["command"].FirstOrDefault()
                      ?? "";
            string? val = (body.HasValue ? ReadJsonScalarAsString(body.Value, "value", "arg") : null)
                       ?? req.Query["value"].FirstOrDefault();
            return Results.Json(await cinemaSys.ControlLiveSoloCinemaPlayerAsync(cmd, val));
        });

        // 16. Kodi JSON-RPC (:8080/jsonrpc) Two-Way Watched/Resume Sync & Library Scan
        app.MapPost("/api/cinema/kodi/sync", async (HttpRequest req, CinemaAndSystemService cinemaSys, TvSeriesService tvSvc) =>
        {
            var body = await TryReadOptionalJsonAsync(req);
            string? kodiUrl = (body.HasValue ? ReadJsonScalarAsString(body.Value, "kodiBaseUrl", "serverUrl", "url") : null)
                           ?? req.Query["kodiBaseUrl"].FirstOrDefault();
            return Results.Json(await cinemaSys.SyncKodiTwoWayWatchedStateAsync(kodiUrl, tvSvc));
        });

        app.MapPost("/api/cinema/kodi/scan", async (HttpRequest req, CinemaAndSystemService cinemaSys) =>
        {
            var body = await TryReadOptionalJsonAsync(req);
            string? kodiUrl = (body.HasValue ? ReadJsonScalarAsString(body.Value, "kodiBaseUrl", "serverUrl", "url") : null)
                           ?? req.Query["kodiBaseUrl"].FirstOrDefault();
            return Results.Json(await cinemaSys.TriggerKodiLibraryScanAsync(kodiUrl));
        });

        // 17. Jellyfin Server Status, Active Stream Guard, Configuration, Library Refresh & Two-Way REST Sync
        app.MapGet("/api/cinema/jellyfin/status", async (CinemaAndSystemService cinemaSys) =>
            Results.Json(await cinemaSys.GetJellyfinStatusAndSessionsAsync()));

        app.MapPost("/api/cinema/jellyfin/configure", async (HttpRequest req, CinemaAndSystemService cinemaSys) =>
        {
            var body = await TryReadOptionalJsonAsync(req);
            if (!body.HasValue || body.Value.ValueKind != JsonValueKind.Object)
                return Results.Json(cinemaSys.ConfigureJellyfinBridge(null, null));

            string? serverUrl = ReadJsonScalarAsString(body.Value, "serverUrl", "url");
            string? apiKey = ReadJsonScalarAsString(body.Value, "apiKey", "token");
            bool? autoRefresh = ReadOptionalBool(body.Value, "autoRefreshOnDownload");
            bool? streamGuard = ReadOptionalBool(body.Value, "activeStreamGuard");
            return Results.Json(cinemaSys.ConfigureJellyfinBridge(serverUrl, apiKey, autoRefresh, streamGuard));
        });

        app.MapPost("/api/cinema/jellyfin/sync", async (CinemaAndSystemService cinemaSys, TvSeriesService tvSvc) =>
            Results.Json(await cinemaSys.SyncJellyfinTwoWayWatchedStateAsync(tvSvc)));

        app.MapPost("/api/cinema/jellyfin/refresh", async (CinemaAndSystemService cinemaSys) =>
            Results.Json(await cinemaSys.TriggerJellyfinLibraryRefreshAsync()));

        // 18. LGTV Companion Multi-TV, Auto-HDMI Input Switch & Extended Controls
        app.MapPost("/api/tv/lgtv/extended", async (HttpRequest req, HardwareAndTvService hwTv) =>
        {
            var body = await TryReadOptionalJsonAsync(req);
            string action = (body.HasValue ? ReadJsonScalarAsString(body.Value, "action", "command") : null)
                         ?? req.Query["action"].FirstOrDefault()
                         ?? "";
            string? val = (body.HasValue ? ReadJsonScalarAsString(body.Value, "value", "arg", "hdmiPort", "port") : null)
                       ?? req.Query["value"].FirstOrDefault();
            string? deviceId = (body.HasValue ? ReadJsonScalarAsString(body.Value, "deviceId", "device") : null)
                            ?? req.Query["deviceId"].FirstOrDefault();
            return Results.Json(await hwTv.SendLgTvExtendedControlAsync(action, val, deviceId));
        });
    }
}
