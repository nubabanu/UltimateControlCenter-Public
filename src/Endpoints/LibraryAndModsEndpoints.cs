using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using UltimateControlCenter.Services;

namespace UltimateControlCenter.Endpoints;

public sealed record LibraryPlayRequest(string Kind, string Id, string? EpisodeCode = null,
    string? SubLang = null, string? AudioLang = null, string? SecondarySubLang = null, string? ExperienceKey = null, string? Stamp = null, bool MeasureWithMpv=false);

public static class LibraryAndModsEndpoints
{
    internal static bool OptionalIndex(JsonElement body,string name,out int? result, bool signed=false)
    {
        result=null;
        if(!body.TryGetProperty(name,out var prop) || prop.ValueKind==JsonValueKind.Null)return true;
        if(prop.ValueKind!=JsonValueKind.Number || !prop.TryGetInt32(out int value) || (!signed && value<0))return false;
        result=value;
        return true;
    }

    public static void MapLibraryAndModsEndpoints(this IEndpointRouteBuilder app)
    {
        // Play resolves the current catalog entry by ID. An install, a persistent
        // tuning recipe or an arbitrary path is never implicit in this action.
        app.MapPost("/api/library/play", async (LibraryPlayRequest req, GamesCoopAndOverlaysService games,
            CinemaAndSystemService cinema, TvSeriesService series) =>
        {
            bool Changed(string path) => req.ExperienceKey!=null &&
                (string.IsNullOrWhiteSpace(req.Stamp) || CinemaAndSystemService.AvKey(req.Kind,path)!=req.ExperienceKey ||
                 (req.Kind=="film"?CinemaAndSystemService.VideoStamp(path):CinemaAndSystemService.ContentStamp(path))!=req.Stamp);
            if (string.IsNullOrWhiteSpace(req.Id))
                return Results.Json(new { ok = false, message = "Choose a library entry." });
            if (req.Kind == "game")
            {
                var game = games.GetAllGames().FirstOrDefault(g => g["id"]?.ToString() == req.Id);
                if (game == null || game["isInstalled"]?.GetValue<bool>() != true)
                    return Results.Json(new { ok = false, message = "No installed match. Refresh Games or choose Install." });
                if(Changed(game["exe"]?.ToString()??""))return Results.Json(new {ok=false,message="Game changed. Refresh first."});
                return Results.Json(await games.ExecuteGameActionAsync("launch", JsonSerializer.SerializeToElement(game)));
            }
            if (req.Kind == "film")
            {
                var film = cinema.GetFilms().FirstOrDefault(f => f.Id == req.Id);
                if (film == null)
                    return Results.Json(new { ok = false, message = "Refresh Movies and choose a local film." });
                if(Changed(film.FilePath))return Results.Json(new {ok=false,message="Film changed. Refresh first."});
                return Results.Json(await cinema.PlayFilmAsync(film.FilePath, player:req.MeasureWithMpv?"mpv":"SmartCinema",audioLangOverride: req.AudioLang,
                    subLangOverride: req.SubLang, secondarySubOverride: req.SecondarySubLang));
            }
            if (req.Kind=="tv" && req.ExperienceKey!=null)
                return Results.Json(await series.PlayLocalKeyAsync(req.ExperienceKey,req.Stamp??"",req.AudioLang,req.SubLang,req.MeasureWithMpv));
            if (req.Kind == "tv")
                return Results.Json(await series.PlaySelectionAsync(req.Id, req.EpisodeCode, req.AudioLang, req.SubLang));
            return Results.Json(new { ok = false, message = "Unknown library." });
        });

        app.ServiceProvider.GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping.Register(
            ()=>CinemaAndSystemService.CloseLocalMusicAsync().GetAwaiter().GetResult());
        app.MapPost("/api/experience/music-transport", async (MusicCommand cmd) =>
            Results.Json(await CinemaAndSystemService.MusicControlAsync(cmd)));
        app.MapPost("/api/experience/music-rules", async (JsonElement body, CinemaAndSystemService cinema, CollectionsAndMusicDlService music, MusicAndQobuzService ost) =>
        {
            string? path = body.TryGetProperty("file", out var file) && file.ValueKind == JsonValueKind.String ? file.GetString() : null;
            if (string.IsNullOrWhiteSpace(path) && body.TryGetProperty("albumId",out var a) && a.ValueKind == JsonValueKind.String &&
                body.TryGetProperty("trackIndex",out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out int idx))
                path = ost.ResolveValidatedTrackStream(a.GetString()??"",idx).FilePath;
            if(string.IsNullOrWhiteSpace(path) && body.TryGetProperty("trackId",out var id) && id.ValueKind==JsonValueKind.String)
                path=music.ResolveLocalTrackStream(id.GetString()??"").FilePath;
            var (safe, _) = music.ResolveSafeAudioFileStream(path);
            if (safe == null) return Results.Json(new {ok=false,message="No playable local audio source."});
            if(body.TryGetProperty("expectedKey",out var k) && k.ValueKind==JsonValueKind.String &&
                k.GetString() is {Length:>0} key && key!=CinemaAndSystemService.AvKey("music",safe))
                return Results.Json(new {ok=false,message="Track identity changed. Refresh the album."});
            return Results.Json(await cinema.MusicIntentAsync(safe));
        });
        app.MapPost("/api/experience/memory-sample", async (MemorySpotCheck.Request req, HttpContext context, CancellationToken ct) =>
        {
            var address=context.Connection.RemoteIpAddress;
            if(address==null || !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Json(await MemorySpotCheck.StartAsync(req,ct),UccJson.Web);
        });
        app.MapGet("/api/experience/live-resources", async (GameMetricsOverlayService metrics, CancellationToken ct) =>
            Results.Json(await CinemaAndSystemService.LiveResourcesAsync(metrics, ct)));
        app.MapPost("/api/experience", async (ExperienceRequest req, CinemaAndSystemService cinemaSys,
            GamesCoopAndOverlaysService games, HardwareAndTvService hw, TvSeriesService series,
            CollectionsAndMusicDlService music, MusicAndQobuzService ost, GameMetricsOverlayService metrics,
            InputTuningService input, UniversalGameUpdaterService updates, DlcAndIntegrityService dlc, PerformanceDriversService perf, CancellationToken ct) =>
        {
            try { return Results.Json(await cinemaSys.ExperienceAsync(req,games,hw,series,music,ost,metrics,input,updates,dlc,ct,perf)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { return Results.Json(new { ok=false, message="Inspection stopped", reason=ex.GetType().Name }); }
        });

        app.MapPost("/api/av/desk", async (AvRequest request, CinemaAndSystemService cinemaSys,
            GamesCoopAndOverlaysService games, GameOptimizationEngineService tuning, GameMetricsOverlayService metrics, CancellationToken ct) =>
        {
            try { return Results.Json(await cinemaSys.AvDeskAsync(request, games, tuning, metrics, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { return Results.Json(new { ok=false, message="AV check failed", reason=ex.GetType().Name }); }
        });

        // 1. Enriched Games Library (Metacritic, Steam %, Genres, Size, Ludusavi Safety & Match %)
        app.MapGet("/api/games", (HttpRequest req, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            bool refresh = req.Query["refresh"] == "1";
            return Results.Bytes(tasteSpace.GetEnrichedGamesUtf8(refresh), "application/json");
        });

        app.MapGet("/api/games/art", (HttpRequest req, HttpResponse res, HydraAndSteamService hydraSteam, PlayniteParityService playniteParity) =>
        {
            string? gameId = req.Query["id"];
            string? pnId = req.Query["playniteId"];
            string? stId = req.Query["steamAppId"];
            string? storeGameId = req.Query["storeGameId"];
            string kind = req.Query["kind"].FirstOrDefault() ?? "cover";
            string title = req.Query["title"].FirstOrDefault() ?? "PC Game";
            string source = req.Query["source"].FirstOrDefault() ?? "ULTIMATE LIBRARY";
            bool svgOnly = req.Query["svgOnly"] == "1";

            if (!svgOnly)
            {
                var (customLocal, customRedirect, customMime) = playniteParity.TryResolveCustomArt(gameId, pnId, stId, kind);
                if (!string.IsNullOrEmpty(customLocal) && File.Exists(customLocal))
                {
                    res.Headers.CacheControl = "no-cache";
                    return Results.File(customLocal, customMime);
                }
                if (!string.IsNullOrEmpty(customRedirect))
                    return Results.Redirect(customRedirect);

                var (localPath, redirectUrl, mime) = hydraSteam.ResolveGameArt(pnId, stId, kind, storeGameId, title);
                if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
                {
                    res.Headers.CacheControl = "public, max-age=3600";
                    return Results.File(localPath, mime);
                }
                if (!string.IsNullOrEmpty(redirectUrl))
                    return Results.Redirect(redirectUrl);
            }

            string safe = WebUtility.HtmlEncode(title.Length > 30 ? title[..28] + "…" : title);
            string safeSrc = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(source) ? "ULTIMATE LIBRARY" : source.ToUpperInvariant());
            int hue = Math.Abs(title.GetHashCode()) % 360;
            string svg = $@"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 400 600'>
  <defs><linearGradient id='gg' x1='0' y1='0' x2='1' y2='1'>
    <stop offset='0%' stop-color='hsl({hue},58%,21%)'/><stop offset='60%' stop-color='#0b111e'/><stop offset='100%' stop-color='#05070c'/>
  </linearGradient></defs>
  <rect width='400' height='600' fill='url(#gg)'/>
  <rect x='16' y='16' width='368' height='568' rx='14' fill='none' stroke='rgba(0,229,255,0.28)' stroke-width='2'/>
  <circle cx='200' cy='230' r='52' fill='rgba(0,229,255,0.08)' stroke='rgba(0,229,255,0.45)' stroke-width='2'/>
  <polygon points='188,208 188,252 224,230' fill='#00e5ff'/>
  <text x='200' y='425' text-anchor='middle' fill='#f3f8ff' font-family='Segoe UI,sans-serif' font-size='21' font-weight='700'>{safe}</text>
  <text x='200' y='462' text-anchor='middle' fill='#67efff' font-family='Segoe UI,sans-serif' font-size='13' letter-spacing='2'>{safeSrc}</text>
</svg>";
            return Results.Content(svg, "image/svg+xml");
        });

        app.MapPost("/api/games/action", async (JsonElement body, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string act = body.GetProperty("action").GetString() ?? "";
            return Results.Json(await gamesCoop.ExecuteGameActionAsync(act, body));
        });

        app.MapPost("/api/games/specialk/options", (JsonElement body, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string gameDir = body.TryGetProperty("gameDir", out var gd) ? (gd.GetString() ?? "")
                : (body.TryGetProperty("dir", out var d) ? (d.GetString() ?? "") : "");
            bool enableLatentSync = body.TryGetProperty("enableLatentSync", out var ls) && ls.ValueKind == JsonValueKind.True;
            double delayBiasPct = body.TryGetProperty("delayBiasPct", out var db) && db.TryGetDouble(out double dv) ? dv : 50.0;
            bool addGlobalWhitelist = body.TryGetProperty("addGlobalWhitelist", out var gw) && gw.ValueKind == JsonValueKind.True;
            return Results.Json(gamesCoop.ConfigureSpecialKGameOptions(gameDir, enableLatentSync, delayBiasPct, addGlobalWhitelist));
        });

        app.MapGet("/api/coop/status", async (GamesCoopAndOverlaysService gamesCoop) =>
            Results.Json(await gamesCoop.GetCoopAndControllerStatusAsync()));

        app.MapPost("/api/coop/preset", async (JsonElement body, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string preset = body.GetProperty("preset").GetString() ?? "";
            return Results.Json(await gamesCoop.TriggerCoopDateNightPresetAsync(preset));
        });

        app.MapPost("/api/coop/session", async (JsonElement body, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string display = body.TryGetProperty("displayMode", out var d) ? (d.GetString() ?? "Desk32") : "Desk32";
            string audio = body.TryGetProperty("audioMode", out var a) ? (a.GetString() ?? "DualHeadphonesSplit") : "DualHeadphonesSplit";
            string action = body.TryGetProperty("launchAction", out var l) ? (l.GetString() ?? "applyOnly") : "applyOnly";
            string? gameId = body.TryGetProperty("gameId", out var g) ? g.GetString() : null;
            string? modId = body.TryGetProperty("modId", out var m) ? m.GetString() : null;
            return Results.Json(await gamesCoop.RunCustomCoopSessionAsync(display, audio, action, gameId, modId));
        });

        app.MapPost("/api/coop/mod-toggle", (JsonElement body, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string modId = body.TryGetProperty("modId", out var m) ? (m.GetString() ?? "") : "";
            bool enabled = body.TryGetProperty("enabled", out var e) && e.GetBoolean();
            return Results.Json(gamesCoop.ToggleSingleInstanceCoopMod(modId, enabled));
        });

        app.MapGet("/api/coop/nucleus/handlers", async (HttpRequest req, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string? q = req.Query["query"].FirstOrDefault() ?? req.Query["q"].FirstOrDefault();
            return Results.Json(await gamesCoop.GetNucleusSplitScreenHubCatalogAsync(q));
        });

        app.MapPost("/api/coop/nucleus/install-handler", async (JsonElement body, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string handlerId = body.TryGetProperty("handlerId", out var hid) ? (hid.GetString() ?? "")
                : (body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "");
            string? gameExePath = body.TryGetProperty("gameExePath", out var gep) ? gep.GetString()
                : (body.TryGetProperty("exePath", out var ep) ? ep.GetString() : null);
            return Results.Json(await gamesCoop.InstallNucleusHandlerFromHubAsync(handlerId, gameExePath));
        });

        app.MapGet("/api/overlays", (GamesCoopAndOverlaysService gamesCoop) =>
            Results.Json(gamesCoop.GetUnifiedOverlaysState()));

        app.MapPost("/api/overlays/update", (JsonElement body, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string target = body.GetProperty("target").GetString() ?? "";
            return Results.Json(gamesCoop.UpdateOverlaySetting(target, body));
        });

        app.MapPost("/api/tools/launch", async (JsonElement body, GamesCoopAndOverlaysService gamesCoop) =>
        {
            string tool = body.GetProperty("tool").GetString() ?? "";
            return Results.Json(await gamesCoop.LaunchToolOrUpdaterAsync(tool));
        });

        // 2. All Game Launchers, Steam Downloads, Hydra Neo 225k Cloud Catalogue & Vortex Mod Manager
        app.MapGet("/api/launchers/all", (GameLaunchersService launchers) =>
            Results.Json(launchers.GetAllLaunchersState()));

        app.MapPost("/api/launchers/launch", (JsonElement body, GameLaunchersService launchers) =>
        {
            string id = body.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "") : "";
            string mode = body.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "default") : "default";
            return Results.Json(launchers.LaunchOrOpen(id, mode));
        });

        app.MapGet("/api/steam/status", (HydraAndSteamService hydraSteam) =>
            Results.Json(hydraSteam.GetSteamStatusAndDownloads()));

        app.MapGet("/api/hydra/search", async (HttpRequest req, HttpResponse res, HydraAndSteamService hydraSteam) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "";
            int take = int.TryParse(req.Query["take"], out int t) ? Math.Clamp(t, 6, 72) : 48;
            int skip = int.TryParse(req.Query["skip"], out int s) ? Math.Max(0, s) : 0;
            bool refresh = req.Query["refresh"] == "1";
            static string[] SplitCsv(string? raw) =>
                string.IsNullOrWhiteSpace(raw) ? Array.Empty<string>() : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var genres = SplitCsv(req.Query["genres"].FirstOrDefault());
            var tags = SplitCsv(req.Query["tags"].FirstOrDefault());
            var devs = SplitCsv(req.Query["developers"].FirstOrDefault());
            var pubs = SplitCsv(req.Query["publishers"].FirstOrDefault());
            var deck = SplitCsv(req.Query["deck"].FirstOrDefault());
            var proton = SplitCsv(req.Query["proton"].FirstOrDefault());
            string sortBy = req.Query["sortBy"].FirstOrDefault() ?? "popularity";
            string sortOrder = req.Query["sortOrder"].FirstOrDefault() ?? "desc";

            string facetSig = $"{string.Join(',', genres)}|{string.Join(',', tags)}|{string.Join(',', devs)}|{string.Join(',', pubs)}|{string.Join(',', deck)}|{string.Join(',', proton)}|{sortBy}|{sortOrder}";
            string key = $"hydra4|{q.Trim().ToLowerInvariant()}|{take}|{skip}|{facetSig}";
            string? cached = DiscoverResponseCache.GetFreshJson(key, TimeSpan.FromHours(6), refresh);
            if (cached != null)
            {
                res.Headers["X-UCC-Cache"] = "HIT";
                return Results.Content(cached, "application/json");
            }
            res.Headers["X-UCC-Cache"] = "MISS";
            var fresh = await hydraSteam.SearchHydraCatalogueAsync(q, take, skip, genres, tags, devs, pubs, deck, sortBy, sortOrder, proton);
            return Results.Content(DiscoverResponseCache.StoreAndSerialize(key, fresh), "application/json");
        });

        app.MapGet("/api/hydra/sources", async (HttpRequest req, HttpResponse res, HydraAndSteamService hydraSteam) =>
        {
            string shop = req.Query["shop"].FirstOrDefault() ?? "steam";
            string objectId = req.Query["objectId"].FirstOrDefault() ?? "";
            string? title = req.Query["title"].FirstOrDefault();
            bool refresh = req.Query["refresh"] == "1";
            string key = $"hsources|{shop}|{objectId}|{(title ?? "").Trim().ToLowerInvariant()}";
            string? cached = DiscoverResponseCache.GetFreshJson(key, TimeSpan.FromMinutes(20), refresh);
            if (cached != null)
            {
                res.Headers["X-UCC-Cache"] = "HIT";
                return Results.Content(cached, "application/json");
            }
            res.Headers["X-UCC-Cache"] = "MISS";
            var fresh = await hydraSteam.GetHydraGameDownloadSourcesAsync(shop, objectId, title);
            return Results.Content(DiscoverResponseCache.StoreAndSerialize(key, fresh), "application/json");
        });

        app.MapGet("/api/hydra/archives", (HydraAndSteamService hydraSteam) =>
            Results.Json(hydraSteam.GetPendingGameArchives()));

        app.MapPost("/api/hydra/action", async (JsonElement body, HydraAndSteamService hydraSteam) =>
        {
            string act = body.GetProperty("action").GetString() ?? "";
            return Results.Json(await hydraSteam.ExecuteHydraOrSteamActionAsync(act, body));
        });

        app.MapGet("/api/vortex/overview", (VortexAndModsService vortexMods) =>
            Results.Json(vortexMods.GetVortexOverview()));

        app.MapGet("/api/vortex/mp-check", (HttpRequest req, VortexAndModsService vortexMods) =>
        {
            string? gameId = req.Query["gameId"].FirstOrDefault();
            return Results.Json(vortexMods.CheckModMultiplayerCompatibility(gameId));
        });

        app.MapPost("/api/vortex/action", (JsonElement body, VortexAndModsService vortexMods) =>
        {
            string act = body.GetProperty("action").GetString() ?? "";
            return Results.Json(vortexMods.ExecuteVortexAction(act, body));
        });

        // 3. Enriched Film Theater (IMDb ★ + Metacritic MC, Directors, Cast, Plot, Match %, Posters)
        app.MapGet("/api/cinema/films", (HttpRequest req, TasteDiscoveryAndSpaceService tasteSpace) =>
        {
            bool refreshSsd = req.Query["refresh"] == "1";
            bool deepHdd = req.Query["deepHdd"] == "1";
            return Results.Json(tasteSpace.GetEnrichedFilms(refreshSsd, deepHdd));
        });

        app.MapGet("/api/cinema/poster/{id}", async (string id, HttpResponse res, CinemaAndSystemService cinemaSys) =>
        {
            var (filePath, svgContent, mime) = await cinemaSys.ResolveFilmPosterAsync(id);
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            {
                res.Headers.CacheControl = "public, max-age=86400";
                return Results.File(filePath, mime);
            }
            res.Headers.CacheControl = "public, max-age=300";
            return Results.Content(svgContent ?? "", "image/svg+xml");
        });

        app.MapPost("/api/cinema/user-state", (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string id = body.GetProperty("id").GetString() ?? "";
            string flag = body.TryGetProperty("flag", out var fl) ? (fl.GetString() ?? "watchlist") : "watchlist";
            return Results.Json(cinemaSys.ToggleFilmUserFlag(id, flag));
        });

        app.MapPost("/api/cinema/play", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string path = (body.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null)
                       ?? (body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null)
                       ?? "";
            string prof = body.TryGetProperty("profile", out var p) ? (p.GetString() ?? "Auto") : "Auto";
            string player = body.TryGetProperty("player", out var pl) ? (pl.GetString() ?? "SmartCinema") : "SmartCinema";
            string? resumeAt = body.TryGetProperty("resumeAt", out var ra) && ra.ValueKind == JsonValueKind.String ? ra.GetString() : null;
            bool startFromZero = body.TryGetProperty("startFromZero", out var sfz) && sfz.ValueKind == JsonValueKind.True;
            string? audioLang = body.TryGetProperty("audioLang", out var al) && al.ValueKind == JsonValueKind.String ? al.GetString() : null;
            string? subLang = body.TryGetProperty("subLang", out var sl) && sl.ValueKind == JsonValueKind.String ? sl.GetString() : null;
            string? dualSubLang = body.TryGetProperty("secondarySubLang", out var dsl) && dsl.ValueKind == JsonValueKind.String ? dsl.GetString() : null;
            int subDelayMs = body.TryGetProperty("subDelayMs", out var sdm) && sdm.ValueKind == JsonValueKind.Number ? sdm.GetInt32() : 0;
            int audioDelayMs = body.TryGetProperty("audioDelayMs", out var adm) && adm.ValueKind == JsonValueKind.Number ? adm.GetInt32() : 0;
            return Results.Json(await cinemaSys.PlayFilmAsync(path, prof, player, resumeAt, startFromZero, audioLang, subLang, true, dualSubLang, subDelayMs, audioDelayMs,
                confirmWindowsMix: body.TryGetProperty("confirmWindowsMix",out var confirmation) && confirmation.ValueKind==JsonValueKind.True,
                selectedDubPath:body.TryGetProperty("dubPath",out var chosenDub) ? chosenDub.GetString() : null));
        });

        app.MapPost("/api/cinema/open-folder", (JsonElement body, ProcessRunner runner) =>
        {
            string path = (body.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null)
                       ?? (body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null)
                       ?? "";
            string dir = Directory.Exists(path) ? path : (Path.GetDirectoryName(path) ?? "");
            if (Directory.Exists(dir)) runner.LaunchDetached("explorer.exe", $"\"{dir}\"");
            return Results.Json(new { ok = true, message = $"Opened {dir}" });
        });

        app.MapPost("/api/cinema/inspect", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string path = (body.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null)
                       ?? (body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null)
                       ?? "";
            return Results.Json(await cinemaSys.InspectFilmWithFfprobeAsync(path));
        });

        app.MapPost("/api/cinema/subpatch", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string path = (body.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : null)
                       ?? (body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null)
                       ?? "";
            string? lang = body.TryGetProperty("lang", out var l) ? l.GetString() : null;
            string? imdbId = body.TryGetProperty("imdbId", out var im) ? im.GetString() : null;
            return Results.Json(await cinemaSys.AutoPatchFilmSubtitlesAsync(path, lang, imdbId, allowBrowserFallback: true));
        });

