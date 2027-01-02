using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public sealed record GameAutoTuneRequest(OptimalGameRecipe Recipe, bool ExecuteAndLaunch = false, bool ResetToAuto = false, bool SaveOverride = false);
public sealed record FilmAutoTuneRequest(OptimalFilmRecipe? Recipe = null, bool ExecuteAndPlay = false, bool ResetToAuto = false, bool SaveOverride = false, string? FilmId = null, string? SecondarySubLang = null);
public sealed record TvAutoTuneRequest(OptimalTvRecipe Recipe, bool ExecuteAndPlay = false, bool ResetToAuto = false, bool SaveOverride = false);
public sealed record MusicAutoTuneRequest(OptimalMusicRecipe Recipe, bool SaveOverride = false, bool ResetToAuto = false);

public static class IntelligenceAndAutoTuneEndpoints
{
    public static void MapIntelligenceAndAutoTuneEndpoints(this IEndpointRouteBuilder app)
    {
        // 1. Automatic Per-Item Optimal Settings Engine + Full User Override Store (Games, Films & Music)
        app.MapGet("/api/autotune/game", (HttpRequest req, AutoOptimizerAndNotificationsService autoOpt) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            return Results.Json(autoOpt.GetOptimalGameRecipe(id));
        });

        app.MapPost("/api/autotune/game", async (GameAutoTuneRequest body, AutoOptimizerAndNotificationsService autoOpt) =>
            Results.Json(await autoOpt.SaveOrExecuteOptimalGameAsync(body.Recipe, body.ExecuteAndLaunch, body.ResetToAuto, body.SaveOverride)));

