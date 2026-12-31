using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class PlayniteParityEndpoints
{
    public static void MapPlayniteParityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/playnite-parity/overview", (PlayniteParityService svc) =>
        {
            var emus = svc.GetEmulatorProfiles(false);
            var emuCfg = svc.GetEmulatorsConfig();
            return Results.Json(new
            {
                ok = true,
                settings = svc.GetSettings(),
                emulators = emus,
                installedEmulatorsCount = emus.Count(e => e.Installed),
                romFolders = emuCfg.RomFolders,
                romCount = svc.GetScannedRoms().Count,
                customGames = svc.GetCustomGames(),
                overridesCount = svc.GetOverrides().Count,
                standaloneCloudCount = svc.GetStandaloneCloudGames().Count,
                playtime = svc.GetPlaytimeAndSessions(null, 25),
                backups = svc.ListLibraryBackups()
            });
        });

        app.MapGet("/api/playnite-parity/settings", (PlayniteParityService svc) =>
            Results.Json(new { ok = true, settings = svc.GetSettings() }));

        app.MapPost("/api/playnite-parity/settings", (PlayniteGlobalSettings settings, PlayniteParityService svc) =>
            Results.Json(svc.SaveSettings(settings)));

        app.MapPost("/api/playnite-parity/cloud-sync", async (JsonElement body, PlayniteParityService svc) =>
        {
            string? sid = body.TryGetProperty("steamId64", out var sEl) ? sEl.GetString() : null;
            string? key = body.TryGetProperty("steamWebApiKey", out var kEl) ? kEl.GetString() : null;
            return Results.Json(await svc.SyncStandaloneCloudLibrariesAsync(sid, key));
        });

        app.MapPost("/api/playnite-parity/retire-playnite", (JsonElement body, PlayniteParityService svc) =>
        {
            bool retire = !body.TryGetProperty("retire", out var rEl) || rEl.ValueKind != JsonValueKind.False;
            return Results.Json(svc.MigrateAndRetirePlaynite(retire));
        });

        app.MapGet("/api/playnite-parity/emulators", (HttpRequest req, PlayniteParityService svc) =>
        {
            bool rescan = req.Query["rescan"] == "1";
            return Results.Json(new
            {
                ok = true,
                emulators = svc.GetEmulatorProfiles(rescan),
                romFolders = svc.GetEmulatorsConfig().RomFolders,
                romCount = svc.GetScannedRoms().Count,
                roms = svc.GetScannedRoms().Take(300)
            });
        });

        app.MapPost("/api/playnite-parity/emulators/save", (JsonElement body, PlayniteParityService svc) =>
            Results.Json(svc.UpdateEmulatorProfile(body)));

        app.MapPost("/api/playnite-parity/roms/folder", (JsonElement body, PlayniteParityService svc) =>
            Results.Json(svc.SaveRomFolderAndScan(body)));

        app.MapPost("/api/playnite-parity/roms/scan", (PlayniteParityService svc) =>
            Results.Json(svc.ScanAllRomFolders()));

        app.MapPost("/api/playnite-parity/custom-games/save", (JsonElement body, PlayniteParityService svc) =>
            Results.Json(svc.AddOrUpdateCustomGame(body)));

        app.MapPost("/api/playnite-parity/custom-games/delete", (JsonElement body, PlayniteParityService svc) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            return Results.Json(svc.DeleteCustomGame(id));
        });

        app.MapGet("/api/playnite-parity/uwp-apps", (PlayniteParityService svc) =>
            Results.Json(svc.ScanInstalledUwpApps()));

        app.MapGet("/api/playnite-parity/override", (HttpRequest req, PlayniteParityService svc) =>
        {
            string? id = req.Query["id"];
            string? pnId = req.Query["playniteId"];
            string? stId = req.Query["steamAppId"];
            var ov = svc.FindOverride(id, pnId, stId);
            return Results.Json(new { ok = true, hasOverride = ov != null, record = ov });
        });

        app.MapPost("/api/playnite-parity/override/save", (JsonElement body, PlayniteParityService svc) =>
            Results.Json(svc.SaveGameOverride(body)));

        app.MapPost("/api/playnite-parity/artwork/upload", (JsonElement body, PlayniteParityService svc) =>
            Results.Json(svc.UploadCustomGameArtwork(body)));

        app.MapPost("/api/playnite-parity/bulk-edit", (JsonElement body, PlayniteParityService svc) =>
            Results.Json(svc.ApplyBulkEdit(body)));

        app.MapGet("/api/playnite-parity/trailer", async (HttpRequest req, PlayniteParityService svc) =>
        {
            string? id = req.Query["id"];
            string? stId = req.Query["steamAppId"];
            string? title = req.Query["title"];
            return Results.Json(await svc.GetGameTrailerAsync(id, stId, title));
        });

        app.MapPost("/api/playnite-parity/custom-action/run", (JsonElement body, PlayniteParityService svc) =>
        {
            string gid = body.TryGetProperty("gameId", out var gEl) ? (gEl.GetString() ?? "") : "";
            string aid = body.TryGetProperty("actionId", out var aEl) ? (aEl.GetString() ?? "") : "";
            return Results.Json(svc.ExecuteCustomGameAction(gid, aid));
        });

        app.MapGet("/api/playnite-parity/sessions", (HttpRequest req, PlayniteParityService svc) =>
        {
            string? gid = req.Query["gameId"];
            int lim = int.TryParse(req.Query["limit"], out int l) ? Math.Clamp(l, 1, 500) : 80;
            return Results.Json(svc.GetPlaytimeAndSessions(gid, lim));
        });

        app.MapGet("/api/playnite-parity/backups", (PlayniteParityService svc) =>
            Results.Json(svc.ListLibraryBackups()));

        app.MapPost("/api/playnite-parity/backups/create", (PlayniteParityService svc) =>
            Results.Json(svc.CreateLibraryBackupZip()));

        app.MapPost("/api/playnite-parity/backups/restore", (JsonElement body, PlayniteParityService svc) =>
        {
            string path = body.TryGetProperty("zipPath", out var zEl) ? (zEl.GetString() ?? "") : "";
            return Results.Json(svc.RestoreLibraryBackupZip(path));
        });

        app.MapGet("/api/playnite-parity/export", (HttpRequest req, HttpResponse res, PlayniteParityService svc, TasteDiscoveryAndSpaceService taste) =>
        {
            string fmt = req.Query["format"].FirstOrDefault() ?? "json";
            var (content, contentType, fileName) = svc.ExportLibraryPayload(fmt, taste.GetEnrichedGames(false));
            res.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
            return Results.Content(content, contentType, Encoding.UTF8);
        });

        app.MapPost("/api/playnite-parity/pick-file", (JsonElement body) =>
        {
            string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "Select File") : "Select File";
            string filter = body.TryGetProperty("filter", out var fEl) ? (fEl.GetString() ?? "All Files (*.*)|*.*") : "All Files (*.*)|*.*";
            string initialDir = body.TryGetProperty("initialDir", out var dEl) ? (dEl.GetString() ?? "") : "";

            string? picked = null;
            bool cancelled = false;
            var t = new Thread(() =>
            {
                try
                {
                    using var dlg = new OpenFileDialog
                    {
                        Title = title,
                        Filter = filter,
                        CheckFileExists = true
                    };
                    if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
                        dlg.InitialDirectory = initialDir;
                    if (dlg.ShowDialog() == DialogResult.OK)
                        picked = dlg.FileName;
                    else
                        cancelled = true;
                }
                catch { cancelled = true; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(120000);
            return Results.Json(new { ok = !string.IsNullOrEmpty(picked), cancelled, path = picked ?? "" });
        });

        app.MapPost("/api/playnite-parity/pick-folder", (JsonElement body) =>
        {
            string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "Select Folder") : "Select Folder";
            string initialDir = body.TryGetProperty("initialDir", out var dEl) ? (dEl.GetString() ?? "") : "";

            string? picked = null;
            bool cancelled = false;
            var t = new Thread(() =>
            {
                try
                {
                    using var dlg = new FolderBrowserDialog
                    {
                        Description = title,
                        UseDescriptionForTitle = true,
                        ShowNewFolderButton = true
                    };
                    if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
                        dlg.SelectedPath = initialDir;
                    if (dlg.ShowDialog() == DialogResult.OK)
                        picked = dlg.SelectedPath;
                    else
                        cancelled = true;
                }
                catch { cancelled = true; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join(120000);
            return Results.Json(new { ok = !string.IsNullOrEmpty(picked), cancelled, path = picked ?? "" });
        });
    }
}