        app.MapGet("/api/cinema/dubs", (HttpRequest req, CinemaAndSystemService cinemaSys) =>
        {
            string path = req.Query["path"].FirstOrDefault() ?? req.Query["filePath"].FirstOrDefault() ?? "";
            return Results.Json(cinemaSys.GetFilmSubAndDubState(path));
        });

        app.MapPost("/api/cinema/restore-subtitle", (JsonElement body,CinemaAndSystemService cinemaSys) =>
            Results.Json(cinemaSys.RestoreSubtitle(body.GetProperty("path").GetString()??"",body.GetProperty("subPath").GetString()??"")));

        app.MapPost("/api/cinema/import-subtitle", async (HttpContext ctx, CinemaAndSystemService cinemaSys) =>
        {
            var maxBody = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (maxBody is { IsReadOnly: false }) maxBody.MaxRequestBodySize = 32L * 1024 * 1024;

            string? qPath = ctx.Request.Query["path"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(qPath))
            {
                string? qLang = ctx.Request.Query["lang"].FirstOrDefault();
                string? qFile = ctx.Request.Query["fileName"].FirstOrDefault();
                using var ms = new MemoryStream();
                await ctx.Request.Body.CopyToAsync(ms);
                int? selection=null;
                if(ctx.Request.Query.TryGetValue("entry",out var raw))
                {
                    if(!int.TryParse(raw,out int index) || index<0)return Results.BadRequest(new {ok=false,message="Invalid subtitle index."});
                    selection=index;
                }
                return Results.Json(await cinemaSys.ImportFilmSubtitleAsync(qPath,qLang,qFile,ms.ToArray(),
                    entryIndex:selection,replace:ctx.Request.Query["replace"]=="true"));
            }

            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var body = doc.RootElement;
            string path = (body.TryGetProperty("path", out var pEl) ? pEl.GetString() : null)
                       ?? (body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null)
                       ?? "";
            string? lang = body.TryGetProperty("lang", out var lEl) ? lEl.GetString() : null;
            string? fileName = body.TryGetProperty("fileName", out var fnEl) ? fnEl.GetString() : "subtitle.srt";
            string? sourcePath = body.TryGetProperty("sourcePath", out var spEl) ? spEl.GetString() : null;
            byte[]? rawBytes = null;
            if (body.TryGetProperty("base64Data", out var b64El) && b64El.ValueKind == JsonValueKind.String)
            {
                string b64 = b64El.GetString() ?? "";
                int comma = b64.IndexOf(',');
                if (comma >= 0) b64 = b64[(comma + 1)..];
                rawBytes = Convert.FromBase64String(b64);
            }
            else if (body.TryGetProperty("textContent", out var txtEl) && txtEl.ValueKind == JsonValueKind.String)
            {
                rawBytes = Encoding.UTF8.GetBytes(txtEl.GetString() ?? "");
            }
            if(!OptionalIndex(body,"entry",out var entry))return Results.BadRequest(new {ok=false,message="Invalid subtitle index."});
            return Results.Json(await cinemaSys.ImportFilmSubtitleAsync(path, lang, fileName, rawBytes, sourcePath,
                entry,body.TryGetProperty("replace",out var replaceEl)&&replaceEl.ValueKind==JsonValueKind.True));
        });

