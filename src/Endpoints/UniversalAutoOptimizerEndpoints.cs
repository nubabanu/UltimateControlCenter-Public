using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class UniversalAutoOptimizerEndpoints
{
    public static void MapUniversalAutoOptimizerEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/auto-optimizer/status", (UniversalAutoOptimizerService svc) =>
            Results.Json(svc.GetStatus()));

        app.MapPost("/api/auto-optimizer/config", (UniversalAutoOptimizerConfig cfg, UniversalAutoOptimizerService svc) =>
            Results.Json(svc.UpdateConfig(cfg)));

        app.MapPost("/api/auto-optimizer/run-all", async (JsonElement body, UniversalAutoOptimizerService svc) =>
        {
            bool os = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("includeOsAndPower", out var o) || o.GetBoolean();
            bool dev = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("includeDevices", out var d) || d.GetBoolean();
            bool games = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("includeAllGames", out var g) || g.GetBoolean();
            bool sfx = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("unpackDormantSfx", out var s) || s.GetBoolean();
            return Results.Json(await svc.RunFullPcGamesAndDevicesAutoOptimizeAsync(os, dev, games, sfx));
        });

        app.MapPost("/api/auto-optimizer/scan-games", async (JsonElement body, UniversalAutoOptimizerService svc) =>
        {
            bool onlyNew = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("onlyNew", out var n) && n.GetBoolean();
            bool sfx = body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("unpackDormantSfx", out var s) || s.GetBoolean();
            return Results.Json(await svc.OptimizeAllInstalledGamesAsync(onlyNew, sfx));
        });

        app.MapPost("/api/auto-optimizer/optimize-folder", (JsonElement body, UniversalAutoOptimizerService svc) =>
        {
            string name = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("gameName", out var gn) ? (gn.GetString() ?? "") : "";
            string folder = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("folder", out var fd) ? (fd.GetString() ?? "") : "";
            string? exe = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("exePath", out var ep) ? ep.GetString() : null;
            string src = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("source", out var s) ? (s.GetString() ?? "PC") : "PC";
            return Results.Json(svc.OptimizeSingleGameFolderOnDemand(name, folder, exe, src));
        });

        app.MapPost("/api/auto-optimizer/pin-audio", (UniversalAutoOptimizerService svc) =>
            Results.Json(svc.PinCurrentAudioAndMicAsProtectedDefaults()));

        app.MapPost("/api/auto-optimizer/undo-all", (UniversalAutoOptimizerService svc) =>
            Results.Json(svc.UndoAllAutoOptimizations()));

        app.MapGet("/api/auto-optimizer/ledger", (UniversalAutoOptimizerService svc) =>
            Results.Json(svc.GetLedgerEntries()));

        app.MapPost("/api/auto-optimizer/undo-game", (JsonElement body, UniversalAutoOptimizerService svc) =>
        {
            string target = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("target", out var t) ? (t.GetString() ?? "") : "";
            return Results.Json(svc.UndoSingleGameAutoOptimization(target));
        });

        app.MapPost("/api/auto-optimizer/undo-category", (JsonElement body, UniversalAutoOptimizerService svc) =>
        {
            string cat = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("category", out var c) ? (c.GetString() ?? "") : "";
            return Results.Json(svc.UndoCategoryAutoOptimization(cat));
        });

        app.MapPost("/api/auto-optimizer/exclude-game", (JsonElement body, UniversalAutoOptimizerService svc) =>
        {
            string target = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("target", out var t) ? (t.GetString() ?? "") : "";
            bool ex = !body.TryGetProperty("excluded", out var e) || e.GetBoolean();
            return Results.Json(svc.ToggleGameExclusion(target, ex));
        });
    }
}
