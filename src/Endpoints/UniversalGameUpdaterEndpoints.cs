using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class UniversalGameUpdaterEndpoints
{
    public static void MapUniversalGameUpdaterEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/updates/inventory", (HttpRequest req, UniversalGameUpdaterService updater) =>
        {
            string channel = req.Query["channel"].FirstOrDefault() ?? "all";
            bool forceRefresh = (req.Query["refresh"].FirstOrDefault() is "1" or "true")
                || (req.Query["force"].FirstOrDefault() is "1" or "true");
            return Results.Json(updater.GetInstalledGamesUpdateInventory(channel, forceRefresh));
        });

        app.MapGet("/api/updates/dashboard", (UniversalGameUpdaterService updater) =>
            Results.Json(updater.GetUpdaterDashboardState()));

        app.MapPost("/api/updates/check-game", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string gameId = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            bool hydra = !body.TryGetProperty("includeHydra", out var h) || h.GetBoolean();
            return Results.Json(new { ok = true, result = await updater.CheckSingleGameUpdateAsync(gameId, hydra) });
        });

        app.MapPost("/api/updates/scan", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string scope = body.TryGetProperty("scope", out var s) ? (s.GetString() ?? "drmfree-and-gog") : "drmfree-and-gog";
            int maxGames = body.TryGetProperty("maxGames", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 80;
            return Results.Json(await updater.ScanLibraryUpdatesAsync(scope, maxGames));
        });

        app.MapPost("/api/updates/apply-remote", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string gameId = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            string uri = body.TryGetProperty("uri", out var u) ? (u.GetString() ?? "") : "";
            string? ver = body.TryGetProperty("targetVersion", out var v) ? v.GetString() : null;
            string? src = body.TryGetProperty("sourceLabel", out var sl) ? sl.GetString() : null;
            return Results.Json(await updater.StartRemoteInPlaceUpdateAsync(gameId, uri, ver, src,body.TryGetProperty("targetStamp",out var stamp)?stamp.GetString():null));
        });

        app.MapPost("/api/updates/apply-local", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string gameId = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            string path = body.TryGetProperty("path", out var p) ? (p.GetString() ?? "") : "";
            string? ver = body.TryGetProperty("targetVersion", out var v) ? v.GetString() : null;
            return Results.Json(await updater.ApplyLocalArchiveOrFolderInPlaceAsync(gameId, path, ver,body.TryGetProperty("targetStamp",out var stamp)?stamp.GetString():null));
        });

        app.MapPost("/api/updates/review", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string? approved = body.TryGetProperty("review", out var r) ? r.GetString() : null;
            bool cancel = body.TryGetProperty("cancel", out var c) && c.ValueKind == JsonValueKind.True;
            return Results.Json(await updater.ReviewJobAsync(id, approved, cancel));
        });

        app.MapPost("/api/updates/recovery", (JsonElement body, UniversalGameUpdaterService updater) =>
            Results.Json(updater.ReviewRecovery(body.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "",
                body.TryGetProperty("review", out var r) ? r.GetString() : null)));

        app.MapPost("/api/updates/rollback", (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(updater.RollbackInPlaceUpdate(id, body.TryGetProperty("review", out var r) ? r.GetString() : null));
        });

        app.MapPost("/api/updates/delete-shield", (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(updater.DeleteShieldBackup(id));
        });

        app.MapPost("/api/updates/delete-all-shields", (UniversalGameUpdaterService updater) =>
            Results.Json(updater.DeleteShieldBackup(null)));

        app.MapPost("/api/updates/run-installer", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string jobId = body.TryGetProperty("jobId", out var j) ? (j.GetString() ?? "") : "";
            return Results.Json(await updater.LaunchExtractedPatchInstaller(jobId));
        });

        app.MapPost("/api/updates/arm-shield", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string gameId = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
            return Results.Json(await updater.CreateStandaloneModAndConfigShieldAsync(gameId));
        });

        app.MapPost("/api/updates/restore-shield-mods", (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            string id = body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(id) && body.TryGetProperty("gameId", out var g))
                id = g.GetString() ?? "";
            if (string.IsNullOrWhiteSpace(id) && body.TryGetProperty("jobId", out var j))
                id = j.GetString() ?? "";
            return Results.Json(updater.RestoreShieldedModsAndConfigs(id, body.TryGetProperty("review", out var r) ? r.GetString() : null));
        });

        app.MapPost("/api/updates/override", (JsonElement body, UniversalGameUpdaterService updater) =>
            Results.Json(updater.SaveCustomGameUpdateOverride(body)));

        app.MapPost("/api/updates/update-all", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            bool wake = body.ValueKind == JsonValueKind.Object &&
                body.TryGetProperty("wakeStoreClients", out var w) && w.ValueKind == JsonValueKind.True;
            return Results.Json(await updater.RunUnifiedUpdateAllAsync(wake));
        });

        app.MapGet("/api/updates/automation", (UniversalGameUpdaterService updater) =>
            Results.Json(updater.GetAutomationState()));

        app.MapPost("/api/updates/automation", (JsonElement body, UniversalGameUpdaterService updater) =>
            Results.Json(updater.SaveAutomationConfig(body)));

        app.MapPost("/api/updates/auto-patch-batch", async (JsonElement body, UniversalGameUpdaterService updater) =>
        {
            double? capGb = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("maxSizeGb", out var m) && m.TryGetDouble(out double mv) ? mv : null;
            bool full = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("includeFullBuilds", out var f) && f.ValueKind == JsonValueKind.True;
            bool patchesOnly = !(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("patchesOnly", out var po) && po.ValueKind == JsonValueKind.False) && !full;
            return Results.Json(await updater.BatchAutoPatchReadyGamesAsync(capGb, full, patchesOnly, body.TryGetProperty("review", out var r) ? r.GetString() : null));
        });

        app.MapPost("/api/updates/scan-drop-folder", async (UniversalGameUpdaterService updater) =>
            Results.Json(await updater.PollDropFolderOnceAsync(forceEvenIfToggleOff: true)));

        app.MapPost("/api/updates/open-drop-folder", (UniversalGameUpdaterService updater) =>
            Results.Json(updater.OpenDropFolder()));
    }
}