        app.MapPost("/api/cinema/import-dub-audio", async (HttpContext ctx, CinemaAndSystemService cinemaSys) =>
        {
            var maxBody = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (maxBody is { IsReadOnly: false }) maxBody.MaxRequestBodySize = null; // allow 1 GB+ lossless .dts/.ac3/.mka/.mp4 streams

            string? qPath = ctx.Request.Query["path"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(qPath))
            {
                string? qLang = ctx.Request.Query["lang"].FirstOrDefault();
                string? qFile = ctx.Request.Query["fileName"].FirstOrDefault();
                int? selected=null;
                if(ctx.Request.Query.TryGetValue("audioIndex",out var raw))
                {
                    if(!int.TryParse(raw,out int index) || index<0)return Results.BadRequest(new {ok=false,message="Invalid audio index."});
                    selected=index;
                }
                return Results.Json(await cinemaSys.ImportFilmDubAudioAsync(qPath,qLang,qFile,ctx.Request.Body,null,selected));
            }

            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var body = doc.RootElement;
            string path = (body.TryGetProperty("path", out var pEl) ? pEl.GetString() : null)
                       ?? (body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null)
                       ?? "";
            string? lang = body.TryGetProperty("lang", out var lEl) ? lEl.GetString() : null;
            string? sourcePath = body.TryGetProperty("sourcePath", out var spEl) ? spEl.GetString() : null;
            string? fileName = body.TryGetProperty("fileName", out var fnEl) ? fnEl.GetString() : Path.GetFileName(sourcePath ?? "");
            if(!OptionalIndex(body,"audioIndex",out var audioIndex))return Results.BadRequest(new {ok=false,message="Invalid audio index."});
            return Results.Json(await cinemaSys.ImportFilmDubAudioAsync(path,lang,fileName,null,sourcePath,audioIndex));
        });

