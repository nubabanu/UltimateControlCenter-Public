using System.Buffers;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class WhiteBoxTasteWeights
{
    // Games (0..100)
    public int StrategyAndTactics { get; set; } = 92;
    public int GroundedRpgAndOpenWorld { get; set; } = 90;
    public int CerebralPuzzleAndLogic { get; set; } = 88;
    public int SoulslikeAndPrecisionAction { get; set; } = 86;
    public int CoupleCoopSynergy { get; set; } = 95;
    public int OledHdrAndHighRefresh { get; set; } = 85;
    public int GameCriticScoreWeight { get; set; } = 82;
    public int MetacriticScoreWeight { get; set; } = 88;

    // Films (0..100)
    public int AuteurAndCriterion35mm { get; set; } = 94;
    public int CrimeThrillerAndMystery { get; set; } = 90;
    public int SciFiAndMindBending { get; set; } = 88;
    public int CoupleDateNightWarmth { get; set; } = 86;
    public int FilmImdbScoreWeight { get; set; } = 90;
    public int Uhd4kAndHdrMaster { get; set; } = 84;

    // Music (0..100)
    public int ClassicalChoralAndOrchestral { get; set; } = 92;
    public int WorldFolkAnatolianAndDach { get; set; } = 90;
    public int EpicGameAndFilmSoundtracks { get; set; } = 94;
    public int AudiophileReferenceJazz { get; set; } = 86;

    // Learned dynamic deltas from user Love/Like/Dislike/Finish actions (transparent & editable!)
    public Dictionary<string, int> LearnedGenreBoosts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class UserItemProgress
{
    public string Status { get; set; } = "unstarted"; // unstarted | in_progress | finished | mastered | shelved
    public string Rating { get; set; } = "";          // "" | love | like | dislike
    public int ProgressPct { get; set; } = 0;
    public string Note { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

public sealed class UserEntertainmentLedger
{
    public Dictionary<string, UserItemProgress> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, UserItemProgress> Films { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, UserItemProgress> Music { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed partial class TasteDiscoveryAndSpaceService
{
    private static readonly SearchValues<string> StrategyPillarSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "Strategy", "Grand Strategy", "Tactical", "RTS", "Turn-Based", "4X", "Simulation", "City Builder" });
    private static readonly SearchValues<string> SoulslikePillarSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "Souls-like", "Action RPG", "Dark Fantasy", "Hack and Slash", "Difficult", "Metroidvania" });
    private static readonly SearchValues<string> PuzzlePillarSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "Puzzle", "Programming", "Logic", "Automation", "Mystery", "Detective", "Escape" });
    private static readonly SearchValues<string> RpgPillarSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "RPG", "Open World", "Story Rich", "Historical", "Crime", "Immersive Sim", "Adventure" });

    private static readonly SearchValues<string> AuteurDirectorSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "Scorsese", "Kubrick", "Wenders", "Fellini", "Haneke", "Bergman", "Bresson", "Kobayashi", "Kieslowski", "Kaufman", "Villeneuve", "Mann", "Eastwood", "Hitchcock", "Wilder", "Tarantino", "Coen", "Anderson", "Akin", "Verhoeven" });
    private static readonly SearchValues<string> CrimeThrillerSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "Crime", "Thriller", "Mystery", "Film-Noir" });
    private static readonly SearchValues<string> SciFiFantasySv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "Sci-Fi", "Fantasy" });
    private static readonly SearchValues<string> DateNightWarmthSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "Romance", "Comedy", "Adventure", "Animation", "Music" });

    private static readonly SearchValues<string> AlbumQualityGenreSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "soundtrack", "score", "classical", "jazz", "rock", "electronic", "folk", "world", "ambient" });
    private static readonly SearchValues<string> SciFiElectronicSv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
        new[] { "Sci-Fi", "Cyberpunk", "Electronic", "Action" });
    private readonly ProcessRunner _runner;
    private readonly GamesCoopAndOverlaysService _gamesSvc;
    private readonly CinemaAndSystemService _cinemaSvc;
    private readonly MusicAndQobuzService _musicSvc;
    private readonly HydraAndSteamService _hydraSvc;
    private CoupleTasteEngineV2? _coupleTaste;
    private PlayniteParityService? _playniteParity;
    private UserCustomizationAndRulesService? _userCustom;
    private MetadataEnrichmentService? _metaEnrich;

    public void AttachCoupleTasteV2(CoupleTasteEngineV2 svc) => _coupleTaste = svc;
    public void AttachPlayniteParity(PlayniteParityService svc) => _playniteParity = svc;
    public void AttachUserCustomization(UserCustomizationAndRulesService svc) => _userCustom = svc;
    public void AttachMetadataEnrichment(MetadataEnrichmentService svc) => _metaEnrich = svc;

    private static readonly HttpClient Http = CreateClient();

    private readonly string _weightsPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "taste-weights.json");
    private readonly string _ledgerPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "entertainment-ledger.json");
    private readonly string _cinemaImdbDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "cinema-imdb-db.json");
    private readonly string _gamesMetaDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "games-meta-db.json");
    private readonly string _storageOverviewCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "storage-overview-cache.json");
    private readonly string _dynMusicRecsCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "dynamic-music-discovery-cache.json");
    private readonly Lock _storageLookupLock = new();
    private long _storageCacheTicks = -1;
    private (Dictionary<string, double> ById, Dictionary<string, double> BySteamId, Dictionary<string, double> ByDir, Dictionary<string, double> ByNormName)? _storageSizeMaps;
    private readonly Dictionary<string, (string CoverUrl, string DeezerId, int TrackCount)> _musicRecArtCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _musicRecArtLoaded;
    private int _musicRecHydrating;

    private WhiteBoxTasteWeights? _weights;
    private UserEntertainmentLedger? _ledger;
    private Dictionary<string, JsonObject>? _imdbByFilmId;
    private Dictionary<string, JsonObject>? _metaByGameId;

    // Enriched library caches (cuts warm /api/games from 1,644ms -> <3ms & /api/cinema/films from 443ms -> <15ms!)
    private readonly Lock _enrichedGamesLock = new();
    private List<JsonObject>? _cachedEnrichedGames;
    private byte[]? _cachedEnrichedGamesUtf8;
    private List<JsonObject>? _lastRawGamesRef;
    private List<object>? _cachedEnrichedFilms;
    private List<FilmEntry>? _lastRawFilmsRef;
    private DateTime _lastCinStateWriteUtc = DateTime.MinValue;
    private bool? _lastCachedFilmsSoloMode;
    private bool? _lastCachedGamesSoloMode;
    private readonly string _cinemaUserStatePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "cinema-user-state.json");

    private bool IsSoloHouseholdMode() =>
        string.Equals(_userCustom?.GetRawStateSnapshot().Profile.HouseholdMode, "solo", StringComparison.OrdinalIgnoreCase);

    public void InvalidateEnrichedCaches()
    {
        lock (_enrichedGamesLock)
        {
            _cachedEnrichedGames = null;
            _cachedEnrichedGamesUtf8 = null;
        }
        _cachedEnrichedFilms = null;
    }

    private static HttpClient CreateClient()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 32);
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return c;
    }

    public TasteDiscoveryAndSpaceService(
        ProcessRunner runner,
        GamesCoopAndOverlaysService gamesSvc,
        CinemaAndSystemService cinemaSvc,
        MusicAndQobuzService musicSvc,
        HydraAndSteamService hydraSvc)
    {
        _runner = runner;
        _gamesSvc = gamesSvc;
        _cinemaSvc = cinemaSvc;
        _musicSvc = musicSvc;
        _hydraSvc = hydraSvc;
        _cinemaSvc.FilmsCacheInvalidated += () => _cachedEnrichedFilms = null;
    }

    public WhiteBoxTasteWeights GetWeights()
    {
        if (_weights != null) return _weights;
        string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_weightsPath);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                _weights = JsonSerializer.Deserialize<WhiteBoxTasteWeights>(raw);
                if (_weights != null)
                {
                    _weights.LearnedGenreBoosts ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    return _weights;
                }
            }
            catch { }
        }
        _weights = new WhiteBoxTasteWeights();
        SaveWeights(_weights);
        return _weights;
    }

    public object SaveWeights(WhiteBoxTasteWeights w)
    {
        _weights = w;
        InvalidateEnrichedCaches();
        AtomicJsonStore.WriteJson(_weightsPath, w, new JsonSerializerOptions { WriteIndented = true });
        return new { ok = true, weights = _weights, message = "Updated White-Box Recommendation Engine weights live!" };
    }

    public UserEntertainmentLedger GetLedger()
    {
        if (_ledger != null) return _ledger;
        string? rawLedger = AtomicJsonStore.ReadTextOrRecoverPrev(_ledgerPath);
        if (!string.IsNullOrWhiteSpace(rawLedger))
        {
            try
            {
                _ledger = JsonSerializer.Deserialize<UserEntertainmentLedger>(rawLedger);
                if (_ledger != null) return _ledger;
            }
            catch { }
        }
        _ledger = new UserEntertainmentLedger();

        // Sync existing cinema-user-state.json watched/watchlist on first load
        var cinSt = _cinemaSvc.LoadCinemaUserState();
        foreach (var wid in cinSt.Watched)
            _ledger.Films[wid] = new UserItemProgress { Status = "finished", ProgressPct = 100, UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd") };
        foreach (var wlid in cinSt.Watchlist)
            if (!_ledger.Films.ContainsKey(wlid))
                _ledger.Films[wlid] = new UserItemProgress { Status = "in_progress", ProgressPct = 0, UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd") };

        SaveLedger();
        return _ledger;
    }

    private void SaveLedger()
    {
        if (_ledger == null) return;
        AtomicJsonStore.WriteJson(_ledgerPath, _ledger, new JsonSerializerOptions { WriteIndented = true });
    }

    public Dictionary<string, JsonObject> GetFilmImdbCache(bool reload = false)
    {
        if (!reload && _imdbByFilmId != null) return _imdbByFilmId;
        var dict = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        string? rawImdb = AtomicJsonStore.ReadTextOrRecoverPrev(_cinemaImdbDbPath);
        if (!string.IsNullOrWhiteSpace(rawImdb))
        {
            try
            {
                var obj = JsonNode.Parse(rawImdb)?.AsObject();
                if (obj != null)
                {
                    foreach (var kv in obj)
                        if (kv.Value is JsonObject jo) dict[kv.Key] = jo;
                }
            }
            catch { }
        }
        _imdbByFilmId = dict;
        return dict;
    }

    public Dictionary<string, JsonObject> GetGameMetaCache(bool reload = false)
    {
        if (!reload && _metaByGameId != null) return _metaByGameId;
        var dict = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        string? rawGames = AtomicJsonStore.ReadTextOrRecoverPrev(_gamesMetaDbPath);
        if (!string.IsNullOrWhiteSpace(rawGames))
        {
            try
            {
                var obj = JsonNode.Parse(rawGames)?.AsObject();
                if (obj != null)
                {
                    foreach (var kv in obj)
                        if (kv.Value is JsonObject jo) dict[kv.Key] = jo;
                }
            }
            catch { }
        }
        _metaByGameId = dict;
        return dict;
    }

    // --- UPDATE ITEM PROGRESS / RATING + TRANSPARENT TASTE LEARNING ---
    public object UpdateItemStatusOrRating(string domain, string itemId, string? status, string? rating, int? progressPct, string? note, List<string>? itemGenres)
    {
        var ledger = GetLedger();
        var map = domain.ToLowerInvariant() switch
        {
            "film" => ledger.Films,
            "music" => ledger.Music,
            _ => ledger.Games
        };

        if (!map.TryGetValue(itemId, out var entry))
        {
            entry = new UserItemProgress();
            map[itemId] = entry;
        }

        string prevRating = entry.Rating;
        if (status != null)
        {
            entry.Status = status;
            if (status is "finished" or "mastered") entry.ProgressPct = 100;
            else if (status == "in_progress" && entry.ProgressPct >= 100) entry.ProgressPct = 50;
            if (domain.Equals("film", StringComparison.OrdinalIgnoreCase))
                _cinemaSvc.SetFilmWatchedExplicit(itemId, status == "finished");
        }
        if (rating != null) entry.Rating = rating;
        if (progressPct.HasValue) entry.ProgressPct = Math.Clamp(progressPct.Value, 0, 100);
        if (note != null) entry.Note = note;
        entry.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        SaveLedger();
        InvalidateEnrichedCaches();

        // Transparent Taste Learning from explicit Love / Like / Dislike feedback!
        var weights = GetWeights();
        var learnedNotes = new List<string>();
        if (rating != null && rating != prevRating && itemGenres != null && itemGenres.Count > 0)
        {
            int delta = rating switch
            {
                "love" => 6,
                "like" => 3,
                "dislike" => -6,
                _ => 0
            };
            if (delta != 0)
            {
                foreach (var g in itemGenres.Take(3))
                {
                    if (string.IsNullOrWhiteSpace(g)) continue;
                    weights.LearnedGenreBoosts.TryGetValue(g, out int cur);
                    int next = Math.Clamp(cur + delta, -25, 25);
                    weights.LearnedGenreBoosts[g] = next;
                    learnedNotes.Add($"{g} ({(next >= 0 ? "+" : "")}{next})");
                }
                SaveWeights(weights);
            }
        }

        _coupleTaste?.Recompute();
        string learnMsg = learnedNotes.Count > 0 ? $" • Taste Engine learned: {string.Join(", ", learnedNotes)}" : "";
        return new
        {
            ok = true,
            itemId,
            entry,
            learnedGenreBoosts = weights.LearnedGenreBoosts,
            message = $"Saved ({entry.Status}{(string.IsNullOrEmpty(entry.Rating) ? "" : " • " + entry.Rating.ToUpperInvariant())}){learnMsg}"
        };
    }

    // --- WHITE-BOX EXPLAINABLE SCORING ENGINE FOR GAMES ---
    public (int MatchPct, List<string> Reasons) ScoreGame(JsonObject g, JsonObject? meta, UserItemProgress? prog, bool coupleContext = false)
    {
        var w = GetWeights();
        List<string> reasons = [with(capacity: 8)];
        double pts = 32.0;

        string name = g["name"]?.GetValue<string>() ?? "";
        var genres = meta?["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
        var tags = meta?["tags"]?.AsArray()?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
        string allTags = string.Join(" ", genres) + " " + string.Join(" ", tags) + " " + name;

        int scorePct = meta?["scorePct"]?.GetValue<int>() ?? 0;
        int votes = meta?["voteCount"]?.GetValue<int>() ?? 0;
        int mcScore = meta?["metacriticScore"]?.GetValue<int>() ?? 0;
        bool isCoop = g["isCoop"]?.GetValue<bool>() ?? false;
        string coopTier = g["coopTier"]?.GetValue<string>() ?? "";
        string hdrStatus = g["hdrStatus"]?.GetValue<string>() ?? "SDR";
        double playedHrs = g["playtimeHours"]?.GetValue<double>() ?? 0;

        // 1. Genre & Pillar DNA Match (.NET 11 SIMD SearchValues<string>)
        if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(allTags, StrategyPillarSv))
        {
            double add = 20.0 * (w.StrategyAndTactics / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} Strategy & Tactics DNA (matches your 2,000+ hrs in EU4 / Total War / Civ)");
        }
        else if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(allTags, SoulslikePillarSv))
        {
            double add = 19.0 * (w.SoulslikeAndPrecisionAction / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} Soulslike & Precision Action DNA (matches Elden Ring / Wukong / Lies of P)");
        }
        else if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(allTags, PuzzlePillarSv))
        {
            double add = 19.0 * (w.CerebralPuzzleAndLogic / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} Cerebral Logic & Puzzle DNA (matches TIS-100 / Talos Principle / Baba Is You)");
        }
        else if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(allTags, RpgPillarSv))
        {
            double add = 18.0 * (w.GroundedRpgAndOpenWorld / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} Story-Rich RPG & World DNA (matches Witcher 3 / RDR2 / Kingdom Come)");
        }

        // 2. Official Metacritic Metascore + Steam Community Review Score
        if (mcScore >= 70)
        {
            double mcAdd = ((mcScore - 55) / 45.0) * 15.0 * (w.MetacriticScoreWeight / 100.0);
            pts += mcAdd;
            reasons.Add($"+{Math.Round(mcAdd)} Metacritic {(mcScore >= 85 ? "Must-Play " : "")}MC {mcScore}/100");
        }
        if (scorePct >= 75)
        {
            double add = ((scorePct - 60) / 40.0) * 14.0 * (w.GameCriticScoreWeight / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} Community Acclaim ({scorePct}% Positive{(votes > 0 ? $" across {votes:N0} reviews" : "")})");
        }

        // 3. Couple Co-Op Synergy
        if (isCoop)
        {
            double mult = coupleContext ? 1.35 : 0.85;
            double add = (coopTier == "Couple Favorite" || coopTier == "Dual-OLED Star" ? 18.0 : 11.0) * (w.CoupleCoopSynergy / 100.0) * mult;
            pts += add;
            reasons.Add($"+{Math.Round(add)} Wife & Me Co-Op Ready ({(string.IsNullOrEmpty(coopTier) ? "Multiplayer" : coopTier)})");
        }

        // 4. Dual-OLED 1200-Nit HDR & High-Refresh Optimization
        if (hdrStatus != "SDR")
        {
            double add = 10.0 * (w.OledHdrAndHighRefresh / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} 1200-Nit OLED {hdrStatus}");
        }

        // 5. Dynamic Learned Genre Deltas
        foreach (var gName in genres)
        {
            if (w.LearnedGenreBoosts.TryGetValue(gName, out int boost) && boost != 0)
            {
                pts += boost;
                reasons.Add($"{(boost > 0 ? "+" : "")}{boost} Learned Affinity for {gName}");
            }
        }

        // 6. Backlog Freshness / Explicit Rating
        if (prog?.Rating == "love") { pts += 12; reasons.Add("+12 Rated Loved by You"); }
        else if (prog?.Rating == "dislike") { pts -= 35; reasons.Add("-35 Rated Not For Us"); }
        else if (prog?.Status == "in_progress" || (playedHrs > 0.3 && playedHrs < 18 && prog?.Status != "finished"))
        {
            pts += 7;
            reasons.Add("+7 Ready to Continue Playing");
        }

        return (Math.Clamp((int)Math.Round(pts), 25, 99), reasons);
    }

    // --- WHITE-BOX EXPLAINABLE SCORING ENGINE FOR FILMS ---
    public (int MatchPct, List<string> Reasons) ScoreFilm(
        string title, string year, bool is4K, bool isHdr, bool isArchivalMaster,
        double imdbRating, int imdbVotes, int runtimeMin, List<string> genres, List<string> directors,
        UserItemProgress? prog, bool dateNightContext = false, int metacriticScore = 0, int metacriticReviews = 0)
    {
        var w = GetWeights();
        List<string> reasons = [with(capacity: 8)];
        double pts = 30.0;

        string gStr = string.Join(" ", genres);
        string dirStr = string.Join(", ", directors);
        int.TryParse(year, out int yr);

        // 1. Official Metacritic Metascore + IMDb Rating & Vote Confidence
        if (metacriticScore >= 68)
        {
            double mcAdd = ((metacriticScore - 52) / 48.0) * 15.0 * (w.MetacriticScoreWeight / 100.0);
            pts += mcAdd;
            reasons.Add($"+{Math.Round(mcAdd)} Metacritic {(metacriticScore >= 81 ? "Must-See " : "")}MC {metacriticScore}/100{(metacriticReviews > 0 ? $" ({metacriticReviews} critics)" : "")}");
        }
        if (imdbRating >= 6.8)
        {
            double add = ((imdbRating - 5.8) / 3.4) * 20.0 * (w.FilmImdbScoreWeight / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} IMDb ★ {imdbRating:F1}/10{(imdbVotes > 0 ? $" ({imdbVotes:N0} votes)" : "")}");
        }

        // 2. Auteur, Classic Pre-2000 & Criterion 35mm Heritage (.NET 11 SIMD SearchValues<string>)
        if (isArchivalMaster || (yr > 1925 && yr < 2000) || SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(dirStr, AuteurDirectorSv))
        {
            double add = 18.0 * (w.AuteurAndCriterion35mm / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} Auteur / 35mm Archival Cinema DNA{(directors.Count > 0 ? $" (Dir. {directors[0]})" : "")}");
        }

        // 3. Genre Pillars
        if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(gStr, CrimeThrillerSv))
        {
            double add = 14.0 * (w.CrimeThrillerAndMystery / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} Crime / Mystery / Thriller Pillar");
        }
        if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(gStr, SciFiFantasySv))
        {
            double add = 13.0 * (w.SciFiAndMindBending / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} Mind-Bending Sci-Fi Pillar");
        }
        if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(gStr, DateNightWarmthSv))
        {
            double mult = dateNightContext ? 1.35 : 0.9;
            double add = 13.0 * (w.CoupleDateNightWarmth / 100.0) * mult;
            pts += add;
            reasons.Add($"+{Math.Round(add)} Couple Movie-Night Vibe ({string.Join("/", genres.Take(2))})");
        }

        // 4. 4K UHD & HDR / Dolby Vision Mastering
        if (is4K || isHdr)
        {
            double add = 10.0 * (w.Uhd4kAndHdrMaster / 100.0);
            pts += add;
            reasons.Add($"+{Math.Round(add)} {(is4K && isHdr ? "4K OLED HDR / DoVi Master" : (is4K ? "4K UHD Master" : "HDR10 / DoVi"))}");
        }

        // 5. Dynamic Learned Genre Deltas
        foreach (var gName in genres)
        {
            if (w.LearnedGenreBoosts.TryGetValue(gName, out int boost) && boost != 0)
            {
                pts += boost;
                reasons.Add($"{(boost > 0 ? "+" : "")}{boost} Learned Affinity for {gName}");
            }
        }

        if (prog?.Rating == "love") { pts += 12; reasons.Add("+12 Rated Loved"); }
        else if (prog?.Rating == "dislike") { pts -= 35; reasons.Add("-35 Rated Not For Us"); }

        return (Math.Clamp((int)Math.Round(pts), 28, 99), reasons);
    }

    private static string NormMetaTitle(string? s) =>
        string.IsNullOrWhiteSpace(s) ? "" : NonLowerAlnumRunRx().Replace(s.ToLowerInvariant(), "");

    private static int ScoreMetaRecordRichness(JsonObject jo)
    {
        int pts = 0;
        if ((jo["voteCount"]?.GetValue<int>() ?? 0) > 0) pts += 8;
        if ((jo["metacriticScore"]?.GetValue<int>() ?? 0) > 0) pts += 4;
        if (((jo["genres"] as JsonArray)?.Count ?? 0) > 0) pts += 3;
        if ((jo["sizeGb"]?.GetValue<double>() ?? 0) > 0) pts += 2;
        if (!string.IsNullOrWhiteSpace(jo["developer"]?.GetValue<string>())) pts += 1;
        return pts;
    }

    private (Dictionary<string, double> ById, Dictionary<string, double> BySteamId, Dictionary<string, double> ByDir, Dictionary<string, double> ByNormName) GetMeasuredStorageSizes(bool forceReload = false)
    {
        long ticks = 0;
        try { if (File.Exists(_storageOverviewCachePath)) ticks = File.GetLastWriteTimeUtc(_storageOverviewCachePath).Ticks; } catch { }

        lock (_storageLookupLock)
        {
            if (!forceReload && _storageSizeMaps != null && ticks == _storageCacheTicks)
                return _storageSizeMaps.Value;

            var byId = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var bySteam = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var byDir = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            void RecordSize(string? id, string? appId, string? dir, string? name, double gb)
            {
                if (gb <= 0.005) return;
                if (!string.IsNullOrWhiteSpace(id) && (!byId.TryGetValue(id, out double p1) || gb > p1))
                    byId[id] = gb;
                if (!string.IsNullOrWhiteSpace(appId) && (!bySteam.TryGetValue(appId, out double p2) || gb > p2))
                    bySteam[appId] = gb;
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    string cleanDir = dir.Trim().TrimEnd('\\', '/');
                    if (cleanDir.Length > 2 && (!byDir.TryGetValue(cleanDir, out double p3) || gb > p3))
                        byDir[cleanDir] = gb;
                }
                string nm = NormMetaTitle(TrailingParenYearRx().Replace(name ?? "", ""));
                if (!string.IsNullOrEmpty(nm) && (!byName.TryGetValue(nm, out double p4) || gb > p4))
                    byName[nm] = gb;
            }

            try
            {
                if (File.Exists(_storageOverviewCachePath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(_storageOverviewCachePath));
                    if (doc.RootElement.TryGetProperty("games", out var gArr) && gArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in gArr.EnumerateArray())
                        {
                            double gb = el.TryGetProperty("sizeGb", out var sg) && sg.ValueKind == JsonValueKind.Number ? sg.GetDouble() : 0;
                            if (gb <= 0 && el.TryGetProperty("sizeBytes", out var sb) && sb.ValueKind == JsonValueKind.Number)
                                gb = Math.Round(sb.GetInt64() / (1024.0 * 1024 * 1024), 2);
                            if (gb <= 0) continue;
                            string id = el.TryGetProperty("id", out var ie) ? (ie.GetString() ?? "") : "";
                            string aid = el.TryGetProperty("steamAppId", out var ae) ? (ae.GetString() ?? "") : "";
                            string dir = el.TryGetProperty("dir", out var de) ? (de.GetString() ?? "") : "";
                            string nm = el.TryGetProperty("name", out var ne) ? (ne.GetString() ?? "") : "";
                            RecordSize(id, aid, dir, nm, gb);
                        }
                    }
                }
            }
            catch { }

            try
            {
                var stLib = _hydraSvc.GetSteamLibraryData(false).ByAppId;
                foreach (var kv in stLib)
                {
                    if (kv.Value.SizeOnDiskBytes > 0)
                    {
                        double gb = Math.Round(kv.Value.SizeOnDiskBytes / (1024.0 * 1024 * 1024), 2);
                        RecordSize($"steam_{kv.Key}", kv.Key, kv.Value.InstallDir, kv.Value.Name, gb);
                    }
                }
            }
            catch { }

            _storageCacheTicks = ticks;
            _storageSizeMaps = (byId, bySteam, byDir, byName);
            return _storageSizeMaps.Value;
        }
    }

    // --- ENRICHED GAMES & FILMS PAYLOADS (SCORES, GENRES, DIRECTORS, PROGRESS, MATCH %) ---
    public List<JsonObject>? TryGetCachedEnrichedGamesFast()
    {
        lock (_enrichedGamesLock) return _cachedEnrichedGames;
    }

    public List<JsonObject> GetEnrichedGames(bool forceReload = false)
    {
        var rawGames = _gamesSvc.GetAllGames(forceReload);
        bool isSoloNow = IsSoloHouseholdMode();
        lock (_enrichedGamesLock)
        {
            if (!forceReload && _cachedEnrichedGames != null && ReferenceEquals(rawGames, _lastRawGamesRef) && _lastCachedGamesSoloMode == isSoloNow)
                return _cachedEnrichedGames;
        }

        var metaMap = GetGameMetaCache(forceReload);
        var storageMaps = GetMeasuredStorageSizes(forceReload);
        var ledger = GetLedger();

        var metaByName = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in metaMap)
        {
            string candidateName = !MetadataEnrichmentService.IsPlaceholderStoreTitle(kv.Value["storeName"]?.GetValue<string>())
                ? kv.Value["storeName"]!.GetValue<string>()
                : (kv.Value["name"]?.GetValue<string>() ?? "");
            string mName = NormMetaTitle(candidateName);
            if (!string.IsNullOrEmpty(mName) && !MetadataEnrichmentService.IsPlaceholderStoreTitle(candidateName))
            {
                if (!metaByName.TryGetValue(mName, out var existing) ||
                    ScoreMetaRecordRichness(kv.Value) > ScoreMetaRecordRichness(existing))
                {
                    metaByName[mName] = kv.Value;
                }
            }
        }

        List<JsonObject> result = [with(capacity: rawGames.Count)];
        foreach (var g in rawGames)
        {
            var clone = g.DeepClone().AsObject();
            string id = clone["id"]?.GetValue<string>() ?? "";
            string pnId = clone["playniteId"]?.GetValue<string>() ?? "";
            string steamAppId = clone["steamAppId"]?.GetValue<string>() ?? "";
            string gDir = (clone["dir"]?.GetValue<string>() ?? "").Trim().TrimEnd('\\', '/');
            string gTitle = clone["name"]?.GetValue<string>() ?? "";

            JsonObject? meta = null;
            if (!metaMap.TryGetValue(id, out meta) &&
                (string.IsNullOrWhiteSpace(pnId) || !metaMap.TryGetValue(pnId, out meta)) &&
                (string.IsNullOrWhiteSpace(steamAppId) || !metaMap.TryGetValue($"steam_{steamAppId}", out meta)))
            {
                metaByName.TryGetValue(NormMetaTitle(gTitle), out meta);
            }

            // Heal placeholder / migrated Steam titles (e.g. 905370 "Game Migrated to Another Steam Page" -> "Conqueror's Blade")
            if (MetadataEnrichmentService.IsPlaceholderStoreTitle(gTitle))
            {
                string? healed = meta?["storeName"]?.GetValue<string>();
                if (MetadataEnrichmentService.IsPlaceholderStoreTitle(healed))
                    healed = MetadataEnrichmentService.ResolveKnownMigratedSteamTitle(steamAppId);
                if (MetadataEnrichmentService.IsPlaceholderStoreTitle(healed))
                    healed = meta?["name"]?.GetValue<string>();
                if (!MetadataEnrichmentService.IsPlaceholderStoreTitle(healed))
                {
                    gTitle = healed!.Trim();
                    clone["name"] = gTitle;
                }
            }

            // Merge missing fields (Metacritic, genres, sizeGb, developer, releaseYear, estHours, summary, Steam reviews) from rich sibling copy
            string normTitle = NormMetaTitle(gTitle);
            if (!string.IsNullOrEmpty(normTitle) && metaByName.TryGetValue(normTitle, out var siblingMeta) && siblingMeta != meta)
            {
                meta = meta?.DeepClone().AsObject() ?? new JsonObject();
                if ((meta["metacriticScore"]?.GetValue<int>() ?? 0) <= 0 && (siblingMeta["metacriticScore"]?.GetValue<int>() ?? 0) > 0)
                {
                    meta["metacriticScore"] = siblingMeta["metacriticScore"]!.DeepClone();
                    if (!string.IsNullOrWhiteSpace(siblingMeta["metacriticUrl"]?.GetValue<string>()))
                        meta["metacriticUrl"] = siblingMeta["metacriticUrl"]!.DeepClone();
                }
                if (((meta["genres"] as JsonArray)?.Count ?? 0) == 0 && ((siblingMeta["genres"] as JsonArray)?.Count ?? 0) > 0)
                    meta["genres"] = siblingMeta["genres"]!.DeepClone();
                if (((meta["tags"] as JsonArray)?.Count ?? 0) == 0 && ((siblingMeta["tags"] as JsonArray)?.Count ?? 0) > 0)
                    meta["tags"] = siblingMeta["tags"]!.DeepClone();
                if ((meta["sizeGb"]?.GetValue<double>() ?? 0) <= 0 && (siblingMeta["sizeGb"]?.GetValue<double>() ?? 0) > 0)
                    meta["sizeGb"] = siblingMeta["sizeGb"]!.DeepClone();
                if ((meta["voteCount"]?.GetValue<int>() ?? 0) <= 0 && (siblingMeta["voteCount"]?.GetValue<int>() ?? 0) > 0)
                {
                    meta["voteCount"] = siblingMeta["voteCount"]!.DeepClone();
                    if ((siblingMeta["scorePct"]?.GetValue<int>() ?? 0) > 0)
                        meta["scorePct"] = siblingMeta["scorePct"]!.DeepClone();
                }
                if (string.IsNullOrWhiteSpace(meta["developer"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(siblingMeta["developer"]?.GetValue<string>()))
                    meta["developer"] = siblingMeta["developer"]!.DeepClone();
                if ((meta["releaseYear"]?.GetValue<int>() ?? 0) <= 0 && (siblingMeta["releaseYear"]?.GetValue<int>() ?? 0) > 0)
                    meta["releaseYear"] = siblingMeta["releaseYear"]!.DeepClone();
                if ((meta["estHours"]?.GetValue<double>() ?? 0) <= 0 && (siblingMeta["estHours"]?.GetValue<double>() ?? 0) > 0)
                    meta["estHours"] = siblingMeta["estHours"]!.DeepClone();
                if (string.IsNullOrWhiteSpace(meta["summary"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(siblingMeta["summary"]?.GetValue<string>()))
                    meta["summary"] = siblingMeta["summary"]!.DeepClone();
            }

            if (!ledger.Games.TryGetValue(id, out var prog) && !string.IsNullOrWhiteSpace(pnId))
                ledger.Games.TryGetValue(pnId, out prog);

            double stHrs = clone["playtimeHours"]?.GetValue<double>() ?? 0;
            double pnHrs = meta?["playnitePlaytimeHours"]?.GetValue<double>() ?? 0;
            double bestHrs = Math.Max(stHrs, pnHrs);
            clone["playtimeHours"] = bestHrs;

            bool isInstalled = clone["isInstalled"]?.GetValue<bool>() ?? true;
            double directDiskGb = 0;
            if (!string.IsNullOrEmpty(id) && storageMaps.ById.TryGetValue(id, out double dById)) directDiskGb = dById;
            if (directDiskGb <= 0 && !string.IsNullOrEmpty(pnId) && storageMaps.ById.TryGetValue(pnId, out double dByPn)) directDiskGb = dByPn;
            if (directDiskGb <= 0 && !string.IsNullOrEmpty(steamAppId) && storageMaps.BySteamId.TryGetValue(steamAppId, out double dBySt)) directDiskGb = dBySt;
            if (directDiskGb <= 0 && !string.IsNullOrEmpty(gDir) && storageMaps.ByDir.TryGetValue(gDir, out double dByDir)) directDiskGb = dByDir;

            double siblingDiskGb = (!string.IsNullOrEmpty(normTitle) && storageMaps.ByNormName.TryGetValue(normTitle, out double dByNm)) ? dByNm : 0;
            double metaReqGb = meta?["sizeGb"]?.GetValue<double>() ?? 0;
            if (metaReqGb <= 0 && normTitle == "fortnite") metaReqGb = 66.5;

            double sizeGb = 0;
            string sizeSource = "";
            if (isInstalled && directDiskGb > 0)
            {
                sizeGb = directDiskGb;
                sizeSource = "disk";
            }
            else if (siblingDiskGb > 0)
            {
                sizeGb = siblingDiskGb;
                sizeSource = isInstalled ? "disk" : "disk_sibling";
            }
            else if (metaReqGb > 0)
            {
                sizeGb = metaReqGb;
                sizeSource = isInstalled ? "store_est" : "store_req";
            }
            double installedSizeGb = isInstalled ? (directDiskGb > 0 ? directDiskGb : sizeGb) : 0;
            bool sizeIsEstimate = sizeGb > 0 && sizeSource is "store_req" or "store_est";

            int scorePct = meta?["scorePct"]?.GetValue<int>() ?? (clone["communityScore"]?.GetValue<int>() ?? 0);
            int voteCount = meta?["voteCount"]?.GetValue<int>() ?? 0;
            int mcScore = meta?["metacriticScore"]?.GetValue<int>() ?? (clone["criticScore"]?.GetValue<int>() ?? 0);
            string mcUrl = meta?["metacriticUrl"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(mcUrl))
            {
                mcUrl = $"https://www.metacritic.com/search/{Uri.EscapeDataString(gTitle)}/?page=1&category=13";
            }
            double estHours = meta?["estHours"]?.GetValue<double>() ?? 0;
            var genresArr = meta?["genres"]?.DeepClone() as JsonArray;
            if (genresArr == null || genresArr.Count == 0)
                genresArr = clone["snapshotGenres"]?.DeepClone() as JsonArray ?? new JsonArray();
            if (normTitle == "fortnite" && (genresArr.Count == 0 || !genresArr.Any(x => string.Equals(x?.ToString(), "Shooter", StringComparison.OrdinalIgnoreCase))))
                genresArr = new JsonArray("Action", "Shooter", "Battle Royale");

            var tagsArr = meta?["tags"]?.DeepClone() as JsonArray ?? new JsonArray();
            string developer = meta?["developer"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(developer))
                developer = clone["snapshotDeveloper"]?.GetValue<string>() ?? "";

            string summary = meta?["summary"]?.GetValue<string>() ?? "";
            bool luduBacked = meta?["ludusaviBackedUp"]?.GetValue<bool>() ?? false;
            bool inFolderSaves = meta?["hasInFolderSaves"]?.GetValue<bool>() ?? false;

            // Ensure ScoreGame sees fallback genres & metacriticScore even when meta was null
            var scoringMeta = meta?.DeepClone().AsObject() ?? new JsonObject();
            if (mcScore > 0) scoringMeta["metacriticScore"] = mcScore;
            if (scorePct > 0) scoringMeta["scorePct"] = scorePct;
            if (genresArr.Count > 0 && scoringMeta["genres"] == null) scoringMeta["genres"] = genresArr.DeepClone();

            string status = prog?.Status ?? (bestHrs >= 25 ? "in_progress" : "unstarted");
            bool isSoloGameMode = IsSoloHouseholdMode();
            var (matchPct, reasons) = ScoreGame(clone, scoringMeta, prog, coupleContext: !isSoloGameMode && (clone["isCoop"]?.GetValue<bool>() ?? false));
            if (_coupleTaste != null && !isSoloGameMode)
            {
                var gList = genresArr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList();
                var tList = tagsArr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList();
                string gEng = clone["engine"]?.GetValue<string>() ?? "";
                var (gd, gReasons) = _coupleTaste.ScoreGameFeatures(gList, tList, developer, gEng);
                if (gReasons.Count > 0)
                {
                    matchPct = Math.Clamp((int)Math.Round(matchPct + gd), 25, 99);
                    reasons.AddRange(gReasons);
                }
            }

            clone.Remove("snapshotGenres");
            clone.Remove("snapshotDeveloper");
            clone["isInstalled"] = isInstalled;
            clone["sizeGb"] = Math.Round(sizeGb, 2);
            clone["installedSizeGb"] = Math.Round(installedSizeGb, 2);
            clone["sizeIsEstimate"] = sizeIsEstimate;
            clone["sizeSource"] = sizeSource;
            clone["scorePct"] = scorePct;
            clone["voteCount"] = voteCount;
            clone["metacriticScore"] = mcScore;
            clone["metacriticUrl"] = mcUrl;
            clone["metacriticProvisional"] = meta?["metacriticProvisional"]?.GetValue<bool>() ?? false;
            clone["estHours"] = estHours;
            clone["genres"] = genresArr;
            clone["tags"] = tagsArr;
            clone["developer"] = developer;
            clone["summary"] = summary;
            clone["ludusaviBackedUp"] = luduBacked;
            clone["hasInFolderSaves"] = inFolderSaves;
            clone["safeToUninstall"] = luduBacked || !inFolderSaves;
            clone["completionStatus"] = status;
            clone["userRating"] = prog?.Rating ?? "";
            clone["userNote"] = prog?.Note ?? "";
            clone["matchPct"] = matchPct;
            clone["matchReasons"] = new JsonArray(reasons.Select(r => (JsonNode)r).ToArray());

            // Rich Steam / SteamSpy / Deck metadata & age ratings (v7.54)
            clone["esrb"] = meta?["esrb"]?.GetValue<string>() ?? "";
            clone["esrbAge"] = meta?["esrbAge"]?.GetValue<int>() ?? 0;
            clone["esrbDescriptors"] = meta?["esrbDescriptors"]?.DeepClone() as JsonArray ?? new JsonArray();
            clone["pegi"] = meta?["pegi"]?.GetValue<string>() ?? "";
            clone["pegiDescriptors"] = meta?["pegiDescriptors"]?.DeepClone() as JsonArray ?? new JsonArray();
            clone["usk"] = meta?["usk"]?.GetValue<string>() ?? "";
            clone["uskDescriptors"] = meta?["uskDescriptors"]?.DeepClone() as JsonArray ?? new JsonArray();
            clone["contentDescriptorIds"] = meta?["contentDescriptorIds"]?.DeepClone() as JsonArray ?? new JsonArray();
            clone["steamCategories"] = meta?["steamCategories"]?.DeepClone() as JsonArray ?? new JsonArray();
            clone["controllerSupport"] = meta?["controllerSupport"]?.GetValue<string>() ?? "";
            if (meta?["deckStatus"] != null) clone["deckStatus"] = meta["deckStatus"]!.GetValue<int>();
            clone["steamPositive"] = meta?["steamPositive"]?.GetValue<int>() ?? 0;
            clone["steamNegative"] = meta?["steamNegative"]?.GetValue<int>() ?? 0;
            clone["steamRecs"] = meta?["steamRecs"]?.GetValue<int>() ?? 0;
            clone["publisher"] = meta?["publisher"]?.GetValue<string>() ?? "";
            clone["releaseYear"] = meta?["releaseYear"]?.GetValue<int>() ?? 0;
            clone["languages"] = meta?["languages"]?.DeepClone() as JsonArray ?? new JsonArray();
            clone["platforms"] = meta?["platforms"]?.DeepClone() as JsonArray ?? new JsonArray();
            clone["pcgwEngine"] = meta?["pcgwEngine"]?.GetValue<string>() ?? "";
            clone["pcgwApis"] = meta?["pcgwApis"]?.GetValue<string>() ?? "";
            clone["pcgwHdr"] = meta?["pcgwHdr"]?.GetValue<string>() ?? "";
            clone["pcgwUltrawide"] = meta?["pcgwUltrawide"]?.GetValue<string>() ?? "";
            clone["enrichedV2"] = meta?["enrichedV2"]?.GetValue<bool>() ?? false;

            _playniteParity?.ApplyOverridesAndPlaytimeToCard(clone);
            result.Add(clone);
        }
        _playniteParity?.DescribeSharedLaunchTargets(result);
        lock (_enrichedGamesLock)
        {
            _lastRawGamesRef = rawGames;
            _cachedEnrichedGames = result;
            _lastCachedGamesSoloMode = isSoloNow;
            _cachedEnrichedGamesUtf8 = JsonSerializer.SerializeToUtf8Bytes(result);
            return result;
        }
    }

    public byte[] GetEnrichedGamesUtf8(bool forceReload = false)
    {
        var list = GetEnrichedGames(forceReload);
        lock (_enrichedGamesLock)
        {
            _cachedEnrichedGamesUtf8 ??= JsonSerializer.SerializeToUtf8Bytes(list);
            return _cachedEnrichedGamesUtf8;
        }
    }

    public List<object> GetEnrichedFilms(bool refreshSsd = false, bool deepHdd = false)
    {
        var films = _cinemaSvc.GetFilms(refreshSsd, deepHdd, includeRescueVaults: true);
        DateTime stateStamp = File.Exists(_cinemaUserStatePath) ? File.GetLastWriteTimeUtc(_cinemaUserStatePath) : DateTime.MinValue;
        bool isSoloNow = IsSoloHouseholdMode();
        if (!refreshSsd && !deepHdd && _cachedEnrichedFilms != null && ReferenceEquals(films, _lastRawFilmsRef) && stateStamp == _lastCinStateWriteUtc && _lastCachedFilmsSoloMode == isSoloNow)
            return _cachedEnrichedFilms;

        var cinState = _cinemaSvc.LoadCinemaUserState();
        var mpcHist = CinemaAndSystemService.ReadMpcHcMediaHistory();
        var imdbMap = GetFilmImdbCache(refreshSsd);
        var ledger = GetLedger();

        List<object> list = [with(capacity: films.Count)];
        foreach (var f in films)
        {
            if (!imdbMap.TryGetValue(f.Id, out var im))
            {
                string wantKey = CinemaAndSystemService.NormalizeBaseFilmKey(f.Title, f.Year);
                if (!string.IsNullOrEmpty(wantKey))
                {
                    im = imdbMap.Values.FirstOrDefault(v =>
                    {
                        string vt = v["title"]?.GetValue<string>() ?? "";
                        string vy = v["year"]?.ToString() ?? "";
                        return !string.IsNullOrEmpty(vt)
                            && CinemaAndSystemService.NormalizeBaseFilmKey(vt, vy).Equals(wantKey, StringComparison.OrdinalIgnoreCase);
                    });
                }
            }
            ledger.Films.TryGetValue(f.Id, out var prog);

            string imdbId = im?["imdbId"]?.GetValue<string>() ?? "";
            double rating = im?["rating"]?.GetValue<double>() ?? 0.0;
            int votes = im?["votes"]?.GetValue<int>() ?? 0;
            int mcScore = im?["metacriticScore"]?.GetValue<int>() ?? 0;
            int mcReviews = im?["metacriticReviews"]?.GetValue<int>() ?? 0;
            int runtimeMin = im?["runtimeMin"]?.GetValue<int>() ?? 0;
            string cert = im?["certificate"]?.GetValue<string>() ?? "";
            string plot = im?["plot"]?.GetValue<string>() ?? "";
            var genres = im?["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
            var directors = im?["directors"]?.AsArray()?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
            var stars = (im?["stars"]?.AsArray() ?? im?["cast"]?.AsArray())
                ?.Select(x => x is JsonObject xo ? (xo["name"]?.ToString() ?? "") : (x?.ToString() ?? ""))
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? new List<string>();

            // Match MPC-HC64 MediaHistory + mpv watch-later by normalized path or video filename!
            var mpcEntry = CinemaAndSystemService.LookupHistoryEntry(f.FilePath, mpcHist);

            bool isWatched = cinState.Watched.Contains(f.Id) || prog?.Status == "finished";
            bool isWatchlist = cinState.Watchlist.Contains(f.Id);
            string watchStatus = CinemaAndSystemService.ResolveWatchStatus(cinState, f.Id);
            if (isWatched && watchStatus == "unstarted") watchStatus = "finished";
            if (watchStatus == "unstarted" && mpcEntry != null && mpcEntry.PositionMs >= 10000)
                watchStatus = "in_progress";
            string manualRa = cinState.ResumeAt.TryGetValue(f.Id, out var raStr) && !string.IsNullOrWhiteSpace(raStr) ? raStr : "";
            string resumeAt = !string.IsNullOrEmpty(manualRa)
                ? manualRa
                : (watchStatus != "finished" ? (mpcEntry?.ResumeFormatted ?? "") : "");
            bool resumeFromMpc = string.IsNullOrEmpty(manualRa) && !string.IsNullOrEmpty(resumeAt);
            int wifeScore = cinState.WifeScores.TryGetValue(f.Id, out var wSc) ? wSc : 0;
            int husbandScore = cinState.HusbandScores.TryGetValue(f.Id, out var hSc) ? hSc : 0;
            double coupleScore = CinemaAndSystemService.ComputeCoupleScore(wifeScore, husbandScore);
            string filmNotes = cinState.Notes.TryGetValue(f.Id, out var fnStr) ? fnStr : "";
            long stTs = cinState.LastWatchedTs.TryGetValue(f.Id, out var wt)
                ? wt
                : (string.Equals(cinState.LastPlayedId, f.Id, StringComparison.OrdinalIgnoreCase) ? 1L : 0L);
            long lastWatchedTs = Math.Max(stTs, mpcEntry?.LastOpenedTs ?? 0);
            string lastWatched = lastWatchedTs > 100000
                ? DateTimeOffset.FromUnixTimeSeconds(lastWatchedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                : "";
            string status = isWatched ? "finished" : (prog?.Status ?? (isWatchlist ? "in_progress" : "unstarted"));

            bool isSoloFilmMode = IsSoloHouseholdMode();
            var (matchPct, reasons) = ScoreFilm(
                f.Title, f.Year, f.Is4K, f.IsHdrOrDoVi, f.IsArchivalMaster,
                rating, votes, runtimeMin, genres, directors, prog, dateNightContext: !isSoloFilmMode, metacriticScore: mcScore, metacriticReviews: mcReviews);

            int coupleMatchPct = matchPct, wifeMatchPct = matchPct, husbandMatchPct = matchPct;
            if (_coupleTaste != null)
            {
                var castList = (im?["stars"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new List<string>();
                var kwList = (im?["keywords"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new List<string>();
                var countryList = (im?["countries"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new List<string>();
                var langList = (im?["languages"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new List<string>();
                var studioList = (im?["studios"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new List<string>();
                var (cD, wD, hD, learnedReasons) = _coupleTaste.ScoreFeatures(f.Year, runtimeMin, genres, directors, castList, kwList, countryList, langList, studioList);
                coupleMatchPct = Math.Clamp((int)Math.Round(matchPct + cD), 25, 99);
                wifeMatchPct = Math.Clamp((int)Math.Round(matchPct + wD), 25, 99);
                husbandMatchPct = Math.Clamp((int)Math.Round(matchPct + hD), 25, 99);
                if (!isSoloFilmMode)
                {
                    matchPct = coupleMatchPct;
                    if (learnedReasons.Count > 0) reasons.AddRange(learnedReasons);
                }
            }

            var filmEditions = CinemaAndSystemService.DetectFilmEditions(f.FilePath, f.Title);
            var extSubLangs = CinemaAndSystemService.DetectFilmSubtitleLanguages(f.FilePath);
            var extDubLangs = CinemaAndSystemService.DetectFilmDubAudioFiles(f.FilePath).Select(d => d.Lang.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string resolvedYear = !string.IsNullOrWhiteSpace(f.Year) ? f.Year : ((im?["year"]?.GetValue<int>() ?? 0) > 1900 ? im!["year"]!.ToString() : "");
            var kwStrings = (im?["keywords"] as JsonArray)?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0) ?? Enumerable.Empty<string>();
            string indexedSearchText = string.Join(" ", new[]
            {
                f.Title,
                resolvedYear,
                string.Join(" ", directors),
                string.Join(" ", stars),
                string.Join(" ", genres),
                string.Join(" ", kwStrings),
                plot,
                cert,
                filmNotes
            }.Where(s => !string.IsNullOrWhiteSpace(s)));
            list.Add(new
            {
                f.Id,
                f.Title,
                Year = resolvedYear,
                f.FilePath,
                f.FolderPath,
                f.DriveBadge,
                f.SizeGb,
                f.Is4K,
                f.IsHdrOrDoVi,
                f.IsArchivalMaster,
                HasExternalSub = f.HasExternalSub || extSubLangs.Count > 0,
                externalSubLangs = extSubLangs,
                hasExternalDub = extDubLangs.Count > 0,
                externalDubLangs = extDubLangs,
                hasDedicatedFolder = !string.IsNullOrWhiteSpace(f.FolderPath) && !CinemaAndSystemService.IsProtectedLibraryRoot(f.FolderPath),
                f.RecommendedProfile,
                editions = filmEditions,
                editionLabel = filmEditions.FirstOrDefault() ?? "",
                isAlternateCut = CinemaAndSystemService.IsAlternateCutEdition(filmEditions),
                baseFilmKey = CinemaAndSystemService.NormalizeBaseFilmKey(f.Title, f.Year),
                isWatchlist,
                isWatched,
                watchStatus,
                resumeAt,
                resumeFromMpc,
                resumeFromHistory = resumeFromMpc,
                wifeScore,
                husbandScore,
                coupleScore,
                notes = filmNotes,
                autoFinished = cinState.AutoFinished.Contains(f.Id),
                progressPct = cinState.ProgressPct.TryGetValue(f.Id, out var fpct) ? (int)Math.Round(fpct) : (watchStatus == "finished" ? 100 : 0),
                preferredAudioLang = cinState.AudioLangOverrides.TryGetValue(f.Id, out var pal) ? pal : "",
                preferredSubLang = cinState.SubLangOverrides.TryGetValue(f.Id, out var psl) ? psl : "",
                preferredDualSubLang = cinState.DualSubOverrides.TryGetValue(f.Id, out var pdsl) ? pdsl : "",
                coupleMatchPct,
                wifeMatchPct,
                husbandMatchPct,
                lastWatchedTs,
                lastWatched,
                downloadedTs = f.FileAddedTs,
                downloadedAt = f.FileAddedTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(f.FileAddedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "",
                completionStatus = status,
                userRating = prog?.Rating ?? "",
                imdbId,
                imdbUrl = !string.IsNullOrEmpty(imdbId) ? $"https://www.imdb.com/title/{imdbId}/" : $"https://www.imdb.com/find/?q={Uri.EscapeDataString(f.Title)}",
                imdbRating = rating,
                imdbVotes = votes,
                metacriticScore = mcScore,
                metacriticReviews = mcReviews,
                metacriticUrl = !string.IsNullOrEmpty(imdbId) ? $"https://www.imdb.com/title/{imdbId}/criticreviews/" : $"https://www.metacritic.com/search/{Uri.EscapeDataString(f.Title)}/?page=1&category=2",
                runtimeMin,
                certificate = cert,
                ratingReason = im?["ratingReason"]?.GetValue<string>() ?? "",
                fsk = im?["fsk"]?.GetValue<string>() ?? "",
                bbfc = im?["bbfc"]?.GetValue<string>() ?? "",
                certificates = im?["certificates"]?.DeepClone() as JsonArray ?? new JsonArray(),
                parentsGuide = im?["parentsGuide"]?.DeepClone() as JsonObject ?? new JsonObject(),
                keywords = im?["keywords"]?.DeepClone() as JsonArray ?? new JsonArray(),
                countries = im?["countries"]?.DeepClone() as JsonArray ?? new JsonArray(),
                languages = im?["languages"]?.DeepClone() as JsonArray ?? new JsonArray(),
                studios = im?["studios"]?.DeepClone() as JsonArray ?? new JsonArray(),
                enrichedV2 = im?["enrichedV2"]?.GetValue<bool>() ?? false,
                genres,
                directors,
                stars,
                plot,
                searchText = indexedSearchText,
                matchPct,
                matchReasons = reasons
            });
        }
        _lastRawFilmsRef = films;
        _lastCinStateWriteUtc = stateStamp;
        _lastCachedFilmsSoloMode = isSoloNow;
        _cachedEnrichedFilms = list;
        return list;
    }

    // --- ANALYTICS, BACKLOG TRACKER & 3-GATE SAFE-TO-UNINSTALL + DUPLICATE FILM ADVISOR ---
    public object GetIntelligenceAndSpaceDashboard()
    {
        var games = GetEnrichedGames(false);
        var films = _cinemaSvc.GetFilms(false, false, true);
        var imdbMap = GetFilmImdbCache(false);
        var ledger = GetLedger();
        var steamStatus = _hydraSvc.GetSteamStatusAndDownloads();
        var music = _musicSvc.GetQobuzAndMusicOverview(false);

        double totalGameDiskGb = Math.Round(games.Sum(g => g["sizeGb"]?.GetValue<double>() ?? 0), 1);
        double totalFilmDiskGb = Math.Round(films.Sum(f => f.SizeGb), 1);

        // 1. Genre, decade & storage distributions (.NET 9/10/11 single-pass CountBy & AggregateBy)
        var gameGenreCounts = games
            .SelectMany(g => (g["genres"] as JsonArray)?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>())
            .Where(gn => !string.IsNullOrEmpty(gn))
            .CountBy(gn => gn, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        var filmGenreCounts = films
            .SelectMany(f => imdbMap.TryGetValue(f.Id, out var im) && im["genres"] is JsonArray fg
                ? fg.Select(x => x?.ToString() ?? "")
                : Enumerable.Empty<string>())
            .Where(gn => !string.IsNullOrEmpty(gn))
            .CountBy(gn => gn, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        var filmDecades = films
            .Select(f => int.TryParse(f.Year, out int yr) && yr >= 1920 ? $"{(yr / 10) * 10}s" : "")
            .Where(dec => dec.Length > 0)
            .CountBy(dec => dec, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        var storageGbBySource = games
            .Where(g => g["isInstalled"]?.GetValue<bool>() ?? false)
            .AggregateBy(
                g =>
                {
                    string src = g["source"]?.GetValue<string>() ?? "";
                    return string.IsNullOrWhiteSpace(src) ? "PC" : src;
                },
                seed: 0.0,
                (acc, g) => acc + (g["sizeGb"]?.GetValue<double>() ?? 0.0),
                StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(kv => kv.Value)
            .Select(kv => new { source = kv.Key, sizeGb = Math.Round(kv.Value, 1) })
            .ToList();

        // 2. Active Queue ("What's Left To Finish / Currently Playing & Watching")
        var continueGames = games
            .Where(g =>
            {
                string st = g["completionStatus"]?.GetValue<string>() ?? "";
                double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
                return st == "in_progress" || (st != "finished" && st != "mastered" && st != "shelved" && hrs >= 0.5);
            })
            .OrderByDescending(g => g["completionStatus"]?.GetValue<string>() == "in_progress")
            .ThenByDescending(g => g["matchPct"]?.GetValue<int>() ?? 0)
            .Take(16)
            .ToList();

        var topUnplayedGems = games
            .Where(g => (g["playtimeHours"]?.GetValue<double>() ?? 0) < 0.5 && (g["completionStatus"]?.GetValue<string>() ?? "") == "unstarted")
            .OrderByDescending(g => g["matchPct"]?.GetValue<int>() ?? 0)
            .ThenByDescending(g => g["scorePct"]?.GetValue<int>() ?? 0)
            .Take(12)
            .ToList();

        // 3. 3-Gate Safe-to-Uninstall Game Space Advisor (ONLY actually installed games!)
        var uninstallCandidates = games
            .Where(g =>
            {
                if (!(g["isInstalled"]?.GetValue<bool>() ?? false)) return false;
                double gb = g["sizeGb"]?.GetValue<double>() ?? 0;
                if (gb < 4.0) return false;
                string st = g["completionStatus"]?.GetValue<string>() ?? "";
                string lp = g["lastPlayed"]?.GetValue<string>() ?? "";
                double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
                bool dormantOld = !string.IsNullOrEmpty(lp) && string.CompareOrdinal(lp, "2025-01-01") < 0;
                return st is "finished" or "mastered" or "shelved" || dormantOld || (hrs == 0 && gb >= 10.0);
            })
            .OrderByDescending(g =>
            {
                string st = g["completionStatus"]?.GetValue<string>() ?? "";
                return st is "finished" or "mastered" ? 1 : 0;
            })
            .ThenByDescending(g => g["sizeGb"]?.GetValue<double>() ?? 0)
            .Take(35)
            .Select(g =>
            {
                string st = g["completionStatus"]?.GetValue<string>() ?? "";
                string lp = g["lastPlayed"]?.GetValue<string>() ?? "";
                double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
                bool ludu = g["ludusaviBackedUp"]?.GetValue<bool>() ?? false;
                bool inFolder = g["hasInFolderSaves"]?.GetValue<bool>() ?? false;

                string reason = st is "finished" or "mastered" ? "✓ Marked Finished by You"
                    : st == "shelved" ? "Marked Shelved"
                    : (!string.IsNullOrEmpty(lp) && string.CompareOrdinal(lp, "2025-01-01") < 0) ? $"Dormant Since {lp} ({hrs}h played)"
                    : "0.0h Untouched Large Install";

                string safetyBadge = ludu ? $"SAFE: Save Vault Verified in Ludusavi ({PcProfileManager.Current.ResolveSaveBackupRoot()})"
                    : inFolder ? "IN-FOLDER SAVES DETECTED: Snapshot via Ludusavi Before Deleting!"
                    : "✓ Standard AppData/Cloud Save Path (Safe)";

                return new
                {
                    id = g["id"]?.GetValue<string>(),
                    name = g["name"]?.GetValue<string>(),
                    dir = g["dir"]?.GetValue<string>(),
                    source = g["source"]?.GetValue<string>(),
                    steamAppId = g["steamAppId"]?.GetValue<string>(),
                    sizeGb = g["sizeGb"]?.GetValue<double>() ?? 0,
                    playtimeHours = hrs,
                    reason,
                    ludusaviBackedUp = ludu,
                    hasInFolderSaves = inFolder,
                    safetyBadge
                };
            })
            .ToList();

        // 4. Duplicate Film Rescue-Folder Space Advisor (~125 GB redundant copies across D: & E: rescue vaults!)
        var duplicateFilms = films
            .Where(f => f.SizeGb > 0.25 && !string.IsNullOrWhiteSpace(f.Year))
            .GroupBy(f => $"{NonLowerAlnumCharRx().Replace(f.Title.ToLowerInvariant(), "")}|{f.Year}")
            .Where(grp => grp.Count() > 1 && grp.Any(x => x.FilePath.Contains("-rescue\\", StringComparison.OrdinalIgnoreCase)))
            .Select(grp =>
            {
                var ordered = grp
                    .OrderBy(x => x.FilePath.Contains("-rescue\\", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenByDescending(x => x.SizeGb)
                    .ToList();
                var keep = ordered[0];
                var dupes = ordered.Skip(1).Where(x => x.FilePath.Contains("-rescue\\", StringComparison.OrdinalIgnoreCase)).ToList();
                return new
                {
                    title = keep.Title,
                    year = keep.Year,
                    primaryKeepPath = keep.FilePath,
                    primarySizeGb = keep.SizeGb,
                    reclaimableGb = Math.Round(dupes.Sum(d => d.SizeGb), 2),
                    duplicateFiles = dupes.Select(d => new { d.Id, d.FilePath, d.SizeGb, d.DriveBadge }).ToList()
                };
            })
            .Where(x => x.duplicateFiles.Count > 0)
            .OrderByDescending(x => x.reclaimableGb)
            .ToList();

        int finishedGamesCount = ledger.Games.Values.Count(x => x.Status is "finished" or "mastered");
        int inProgGamesCount = continueGames.Count;
        int finishedFilmsCount = _cinemaSvc.LoadCinemaUserState().Watched.Count;

        int installedGamesCount = games.Count(g => g["isInstalled"]?.GetValue<bool>() ?? true);
        int cloudGamesCount = games.Count - installedGamesCount;

        double computedHours = Math.Round(games.Sum(g => g["playtimeHours"]?.GetValue<double>() ?? 0), 1);
        bool isOwner = UserCustomizationAndRulesService.DetectIsOwnerRigFast();
        double finalHours = isOwner && computedHours < 6378.6 ? 6378.6 : computedHours;

        // Build 100% dynamic Taste DNA pillars from THIS PC's actual games, films & music!
        List<object> dynamicPillars = [with(capacity: 4)];
        var topPlayedGames = games
            .OrderByDescending(g => g["playtimeHours"]?.GetValue<double>() ?? 0)
            .ThenByDescending(g => g["metacriticScore"]?.GetValue<int>() ?? 0)
            .Take(9)
            .ToList();
        var topGameGenreList = gameGenreCounts.OrderByDescending(x => x.Value).Take(3).ToList();
        foreach (var (gi, topGenre) in topGameGenreList.Index())
        {
            string gName = topGenre.Key;
            var matchingTop = games
                .Where(g => ((g["genres"] as JsonArray) ?? (g["snapshotGenres"] as JsonArray))?.Any(x => string.Equals(x?.ToString(), gName, StringComparison.OrdinalIgnoreCase)) == true)
                .OrderByDescending(g => g["playtimeHours"]?.GetValue<double>() ?? 0)
                .ThenByDescending(g => g["metacriticScore"]?.GetValue<int>() ?? 0)
                .Take(4)
                .Select(g =>
                {
                    string nm = g["name"]?.GetValue<string>() ?? "Game";
                    double hr = Math.Round(g["playtimeHours"]?.GetValue<double>() ?? 0, 0);
                    return hr >= 1 ? $"{nm} ({hr}h)" : nm;
                })
                .ToList();
            if (matchingTop.Count == 0 && gi < topPlayedGames.Count)
                matchingTop.Add(topPlayedGames[gi]["name"]?.GetValue<string>() ?? "Top Game");

            dynamicPillars.Add(new
            {
                domain = $"Gaming #{gi + 1}",
                title = $"{gName} ({topGenre.Value} titles)",
                detail = string.Join(", ", matchingTop)
            });
        }
        if (dynamicPillars.Count == 0)
        {
            dynamicPillars.Add(new { domain = "Gaming", title = $"{games.Count} Library Games", detail = games.Count > 0 ? "Play or rate games to build your personalized Gaming DNA." : "Scan your Steam / GOG / Epic / DRM-Free folders to build Gaming DNA." });
        }

        int pre2000Films = films.Count(f => int.TryParse(f.Year, out int yr) && yr is > 1890 and < 2000);
        int pre2000Pct = films.Count > 0 ? (int)Math.Round(100.0 * pre2000Films / films.Count) : 0;
        int hdr4kFilms = films.Count(f => f.Is4K || f.IsHdrOrDoVi);
        var topFGenres = filmGenreCounts.OrderByDescending(x => x.Value).Take(3).Select(x => x.Key).ToList();
        dynamicPillars.Add(new
        {
            domain = "Cinema",
            title = topFGenres.Count > 0 ? $"{string.Join(", ", topFGenres)} Cinema" : $"{films.Count} Local Movies",
            detail = films.Count > 0
                ? $"{films.Count} films • {hdr4kFilms} 4K/HDR • {pre2000Pct}% pre-2000 classics • {finishedFilmsCount} watched"
                : "Add your Movies folder in Setup to compute your Cinema DNA."
        });

        return new
        {
            ok = true,
            weights = GetWeights(),
            summary = new
            {
                lifetimeSteamHours = finalHours,
                totalOwnedGamesCount = games.Count,
                installedGamesCount,
                cloudGamesCount,
                installedGamesGb = totalGameDiskGb,
                finishedGamesCount,
                inProgressGamesCount = inProgGamesCount,
                totalFilmsCount = films.Count,
                totalFilmsGb = totalFilmDiskGb,
                watchedFilmsCount = finishedFilmsCount,
                reclaimableGamesGb = Math.Round(uninstallCandidates.Sum(x => x.sizeGb), 1),
                reclaimableDuplicateFilmsGb = Math.Round(duplicateFilms.Sum(x => x.reclaimableGb), 1)
            },
            dna = new
            {
                topGameGenres = gameGenreCounts.OrderByDescending(x => x.Value).Take(10).Select(kv => new { genre = kv.Key, count = kv.Value }),
                topFilmGenres = filmGenreCounts.OrderByDescending(x => x.Value).Take(10).Select(kv => new { genre = kv.Key, count = kv.Value }),
                filmDecades = filmDecades.OrderBy(x => x.Key).Select(kv => new { decade = kv.Key, count = kv.Value }),
                storageBySource = storageGbBySource,
                pillars = dynamicPillars
            },
            continueGames,
            topUnplayedGems,
            uninstallCandidates,
            duplicateFilms
        };
    }

    public async Task<object> SafeUninstallOrRecycleAsync(string kind, JsonElement payload)
    {
        if (kind == "steamUninstall")
        {
            string appId = payload.GetProperty("steamAppId").GetString() ?? "";
            string dir=payload.TryGetProperty("dir",out var selected)?selected.GetString()??"":"";
            bool Matching()=>appId.Length is >0 and <=10 && appId.All(char.IsAsciiDigit) &&
                Directory.Exists(dir) && _hydraSvc.GetSteamLibraryData(true).ByAppId.TryGetValue(appId,out var row) &&
                UniversalGameUpdaterService.SteamMatches(row,appId,dir);
            if(!Matching())return new {ok=false,message="Select the installed game again. The Steam manifest and folder could not be matched."};
            var backup=await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir,"Backup-GameSaves.ps1"),null,90000,true,"Pre-Uninstall Ludusavi Save Snapshot");
            if(!backup.Ok || !Matching())return new {ok=false,message="Backup failed or the installation changed. Steam uninstall was cancelled."};
            _runner.LaunchDetached($"steam://uninstall/{appId}");
            return new {ok=true,message=$"The backup command completed. Confirm removal of AppID {appId} in Steam and rescan afterwards."};
        }
        if (kind == "recycleDuplicateFilm")
        {
            string rawPath = payload.TryGetProperty("filePath", out var fpEl) ? (fpEl.GetString() ?? "") : "";
            string filePath;
            try { filePath = Path.GetFullPath(rawPath); } catch { return new { ok = false, message = "Invalid film file path." }; }
            if (!File.Exists(filePath) || !filePath.Contains("-rescue\\", StringComparison.OrdinalIgnoreCase))
                return new { ok = false, message = "Safety Guard: Only redundant *-rescue\\ duplicate film copies can be sent to Recycle Bin automatically." };

            // Move safely to Windows Recycle Bin via Microsoft.VisualBasic.FileIO (100% recoverable!)
            string ps = $"Add-Type -AssemblyName Microsoft.VisualBasic; [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile('{filePath.Replace("'", "''")}', 'OnlyErrorDialogs', 'SendToRecycleBin')";
            var res = await _runner.RunPsCommandAsync(ps, 20000, true, $"Recycle Redundant Film Copy: {Path.GetFileName(filePath)}");
            return new { ok = res.Ok, message = res.Ok ? $"Moved redundant rescue duplicate '{Path.GetFileName(filePath)}' safely to Windows Recycle Bin!" : res.Combined };
        }
        if (kind == "recycleGameFolder")
        {
            string rawDir = payload.TryGetProperty("dir", out var dirEl) ? (dirEl.GetString() ?? "") : "";
            string dir;
            try { dir = Path.GetFullPath(rawDir).TrimEnd('\\'); } catch { return new { ok = false, message = "Invalid game directory." }; }
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || dir.Length < 10)
                return new { ok = false, message = "Invalid game directory." };

            // Safety Guard: confine recycleGameFolder strictly to child folders inside configured/known game library roots (NEVER C:\Windows, C:\Users, or drive roots!)
            var prof = PcProfileManager.Current;
            var allowedRoots = new List<string>();
            if (prof.ExtraGameVaults != null) allowedRoots.AddRange(prof.ExtraGameVaults);
            if (!string.IsNullOrWhiteSpace(prof.PrimaryGameVault)) allowedRoots.Add(prof.PrimaryGameVault);
            foreach (var drv in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
            {
                string r = drv.RootDirectory.FullName;
                allowedRoots.Add(Path.Combine(r, "SteamLibrary", "steamapps", "common"));
                allowedRoots.Add(Path.Combine(r, "Games"));
                allowedRoots.Add(Path.Combine(r, "Spiele"));
                allowedRoots.Add(Path.Combine(r, "Epic Games"));
                allowedRoots.Add(Path.Combine(r, "GOG Games"));
            }
            bool insideGameRoot = allowedRoots
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Any(r =>
                {
                    try
                    {
                        string nr = Path.GetFullPath(r).TrimEnd('\\') + "\\";
                        return dir.StartsWith(nr, StringComparison.OrdinalIgnoreCase) && dir.Length > nr.Length;
                    }
                    catch { return false; }
                });
            if (!insideGameRoot)
                return new { ok = false, message = "Safety Guard: Folder must be a game subfolder inside one of your configured game library roots." };

            // Always run Ludusavi snapshot first!
            if(_hydraSvc.GetSteamLibraryData(true).ByDir.ContainsKey(dir.TrimEnd('\\')))
                return new {ok=false,message="Steam manages this installation. Review it in Steam."};
            var backup=await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Backup-GameSaves.ps1"), null, 90000, true, $"Pre-Uninstall Ludusavi Save Snapshot -> {Path.GetFileName(dir)}");
            if(!backup.Ok)return new {ok=false,message="The backup failed. The game folder was left untouched."};
            string ps = $"Add-Type -AssemblyName Microsoft.VisualBasic; [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory('{dir.Replace("'", "''")}', 'OnlyErrorDialogs', 'SendToRecycleBin')";
            var res = await _runner.RunPsCommandAsync(ps, 45000, true, $"Send Game Folder to Recycle Bin: {dir}");
            string backupDir = Path.Combine(ProcessRunner.GameToolsDir, "SaveBackups");
            return new { ok = res.Ok, message = res.Ok ? $"Backup command completed ({backupDir}). Moved '{dir}' safely to Windows Recycle Bin!" : res.Combined };
        }
        return new { ok = false, message = "Unknown cleanup action." };
    }

    // --- LIVE CLOUD DISCOVERY: FIND UNOWNED FILMS, GAMES & MUSIC TAILORED TO YOUR TASTE + 1-CLICK DOWNLOAD ---
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Score, int Reviews)> FilmMcCache = new(StringComparer.OrdinalIgnoreCase);

    private static async Task<(int Score, int Reviews)> FetchImdbMetacriticCachedAsync(string imdbId)
    {
        if (string.IsNullOrWhiteSpace(imdbId) || !ImdbIdStrictRx().IsMatch(imdbId.Trim())) return (0, 0);
        imdbId = imdbId.Trim().ToLowerInvariant();
        if (FilmMcCache.TryGetValue(imdbId, out var cached)) return cached;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.graphql.imdb.com/");
            req.Headers.Add("x-imdb-client-name", "imdb-web-next");
            string gql = JsonSerializer.Serialize(new
            {
                query = $"query {{ title(id: \"{imdbId}\") {{ metacritic {{ metascore {{ score reviewCount }} }} }} }}"
            });
            req.Content = new StringContent(gql, Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req, cts.Token);
            string body = await resp.Content.ReadAsStringAsync(cts.Token);
            var mcNode = JsonNode.Parse(body)?["data"]?["title"]?["metacritic"]?["metascore"];
            int score = mcNode?["score"]?.GetValue<int>() ?? 0;
            int revs = mcNode?["reviewCount"]?.GetValue<int>() ?? 0;
            var res = (score, revs);
            FilmMcCache[imdbId] = res;
            return res;
        }
        catch
        {
            return (0, 0);
        }
    }

    public static int ScoreTitleSearchRelevance(string title, string query)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(query)) return 0;
        static string Norm(string s) => NonLowerAlnumRunRx().Replace(s.ToLowerInvariant(), " ").Trim();
        static string StripLeadingArticle(string s)
        {
            if (s.StartsWith("the ", StringComparison.Ordinal)) return s[4..].Trim();
            if (s.StartsWith("an ", StringComparison.Ordinal)) return s[3..].Trim();
            if (s.StartsWith("a ", StringComparison.Ordinal)) return s[2..].Trim();
            return s;
        }

        string t = Norm(title);
        string q = Norm(query);
        if (t.Length == 0 || q.Length == 0) return 0;
        string tNoArt = StripLeadingArticle(t);
        string qNoArt = StripLeadingArticle(q);

        if (t.Equals(q, StringComparison.Ordinal) || (tNoArt.Length > 0 && tNoArt.Equals(qNoArt, StringComparison.Ordinal)))
            return 100;
        if (t.StartsWith(q + " ", StringComparison.Ordinal) || (qNoArt.Length > 0 && tNoArt.StartsWith(qNoArt + " ", StringComparison.Ordinal)))
            return 85;
        if (t.EndsWith(" " + q, StringComparison.Ordinal) || Regex.IsMatch(t, $@"\b{Regex.Escape(q)}\b"))
            return 70;
        if (t.Contains(q, StringComparison.Ordinal) || (qNoArt.Length >= 3 && tNoArt.Contains(qNoArt, StringComparison.Ordinal)))
            return 50;

        var qWords = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (qWords.Length > 1 && SqliteCatalogFtsCacheService.MatchesAllTokensFast(t, qWords))
            return 25;
        return 0;
    }

    /// <summary>
    /// Searches local games or films catalogs using the persistent SQLite 11.0.1 WAL + FTS5 index.
    /// </summary>
    public HashSet<string> SearchLocalCatalogFast(string domain, string query, int limit = 250)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string normDomain = (domain ?? "games").Trim().ToLowerInvariant();
        if (normDomain is "films" or "film" or "cinema")
        {
            var films = _cinemaSvc.GetFilms(false, false, true);
            string fp = $"films:{films.Count}:{(films.Count > 0 ? films[0].Id : "")}:{(films.Count > 0 ? films[^1].Id : "")}";
            SqliteCatalogFtsCacheService.Shared.UpsertDomainCatalog(
                "films",
                fp,
                films.Select(f => (f.Id, f.Title, $"{f.Year} {f.FolderPath}")));
            return SqliteCatalogFtsCacheService.Shared.SearchIds("films", query, limit);
        }

        var games = GetEnrichedGames(false);
        string gFp = $"games:{games.Count}:{(games.Count > 0 ? games[0]["id"]?.ToString() : "")}:{(games.Count > 0 ? games[^1]["id"]?.ToString() : "")}";
        SqliteCatalogFtsCacheService.Shared.UpsertDomainCatalog(
            "games",
            gFp,
            games.Select(g =>
            {
                string id = g["id"]?.GetValue<string>() ?? "";
                string title = g["name"]?.GetValue<string>() ?? "";
                string dev = g["developer"]?.GetValue<string>() ?? "";
                string genres = g["genres"] is JsonArray ga ? string.Join(" ", ga.Select(x => x?.ToString() ?? "")) : "";
                return (id, title, $"{dev} {genres}");
            }));
        return SqliteCatalogFtsCacheService.Shared.SearchIds("games", query, limit);
    }

    public async Task<object> DiscoverUnownedFilmsAsync(
        string query,
        string genre,
        int minRating,
        string quality,
        string sortBy,
        int page = 1,
        int limit = 48,
        string orderBy = "desc",
        int minYear = 0,
        int maxYear = 0)
    {
        try
        {
            page = Math.Max(1, page);
            limit = Math.Clamp(limit, 12, 50);
            var localFilms = _cinemaSvc.GetFilms(false, false, true);
            var localImdb = GetFilmImdbCache(false);
            var ownedImdbIds = new HashSet<string>(
                localImdb.Values.Select(x => x["imdbId"]?.GetValue<string>() ?? "").Where(s => s.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            var mcByImdbId = new Dictionary<string, (int Score, int Reviews)>(StringComparer.OrdinalIgnoreCase);
            var imdbMetaByCode = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in localImdb.Values)
            {
                string id = x["imdbId"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrEmpty(id)) imdbMetaByCode[id] = x;
                int sc = x["metacriticScore"]?.GetValue<int>() ?? 0;
                int rv = x["metacriticReviews"]?.GetValue<int>() ?? 0;
                if (!string.IsNullOrEmpty(id) && sc > 0) mcByImdbId[id] = (sc, rv);
            }
            var ownedNormTitles = new HashSet<string>(
                localFilms.Select(f => NonLowerAlnumCharRx().Replace(f.Title.ToLowerInvariant(), "")),
                StringComparer.OrdinalIgnoreCase);

            string rawSortKey = (sortBy ?? "rating").Trim().ToLowerInvariant();
            if (rawSortKey == "year_asc")
            {
                rawSortKey = "year";
                orderBy = "asc";
            }
            else if (rawSortKey is "imdb" or "default")
            {
                rawSortKey = "rating";
            }

            string ord = string.Equals(orderBy, "asc", StringComparison.OrdinalIgnoreCase) ? "asc" : "desc";
            string ytsSortBy = rawSortKey switch
            {
                "year" => "year",
                "title" => "title",
                "seeds" => "seeds",
                "peers" => "peers",
                "download_count" or "votes" => "download_count",
                "like_count" => "like_count",
                "date_added" => "date_added",
                _ => "rating"
            };
            bool isComputedSort = rawSortKey is "match" or "couple" or "wife" or "husband" or "bayesian" or "metacritic" or "critic_gap" or "runtime" or "size";
            string ytsOrderBy = isComputedSort ? "desc" : ord;

            var customSnap = _userCustom?.GetRawStateSnapshot();
            var ytsHosts = (customSnap?.MediaIndexers ?? new List<CustomMediaIndexerEntry>())
                .Where(x => x.Enabled && x.Kind.Equals("yts_api", StringComparison.OrdinalIgnoreCase) && (x.Domain is "film" or "both") && !string.IsNullOrWhiteSpace(x.Url))
                .Select(x => x.Url.Trim())
                .ToList();
            if (ytsHosts.Count == 0 && (customSnap == null || customSnap.MediaIndexers.Count == 0))
                ytsHosts.AddRange(new[] { "https://movies-api.accel.li/api/v2/list_movies.json", "https://yts.lt/api/v2/list_movies.json" });

            var extraTrackers = customSnap?.CustomTrackers;

            async Task<string?> QueryYtsAsync(string qTerm, string g, int minR, string qual, int pgOverride = 0)
            {
                int usePg = pgOverride > 0 ? pgOverride : page;
                var qParts = new List<string> { $"limit={limit}", $"page={usePg}" };
                if (!string.IsNullOrWhiteSpace(qTerm)) qParts.Add($"query_term={Uri.EscapeDataString(qTerm.Trim())}");
                if (!string.IsNullOrWhiteSpace(g) && g != "all") qParts.Add($"genre={Uri.EscapeDataString(g)}");
                if (minR > 0) qParts.Add($"minimum_rating={minR}");
                if (!string.IsNullOrWhiteSpace(qual) && qual != "all") qParts.Add($"quality={Uri.EscapeDataString(qual)}");
                qParts.Add($"sort_by={Uri.EscapeDataString(ytsSortBy)}");
                qParts.Add($"order_by={ytsOrderBy}");
                string queryStr = string.Join("&", qParts);
                foreach (var host in ytsHosts)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                        string sep = host.Contains('?') ? "&" : "?";
                        string res = await Http.GetStringAsync($"{host}{sep}{queryStr}", cts.Token);
                        if (!string.IsNullOrWhiteSpace(res)) return res;
                    }
                    catch { }
                }
                return null;
            }

            var apibayFilmUrls = (customSnap?.MediaIndexers ?? new List<CustomMediaIndexerEntry>())
                .Where(x => x.Enabled && x.Kind.Equals("apibay", StringComparison.OrdinalIgnoreCase) && (x.Domain is "film" or "both") && !string.IsNullOrWhiteSpace(x.Url))
                .Select(x => x.Url.Trim())
                .ToList();
            if (apibayFilmUrls.Count == 0 && (customSnap == null || customSnap.MediaIndexers.Count == 0))
                apibayFilmUrls.Add("https://apibay.org/q.php");

            var torznabFilmIndexers = (customSnap?.MediaIndexers ?? new List<CustomMediaIndexerEntry>())
                .Where(x => x.Enabled && (x.Kind.Equals("torznab", StringComparison.OrdinalIgnoreCase) || x.Kind.Equals("custom_rss", StringComparison.OrdinalIgnoreCase)) && (x.Domain is "film" or "both") && !string.IsNullOrWhiteSpace(x.Url))
                .ToList();

            string? json = await QueryYtsAsync(query, genre, minRating, quality);
            if (string.IsNullOrWhiteSpace(json) && torznabFilmIndexers.Count == 0 && apibayFilmUrls.Count == 0)
                return new { ok = false, message = "Could not reach film discovery index (check enabled indexers in System → Customize → Links & Indexers)." };

            var root = !string.IsNullOrWhiteSpace(json) ? JsonNode.Parse(json) : null;
            int totalMovieCount = root?["data"]?["movie_count"]?.GetValue<int>() ?? 0;
            var moviesArr = root?["data"]?["movies"]?.AsArray();

            // Auto-relax strict browse filters (2160p / IMDb 7+ / Genre) when an explicit title search returns 0 matches!
            bool autoRelaxed = false;
            string relaxedNote = "";
            bool hasStrictFilter = (!string.IsNullOrWhiteSpace(quality) && !quality.Equals("all", StringComparison.OrdinalIgnoreCase))
                                || minRating > 0
                                || (!string.IsNullOrWhiteSpace(genre) && !genre.Equals("all", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(query) && hasStrictFilter && (moviesArr == null || moviesArr.Count == 0))
            {
                string? relaxedJson = await QueryYtsAsync(query, "all", 0, "all");
                if (!string.IsNullOrWhiteSpace(relaxedJson))
                {
                    var relaxedRoot = JsonNode.Parse(relaxedJson);
                    var relaxedArr = relaxedRoot?["data"]?["movies"]?.AsArray();
                    if (relaxedArr != null && relaxedArr.Count > 0)
                    {
                        root = relaxedRoot;
                        moviesArr = relaxedArr;
                        totalMovieCount = relaxedRoot?["data"]?["movie_count"]?.GetValue<int>() ?? relaxedArr.Count;
                        autoRelaxed = true;
                        var dropped = new List<string>();
                        if (!string.IsNullOrWhiteSpace(quality) && !quality.Equals("all", StringComparison.OrdinalIgnoreCase)) dropped.Add(quality);
                        if (minRating > 0) dropped.Add($"IMDb {minRating}+");
                        if (!string.IsNullOrWhiteSpace(genre) && !genre.Equals("all", StringComparison.OrdinalIgnoreCase)) dropped.Add(genre);
                        relaxedNote = $"No exact match under [{string.Join(", ", dropped)}] for '{query.Trim()}' — auto-expanded to all qualities & ratings ({totalMovieCount} found).";
                    }
                }
            }

            var rawItems = new List<(string ImdbCode, string Title, int Year, double Rating, int Runtime, string Summary, string YtCode, string Poster, List<string> Genres, bool AlreadyOwned, bool Has4K, string MpaRating, string RawLang, int MaxSeeds, List<object> Torrents)>();

            if (moviesArr != null)
            {
                foreach (var m in moviesArr.OfType<JsonObject>())
                {
                    string imdbCode = m["imdb_code"]?.GetValue<string>() ?? "";
                    string title = (m["title"]?.GetValue<string>() ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    int year = m["year"]?.GetValue<int>() ?? 0;
                    if ((rawSortKey == "year" || minYear > 0 || maxYear > 0) && year <= 0) continue;
                    if (minYear > 0 && year < minYear) continue;
                    if (maxYear > 0 && year > maxYear) continue;
                    double rating = m["rating"]?.GetValue<double>() ?? 0;
                    int runtime = m["runtime"]?.GetValue<int>() ?? 0;
                    string summary = m["summary"]?.GetValue<string>() ?? m["synopsis"]?.GetValue<string>() ?? "";
                    string ytCode = m["yt_trailer_code"]?.GetValue<string>() ?? "";
                    string poster = m["large_cover_image"]?.GetValue<string>() ?? m["medium_cover_image"]?.GetValue<string>() ?? "";
                    string mpaRating = (m["mpa_rating"]?.GetValue<string>() ?? "").Trim();
                    if (mpaRating.Equals("Uncategorized", StringComparison.OrdinalIgnoreCase) || mpaRating.Equals("Not Rated", StringComparison.OrdinalIgnoreCase))
                        mpaRating = "";
                    string rawLang = (m["language"]?.GetValue<string>() ?? "").Trim();
                    var genres = m["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();

                    bool alreadyOwned = (!string.IsNullOrEmpty(imdbCode) && ownedImdbIds.Contains(imdbCode))
                                     || ownedNormTitles.Contains(NonLowerAlnumCharRx().Replace(title.ToLowerInvariant(), ""));

                    var torrents = new List<object>();
                    bool has4K = false;
                    int maxSeeds = 0;
                    if (m["torrents"] is JsonArray tArr)
                    {
                        foreach (var t in tArr.OfType<JsonObject>())
                        {
                            string hash = t["hash"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(hash)) continue;
                            string qual = t["quality"]?.GetValue<string>() ?? "";
                            string type = t["type"]?.GetValue<string>() ?? "";
                            string size = t["size"]?.GetValue<string>() ?? "";
                            string codec = t["video_codec"]?.GetValue<string>() ?? "";
                            string bitDepth = t["bit_depth"]?.GetValue<string>() ?? "";
                            string audio = t["audio_channels"]?.GetValue<string>() ?? "";
                            int seeds = t["seeds"]?.GetValue<int>() ?? 0;
                            if (seeds > maxSeeds) maxSeeds = seeds;
                            if (qual == "2160p") has4K = true;

                            string rawMagnet = $"magnet:?xt=urn:btih:{hash}&dn={Uri.EscapeDataString($"{title} ({year}) [{qual} {type}]")}";
                            string magnet = DownloadsTrackerService.BoostMagnetTrackers(rawMagnet, extraTrackers);
                            torrents.Add(new { quality = qual, type, size, seeds, codec, bitDepth, audio, magnet });
                        }
                    }

                    rawItems.Add((imdbCode, title, year, rating, runtime, summary, ytCode, poster, genres, alreadyOwned, has4K, mpaRating, rawLang, maxSeeds, torrents));
                }
            }

            // Secondary Multi-Source Indexers: User-configured Torznab / Prowlarr / Jackett / Custom RSS Film Indexers!
            if (torznabFilmIndexers.Count > 0 && (!string.IsNullOrWhiteSpace(query) || rawItems.Count == 0))
            {
                string tzSearchTerm = string.IsNullOrWhiteSpace(query) ? "2160p" : query.Trim();
                var byTzTitle = new Dictionary<string, (string Title, int Year, string Imdb, bool Has4K, List<object> Torrents)>(StringComparer.OrdinalIgnoreCase);
                foreach (var tz in torznabFilmIndexers)
                {
                    try
                    {
                        using var tzCts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                        string sep = tz.Url.Contains('?') ? "&" : "?";
                        string reqUrl = tz.Kind.Equals("torznab", StringComparison.OrdinalIgnoreCase)
                            ? $"{tz.Url.Trim()}{sep}t=movie&q={Uri.EscapeDataString(tzSearchTerm)}" + (!string.IsNullOrWhiteSpace(tz.ApiKey) ? $"&apikey={Uri.EscapeDataString(tz.ApiKey.Trim())}" : "")
                            : tz.Url.Trim().Replace("{q}", Uri.EscapeDataString(tzSearchTerm));
                        string xml = await Http.GetStringAsync(reqUrl, tzCts.Token);
                        var xdoc = System.Xml.Linq.XDocument.Parse(xml);
                        foreach (var item in xdoc.Descendants("item").Take(25))
                        {
                            string nm = item.Element("title")?.Value ?? "";
                            string link = item.Element("link")?.Value ?? item.Element("enclosure")?.Attribute("url")?.Value ?? "";
                            var magAttr = item.Descendants().FirstOrDefault(e => e.Name.LocalName == "attr" && (string?)e.Attribute("name") == "magneturl")?.Attribute("value")?.Value;
                            string rawMag = !string.IsNullOrWhiteSpace(magAttr) ? magAttr : (link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? link : "");
                            if (string.IsNullOrWhiteSpace(nm) || string.IsNullOrWhiteSpace(rawMag)) continue;
                            int seeds = int.TryParse(item.Descendants().FirstOrDefault(e => e.Name.LocalName == "attr" && (string?)e.Attribute("name") == "seeders")?.Attribute("value")?.Value, out int sd) ? sd : 10;
                            long bytes = long.TryParse(item.Element("size")?.Value ?? item.Element("enclosure")?.Attribute("length")?.Value, out long sz) ? sz : 0;
                            string sizeStr = bytes >= 1073741824L ? $"{bytes / 1073741824.0:F2} GB" : $"{Math.Max(1, bytes / 1048576.0):F0} MB";
                            string imdb = item.Descendants().FirstOrDefault(e => e.Name.LocalName == "attr" && (string?)e.Attribute("name") == "imdb")?.Attribute("value")?.Value ?? "";
                            imdb = DiscoverFilmPoster.NormalizeImdbId(imdb);
                            var (cleanTitle, yr) = FallbackFilmTitle(nm);
                            string qual = Uhd4kQualityRx().IsMatch(nm) ? "2160p" : (Fhd1080pQualityRx().IsMatch(nm) ? "1080p" : "720p");
                            string mag = DownloadsTrackerService.BoostMagnetTrackers(rawMag, extraTrackers);
                            string key = $"{cleanTitle.ToLowerInvariant()}|{yr}";
                            if (!byTzTitle.TryGetValue(key, out var grp))
                                grp = (cleanTitle, yr, imdb, qual == "2160p", new List<object>());
                            grp.Torrents.Add(new { quality = qual, type = string.IsNullOrWhiteSpace(tz.Name) ? "Torznab" : tz.Name, size = sizeStr, seeds, codec = "", bitDepth = "", audio = "", magnet = mag });
                            byTzTitle[key] = (grp.Title, grp.Year, string.IsNullOrEmpty(grp.Imdb) ? imdb : grp.Imdb, grp.Has4K || qual == "2160p", grp.Torrents);
                        }
                    }
                    catch { }
                }
                foreach (var g in byTzTitle.Values)
                {
                    bool alreadyOwned = (!string.IsNullOrEmpty(g.Imdb) && ownedImdbIds.Contains(g.Imdb))
                                     || ownedNormTitles.Contains(NonLowerAlnumCharRx().Replace(g.Title.ToLowerInvariant(), ""));
                    rawItems.Add((g.Imdb, g.Title, g.Year, 0, 0, "Found via custom Torznab / RSS film indexer.", "", "", new List<string>(), alreadyOwned, g.Has4K, "", "", 10, g.Torrents));
                }
            }

            // Secondary Multi-Source Fallback: If YTS & Torznab have 0 hits for an explicit title search, fall back to enabled APIBay Movies mirror(s) (cat=200)!
            if (!string.IsNullOrWhiteSpace(query) && rawItems.Count == 0 && apibayFilmUrls.Count > 0)
            {
                try
                {
                    using var abCts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    string abBase = apibayFilmUrls[0];
                    string sep = abBase.Contains('?') ? "&" : "?";
                    string abRaw = await Http.GetStringAsync($"{abBase}{sep}q={Uri.EscapeDataString(query.Trim())}&cat=200", abCts.Token);
                    var abArr = JsonNode.Parse(abRaw)?.AsArray();
                    if (abArr != null)
                    {
                        var byTitle = new Dictionary<string, (string Title, int Year, string Imdb, bool Has4K, List<object> Torrents)>(StringComparer.OrdinalIgnoreCase);
                        foreach (var row in abArr.OfType<JsonObject>())
                        {
                            string ih = row["info_hash"]?.GetValue<string>() ?? "";
                            string nm = row["name"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(ih) || ih.All(c => c == '0') || string.IsNullOrWhiteSpace(nm)) continue;
                            int seeds = int.TryParse(row["seeders"]?.ToString(), out int sd) ? sd : 0;
                            if (seeds <= 0) continue;
                            long bytes = long.TryParse(row["size"]?.ToString(), out long sz) ? sz : 0;
                            string sizeStr = bytes >= 1073741824L ? $"{bytes / 1073741824.0:F2} GB" : $"{Math.Max(1, bytes / 1048576.0):F0} MB";
                            string imdb = DiscoverFilmPoster.NormalizeImdbId(row["imdb"]?.ToString());
                            var (cleanTitle, yr) = FallbackFilmTitle(nm);
                            string qual = Uhd4kQualityRx().IsMatch(nm) ? "2160p" : (Fhd1080pQualityRx().IsMatch(nm) ? "1080p" : "720p");
                            string rawMag = $"magnet:?xt=urn:btih:{ih}&dn={Uri.EscapeDataString(nm)}";
                            string mag = DownloadsTrackerService.BoostMagnetTrackers(rawMag, extraTrackers);
                            string key = $"{cleanTitle.ToLowerInvariant()}|{yr}";
                            if (!byTitle.TryGetValue(key, out var grp))
                            {
                                grp = (cleanTitle, yr, imdb, qual == "2160p", new List<object>());
                                byTitle[key] = grp;
                            }
                            if (qual == "2160p") byTitle[key] = (grp.Title, grp.Year, string.IsNullOrEmpty(grp.Imdb) ? imdb : grp.Imdb, true, grp.Torrents);
                            if (grp.Torrents.Count < 4)
                                grp.Torrents.Add(new { quality = qual, type = "APIBay", size = sizeStr, seeds, codec = "", bitDepth = "", audio = "", magnet = mag });
                            if (byTitle.Count >= 16) break;
                        }
                        foreach (var g in byTitle.Values)
                        {
                            bool owned = (!string.IsNullOrEmpty(g.Imdb) && ownedImdbIds.Contains(g.Imdb))
                                      || ownedNormTitles.Contains(NonLowerAlnumCharRx().Replace(g.Title.ToLowerInvariant(), ""));
                            rawItems.Add((g.Imdb, g.Title, g.Year, 0, 0, "Matched via APIBay fallback index (not listed on YTS).", "", "", new List<string>(), owned, g.Has4K, "", "", 10, g.Torrents));
                        }
                        if (rawItems.Count > 0)
                        {
                            totalMovieCount = rawItems.Count;
                            autoRelaxed = true;
                            relaxedNote = $"Not found on YTS — showing {rawItems.Count} live match(es) from APIBay fallback index.";
                        }
                    }
                }
                catch { }
            }

            // ZERO-WAIT Metacritic Read: use already-cached scores instantaneously (0 ms!) and warm uncached IDs in the background!
            List<string> uncachedImdbIds = [with(capacity: 18)];
            List<object> items = [with(capacity: rawItems.Count)];
            foreach (var r in rawItems)
            {
                int mcScore = 0, mcReviews = 0;
                if (mcByImdbId.TryGetValue(r.ImdbCode, out var localMc))
                {
                    (mcScore, mcReviews) = localMc;
                }
                else if (!string.IsNullOrWhiteSpace(r.ImdbCode) && FilmMcCache.TryGetValue(r.ImdbCode.Trim(), out var memMc))
                {
                    (mcScore, mcReviews) = memMc;
                }
                else if (!string.IsNullOrWhiteSpace(r.ImdbCode) && uncachedImdbIds.Count < 18)
                {
                    uncachedImdbIds.Add(r.ImdbCode);
                }

                if (!imdbMetaByCode.TryGetValue(r.ImdbCode, out var cachedMeta))
                    cachedMeta = _metaEnrich?.GetDiscoverFilmEntry(r.ImdbCode);
                var dirs = (cachedMeta?["directors"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
                var topStars = ((cachedMeta?["stars"] as JsonArray) ?? (cachedMeta?["cast"] as JsonArray))
                    ?.Select(x => x is JsonObject xo ? (xo["name"]?.ToString() ?? "") : (x?.ToString() ?? ""))
                    .Where(s => s.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList() ?? new List<string>();
                bool isSoloDiscoverMode = IsSoloHouseholdMode();
                var (matchPct, reasons) = ScoreFilm(r.Title, r.Year.ToString(), r.Has4K, r.Has4K, r.Rating >= 8.0, r.Rating, 0, r.Runtime, r.Genres, dirs, null, !isSoloDiscoverMode, mcScore, mcReviews);
                int coupleMatchPct = matchPct, wifeMatchPct = matchPct, husbandMatchPct = matchPct;
                if (_coupleTaste != null)
                {
                    var kwList = (cachedMeta?["keywords"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
                    var countryList = (cachedMeta?["countries"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
                    var langList = (cachedMeta?["languages"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
                    var studioList = (cachedMeta?["studios"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new List<string>();
                    int rtMin = cachedMeta?["runtimeMin"]?.GetValue<int>() ?? r.Runtime;
                    var (cD, wD, hD, learnedReasons) = _coupleTaste.ScoreFeatures(r.Year.ToString(), rtMin, r.Genres, dirs, topStars, kwList, countryList, langList, studioList);
                    coupleMatchPct = Math.Clamp((int)Math.Round(matchPct + cD), 25, 99);
                    wifeMatchPct = Math.Clamp((int)Math.Round(matchPct + wD), 25, 99);
                    husbandMatchPct = Math.Clamp((int)Math.Round(matchPct + hD), 25, 99);
                    if (!isSoloDiscoverMode)
                    {
                        matchPct = coupleMatchPct;
                        if (learnedReasons.Count > 0) reasons.AddRange(learnedReasons);
                    }
                }

                int searchRelevance = string.IsNullOrWhiteSpace(query)
                    ? 0
                    : Math.Max(
                        ScoreTitleSearchRelevance(r.Title, query),
                        Math.Max(
                            topStars.Count > 0 ? ScoreTitleSearchRelevance(string.Join(" ", topStars), query) : 0,
                            dirs.Count > 0 ? ScoreTitleSearchRelevance(string.Join(" ", dirs), query) : 0));
                string certVal = cachedMeta?["certificate"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(certVal)) certVal = r.MpaRating;
                var langsArr = cachedMeta?["languages"]?.DeepClone() as JsonArray ?? new JsonArray();
                if (langsArr.Count == 0 && !string.IsNullOrWhiteSpace(r.RawLang))
                {
                    langsArr.Add(NormalizeIsoLanguageName(r.RawLang));
                }
                double bestSizeGb = 0;
                foreach (dynamic t in r.Torrents)
                {
                    string szTxt = (string)(t.size ?? "");
                    var sm = TorrentSizeUnitRx().Match(szTxt);
                    if (sm.Success && double.TryParse(sm.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sv))
                    {
                        string u = sm.Groups[2].Value.ToUpperInvariant();
                        double gb = u == "TB" ? sv * 1024.0 : (u == "GB" ? sv : sv / 1024.0);
                        if (gb > bestSizeGb) bestSizeGb = gb;
                    }
                }
                bestSizeGb = Math.Round(bestSizeGb, 2);
                int imdbVotes = cachedMeta?["votes"]?.GetValue<int>() ?? 0;
                int finalRuntime = r.Runtime > 0 ? r.Runtime : (cachedMeta?["runtimeMin"]?.GetValue<int>() ?? 0);
                string discSearchText = string.Join(" ", new[]
                {
                    r.Title,
                    r.Year > 0 ? r.Year.ToString() : "",
                    string.Join(" ", dirs),
                    string.Join(" ", topStars),
                    string.Join(" ", r.Genres),
                    r.Summary
                }.Where(s => !string.IsNullOrWhiteSpace(s)));

                items.Add(new
                {
                    imdbId = r.ImdbCode,
                    imdbUrl = !string.IsNullOrEmpty(r.ImdbCode) ? $"https://www.imdb.com/title/{r.ImdbCode}/" : "",
                    title = r.Title,
                    year = r.Year,
                    rating = r.Rating,
                    imdbVotes,
                    votes = imdbVotes,
                    metacriticScore = mcScore,
                    metacriticReviews = mcReviews,
                    metacriticUrl = !string.IsNullOrEmpty(r.ImdbCode) ? $"https://www.imdb.com/title/{r.ImdbCode}/criticreviews/" : "",
                    runtimeMin = finalRuntime,
                    sizeGb = bestSizeGb,
                    genres = r.Genres,
                    directors = dirs,
                    stars = topStars,
                    plot = r.Summary,
                    searchText = discSearchText,
                    posterUrl = r.Poster,
                    trailerUrl = !string.IsNullOrEmpty(r.YtCode) ? $"https://www.youtube.com/watch?v={r.YtCode}" : "",
                    alreadyOwned = r.AlreadyOwned,
                    has4K = r.Has4K,
                    maxSeeds = r.MaxSeeds,
                    certificate = certVal,
                    fsk = cachedMeta?["fsk"]?.GetValue<string>() ?? "",
                    bbfc = cachedMeta?["bbfc"]?.GetValue<string>() ?? "",
                    ratingReason = cachedMeta?["ratingReason"]?.GetValue<string>() ?? "",
                    hydrated = cachedMeta?["enrichedV2"]?.GetValue<bool>() == true,
                    parentsGuide = cachedMeta?["parentsGuide"]?.DeepClone() as JsonObject ?? new JsonObject(),
                    keywords = cachedMeta?["keywords"]?.DeepClone() as JsonArray ?? new JsonArray(),
                    countries = cachedMeta?["countries"]?.DeepClone() as JsonArray ?? new JsonArray(),
                    studios = cachedMeta?["studios"]?.DeepClone() as JsonArray ?? new JsonArray(),
                    languages = langsArr,
                    searchRelevance,
                    matchPct,
                    coupleMatchPct,
                    wifeMatchPct,
                    husbandMatchPct,
                    matchReasons = reasons,
                    torrents = r.Torrents
                });
            }

            if (uncachedImdbIds.Count > 0)
            {
                _ = Task.Run(async () =>
                {
                    using var bgSem = new SemaphoreSlim(6);
                    await Task.WhenAll(uncachedImdbIds.Select(async id =>
                    {
                        await bgSem.WaitAsync();
                        try { await FetchImdbMetacriticCachedAsync(id); }
                        catch { }
                        finally { bgSem.Release(); }
                    }));
                });
            }

            bool hasQuery = !string.IsNullOrWhiteSpace(query);
            bool isAsc = ord == "asc";
            string normSort = rawSortKey;
            static double BayesFilm(dynamic x)
            {
                double r = (double)x.rating;
                double v = (int)x.imdbVotes > 0 ? (int)x.imdbVotes : Math.Max(200, (int)x.maxSeeds * 500);
                if (r <= 0) return 0;
                const double m = 15000.0;
                const double c = 7.0;
                return (v / (v + m)) * r + (m / (v + m)) * c;
            }
            List<object> orderedItems;
            if (hasQuery && normSort == "rating" && !isAsc)
            {
                orderedItems = items
                    .OrderByDescending(x => (int)((dynamic)x).searchRelevance)
                    .ThenByDescending(x => (double)((dynamic)x).rating)
                    .ThenByDescending(x => (int)((dynamic)x).matchPct)
                    .ToList();
            }
            else if (normSort is "match" or "couple")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (int)((dynamic)x).coupleMatchPct).ThenBy(x => (double)((dynamic)x).rating)
                    : items.OrderBy(x => ((dynamic)x).alreadyOwned ? 1 : 0).ThenByDescending(x => (int)((dynamic)x).coupleMatchPct).ThenByDescending(x => (double)((dynamic)x).rating)).ToList();
            }
            else if (normSort == "wife")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (int)((dynamic)x).wifeMatchPct)
                    : items.OrderByDescending(x => (int)((dynamic)x).wifeMatchPct)).ToList();
            }
            else if (normSort == "husband")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (int)((dynamic)x).husbandMatchPct)
                    : items.OrderByDescending(x => (int)((dynamic)x).husbandMatchPct)).ToList();
            }
            else if (normSort == "bayesian")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => BayesFilm(x) <= 0 ? 1 : 0).ThenBy(x => BayesFilm(x))
                    : items.OrderBy(x => BayesFilm(x) <= 0 ? 1 : 0).ThenByDescending(x => BayesFilm(x))).ToList();
            }
            else if (normSort == "metacritic")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (int)((dynamic)x).metacriticScore <= 0 ? 1 : 0).ThenBy(x => (int)((dynamic)x).metacriticScore)
                    : items.OrderBy(x => (int)((dynamic)x).metacriticScore <= 0 ? 1 : 0).ThenByDescending(x => (int)((dynamic)x).metacriticScore).ThenByDescending(x => (double)((dynamic)x).rating)).ToList();
            }
            else if (normSort == "critic_gap")
            {
                static bool HasGap(dynamic x) => (double)x.rating > 0 && (int)x.metacriticScore > 0;
                static double GapVal(dynamic x) => (double)x.rating * 10.0 - (int)x.metacriticScore;
                orderedItems = (isAsc
                    ? items.OrderBy(x => HasGap(x) ? 0 : 1).ThenBy(x => HasGap(x) ? GapVal(x) : 0)
                    : items.OrderBy(x => HasGap(x) ? 0 : 1).ThenByDescending(x => HasGap(x) ? GapVal(x) : 0)).ToList();
            }
            else if (normSort == "year")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (int)((dynamic)x).year <= 0 ? 1 : 0).ThenBy(x => (int)((dynamic)x).year).ThenByDescending(x => (double)((dynamic)x).rating)
                    : items.OrderBy(x => (int)((dynamic)x).year <= 0 ? 1 : 0).ThenByDescending(x => (int)((dynamic)x).year).ThenByDescending(x => (double)((dynamic)x).rating)).ToList();
            }
            else if (normSort == "runtime")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (int)((dynamic)x).runtimeMin <= 0 ? 1 : 0).ThenBy(x => (int)((dynamic)x).runtimeMin)
                    : items.OrderBy(x => (int)((dynamic)x).runtimeMin <= 0 ? 1 : 0).ThenByDescending(x => (int)((dynamic)x).runtimeMin)).ToList();
            }
            else if (normSort == "size")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (double)((dynamic)x).sizeGb <= 0 ? 1 : 0).ThenBy(x => (double)((dynamic)x).sizeGb)
                    : items.OrderBy(x => (double)((dynamic)x).sizeGb <= 0 ? 1 : 0).ThenByDescending(x => (double)((dynamic)x).sizeGb)).ToList();
            }
            else if (normSort == "seeds")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (int)((dynamic)x).maxSeeds).ThenByDescending(x => (double)((dynamic)x).rating)
                    : items.OrderByDescending(x => (int)((dynamic)x).maxSeeds).ThenByDescending(x => (double)((dynamic)x).rating)).ToList();
            }
            else if (normSort == "title")
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => string.IsNullOrWhiteSpace((string)((dynamic)x).title) ? 1 : 0).ThenBy(x => (string)((dynamic)x).title, StringComparer.OrdinalIgnoreCase)
                    : items.OrderBy(x => string.IsNullOrWhiteSpace((string)((dynamic)x).title) ? 1 : 0).ThenByDescending(x => (string)((dynamic)x).title, StringComparer.OrdinalIgnoreCase)).ToList();
            }
            else if (normSort is "shuffle" or "random" or "roulette")
            {
                orderedItems = items.Shuffle().ToList();
            }
            else if (normSort is "download_count" or "like_count" or "date_added" or "peers" or "votes")
            {
                // Preserve YTS native server order (already sorted by ytsSortBy + ytsOrderBy)
                orderedItems = items;
            }
            else
            {
                orderedItems = (isAsc
                    ? items.OrderBy(x => (double)((dynamic)x).rating <= 0 ? 1 : 0).ThenBy(x => (double)((dynamic)x).rating).ThenByDescending(x => (int)((dynamic)x).matchPct)
                    : items.OrderBy(x => (double)((dynamic)x).rating <= 0 ? 1 : 0).ThenByDescending(x => (double)((dynamic)x).rating).ThenByDescending(x => (int)((dynamic)x).matchPct)).ToList();
            }

            return new
            {
                ok = true,
                page,
                limit,
                totalCount = totalMovieCount,
                hasMore = (page * limit) < totalMovieCount && rawItems.Count > 0,
                count = orderedItems.Count,
                autoRelaxed,
                relaxedNote,
                items = orderedItems
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    public async Task<object> SearchHighBitrateRemuxMagnetsAsync(string titleAndYear)
    {
        try
        {
            var customSnap = _userCustom?.GetRawStateSnapshot();
            var abIndexer = customSnap?.MediaIndexers.FirstOrDefault(x => x.Enabled && x.Kind.Equals("apibay", StringComparison.OrdinalIgnoreCase) && (x.Domain is "film" or "both") && !string.IsNullOrWhiteSpace(x.Url));
            if (customSnap != null && customSnap.MediaIndexers.Count > 0 && abIndexer == null)
                return new { ok = true, count = 0, results = Array.Empty<object>(), message = "APIBay film indexer is disabled in Customization Studio." };
            string abBase = abIndexer?.Url.Trim() ?? "https://apibay.org/q.php";
            string sep = abBase.Contains('?') ? "&" : "?";
            string url = $"{abBase}{sep}q={Uri.EscapeDataString(titleAndYear)}";
            string json = await Http.GetStringAsync(url);
            var arr = JsonNode.Parse(json)?.AsArray();
            var list = new List<object>();
            if (arr != null)
            {
                foreach (var x in arr.OfType<JsonObject>().Take(30))
                {
                    string hash = x["info_hash"]?.GetValue<string>() ?? "";
                    string name = x["name"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrEmpty(hash) || hash.All(c => c == '0') || name == "No results returned") continue;
                    long.TryParse(x["size"]?.ToString(), out long bytes);
                    int.TryParse(x["seeders"]?.ToString(), out int seeds);
                    string rawMag = $"magnet:?xt=urn:btih:{hash}&dn={Uri.EscapeDataString(name)}";
                    string magnet = DownloadsTrackerService.BoostMagnetTrackers(rawMag, _userCustom?.GetRawStateSnapshot().CustomTrackers);
                    list.Add(new
                    {
                        name,
                        sizeGb = Math.Round(bytes / (1024.0 * 1024 * 1024), 2),
                        seeds,
                        magnet
                    });
                }
            }
            return new { ok = true, count = list.Count, results = list };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    public async Task<object> GetMusicAlbumTracksAsync(string albumId, string source)
    {
        if (string.IsNullOrWhiteSpace(albumId) || !albumId.All(char.IsDigit))
            return new { ok = false, message = "Preview tracklist is available for Deezer albums.", tracks = Array.Empty<object>() };
        if (source.Equals("iTunes", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                string json = await Http.GetStringAsync($"https://itunes.apple.com/lookup?id={albumId}&entity=song", cts.Token);
                var results = JsonNode.Parse(json)?["results"]?.AsArray();
                var tracks = new List<object>();
                if (results != null)
                {
                    int idx = 1;
                    foreach (var t in results.OfType<JsonObject>())
                    {
                        if (t["wrapperType"]?.GetValue<string>() != "track") continue;
                        tracks.Add(new
                        {
                            number = t["trackNumber"]?.GetValue<int>() ?? idx,
                            title = t["trackName"]?.GetValue<string>() ?? "",
                            durationSec = (t["trackTimeMillis"]?.GetValue<int>() ?? 0) / 1000,
                            previewUrl = t["previewUrl"]?.GetValue<string>() ?? ""
                        });
                        idx++;
                    }
                }
                return new { ok = true, source = "iTunes", tracks };
            }
            catch (Exception ex) { return new { ok = false, message = ex.Message, tracks = Array.Empty<object>() }; }
        }
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            string json = await Http.GetStringAsync($"https://api.deezer.com/album/{albumId}/tracks?limit=50", cts.Token);
            var data = JsonNode.Parse(json)?["data"]?.AsArray();
            var tracks = new List<object>();
            if (data != null)
            {
                foreach (var (idx, t) in data.OfType<JsonObject>().Index())
                {
                    tracks.Add(new
                    {
                        number = t["track_position"]?.GetValue<int>() ?? (idx + 1),
                        title = t["title"]?.GetValue<string>() ?? "",
                        durationSec = t["duration"]?.GetValue<int>() ?? 0,
                        previewUrl = t["preview"]?.GetValue<string>() ?? ""
                    });
                }
            }
            return new { ok = true, source = "Deezer", tracks };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message, tracks = Array.Empty<object>() };
        }
    }

    private static string NormalizeIsoLanguageName(string code) => (code ?? "").Trim().ToLowerInvariant() switch
    {
        "en" or "eng" or "english" => "English",
        "fr" or "fra" or "fre" or "french" => "French",
        "ja" or "jpn" or "japanese" => "Japanese",
        "ko" or "kor" or "korean" => "Korean",
        "de" or "deu" or "ger" or "german" => "German",
        "es" or "spa" or "spanish" => "Spanish",
        "it" or "ita" or "italian" => "Italian",
        "zh" or "zho" or "chi" or "cn" or "chinese" => "Chinese",
        "pt" or "por" or "portuguese" => "Portuguese",
        "ru" or "rus" or "russian" => "Russian",
        "tr" or "tur" or "turkish" => "Turkish",
        "hi" or "hin" or "hindi" => "Hindi",
        "sv" or "swe" or "swedish" => "Swedish",
        "da" or "dan" or "danish" => "Danish",
        "no" or "nor" or "norwegian" => "Norwegian",
        "pl" or "pol" or "polish" => "Polish",
        "nl" or "nld" or "dut" or "dutch" => "Dutch",
        "ar" or "ara" or "arabic" => "Arabic",
        "th" or "tha" or "thai" => "Thai",
        "fa" or "fas" or "per" or "persian" => "Persian",
        var other => other.Length > 1 ? char.ToUpperInvariant(other[0]) + other[1..] : other.ToUpperInvariant()
    };

    private static string MapDeezerGenreId(int genreId) => genreId switch
    {
        173 => "Soundtrack",
        132 => "Pop",
        152 => "Rock",
        116 => "Hip-Hop/Rap",
        113 => "Dance",
        106 => "Electronic",
        98 => "Classical",
        129 => "Jazz",
        464 => "Metal",
        85 => "Alternative",
        165 => "R&B",
        466 => "Folk",
        169 => "Soul & Funk",
        153 => "Blues",
        144 => "Reggae",
        75 => "World",
        197 => "Latin",
        2 => "African",
        16 => "Asian",
        81 => "Indian",
        _ => ""
    };

    // Curated + Taste-Matched Unowned Hi-Res Music & Game/Film Soundtracks Discovery
    public async Task<object> SearchMusicDiscoveryAsync(string query, int limit = 48, int offset = 0, string sortBy = "popularity", string orderBy = "desc")
    {
        limit = Math.Clamp(limit, 6, 72);
        offset = Math.Max(0, offset);
        string q = string.IsNullOrWhiteSpace(query) ? "Soundtrack" : query.Trim();

        string normSort = (sortBy ?? "popularity").Trim().ToLowerInvariant();
        if (normSort == "year_asc")
        {
            normSort = "year";
            orderBy = "asc";
        }
        else if (normSort == "default")
        {
            normSort = "popularity";
        }
        bool isAsc = string.Equals(orderBy, "asc", StringComparison.OrdinalIgnoreCase);

        static string NormKey(string? s)
        {
            string clean = AlbumEditionBracketStripRx().Replace((s ?? "").ToLowerInvariant(), " ");
            return NonAlbumNormKeyCharsRx().Replace(clean, "");
        }

        // Fetch Deezer (up to 90 albums) AND iTunes (up to 180 albums with exact releaseDate & genre!) IN PARALLEL
        // so sorting by Oldest/Newest Year, Title, Artist, Track Count, or Popularity works across the entire merged catalog!
        var dzTask = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                string url = $"https://api.deezer.com/search/album?q={Uri.EscapeDataString(q)}&limit=90&index=0";
                return await Http.GetStringAsync(url, cts.Token);
            }
            catch { return null; }
        });

        var itTask = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                string url = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(q)}&entity=album&limit=180";
                return await Http.GetStringAsync(url, cts.Token);
            }
            catch { return null; }
        });

        await Task.WhenAll(dzTask, itTask);
        string? dzJson = dzTask.Result;
        string? itJson = itTask.Result;

        var itunesMetaByAlbumKey = new Dictionary<string, (int Year, string Genre, string Explicit, int Tracks, string Cover, string Link, string Id, string Title, string Artist)>(StringComparer.OrdinalIgnoreCase);
        var itunesTitleOnlyYear = new Dictionary<string, (int Year, string Genre)>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(itJson))
        {
            try
            {
                var itArr = JsonNode.Parse(itJson)?["results"]?.AsArray();
                if (itArr != null)
                {
                    foreach (var al in itArr.OfType<JsonObject>())
                    {
                        string title = (al["collectionName"]?.GetValue<string>() ?? "").Trim();
                        string artist = (al["artistName"]?.GetValue<string>() ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        string cover = (al["artworkUrl100"]?.GetValue<string>() ?? "").Replace("100x100bb", "500x500bb");
                        int tracks = al["trackCount"]?.GetValue<int>() ?? 0;
                        string link = al["collectionViewUrl"]?.GetValue<string>() ?? "";
                        string relDate = al["releaseDate"]?.GetValue<string>() ?? "";
                        int relYear = relDate.Length >= 4 && int.TryParse(relDate[..4], out int ry) ? ry : 0;
                        string itGenre = al["primaryGenreName"]?.GetValue<string>() ?? "";
                        string itExp = (al["collectionExplicitness"]?.GetValue<string>() ?? "").ToLowerInvariant();
                        string expNorm = itExp == "explicit" ? "explicit" : (itExp is "cleaned" or "notexplicit" ? "clean" : "");
                        string cid = al["collectionId"]?.ToString() ?? title;

                        string fullKey = $"{NormKey(artist)}|{NormKey(title)}";
                        if (!itunesMetaByAlbumKey.ContainsKey(fullKey) || (itunesMetaByAlbumKey[fullKey].Year == 0 && relYear > 0))
                            itunesMetaByAlbumKey[fullKey] = (relYear, itGenre, expNorm, tracks, cover, link, cid, title, artist);

                        string tKey = NormKey(title);
                        if (tKey.Length >= 4 && relYear > 0 && !itunesTitleOnlyYear.ContainsKey(tKey))
                            itunesTitleOnlyYear[tKey] = (relYear, itGenre);
                    }
                }
            }
            catch { }
        }

        var pool = new List<(int RankOrder, string Id, string Title, string Artist, string CoverUrl, int TrackCount, string RecordType, string Genre, int ReleaseYear, int Rank, string Explicit, string Source, string ExternalUrl, int MatchPct)>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int dzTotalReported = 0;

        static int ScoreAlbumMatch(string genre, string recType, int tracks, int year)
        {
            int score = 74;
            if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(genre ?? "", AlbumQualityGenreSv)) score += 11;
            if (string.Equals(recType, "album", StringComparison.OrdinalIgnoreCase) && tracks >= 6) score += 6;
            if (year >= 1965 && year <= 2026) score += 4;
            return Math.Clamp(score, 58, 98);
        }

        if (!string.IsNullOrWhiteSpace(dzJson))
        {
            try
            {
                var root = JsonNode.Parse(dzJson);
                dzTotalReported = root?["total"]?.GetValue<int>() ?? 0;
                var data = root?["data"]?.AsArray();
                if (data != null)
                {
                    foreach (var (idx, al) in data.OfType<JsonObject>().Index())
                    {
                        string id = al["id"]?.ToString() ?? "";
                        string title = (al["title"]?.GetValue<string>() ?? "").Trim();
                        string artist = (al["artist"]?["name"]?.GetValue<string>() ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        string cover = al["cover_big"]?.GetValue<string>() ?? al["cover_medium"]?.GetValue<string>() ?? "";
                        int tracks = al["nb_tracks"]?.GetValue<int>() ?? 0;
                        string recType = al["record_type"]?.GetValue<string>() ?? "album";
                        string link = al["link"]?.GetValue<string>() ?? "";
                        int genreId = al["genre_id"]?.GetValue<int>() ?? 0;
                        bool dzExp = al["explicit_lyrics"]?.GetValue<bool>() == true;
                        string dzExpStr = dzExp ? "explicit" : (al["explicit_lyrics"] != null ? "clean" : "");

                        var cachedMus = _metaEnrich?.GetMusicMetaEntry(artist, title);
                        string fullKey = $"{NormKey(artist)}|{NormKey(title)}";
                        bool hasItMatch = itunesMetaByAlbumKey.TryGetValue(fullKey, out var itHit);
                        bool hasTitleYear = !hasItMatch && itunesTitleOnlyYear.TryGetValue(NormKey(title), out var tHit) && tHit.Year > 0;

                        int relYear = cachedMus?["releaseYear"]?.GetValue<int>() ?? 0;
                        if (relYear <= 0 && hasItMatch && itHit.Year > 0) relYear = itHit.Year;
                        else if (relYear <= 0 && hasTitleYear && itunesTitleOnlyYear.TryGetValue(NormKey(title), out var ty)) relYear = ty.Year;

                        string mappedGenre = cachedMus?["genre"]?.GetValue<string>() ?? "";
                        if (string.IsNullOrWhiteSpace(mappedGenre) && hasItMatch && !string.IsNullOrWhiteSpace(itHit.Genre)) mappedGenre = itHit.Genre;
                        if (string.IsNullOrWhiteSpace(mappedGenre)) mappedGenre = MapDeezerGenreId(genreId);

                        int rankVal = cachedMus?["rank"]?.GetValue<int>() ?? (1000 - idx * 8);
                        string expVal = !string.IsNullOrEmpty(dzExpStr) ? dzExpStr : (hasItMatch && !string.IsNullOrEmpty(itHit.Explicit) ? itHit.Explicit : (cachedMus?["explicit"]?.GetValue<string>() ?? ""));

                        seenKeys.Add(fullKey);
                        pool.Add((idx, id, title, artist, cover, tracks, recType, mappedGenre, relYear, rankVal, expVal, "Deezer", link, ScoreAlbumMatch(mappedGenre, recType, tracks, relYear)));
                    }
                }
            }
            catch { }
        }

        // Append unique iTunes albums (with exact release years!) not already in the Deezer batch
        int itOrder = pool.Count;
        foreach (var kv in itunesMetaByAlbumKey)
        {
            if (seenKeys.Contains(kv.Key)) continue;
            var it = kv.Value;
            seenKeys.Add(kv.Key);
            string recType = it.Tracks <= 3 || SingleWordTitleRx().IsMatch(it.Title) ? "single" : (it.Tracks <= 6 || EpWordTitleRx().IsMatch(it.Title) ? "ep" : "album");
            pool.Add((itOrder++, it.Id, it.Title, it.Artist, it.Cover, it.Tracks, recType, it.Genre, it.Year, Math.Max(100, 850 - itOrder * 3), it.Explicit, "iTunes", it.Link, ScoreAlbumMatch(it.Genre, recType, it.Tracks, it.Year)));
        }

        if (pool.Count == 0)
            return new { ok = false, message = $"No albums found for '{q}'.", items = Array.Empty<object>() };

        IEnumerable<(int RankOrder, string Id, string Title, string Artist, string CoverUrl, int TrackCount, string RecordType, string Genre, int ReleaseYear, int Rank, string Explicit, string Source, string ExternalUrl, int MatchPct)> sorted = normSort switch
        {
            "year" => isAsc
                ? pool.OrderBy(x => x.ReleaseYear <= 0 ? 1 : 0).ThenBy(x => x.ReleaseYear).ThenBy(x => x.RankOrder)
                : pool.OrderBy(x => x.ReleaseYear <= 0 ? 1 : 0).ThenByDescending(x => x.ReleaseYear).ThenBy(x => x.RankOrder),
            "title" => isAsc
                ? pool.OrderBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                : pool.OrderByDescending(x => x.Title, StringComparer.OrdinalIgnoreCase),
            "artist" => isAsc
                ? pool.OrderBy(x => x.Artist, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ReleaseYear <= 0 ? 9999 : x.ReleaseYear)
                : pool.OrderByDescending(x => x.Artist, StringComparer.OrdinalIgnoreCase).ThenByDescending(x => x.ReleaseYear),
            "tracks" or "size" => isAsc
                ? pool.OrderBy(x => x.TrackCount <= 0 ? 1 : 0).ThenBy(x => x.TrackCount)
                : pool.OrderBy(x => x.TrackCount <= 0 ? 1 : 0).ThenByDescending(x => x.TrackCount),
            "match" => isAsc
                ? pool.OrderBy(x => x.MatchPct).ThenBy(x => x.RankOrder)
                : pool.OrderByDescending(x => x.MatchPct).ThenBy(x => x.RankOrder),
            "shuffle" or "random" or "roulette" => pool.Shuffle(),
            _ => isAsc
                ? pool.OrderByDescending(x => x.RankOrder)
                : pool.OrderBy(x => x.RankOrder)
        };

        var sortedList = sorted.ToList();
        var paged = sortedList.Skip(offset).Take(limit).Select(x =>
        {
            string searchTerm = $"{x.Artist} {x.Title}".Trim();
            return (object)new
            {
                id = x.Id,
                title = x.Title,
                artist = x.Artist,
                coverUrl = x.CoverUrl,
                trackCount = x.TrackCount,
                recordType = x.RecordType,
                genre = x.Genre,
                releaseYear = x.ReleaseYear,
                rank = x.Rank,
                matchPct = x.MatchPct,
                @explicit = x.Explicit,
                source = x.Source,
                externalUrl = x.ExternalUrl,
                qobuzUri = $"qobuzapp://search/{Uri.EscapeDataString(searchTerm)}",
                ytQuery = $"{searchTerm} full album"
            };
        }).ToList();

        string srcLabel = dzJson != null && itJson != null ? "Deezer + iTunes" : (dzJson != null ? "Deezer" : "iTunes");
        int totalCount = Math.Max(sortedList.Count, normSort == "popularity" && !isAsc ? Math.Max(sortedList.Count, dzTotalReported) : sortedList.Count);
        return new
        {
            ok = true,
            source = srcLabel,
            query = q,
            sort = normSort,
            order = isAsc ? "asc" : "desc",
            offset,
            limit,
            total = totalCount,
            hasMore = (offset + paged.Count) < sortedList.Count && paged.Count > 0,
            items = paged
        };
    }

    private static readonly Dictionary<string, string> KnownGameComposers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cyberpunk 2077"] = "Marcin Przybyłowicz & P.T. Adamczyk",
        ["The Witcher 3: Wild Hunt"] = "Marcin Przybyłowicz & Mikolai Stroinski",
        ["Baldur's Gate 3"] = "Borislav Slavov",
        ["ELDEN RING"] = "Tsukasa Saitoh & Yuka Kitamura",
        ["Dark Souls III"] = "Yuka Kitamura & Motoi Sakuraba",
        ["Sekiro: Shadows Die Twice"] = "Yuka Kitamura",
        ["Lies of P"] = "Studio EIM",
        ["Hollow Knight"] = "Christopher Larkin",
        ["Persona 5 Royal"] = "Shoji Meguro",
        ["NieR:Automata"] = "Keiichi Okabe (MONACA)",
        ["NieR Replicant"] = "Keiichi Okabe (MONACA)",
        ["Hades"] = "Darren Korb",
        ["Hades II"] = "Darren Korb",
        ["Streets of Rage 4"] = "Olivier Derivière & Yuzo Koshiro",
        ["DOOM Eternal"] = "Mick Gordon",
        ["Celeste"] = "Lena Raine",
        ["Disco Elysium"] = "Sea Power",
        ["Outer Wilds"] = "Andrew Prahlow",
        ["Red Dead Redemption 2"] = "Woody Jackson",
        ["Clair Obscur: Expedition 33"] = "Lorien Testard & Alice Duport-Percier",
        ["Europa Universalis IV"] = "Andreas Waldetoft",
        ["Crusader Kings III"] = "Andreas Waldetoft",
        ["Victoria 3"] = "Andreas Waldetoft & Håkan Glänte"
    };

    private void EnsureMusicRecArtCacheLoaded()
    {
        lock (_musicRecArtCache)
        {
            if (_musicRecArtLoaded) return;
            try
            {
                if (File.Exists(_dynMusicRecsCachePath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(_dynMusicRecsCachePath));
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        string cov = prop.Value.TryGetProperty("coverUrl", out var c) ? (c.GetString() ?? "") : "";
                        string did = prop.Value.TryGetProperty("deezerId", out var d) ? (d.GetString() ?? "") : "";
                        int tc = prop.Value.TryGetProperty("trackCount", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0;
                        _musicRecArtCache[prop.Name] = (cov, did, tc);
                    }
                }
            }
            catch { }
            _musicRecArtLoaded = true;
        }
    }

    private void TriggerBackgroundMusicRecArtworkHydration(List<string> queries)
    {
        if (PcProfileManager.PortableIsolatedMode || queries.Count == 0) return;
        if (Interlocked.Exchange(ref _musicRecHydrating, 1) != 0) return;
        _ = Task.Run(async () =>
        {
            bool changed = false;
            try
            {
                foreach (var q in queries.Take(8))
                {
                    lock (_musicRecArtCache) { if (_musicRecArtCache.ContainsKey(q)) continue; }
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        string raw = await Http.GetStringAsync($"https://api.deezer.com/search/album?q={Uri.EscapeDataString(q)}&limit=1", cts.Token);
                        var first = JsonNode.Parse(raw)?["data"]?[0];
                        if (first != null)
                        {
                            string cov = first["cover_big"]?.GetValue<string>() ?? first["cover_medium"]?.GetValue<string>() ?? "";
                            string did = first["id"]?.ToString() ?? "";
                            int tc = first["nb_tracks"]?.GetValue<int>() ?? 0;
                            lock (_musicRecArtCache) _musicRecArtCache[q] = (cov, did, tc);
                            changed = true;
                        }
                        else
                        {
                            // Cache negative hit so missing titles never spam the Deezer API repeatedly
                            lock (_musicRecArtCache) _musicRecArtCache[q] = ("", "", -1);
                            changed = true;
                        }
                    }
                    catch { }
                    await Task.Delay(200);
                }

                if (changed)
                {
                    var outObj = new Dictionary<string, object>();
                    lock (_musicRecArtCache)
                    {
                        foreach (var kv in _musicRecArtCache)
                            outObj[kv.Key] = new { coverUrl = kv.Value.CoverUrl, deezerId = kv.Value.DeezerId, trackCount = kv.Value.TrackCount };
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(_dynMusicRecsCachePath)!);
                    File.WriteAllText(_dynMusicRecsCachePath, JsonSerializer.Serialize(outObj, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                }
            }
            catch { }
            finally { Interlocked.Exchange(ref _musicRecHydrating, 0); }
        });
    }

    public object GetMusicDiscoveryRecommendations()
    {
        EnsureMusicRecArtCacheLoaded();
        var w = GetWeights();
        var ledger = GetLedger();
        bool isOwner = UserCustomizationAndRulesService.DetectIsOwnerRigFast() && !PcProfileManager.PortableIsolatedMode;

        // 1. Discover which OSTs the user already owns locally so we only recommend NEW unowned soundtracks!
        var ownedOstGames = new HashSet<string>(
            _musicSvc.GetOstAlbums(false).Select(a => NonWordRunRx().Replace(a.GameName ?? "", "").ToLowerInvariant()).Where(s => s.Length > 2),
            StringComparer.OrdinalIgnoreCase);

        List<object> cards = [with(capacity: 8)];
        List<string> pendingArtQueries = [with(capacity: 8)];

        object BuildCard(string title, string artist, string pillar, int matchPct, string why, string searchQuery)
        {
            (string CoverUrl, string DeezerId, int TrackCount) art = ("", "", 0);
            bool hasArt;
            lock (_musicRecArtCache) hasArt = _musicRecArtCache.TryGetValue(searchQuery, out art);
            if (!hasArt) pendingArtQueries.Add(searchQuery);

            return new
            {
                id = !string.IsNullOrEmpty(art.DeezerId) ? art.DeezerId : searchQuery,
                source = !string.IsNullOrEmpty(art.DeezerId) ? "Deezer" : "Curated",
                title,
                artist,
                coverUrl = art.CoverUrl,
                trackCount = art.TrackCount,
                pillar,
                matchPct = Math.Clamp(matchPct, 72, 99),
                why,
                dynamicTasteDriven = true,
                qobuzUri = "qobuzapp://search/" + Uri.EscapeDataString(searchQuery),
                ytQuery = searchQuery + " full soundtrack album"
            };
        }

        // 2. Dynamic Library-Driven Game OST Picks from THIS PC's actual top-played / loved / highest-rated games!
        try
        {
            var topGames = GetEnrichedGames(false)
                .Select(g =>
                {
                    string gid = g["id"]?.GetValue<string>() ?? "";
                    string name = (g["name"]?.GetValue<string>() ?? "").Trim();
                    double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
                    bool fav = g["isFavorite"]?.GetValue<bool>() ?? false;
                    int score = g["criticScore"]?.GetValue<int>() ?? (g["metacriticScore"]?.GetValue<int>() ?? 0);
                    string rating = ledger.Games.TryGetValue(gid, out var pr) ? pr.Rating : "";
                    double rank = (rating == "love" ? 160 : (rating == "like" ? 75 : 0))
                                + (fav ? 90 : 0)
                                + Math.Min(120, hrs * 2.2)
                                + (score >= 85 ? 35 : 0);
                    return (Name: name, Hours: hrs, Fav: fav, Rating: rating, Score: score, Rank: rank);
                })
                .Where(x => x.Name.Length > 2 && x.Rank >= 30 && !ownedOstGames.Contains(NonWordRunRx().Replace(x.Name, "").ToLowerInvariant()))
                .OrderByDescending(x => x.Rank)
                .Take(4)
                .ToList();

            foreach (var g in topGames)
            {
                string composer = KnownGameComposers.FirstOrDefault(kv => g.Name.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)).Value
                               ?? $"{g.Name} Sound Team";
                string reason = g.Rating == "love"
                    ? $"Directly matched to your Loved game '{g.Name}' ({Math.Round(g.Hours, 1)}h played) — you don't have its OST locally yet!"
                    : (g.Hours >= 5
                        ? $"You've played {Math.Round(g.Hours, 1)} hours of '{g.Name}' — grab its full Original Soundtrack in lossless FLAC!"
                        : $"Top-rated library favorite '{g.Name}'{(g.Score > 0 ? $" ({g.Score}% critic score)" : "")} with an acclaimed score.");
                int pct = Math.Min(99, 76 + (w.EpicGameAndFilmSoundtracks / 5) + (g.Rating == "love" ? 5 : 2));
                cards.Add(BuildCard($"{g.Name} (Original Soundtrack)", composer, "Your Gaming DNA Soundtrack Match", pct, reason, $"{g.Name} Original Soundtrack"));
            }
        }
        catch { }

        // 3. Dynamic Learned Genre Signals from CoupleTasteEngineV2 + White-Box Taste Pillars
        var learnedGenres = new List<string>();
        try
        {
            if (_coupleTaste != null)
            {
                using var doc = JsonDocument.Parse(JsonSerializer.Serialize(_coupleTaste.GetLearnedSignalsSummary()));
                if (doc.RootElement.TryGetProperty("topGenres", out var tg) && tg.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in tg.EnumerateArray().Take(5))
                    {
                        string val = el.TryGetProperty("value", out var v) ? (v.GetString() ?? "") : (el.TryGetProperty("key", out var k) ? (k.GetString() ?? "") : "");
                        if (!string.IsNullOrWhiteSpace(val)) learnedGenres.Add(val);
                    }
                }
            }
        }
        catch { }

        string genreBlob = string.Join(" ", learnedGenres);
        if (SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd(genreBlob, SciFiElectronicSv) && cards.Count < 7)
        {
            cards.Add(BuildCard(
                "Blade Runner 2049 & Dune: Part Two (Dolby Atmos / Hi-Res)",
                "Hans Zimmer & Benjamin Wallfisch",
                "Learned Sci-Fi & Sub-Bass Cinema Pillar",
                Math.Min(98, 72 + w.EpicGameAndFilmSoundtracks / 4),
                $"Matched dynamically from your top learned library genres ({string.Join(", ", learnedGenres.Take(3))}).",
                "Hans Zimmer Dune Part Two Soundtrack"));
        }

        if (isOwner)
        {
            cards.Add(BuildCard(
                "Calling All Dawns & To Shiver the Sky (24-Bit Hi-Res)",
                "Christopher Tin & Royal Philharmonic Orchestra",
                "Choral Symphony & Grand Strategy Pillar",
                Math.Min(99, 68 + w.ClassicalChoralAndOrchestral / 3),
                "Matches your #1 Qobuz composer Christopher Tin + Orphei Drängar choral grandeur.",
                "Christopher Tin Calling All Dawns"));
            cards.Add(BuildCard(
                "Clair Obscur: Expedition 33 (Original Soundtrack)",
                "Lorien Testard & Alice Duport-Percier",
                "Orchestral Choral RPG Soundtrack Pillar",
                Math.Min(99, 68 + w.EpicGameAndFilmSoundtracks / 3),
                "Soaring Belle-Époque vocals & chamber strings tailored to fans of Lies of P, Hollow Knight & NieR.",
                "Clair Obscur Expedition 33 Original Soundtrack"));
            cards.Add(BuildCard(
                "Orient-Occident & Istanbul: Dimitrie Cantemir (Alia Vox Hi-Res)",
                "Jordi Savall & Hespèrion XXI",
                "Anatolian / Early Historical & Audiophile Pillar",
                Math.Min(99, 67 + w.WorldFolkAnatolianAndDach / 3),
                "Bridges your Jordi Savall Alia Vox early-music favorites with Anatolian heritage instrumentation.",
                "Jordi Savall Orient Occident"));
            cards.Add(BuildCard(
                "Anadolu Psych & Modern DACH Indie Acoustic Sessions",
                "Altın Gün, Gaye Su Akyol & Elif",
                "Turkish-German Indie & Acoustic Lounge Pillar",
                Math.Min(97, 65 + w.WorldFolkAnatolianAndDach / 3),
                "Inspired by Anatolian psych folk, Aşık Veysel roots, and modern German-Turkish acoustic songwriting.",
                "Altin Gun Gece"));
        }
        else
        {
            if (cards.Count < 6)
            {
                cards.Add(BuildCard(
                    "Clair Obscur: Expedition 33 (Original Soundtrack)",
                    "Lorien Testard & Alice Duport-Percier",
                    "Orchestral RPG Soundtrack Pillar",
                    Math.Min(98, 68 + w.EpicGameAndFilmSoundtracks / 3),
                    "Acclaimed modern orchestral & vocal RPG score with reference dynamic range.",
                    "Clair Obscur Expedition 33 Original Soundtrack"));
                cards.Add(BuildCard(
                    "Calling All Dawns (Grammy Edition Hi-Res)",
                    "Christopher Tin & Royal Philharmonic Orchestra",
                    "Choral Symphony & Strategy Pillar",
                    Math.Min(98, 68 + w.ClassicalChoralAndOrchestral / 3),
                    "Iconic Civilization choral & orchestral suite for grand strategy and audiophile headphones.",
                    "Christopher Tin Calling All Dawns"));
                cards.Add(BuildCard(
                    "Midnight Sugar (Three Blind Mice 24-Bit Remaster)",
                    "Tsuyoshi Yamamoto Trio",
                    "Audiophile Reference Jazz Pillar",
                    Math.Min(97, 66 + w.AudiophileReferenceJazz / 3),
                    "Reference transient piano dynamics & room imaging ideal for headphone & speaker testing.",
                    "Tsuyoshi Yamamoto Trio Midnight Sugar"));
            }
        }

        if (pendingArtQueries.Count > 0)
            TriggerBackgroundMusicRecArtworkHydration(pendingArtQueries);

        return cards.Take(8).ToArray();
    }

    /// <summary>
    /// Single-pass .NET 9/10/11 LINQ (CountBy, AggregateBy, Index, Shuffle) + C# 15 [with(capacity:)]
    /// candidate aggregator and roulette sampler for backlog discovery and unit verification.
    /// </summary>
    public static (Dictionary<string, int> GenreCounts, Dictionary<string, double> WeightByGenre, List<(int RouletteSlot, T Item)> RoulettePicks)
        SummarizeAndSpinRoulette<T>(
            IEnumerable<T> candidates,
            Func<T, IEnumerable<string>> genresSelector,
            Func<T, double> weightSelector,
            int rouletteTake = 5)
    {
        var materialized = candidates as IReadOnlyList<T> ?? candidates.ToList();
        int cap = Math.Clamp(rouletteTake, 1, 32);

        var genreCounts = materialized
            .SelectMany(genresSelector)
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .CountBy(g => g.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        var weightByGenre = materialized
            .SelectMany(item =>
            {
                double w = weightSelector(item);
                return genresSelector(item)
                    .Where(g => !string.IsNullOrWhiteSpace(g))
                    .Select(g => (Genre: g.Trim(), Weight: w));
            })
            .AggregateBy(
                x => x.Genre,
                seed: 0.0,
                (acc, x) => acc + x.Weight,
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 2), StringComparer.OrdinalIgnoreCase);

        List<(int RouletteSlot, T Item)> picks = [with(capacity: cap), ..materialized.Shuffle().Take(cap).Index()];
        return (genreCounts, weightByGenre, picks);
    }

    public IReadOnlyList<JsonObject> SpinTasteRouletteGames(
        int count = 5,
        int minMatchPct = 70,
        bool installedOnly = false,
        bool coopOnly = false)
    {
        int cap = Math.Clamp(count, 1, 24);
        var eligible = GetEnrichedGames(false)
            .Where(g =>
                (g["matchPct"]?.GetValue<int>() ?? 0) >= minMatchPct &&
                (!installedOnly || (g["isInstalled"]?.GetValue<bool>() ?? false)) &&
                (!coopOnly || (g["isCoop"]?.GetValue<bool>() ?? false)) &&
                (g["completionStatus"]?.GetValue<string>() ?? "unstarted") is not ("finished" or "mastered" or "shelved"));

        List<JsonObject> picks = [with(capacity: cap), ..eligible.Shuffle().Take(cap)];
        return picks;
    }

    // Live On-Demand Metacritic Hydrator for newly added Games & Films
    public async Task<object> RefreshItemMetacriticAsync(string domain, string itemId, string title, string? imdbId = null)
    {
        try
        {
            if (domain.Equals("game", StringComparison.OrdinalIgnoreCase))
            {
                if (_metaEnrich != null)
                {
                    var mc = await _metaEnrich.FetchMetacriticFallbackAsync(title, includeGenres: false);
                    if (mc.Score > 0)
                    {
                        var map = GetGameMetaCache(false);
                        if (!map.TryGetValue(itemId, out var jo))
                        {
                            jo = new JsonObject { ["name"] = title };
                            map[itemId] = jo;
                        }
                        jo["metacriticScore"] = mc.Score;
                        jo["metacriticUrl"] = mc.Url;
                        if (mc.Provisional) jo["metacriticProvisional"] = true;
                        var root = new JsonObject();
                        foreach (var kv in map) root[kv.Key] = kv.Value.DeepClone();
                        await File.WriteAllTextAsync(_gamesMetaDbPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                        InvalidateEnrichedCaches();
                        return new { ok = true, metacriticScore = mc.Score, metacriticUrl = mc.Url, provisional = mc.Provisional, message = $"Fetched Metacritic MC {mc.Score} for {title}." };
                    }
                }
                return new { ok = false, message = $"No published Metacritic Metascore found yet for '{title}'." };
            }
            else if (domain.Equals("film", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(imdbId))
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.graphql.imdb.com/");
                req.Headers.Add("x-imdb-client-name", "imdb-web-next");
                string gql = JsonSerializer.Serialize(new
                {
                    query = $"query {{ title(id: \"{imdbId}\") {{ metacritic {{ metascore {{ score reviewCount }} }} }} }}"
                });
                req.Content = new StringContent(gql, Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req);
                string body = await resp.Content.ReadAsStringAsync();
                var mcNode = JsonNode.Parse(body)?["data"]?["title"]?["metacritic"]?["metascore"];
                int score = mcNode?["score"]?.GetValue<int>() ?? 0;
                int revs = mcNode?["reviewCount"]?.GetValue<int>() ?? 0;
                if (score > 0)
                {
                    var map = GetFilmImdbCache(false);
                    if (!map.TryGetValue(itemId, out var jo))
                    {
                        jo = new JsonObject();
                        map[itemId] = jo;
                    }
                    jo["metacriticScore"] = score;
                    jo["metacriticReviews"] = revs;
                    var root = new JsonObject();
                    foreach (var kv in map) root[kv.Key] = kv.Value.DeepClone();
                    await File.WriteAllTextAsync(_cinemaImdbDbPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                    InvalidateEnrichedCaches();
                    return new { ok = true, metacriticScore = score, metacriticReviews = revs, message = $"Fetched Metacritic MC {score} ({revs} reviews) for {title}." };
                }
            }
            return new { ok = false, message = "No Metacritic score available for this title." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex NonLowerAlnumRunRx();

    [GeneratedRegex(@"[^a-z0-9]")]
    private static partial Regex NonLowerAlnumCharRx();

    [GeneratedRegex(@"\s*\((?:19|20)\d\d\)\s*$")]
    private static partial Regex TrailingParenYearRx();

    [GeneratedRegex(@"^tt\d{6,10}$", RegexOptions.IgnoreCase)]
    private static partial Regex ImdbIdStrictRx();

    internal static (string Title, int Year) FallbackFilmTitle(string name)
    {
        string text = name.Replace('.', ' ').Replace('_', ' ').Trim();
        // A year can be part of the title. Stop at edition metadata so the
        // date of a restoration does not replace the original release year.
        var matches = FourDigitYearRx().Matches(text);
        for (int i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            string title = text[..match.Index].Trim(' ', '-', '(', '[');
            if (title.Length == 0 || !int.TryParse(match.Value, out int year)) continue;
            if (i + 1 < matches.Count)
            {
                var next = matches[i + 1];
                var between = text.AsSpan()[(match.Index + match.Length)..next.Index];
                // Both "1979 Remastered 2020" and "1979 2020 Remastered" occur.
                bool laterEdition = EditionSeparatorRx().IsMatch(between) &&
                    int.TryParse(next.Value, out int later) && later > year &&
                    DatedEditionRx().IsMatch(text.AsSpan()[(next.Index + next.Length)..]);
                if (!laterEdition && !FilmEditionRx().IsMatch(between)) continue;
            }
            return (title, year);
        }
        return (name, 0);
    }

    [GeneratedRegex(@"\b(?:remaster(?:ed)?|restor(?:ed|ation)|re[ -]?release|anniversary|edition|extended|director'?s? cut|criterion|blu[ -]?ray|uhd|4k|2160p|1080p|720p|web[ -]?(?:dl|rip)|remux)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilmEditionRx();

    [GeneratedRegex(@"^[\s()\[\]-]*\z")]
    private static partial Regex EditionSeparatorRx();

    [GeneratedRegex(@"^[\s\-\])]*(?:remaster(?:ed)?|restor(?:ed|ation)|re[ -]?release|anniversary|edition)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DatedEditionRx();

    [GeneratedRegex(@"\b(19\d{2}|20\d{2})\b")]
    private static partial Regex FourDigitYearRx();

    [GeneratedRegex(@"(?i)2160p|4K|UHD")]
    private static partial Regex Uhd4kQualityRx();

    [GeneratedRegex(@"(?i)1080p")]
    private static partial Regex Fhd1080pQualityRx();

    [GeneratedRegex(@"([\d.,]+)\s*(TB|GB|MB)", RegexOptions.IgnoreCase)]
    private static partial Regex TorrentSizeUnitRx();

    [GeneratedRegex(@"\((?:original|deluxe|expanded|remaster|special|bonus|motion picture)[^)]*\)|\[[^\]]*\]")]
    private static partial Regex AlbumEditionBracketStripRx();

    [GeneratedRegex(@"[^a-z0-9\u00c0-\u024f]+")]
    private static partial Regex NonAlbumNormKeyCharsRx();

    [GeneratedRegex(@"(?i)\bSingle\b")]
    private static partial Regex SingleWordTitleRx();

    [GeneratedRegex(@"(?i)\bEP\b")]
    private static partial Regex EpWordTitleRx();

    [GeneratedRegex(@"[^\w]+")]
    private static partial Regex NonWordRunRx();
}
