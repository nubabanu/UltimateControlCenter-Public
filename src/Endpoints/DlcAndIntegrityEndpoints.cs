using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class DlcAndIntegrityEndpoints
{
    public static void MapDlcAndIntegrityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/dlc-integrity/overview", (DlcAndIntegrityService svc) =>
            Results.Json(new
            {
                ok = true,
                paradox = svc.GetParadoxGamesState()
            }));

        // 1. Uncapped Multi-Store Official DLC & Expansion Manager
        app.MapGet("/api/dlc-integrity/game-dlcs", async (HttpRequest req, DlcAndIntegrityService svc) =>
        {
            string title = req.Query["title"].FirstOrDefault() ?? "";
            string? stId = req.Query["steamAppId"].FirstOrDefault();
            string? dir = req.Query["gameDir"].FirstOrDefault();
            bool refresh = req.Query["refresh"] == "1";
            int.TryParse(req.Query["offset"].FirstOrDefault(), out int offset);
            return Results.Json(await svc.GetComprehensiveGameDlcsAsync(title, stId, dir, refresh, offset));
        });

        // 2. Library-Wide 1-Click Official Free DLC & Add-On Finder
        app.MapPost("/api/dlc-integrity/scan-free-dlcs", async (JsonElement body, DlcAndIntegrityService svc) =>
        {
            int maxGames = body.TryGetProperty("maxGames", out var m) && m.TryGetInt32(out int mv) ? mv : 30;
            int offset=body.TryGetProperty("offset",out var o) && o.ValueKind==JsonValueKind.Number && o.TryGetInt32(out int n) ? n : 0;
            return Results.Json(await svc.ScanLibraryFreeDlcsAsync(maxGames,offset));
        });

        app.MapPost("/api/dlc-integrity/claim-free-dlc", (JsonElement body, DlcAndIntegrityService svc) =>
        {
            string appId = body.TryGetProperty("dlcAppId", out var d) ? (d.GetString() ?? "") : "";
            string store = body.TryGetProperty("store", out var s) ? (s.GetString() ?? "Steam") : "Steam";
            string url = body.TryGetProperty("storeUrl", out var u) ? (u.GetString() ?? "") : "";
            bool reported = body.TryGetProperty("reportedOwned", out var a) && a.ValueKind == JsonValueKind.True;
            string parent = body.TryGetProperty("parent", out var p) ? p.GetString() ?? "" : "";
            string dir = body.TryGetProperty("gameDir",out var selectedFolder) ? selectedFolder.ToString() : "";
            return Results.Json(svc.ClaimOrInstallOfficialFreeDlc(appId, store, url, reported, parent, dir));
        });

        app.MapPost("/api/dlc-integrity/claim-free-dlc-batch", (JsonElement body, DlcAndIntegrityService svc) =>
        {
            if (body.ValueKind==JsonValueKind.Object && body.TryGetProperty("requests",out var batch))
            {
                if (batch.ValueKind!=JsonValueKind.Array || batch.GetArrayLength() is <1 or >20)
                    return Results.Json(new {ok=false,message="Review 1–20 Steam requests."});
                var rows=new List<DlcAndIntegrityService.SteamRequest>();
                foreach(var entry in batch.EnumerateArray())
                {
                    if (entry.ValueKind!=JsonValueKind.Object || !entry.TryGetProperty("id",out var id) ||
                        !entry.TryGetProperty("parent",out var parent) || !entry.TryGetProperty("gameDir",out var dir) ||
                        !DlcAndIntegrityService.ValidId(id.ToString()) || !DlcAndIntegrityService.ValidId(parent.ToString()) ||
                        !Path.IsPathFullyQualified(dir.ToString()))
                        return Results.Json(new {ok=false,message="Choose a game installation for each listing."});
                    rows.Add(new(id.ToString(),parent.ToString(),dir.ToString()));
                }
                return Results.Json(svc.RequestFreeListings(rows));
            }
            var ids = new List<string>();
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("dlcAppIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var el in arr.EnumerateArray()) if (!string.IsNullOrWhiteSpace(el.ToString())) ids.Add(el.ToString());
            return Results.Json(svc.ClaimAllFreeSteamDlcs(ids));
        });

        app.MapGet("/api/dlc-integrity/policy", (DlcAndIntegrityService svc) => Results.Json(svc.DlcPolicy(null)));
        app.MapPost("/api/dlc-integrity/policy", (JsonElement body, DlcAndIntegrityService svc) =>
            Results.Json(svc.DlcPolicy(body.GetProperty("storeOnly").GetBoolean())));
        app.MapGet("/api/dlc-integrity/activity", (int? take, DlcAndIntegrityService svc) => Results.Json(svc.DlcActivity(take ?? 100)));
        app.MapPost("/api/dlc-integrity/verify", (JsonElement body, DlcAndIntegrityService svc) =>
            Results.Json(svc.CheckDelivery(body.GetProperty("parent").ToString(), body.GetProperty("id").ToString(), body.TryGetProperty("gameDir",out var d)?d.ToString():"")));
        app.MapPost("/api/dlc-integrity/undo", (JsonElement body, DlcAndIntegrityService svc) =>
            Results.Json(svc.UndoDlc(body.GetProperty("id").ToString(),
                body.TryGetProperty("preview", out var pv) && pv.ValueKind == JsonValueKind.True,
                body.TryGetProperty("token", out var tok) ? tok.GetString() : null)));

        // 3. Per-Depot & Optional DLC Disk-Space Analyzer
        app.MapGet("/api/dlc-integrity/depots", (HttpRequest req, DlcAndIntegrityService svc) =>
        {
            string? stId = req.Query["steamAppId"].FirstOrDefault();
            string? dir = req.Query["gameDir"].FirstOrDefault();
            string? name = req.Query["gameName"].FirstOrDefault();
            return Results.Json(svc.AnalyzeGameDepotsAndDiskBloat(stId, dir, name));
        });

        // 4. Deep Authenticode DLL Signature & Anti-Cheat Safety Scanner + Quarantine/Restore
        app.MapPost("/api/dlc-integrity/audit-dlls", (JsonElement body, DlcAndIntegrityService svc) =>
        {
            string? dir = body.TryGetProperty("gameDir", out var d) ? d.GetString() : null;
            string? name = body.TryGetProperty("gameName", out var n) ? n.GetString() : null;
            string? stId = body.TryGetProperty("steamAppId", out var s) ? s.GetString() : null;
            return Results.Json(svc.AuditGameDllIntegrityAndAntiCheat(dir, name, stId));
        });

        app.MapPost("/api/dlc-integrity/proxy-quarantine", (JsonElement body, DlcAndIntegrityService svc) =>
        {
            string dir = body.TryGetProperty("gameDir", out var d) ? (d.GetString() ?? "") : "";
            string mode = body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "quarantine") : "quarantine";
            return Results.Json(svc.QuarantineOrRestoreProxyDlls(dir, mode));
        });

        // 5. Official Paradox Interactive Playset, Owned-DLC Toggle & Launcher v2 Repair
        app.MapGet("/api/dlc-integrity/paradox", (DlcAndIntegrityService svc) =>
            Results.Json(svc.GetParadoxGamesState()));

        app.MapPost("/api/dlc-integrity/paradox/toggle", (JsonElement body, DlcAndIntegrityService svc) =>
        {
            string folder = body.TryGetProperty("folderName", out var f) ? (f.GetString() ?? "") : "";
            string kind = body.TryGetProperty("kind", out var k) ? (k.GetString() ?? "dlc") : "dlc";
            string rel = body.TryGetProperty("relativePath", out var r) ? (r.GetString() ?? "") : "";
            bool enabled = !body.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
            return Results.Json(svc.ToggleParadoxOwnedDlcOrMod(folder, kind, rel, enabled));
        });

        app.MapPost("/api/dlc-integrity/paradox/toggle-all", (JsonElement body, DlcAndIntegrityService svc) =>
        {
            string folder = body.TryGetProperty("folderName", out var f) ? (f.GetString() ?? "") : "";
            string kind = body.TryGetProperty("kind", out var k) ? (k.GetString() ?? "dlc") : "dlc";
            bool enabled = !body.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
            return Results.Json(svc.ToggleAllParadoxDlcsOrMods(folder, kind, enabled));
        });

        app.MapPost("/api/dlc-integrity/paradox/repair", (JsonElement body, DlcAndIntegrityService svc) =>
        {
            string? folder = body.TryGetProperty("folderName", out var f) ? f.GetString() : null;
            return Results.Json(svc.RepairParadoxLauncher(folder));
        });

        // 6. Live Sale & Historical-Low Price Tracker (CheapShark)
        app.MapGet("/api/dlc-integrity/deals", async (HttpRequest req, DlcAndIntegrityService svc) =>
        {
            string title = req.Query["title"].FirstOrDefault() ?? "";
            string? stId = req.Query["steamAppId"].FirstOrDefault();
            return Results.Json(await svc.LookupDealsAndHistoricalLowAsync(title, stId));
        });
    }
}
