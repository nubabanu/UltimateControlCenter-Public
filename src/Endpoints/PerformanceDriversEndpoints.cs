using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class PerformanceDriversEndpoints
{
    public static void MapPerformanceDriversEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/perf/overview", async (HttpRequest req, PerformanceDriversService perf) =>
        {
            bool refresh = req.Query["refresh"] == "1";
            return Results.Json(await perf.GetOverviewAsync(refresh));
        });

        app.MapPost("/api/perf/optimize", (JsonElement body, PerformanceDriversService perf) =>
        {
            string action = body.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
            return Results.Json(perf.ApplyOptimization(action, body));
        });

        app.MapPost("/api/perf/launch-tool", (JsonElement body, PerformanceDriversService perf) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(perf.LaunchOcTool(id));
        });

        app.MapGet("/api/perf/driver-updates", async (HttpRequest req, PerformanceDriversService perf) =>
        {
            bool refresh = req.Query["refresh"] == "1";
            return Results.Json(await perf.CheckDriverUpdatesAsync(refresh));
        });

        app.MapPost("/api/perf/install-driver-updates", (JsonElement body, PerformanceDriversService perf) =>
        {
            bool installAll = body.TryGetProperty("installAll", out var ia) && ia.GetBoolean();
            string? updateId = body.TryGetProperty("updateId", out var u) ? u.GetString() : null;
            return Results.Json(perf.StartDriverUpdatesInstall(updateId, installAll));
        });

        app.MapGet("/api/perf/driver-install-status", (PerformanceDriversService perf) =>
            Results.Json(perf.GetDriverInstallStatus()));

        app.MapPost("/api/perf/install-oc-tool", (JsonElement body, PerformanceDriversService perf) =>
        {
            bool installAll = body.TryGetProperty("installAll", out var ia) && ia.GetBoolean();
            string? id = body.TryGetProperty("id", out var i) ? i.GetString() : null;
            string scope = body.TryGetProperty("scope", out var sc) ? (sc.GetString() ?? "oc") : "oc";
            return Results.Json(perf.StartOcOrVendorInstall(id, installAll, scope));
        });

        app.MapGet("/api/perf/winget-upgrades", async (PerformanceDriversService perf) =>
            Results.Json(await perf.CheckWingetUpgradesAsync()));

        app.MapPost("/api/perf/upgrade-winget", (JsonElement body, PerformanceDriversService perf) =>
        {
            bool upgradeAll = body.TryGetProperty("upgradeAll", out var ua) && ua.GetBoolean();
            string? id = body.TryGetProperty("id", out var i) ? i.GetString() : null;
            return Results.Json(perf.StartWingetUpgrade(id, upgradeAll));
        });

        app.MapGet("/api/perf/job-status", (PerformanceDriversService perf) =>
            Results.Json(perf.GetJobStatus()));

        app.MapGet("/api/perf/catalog-search", async (HttpRequest req, PerformanceDriversService perf) =>
        {
            string q = req.Query["q"].ToString();
            return Results.Json(await perf.SearchCatalogDriversAsync(q));
        });

        app.MapPost("/api/perf/catalog-install", async (JsonElement body, PerformanceDriversService perf) =>
        {
            string? updateId = body.TryGetProperty("updateId", out var u) ? u.GetString() : null;
            string? title = body.TryGetProperty("title", out var t) ? t.GetString() : null;
            return Results.Json(await perf.StartCatalogDriverInstallAsync(updateId, title));
        });

        app.MapPost("/api/perf/open-optional-updates", (PerformanceDriversService perf) =>
            Results.Json(perf.OpenWindowsOptionalUpdates()));

        app.MapGet("/api/perf/catalog-scan-core", async (PerformanceDriversService perf) =>
            Results.Json(await perf.ScanCoreDriversInCatalogAsync()));

        app.MapPost("/api/perf/driver-quick-patch", async (JsonElement body, PerformanceDriversService perf) =>
            Results.Json(await perf.QuickPatchSingleDriverAsync(body)));

        app.MapPost("/api/perf/driver-auto-patch-all", async (PerformanceDriversService perf) =>
            Results.Json(await perf.AutoPatchAllDriversAsync()));

        app.MapPost("/api/perf/startup-toggle", (JsonElement body, PerformanceDriversService perf) =>
        {
            string scope = body.TryGetProperty("scope", out var s) ? (s.GetString() ?? "User") : "User";
            string name = body.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
            bool enable = !body.TryGetProperty("enable", out var e) || e.GetBoolean();
            return Results.Json(perf.SetStartupItemEnabled(scope, name, enable));
        });

        app.MapPost("/api/perf/startup-bulk", (JsonElement body, PerformanceDriversService perf) =>
        {
            string mode = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "") : "";
            return Results.Json(perf.BulkToggleStartupApps(mode, body));
        });

        app.MapGet("/api/perf/adrenalin-health", (PerformanceDriversService perf) =>
            Results.Json(perf.GetAdrenalinHealth()));

        app.MapGet("/api/perf/capframex-captures", (PerformanceDriversService perf) =>
            Results.Json(perf.GetCapFrameXCaptures()));

        app.MapGet("/api/perf/hwinfo-sensors", (PerformanceDriversService perf) =>
            Results.Json(perf.ReadHwInfoSharedMemory()));

        app.MapGet("/api/perf/vram-offload", (PerformanceDriversService perf) =>
            Results.Json(perf.GetVramOffloadStatus()));

        app.MapPost("/api/perf/vram-offload", (JsonElement body, PerformanceDriversService perf) =>
        {
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exePath", out var ep) && !string.IsNullOrWhiteSpace(ep.GetString()))
            {
                bool pin = !body.TryGetProperty("pinToIgpu", out var pEl) || pEl.GetBoolean();
                return Results.Json(perf.ToggleSingleAppVramOffload(ep.GetString()!, pin));
            }
            bool elevateRazer = body.ValueKind == JsonValueKind.Object
                && body.TryGetProperty("elevateRazer", out var er)
                && er.GetBoolean();
            return Results.Json(perf.OffloadBackgroundVramToIgpu(elevateRazer));
        });

        app.MapPost("/api/perf/vram-offload/undo", (PerformanceDriversService perf) =>
            Results.Json(perf.UndoBackgroundVramOffload()));

        app.MapGet("/api/perf/bloat-radar", async (PerformanceDriversService perf) =>
            Results.Json(await perf.ScanLiveStutterAndBloatRadarAsync()));

        app.MapPost("/api/perf/bloat-radar/apply", async (JsonElement body, PerformanceDriversService perf) =>
        {
            List<string>? ids = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("actionIds", out var aEl) && aEl.ValueKind == JsonValueKind.Array
                ? aEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : null;
            string? mode = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("mode", out var mEl) && mEl.ValueKind == JsonValueKind.String
                ? mEl.GetString()
                : null;
            string? procName = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("processName", out var pEl) && pEl.ValueKind == JsonValueKind.String
                ? pEl.GetString()
                : null;
            string? exePath = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exePath", out var eEl) && eEl.ValueKind == JsonValueKind.String
                ? eEl.GetString()
                : null;
            return Results.Json(await perf.ApplyBloatRadarActionsAsync(ids, mode, procName, exePath));
        });

        app.MapPost("/api/perf/bloat-radar/undo", async (JsonElement body, PerformanceDriversService perf) =>
        {
            string? entryId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("entryId", out var eEl) && eEl.ValueKind == JsonValueKind.String
                ? eEl.GetString()
                : null;
            return Results.Json(await perf.UndoBloatRadarAsync(entryId));
        });

        app.MapPost("/api/perf/bloat-radar/ignore", (JsonElement body, PerformanceDriversService perf) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "") : "";
            bool ignored = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("ignored", out var gEl) && gEl.GetBoolean();
            return Results.Json(perf.SetBloatRadarIgnore(id, ignored));
        });

        app.MapPost("/api/perf/bloat-radar/resolve-rgb", (JsonElement body, PerformanceDriversService perf) =>
        {
            string strategy = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("strategy", out var sEl) ? (sEl.GetString() ?? "") : "";
            return Results.Json(perf.ResolveRgbConflict(strategy));
        });
    }
}
