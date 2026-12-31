using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class MetadataEnrichmentEndpoints
{
    public static void MapMetadataEnrichmentEndpoints(this WebApplication app)
    {
        app.MapGet("/api/metadata/status", (MetadataEnrichmentService svc) =>
            Results.Json(svc.GetStatus()));

        app.MapPost("/api/metadata/enrich/start", (JsonElement body, MetadataEnrichmentService svc) =>
        {
            string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "all") : "all";
            int maxItems = body.TryGetProperty("maxItems", out var mEl) && mEl.ValueKind == JsonValueKind.Number ? mEl.GetInt32() : 0;
            bool force = body.TryGetProperty("forceRefresh", out var fEl) && fEl.ValueKind == JsonValueKind.True;
            return Results.Json(svc.StartBatchEnrichment(domain, maxItems, force));
        });

        app.MapPost("/api/metadata/enrich/stop", (MetadataEnrichmentService svc) =>
            Results.Json(svc.StopBatch()));

        app.MapPost("/api/metadata/enrich/single", async (JsonElement body, MetadataEnrichmentService svc, CancellationToken ct) =>
        {
            string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "").ToLowerInvariant() : "";
            string id = body.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "") : "";
            string imdbId = body.TryGetProperty("imdbId", out var imEl) ? (imEl.GetString() ?? "") : "";
            int tvMazeId = body.TryGetProperty("tvMazeId", out var mzEl) && mzEl.ValueKind == JsonValueKind.Number ? mzEl.GetInt32() : 0;
            string steamAppId = body.TryGetProperty("steamAppId", out var sEl) ? (sEl.GetString() ?? "") : "";
            string artist = body.TryGetProperty("artist", out var aEl) ? (aEl.GetString() ?? "") : "";
            string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
            string? filePath = body.TryGetProperty("filePath", out var fpEl) && fpEl.ValueKind == JsonValueKind.String ? fpEl.GetString() : null;

            object? data = domain switch
            {
                "film" or "films" => await svc.EnrichSingleFilmAsync(id, imdbId, ct),
                "tv" => await svc.EnrichSingleTvAsync(id, imdbId, tvMazeId, ct),
                "game" or "games" => await svc.EnrichSingleGameAsync(id, steamAppId, title, ct),
                "music" => await svc.EnrichSingleMusicAsync(artist, title, filePath, ct),
                _ => null
            };
            return Results.Json(new { ok = data != null, domain, data, message = data != null ? "Enriched live!" : "Could not enrich metadata for this item." });
        });

        app.MapPost("/api/metadata/hydrate-batch", async (JsonElement body, MetadataEnrichmentService svc, CancellationToken ct) =>
            Results.Json(await svc.HydrateDiscoverBatchAsync(body, ct)));

        app.MapPost("/api/metadata/hydrate-telemetry-gaps", async (JsonElement body, MetadataEnrichmentService svc, CancellationToken ct) =>
        {
            int maxGames = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("maxGames", out var mEl) && mEl.ValueKind == JsonValueKind.Number
                ? mEl.GetInt32() : 60;
            return Results.Json(await svc.HydrateTelemetryGapsAsync(maxGames, ct));
        });

        app.MapGet("/api/metadata/presets", (HttpRequest req, MetadataEnrichmentService svc) =>
            Results.Json(svc.GetPresets(req.Query["scope"].FirstOrDefault())));

        app.MapPost("/api/metadata/presets", (JsonElement body, MetadataEnrichmentService svc) =>
            Results.Json(svc.SavePreset(body)));

        app.MapGet("/api/metadata/tmdb-config", (MetadataEnrichmentService svc) =>
            Results.Json(svc.GetTmdbConfig()));

        app.MapPost("/api/metadata/tmdb-config", (JsonElement body, MetadataEnrichmentService svc) =>
            Results.Json(svc.SaveTmdbConfig(body)));

        app.MapGet("/api/metadata/tmdb-discover", async (HttpRequest req, MetadataEnrichmentService svc, CancellationToken ct) =>
        {
            string type = req.Query["type"].FirstOrDefault() ?? "movie";
            var dict = req.Query.ToDictionary(kv => kv.Key, kv => kv.Value.FirstOrDefault() ?? "", StringComparer.OrdinalIgnoreCase);
            return Results.Json(await svc.TmdbDiscoverAsync(type, dict, ct));
        });

        app.MapGet("/api/metadata/parents-guide-notes", async (HttpRequest req, MetadataEnrichmentService svc, CancellationToken ct) =>
        {
            string imdbId = req.Query["imdbId"].FirstOrDefault() ?? "";
            return Results.Json(await svc.GetParentsGuideNotesAsync(imdbId, ct));
        });

        app.MapGet("/api/metadata/config", (MetadataEnrichmentService svc) =>
            Results.Json(svc.GetMetaConfig()));

        app.MapPost("/api/metadata/config", (JsonElement body, MetadataEnrichmentService svc) =>
            Results.Json(svc.SaveMetaConfig(body)));

        app.MapGet("/api/metadata/steamgriddb-test", async (HttpRequest req, MetadataEnrichmentService svc, CancellationToken ct) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "Hades";
            return Results.Json(await svc.TestSteamGridDbAsync(q, ct));
        });

        app.MapPost("/api/metadata/cache/clear", (JsonElement body, MetadataEnrichmentService svc) =>
        {
            string dom = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "all") : "all";
            string? key = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("key", out var kEl) ? kEl.GetString() : null;
            return Results.Json(svc.ClearMetadataCache(dom, key));
        });
    }
}