        app.MapGet("/api/autotune/film", (HttpRequest req, AutoOptimizerAndNotificationsService autoOpt) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            return Results.Json(autoOpt.GetOptimalFilmRecipe(id));
        });

        app.MapPost("/api/autotune/film", async (FilmAutoTuneRequest body, AutoOptimizerAndNotificationsService autoOpt) =>
        {
            var effRecipe = body.Recipe ?? autoOpt.GetOptimalFilmRecipe(body.FilmId ?? "");
            return Results.Json(await autoOpt.SaveOrExecuteOptimalFilmAsync(effRecipe, body.ExecuteAndPlay, body.ResetToAuto, body.SaveOverride, body.SecondarySubLang));
        });

        app.MapGet("/api/autotune/tv", (HttpRequest req, AutoOptimizerAndNotificationsService autoOpt) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            string? title = req.Query["title"].FirstOrDefault();
            string? year = req.Query["year"].FirstOrDefault();
            string? genres = req.Query["genres"].FirstOrDefault();
            return Results.Json(autoOpt.GetOptimalTvRecipe(id, title, year, genres));
        });

        app.MapPost("/api/autotune/tv", async (TvAutoTuneRequest body, AutoOptimizerAndNotificationsService autoOpt) =>
            Results.Json(await autoOpt.SaveOrExecuteOptimalTvAsync(body.Recipe, body.ExecuteAndPlay, body.ResetToAuto, body.SaveOverride)));

        app.MapGet("/api/autotune/experience-matrix", (HttpRequest req, AutoOptimizerAndNotificationsService autoOpt) =>
        {
            string domain = req.Query["domain"].FirstOrDefault() ?? "game";
            string? id = req.Query["id"].FirstOrDefault();
            string? title = req.Query["title"].FirstOrDefault();
            return Results.Json(autoOpt.GetExperienceMatrix(domain, id, title));
        });

        app.MapGet("/api/autotune/music", (HttpRequest req, AutoOptimizerAndNotificationsService autoOpt) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            string title = req.Query["title"].FirstOrDefault() ?? "";
            string genre = req.Query["genre"].FirstOrDefault() ?? "";
            bool lossless = req.Query["lossless"] != "0";
            return Results.Json(autoOpt.GetOptimalMusicRecipe(id, title, genre, lossless));
        });

        app.MapPost("/api/autotune/music", async (MusicAutoTuneRequest body, AutoOptimizerAndNotificationsService autoOpt) =>
            Results.Json(await autoOpt.ApplyOptimalMusicRecipeAsync(body.Recipe, body.SaveOverride, body.ResetToAuto)));

        app.MapGet("/api/autotune/overrides", (AutoOptimizerAndNotificationsService autoOpt) =>
            Results.Json(autoOpt.GetAllCustomOverridesSummary()));

        app.MapPost("/api/autotune/reset-all", (JsonElement body, AutoOptimizerAndNotificationsService autoOpt) =>
        {
            string dom = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("domain", out var d) ? (d.GetString() ?? "all") : "all";
            return Results.Json(autoOpt.ResetAllAutoTuneOverrides(dom));
        });

        app.MapGet("/api/autotune/session-restore", (AutoOptimizerAndNotificationsService autoOpt) =>
            Results.Json(autoOpt.GetSessionRestoreStatus()));

        app.MapPost("/api/autotune/session-restore", async (JsonElement body, AutoOptimizerAndNotificationsService autoOpt) =>
        {
            bool? autoOn = body.TryGetProperty("autoRestoreOnExit", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False ? a.GetBoolean() : null;
            bool restoreNow = body.TryGetProperty("restoreNow", out var r) && r.ValueKind == JsonValueKind.True;
            bool clear = body.TryGetProperty("clear", out var c) && c.ValueKind == JsonValueKind.True;
            return Results.Json(await autoOpt.ControlSessionRestoreAsync(autoOn, restoreNow, clear, body.TryGetProperty("id",out var id) && id.ValueKind==JsonValueKind.String?id.GetString():null));
        });

        // 2. Zero-Distraction Notification & Popup Control Deck (In-App + Windows 11 + Game Bar + AMD + Banners)
        app.MapGet("/api/notifications/state", (AutoOptimizerAndNotificationsService autoOpt) =>
            Results.Json(autoOpt.GetFullNotificationsState()));

        app.MapPost("/api/notifications/update", (JsonElement body, AutoOptimizerAndNotificationsService autoOpt) =>
            Results.Json(autoOpt.UpdateNotificationsPolicy(body)));

        // 3. White-Box Taste Engine, Live Metacritic Hydrator, Completion Tracker & Safe-Uninstall Space Advisor
        app.MapGet("/api/intelligence/dashboard", (TasteDiscoveryAndSpaceService tasteSpace) =>
            Results.Json(tasteSpace.GetIntelligenceAndSpaceDashboard()));

        app.MapGet("/api/diary/unified", (CoupleTasteEngineV2 coupleTaste) =>
            Results.Json(coupleTaste.GetUnifiedWatchedDiary(syncTelemetry: true)));

        app.MapPost("/api/intelligence/recompute-taste", (CinemaAndSystemService cinemaSys, TvSeriesService tvSvc, CoupleTasteEngineV2 coupleTaste) =>
        {
            int autoUpdated = cinemaSys.IngestWatchTelemetry(tvSvc);
            var m = coupleTaste.Recompute();
            return Results.Json(new
            {
                ok = true,
                autoUpdated,
                learnedSignals = coupleTaste.GetLearnedSignalsSummary(),
                message = $"Synced watch history ({autoUpdated} updated) & relearned from {m.TrainedFilmsCount} films + {m.TrainedTvCount} TV series ({m.RatedCount} rated, {m.NotesCount} notes)."
            });
        });

        app.MapPost("/api/intelligence/weights", (WhiteBoxTasteWeights weights, TasteDiscoveryAndSpaceService tasteSpace) =>
            Results.Json(tasteSpace.SaveWeights(weights)));

        app.MapPost("/api/intelligence/progress", (JsonElement body, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            string domain = body.GetProperty("domain").GetString() ?? "game";
            string itemId = body.GetProperty("id").GetString() ?? "";
            string? status = body.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            string? rating = body.TryGetProperty("rating", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            int? pct = body.TryGetProperty("progressPct", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : null;
            string? note = body.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            List<string>? genres = body.TryGetProperty("genres", out var g) && g.ValueKind == JsonValueKind.Array
                ? g.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : null;
            return Results.Json(tasteSpace.UpdateItemStatusOrRating(domain, itemId, status, rating, pct, note, genres));
        });

        app.MapPost("/api/intelligence/cleanup", async (JsonElement body, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            string kind = body.GetProperty("kind").GetString() ?? "";
            return Results.Json(await tasteSpace.SafeUninstallOrRecycleAsync(kind, body));
        });

        app.MapGet("/api/cleanup/scan", async (HttpRequest req, UniversalCleanupService cleanup) =>
            Results.Json(await cleanup.ScanAllAsync(req.Query["refresh"] == "1")));

        app.MapPost("/api/cleanup/action", async (JsonElement body, UniversalCleanupService cleanup) =>
        {
            string kind = body.TryGetProperty("kind", out var k) ? (k.GetString() ?? "") : "";
            return Results.Json(await cleanup.ExecuteActionAsync(kind, body));
        });

        app.MapPost("/api/cleanup/action-batch", async (JsonElement body, UniversalCleanupService cleanup) =>
        {
            var items = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("items", out var it) ? it : default;
            return Results.Json(await cleanup.ExecuteBatchActionsAsync(items));
        });

        app.MapGet("/api/cleanup/deep-bloat", async (HttpRequest req, UniversalCleanupService cleanup) =>
        {
            bool refresh = req.Query["refresh"] == "1";
            int minMb = int.TryParse(req.Query["minArchiveMb"], out int mm) ? mm : 500;
            bool includeTop = req.Query["includeTopFolders"] == "1";
            return Results.Json(await cleanup.ScanDeepSystemStorageBloatAsync(refresh, minMb, includeTop));
        });

        app.MapGet("/api/cleanup/drive-top-folders", async (HttpRequest req, UniversalCleanupService cleanup) =>
        {
            string drive = req.Query["drive"].FirstOrDefault() ?? "";
            bool refresh = req.Query["refresh"] == "1";
            return Results.Json(await cleanup.InspectDriveTopFoldersAsync(drive, refresh));
        });

        app.MapPost("/api/cleanup/deep-bloat/clean", async (JsonElement body, UniversalCleanupService cleanup) =>
        {
            List<string>? targetIds = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("targetIds", out var tEl) && tEl.ValueKind == JsonValueKind.Array
                ? tEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : null;
            string? mode = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("mode", out var mEl) && mEl.ValueKind == JsonValueKind.String
                ? mEl.GetString()
                : null;
            List<string>? archivePaths = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("archivePaths", out var aEl) && aEl.ValueKind == JsonValueKind.Array
                ? aEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : null;
            bool? hibEnable = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("hibernateEnable", out var hEl) && (hEl.ValueKind == JsonValueKind.True || hEl.ValueKind == JsonValueKind.False)
                ? hEl.GetBoolean()
                : null;
            return Results.Json(await cleanup.ExecuteDeepStorageCleanAsync(targetIds, mode, archivePaths, hibEnable));
        });

        app.MapGet("/api/cleanup/installed-apps", async (HttpRequest req, UniversalCleanupService cleanup) =>
        {
            bool refresh = req.Query["refresh"] == "1";
            int unusedDays = int.TryParse(req.Query["unusedDays"], out int ud) ? ud : 90;
            bool includeGames = req.Query["includeGames"] == "1";
            return Results.Json(await cleanup.ScanInstalledAppsAsync(refresh, unusedDays, includeGames));
        });

        app.MapPost("/api/cleanup/installed-apps/uninstall", async (
            JsonElement body,
            UniversalCleanupService cleanup,
            SystemCrashAndSelfDoctorService doctor,
            SelfTroubleshootingWorkbenchService wb) =>
        {
            List<string>? appIds = body.ValueKind == JsonValueKind.Object
                && body.TryGetProperty("appIds", out var arr)
                && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
                : null;
            bool preferSilent = !(body.ValueKind == JsonValueKind.Object
                && body.TryGetProperty("preferSilent", out var ps)
                && ps.ValueKind == JsonValueKind.False);
            var res = await cleanup.UninstallInstalledAppsAsync(appIds, preferSilent);
            doctor.InvalidateCache();
            wb.InvalidateHomeCommandDeckCache();
            return Results.Json(res);
        });

        app.MapPost("/api/cleanup/installed-apps/ignore", (
            JsonElement body,
            UniversalCleanupService cleanup,
            SystemCrashAndSelfDoctorService doctor,
            SelfTroubleshootingWorkbenchService wb) =>
        {
            string appId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("appId", out var idEl)
                ? (idEl.GetString() ?? "")
                : "";
            bool ignored = !(body.ValueKind == JsonValueKind.Object
                && body.TryGetProperty("ignored", out var igEl)
                && igEl.ValueKind == JsonValueKind.False);
            var res = cleanup.SetInstalledAppIgnore(appId, ignored);
            doctor.InvalidateCache();
            wb.InvalidateHomeCommandDeckCache();
            return Results.Json(res);
        });

        app.MapPost("/api/metacritic/refresh", async (JsonElement body, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            string domain = body.GetProperty("domain").GetString() ?? "game";
            string id = body.GetProperty("id").GetString() ?? "";
            string title = body.GetProperty("title").GetString() ?? "";
            string? imdbId = body.TryGetProperty("imdbId", out var im) ? im.GetString() : null;
            return Results.Json(await tasteSpace.RefreshItemMetacriticAsync(domain, id, title, imdbId));
        });

        // 4. Cloud Discovery (Unowned Films + 4K Trailers + Remux Magnets + Hi-Res Music) — Disk-Cached with ?refresh=1 bypass
        app.MapPost("/api/discover/film-poster", async (DiscoverFilmPoster film, CancellationToken ct) =>
            Results.Json(new { posterUrl = await TasteDiscoveryAndSpaceService.DiscoverFilmPosterAsync(film, ct) }));

        app.MapGet("/api/discover/films", async (HttpRequest req, HttpResponse res, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "";
            string genre = req.Query["genre"].FirstOrDefault() ?? "all";
            int minRating = int.TryParse(req.Query["minRating"], out int mr) ? mr : 0;
            string quality = req.Query["quality"].FirstOrDefault() ?? "all";
            string sort = req.Query["sort"].FirstOrDefault() ?? "imdb";
            string orderBy = req.Query["order"].FirstOrDefault() ?? "desc";
            int minYear = int.TryParse(req.Query["minYear"], out int my0) ? my0 : 0;
            int maxYear = int.TryParse(req.Query["maxYear"], out int my1) ? my1 : 0;
            int page = int.TryParse(req.Query["page"], out int pg) ? Math.Max(1, pg) : 1;
            int limit = int.TryParse(req.Query["limit"], out int lm) ? Math.Clamp(lm, 12, 50) : 48;
            bool refresh = req.Query["refresh"] == "1";

            string key = $"films7|{q.Trim().ToLowerInvariant()}|{genre}|{minRating}|{quality}|{sort}|{orderBy}|{minYear}|{maxYear}|{page}|{limit}";
            string? cached = DiscoverResponseCache.GetFreshJson(key, TimeSpan.FromHours(6), refresh);
            if (cached != null)
            {
                res.Headers["X-UCC-Cache"] = "HIT";
                return Results.Content(cached, "application/json");
            }
            res.Headers["X-UCC-Cache"] = "MISS";
            var fresh = await tasteSpace.DiscoverUnownedFilmsAsync(q, genre, minRating, quality, sort, page, limit, orderBy, minYear, maxYear);
            return Results.Content(DiscoverResponseCache.StoreAndSerialize(key, fresh), "application/json");
        });

        app.MapGet("/api/discover/remux", async (HttpRequest req, HttpResponse res, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "";
            bool refresh = req.Query["refresh"] == "1";
            string key = $"remux|{q.Trim().ToLowerInvariant()}";
            string? cached = DiscoverResponseCache.GetFreshJson(key, TimeSpan.FromHours(1), refresh);
            if (cached != null)
            {
                res.Headers["X-UCC-Cache"] = "HIT";
                return Results.Content(cached, "application/json");
            }
            res.Headers["X-UCC-Cache"] = "MISS";
            var fresh = await tasteSpace.SearchHighBitrateRemuxMagnetsAsync(q);
            return Results.Content(DiscoverResponseCache.StoreAndSerialize(key, fresh), "application/json");
        });

        app.MapGet("/api/discover/music", (TasteDiscoveryAndSpaceService tasteSpace) =>
            Results.Json(tasteSpace.GetMusicDiscoveryRecommendations()));

        app.MapGet("/api/discover/music/search", async (HttpRequest req, HttpResponse res, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "";
            int limit = int.TryParse(req.Query["limit"], out int lm) ? Math.Clamp(lm, 6, 72) : 48;
            int offset = int.TryParse(req.Query["offset"], out int of) ? Math.Max(0, of) : 0;
            string sort = req.Query["sort"].FirstOrDefault() ?? "popularity";
            string orderBy = req.Query["order"].FirstOrDefault() ?? "desc";
            bool refresh = req.Query["refresh"] == "1";
            string key = $"music4|{q.Trim().ToLowerInvariant()}|{sort}|{orderBy}|{limit}|{offset}";
            string? cached = DiscoverResponseCache.GetFreshJson(key, TimeSpan.FromHours(6), refresh);
            if (cached != null)
            {
                res.Headers["X-UCC-Cache"] = "HIT";
                return Results.Content(cached, "application/json");
            }
            res.Headers["X-UCC-Cache"] = "MISS";
            var fresh = await tasteSpace.SearchMusicDiscoveryAsync(q, limit, offset, sort, orderBy);
            return Results.Content(DiscoverResponseCache.StoreAndSerialize(key, fresh), "application/json");
        });

        app.MapGet("/api/discover/music/tracks", async (HttpRequest req, HttpResponse res, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            string albumId = req.Query["albumId"].FirstOrDefault() ?? "";
            string source = req.Query["source"].FirstOrDefault() ?? "Deezer";
            bool refresh = req.Query["refresh"] == "1";
            string key = $"mtracks|{source}|{albumId}";
            string? cached = DiscoverResponseCache.GetFreshJson(key, TimeSpan.FromHours(24), refresh);
            if (cached != null)
            {
                res.Headers["X-UCC-Cache"] = "HIT";
                return Results.Content(cached, "application/json");
            }
            res.Headers["X-UCC-Cache"] = "MISS";
            var fresh = await tasteSpace.GetMusicAlbumTracksAsync(albumId, source);
            return Results.Content(DiscoverResponseCache.StoreAndSerialize(key, fresh), "application/json");
        });

        app.MapGet("/api/discover/tvseries", async (HttpRequest req, HttpResponse res, TvSeriesService tvSvc) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "";
            string genre = req.Query["genre"].FirstOrDefault() ?? "all";
            double minRating = double.TryParse(req.Query["minRating"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double mr) ? mr : 0.0;
            string status = req.Query["status"].FirstOrDefault() ?? "all";
            string sort = req.Query["sort"].FirstOrDefault() ?? "rating";
            string orderBy = req.Query["order"].FirstOrDefault() ?? "desc";
            int minYear = int.TryParse(req.Query["minYear"], out int my0) ? my0 : 0;
            int maxYear = int.TryParse(req.Query["maxYear"], out int my1) ? my1 : 0;
            string language = req.Query["language"].FirstOrDefault() ?? "";
            string network = req.Query["network"].FirstOrDefault() ?? "";
            int page = int.TryParse(req.Query["page"], out int pg) ? Math.Max(1, pg) : 1;
            int limit = int.TryParse(req.Query["limit"], out int lm) ? Math.Clamp(lm, 12, 72) : 60;
            bool refresh = req.Query["refresh"] == "1";

            string key = $"tv4|{q.Trim().ToLowerInvariant()}|{genre}|{minRating}|{status}|{sort}|{orderBy}|{minYear}|{maxYear}|{language}|{network}|{page}|{limit}";
            string? cached = DiscoverResponseCache.GetFreshJson(key, TimeSpan.FromHours(6), refresh);
            if (cached != null)
            {
                res.Headers["X-UCC-Cache"] = "HIT";
                return Results.Content(cached, "application/json");
            }
            res.Headers["X-UCC-Cache"] = "MISS";
            var fresh = await tvSvc.DiscoverTvShowsAsync(q, genre, minRating, status, page, limit, sort, orderBy, minYear, maxYear, language, network);
            return Results.Content(DiscoverResponseCache.StoreAndSerialize(key, fresh), "application/json");
        });

        app.MapGet("/api/discover/cache-stats", () => Results.Json(new { ok = true, stats = DiscoverResponseCache.GetStats() }));
        app.MapPost("/api/discover/cache-clear", () => { DiscoverResponseCache.ClearAll(); return Results.Json(new { ok = true, message = "Cleared Discover cache." }); });

        // 5. Editable Entertainment Occasions, Pros/Cons Encyclopedia & Natural-Language Omnibox
        app.MapGet("/api/occasions", (OccasionsAndEncyclopediaService occasionsEnc) =>
            Results.Json(occasionsEnc.GetOccasions()));

        app.MapPost("/api/occasions/save", (List<OccasionPreset> list, OccasionsAndEncyclopediaService occasionsEnc) =>
            Results.Json(occasionsEnc.SaveOccasions(list)));

        app.MapPost("/api/occasions/reset", (OccasionsAndEncyclopediaService occasionsEnc) =>
            Results.Json(occasionsEnc.ResetDefaultOccasions()));

        app.MapPost("/api/occasions/reset-one", (JsonElement body, OccasionsAndEncyclopediaService occasionsEnc) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            return Results.Json(occasionsEnc.ResetSingleDefaultOccasion(id));
        });

        app.MapPost("/api/occasions/unhide-all", (OccasionsAndEncyclopediaService occasionsEnc) =>
            Results.Json(occasionsEnc.UnhideAllOccasions()));

        app.MapPost("/api/occasions/run-step", async (JsonElement body, OccasionsAndEncyclopediaService occasionsEnc) =>
        {
            string id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "";
            string stepId = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("stepId", out var s) ? (s.GetString() ?? "") : "";
            return Results.Json(await occasionsEnc.ExecuteSingleOccasionStepAsync(id, stepId));
        });

        app.MapPost("/api/occasions/run", async (JsonElement body, OccasionsAndEncyclopediaService occasionsEnc) =>
        {
            string id = body.GetProperty("id").GetString() ?? "";
            return Results.Json(await occasionsEnc.ExecuteOccasionAsync(id));
        });

        app.MapGet("/api/encyclopedia", (OccasionsAndEncyclopediaService occasionsEnc) =>
            Results.Json(occasionsEnc.GetSettingsEncyclopedia()));

        app.MapPost("/api/omnibox/ask", async (JsonElement body, OccasionsAndEncyclopediaService occasionsEnc) =>
        {
            string prompt = body.GetProperty("prompt").GetString() ?? "";
            return Results.Json(await occasionsEnc.AskOmniboxAsync(prompt));
        });
    }
}
