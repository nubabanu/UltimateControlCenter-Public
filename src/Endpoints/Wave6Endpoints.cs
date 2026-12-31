using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public static class Wave6Endpoints
{
    public static void MapWave6Endpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/wave6/status", (Wave6OpenMediaAndProtocolsService wave6) =>
            Results.Json(wave6.GetStatus()));

        app.MapPost("/api/wave6/config", (JsonElement body, Wave6OpenMediaAndProtocolsService wave6) =>
            Results.Json(wave6.UpdateConfig(body)));

        app.MapPost("/api/wave6/reset", (Wave6OpenMediaAndProtocolsService wave6) =>
            Results.Json(wave6.ResetToDefaults()));

        // 1. Internet Archive Search & Per-Item Quality Tier Inspector (Supports Infinite Scroll Pagination)
        app.MapPost("/api/wave6/archive/search", async (
            JsonElement body,
            Wave6OpenMediaAndProtocolsService wave6,
            CancellationToken ct) =>
        {
            string? q = body.TryGetProperty("query", out var qEl) ? qEl.GetString() : "";
            string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "film") : "film";
            int limit = body.TryGetProperty("limit", out var lEl) && lEl.ValueKind == JsonValueKind.Number ? lEl.GetInt32() : 36;
            int page = body.TryGetProperty("page", out var pEl) && pEl.ValueKind == JsonValueKind.Number ? pEl.GetInt32() : 1;
            string sortBy = body.TryGetProperty("sort", out var sEl) ? (sEl.GetString() ?? "downloads") : "downloads";
            string orderBy = body.TryGetProperty("order", out var oEl) ? (oEl.GetString() ?? "desc") : "desc";
            return Results.Json(await wave6.SearchInternetArchiveAsync(q, domain, limit, ct, page, sortBy, orderBy));
        });

        app.MapPost("/api/wave6/archive/qualities", async (
            JsonElement body,
            Wave6OpenMediaAndProtocolsService wave6,
            CancellationToken ct) =>
        {
            string id = body.TryGetProperty("identifier", out var idEl) ? (idEl.GetString() ?? "") : "";
            string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "film") : "film";
            return Results.Json(await wave6.InspectArchiveQualitiesAsync(id, domain, ct));
        });

        // 2. itch.io Free DRM-Free Indie Games + Thunderstore Co-Op Mods + ModDB Feeds (Supports Infinite Scroll Offset)
        app.MapPost("/api/wave6/indie-mods/search", async (
            JsonElement body,
            Wave6OpenMediaAndProtocolsService wave6,
            CancellationToken ct) =>
        {
            string provider = body.TryGetProperty("provider", out var pEl) ? (pEl.GetString() ?? "itch_free") : "itch_free";
            string? comm = body.TryGetProperty("community", out var cEl) ? cEl.GetString() : null;
            string? q = body.TryGetProperty("query", out var qEl) ? qEl.GetString() : null;
            int limit = body.TryGetProperty("limit", out var lEl) && lEl.ValueKind == JsonValueKind.Number ? lEl.GetInt32() : 36;
            int offset = body.TryGetProperty("offset", out var oEl) && oEl.ValueKind == JsonValueKind.Number ? oEl.GetInt32() : 0;
            return Results.Json(await wave6.SearchIndieAndModsAsync(provider, comm, q, limit, ct, offset));
        });

        // 3. Global Lossless/HD Live Radio (40,000+ Stations) & Jamendo / Open Lossless Music (Supports Infinite Scroll)
        app.MapPost("/api/wave6/radio/search", async (
            JsonElement body,
            Wave6OpenMediaAndProtocolsService wave6,
            CancellationToken ct) =>
        {
            string? q = body.TryGetProperty("query", out var qEl) ? qEl.GetString() : null;
            string? tag = body.TryGetProperty("tag", out var tEl) ? tEl.GetString() : null;
            string? country = body.TryGetProperty("country", out var cEl) ? cEl.GetString() : null;
            string? tier = body.TryGetProperty("qualityTier", out var qtEl) ? qtEl.GetString() : null;
            int limit = body.TryGetProperty("limit", out var lEl) && lEl.ValueKind == JsonValueKind.Number ? lEl.GetInt32() : 36;
            int offset = body.TryGetProperty("offset", out var oEl) && oEl.ValueKind == JsonValueKind.Number ? oEl.GetInt32() : 0;
            return Results.Json(await wave6.SearchLiveRadioAsync(q, tag, country, tier, limit, ct, offset));
        });

        app.MapPost("/api/wave6/open-music/search", async (
            JsonElement body,
            Wave6OpenMediaAndProtocolsService wave6,
            CancellationToken ct) =>
        {
            string? q = body.TryGetProperty("query", out var qEl) ? qEl.GetString() : null;
            string? tier = body.TryGetProperty("qualityTier", out var qtEl) ? qtEl.GetString() : null;
            int limit = body.TryGetProperty("limit", out var lEl) && lEl.ValueKind == JsonValueKind.Number ? lEl.GetInt32() : 36;
            int page = body.TryGetProperty("page", out var pEl) && pEl.ValueKind == JsonValueKind.Number ? pEl.GetInt32() : 1;
            return Results.Json(await wave6.SearchOpenLosslessMusicAsync(q, tier, limit, ct, page));
        });

        // 4. Unified Quality-Selectable Download Dispatcher
        app.MapPost("/api/wave6/download", async (
            JsonElement body,
            Wave6OpenMediaAndProtocolsService wave6,
            CancellationToken ct) =>
            Results.Json(await wave6.StartQualityDownloadAsync(body, ct)));

        // 5. 1-Click Prowlarr / Jackett Bulk Torznab Indexer Auto-Sync
        app.MapPost("/api/wave6/indexers/sync-prowlarr-jackett", async (
            JsonElement body,
            Wave6OpenMediaAndProtocolsService wave6,
            CancellationToken ct) =>
            Results.Json(await wave6.SyncProwlarrOrJackettAsync(body, ct)));
    }
}
