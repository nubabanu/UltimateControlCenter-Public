using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class HydraParityEndpoints
{
    public static void MapHydraParityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/hydra-parity/overview", (HydraParityService svc) =>
            Results.Json(new
            {
                ok = true,
                sources = svc.GetSourcesManagerState(),
                debrid = svc.GetDebridState(),
                commonRedist = svc.GetCommonRedistStatus(),
                legendary = svc.GetLegendaryState(),
                retroAchievements = svc.GetRetroAchievementsConfigState(),
                saveSync = svc.GetSaveSyncState(),
                themes = svc.GetThemesState(),
                managedJobs = svc.GetManagedJobsForUnifiedQueue()
            }));

        // 1. Custom JSON Sources & Pipeline Settings
        app.MapGet("/api/hydra-parity/sources-manager", (HydraParityService svc) =>
            Results.Json(svc.GetSourcesManagerState()));

        app.MapPost("/api/hydra-parity/pipeline-settings", (JsonElement body, HydraParityService svc) =>
            Results.Json(svc.UpdateDownloadPipelineSettings(body)));

        app.MapPost("/api/hydra-parity/sources/toggle", (JsonElement body, HydraParityService svc) =>
        {
            string kind = body.TryGetProperty("kind", out var k) ? (k.GetString() ?? "builtin") : "builtin";
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            bool enabled = !body.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
            return Results.Json(svc.ToggleSource(kind, id, enabled));
        });

        app.MapPost("/api/hydra-parity/sources/add", async (JsonElement body, HydraParityService svc) =>
        {
            string url = body.TryGetProperty("url", out var u) ? (u.GetString() ?? "") : "";
            string? name = body.TryGetProperty("name", out var n) ? n.GetString() : null;
            return Results.Json(await svc.AddOrSyncCustomJsonSourceAsync(url, name));
        });

        app.MapPost("/api/hydra-parity/sources/refresh-all", async (HydraParityService svc) =>
            Results.Json(await svc.RefreshAllCustomJsonSourcesAsync()));

        app.MapPost("/api/hydra-parity/sources/delete", (JsonElement body, HydraParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteCustomJsonSource(id));
        });

        app.MapGet("/api/hydra/desktop-sync", (HydraAndSteamService hydraSteam) =>
            Results.Json(hydraSteam.ImportCustomSourcesFromInstalledHydraDesktop()));

        // 2. Debrid Integrations (Real-Debrid, TorBox, AllDebrid)
        app.MapGet("/api/hydra-parity/debrid", (HydraParityService svc) =>
            Results.Json(svc.GetDebridState()));

        app.MapPost("/api/hydra-parity/debrid/save", (JsonElement body, HydraParityService svc) =>
            Results.Json(svc.SaveDebridConfig(body)));

        app.MapPost("/api/hydra-parity/debrid/verify", async (JsonElement body, HydraParityService svc) =>
        {
            string prov = body.TryGetProperty("provider", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(await svc.VerifyDebridAccountAsync(prov));
        });

        // 3 & 4. Direct Hoster Unwrapper, Segmented Downloader, MonoTorrent Preview & Selective File Download
        app.MapPost("/api/hydra-parity/download/direct-or-hoster", async (JsonElement body, HydraParityService svc) =>
        {
            string url = body.TryGetProperty("url", out var u) ? (u.GetString() ?? "") : "";
            string? title = body.TryGetProperty("gameTitle", out var t) ? t.GetString() : null;
            string? dir = body.TryGetProperty("targetDir", out var d) ? d.GetString() : null;
            bool? autoInst = body.TryGetProperty("autoInstall", out var ai) && (ai.ValueKind == JsonValueKind.True || ai.ValueKind == JsonValueKind.False) ? ai.GetBoolean() : null;
            return Results.Json(await svc.ResolveAndStartDirectOrHosterDownloadAsync(url, title, dir, autoInst));
        });

        app.MapPost("/api/hydra-parity/torrent/preview", async (JsonElement body, HydraParityService svc) =>
        {
            string uri = body.TryGetProperty("uri", out var u) ? (u.GetString() ?? "")
                : (body.TryGetProperty("magnet", out var m) ? (m.GetString() ?? "")
                : (body.TryGetProperty("magnetOrPath", out var mp) ? (mp.GetString() ?? "") : ""));
            int timeout = body.TryGetProperty("timeoutSec", out var t) && t.TryGetInt32(out int ts) ? ts : 20;
            return Results.Json(await svc.PreviewTorrentFilesAsync(uri, timeout));
        });

        app.MapPost("/api/hydra-parity/torrent/start", async (JsonElement body, HydraParityService svc) =>
        {
            string uri = body.TryGetProperty("uri", out var u) ? (u.GetString() ?? "")
                : (body.TryGetProperty("magnet", out var m) ? (m.GetString() ?? "")
                : (body.TryGetProperty("magnetOrPath", out var mp) ? (mp.GetString() ?? "") : ""));
            string? title = body.TryGetProperty("gameTitle", out var t) ? t.GetString()
                : (body.TryGetProperty("title", out var t2) ? t2.GetString() : null);
            string? dir = body.TryGetProperty("saveDir", out var d) ? d.GetString() : null;
            string? forceMode = body.TryGetProperty("forceMode", out var fm) ? fm.GetString() : null;
            bool? autoInst = body.TryGetProperty("autoInstall", out var ai) && (ai.ValueKind == JsonValueKind.True || ai.ValueKind == JsonValueKind.False) ? ai.GetBoolean() : null;
            int[]? indices = null;
            if (body.TryGetProperty("selectedFileIndices", out var sfi) && sfi.ValueKind == JsonValueKind.Array)
                indices = sfi.EnumerateArray().Where(x => x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray();
            return Results.Json(await svc.StartSmartTorrentOrDebridAsync(uri, title, dir, indices, autoInst, forceMode));
        });

        app.MapPost("/api/hydra-parity/jobs/control", async (JsonElement body, HydraParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string act = body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            return Results.Json(await svc.ControlManagedJobAsync(id, act));
        });

        app.MapPost("/api/hydra-parity/jobs/password", async (JsonElement body, HydraParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string pwd = body.TryGetProperty("password", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(await svc.RetryArchiveWithPasswordAsync(id, pwd));
        });

        app.MapGet("/api/network/doh", () =>
            Results.Json(new { ok = true, mode = DohResilientNetwork.DohMode, hasGitHubToken = !string.IsNullOrWhiteSpace(DohResilientNetwork.GitHubToken) }));

        app.MapPost("/api/network/doh", async (JsonElement body, UserCustomizationAndRulesService uc) =>
        {
            if (body.TryGetProperty("mode", out var mEl) && mEl.ValueKind == JsonValueKind.String)
            {
                DohResilientNetwork.DohMode = mEl.GetString() ?? "auto_fallback";
                var snap = uc.GetRawStateSnapshot();
                snap.Endpoints.DnsOverHttpsMode = DohResilientNetwork.DohMode;
                uc.UpdateProfileAndEndpoints(JsonSerializer.SerializeToElement(new { endpoints = snap.Endpoints }));
            }
            string probeHost = body.TryGetProperty("probeHost", out var ph) ? (ph.GetString() ?? "").Trim() : "";
            string[] resolved = Array.Empty<string>();
            if (!string.IsNullOrWhiteSpace(probeHost))
            {
                var ips = await DohResilientNetwork.ResolveViaDohAsync(probeHost);
                resolved = ips.Select(x => x.ToString()).ToArray();
            }
            return Results.Json(new { ok = true, mode = DohResilientNetwork.DohMode, probeHost, resolved });
        });

        // 5. Auto-Install Archive, 7-Zip Verify / LZMA2 Backup / SHA-256 Hash & Desktop / Start Menu / Steam Non-Steam Shortcut Creator
        app.MapPost("/api/hydra-parity/auto-install", async (JsonElement body, HydraParityService svc) =>
        {
            string path = body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "";
            string? title = body.TryGetProperty("title", out var t) ? t.GetString() : null;
            return Results.Json(await svc.TriggerManualArchiveAutoInstallAsync(path, title));
        });

        app.MapPost("/api/hydra-parity/archive/verify", async (JsonElement body, HydraParityService svc) =>
        {
            string archivePath = body.TryGetProperty("archivePath", out var ap) ? (ap.GetString() ?? "")
                : (body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "");
            return Results.Json(await svc.VerifyArchiveWith7ZipAsync(archivePath));
        });

        app.MapPost("/api/hydra-parity/archive/backup-7z", async (JsonElement body, HydraParityService svc) =>
        {
            string sourceDir = body.TryGetProperty("sourceDir", out var sd) ? (sd.GetString() ?? "") : "";
            string target7zPath = body.TryGetProperty("target7zPath", out var tp) ? (tp.GetString() ?? "") : "";
            return Results.Json(await svc.CreateLzma2BackupArchiveAsync(sourceDir, target7zPath));
        });

        app.MapPost("/api/hydra-parity/archive/hash", async (JsonElement body, HydraParityService svc) =>
        {
            string path = body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(await svc.ComputeFast7zHashAsync(path));
        });

        app.MapPost("/api/hydra-parity/shortcuts/create", (JsonElement body, HydraParityService svc) =>
        {
            string name = body.TryGetProperty("gameName", out var n) ? (n.GetString() ?? "") : "";
            string exe = body.TryGetProperty("exePath", out var e) ? (e.GetString() ?? "") : "";
            string? args = body.TryGetProperty("launchArgs", out var a) ? a.GetString() : null;
            bool desktop = !body.TryGetProperty("desktop", out var d) || d.ValueKind != JsonValueKind.False;
            bool startMenu = body.TryGetProperty("startMenu", out var sm) && sm.ValueKind == JsonValueKind.True;
            bool steam = body.TryGetProperty("steamNonSteam", out var st) && st.ValueKind == JsonValueKind.True;
            return Results.Json(svc.CreateGameShortcuts(name, exe, desktop, startMenu, steam, args));
        });

        // 6. CommonRedist & PE Import Dependency Preflight
        app.MapGet("/api/hydra-parity/common-redist", (HydraParityService svc) =>
            Results.Json(svc.GetCommonRedistStatus()));

        app.MapPost("/api/hydra-parity/common-redist/install", async (JsonElement body, HydraParityService svc) =>
        {
            string id = body.TryGetProperty("packageId", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(await svc.InstallCommonRedistPackageAsync(id));
        });

        app.MapPost("/api/hydra-parity/dependencies/scan", (JsonElement body, HydraParityService svc) =>
        {
            string path = body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "";
            return Results.Json(svc.ScanGameDependencies(path));
        });

        // 7. Headless Epic Games Client (Legendary)
        app.MapGet("/api/hydra-parity/legendary/state", (HydraParityService svc) =>
            Results.Json(svc.GetLegendaryState()));

        app.MapPost("/api/hydra-parity/legendary/install", async (HydraParityService svc) =>
            Results.Json(await svc.InstallLegendaryCliAsync()));

        app.MapPost("/api/hydra-parity/legendary/auth", async (JsonElement body, HydraParityService svc) =>
        {
            string code = body.TryGetProperty("code", out var c) ? (c.GetString() ?? "") : "";
            return Results.Json(await svc.AuthenticateLegendaryAsync(code));
        });

        app.MapGet("/api/hydra-parity/legendary/games", async (HydraParityService svc) =>
            Results.Json(await svc.ListLegendaryGamesAsync()));

        app.MapPost("/api/hydra-parity/legendary/action", (JsonElement body, HydraParityService svc) =>
        {
            string appName = body.TryGetProperty("appName", out var a) ? (a.GetString() ?? "") : "";
            string title = body.TryGetProperty("title", out var t) ? (t.GetString() ?? appName) : appName;
            string mode = body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "install") : "install";
            string? dir = body.TryGetProperty("installDir", out var d) ? d.GetString() : null;
            return Results.Json(svc.EnqueueLegendaryInstallOrLaunch(appName, title, mode, dir));
        });

        app.MapPost("/api/hydra/legendary/sync-saves", async (JsonElement body, HydraParityService svc) =>
        {
            string appName = body.TryGetProperty("appName", out var a) ? (a.GetString() ?? "") : "";
            return Results.Json(await svc.SyncLegendarySavesAsync(appName));
        });

        app.MapPost("/api/hydra/legendary/verify", async (JsonElement body, HydraParityService svc) =>
        {
            string appName = body.TryGetProperty("appName", out var a) ? (a.GetString() ?? "") : "";
            return Results.Json(await svc.VerifyLegendaryInstallAsync(appName));
        });

        app.MapPost("/api/hydra/legendary/import", async (JsonElement body, HydraParityService svc) =>
        {
            string appName = body.TryGetProperty("appName", out var a) ? (a.GetString() ?? "") : "";
            string folderPath = body.TryGetProperty("folderPath", out var fp) ? (fp.GetString() ?? "")
                : (body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "");
            return Results.Json(await svc.ImportLegendaryFolderAsync(appName, folderPath));
        });

        // 8. Achievement Souvenirs, Screenshots & RetroAchievements.org
        app.MapGet("/api/hydra-parity/screenshots", (HttpRequest req, HydraParityService svc) =>
        {
            string? gid = req.Query["gameId"];
            string? stId = req.Query["steamAppId"];
            bool souv = req.Query["souvenirsOnly"] == "1";
            int lim = int.TryParse(req.Query["limit"], out int l) ? l : 100;
            return Results.Json(svc.GetScreenshotsAndSouvenirs(gid, stId, souv, lim));
        });

        app.MapGet("/api/hydra-parity/screenshots/image", (HttpRequest req, HydraParityService svc) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            string? path = svc.ResolveScreenshotFilePath(id);
            return path != null ? Results.File(path, "image/png") : Results.NotFound();
        });

        app.MapPost("/api/hydra-parity/screenshots/capture", (JsonElement body, HydraParityService svc) =>
        {
            string? gid = body.TryGetProperty("gameId", out var g) ? g.GetString() : null;
            string? gname = body.TryGetProperty("gameName", out var gn) ? gn.GetString() : null;
            string? stId = body.TryGetProperty("steamAppId", out var st) ? st.GetString() : null;
            return Results.Json(svc.CaptureGameScreenshot(gid, gname, stId));
        });

        app.MapPost("/api/hydra-parity/screenshots/delete", (JsonElement body, HydraParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(svc.DeleteScreenshot(id));
        });

        app.MapPost("/api/hydra-parity/retroachievements/config", (JsonElement body, HydraParityService svc) =>
            Results.Json(svc.SaveRetroAchievementsConfig(body)));

        app.MapGet("/api/hydra-parity/retroachievements/summary", async (HttpRequest req, HydraParityService svc) =>
        {
            int? gid = int.TryParse(req.Query["raGameId"], out int g) ? g : null;
            return Results.Json(await svc.FetchRetroAchievementsSummaryAsync(gid));
        });

        // 9. Automated Post-Exit Save Sync & Emulator Memory-Card Timeline
        app.MapGet("/api/hydra-parity/saves", (HttpRequest req, HydraParityService svc) =>
            Results.Json(svc.GetSaveSyncState(req.Query["gameId"])));

        app.MapPost("/api/hydra-parity/saves/config", (JsonElement body, HydraParityService svc) =>
            Results.Json(svc.SaveSaveSyncConfig(body)));

        app.MapPost("/api/hydra-parity/saves/backup", async (JsonElement body, HydraParityService svc) =>
        {
            string gid = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            string gname = body.TryGetProperty("gameName", out var gn) ? (gn.GetString() ?? "") : "";
            string? src = body.TryGetProperty("source", out var s) ? s.GetString() : null;
            string? dir = body.TryGetProperty("gameDir", out var d) ? d.GetString() : null;
            return Results.Json(await svc.CreateSaveSnapshotAsync(gid, gname, src, dir, "manual"));
        });

        app.MapPost("/api/hydra-parity/saves/restore", (JsonElement body, HydraParityService svc) =>
        {
            string id = body.TryGetProperty("snapshotId", out var s) ? (s.GetString() ?? "") : "";
            return Results.Json(svc.RestoreSaveSnapshot(id));
        });

        app.MapPost("/api/hydra-parity/saves/delete", (JsonElement body, HydraParityService svc) =>
        {
            string id = body.TryGetProperty("snapshotId", out var s) ? (s.GetString() ?? "") : "";
            return Results.Json(svc.DeleteSaveSnapshot(id));
        });

        // 10. Rich Store & Rig Inspector, Custom CSS Theme Store & Gamer Profile Showcase
        app.MapGet("/api/hydra-parity/store-inspect", async (HttpRequest req, HydraParityService svc) =>
        {
            string shop = req.Query["shop"].FirstOrDefault() ?? "steam";
            string objId = req.Query["objectId"].FirstOrDefault() ?? "";
            string? title = req.Query["title"];
            return Results.Json(await svc.InspectStoreGameAsync(shop, objId, title));
        });

        app.MapGet("/api/hydra-parity/themes", (HydraParityService svc) =>
            Results.Json(svc.GetThemesState()));

        app.MapPost("/api/hydra-parity/themes/save", (JsonElement body, HydraParityService svc) =>
            Results.Json(svc.SaveThemeConfig(body)));

        app.MapGet("/api/hydra-parity/profile", (HydraParityService svc) =>
            Results.Json(svc.GetGamerProfileShowcase()));

        app.MapPost("/api/hydra-parity/profile/save", (JsonElement body, HydraParityService svc) =>
            Results.Json(svc.SaveGamerProfileOrReview(body)));

        app.MapGet("/api/hydra-parity/profile/export-html", (HttpResponse res, HydraParityService svc) =>
        {
            string html = svc.ExportShareableProfileHtml();
            res.Headers.ContentDisposition = "attachment; filename=\"UCC-Gamer-Profile.html\"";
            return Results.Content(html, "text/html", Encoding.UTF8);
        });
    }
}