        app.MapPost("/api/cinema/mux-dub-audio", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string path = (body.TryGetProperty("path", out var pEl) ? pEl.GetString() : null)
                       ?? (body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null)
                       ?? "";
            string? dubPath = body.TryGetProperty("dubPath", out var dpEl) ? dpEl.GetString() : null;
            string? lang = body.TryGetProperty("lang", out var lEl) ? lEl.GetString() : null;
            return Results.Json(await cinemaSys.MuxFilmDubAudioToMkvAsync(path, dubPath, lang, body.TryGetProperty("confirmed",out var yes) && yes.ValueKind==JsonValueKind.True));
        });

        app.MapPost("/api/cinema/remove-dub-audio", (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string path = (body.TryGetProperty("path", out var pEl) ? pEl.GetString() : null)
                       ?? (body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null)
                       ?? "";
            string dubPath = body.TryGetProperty("dubPath", out var dpEl) ? (dpEl.GetString() ?? "") : "";
            return Results.Json(cinemaSys.RemoveFilmDubAudio(path, dubPath));
        });

        app.MapGet("/api/cinema/search-dubbed", async (HttpRequest req, TvSeriesService tvSvc) =>
        {
            string title = req.Query["title"].FirstOrDefault() ?? "";
            string? year = req.Query["year"].FirstOrDefault();
            string? imdbId = req.Query["imdbId"].FirstOrDefault();
            string? lang = req.Query["lang"].FirstOrDefault();
            return Results.Json(await tvSvc.SearchDubbedFilmReleasesAsync(title, year, imdbId, lang));
        });

        app.MapPost("/api/cinema/film-magnet", async (JsonElement body, DownloadsTrackerService dl) =>
            Results.Json(await dl.RouteMagnetSmartAsync(
                body.TryGetProperty("magnet", out var m) ? (m.GetString() ?? "") : "",
                "films",
                body.TryGetProperty("label", out var l) ? l.GetString() : null)));

        app.MapPost("/api/cinema/subpatch-batch", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string? lang = body.TryGetProperty("lang", out var l) ? l.GetString() : null;
            int max = body.TryGetProperty("maxCount", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 15;
            var items = new List<(string FilePath, string? ImdbId)>();
            if (body.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in arr.EnumerateArray())
                {
                    string fp = it.TryGetProperty("filePath", out var fEl) ? (fEl.GetString() ?? "") : "";
                    string? im = it.TryGetProperty("imdbId", out var imEl) ? imEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(fp)) items.Add((fp, im));
                }
            }
            return Results.Json(await cinemaSys.BatchPatchMissingSubtitlesAsync(items, lang, max));
        });

        app.MapGet("/api/cinema/subtitles/audit", async (HttpRequest req, CinemaAndSystemService cinemaSys) =>
        {
            string domain = req.Query["domain"].FirstOrDefault() ?? "all";
            bool force = req.Query["force"] == "1";
            return Results.Json(await cinemaSys.AuditLibrarySubtitlesAsync(domain, force));
        });

        app.MapPost("/api/cinema/subtitles/heal", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string? srtPath = body.TryGetProperty("srtPath", out var sp) ? sp.GetString() : null;
            string? videoPath = body.TryGetProperty("videoPath", out var vp) ? vp.GetString()
                              : (body.TryGetProperty("path", out var p) ? p.GetString() : null);
            string? lang = body.TryGetProperty("lang", out var l) ? l.GetString() : null;
            bool healAll = body.TryGetProperty("healAll", out var ha) && ha.ValueKind == JsonValueKind.True;
            string domain = body.TryGetProperty("domain", out var d) ? (d.GetString() ?? "all") : "all";
            int maxHeal = body.TryGetProperty("maxHeal", out var mh) && mh.ValueKind == JsonValueKind.Number ? mh.GetInt32() : 150;
            return Results.Json(await cinemaSys.HealLibrarySubtitlesAsync(srtPath, videoPath, lang, healAll, domain, maxHeal));
        });

        app.MapPost("/api/cinema/review", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            bool? isWatched = body.TryGetProperty("isWatched", out var wEl) && wEl.ValueKind is JsonValueKind.True or JsonValueKind.False ? wEl.GetBoolean() : null;
            if (!CinemaAndSystemService.ReadFilmRating(body, "wifeScore", out int? wifeScore) ||
                !CinemaAndSystemService.ReadFilmRating(body, "husbandScore", out int? husbandScore))
                return Results.Json(new { ok = false, message = "Use whole ratings from 1 to 10 or clear the rating." });
            string? notes = body.TryGetProperty("notes", out var nEl) && nEl.ValueKind == JsonValueKind.String ? nEl.GetString() : null;
            string? watchStatus = body.TryGetProperty("watchStatus", out var wsEl) && wsEl.ValueKind == JsonValueKind.String ? wsEl.GetString() : null;
            string? resumeAt = body.TryGetProperty("resumeAt", out var raEl) && raEl.ValueKind == JsonValueKind.String ? raEl.GetString() : null;
            string? audioLang = body.TryGetProperty("preferredAudioLang", out var palEl) && palEl.ValueKind == JsonValueKind.String ? palEl.GetString() : null;
            string? subLang = body.TryGetProperty("preferredSubLang", out var pslEl) && pslEl.ValueKind == JsonValueKind.String ? pslEl.GetString() : null;
            string? dualSubLang = body.TryGetProperty("preferredDualSubLang", out var pdslEl) && pdslEl.ValueKind == JsonValueKind.String ? pdslEl.GetString()
                : (body.TryGetProperty("secondarySubLang", out var sslEl) && sslEl.ValueKind == JsonValueKind.String ? sslEl.GetString() : null);
            if (!await cinemaSys.PositionFitsFilmAsync(id, watchStatus, resumeAt))
                return Results.Json(new { ok = false, message = "Choose a position within the film in HH:MM:SS format. Check that the film and duration are available." });
            return Results.Json(cinemaSys.SaveFilmReview(id, isWatched, wifeScore, husbandScore, notes, watchStatus, resumeAt, audioLang, subLang, dualSubLang));
        });

        // 3b. TV Series Library, 3-State Episode Tracker & 1-Click Season Pack Downloader (TVMaze + Apibay + EZTV)
        app.MapGet("/api/tvseries/list", (HttpRequest req, TvSeriesService tvSvc) =>
            Results.Json(tvSvc.GetSeriesLibrary(req.Query["rescan"] == "1")));

        app.MapGet("/api/tvseries/search", async (HttpRequest req, TvSeriesService tvSvc) =>
            Results.Json(await tvSvc.SearchTvShowsAsync(req.Query["q"].FirstOrDefault() ?? "")));

        app.MapGet("/api/tvseries/details/{id}", async (string id, HttpRequest req, TvSeriesService tvSvc) =>
        {
            int mz = int.TryParse(req.Query["tvMazeId"], out int m) ? m : 0;
            string? title = req.Query["title"].FirstOrDefault();
            return Results.Json(await tvSvc.GetShowDetailsAsync(id, mz, title));
        });

        app.MapPost("/api/tvseries/save", (JsonElement body, TvSeriesService tvSvc) =>
            Results.Json(tvSvc.AddOrUpdateTrackedSeries(body)));

        app.MapPost("/api/tvseries/delete-tracker", (JsonElement body, TvSeriesService tvSvc) =>
            Results.Json(tvSvc.DeleteTrackedSeriesEntry(body.TryGetProperty("id", out var i) ? (i.GetString() ?? "") : "")));

        app.MapPost("/api/tvseries/play-episode", async (JsonElement body, TvSeriesService tvSvc) =>
        {
            string sId = body.TryGetProperty("seriesId", out var s) ? (s.GetString() ?? "") : "";
            string ep = body.TryGetProperty("epCode", out var e) ? (e.GetString() ?? "") : "";
            string fp = body.TryGetProperty("filePath", out var f) ? (f.GetString() ?? "") : "";
            string? resumeAt = body.TryGetProperty("resumeAt", out var ra) && ra.ValueKind == JsonValueKind.String ? ra.GetString() : null;
            bool startFromZero = body.TryGetProperty("startFromZero", out var sfz) && sfz.ValueKind == JsonValueKind.True;
            string? audioLang = body.TryGetProperty("audioLang", out var al) && al.ValueKind == JsonValueKind.String ? al.GetString() : null;
            string? subLang = body.TryGetProperty("subLang", out var sl) && sl.ValueKind == JsonValueKind.String ? sl.GetString() : null;
            return Results.Json(await tvSvc.PlayEpisodeAsync(sId, ep, fp, resumeAt, startFromZero, audioLang, subLang));
        });

        app.MapGet("/api/tvseries/season-downloads", async (HttpRequest req, HttpResponse res, TvSeriesService tvSvc) =>
        {
            string title = req.Query["title"].FirstOrDefault() ?? "";
            int season = int.TryParse(req.Query["season"], out int sn) ? sn : 1;
            string? imdb = req.Query["imdbId"].FirstOrDefault();
            string? lang = req.Query["lang"].FirstOrDefault() ?? "de";
            bool refresh = req.Query["refresh"] == "1";
            string key = $"tvdl|{title.Trim().ToLowerInvariant()}|{season}|{imdb}|{lang}";
            string? cached = DiscoverResponseCache.GetFreshJson(key, TimeSpan.FromHours(1), refresh);
            if (cached != null)
            {
                res.Headers["X-UCC-Cache"] = "HIT";
                return Results.Content(cached, "application/json");
            }
            res.Headers["X-UCC-Cache"] = "MISS";
            var fresh = await tvSvc.SearchSeasonDownloadsAsync(title, season, imdb, lang);
            return Results.Content(DiscoverResponseCache.StoreAndSerialize(key, fresh), "application/json");
        });

        app.MapPost("/api/tvseries/magnet", async (JsonElement body, DownloadsTrackerService dl) =>
            Results.Json(await dl.RouteMagnetSmartAsync(
                body.TryGetProperty("magnet", out var m) ? (m.GetString() ?? "") : "",
                "tv",
                body.TryGetProperty("label", out var l) ? l.GetString() : null,
                null,
                body.TryGetProperty("seriesTitle", out var st) ? st.GetString() : null)));

        app.MapPost("/api/tvseries/play-next", async (JsonElement body, TvSeriesService tvSvc) =>
        {
            string sId = body.TryGetProperty("seriesId", out var s) ? (s.GetString() ?? "") : "";
            return Results.Json(await tvSvc.PlayNextEpisodeAsync(sId));
        });

        app.MapGet("/api/couple/stats", (CinemaAndSystemService cinemaSys, TvSeriesService tvSvc) =>
            Results.Json(tvSvc.GetCoupleDiaryStats(cinemaSys)));

        app.MapPost("/api/cinema/delete", (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            string path = body.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
            string mode = body.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "fileOnly") : "fileOnly";
            string? filePath = body.TryGetProperty("filePath", out var fpEl) ? fpEl.GetString() : null;
            return Results.Json(cinemaSys.DeleteFilmSafely(id, path, mode, filePath, body.TryGetProperty("stamp",out var stamp) ? stamp.GetString() : null));
        });

        app.MapPost("/api/cinema/move-to-library", (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            string path = body.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
            return Results.Json(cinemaSys.MoveFilmToLibrary(id, path));
        });

        app.MapGet("/api/cinema/cast/{id}", async (string id, HttpRequest req, CinemaAndSystemService cinemaSys) =>
        {
            string? imdbId = req.Query["imdbId"].FirstOrDefault();
            string? title = req.Query["title"].FirstOrDefault();
            string? year = req.Query["year"].FirstOrDefault();
            bool refresh = req.Query["refresh"] == "1";
            return Results.Json(await cinemaSys.GetFilmCastAndDirectorsAsync(id, imdbId, title, year, refresh));
        });

        app.MapGet("/api/cinema/alternate-cuts", async (HttpRequest req, CinemaAndSystemService cinemaSys) =>
        {
            string title = req.Query["title"].FirstOrDefault() ?? "";
            string? year = req.Query["year"].FirstOrDefault();
            string? imdbId = req.Query["imdbId"].FirstOrDefault();
            return Results.Json(await cinemaSys.LookupAlternateFilmCutsAsync(title, year, imdbId));
        });

        app.MapGet("/api/steam/dlc/{appId}", async (string appId, HydraAndSteamService hydraSteam) =>
            Results.Json(await hydraSteam.GetOfficialSteamDlcInfoAsync(appId)));

        app.MapGet("/api/games/dlcs", async (HttpRequest req, DlcAndIntegrityService dlcIntegrity) =>
        {
            string title = req.Query["title"].FirstOrDefault() ?? "";
            string? steamAppId = req.Query["steamAppId"].FirstOrDefault();
            string? gameDir = req.Query["gameDir"].FirstOrDefault();
            bool refresh = req.Query["refresh"] == "1";
            int.TryParse(req.Query["offset"].FirstOrDefault(),out int offset);
            return Results.Json(await dlcIntegrity.GetComprehensiveGameDlcsAsync(title, steamAppId, gameDir, refresh, offset));
        });

        app.MapGet("/api/cinema/settings", (CinemaAndSystemService cinemaSys) =>
            Results.Json(cinemaSys.GetCinemaEngineSettings()));

        app.MapPost("/api/cinema/settings", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
            Results.Json(await cinemaSys.SaveCinemaEngineSettingsAsync(body)));

        app.MapPost("/api/cinema/media", async (JsonElement body, CinemaAndSystemService cinemaSys) =>
        {
            string act = body.GetProperty("action").GetString() ?? "";
            return Results.Json(await cinemaSys.ControlMediaServerOrYtDlpAsync(act, body));
        });

        // 4. Qobuz Studio Hi-Res SQLite Playlists & 60 GB Lossless FLAC/WAV OST Jukebox
        app.MapGet("/api/music/overview", (HttpRequest req, MusicAndQobuzService musicQobuz) =>
        {
            bool refresh = req.Query["refresh"] == "1";
            return Results.Json(musicQobuz.GetQobuzAndMusicOverview(refresh));
        });

        app.MapGet("/api/music/qobuz-playlist", (HttpRequest req, MusicAndQobuzService musicQobuz) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            return Results.Json(musicQobuz.GetQobuzPlaylistTracks(id));
        });

        app.MapGet("/api/music/qobuz-search", (HttpRequest req, MusicAndQobuzService musicQobuz) =>
        {
            string q = req.Query["q"].FirstOrDefault() ?? "";
            return Results.Json(musicQobuz.SearchSyncedQobuzTracks(q));
        });

        app.MapGet("/api/music/album", (HttpRequest req, MusicAndQobuzService musicQobuz) =>
        {
            string id = req.Query["id"].FirstOrDefault() ?? "";
            var alb = musicQobuz.GetAlbumById(id);
            return alb != null ? Results.Json(new { ok = true, album = alb }) : Results.Json(new { ok = false, message = "Album not found." });
        });

        app.MapGet("/api/music/ost/tracks", (MusicAndQobuzService musicQobuz) =>
            Results.Json(musicQobuz.GetAllOstTracksFlat()));

        app.MapPost("/api/music/ost/delete-album", (JsonElement body, MusicAndQobuzService musicQobuz) =>
            Results.Json(musicQobuz.DeleteOstAlbum(body.TryGetProperty("id", out var el) ? (el.GetString() ?? "") : "")));

        app.MapPost("/api/music/ost/delete-track", (JsonElement body, MusicAndQobuzService musicQobuz) =>
        {
            string id = body.TryGetProperty("albumId", out var aEl) ? (aEl.GetString() ?? "") : "";
            int ti = body.TryGetProperty("trackIndex", out var tEl) && tEl.TryGetInt32(out int v) ? v : -1;
            return Results.Json(musicQobuz.DeleteOstTrack(id, ti));
        });

        app.MapGet("/api/music/cover/{albumId}", (string albumId, HttpResponse res, MusicAndQobuzService musicQobuz) =>
        {
            var alb = musicQobuz.GetAlbumById(albumId);
            if (alb != null && !string.IsNullOrEmpty(alb.LocalCoverPath) && File.Exists(alb.LocalCoverPath))
            {
                res.Headers.CacheControl = "public, max-age=86400";
                string mime = alb.LocalCoverPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                return Results.File(alb.LocalCoverPath, mime);
            }
            string title = WebUtility.HtmlEncode(alb?.GameName ?? "Soundtrack");
            string fmt = WebUtility.HtmlEncode(alb?.PrimaryFormat ?? "HI-RES");
            int hue = Math.Abs((alb?.AlbumTitle ?? albumId).GetHashCode()) % 360;
            string svg = $@"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 400 400'>
  <defs><linearGradient id='mg' x1='0' y1='0' x2='1' y2='1'>
    <stop offset='0%' stop-color='hsl({hue},62%,22%)'/><stop offset='100%' stop-color='#070b14'/>
  </linearGradient></defs>
  <rect width='400' height='400' fill='url(#mg)'/>
  <circle cx='200' cy='175' r='92' fill='#090d16' stroke='rgba(168,85,247,0.45)' stroke-width='3'/>
  <circle cx='200' cy='175' r='28' fill='hsl({hue},65%,45%)'/>
  <circle cx='200' cy='175' r='8' fill='#05070b'/>
  <text x='200' y='322' text-anchor='middle' fill='#f5f8ff' font-family='Segoe UI,sans-serif' font-size='21' font-weight='700'>{(title.Length > 26 ? title[..24] + "…" : title)}</text>
  <text x='200' y='354' text-anchor='middle' fill='#d8b4fe' font-family='Segoe UI,sans-serif' font-size='14' font-weight='700' letter-spacing='2'>{fmt} SOUNDTRACK</text>
</svg>";
            return Results.Content(svg, "image/svg+xml");
        });

        app.MapGet("/api/music/stream", (HttpRequest req, MusicAndQobuzService musicQobuz) =>
        {
            string albumId = req.Query["albumId"].FirstOrDefault() ?? "";
            int trackIdx = int.TryParse(req.Query["track"], out int ti) ? ti : 0;
            var (filePath, mime) = musicQobuz.ResolveValidatedTrackStream(albumId, trackIdx);
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return Results.NotFound();
            return Results.File(filePath, mime, enableRangeProcessing: true);
        });

        app.MapPost("/api/music/action", async (JsonElement body, MusicAndQobuzService musicQobuz) =>
        {
            string act = body.GetProperty("action").GetString() ?? "";
            return Results.Json(await musicQobuz.ExecuteQobuzOrMusicActionAsync(act, body));
        });
    }
}
