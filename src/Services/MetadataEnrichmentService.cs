using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class MetadataEnrichmentConfig
{
    public bool AutoEnrichOnStartup { get; set; } = true;
    public int AutoEnrichDelaySec { get; set; } = 18;
    public int AutoEnrichMaxPerBoot { get; set; } = 60;
    public bool AutoEnrichFilms { get; set; } = true;
    public bool AutoEnrichGames { get; set; } = true;
    public bool AutoEnrichTv { get; set; } = true;
    public bool AutoEnrichMusic { get; set; } = true;
    public string SteamGridDbApiKey { get; set; } = "";
    public string IgdbClientId { get; set; } = "";
    public string IgdbClientSecret { get; set; } = "";
}

public sealed partial class MetadataEnrichmentService
{
    private readonly ProcessRunner _runner;
    private TasteDiscoveryAndSpaceService? _taste;
    private TvSeriesService? _tv;
    private GamesCoopAndOverlaysService? _games;
    private CinemaAndSystemService? _cinema;
    private MusicAndQobuzService? _musicQobuz;
    private CollectionsAndMusicDlService? _universalMusic;
    private OptimizedGuideImportAndPcgwService? _pcgw;
    private AchievementsAndJournalService? _ach;

    private static readonly HttpClient Http = CreateClient();
    private static readonly JsonSerializerOptions PrettyOpts = new() { WriteIndented = true };

    private readonly string _cinemaImdbDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "cinema-imdb-db.json");
    private readonly string _gamesMetaDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "games-meta-db.json");
    private readonly string _discoverFilmsDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "discover-films-imdb-db.json");
    private readonly string _discoverGamesDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "discover-games-meta-db.json");
    private readonly string _tvImdbDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "tv-imdb-db.json");
    private readonly string _musicMetaDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "music-meta-db.json");
    private readonly string _presetsPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "filter-presets.json");
    private readonly string _tmdbConfigPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "tmdb-config.json");
    private readonly string _metaConfigPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "metadata-config.json");
    private int _startupScheduled;

    private readonly Lock _fileLock = new();
    private readonly Lock _discoverFilmsLock = new();
    private readonly Lock _discoverGamesLock = new();
    private readonly Lock _tvLock = new();
    private readonly Lock _musicLock = new();
    private readonly Lock _presetLock = new();

    private Dictionary<string, JsonObject>? _discoverFilmsCache;
    private Dictionary<string, JsonObject>? _discoverGamesCache;
    private Dictionary<string, JsonObject>? _tvCache;
    private Dictionary<string, JsonObject>? _musicCache;
    private List<JsonObject>? _presetsCache;

    // In-memory cached Twitch OAuth client-credentials token for IGDB v4 API
    private readonly SemaphoreSlim _igdbAuthLock = new(1, 1);
    private string _igdbAccessToken = "";
    private string _igdbTokenClientId = "";
    private DateTime _igdbTokenExpiresUtc = DateTime.MinValue;

    private CancellationTokenSource? _batchCts;
    private volatile bool _running;
    private string _currentDomain = "";
    private string _currentItem = "";
    private int _done;
    private int _goal;
    private int _errors;
    private string _lastMessage = "Idle — ready to enrich metadata & advisories.";
    private string _lastCompletedUtc = "";

    private static readonly string[] PgKeys = { "NUDITY", "VIOLENCE", "PROFANITY", "ALCOHOL", "FRIGHTENING" };

    public MetadataEnrichmentService(ProcessRunner runner)
    {
        _runner = runner;
    }

    public void AttachServices(
        TasteDiscoveryAndSpaceService taste,
        TvSeriesService tv,
        GamesCoopAndOverlaysService games,
        CinemaAndSystemService cinema,
        MusicAndQobuzService musicQobuz,
        CollectionsAndMusicDlService universalMusic,
        OptimizedGuideImportAndPcgwService? pcgw = null,
        AchievementsAndJournalService? ach = null)
    {
        _taste = taste;
        _tv = tv;
        _games = games;
        _cinema = cinema;
        _musicQobuz = musicQobuz;
        _universalMusic = universalMusic;
        _pcgw = pcgw;
        _ach = ach;
    }

    private static HttpClient CreateClient()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 24);
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(14) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return c;
    }

    private static string NormKey(string? s) =>
        NonLowerAlnumRx().Replace((s ?? "").ToLowerInvariant(), "");

    public static string MakeMusicMetaKey(string? artist, string? title) =>
        $"{NormKey(artist)}|{NormKey(title)}";

    private static void AtomicWriteJson(string path, string json) =>
        AtomicJsonStore.WriteText(path, json);

    private static Dictionary<string, JsonObject> LoadDict(string path)
    {
        var d = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(path);
        if (string.IsNullOrWhiteSpace(raw)) return d;
        try
        {
            var root = JsonNode.Parse(raw)?.AsObject();
            if (root != null)
            {
                foreach (var kv in root)
                    if (kv.Value is JsonObject jo) d[kv.Key] = jo;
            }
        }
        catch { }
        return d;
    }

    private static void SaveDict(string path, Dictionary<string, JsonObject> dict)
    {
        var root = new JsonObject();
        foreach (var kv in dict)
            root[kv.Key] = kv.Value.DeepClone();
        AtomicWriteJson(path, root.ToJsonString(PrettyOpts));
    }

    // ==================== PUBLIC READERS (O(1) CACHE) ====================

    public Dictionary<string, JsonObject> GetTvImdbCache(bool reload = false)
    {
        lock (_tvLock)
        {
            if (reload || _tvCache == null) _tvCache = LoadDict(_tvImdbDbPath);
            return _tvCache;
        }
    }

    public JsonObject? GetTvImdbEntry(string? imdbId, int tvMazeId = 0)
    {
        var cache = GetTvImdbCache();
        if (!string.IsNullOrWhiteSpace(imdbId) && cache.TryGetValue(imdbId.Trim(), out var byImdb))
            return byImdb;
        if (tvMazeId > 0 && cache.TryGetValue($"mz:{tvMazeId}", out var byMz))
            return byMz;
        return null;
    }

    public Dictionary<string, JsonObject> GetMusicMetaCache(bool reload = false)
    {
        lock (_musicLock)
        {
            if (reload || _musicCache == null) _musicCache = LoadDict(_musicMetaDbPath);
            return _musicCache;
        }
    }

    public JsonObject? GetMusicMetaEntry(string? artist, string? title)
    {
        var cache = GetMusicMetaCache();
        string k = MakeMusicMetaKey(artist, title);
        return cache.TryGetValue(k, out var jo) ? jo : null;
    }

    public Dictionary<string, JsonObject> GetDiscoverFilmCache(bool reload = false)
    {
        lock (_discoverFilmsLock)
        {
            if (reload || _discoverFilmsCache == null) _discoverFilmsCache = LoadDict(_discoverFilmsDbPath);
            return _discoverFilmsCache;
        }
    }

    public JsonObject? GetDiscoverFilmEntry(string? imdbId)
    {
        if (string.IsNullOrWhiteSpace(imdbId)) return null;
        var cache = GetDiscoverFilmCache();
        lock (_discoverFilmsLock)
        {
            return cache.TryGetValue(imdbId.Trim(), out var jo) ? jo : null;
        }
    }

    public void SaveDiscoverFilmEntry(string imdbId, JsonObject entry)
    {
        if (string.IsNullOrWhiteSpace(imdbId)) return;
        lock (_discoverFilmsLock)
        {
            var cache = GetDiscoverFilmCache();
            cache[imdbId.Trim()] = (JsonObject)entry.DeepClone();
            SaveDict(_discoverFilmsDbPath, cache);
        }
    }

    public void SaveDiscoverFilmEntriesBatch(IReadOnlyDictionary<string, JsonObject> entries)
    {
        if (entries == null || entries.Count == 0) return;
        lock (_discoverFilmsLock)
        {
            var cache = GetDiscoverFilmCache();
            foreach (var kv in entries)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    cache[kv.Key.Trim()] = (JsonObject)kv.Value.DeepClone();
            }
            SaveDict(_discoverFilmsDbPath, cache);
        }
    }

    public void SaveDiscoverGameEntriesBatch(IReadOnlyDictionary<string, JsonObject> entries)
    {
        if (entries == null || entries.Count == 0) return;
        lock (_discoverGamesLock)
        {
            var cache = GetDiscoverGameCache();
            foreach (var kv in entries)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    cache[kv.Key.Trim()] = (JsonObject)kv.Value.DeepClone();
            }
            SaveDict(_discoverGamesDbPath, cache);
        }
    }

    public void SaveTvImdbEntriesBatch(IEnumerable<(string ImdbId, int TvMazeId, JsonObject Entry)> entries)
    {
        var list = entries?.ToList();
        if (list == null || list.Count == 0) return;
        lock (_tvLock)
        {
            var cache = _tvCache ?? LoadDict(_tvImdbDbPath);
            foreach (var (imdbId, mzId, entry) in list)
            {
                if (!string.IsNullOrWhiteSpace(imdbId)) cache[imdbId.Trim()] = (JsonObject)entry.DeepClone();
                if (mzId > 0) cache[$"mz:{mzId}"] = (JsonObject)entry.DeepClone();
            }
            _tvCache = cache;
            SaveDict(_tvImdbDbPath, cache);
        }
    }

    public Dictionary<string, JsonObject> GetDiscoverGameCache(bool reload = false)
    {
        lock (_discoverGamesLock)
        {
            if (reload || _discoverGamesCache == null) _discoverGamesCache = LoadDict(_discoverGamesDbPath);
            return _discoverGamesCache;
        }
    }

    public JsonObject? GetDiscoverGameEntry(string? steamAppId)
    {
        if (string.IsNullOrWhiteSpace(steamAppId)) return null;
        var cache = GetDiscoverGameCache();
        lock (_discoverGamesLock)
        {
            return cache.TryGetValue(steamAppId.Trim(), out var jo) ? jo : null;
        }
    }

    public void SaveDiscoverGameEntry(string steamAppId, JsonObject entry)
    {
        if (string.IsNullOrWhiteSpace(steamAppId)) return;
        lock (_discoverGamesLock)
        {
            var cache = GetDiscoverGameCache();
            cache[steamAppId.Trim()] = (JsonObject)entry.DeepClone();
            SaveDict(_discoverGamesDbPath, cache);
        }
    }

    // ==================== STATUS & BATCH CONTROL ====================

    public object GetStatus()
    {
        var filmMap = _taste?.GetFilmImdbCache(false) ?? LoadDict(_cinemaImdbDbPath);
        int filmTotal = filmMap.Count;
        int filmEnriched = filmMap.Values.Count(v => v["enrichedV2"]?.GetValue<bool>() == true);
        int filmWithCert = filmMap.Values.Count(v => !string.IsNullOrWhiteSpace(v["certificate"]?.GetValue<string>()));
        int filmWithPg = filmMap.Values.Count(v => v["parentsGuide"] is JsonObject pg && pg.Count > 0);

        var gameMap = _taste?.GetGameMetaCache(false) ?? LoadDict(_gamesMetaDbPath);
        int gameTotal = gameMap.Count;
        int gameEnriched = gameMap.Values.Count(v => v["enrichedV2"]?.GetValue<bool>() == true);
        int gameWithAge = gameMap.Values.Count(v => !string.IsNullOrWhiteSpace(v["esrb"]?.GetValue<string>()) || !string.IsNullOrWhiteSpace(v["pegi"]?.GetValue<string>()) || !string.IsNullOrWhiteSpace(v["usk"]?.GetValue<string>()));
        int gameWithTags = gameMap.Values.Count(v => v["tags"] is JsonArray ta && ta.Count > 0);
        int gameWithDeck = gameMap.Values.Count(v => (v["deckStatus"]?.GetValue<int>() ?? -1) >= 0 && v["deckStatus"] != null);
        int gameMissing = Math.Max(0, gameTotal - gameEnriched);

        var tvList = _tv?.GetRawSeriesSnapshot() ?? new List<TrackedTvSeries>();
        var tvCache = GetTvImdbCache(false);
        int tvEnriched = tvCache.Values.Count(v => v["enrichedV2"]?.GetValue<bool>() == true);

        var musicCache = GetMusicMetaCache(false);
        int musicEnriched = musicCache.Values.Count(v => v["enrichedV2"]?.GetValue<bool>() == true);
        var cfg = ReadMetaConfigModel();

        return new
        {
            ok = true,
            running = _running,
            currentDomain = _currentDomain,
            currentItem = _currentItem,
            done = _done,
            goal = _goal,
            errors = _errors,
            lastMessage = _lastMessage,
            lastCompletedUtc = _lastCompletedUtc,
            autoEnrichOnStartup = cfg.AutoEnrichOnStartup,
            autoEnrichDelaySec = cfg.AutoEnrichDelaySec,
            autoEnrichMaxPerBoot = cfg.AutoEnrichMaxPerBoot,
            autoEnrichDomains = new { films = cfg.AutoEnrichFilms, games = cfg.AutoEnrichGames, tv = cfg.AutoEnrichTv, music = cfg.AutoEnrichMusic },
            hasSteamGridDbKey = !string.IsNullOrWhiteSpace(cfg.SteamGridDbApiKey),
            hasIgdbCredentials = !string.IsNullOrWhiteSpace(cfg.IgdbClientId) && !string.IsNullOrWhiteSpace(cfg.IgdbClientSecret),
            domains = new
            {
                films = new { total = filmTotal, enriched = filmEnriched, withCert = filmWithCert, withParentsGuide = filmWithPg, missing = Math.Max(0, filmTotal - filmEnriched) },
                games = new { total = gameTotal, enriched = gameEnriched, withAgeRating = gameWithAge, withTags = gameWithTags, withDeck = gameWithDeck, missing = gameMissing },
                tv = new { total = tvList.Count, cachedEntries = tvCache.Count, enriched = tvEnriched },
                music = new { cachedEntries = musicCache.Count, enriched = musicEnriched }
            }
        };
    }

    public object StopBatch()
    {
        try { _batchCts?.Cancel(); } catch { }
        _lastMessage = "Stop requested — saving progress...";
        return new { ok = true, message = _lastMessage };
    }

    private (bool Enabled, int DelaySec, int MaxPerBoot) ReadMetaConfig()
    {
        var full = ReadMetaConfigFull();
        return (full.Enabled, full.DelaySec, full.MaxPerBoot);
    }

    private static string MaskSecretKey(string? key)
    {
        string k = (key ?? "").Trim();
        if (k.Length == 0) return "";
        return k.Length >= 8 ? $"{k[..4]}...{k[^4..]}" : "****";
    }

    private MetadataEnrichmentConfig ReadMetaConfigModel()
    {
        try
        {
            if (!File.Exists(_metaConfigPath)) return new MetadataEnrichmentConfig();
            var j = JsonNode.Parse(File.ReadAllText(_metaConfigPath));
            string sgdb = (j?["steamGridDbApiKey"]?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrEmpty(sgdb))
                sgdb = Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret("STEAMGRIDDB_API_KEY");
            string igdbId = (j?["igdbClientId"]?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrEmpty(igdbId))
                igdbId = Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret("IGDB_CLIENT_ID");
            string igdbSec = (j?["igdbClientSecret"]?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrEmpty(igdbSec))
                igdbSec = Wave5CloudPerksAndEcosystemService.TryGetHydratedVaultSecret("IGDB_CLIENT_SECRET");

            return new MetadataEnrichmentConfig
            {
                AutoEnrichOnStartup = j?["autoEnrichOnStartup"]?.GetValue<bool>() ?? true,
                AutoEnrichDelaySec = Math.Clamp(j?["autoEnrichDelaySec"]?.GetValue<int>() ?? 18, 5, 180),
                AutoEnrichMaxPerBoot = Math.Clamp(j?["autoEnrichMaxPerBoot"]?.GetValue<int>() ?? 60, 10, 500),
                AutoEnrichFilms = j?["autoEnrichFilms"]?.GetValue<bool>() ?? true,
                AutoEnrichGames = j?["autoEnrichGames"]?.GetValue<bool>() ?? true,
                AutoEnrichTv = j?["autoEnrichTv"]?.GetValue<bool>() ?? true,
                AutoEnrichMusic = j?["autoEnrichMusic"]?.GetValue<bool>() ?? true,
                SteamGridDbApiKey = sgdb,
                IgdbClientId = igdbId,
                IgdbClientSecret = igdbSec
            };
        }
        catch { return new MetadataEnrichmentConfig(); }
    }

    private (bool Enabled, int DelaySec, int MaxPerBoot, bool Films, bool Games, bool Tv, bool Music, string SteamGridDbApiKey) ReadMetaConfigFull()
    {
        var m = ReadMetaConfigModel();
        return (m.AutoEnrichOnStartup, m.AutoEnrichDelaySec, m.AutoEnrichMaxPerBoot, m.AutoEnrichFilms, m.AutoEnrichGames, m.AutoEnrichTv, m.AutoEnrichMusic, m.SteamGridDbApiKey);
    }

    private void PersistMetaConfigModel(MetadataEnrichmentConfig cfg)
    {
        var obj = new JsonObject
        {
            ["autoEnrichOnStartup"] = cfg.AutoEnrichOnStartup,
            ["autoEnrichDelaySec"] = cfg.AutoEnrichDelaySec,
            ["autoEnrichMaxPerBoot"] = cfg.AutoEnrichMaxPerBoot,
            ["autoEnrichFilms"] = cfg.AutoEnrichFilms,
            ["autoEnrichGames"] = cfg.AutoEnrichGames,
            ["autoEnrichTv"] = cfg.AutoEnrichTv,
            ["autoEnrichMusic"] = cfg.AutoEnrichMusic,
            ["updatedAt"] = DateTime.UtcNow.ToString("o")
        };
        if (!string.IsNullOrWhiteSpace(cfg.SteamGridDbApiKey))
            obj["steamGridDbApiKey"] = cfg.SteamGridDbApiKey;
        if (!string.IsNullOrWhiteSpace(cfg.IgdbClientId))
            obj["igdbClientId"] = cfg.IgdbClientId;
        if (!string.IsNullOrWhiteSpace(cfg.IgdbClientSecret))
            obj["igdbClientSecret"] = cfg.IgdbClientSecret;
        AtomicWriteJson(_metaConfigPath, obj.ToJsonString(PrettyOpts));
    }

    public bool GetAutoEnrichOnStartup() => ReadMetaConfigModel().AutoEnrichOnStartup;

    public void SetAutoEnrichOnStartup(bool enabled)
    {
        var cur = ReadMetaConfigModel();
        cur.AutoEnrichOnStartup = enabled;
        PersistMetaConfigModel(cur);
    }

    public object GetMetaConfig()
    {
        var cfg = ReadMetaConfigModel();
        bool hasSgdb = !string.IsNullOrWhiteSpace(cfg.SteamGridDbApiKey);
        bool hasIgdb = !string.IsNullOrWhiteSpace(cfg.IgdbClientId) && !string.IsNullOrWhiteSpace(cfg.IgdbClientSecret);
        return new
        {
            ok = true,
            autoEnrichOnStartup = cfg.AutoEnrichOnStartup,
            autoEnrichDelaySec = cfg.AutoEnrichDelaySec,
            autoEnrichMaxPerBoot = cfg.AutoEnrichMaxPerBoot,
            autoEnrichDomains = new { films = cfg.AutoEnrichFilms, games = cfg.AutoEnrichGames, tv = cfg.AutoEnrichTv, music = cfg.AutoEnrichMusic },
            hasSteamGridDbKey = hasSgdb,
            maskedSteamGridDbKey = MaskSecretKey(cfg.SteamGridDbApiKey),
            hasIgdbCredentials = hasIgdb,
            igdbClientId = cfg.IgdbClientId,
            maskedIgdbClientSecret = MaskSecretKey(cfg.IgdbClientSecret)
        };
    }

    public object SaveMetaConfig(JsonElement body)
    {
        var cur = ReadMetaConfigModel();
        bool BoolOpt(string key, bool def) =>
            body.TryGetProperty(key, out var el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
                ? el.GetBoolean() : def;
        cur.AutoEnrichOnStartup = BoolOpt("autoEnrichOnStartup", cur.AutoEnrichOnStartup);
        cur.AutoEnrichFilms = BoolOpt("autoEnrichFilms", cur.AutoEnrichFilms);
        cur.AutoEnrichGames = BoolOpt("autoEnrichGames", cur.AutoEnrichGames);
        cur.AutoEnrichTv = BoolOpt("autoEnrichTv", cur.AutoEnrichTv);
        cur.AutoEnrichMusic = BoolOpt("autoEnrichMusic", cur.AutoEnrichMusic);
        if (body.TryGetProperty("autoEnrichDelaySec", out var dEl) && dEl.ValueKind == JsonValueKind.Number)
            cur.AutoEnrichDelaySec = Math.Clamp(dEl.GetInt32(), 5, 180);
        if (body.TryGetProperty("autoEnrichMaxPerBoot", out var mEl) && mEl.ValueKind == JsonValueKind.Number)
            cur.AutoEnrichMaxPerBoot = Math.Clamp(mEl.GetInt32(), 10, 500);

        bool sgdbChanged = false;
        if (BoolOpt("clearSteamGridDbKey", false))
        {
            cur.SteamGridDbApiKey = "";
            sgdbChanged = true;
        }
        else if (body.TryGetProperty("steamGridDbApiKey", out var sgEl) && sgEl.ValueKind == JsonValueKind.String)
        {
            string v = (sgEl.GetString() ?? "").Trim();
            if (v != "••••••••")
            {
                cur.SteamGridDbApiKey = v;
                sgdbChanged = true;
            }
        }

        bool igdbChanged = false;
        if (BoolOpt("clearIgdbCredentials", false))
        {
            cur.IgdbClientId = "";
            cur.IgdbClientSecret = "";
            igdbChanged = true;
        }
        else
        {
            if (body.TryGetProperty("igdbClientId", out var icEl) && icEl.ValueKind == JsonValueKind.String)
            {
                string cid = (icEl.GetString() ?? "").Trim();
                if (cid != "••••••••")
                {
                    cur.IgdbClientId = cid;
                    igdbChanged = true;
                }
            }
            if (body.TryGetProperty("igdbClientSecret", out var isEl) && isEl.ValueKind == JsonValueKind.String)
            {
                string sec = (isEl.GetString() ?? "").Trim();
                if (sec != "••••••••" && sec != "****" && sec != MaskSecretKey(cur.IgdbClientSecret))
                {
                    cur.IgdbClientSecret = sec;
                    igdbChanged = true;
                }
            }
        }

        if (igdbChanged)
        {
            _igdbAccessToken = "";
            _igdbTokenClientId = "";
            _igdbTokenExpiresUtc = DateTime.MinValue;
        }

        PersistMetaConfigModel(cur);
        bool hasSgdb = !string.IsNullOrWhiteSpace(cur.SteamGridDbApiKey);
        bool hasIgdb = !string.IsNullOrWhiteSpace(cur.IgdbClientId) && !string.IsNullOrWhiteSpace(cur.IgdbClientSecret);
        string msg = igdbChanged
            ? (hasIgdb ? "Saved optional IGDB / Twitch OAuth credentials locally." : "Cleared IGDB credentials — running keyless Steam / GOG / PCGW fallback.")
            : (sgdbChanged
                ? (hasSgdb ? "Saved optional SteamGridDB API key locally." : "Cleared SteamGridDB API key — running keyless Steam CDN & GOG fallback.")
                : (cur.AutoEnrichOnStartup
                    ? $"Auto-Enrich on startup ENABLED (up to {cur.AutoEnrichMaxPerBoot} missing items after {cur.AutoEnrichDelaySec}s)."
                    : "Auto-Enrich on startup paused — manual Enrich buttons remain available."));
        return new
        {
            ok = true,
            autoEnrichOnStartup = cur.AutoEnrichOnStartup,
            autoEnrichDelaySec = cur.AutoEnrichDelaySec,
            autoEnrichMaxPerBoot = cur.AutoEnrichMaxPerBoot,
            autoEnrichDomains = new { films = cur.AutoEnrichFilms, games = cur.AutoEnrichGames, tv = cur.AutoEnrichTv, music = cur.AutoEnrichMusic },
            hasSteamGridDbKey = hasSgdb,
            maskedSteamGridDbKey = MaskSecretKey(cur.SteamGridDbApiKey),
            hasIgdbCredentials = hasIgdb,
            igdbClientId = cur.IgdbClientId,
            maskedIgdbClientSecret = MaskSecretKey(cur.IgdbClientSecret),
            message = msg
        };
    }

    public object ClearMetadataCache(string domain = "all", string? singleKey = null)
    {
        if (_running) return new { ok = false, message = "Stop active enrichment before clearing metadata cache." };
        string dom = (domain ?? "all").Trim().ToLowerInvariant();
        int removed = 0;

        int ClearFile(string path, Lock syncLock, Action? resetMem)
        {
            lock (syncLock)
            {
                var d = LoadDict(path);
                int cnt = 0;
                if (!string.IsNullOrWhiteSpace(singleKey))
                {
                    if (d.Remove(singleKey.Trim())) cnt = 1;
                }
                else
                {
                    cnt = d.Count;
                    d.Clear();
                }
                SaveDict(path, d);
                resetMem?.Invoke();
                return cnt;
            }
        }

        if (dom is "all" or "films" or "film") removed += ClearFile(_cinemaImdbDbPath, _fileLock, () => _taste?.InvalidateEnrichedCaches());
        if (dom is "all" or "games" or "game") removed += ClearFile(_gamesMetaDbPath, _fileLock, () => _taste?.InvalidateEnrichedCaches());
        if (dom is "all" or "tv" or "tvseries") removed += ClearFile(_tvImdbDbPath, _tvLock, () => _tvCache = null);
        if (dom is "all" or "music") removed += ClearFile(_musicMetaDbPath, _musicLock, () => _musicCache = null);

        _runner.Log("Metadata Enrich", $"Cleared {removed} cached metadata entry(s) for '{dom}'{(string.IsNullOrWhiteSpace(singleKey) ? "" : $" ({singleKey})")}.");
        return new
        {
            ok = true,
            domain = dom,
            removed,
            status = GetStatus(),
            message = removed > 0
                ? $"Cleared {removed} cached metadata record(s) in '{dom}'!"
                : $"Metadata cache for '{dom}' was already empty."
        };
    }

    public void ScheduleStartupAutoEnrich()
    {
        if (Interlocked.Exchange(ref _startupScheduled, 1) == 1) return;
        var (en, del, mx) = ReadMetaConfig();
        if (!en) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(del));
                var (stillOn, _, maxItems) = ReadMetaConfig();
                if (!stillOn || _running) return;
                _runner.Log("Metadata Enrich", $"Auto-enrich startup check starting (cap: {maxItems} missing items/domain)...");
                StartBatchEnrichment("all", maxItems: maxItems, forceRefresh: false);
            }
            catch { }
        });
    }

    public object StartBatchEnrichment(string domain, int maxItems = 0, bool forceRefresh = false)
    {
        if (_running)
            return new { ok = false, running = true, message = $"Enrichment already running ({_currentDomain}: {_done}/{_goal})." };

        string d = (domain ?? "all").Trim().ToLowerInvariant();
        if (d is not ("films" or "tv" or "games" or "music" or "all"))
            return new { ok = false, message = "Invalid domain. Use films, tv, games, music, or all." };

        _batchCts?.Dispose();
        _batchCts = new CancellationTokenSource();
        var ct = _batchCts.Token;
        _running = true;
        _done = 0;
        _goal = 0;
        _errors = 0;
        _currentDomain = d;
        _currentItem = "Preparing queue...";
        _lastMessage = $"Starting {d} metadata & advisory enrichment...";

        _ = Task.Run(async () =>
        {
            try
            {
                if (d is "films" or "all") await RunFilmsBatchAsync(maxItems, forceRefresh, ct);
                if (!ct.IsCancellationRequested && d is "tv" or "all") await RunTvBatchAsync(maxItems, forceRefresh, ct);
                if (!ct.IsCancellationRequested && d is "games" or "all") await RunGamesBatchAsync(maxItems, forceRefresh, ct);
                if (!ct.IsCancellationRequested && d is "music" or "all") await RunMusicBatchAsync(maxItems, forceRefresh, ct);

                _lastCompletedUtc = DateTime.UtcNow.ToString("o");
                _lastMessage = ct.IsCancellationRequested
                    ? $"Stopped after {_done}/{_goal} ({_errors} errors). Progress saved to disk."
                    : $"Finished enriching {_done} items ({_errors} skipped/errors).";
                _runner.Log("Metadata Enrich", _lastMessage);
            }
            catch (Exception ex)
            {
                _lastMessage = $"Enrichment stopped: {ex.Message}";
            }
            finally
            {
                _running = false;
                _currentDomain = "";
                _currentItem = "";
                _taste?.InvalidateEnrichedCaches();
            }
        });

        return new { ok = true, started = true, domain = d, message = _lastMessage };
    }

    // ==================== FILM & TV (IMDB GRAPHQL) ====================

    private async Task RunFilmsBatchAsync(int maxItems, bool forceRefresh, CancellationToken ct)
    {
        _currentDomain = "films";
        Dictionary<string, JsonObject> filmMap;
        lock (_fileLock) { filmMap = LoadDict(_cinemaImdbDbPath); }

        var todo = filmMap
            .Where(kv =>
            {
                string id = kv.Value["imdbId"]?.GetValue<string>() ?? "";
                if (!id.StartsWith("tt", StringComparison.OrdinalIgnoreCase)) return false;
                return forceRefresh || kv.Value["enrichedV2"]?.GetValue<bool>() != true;
            })
            .ToList();
        if (maxItems > 0) todo = todo.Take(maxItems).ToList();

        _goal += todo.Count;
        int unsaved = 0;
        foreach (var kv in todo)
        {
            if (ct.IsCancellationRequested) break;
            string imdbId = kv.Value["imdbId"]?.GetValue<string>() ?? "";
            string title = kv.Value["imdbTitle"]?.GetValue<string>() ?? imdbId;
            _currentItem = $"Film: {title}";
            try
            {
                var patch = await FetchImdbRichMetadataAsync(imdbId, ct);
                if (patch != null)
                {
                    MergeImdbPatch(kv.Value, patch);
                    unsaved++;
                }
                else _errors++;
            }
            catch { _errors++; }
            _done++;

            if (unsaved >= 12)
            {
                lock (_fileLock) { SaveDict(_cinemaImdbDbPath, filmMap); }
                _taste?.GetFilmImdbCache(true);
                _taste?.InvalidateEnrichedCaches();
                unsaved = 0;
            }
            await SafeDelayAsync(240, ct);
        }

        if (unsaved > 0)
        {
            lock (_fileLock) { SaveDict(_cinemaImdbDbPath, filmMap); }
            _taste?.GetFilmImdbCache(true);
            _taste?.InvalidateEnrichedCaches();
        }
    }

    private async Task RunTvBatchAsync(int maxItems, bool forceRefresh, CancellationToken ct)
    {
        _currentDomain = "tv";
        var shows = _tv?.GetRawSeriesSnapshot() ?? new List<TrackedTvSeries>();
        var todo = shows.Where(s =>
        {
            var cached = GetTvImdbEntry(s.ImdbId, s.TvMazeId);
            return forceRefresh || cached == null || cached["enrichedV2"]?.GetValue<bool>() != true;
        }).ToList();
        if (maxItems > 0) todo = todo.Take(maxItems).ToList();

        _goal += todo.Count;
        foreach (var s in todo)
        {
            if (ct.IsCancellationRequested) break;
            _currentItem = $"TV: {s.Title}";
            try
            {
                var res = await EnrichSingleTvAsync(s.Id, s.ImdbId, s.TvMazeId, ct);
                if (res == null) _errors++;
            }
            catch { _errors++; }
            _done++;
            await SafeDelayAsync(280, ct);
        }
    }

    public async Task<JsonObject?> EnrichSingleFilmAsync(string filmId, string imdbId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imdbId) || !imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            return null;
        var patch = await FetchImdbRichMetadataAsync(imdbId.Trim(), ct)
                 ?? await FetchTmdbOrWikidataFilmFallbackAsync(imdbId.Trim(), ct);
        if (patch == null) return null;

        lock (_fileLock)
        {
            var map = LoadDict(_cinemaImdbDbPath);
            string key = !string.IsNullOrWhiteSpace(filmId) ? filmId : imdbId;
            if (!map.TryGetValue(key, out var existing))
            {
                existing = new JsonObject { ["imdbId"] = imdbId.Trim() };
                map[key] = existing;
            }
            MergeImdbPatch(existing, patch);
            SaveDict(_cinemaImdbDbPath, map);
        }
        _taste?.GetFilmImdbCache(true);
        _taste?.InvalidateEnrichedCaches();
        return patch;
    }

    public async Task<JsonObject?> EnrichSingleTvAsync(string tvId, string? imdbId, int tvMazeId, CancellationToken ct = default)
    {
        string resolvedImdb = (imdbId ?? "").Trim();
        string network = "";
        string originCountry = "";
        string primaryLang = "";
        int avgRuntime = 0;

        if (tvMazeId > 0)
        {
            try
            {
                string raw = await Http.GetStringAsync($"https://api.tvmaze.com/shows/{tvMazeId}", ct);
                var sh = JsonNode.Parse(raw);
                if (sh != null)
                {
                    if (string.IsNullOrWhiteSpace(resolvedImdb))
                        resolvedImdb = sh["externals"]?["imdb"]?.GetValue<string>() ?? "";
                    network = sh["network"]?["name"]?.GetValue<string>() ?? sh["webChannel"]?["name"]?.GetValue<string>() ?? "";
                    originCountry = sh["network"]?["country"]?["code"]?.GetValue<string>() ?? sh["webChannel"]?["country"]?["code"]?.GetValue<string>() ?? "";
                    primaryLang = sh["language"]?.GetValue<string>() ?? "";
                    avgRuntime = sh["averageRuntime"]?.GetValue<int>() ?? sh["runtime"]?.GetValue<int>() ?? 0;
                }
            }
            catch { }
        }

        JsonObject? entry = null;
        if (!string.IsNullOrWhiteSpace(resolvedImdb) && resolvedImdb.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            entry = await FetchImdbRichMetadataAsync(resolvedImdb, ct)
                 ?? await FetchTmdbOrWikidataFilmFallbackAsync(resolvedImdb, ct);

        if (entry == null)
        {
            if (string.IsNullOrWhiteSpace(network) && string.IsNullOrWhiteSpace(primaryLang)) return null;
            entry = new JsonObject { ["imdbId"] = resolvedImdb, ["enrichedV2"] = false };
        }
        if (!string.IsNullOrWhiteSpace(network)) entry["network"] = network;
        if (!string.IsNullOrWhiteSpace(originCountry) && (entry["countries"] as JsonArray)?.Count is null or 0)
            entry["countries"] = new JsonArray(originCountry);
        if (!string.IsNullOrWhiteSpace(primaryLang) && (entry["languages"] as JsonArray)?.Count is null or 0)
            entry["languages"] = new JsonArray(primaryLang);
        if (avgRuntime > 0) entry["avgRuntimeMin"] = avgRuntime;

        lock (_tvLock)
        {
            var cache = _tvCache ?? LoadDict(_tvImdbDbPath);
            if (!string.IsNullOrWhiteSpace(resolvedImdb)) cache[resolvedImdb] = entry.DeepClone().AsObject();
            if (tvMazeId > 0) cache[$"mz:{tvMazeId}"] = entry.DeepClone().AsObject();
            _tvCache = cache;
            SaveDict(_tvImdbDbPath, cache);
        }
        return entry;
    }

    private async Task<JsonObject?> FetchImdbRichMetadataAsync(string imdbId, CancellationToken ct)
    {
        const string gql = """
            query($id: ID!) {
              title(id: $id) {
                id
                titleText { text }
                releaseYear { year }
                certificate { rating ratingReason country { id } }
                certificates(first: 40) { edges { node { rating country { id } } } }
                parentsGuide {
                  categories {
                    category { id }
                    severity { text }
                    guideItems(first: 10) { total edges { node { isSpoiler text { plainText } } } }
                    severityBreakdown { text votedFor }
                  }
                }
                keywords(first: 40) { edges { node { keyword { text { text } } } } }
                countriesOfOrigin { countries { id text } }
                spokenLanguages { spokenLanguages { text } }
                companyCredits(first: 4, filter: { categories: ["production"] }) { edges { node { company { companyText { text } } } } }
                ratingsSummary { aggregateRating voteCount }
                metacritic { metascore { score reviewCount } }
                runtime { seconds }
                titleGenres { genres { genre { text } } }
              }
            }
            """;

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.graphql.imdb.com/");
        req.Headers.Add("x-imdb-client-name", "imdb-web-next");
        req.Content = new StringContent(
            JsonSerializer.Serialize(new { query = gql, variables = new { id = imdbId } }),
            Encoding.UTF8,
            "application/json");

        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        string body = await resp.Content.ReadAsStringAsync(ct);
        var titleNode = JsonNode.Parse(body)?["data"]?["title"]?.AsObject();
        if (titleNode == null) return null;

        return ParseImdbGraphQlTitleNode(imdbId, titleNode);
    }

    /// <summary>
    /// Hydrates up to 25 IMDb IDs in a SINGLE aliased GraphQL HTTP POST (~1.3s for 25 titles instead of 25 separate round-trips!).
    /// </summary>
    private async Task<Dictionary<string, JsonObject>> FetchImdbRichMetadataBatchAsync(IReadOnlyList<string> imdbIds, CancellationToken ct)
    {
        var outMap = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        if (imdbIds == null || imdbIds.Count == 0) return outMap;

        var cleanIds = imdbIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && ImdbIdRx().IsMatch(id.Trim()))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (cleanIds.Count == 0) return outMap;

        const string frag = """
            fragment GridMeta on Title {
              id
              certificate { rating ratingReason country { id } }
              certificates(first: 30) { edges { node { rating country { id } } } }
              parentsGuide {
                categories {
                  category { id }
                  severity { text }
                  guideItems(first: 2) { total edges { node { isSpoiler text { plainText } } } }
                  severityBreakdown { text votedFor }
                }
              }
              keywords(first: 24) { edges { node { keyword { text { text } } } } }
              countriesOfOrigin { countries { id text } }
              spokenLanguages { spokenLanguages { text } }
              companyCredits(first: 3, filter: { categories: ["production"] }) { edges { node { company { companyText { text } } } } }
              ratingsSummary { aggregateRating voteCount }
              metacritic { metascore { score reviewCount } }
              runtime { seconds }
              titleGenres { genres { genre { text } } }
            }
            """;

        var sb = new StringBuilder();
        sb.AppendLine("query {");
        for (int i = 0; i < cleanIds.Count; i++)
            sb.Append("  t").Append(i).Append(": title(id: \"").Append(cleanIds[i]).AppendLine("\") { ...GridMeta }");
        sb.AppendLine("}");
        sb.Append(frag);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.graphql.imdb.com/");
            req.Headers.Add("x-imdb-client-name", "imdb-web-next");
            req.Content = new StringContent(JsonSerializer.Serialize(new { query = sb.ToString() }), Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                string body = await resp.Content.ReadAsStringAsync(ct);
                var dataObj = JsonNode.Parse(body)?["data"]?.AsObject();
                if (dataObj != null)
                {
                    for (int i = 0; i < cleanIds.Count; i++)
                    {
                        if (dataObj[$"t{i}"] is JsonObject tNode)
                        {
                            string id = cleanIds[i];
                            outMap[id] = ParseImdbGraphQlTitleNode(id, tNode);
                        }
                    }
                    if (outMap.Count > 0) return outMap;
                }
            }
        }
        catch { }

        // Fallback: individual fetch if aliased batch was rejected or partially interrupted
        using var fbSem = new SemaphoreSlim(6);
        var fbTasks = cleanIds.Select(async id =>
        {
            await fbSem.WaitAsync(ct);
            try
            {
                var single = await FetchImdbRichMetadataAsync(id, ct);
                if (single != null)
                {
                    lock (outMap) outMap[id] = single;
                }
            }
            catch { }
            finally { fbSem.Release(); }
        });
        await Task.WhenAll(fbTasks);
        return outMap;
    }

    private static JsonObject ParseImdbGraphQlTitleNode(string imdbId, JsonObject titleNode)
    {

        string cert = titleNode["certificate"]?["rating"]?.GetValue<string>() ?? "";
        string certCountry = titleNode["certificate"]?["country"]?["id"]?.GetValue<string>() ?? "";
        string ratingReason = titleNode["certificate"]?["ratingReason"]?.GetValue<string>() ?? "";
        string fsk = "";
        string bbfc = "";
        var certSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(cert))
            certSet.Add(!string.IsNullOrWhiteSpace(certCountry) ? $"{certCountry}:{cert}" : cert);

        if (titleNode["certificates"]?["edges"] is JsonArray certEdges)
        {
            foreach (var e in certEdges)
            {
                string cid = e?["node"]?["country"]?["id"]?.GetValue<string>() ?? "";
                string r = e?["node"]?["rating"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(r)) continue;
                if (cid.Equals("DE", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(fsk))
                {
                    fsk = r;
                    certSet.Add($"DE:{r}");
                }
                else if (cid.Equals("GB", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(bbfc))
                {
                    bbfc = r;
                    certSet.Add($"GB:{r}");
                }
                else if (cid.Equals("US", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(cert)) cert = r;
                    certSet.Add($"US:{r}");
                }
            }
        }

        var pgObj = new JsonObject();
        if (titleNode["parentsGuide"]?["categories"] is JsonArray cats)
        {
            foreach (var c in cats)
            {
                string catId = (c?["category"]?["id"]?.GetValue<string>() ?? "").ToUpperInvariant();
                if (!PgKeys.Contains(catId)) continue;
                string sev = c?["severity"]?["text"]?.GetValue<string>() ?? "Unknown";
                int items = c?["guideItems"]?["total"]?.GetValue<int>() ?? 0;
                var nsNotes = new JsonArray();
                if (c?["guideItems"]?["edges"] is JsonArray giEdges)
                {
                    foreach (var ge in giEdges)
                    {
                        if (ge?["node"]?["isSpoiler"]?.GetValue<bool>() == true) continue;
                        string txt = (ge?["node"]?["text"]?["plainText"]?.GetValue<string>() ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(txt)) continue;
                        if (txt.Length > 260) txt = txt[..260] + "…";
                        nsNotes.Add(txt);
                        if (nsNotes.Count >= 8) break;
                    }
                }
                var votes = new JsonObject { ["none"] = 0, ["mild"] = 0, ["moderate"] = 0, ["severe"] = 0 };
                if (c?["severityBreakdown"] is JsonArray brk)
                {
                    foreach (var b in brk)
                    {
                        string bt = (b?["text"]?.GetValue<string>() ?? "").ToLowerInvariant();
                        int vc = b?["votedFor"]?.GetValue<int>() ?? 0;
                        if (bt is "none" or "mild" or "moderate" or "severe")
                            votes[bt] = vc;
                    }
                }
                pgObj[catId.ToLowerInvariant()] = new JsonObject
                {
                    ["severity"] = sev,
                    ["items"] = items,
                    ["votes"] = votes,
                    ["nonSpoilerNotes"] = nsNotes
                };
            }
        }

        var keywords = new JsonArray();
        var kwSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (titleNode["keywords"]?["edges"] is JsonArray kwEdges)
        {
            foreach (var e in kwEdges)
            {
                string kw = (e?["node"]?["keyword"]?["text"]?["text"]?.GetValue<string>() ?? "").Trim();
                if (!string.IsNullOrWhiteSpace(kw) && kwSeen.Add(kw))
                    keywords.Add(kw);
            }
        }

        var countries = new JsonArray();
        if (titleNode["countriesOfOrigin"]?["countries"] is JsonArray coArr)
        {
            foreach (var c in coArr)
            {
                string id = c?["id"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(id)) countries.Add(id);
            }
        }

        var langs = new JsonArray();
        if (titleNode["spokenLanguages"]?["spokenLanguages"] is JsonArray lArr)
        {
            foreach (var l in lArr)
            {
                string txt = l?["text"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(txt)) langs.Add(txt);
            }
        }

        var studios = new JsonArray();
        if (titleNode["companyCredits"]?["edges"] is JsonArray scArr)
        {
            foreach (var e in scArr)
            {
                string nm = e?["node"]?["company"]?["companyText"]?["text"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(nm)) studios.Add(nm);
            }
        }

        var genres = new JsonArray();
        if (titleNode["titleGenres"]?["genres"] is JsonArray gArr)
        {
            foreach (var g in gArr)
            {
                string gn = g?["genre"]?["text"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(gn)) genres.Add(gn);
            }
        }

        double rating = titleNode["ratingsSummary"]?["aggregateRating"]?.GetValue<double>() ?? 0;
        int votesCount = titleNode["ratingsSummary"]?["voteCount"]?.GetValue<int>() ?? 0;
        int mcScore = titleNode["metacritic"]?["metascore"]?["score"]?.GetValue<int>() ?? 0;
        int mcReviews = titleNode["metacritic"]?["metascore"]?["reviewCount"]?.GetValue<int>() ?? 0;
        int runtimeSec = titleNode["runtime"]?["seconds"]?.GetValue<int>() ?? 0;

        return new JsonObject
        {
            ["imdbId"] = imdbId,
            ["certificate"] = cert,
            ["ratingReason"] = ratingReason,
            ["fsk"] = fsk,
            ["bbfc"] = bbfc,
            ["certificates"] = new JsonArray(certSet.Select(x => (JsonNode)x).ToArray()),
            ["parentsGuide"] = pgObj,
            ["keywords"] = keywords,
            ["countries"] = countries,
            ["languages"] = langs,
            ["studios"] = studios,
            ["genres"] = genres,
            ["rating"] = rating,
            ["votes"] = votesCount,
            ["metacriticScore"] = mcScore,
            ["metacriticReviews"] = mcReviews,
            ["runtimeMin"] = runtimeSec > 0 ? runtimeSec / 60 : 0,
            ["enrichedV2"] = true,
            ["enrichedUtc"] = DateTime.UtcNow.ToString("o")
        };
    }

    private static void MergeImdbPatch(JsonObject target, JsonObject patch)
    {
        foreach (var k in new[] { "ratingReason", "fsk", "bbfc", "certificates", "parentsGuide", "keywords", "countries", "languages", "studios", "enrichedV2", "enrichedUtc" })
        {
            if (patch[k] != null) target[k] = patch[k]!.DeepClone();
        }
        if (string.IsNullOrWhiteSpace(target["certificate"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(patch["certificate"]?.GetValue<string>()))
            target["certificate"] = patch["certificate"]!.DeepClone();
        if ((target["rating"]?.GetValue<double>() ?? 0) <= 0 && (patch["rating"]?.GetValue<double>() ?? 0) > 0)
            target["rating"] = patch["rating"]!.DeepClone();
        if ((target["votes"]?.GetValue<int>() ?? 0) <= 0 && (patch["votes"]?.GetValue<int>() ?? 0) > 0)
            target["votes"] = patch["votes"]!.DeepClone();
        if ((target["metacriticScore"]?.GetValue<int>() ?? 0) <= 0 && (patch["metacriticScore"]?.GetValue<int>() ?? 0) > 0)
            target["metacriticScore"] = patch["metacriticScore"]!.DeepClone();
        if ((target["metacriticReviews"]?.GetValue<int>() ?? 0) <= 0 && (patch["metacriticReviews"]?.GetValue<int>() ?? 0) > 0)
            target["metacriticReviews"] = patch["metacriticReviews"]!.DeepClone();
        if ((target["runtimeMin"]?.GetValue<int>() ?? 0) <= 0 && (patch["runtimeMin"]?.GetValue<int>() ?? 0) > 0)
            target["runtimeMin"] = patch["runtimeMin"]!.DeepClone();
        if (((target["genres"] as JsonArray)?.Count ?? 0) == 0 && (patch["genres"] as JsonArray)?.Count > 0)
            target["genres"] = patch["genres"]!.DeepClone();
    }

    // ==================== GAMES (STEAM APPDETAILS + DECK + STEAMSPY + METACRITIC + STORAGE) ====================

    private static readonly Dictionary<string, string> KnownMigratedSteamTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["905370"] = "Conqueror's Blade",
        ["835570"] = "Conqueror's Blade"
    };

    private static readonly Dictionary<string, double> KnownNonSteamFootprintsGb = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fortnite"] = 66.5,
        ["valorant"] = 45.0,
        ["genshinimpact"] = 85.0,
        ["leagueoflegends"] = 25.0,
        ["minecraft"] = 4.0
    };

    public static bool IsPlaceholderStoreTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) || PlaceholderStoreTitleRx().IsMatch(title.Trim());

    public static string? ResolveKnownMigratedSteamTitle(string? steamAppId) =>
        !string.IsNullOrWhiteSpace(steamAppId) && KnownMigratedSteamTitles.TryGetValue(steamAppId.Trim(), out var real)
            ? real
            : null;

    public static double ParseStorageRequirementGb(string? htmlOrText)
    {
        if (string.IsNullOrWhiteSpace(htmlOrText)) return 0;
        string plain = StripHtml(htmlOrText);
        if (string.IsNullOrWhiteSpace(plain)) return 0;

        // 1. Labeled storage requirement (e.g. "Storage: 85 GB", "Hard Drive: 40 GB", "Storage: 60 SSD GB available space", "Storage: 400 MB")
        var labeled = LabeledStorageReqRx().Match(plain);
        if (!labeled.Success)
        {
            // 2. Unlabeled "XX GB available space" / "takes XX GB of disk space" (never matching "16 GB RAM" or "8 GB VRAM")
            labeled = UnlabeledStorageReqRx().Match(plain);
        }
        if (!labeled.Success) return 0;

        string numRaw = !string.IsNullOrEmpty(labeled.Groups[1].Value) ? labeled.Groups[1].Value : labeled.Groups[3].Value;
        string unit = (!string.IsNullOrEmpty(labeled.Groups[2].Value) ? labeled.Groups[2].Value : labeled.Groups[4].Value).ToUpperInvariant();
        if (!double.TryParse(numRaw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double val) || val <= 0)
            return 0;

        double gb = unit switch
        {
            "TB" => val * 1024.0,
            "MB" => val / 1024.0,
            _ => val
        };
        return gb is >= 0.02 and <= 650.0 ? Math.Round(gb, 2) : 0;
    }

    private static List<string> TokenizeTitleWords(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return new List<string>();
        string cleaned = TitlePunctStripRx().Replace(s.ToLowerInvariant(), "");
        return LowerAlnumWordRx().Matches(cleaned)
            .Select(m => m.Value)
            .Where(w => w is not ("the" or "edition" or "pc"))
            .ToList();
    }

    public static bool IsStrictMetacriticTitleMatch(string? queryTitle, string? candidateItemTitle)
    {
        var qw = TokenizeTitleWords(queryTitle);
        var cw = TokenizeTitleWords(candidateItemTitle);
        if (qw.Count == 0 || cw.Count == 0) return false;
        if (qw.SequenceEqual(cw)) return true;
        // Allow multi-word base title matching official subtitle (e.g. "Dying Light 2" -> "Dying Light 2 Stay Human"),
        // while strictly rejecting 1-word partial collisions ("Besiege" vs "Besieger") or expansions ("Conqueror's Blade" vs "Age of Empires II: The Conquerors")!
        if (qw.Count >= 2 && cw.Count > qw.Count && cw.Take(qw.Count).SequenceEqual(qw))
        {
            var extraWords = cw.Skip(qw.Count);
            if (!extraWords.Any(w => w is "dlc" or "pack" or "soundtrack" or "expansion" or "season" or "pass" or "bloody" or "ties" or "bundle" or "upgrade" or "demo"))
                return true;
        }
        return false;
    }

    private static List<string> BuildMetacriticLookupCandidates(string? rawTitle)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(rawTitle) || IsPlaceholderStoreTitle(rawTitle)) return list;
        string clean = TrademarkSymbolsRx().Replace(rawTitle, "").Replace('—', '-').Trim();
        clean = TrailingParenYearRx().Replace(clean, "").Trim();
        if (clean.Length > 1) list.Add(clean);

        string strippedEdition = TrailingEditionSuffixRx().Replace(clean, "").Trim();
        if (strippedEdition.Length > 1 && !list.Contains(strippedEdition, StringComparer.OrdinalIgnoreCase))
            list.Add(strippedEdition);
        return list;
    }

    public async Task<(int Score, string Url, bool Provisional, List<string> Genres)> FetchMetacriticFallbackAsync(
        string? rawTitle,
        bool includeGenres = false,
        CancellationToken ct = default)
    {
        var candidates = BuildMetacriticLookupCandidates(rawTitle);
        foreach (var cand in candidates)
        {
            try
            {
                JsonObject? matched = null;
                try
                {
                    string cleanSearch = cand.Replace("'", " ").Replace("’", " ");
                    string url = $"https://backend.metacritic.com/finder/metacritic/search/{Uri.EscapeDataString(cleanSearch)}/web?offset=0&limit=6&mcoTypeId=13";
                    string json = await Http.GetStringAsync(url, ct);
                    var items = JsonNode.Parse(json)?["data"]?["items"]?.AsArray();
                    var exactWords = TokenizeTitleWords(cand);
                    matched = items?.OfType<JsonObject>()
                        .FirstOrDefault(it => exactWords.Count > 0 && exactWords.SequenceEqual(TokenizeTitleWords(it["title"]?.GetValue<string>())))
                        ?? items?.OfType<JsonObject>()
                            .FirstOrDefault(it => IsStrictMetacriticTitleMatch(cand, it["title"]?.GetValue<string>()));
                }
                catch { }

                int score = matched?["criticScoreSummary"]?["score"]?.GetValue<int>() ?? 0;
                string slug = matched?["slug"]?.GetValue<string>() ?? "";
                bool provisional = false;

                // Direct canonical slug fallback when Metacritic search ranker buries apostrophe titles (e.g. "Conqueror's Blade" -> "conquerors-blade")
                if (matched == null)
                {
                    string directSlug = SlugSeparatorRx().Replace(cand.ToLowerInvariant().Replace("'", "").Replace("’", ""), "-").Trim('-');
                    if (directSlug.Length >= 3)
                    {
                        try
                        {
                            string revProbe = await Http.GetStringAsync(
                                $"https://backend.metacritic.com/reviews/metacritic/critic/games/{Uri.EscapeDataString(directSlug)}/web?offset=0&limit=12",
                                ct);
                            var probeItems = JsonNode.Parse(revProbe)?["data"]?["items"]?.AsArray();
                            if (probeItems != null && probeItems.Count > 0)
                            {
                                var firstProd = probeItems[0]?["reviewedProduct"]?.AsObject();
                                string prodTitle = firstProd?["title"]?.GetValue<string>() ?? "";
                                if (IsStrictMetacriticTitleMatch(cand, prodTitle))
                                {
                                    slug = directSlug;
                                    score = firstProd?["criticScoreSummary"]?["score"]?.GetValue<int>() ?? 0;
                                    if (score <= 0)
                                    {
                                        var validScores = probeItems
                                            .Select(r => r?["score"]?.GetValue<int>() ?? 0)
                                            .Where(s => s is > 0 and <= 100)
                                            .ToList();
                                        if (validScores.Count > 0)
                                        {
                                            score = (int)Math.Round(validScores.Average());
                                            provisional = true;
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                    }
                }

                if (matched == null && string.IsNullOrWhiteSpace(slug)) continue;

                // Metacritic hides official Metascores when reviewCount < 4 (e.g. Besiege=3 reviews, Conqueror's Blade=3 reviews),
                // but publishes the individual scored PC critic reviews on /reviews/metacritic/critic/games/{slug}/web!
                if (score <= 0 && !string.IsNullOrWhiteSpace(slug))
                {
                    try
                    {
                        string revRaw = await Http.GetStringAsync(
                            $"https://backend.metacritic.com/reviews/metacritic/critic/games/{Uri.EscapeDataString(slug)}/web?offset=0&limit=12",
                            ct);
                        var revItems = JsonNode.Parse(revRaw)?["data"]?["items"]?.AsArray();
                        if (revItems != null)
                        {
                            var validScores = revItems
                                .Select(r => r?["score"]?.GetValue<int>() ?? 0)
                                .Where(s => s is > 0 and <= 100)
                                .ToList();
                            if (validScores.Count > 0)
                            {
                                score = (int)Math.Round(validScores.Average());
                                provisional = true;
                            }
                        }
                    }
                    catch { }
                }

                var genres = new List<string>();
                if (includeGenres && !string.IsNullOrWhiteSpace(slug))
                {
                    try
                    {
                        string compRaw = await Http.GetStringAsync(
                            $"https://backend.metacritic.com/composer/metacritic/pages/games/{Uri.EscapeDataString(slug)}/web",
                            ct);
                        var comps = JsonNode.Parse(compRaw)?["components"]?.AsArray();
                        if (comps != null)
                        {
                            foreach (var c in comps)
                            {
                                if (c?["data"]?["item"]?["genres"] is JsonArray gArr)
                                {
                                    foreach (var g in gArr)
                                    {
                                        string gn = (g?["name"]?.GetValue<string>() ?? "").Trim();
                                        if (string.IsNullOrEmpty(gn)) continue;
                                        if (gn.Contains("Shooter", StringComparison.OrdinalIgnoreCase))
                                        {
                                            if (!genres.Contains("Action", StringComparer.OrdinalIgnoreCase)) genres.Add("Action");
                                            if (!genres.Contains("Shooter", StringComparer.OrdinalIgnoreCase)) genres.Add("Shooter");
                                        }
                                        else if (!genres.Contains(gn, StringComparer.OrdinalIgnoreCase))
                                        {
                                            genres.Add(gn);
                                        }
                                    }
                                    if (genres.Count > 0) break;
                                }
                            }
                        }
                    }
                    catch { }
                }

                if (score > 0 || genres.Count > 0)
                {
                    string mcUrl = !string.IsNullOrWhiteSpace(slug)
                        ? $"https://www.metacritic.com/game/{slug}/"
                        : $"https://www.metacritic.com/search/{Uri.EscapeDataString(cand)}/?page=1&category=13";
                    return (score, mcUrl, provisional, genres);
                }
            }
            catch { }
        }
        return (0, "", false, new List<string>());
    }

    private async Task<(int MetacriticScore, double SizeGb)> FetchPcgwReceptionAndStorageAsync(string? rawTitle, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawTitle) || IsPlaceholderStoreTitle(rawTitle)) return (0, 0);
        try
        {
            string page = TrademarkSymbolsRx().Replace(rawTitle, "").Trim().Replace(' ', '_');
            string raw = await Http.GetStringAsync(
                $"https://www.pcgamingwiki.com/w/api.php?action=parse&page={Uri.EscapeDataString(page)}&prop=wikitext&format=json&redirects=1",
                ct);
            string wt = JsonNode.Parse(raw)?["parse"]?["wikitext"]?["*"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(wt)) return (0, 0);

            int mc = 0;
            var mcMatch = PcgwMetacriticRx().Match(wt);
            if (!mcMatch.Success)
                mcMatch = PcgwOpencriticRx().Match(wt);
            if (mcMatch.Success && int.TryParse(mcMatch.Groups[1].Value, out int parsedMc) && parsedMc is > 0 and <= 100)
                mc = parsedMc;

            double sz = 0;
            var hdMatch = PcgwHdFieldRx().Match(wt);
            if (hdMatch.Success)
                sz = ParseStorageRequirementGb("Storage: " + hdMatch.Groups[1].Value);
            if (sz <= 0)
                sz = ParseStorageRequirementGb(wt);

            return (mc, sz);
        }
        catch
        {
            return (0, 0);
        }
    }

    private async Task RunGamesBatchAsync(int maxItems, bool forceRefresh, CancellationToken ct)
    {
        _currentDomain = "games";
        var allGames = (_games?.GetAllGames(false) ?? new List<JsonObject>())
            .OrderByDescending(g => g["playtimeHours"]?.GetValue<double>() ?? 0)
            .ToList();
        Dictionary<string, JsonObject> gameMap;
        lock (_fileLock) { gameMap = LoadDict(_gamesMetaDbPath); }

        var todo = new List<(string GameId, string AppId, string Name)>();
        var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in allGames)
        {
            string gid = g["id"]?.GetValue<string>() ?? "";
            string appId = g["steamAppId"]?.GetValue<string>() ?? "";
            string name = g["name"]?.GetValue<string>() ?? gid;
            double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
            if (string.IsNullOrWhiteSpace(gid) && string.IsNullOrWhiteSpace(name)) continue;
            bool hasValidSteamId = !string.IsNullOrWhiteSpace(appId) && appId.All(char.IsDigit);
            if (hasValidSteamId && !seenApps.Add(appId)) continue;
            if (!hasValidSteamId && !seenApps.Add($"nonsteam:{NormKey(name)}")) continue;
            if (!forceRefresh && gameMap.TryGetValue(gid, out var ex) && ex["enrichedV2"]?.GetValue<bool>() == true)
            {
                bool hasGapOnPlayed = IsPlaceholderStoreTitle(name)
                    || IsPlaceholderStoreTitle(ex["name"]?.GetValue<string>())
                    || (hrs >= 5.0 && ((ex["sizeGb"]?.GetValue<double>() ?? 0) <= 0
                                    || (ex["metacriticScore"]?.GetValue<int>() ?? 0) <= 0
                                    || ((ex["genres"] as JsonArray)?.Count ?? 0) == 0));
                if (!hasGapOnPlayed) continue;
            }
            todo.Add((gid, hasValidSteamId ? appId : "", name));
        }
        if (maxItems > 0) todo = todo.Take(maxItems).ToList();

        _goal += todo.Count;
        int unsaved = 0;
        foreach (var item in todo)
        {
            if (ct.IsCancellationRequested) break;
            _currentItem = $"Game: {item.Name}";
            try
            {
                var patch = await BuildRichGameMetadataPatchAsync(item.AppId, item.Name, ct);
                if (patch != null)
                {
                    if (!gameMap.TryGetValue(item.GameId, out var existing))
                    {
                        existing = new JsonObject { ["name"] = item.Name };
                        gameMap[item.GameId] = existing;
                    }
                    MergeGamePatch(existing, patch);
                    if (!string.IsNullOrEmpty(item.AppId))
                    {
                        string stKey = $"steam_{item.AppId}";
                        if (!string.Equals(stKey, item.GameId, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!gameMap.TryGetValue(stKey, out var stExisting))
                            {
                                stExisting = new JsonObject { ["name"] = item.Name };
                                gameMap[stKey] = stExisting;
                            }
                            MergeGamePatch(stExisting, patch);
                        }
                    }
                    unsaved++;
                }
                else _errors++;
            }
            catch { _errors++; }
            _done++;

            if (unsaved >= 10)
            {
                lock (_fileLock) { SaveDict(_gamesMetaDbPath, gameMap); }
                _taste?.GetGameMetaCache(true);
                _taste?.InvalidateEnrichedCaches();
                unsaved = 0;
            }
            await SafeDelayAsync(380, ct);
        }

        if (unsaved > 0)
        {
            lock (_fileLock) { SaveDict(_gamesMetaDbPath, gameMap); }
            _taste?.GetGameMetaCache(true);
            _taste?.InvalidateEnrichedCaches();
        }
    }

    private async Task<JsonObject?> BuildRichGameMetadataPatchAsync(string? steamAppId, string? gameName, CancellationToken ct)
    {
        string cleanAppId = (!string.IsNullOrWhiteSpace(steamAppId) && steamAppId.Trim().All(char.IsDigit)) ? steamAppId.Trim() : "";
        string effectiveName = !IsPlaceholderStoreTitle(gameName)
            ? (gameName ?? "").Trim()
            : (ResolveKnownMigratedSteamTitle(cleanAppId) ?? (gameName ?? "").Trim());

        JsonObject? patch = null;
        if (!string.IsNullOrEmpty(cleanAppId))
            patch = await FetchSteamRichMetadataAsync(cleanAppId, ct, effectiveName);

        // For non-Steam games (Epic/GOG/DRM-Free), try exact Steam title match first (e.g. GTA V, Subnautica, Control, Celeste)
        if (patch == null && string.IsNullOrEmpty(cleanAppId) && !string.IsNullOrWhiteSpace(effectiveName) && _ach != null)
        {
            string matchedSteamId = await _ach.ResolveOrLookupSteamAppIdByTitleAsync(effectiveName);
            if (!string.IsNullOrWhiteSpace(matchedSteamId) && matchedSteamId.All(char.IsDigit))
                patch = await FetchSteamRichMetadataAsync(matchedSteamId, ct, effectiveName);
        }

        if (patch == null && !string.IsNullOrWhiteSpace(effectiveName))
            patch = await FetchGogCatalogMetadataAsync(effectiveName, ct);

        string lookupTitle = !IsPlaceholderStoreTitle(patch?["storeName"]?.GetValue<string>())
            ? patch!["storeName"]!.GetValue<string>()
            : effectiveName;

        // Fill missing Metacritic / genres via official Metacritic backend + PCGamingWiki
        bool missingMc = (patch?["metacriticScore"]?.GetValue<int>() ?? 0) <= 0;
        bool missingGenres = ((patch?["genres"] as JsonArray)?.Count ?? 0) == 0;
        if ((missingMc || missingGenres) && !string.IsNullOrWhiteSpace(lookupTitle))
        {
            var mc = await FetchMetacriticFallbackAsync(lookupTitle, includeGenres: missingGenres, ct);
            if (mc.Score > 0 || mc.Genres.Count > 0)
            {
                patch ??= new JsonObject { ["enrichedV2"] = true, ["enrichedUtc"] = DateTime.UtcNow.ToString("o") };
                if (mc.Score > 0 && missingMc)
                {
                    patch["metacriticScore"] = mc.Score;
                    patch["metacriticUrl"] = mc.Url;
                    if (mc.Provisional) patch["metacriticProvisional"] = true;
                }
                if (mc.Genres.Count > 0 && missingGenres)
                    patch["genres"] = new JsonArray(mc.Genres.Select(x => (JsonNode)x).ToArray());
            }
        }

        bool stillMissingMc = (patch?["metacriticScore"]?.GetValue<int>() ?? 0) <= 0;
        bool missingSize = (patch?["sizeGb"]?.GetValue<double>() ?? 0) <= 0;
        if ((stillMissingMc || missingSize) && !string.IsNullOrWhiteSpace(lookupTitle))
        {
            var (pcgwMc, pcgwSz) = await FetchPcgwReceptionAndStorageAsync(lookupTitle, ct);
            if (pcgwMc > 0 || pcgwSz > 0)
            {
                patch ??= new JsonObject { ["enrichedV2"] = true, ["enrichedUtc"] = DateTime.UtcNow.ToString("o") };
                if (pcgwMc > 0 && stillMissingMc) patch["metacriticScore"] = pcgwMc;
                if (pcgwSz > 0 && missingSize) patch["sizeGb"] = pcgwSz;
            }
        }

        if ((patch?["sizeGb"]?.GetValue<double>() ?? 0) <= 0 && !string.IsNullOrWhiteSpace(lookupTitle)
            && KnownNonSteamFootprintsGb.TryGetValue(NormKey(lookupTitle), out double knownGb))
        {
            patch ??= new JsonObject { ["enrichedV2"] = true, ["enrichedUtc"] = DateTime.UtcNow.ToString("o") };
            patch["sizeGb"] = knownGb;
        }

        if (string.IsNullOrEmpty(cleanAppId) && !string.IsNullOrWhiteSpace(lookupTitle))
        {
            var sgdbArt = await FetchSteamGridDbArtworkAsync(lookupTitle, steamAppId, ct);
            if (sgdbArt != null)
            {
                patch ??= new JsonObject { ["enrichedV2"] = true, ["enrichedUtc"] = DateTime.UtcNow.ToString("o") };
                if (sgdbArt["sgdbGridUrl"] != null) patch["sgdbGridUrl"] = sgdbArt["sgdbGridUrl"]!.DeepClone();
                if (sgdbArt["sgdbHeroUrl"] != null) patch["sgdbHeroUrl"] = sgdbArt["sgdbHeroUrl"]!.DeepClone();
            }
        }

        // Optional IGDB v4 metadata & cover artwork enrichment (when IGDB Client ID & Secret are configured; never fails offline or keyless)
        var metaCfg = ReadMetaConfigModel();
        bool hasIgdbCreds = !string.IsNullOrWhiteSpace(metaCfg.IgdbClientId) && !string.IsNullOrWhiteSpace(metaCfg.IgdbClientSecret);
        if (hasIgdbCreds && !string.IsNullOrWhiteSpace(lookupTitle))
        {
            bool needsIgdb = patch == null
                || string.IsNullOrWhiteSpace(patch["summary"]?.GetValue<string>())
                || ((patch["genres"] as JsonArray)?.Count ?? 0) == 0
                || (patch["releaseYear"]?.GetValue<int>() ?? 0) <= 0
                || (string.IsNullOrEmpty(cleanAppId) && string.IsNullOrWhiteSpace(patch["sgdbGridUrl"]?.GetValue<string>()));
            if (needsIgdb)
            {
                var igdbPatch = await LookupIgdbGameSummaryAsync(lookupTitle, ct);
                if (igdbPatch != null)
                {
                    patch ??= new JsonObject { ["enrichedV2"] = true, ["enrichedUtc"] = DateTime.UtcNow.ToString("o") };
                    if (string.IsNullOrWhiteSpace(patch["summary"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(igdbPatch["summary"]?.GetValue<string>()))
                        patch["summary"] = igdbPatch["summary"]!.DeepClone();
                    if (((patch["genres"] as JsonArray)?.Count ?? 0) == 0 && (igdbPatch["genres"] as JsonArray)?.Count > 0)
                        patch["genres"] = igdbPatch["genres"]!.DeepClone();
                    if ((patch["releaseYear"]?.GetValue<int>() ?? 0) <= 0 && (igdbPatch["releaseYear"]?.GetValue<int>() ?? 0) > 0)
                        patch["releaseYear"] = igdbPatch["releaseYear"]!.DeepClone();
                    if ((patch["scorePct"]?.GetValue<int>() ?? 0) <= 0 && (igdbPatch["scorePct"]?.GetValue<int>() ?? 0) > 0)
                        patch["scorePct"] = igdbPatch["scorePct"]!.DeepClone();
                    if (igdbPatch["igdbCoverUrl"] != null)
                    {
                        patch["igdbCoverUrl"] = igdbPatch["igdbCoverUrl"]!.DeepClone();
                        if (string.IsNullOrEmpty(cleanAppId) && string.IsNullOrWhiteSpace(patch["sgdbGridUrl"]?.GetValue<string>()))
                            patch["sgdbGridUrl"] = igdbPatch["igdbCoverUrl"]!.DeepClone();
                    }
                    if (igdbPatch["igdbHeroUrl"] != null)
                    {
                        patch["igdbHeroUrl"] = igdbPatch["igdbHeroUrl"]!.DeepClone();
                        if (string.IsNullOrEmpty(cleanAppId) && string.IsNullOrWhiteSpace(patch["sgdbHeroUrl"]?.GetValue<string>()))
                            patch["sgdbHeroUrl"] = igdbPatch["igdbHeroUrl"]!.DeepClone();
                    }
                }
            }
        }

        if (_pcgw != null && !string.IsNullOrWhiteSpace(lookupTitle))
        {
            try
            {
                var pcgwNode = JsonSerializer.SerializeToNode(await _pcgw.FetchPcgwInfoAsync(lookupTitle, false));
                if (pcgwNode?["ok"]?.GetValue<bool>() == true)
                {
                    patch ??= new JsonObject { ["enrichedV2"] = true, ["enrichedUtc"] = DateTime.UtcNow.ToString("o") };
                    patch["pcgwEngine"] = pcgwNode["engine"]?.GetValue<string>() ?? "";
                    patch["pcgwApis"] = pcgwNode["apis"]?.GetValue<string>() ?? "";
                    patch["pcgwHdr"] = pcgwNode["hdr"]?.GetValue<string>() ?? "";
                    patch["pcgwUltrawide"] = pcgwNode["ultrawide"]?.GetValue<string>() ?? "";
                }
            }
            catch { }
        }

        return patch;
    }

    public async Task<JsonObject?> EnrichSingleGameAsync(string gameId, string steamAppId, string? gameName = null, CancellationToken ct = default)
    {
        var patch = await BuildRichGameMetadataPatchAsync(steamAppId, gameName, ct);
        if (patch == null) return null;

        lock (_fileLock)
        {
            var map = LoadDict(_gamesMetaDbPath);
            string key = !string.IsNullOrWhiteSpace(gameId) ? gameId : $"steam_{steamAppId}";
            if (!map.TryGetValue(key, out var existing))
            {
                existing = new JsonObject();
                if (!string.IsNullOrWhiteSpace(gameName)) existing["name"] = gameName;
                map[key] = existing;
            }
            MergeGamePatch(existing, patch);
            if (!string.IsNullOrWhiteSpace(steamAppId) && steamAppId.Trim().All(char.IsDigit))
            {
                string stKey = $"steam_{steamAppId.Trim()}";
                if (!string.Equals(stKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    if (!map.TryGetValue(stKey, out var stEx))
                    {
                        stEx = new JsonObject();
                        if (!string.IsNullOrWhiteSpace(gameName)) stEx["name"] = gameName;
                        map[stKey] = stEx;
                    }
                    MergeGamePatch(stEx, patch);
                }
            }
            SaveDict(_gamesMetaDbPath, map);
        }
        HealOfflineAppInfoPlaceholderTitle(steamAppId, patch["storeName"]?.GetValue<string>());
        _taste?.GetGameMetaCache(true);
        _taste?.InvalidateEnrichedCaches();
        return patch;
    }

    private static void HealOfflineAppInfoPlaceholderTitle(string? steamAppId, string? storeName)
    {
        if (string.IsNullOrWhiteSpace(steamAppId) || IsPlaceholderStoreTitle(storeName)) return;
        if (!uint.TryParse(steamAppId.Trim(), out uint aid) || aid == 0) return;
        try
        {
            string path = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "steam-offline-appinfo-cache.json");
            if (!File.Exists(path)) return;
            var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            if (root?["Apps"] is not JsonArray apps) return;
            bool changed = false;
            foreach (var item in apps.OfType<JsonObject>())
            {
                if ((item["AppId"]?.GetValue<uint>() ?? 0) == aid && IsPlaceholderStoreTitle(item["Name"]?.GetValue<string>()))
                {
                    item["Name"] = storeName!.Trim();
                    changed = true;
                }
            }
            if (changed)
                AtomicWriteJson(path, root.ToJsonString());
        }
        catch { }
    }

    /// <summary>
    /// Fast concurrent hydration pass targeting played/top games that have telemetry gaps
    /// (missing sizeGb, Metacritic, genres, review %, placeholder titles, or unsynced Steam Community achievements).
    /// </summary>
    public async Task<object> HydrateTelemetryGapsAsync(int maxGames = 60, CancellationToken ct = default)
    {
        maxGames = Math.Clamp(maxGames, 5, 200);
        var enrichedBefore = _taste?.GetEnrichedGames(false) ?? (_games?.GetAllGames(false) ?? new List<JsonObject>());
        var candidates = enrichedBefore
            .OrderByDescending(g => g["playtimeHours"]?.GetValue<double>() ?? 0)
            .Where(g =>
            {
                double hrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
                string nm = g["name"]?.GetValue<string>() ?? "";
                bool missingSz = (g["sizeGb"]?.GetValue<double>() ?? 0) <= 0;
                bool missingMc = (g["metacriticScore"]?.GetValue<int>() ?? 0) <= 0;
                bool missingGn = ((g["genres"] as JsonArray)?.Count ?? 0) == 0;
                bool missingSt = (g["scorePct"]?.GetValue<int>() ?? 0) <= 0 && !string.IsNullOrWhiteSpace(g["steamAppId"]?.GetValue<string>());
                return IsPlaceholderStoreTitle(nm) || (hrs > 0 && (missingSz || missingMc || missingGn || missingSt));
            })
            .Take(maxGames)
            .Select(g => (
                Id: g["id"]?.GetValue<string>() ?? "",
                AppId: g["steamAppId"]?.GetValue<string>() ?? "",
                Name: g["name"]?.GetValue<string>() ?? "",
                Hours: g["playtimeHours"]?.GetValue<double>() ?? 0))
            .ToList();

        var patches = new ConcurrentBag<(string Id, string AppId, string Name, JsonObject Patch)>();
        using (var sem = new SemaphoreSlim(5))
        {
            await Task.WhenAll(candidates.Select(async c =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    var p = await BuildRichGameMetadataPatchAsync(c.AppId, c.Name, ct);
                    if (p != null) patches.Add((c.Id, c.AppId, c.Name, p));
                }
                catch { }
                finally { sem.Release(); }
            }));
        }

        if (!patches.IsEmpty)
        {
            lock (_fileLock)
            {
                var map = LoadDict(_gamesMetaDbPath);
                foreach (var (id, appId, name, patch) in patches)
                {
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        if (!map.TryGetValue(id, out var ex))
                        {
                            ex = new JsonObject { ["name"] = name };
                            map[id] = ex;
                        }
                        MergeGamePatch(ex, patch);
                    }
                    if (!string.IsNullOrWhiteSpace(appId) && appId.All(char.IsDigit))
                    {
                        string stKey = $"steam_{appId}";
                        if (!map.TryGetValue(stKey, out var stEx))
                        {
                            stEx = new JsonObject { ["name"] = name };
                            map[stKey] = stEx;
                        }
                        MergeGamePatch(stEx, patch);
                    }
                }
                SaveDict(_gamesMetaDbPath, map);
            }
            foreach (var (_, appId, _, patch) in patches)
                HealOfflineAppInfoPlaceholderTitle(appId, patch["storeName"]?.GetValue<string>());
        }

        int achImproved = 0;
        if (_ach != null)
        {
            var achTargets = enrichedBefore
                .Where(g => (g["playtimeHours"]?.GetValue<double>() ?? 0) >= 1.0)
                .Select(g => (
                    AppId: g["steamAppId"]?.GetValue<string>() ?? "",
                    Hours: g["playtimeHours"]?.GetValue<double>() ?? 0,
                    CurUnlocked: g["achievementsUnlocked"]?.GetValue<int>() ?? 0))
                .Where(x => !string.IsNullOrWhiteSpace(x.AppId) && x.AppId.All(char.IsDigit))
                .OrderByDescending(x => x.Hours)
                .ToList();
            achImproved = await _ach.SyncSteamCommunityAchievementsAsync(
                achTargets.Select(x => (x.AppId, x.Hours)),
                maxApps: Math.Min(120, Math.Max(40, maxGames)),
                forceRefresh: false,
                ct: ct);
        }

        _games?.GetAllGames(true);
        _taste?.GetGameMetaCache(true);
        _taste?.InvalidateEnrichedCaches();

        return new
        {
            ok = true,
            scanned = candidates.Count,
            metadataUpdated = patches.Count,
            achievementsImproved = achImproved,
            message = $"Hydrated {patches.Count} game metadata profile(s) and updated {achImproved} Steam Community achievement record(s)!"
        };
    }

    private async Task<JsonObject?> FetchSteamRichMetadataAsync(string appId, CancellationToken ct, string? fallbackTitle = null)
    {
        var result = new JsonObject { ["steamAppId"] = appId };
        bool gotAny = false;
        string storeName = "";

        // 1. Steam Store appdetails (cc=de&l=en -> returns US ESRB + EU PEGI + DE USK + descriptors + categories!)
        // Automatic cc=us fallback when regional store geo-blocks an AppID (e.g. Dying Light 239140 in DE)
        // or displays a regional publisher migration placeholder (e.g. 905370 "Game Migrated to Another Steam Page" in EU vs "Conqueror's Blade" in US)!
        try
        {
            string cc = UserCustomizationAndRulesService.EffectiveStoreCountryStatic.ToLowerInvariant();
            string raw = await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&cc={cc}&l=en", ct);
            var root = JsonNode.Parse(raw)?[appId];
            JsonObject? data = (root?["success"]?.GetValue<bool>() == true) ? root["data"] as JsonObject : null;
            if ((data == null || IsPlaceholderStoreTitle(data["name"]?.GetValue<string>())) && !string.Equals(cc, "us", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string usRaw = await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&cc=us&l=english", ct);
                    var usRoot = JsonNode.Parse(usRaw)?[appId];
                    if (usRoot?["success"]?.GetValue<bool>() == true && usRoot["data"] is JsonObject usData)
                        data = usData;
                }
                catch { }
            }

            if (data != null)
            {
                gotAny = true;
                storeName = (data["name"]?.GetValue<string>() ?? "").Trim();
                if (IsPlaceholderStoreTitle(storeName))
                    storeName = ResolveKnownMigratedSteamTitle(appId) ?? "";
                if (!string.IsNullOrWhiteSpace(storeName))
                    result["storeName"] = storeName;

                double reqGb = 0;
                if (data["pc_requirements"] is JsonObject pcReq)
                {
                    reqGb = ParseStorageRequirementGb(pcReq["minimum"]?.ToString());
                    if (reqGb <= 0) reqGb = ParseStorageRequirementGb(pcReq["recommended"]?.ToString());
                }
                if (reqGb > 0) result["sizeGb"] = reqGb;

                if (data["ratings"] is JsonObject ratings)
                {
                    if (ratings["esrb"] is JsonObject esrb)
                    {
                        result["esrb"] = (esrb["rating"]?.GetValue<string>() ?? "").ToUpperInvariant();
                        int.TryParse(esrb["required_age"]?.ToString(), out int ea);
                        result["esrbAge"] = ea;
                        result["esrbDescriptors"] = SplitLinesToJsonArray(esrb["descriptors"]?.GetValue<string>());
                    }
                    if (ratings["pegi"] is JsonObject pegi)
                    {
                        result["pegi"] = pegi["rating"]?.ToString() ?? "";
                        result["pegiDescriptors"] = SplitLinesToJsonArray(pegi["descriptors"]?.GetValue<string>());
                    }
                    if (ratings["usk"] is JsonObject usk)
                    {
                        result["usk"] = usk["rating"]?.ToString() ?? "";
                        result["uskDescriptors"] = SplitLinesToJsonArray(usk["descriptors"]?.GetValue<string>());
                    }
                }
                if (data["content_descriptors"] is JsonObject cd)
                {
                    if (cd["ids"] is JsonArray ids) result["contentDescriptorIds"] = ids.DeepClone();
                    result["contentDescriptorNotes"] = cd["notes"]?.GetValue<string>() ?? "";
                }
                if (data["categories"] is JsonArray cats)
                {
                    var catArr = new JsonArray();
                    string ctrl = data["controller_support"]?.GetValue<string>() ?? "";
                    foreach (var c in cats)
                    {
                        string d = c?["description"]?.GetValue<string>() ?? "";
                        if (string.IsNullOrWhiteSpace(d)) continue;
                        catArr.Add(d);
                        if (string.IsNullOrEmpty(ctrl))
                        {
                            if (d.Contains("Full controller", StringComparison.OrdinalIgnoreCase)) ctrl = "full";
                            else if (d.Contains("Partial Controller", StringComparison.OrdinalIgnoreCase)) ctrl = "partial";
                        }
                    }
                    result["steamCategories"] = catArr;
                    result["controllerSupport"] = ctrl;
                }
                if (data["genres"] is JsonArray gs)
                {
                    var ga = new JsonArray();
                    foreach (var g in gs)
                    {
                        string d = g?["description"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrWhiteSpace(d)) ga.Add(d);
                    }
                    result["genres"] = ga;
                }
                if (data["metacritic"]?["score"] != null)
                    result["metacriticScore"] = data["metacritic"]!["score"]!.GetValue<int>();
                if (data["recommendations"]?["total"] != null)
                    result["steamRecs"] = data["recommendations"]!["total"]!.GetValue<int>();
                if (data["developers"] is JsonArray devs && devs.Count > 0)
                    result["developer"] = devs[0]?.GetValue<string>() ?? "";
                if (data["publishers"] is JsonArray pubs && pubs.Count > 0)
                    result["publisher"] = pubs[0]?.GetValue<string>() ?? "";
                string rDate = data["release_date"]?["date"]?.GetValue<string>() ?? "";
                var ym = FourDigitYearRx().Match(rDate);
                if (ym.Success && int.TryParse(ym.Groups[1].Value, out int yr))
                    result["releaseYear"] = yr;
                string langHtml = data["supported_languages"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(langHtml))
                {
                    var langArr = new JsonArray();
                    string plain = StripHtml(langHtml).Split("languages with full", StringSplitOptions.RemoveEmptyEntries)[0];
                    foreach (var l in plain.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().TrimEnd('*')).Where(x => x.Length is > 1 and < 28).Take(16))
                        langArr.Add(l);
                    result["languages"] = langArr;
                }
                if (data["platforms"] is JsonObject pl)
                {
                    var pa = new JsonArray();
                    if (pl["windows"]?.GetValue<bool>() == true) pa.Add("Windows");
                    if (pl["mac"]?.GetValue<bool>() == true) pa.Add("macOS");
                    if (pl["linux"]?.GetValue<bool>() == true) pa.Add("Linux");
                    result["platforms"] = pa;
                }
                string shortDesc = StripHtml(data["short_description"]?.GetValue<string>() ?? "");
                if (!string.IsNullOrWhiteSpace(shortDesc))
                    result["summary"] = shortDesc.Length > 340 ? shortDesc[..340] + "…" : shortDesc;
            }
        }
        catch { }

        // 2. Steam Deck Compatibility Report
        try
        {
            string raw = await Http.GetStringAsync($"https://store.steampowered.com/saleaction/ajaxgetdeckappcompatibilityreport?nAppID={appId}", ct);
            var cat = JsonNode.Parse(raw)?["results"]?["resolved_category"]?.GetValue<int>();
            if (cat != null)
            {
                result["deckStatus"] = cat.Value;
                gotAny = true;
            }
        }
        catch { }

        // 3. SteamSpy positive/negative reviews + top 25 vote-weighted user tags
        try
        {
            string raw = await Http.GetStringAsync($"https://steamspy.com/api.php?request=appdetails&appid={appId}", ct);
            var spy = JsonNode.Parse(raw)?.AsObject();
            if (spy != null)
            {
                int pos = spy["positive"]?.GetValue<int>() ?? 0;
                int neg = spy["negative"]?.GetValue<int>() ?? 0;
                if (pos + neg > 0)
                {
                    result["steamPositive"] = pos;
                    result["steamNegative"] = neg;
                    result["voteCount"] = pos + neg;
                    result["scorePct"] = (int)Math.Round(100.0 * pos / (pos + neg));
                    gotAny = true;
                }
                if (spy["tags"] is JsonObject tObj && tObj.Count > 0)
                {
                    var topTags = tObj
                        .Select(kv => (Tag: kv.Key, Votes: kv.Value?.GetValue<int>() ?? 0))
                        .OrderByDescending(x => x.Votes)
                        .Take(25)
                        .Select(x => (JsonNode)x.Tag)
                        .ToArray();
                    result["tags"] = new JsonArray(topTags);
                    gotAny = true;
                }
            }
        }
        catch { }

        // 4. Official Metacritic Backend Fallback when Valve omits data["metacritic"] (e.g. CS2, Helldivers 2, Marvel Rivals, Dying Light 2, Besiege)
        if ((result["metacriticScore"]?.GetValue<int>() ?? 0) <= 0)
        {
            string mcLookup = !IsPlaceholderStoreTitle(storeName) ? storeName : (fallbackTitle ?? "");
            if (!string.IsNullOrWhiteSpace(mcLookup))
            {
                var mc = await FetchMetacriticFallbackAsync(mcLookup, includeGenres: ((result["genres"] as JsonArray)?.Count ?? 0) == 0, ct);
                if (mc.Score > 0)
                {
                    result["metacriticScore"] = mc.Score;
                    result["metacriticUrl"] = mc.Url;
                    if (mc.Provisional) result["metacriticProvisional"] = true;
                    gotAny = true;
                }
                if (mc.Genres.Count > 0 && ((result["genres"] as JsonArray)?.Count ?? 0) == 0)
                {
                    result["genres"] = new JsonArray(mc.Genres.Select(x => (JsonNode)x).ToArray());
                    gotAny = true;
                }
            }
        }

        if (!gotAny) return null;
        result["enrichedV2"] = true;
        result["enrichedUtc"] = DateTime.UtcNow.ToString("o");
        return result;
    }

    private static void MergeGamePatch(JsonObject target, JsonObject patch)
    {
        foreach (var k in new[]
        {
            "steamAppId", "storeName", "esrb", "esrbAge", "esrbDescriptors", "pegi", "pegiDescriptors", "usk", "uskDescriptors",
            "contentDescriptorIds", "contentDescriptorNotes", "steamCategories", "controllerSupport",
            "deckStatus", "steamPositive", "steamNegative", "steamRecs", "publisher", "releaseYear",
            "languages", "platforms", "pcgwEngine", "pcgwApis", "pcgwHdr", "pcgwUltrawide",
            "sgdbGridUrl", "sgdbHeroUrl", "igdbCoverUrl", "igdbHeroUrl", "metacriticProvisional", "enrichedV2", "enrichedUtc"
        })
        {
            if (patch[k] != null) target[k] = patch[k]!.DeepClone();
        }
        string? healedStoreName = patch["storeName"]?.GetValue<string>();
        if (!IsPlaceholderStoreTitle(healedStoreName) && IsPlaceholderStoreTitle(target["name"]?.GetValue<string>()))
            target["name"] = healedStoreName!;

        if ((patch["sizeGb"]?.GetValue<double>() ?? 0) > 0 && (target["sizeGb"]?.GetValue<double>() ?? 0) <= 0)
            target["sizeGb"] = patch["sizeGb"]!.DeepClone();

        if ((patch["tags"] as JsonArray)?.Count > 0) target["tags"] = patch["tags"]!.DeepClone();
        var curGenres = target["genres"] as JsonArray;
        var patchGenres = patch["genres"] as JsonArray;
        bool isBadFortniteGenres = string.Equals(NormKey(target["name"]?.GetValue<string>()), "fortnite", StringComparison.OrdinalIgnoreCase)
            && (curGenres == null || !curGenres.Any(x => string.Equals(x?.ToString(), "Shooter", StringComparison.OrdinalIgnoreCase)
                                                      || string.Equals(x?.ToString(), "Battle Royale", StringComparison.OrdinalIgnoreCase)));
        if (isBadFortniteGenres)
            target["genres"] = new JsonArray("Action", "Shooter", "Battle Royale");
        else if (((curGenres?.Count ?? 0) == 0) && (patchGenres?.Count ?? 0) > 0)
            target["genres"] = patchGenres!.DeepClone();

        if ((patch["scorePct"]?.GetValue<int>() ?? 0) > 0) target["scorePct"] = patch["scorePct"]!.DeepClone();
        if ((patch["voteCount"]?.GetValue<int>() ?? 0) > 0) target["voteCount"] = patch["voteCount"]!.DeepClone();
        if ((target["metacriticScore"]?.GetValue<int>() ?? 0) == 0 && (patch["metacriticScore"]?.GetValue<int>() ?? 0) > 0)
        {
            target["metacriticScore"] = patch["metacriticScore"]!.DeepClone();
            if (!string.IsNullOrWhiteSpace(patch["metacriticUrl"]?.GetValue<string>()))
                target["metacriticUrl"] = patch["metacriticUrl"]!.DeepClone();
        }
        else if (string.IsNullOrWhiteSpace(target["metacriticUrl"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(patch["metacriticUrl"]?.GetValue<string>()))
        {
            target["metacriticUrl"] = patch["metacriticUrl"]!.DeepClone();
        }
        if (string.IsNullOrWhiteSpace(target["developer"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(patch["developer"]?.GetValue<string>()))
            target["developer"] = patch["developer"]!.DeepClone();
        if (string.IsNullOrWhiteSpace(target["summary"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(patch["summary"]?.GetValue<string>()))
            target["summary"] = patch["summary"]!.DeepClone();
    }

    // ==================== MUSIC (FFPROBE + LIBROSA WARM BATCH + DEEZER + ITUNES) ====================

    public const int MaxLibrosaBatchSize = 20;

    private async Task RunMusicBatchAsync(int maxItems, bool forceRefresh, CancellationToken ct)
    {
        _currentDomain = "music";
        var todo = new List<(string Artist, string Title, string FilePath)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasAnalyzer = ResolveAudioAnalyzer() != null;

        if (_universalMusic != null)
        {
            foreach (var tr in _universalMusic.GetRawLocalTracks())
            {
                string key = MakeMusicMetaKey(tr.Artist, tr.Title);
                if (!seen.Add(key)) continue;
                var ex = GetMusicMetaEntry(tr.Artist, tr.Title);
                bool needsAnalysis = hasAnalyzer
                    && !string.IsNullOrWhiteSpace(tr.FilePath)
                    && ((ex?["bpm"]?.GetValue<int>() ?? 0) <= 0 || ex?["lufs"] == null);
                if (!forceRefresh && ex?["enrichedV2"]?.GetValue<bool>() == true && !needsAnalysis) continue;
                todo.Add((tr.Artist, tr.Title, tr.FilePath));
            }
        }
        if (_musicQobuz != null)
        {
            foreach (var al in _musicQobuz.GetOstAlbums(false))
            {
                string key = MakeMusicMetaKey(al.GameName, al.AlbumTitle);
                if (!seen.Add(key)) continue;
                var ex = GetMusicMetaEntry(al.GameName, al.AlbumTitle);
                string sampleFp = al.Tracks.FirstOrDefault()?.FilePath ?? "";
                bool needsAnalysis = hasAnalyzer
                    && !string.IsNullOrWhiteSpace(sampleFp)
                    && ((ex?["bpm"]?.GetValue<int>() ?? 0) <= 0 || ex?["lufs"] == null);
                if (!forceRefresh && ex?["enrichedV2"]?.GetValue<bool>() == true && !needsAnalysis) continue;
                todo.Add((al.GameName, al.AlbumTitle, sampleFp));
            }
        }
        if (maxItems > 0) todo = todo.Take(maxItems).ToList();

        _goal += todo.Count;
        foreach (var chunk in todo.Chunk(MaxLibrosaBatchSize))
        {
            if (ct.IsCancellationRequested) break;

            Dictionary<string, JsonObject>? batchAnalyzed = null;
            if (hasAnalyzer)
            {
                var unanalyzedPaths = new List<string>();
                foreach (var it in chunk)
                {
                    if (string.IsNullOrWhiteSpace(it.FilePath)) continue;
                    var ex = GetMusicMetaEntry(it.Artist, it.Title);
                    if (forceRefresh || (ex?["bpm"]?.GetValue<int>() ?? 0) <= 0 || ex?["lufs"] == null)
                        unanalyzedPaths.Add(it.FilePath);
                }

                if (unanalyzedPaths.Count > 0)
                {
                    _currentItem = $"Music Audio Analyzer ({unanalyzedPaths.Count}-track warm batch)...";
                    batchAnalyzed = await AnalyzeAudioTracksBatchWithLibrosaAsync(unanalyzedPaths, ct);
                }
            }

            int dirtyInChunk = 0;
            foreach (var item in chunk)
            {
                if (ct.IsCancellationRequested) break;
                _currentItem = $"Music: {item.Artist} — {item.Title}";
                try
                {
                    JsonObject? preAnalyzed = null;
                    bool batchAttemptedForFile = false;
                    if (batchAnalyzed != null && !string.IsNullOrWhiteSpace(item.FilePath))
                    {
                        batchAttemptedForFile = true;
                        batchAnalyzed.TryGetValue(item.FilePath, out preAnalyzed);
                    }

                    var existingEntry = GetMusicMetaEntry(item.Artist, item.Title);
                    bool alreadyOnlineEnriched = !forceRefresh && existingEntry?["enrichedV2"]?.GetValue<bool>() == true;

                    var res = await EnrichSingleMusicCoreAsync(
                        item.Artist,
                        item.Title,
                        item.FilePath,
                        preAnalyzedAudio: preAnalyzed,
                        skipInlineAudioAnalyzer: batchAttemptedForFile,
                        skipOnlineCatalogLookup: alreadyOnlineEnriched,
                        persistToDiskImmediately: false,
                        ct: ct);

                    if (res != null) dirtyInChunk++;
                    else _errors++;

                    if (!alreadyOnlineEnriched)
                        await SafeDelayAsync(260, ct);
                }
                catch { _errors++; }
                _done++;
            }

            if (dirtyInChunk > 0)
            {
                lock (_musicLock)
                {
                    if (_musicCache != null)
                        SaveDict(_musicMetaDbPath, _musicCache);
                }
            }
        }
    }

    public Task<JsonObject?> EnrichSingleMusicAsync(string artist, string title, string? filePath = null, CancellationToken ct = default) =>
        EnrichSingleMusicCoreAsync(
            artist,
            title,
            filePath,
            preAnalyzedAudio: null,
            skipInlineAudioAnalyzer: false,
            skipOnlineCatalogLookup: false,
            persistToDiskImmediately: true,
            ct: ct);

    private async Task<JsonObject?> EnrichSingleMusicCoreAsync(
        string artist,
        string title,
        string? filePath,
        JsonObject? preAnalyzedAudio,
        bool skipInlineAudioAnalyzer,
        bool skipOnlineCatalogLookup,
        bool persistToDiskImmediately,
        CancellationToken ct)
    {
        string key = MakeMusicMetaKey(artist, title);
        if (key == "|") return null;

        var existing = GetMusicMetaEntry(artist, title);
        var entry = existing != null ? (JsonObject)existing.DeepClone() : new JsonObject();
        entry["artist"] = artist ?? "";
        entry["title"] = title ?? "";
        bool gotAny = existing?["enrichedV2"]?.GetValue<bool>() == true;

        // 1. Local ffprobe + librosa audio features (skip sleeping mechanical/archive HDDs automatically via Win32 SeekPenalty + profile rules)
        bool skipStorage = UniversalPlatformResolver.ShouldSkipSleepingStorage(filePath);
        if (!string.IsNullOrWhiteSpace(filePath) && filePath.Length > 3 && !skipStorage)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    if (!skipOnlineCatalogLookup || string.IsNullOrWhiteSpace(entry["codec"]?.GetValue<string>()))
                    {
                        var fp = await RunFfprobeAsync(filePath, ct);
                        if (fp != null)
                        {
                            foreach (var kv in fp) entry[kv.Key] = kv.Value?.DeepClone();
                            gotAny = true;
                        }
                    }

                    if (preAnalyzedAudio != null)
                    {
                        foreach (var kv in preAnalyzedAudio) entry[kv.Key] = kv.Value?.DeepClone();
                        gotAny = true;
                    }
                    else if (!skipInlineAudioAnalyzer)
                    {
                        var aa = await RunAudioAnalyzerAsync(filePath, ct);
                        if (aa != null)
                        {
                            foreach (var kv in aa) entry[kv.Key] = kv.Value?.DeepClone();
                            gotAny = true;
                        }
                    }
                }
            }
            catch { }
        }

        // 2. Deezer explicitness + popularity rank
        string q = $"{artist} {title}".Trim();
        if (!skipOnlineCatalogLookup && !string.IsNullOrWhiteSpace(q))
        {
            bool gotOnlineNow = false;
            try
            {
                string raw = await Http.GetStringAsync($"https://api.deezer.com/search/track?q={Uri.EscapeDataString(q)}&limit=1", ct);
                var it = JsonNode.Parse(raw)?["data"]?[0];
                if (it != null)
                {
                    bool exp = it["explicit_lyrics"]?.GetValue<bool>() == true;
                    int expCode = it["explicit_content_lyrics"]?.GetValue<int>() ?? -1;
                    entry["explicit"] = exp || expCode == 1 ? "explicit" : (expCode == 4 ? "cleaned" : "clean");
                    entry["explicitCover"] = (it["explicit_content_cover"]?.GetValue<int>() ?? 0) == 1;
                    entry["rank"] = it["rank"]?.GetValue<int>() ?? 0;
                    if ((entry["durationSec"]?.GetValue<int>() ?? 0) == 0)
                        entry["durationSec"] = it["duration"]?.GetValue<int>() ?? 0;
                    gotAny = true;
                    gotOnlineNow = true;
                }
            }
            catch { }

            // 3. iTunes genre + exact release year + explicitness fallback
            try
            {
                string raw = await Http.GetStringAsync($"https://itunes.apple.com/search?term={Uri.EscapeDataString(q)}&media=music&entity=song&limit=1", ct);
                var it = JsonNode.Parse(raw)?["results"]?[0];
                if (it != null)
                {
                    string g = it["primaryGenreName"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(g)) entry["genre"] = g;
                    string rd = it["releaseDate"]?.GetValue<string>() ?? "";
                    if (rd.Length >= 4 && int.TryParse(rd[..4], out int yr)) entry["releaseYear"] = yr;
                    string exStr = (it["trackExplicitness"]?.GetValue<string>() ?? "").ToLowerInvariant();
                    if (string.IsNullOrWhiteSpace(entry["explicit"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(exStr))
                        entry["explicit"] = exStr == "explicit" ? "explicit" : (exStr == "cleaned" ? "cleaned" : "clean");
                    gotAny = true;
                    gotOnlineNow = true;
                }
            }
            catch { }

            // 4. MusicBrainz Open Encyclopedia zero-key fallback when Deezer & iTunes miss
            if (!gotOnlineNow)
            {
                try
                {
                    string mbQuery = !string.IsNullOrWhiteSpace(artist)
                        ? $"artist:\"{artist}\" AND recording:\"{title}\""
                        : $"recording:\"{title}\"";
                    using var mbReq = new HttpRequestMessage(HttpMethod.Get,
                        $"https://musicbrainz.org/ws/2/recording/?query={Uri.EscapeDataString(mbQuery)}&limit=1&fmt=json");
                    mbReq.Headers.UserAgent.TryParseAdd($"{AppVersionInfo.HttpUserAgent} (https://zuhal.dev)");
                    using var mbResp = await Http.SendAsync(mbReq, ct);
                    if (mbResp.IsSuccessStatusCode)
                    {
                        var rec = JsonNode.Parse(await mbResp.Content.ReadAsStringAsync(ct))?["recordings"]?[0];
                        if (rec != null)
                        {
                            int lenMs = rec["length"]?.GetValue<int>() ?? 0;
                            if (lenMs > 0 && (entry["durationSec"]?.GetValue<int>() ?? 0) == 0)
                                entry["durationSec"] = lenMs / 1000;
                            string firstRel = rec["first-release-date"]?.GetValue<string>() ?? "";
                            if (firstRel.Length >= 4 && int.TryParse(firstRel[..4], out int mbYr))
                                entry["releaseYear"] = mbYr;
                            if (rec["tags"] is JsonArray mbTags && mbTags.Count > 0)
                            {
                                string topTag = mbTags[0]?["name"]?.GetValue<string>() ?? "";
                                if (!string.IsNullOrWhiteSpace(topTag)) entry["genre"] = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(topTag);
                            }
                            gotAny = true;
                        }
                    }
                }
                catch { }
            }
        }

        if (!gotAny) return null;
        entry["enrichedV2"] = true;
        entry["enrichedUtc"] = DateTime.UtcNow.ToString("o");

        lock (_musicLock)
        {
            var cache = _musicCache ?? LoadDict(_musicMetaDbPath);
            cache[key] = entry.DeepClone().AsObject();
            _musicCache = cache;
            if (persistToDiskImmediately)
                SaveDict(_musicMetaDbPath, cache);
        }
        return entry;
    }

    private static (string VenvPython, string ScriptPath)? ResolveAudioAnalyzer()
    {
        string vp = Path.Combine(ProcessRunner.GameToolsDir, @"tools\audio-analyzer-venv\Scripts\python.exe");
        string mk = Path.Combine(ProcessRunner.GameToolsDir, @"tools\audio-analyzer-venv\.ucc_ready");
        if (!File.Exists(vp) || !File.Exists(mk)) return null;
        string script = CompanionSetupService.EnsureAudioAnalyzerScript();
        return (vp, script);
    }

    private static string? ResolveFfmpegForAnalyzer()
    {
        if (!string.IsNullOrWhiteSpace(ProcessRunner.FfmpegExe) && File.Exists(ProcessRunner.FfmpegExe))
            return ProcessRunner.FfmpegExe;
        string? probe = ResolveFfprobe();
        if (probe != null)
        {
            string sibling = Path.Combine(Path.GetDirectoryName(probe) ?? "", "ffmpeg.exe");
            if (File.Exists(sibling)) return sibling;
        }
        return null;
    }

    private static bool IsReadableNonZeroAudioFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || filePath.Length <= 3) return false;
        if (UniversalPlatformResolver.ShouldSkipSleepingStorage(filePath)) return false;
        try
        {
            if (!File.Exists(filePath)) return false;
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] hdr = new byte[16];
            int n = fs.Read(hdr, 0, hdr.Length);
            return n >= 16 && !hdr.All(b => b == 0);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetFiniteDoubleNode(JsonNode? node, out double value)
    {
        value = 0;
        if (node == null) return false;
        try
        {
            if (node is JsonValue jv)
            {
                if (jv.TryGetValue<double>(out double dv) && double.IsFinite(dv))
                {
                    value = dv;
                    return true;
                }
                if (jv.TryGetValue<int>(out int iv))
                {
                    value = iv;
                    return true;
                }
                if (jv.TryGetValue<long>(out long lv))
                {
                    value = lv;
                    return true;
                }
            }
            if (double.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed))
            {
                value = parsed;
                return true;
            }
        }
        catch { }
        return false;
    }

    internal static JsonObject? ExtractAudioAnalysisFields(JsonObject? obj)
    {
        if (obj == null || obj["ok"]?.GetValue<bool>() != true) return null;

        var res = new JsonObject();
        int bpm = obj["bpm"]?.GetValue<int>() ?? 0;
        if (bpm > 0) res["bpm"] = bpm;

        string mk = (obj["musicalKey"]?.GetValue<string>() ?? obj["key"]?.GetValue<string>() ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(mk) && !mk.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            res["key"] = mk;
            res["musicalKey"] = mk;
        }

        string camelot = (obj["camelot"]?.GetValue<string>() ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(camelot))
            res["camelot"] = camelot;

        if (TryGetFiniteDoubleNode(obj["lufs"], out double lufs))
            res["lufs"] = Math.Round(lufs, 1);

        if (TryGetFiniteDoubleNode(obj["introEndSec"], out double introEndSec) && introEndSec >= 0)
            res["introEndSec"] = Math.Round(introEndSec, 2);

        if (TryGetFiniteDoubleNode(obj["outroStartSec"], out double outroStartSec) && outroStartSec >= 0)
            res["outroStartSec"] = Math.Round(outroStartSec, 2);

        res["energy"] = Math.Clamp(obj["energy"]?.GetValue<int>() ?? 0, 0, 100);
        res["brightness"] = Math.Clamp(obj["brightness"]?.GetValue<int>() ?? 0, 0, 100);

        if (obj["mood"] is JsonArray mArr && mArr.Count > 0)
            res["mood"] = mArr.DeepClone();

        return res.Count > 0 ? res : null;
    }

    private static JsonObject? TryParseLastJsonObjectLine(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        var lines = stdout.Split('\n');
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string ln = lines[i].Trim();
            if (ln.StartsWith('{') && ln.EndsWith('}'))
            {
                try
                {
                    if (JsonNode.Parse(ln) is JsonObject jo) return jo;
                }
                catch { }
            }
        }
        int idx = stdout.LastIndexOf('{');
        if (idx >= 0)
        {
            try { return JsonNode.Parse(stdout[idx..]) as JsonObject; } catch { }
        }
        return null;
    }

    private static JsonArray? TryParseLastJsonArrayLine(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        var lines = stdout.Split('\n');
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string ln = lines[i].Trim();
            if (ln.StartsWith('[') && ln.EndsWith(']'))
            {
                try
                {
                    if (JsonNode.Parse(ln) is JsonArray ja) return ja;
                }
                catch { }
            }
        }
        int start = stdout.IndexOf('[');
        int end = stdout.LastIndexOf(']');
        if (start >= 0 && end > start)
        {
            try { return JsonNode.Parse(stdout[start..(end + 1)]) as JsonArray; } catch { }
        }
        return null;
    }

    /// <summary>
    /// Analyzes unanalyzed local audio tracks in warm batches of up to 20 files per
    /// <c>python.exe audio_analyze.py --batch ...</c> process (avoiding repeated Python/librosa/numba cold starts),
    /// with automatic single-file fallback if <c>--batch</c> fails on any chunk.
    /// </summary>
    public async Task<Dictionary<string, JsonObject>> AnalyzeAudioTracksBatchWithLibrosaAsync(
        IEnumerable<string> filePaths,
        CancellationToken ct = default)
    {
        var results = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        if (filePaths == null) return results;

        var tool = ResolveAudioAnalyzer();
        if (tool == null) return results;

        var validFiles = new List<string>();
        var dedupe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in filePaths)
        {
            string clean = (raw ?? "").Trim().Trim('"');
            if (clean.Length <= 3 || !dedupe.Add(clean)) continue;
            if (IsReadableNonZeroAudioFile(clean))
                validFiles.Add(clean);
        }

        if (validFiles.Count == 0) return results;

        var (venvPy, scriptPath) = tool.Value;
        string? ffmpeg = ResolveFfmpegForAnalyzer();

        foreach (var chunk in validFiles.Chunk(MaxLibrosaBatchSize))
        {
            if (ct.IsCancellationRequested) break;

            bool batchParsed = false;
            var seenInBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var psi = new ProcessStartInfo(venvPy)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-X");
            psi.ArgumentList.Add("utf8");
            psi.ArgumentList.Add(scriptPath);
            psi.ArgumentList.Add("--batch");
            if (!string.IsNullOrEmpty(ffmpeg))
            {
                psi.ArgumentList.Add("--ffmpeg");
                psi.ArgumentList.Add(ffmpeg);
            }
            foreach (var fp in chunk)
                psi.ArgumentList.Add(fp);

            try
            {
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    if (NativeAutomationWatchersService.IsAnyGameActiveStatic)
                    {
                        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    }
                    else
                    {
                        UniversalPlatformResolver.DisableProcessEcoQosAndBoost(proc, boostAboveNormal: false);
                    }

                    int timeoutSec = Math.Clamp(25 + chunk.Length * 12, 35, 265);
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
                    var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
                    var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
                    try
                    {
                        await proc.WaitForExitAsync(cts.Token);
                        string stdout = (await outTask).Trim();
                        _ = await errTask;
                        var arr = TryParseLastJsonArrayLine(stdout);
                        if (arr != null)
                        {
                            batchParsed = true;
                            foreach (var node in arr)
                            {
                                if (node is not JsonObject itemObj) continue;
                                string itemPath = (itemObj["path"]?.GetValue<string>() ?? "").Trim();
                                if (string.IsNullOrEmpty(itemPath)) continue;
                                seenInBatch.Add(itemPath);

                                var extracted = ExtractAudioAnalysisFields(itemObj);
                                if (extracted != null)
                                    results[itemPath] = extracted;
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
            catch { }

            if (ct.IsCancellationRequested) break;

            // Automatic single-file fallback if --batch failed on the chunk or missed any file entry
            if (!batchParsed || seenInBatch.Count < chunk.Length)
            {
                foreach (var fp in chunk)
                {
                    if (ct.IsCancellationRequested) break;
                    if (batchParsed && seenInBatch.Contains(fp)) continue;
                    var single = await RunAudioAnalyzerAsync(fp, ct);
                    if (single != null)
                    {
                        var singleObj = new JsonObject();
                        foreach (var kv in single)
                            singleObj[kv.Key] = kv.Value?.DeepClone();
                        results[fp] = singleObj;
                    }
                }
            }
        }

        return results;
    }

    private static async Task<Dictionary<string, JsonNode?>?> RunAudioAnalyzerAsync(string filePath, CancellationToken ct)
    {
        var tool = ResolveAudioAnalyzer();
        if (tool == null) return null;
        if (!IsReadableNonZeroAudioFile(filePath)) return null;

        var (venvPy, scriptPath) = tool.Value;
        string? ffmpeg = ResolveFfmpegForAnalyzer();

        var psi = new ProcessStartInfo(venvPy)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add(scriptPath);
        psi.ArgumentList.Add(filePath);
        if (!string.IsNullOrEmpty(ffmpeg)) psi.ArgumentList.Add(ffmpeg);

        try
        {
            using var proc = Process.Start(psi);
            if (proc == null) return null;
            if (NativeAutomationWatchersService.IsAnyGameActiveStatic)
            {
                try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            }
            else
            {
                UniversalPlatformResolver.DisableProcessEcoQosAndBoost(proc, boostAboveNormal: false);
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(25));
            var outTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(cts.Token);
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } return null; }
            string stdout = (await outTask).Trim();
            _ = await errTask;
            var obj = TryParseLastJsonObjectLine(stdout);
            var extracted = ExtractAudioAnalysisFields(obj);
            if (extracted == null) return null;
            var dict = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            foreach (var kv in extracted)
                dict[kv.Key] = kv.Value?.DeepClone();
            return dict;
        }
        catch { return null; }
    }

    private static string? ResolveFfprobe()
    {
        if (!string.IsNullOrWhiteSpace(ProcessRunner.FfprobeExe) && File.Exists(ProcessRunner.FfprobeExe))
            return ProcessRunner.FfprobeExe;
        string local = Path.Combine(ProcessRunner.GameToolsDir, "ffprobe.exe");
        if (File.Exists(local)) return local;
        string tools = Path.Combine(ProcessRunner.GameToolsDir, "tools", "ffprobe.exe");
        if (File.Exists(tools)) return tools;
        string toolsBin = Path.Combine(ProcessRunner.GameToolsDir, "tools", "ffmpeg", "bin", "ffprobe.exe");
        if (File.Exists(toolsBin)) return toolsBin;
        string jellyfin = Path.Combine(ProcessRunner.GameToolsDir, "JellyfinServer", "jellyfin", "ffprobe.exe");
        if (File.Exists(jellyfin)) return jellyfin;
        try
        {
            string wgPkg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wgPkg))
            {
                foreach (var d in Directory.EnumerateDirectories(wgPkg, "Gyan.FFmpeg*"))
                {
                    var match = Directory.EnumerateFiles(d, "ffprobe.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (match != null) return match;
                }
            }
        }
        catch { }
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string cand = Path.Combine(dir.Trim(), "ffprobe.exe");
                    if (File.Exists(cand)) return cand;
                }
                catch { }
            }
        }
        return null;
    }

    private static async Task<Dictionary<string, JsonNode?>?> RunFfprobeAsync(string filePath, CancellationToken ct)
    {
        string? exe = ResolveFfprobe();
        if (exe == null) return null;

        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("quiet");
        psi.ArgumentList.Add("-print_format");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add("-show_format");
        psi.ArgumentList.Add("-show_streams");
        psi.ArgumentList.Add(filePath);

        using var proc = Process.Start(psi);
        if (proc == null) return null;

        using var tCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        tCts.CancelAfter(TimeSpan.FromSeconds(4));
        var outTask = proc.StandardOutput.ReadToEndAsync(tCts.Token);
        var errTask = proc.StandardError.ReadToEndAsync(tCts.Token);
        try
        {
            await Task.WhenAll(outTask, errTask);
            await proc.WaitForExitAsync(tCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return null;
        }

        string json = await outTask;
        if (string.IsNullOrWhiteSpace(json)) return null;
        var root = JsonNode.Parse(json);
        var aStream = root?["streams"]?.AsArray()?.FirstOrDefault(s => s?["codec_type"]?.GetValue<string>() == "audio");
        if (aStream == null) return null;

        var d = new Dictionary<string, JsonNode?>();
        d["codec"] = (aStream["codec_name"]?.GetValue<string>() ?? "").ToUpperInvariant();
        if (int.TryParse(aStream["sample_rate"]?.ToString(), out int sr)) d["sampleRate"] = sr;
        if (int.TryParse(aStream["channels"]?.ToString(), out int ch)) d["channels"] = ch;
        int bd = aStream["bits_per_raw_sample"]?.GetValue<int>() ?? aStream["bits_per_sample"]?.GetValue<int>() ?? 0;
        if (bd > 0) d["bitDepth"] = bd;
        string? brStr = aStream["bit_rate"]?.ToString() ?? root?["format"]?["bit_rate"]?.ToString();
        if (long.TryParse(brStr, out long br) && br > 0) d["bitrateKbps"] = (int)Math.Round(br / 1000.0);
        if (double.TryParse(root?["format"]?["duration"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dur) && dur > 0)
            d["durationSec"] = (int)Math.Round(dur);
        return d;
    }

    // ==================== ON-DEMAND DISCOVER HYDRATION (CACHE-FIRST) ====================

    public async Task<object> HydrateDiscoverBatchAsync(JsonElement body, CancellationToken ct = default)
    {
        string domain = body.TryGetProperty("domain", out var dEl) ? (dEl.GetString() ?? "").ToLowerInvariant() : "";
        if (!body.TryGetProperty("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array)
            return new { ok = false, message = "items array required." };

        var results = new ConcurrentDictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        int newlyFetchedCount = 0;

        if (domain == "films")
        {
            // O(1) lookup map for owned films instead of O(N) linear scan per item
            var ownedByImdb = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            var filmMap = _taste?.GetFilmImdbCache(false);
            if (filmMap != null)
            {
                foreach (var v in filmMap.Values)
                {
                    if (v["enrichedV2"]?.GetValue<bool>() != true) continue;
                    string id = v["imdbId"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(id)) ownedByImdb[id] = v;
                }
            }

            var toFetch = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in itemsEl.EnumerateArray().Take(150))
            {
                string imdbId = (el.TryGetProperty("imdbId", out var ie) ? (ie.GetString() ?? "") : "").Trim();
                if (string.IsNullOrWhiteSpace(imdbId) || !seen.Add(imdbId)) continue;

                var discHit = GetDiscoverFilmEntry(imdbId);
                if (discHit?["enrichedV2"]?.GetValue<bool>() == true) { results[imdbId] = discHit; continue; }
                if (ownedByImdb.TryGetValue(imdbId, out var ownedHit)) { results[imdbId] = ownedHit; continue; }
                toFetch.Add(imdbId);
            }

            if (toFetch.Count > 0)
            {
                var newlyFetched = new ConcurrentDictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
                var chunks = toFetch.Chunk(25).ToList();
                using var chunkSem = new SemaphoreSlim(4);
                await Task.WhenAll(chunks.Select(async chunk =>
                {
                    await chunkSem.WaitAsync(ct);
                    try
                    {
                        var batchMap = await FetchImdbRichMetadataBatchAsync(chunk, ct);
                        foreach (var kv in batchMap)
                        {
                            results[kv.Key] = kv.Value;
                            newlyFetched[kv.Key] = kv.Value;
                        }
                    }
                    catch { }
                    finally { chunkSem.Release(); }
                }));

                if (!newlyFetched.IsEmpty)
                {
                    newlyFetchedCount = newlyFetched.Count;
                    // ONE single atomic disk write instead of 60-150 separate 2.35 MB Flush(true) fsyncs!
                    SaveDiscoverFilmEntriesBatch(newlyFetched);
                    lock (_fileLock)
                    {
                        var map = LoadDict(_cinemaImdbDbPath);
                        bool anyOwnedUpdated = false;
                        foreach (var kv in map)
                        {
                            string id = kv.Value["imdbId"]?.GetValue<string>() ?? "";
                            if (!string.IsNullOrWhiteSpace(id) && newlyFetched.TryGetValue(id, out var freshMeta))
                            {
                                MergeImdbPatch(kv.Value, freshMeta);
                                anyOwnedUpdated = true;
                            }
                        }
                        if (anyOwnedUpdated) SaveDict(_cinemaImdbDbPath, map);
                    }
                }
            }
        }
        else if (domain == "tv")
        {
            var pendingTv = new List<(string Key, string ImdbId, int MzId)>();
            foreach (var el in itemsEl.EnumerateArray().Take(150))
            {
                string imdbId = (el.TryGetProperty("imdbId", out var ie) ? (ie.GetString() ?? "") : "").Trim();
                int mzId = el.TryGetProperty("tvMazeId", out var me) && me.ValueKind == JsonValueKind.Number ? me.GetInt32() : 0;
                string key = !string.IsNullOrWhiteSpace(imdbId) ? imdbId : (mzId > 0 ? $"mz:{mzId}" : "");
                if (string.IsNullOrWhiteSpace(key)) continue;

                var cached = GetTvImdbEntry(imdbId, mzId);
                if (cached?["enrichedV2"]?.GetValue<bool>() == true)
                {
                    results[key] = cached;
                    if (mzId > 0) results[$"mz:{mzId}"] = cached;
                    continue;
                }
                pendingTv.Add((key, imdbId, mzId));
            }

            if (pendingTv.Count > 0)
            {
                var withImdb = pendingTv.Where(p => !string.IsNullOrWhiteSpace(p.ImdbId) && p.ImdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase)).ToList();
                var withoutImdb = pendingTv.Where(p => string.IsNullOrWhiteSpace(p.ImdbId) || !p.ImdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase)).ToList();
                var newTvToSave = new ConcurrentBag<(string ImdbId, int TvMazeId, JsonObject Entry)>();

                if (withImdb.Count > 0)
                {
                    var chunks = withImdb.Select(x => x.ImdbId).Distinct(StringComparer.OrdinalIgnoreCase).Chunk(25).ToList();
                    using var chunkSem = new SemaphoreSlim(4);
                    var fetchedImdb = new ConcurrentDictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
                    await Task.WhenAll(chunks.Select(async chunk =>
                    {
                        await chunkSem.WaitAsync(ct);
                        try
                        {
                            var batchMap = await FetchImdbRichMetadataBatchAsync(chunk, ct);
                            foreach (var kv in batchMap) fetchedImdb[kv.Key] = kv.Value;
                        }
                        catch { }
                        finally { chunkSem.Release(); }
                    }));

                    foreach (var item in withImdb)
                    {
                        if (fetchedImdb.TryGetValue(item.ImdbId, out var jo))
                        {
                            results[item.Key] = jo;
                            if (item.MzId > 0) results[$"mz:{item.MzId}"] = jo;
                            newTvToSave.Add((item.ImdbId, item.MzId, jo));
                        }
                    }
                }

                if (withoutImdb.Count > 0)
                {
                    using var mzSem = new SemaphoreSlim(10);
                    await Task.WhenAll(withoutImdb.Select(async item =>
                    {
                        await mzSem.WaitAsync(ct);
                        try
                        {
                            var fetched = await EnrichSingleTvAsync("", item.ImdbId, item.MzId, ct);
                            if (fetched != null)
                            {
                                results[item.Key] = fetched;
                                if (item.MzId > 0) results[$"mz:{item.MzId}"] = fetched;
                                Interlocked.Increment(ref newlyFetchedCount);
                            }
                        }
                        catch { }
                        finally { mzSem.Release(); }
                    }));
                }

                if (!newTvToSave.IsEmpty)
                {
                    newlyFetchedCount += newTvToSave.Count;
                    SaveTvImdbEntriesBatch(newTvToSave);
                }
            }
        }
        else if (domain == "games")
        {
            var ownedGameByAppId = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            var gameMap = _taste?.GetGameMetaCache(false);
            if (gameMap != null)
            {
                foreach (var v in gameMap.Values)
                {
                    if (v["enrichedV2"]?.GetValue<bool>() != true) continue;
                    string aid = v["steamAppId"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(aid)) ownedGameByAppId[aid] = v;
                }
            }

            var toFetchGames = new List<string>();
            var seenAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in itemsEl.EnumerateArray().Take(120))
            {
                string appId = (el.TryGetProperty("steamAppId", out var se) ? (se.GetString() ?? "") : "").Trim();
                if (string.IsNullOrWhiteSpace(appId) || !appId.All(char.IsDigit) || !seenAppIds.Add(appId)) continue;
                var discGameHit = GetDiscoverGameEntry(appId);
                if (discGameHit?["enrichedV2"]?.GetValue<bool>() == true) { results[appId] = discGameHit; continue; }
                if (ownedGameByAppId.TryGetValue(appId, out var hit)) { results[appId] = hit; continue; }
                toFetchGames.Add(appId);
            }

            if (toFetchGames.Count > 0)
            {
                var newlyFetchedGames = new ConcurrentDictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
                using var gameSem = new SemaphoreSlim(14);
                await Task.WhenAll(toFetchGames.Select(async appId =>
                {
                    await gameSem.WaitAsync(ct);
                    try
                    {
                        var fetched = await FetchSteamRichMetadataAsync(appId, ct);
                        if (fetched != null)
                        {
                            results[appId] = fetched;
                            newlyFetchedGames[appId] = fetched;
                        }
                    }
                    catch { }
                    finally { gameSem.Release(); }
                }));

                if (!newlyFetchedGames.IsEmpty)
                {
                    newlyFetchedCount = newlyFetchedGames.Count;
                    SaveDiscoverGameEntriesBatch(newlyFetchedGames);
                }
            }
        }
        else if (domain == "music")
        {
            var tasks = new List<Task>();
            using var musSem = new SemaphoreSlim(12);
            foreach (var el in itemsEl.EnumerateArray().Take(100))
            {
                string artist = el.TryGetProperty("artist", out var ae) ? (ae.GetString() ?? "") : "";
                string title = el.TryGetProperty("title", out var te) ? (te.GetString() ?? "") : "";
                string key = MakeMusicMetaKey(artist, title);
                if (key == "|") continue;
                var hit = GetMusicMetaEntry(artist, title);
                if (hit?["enrichedV2"]?.GetValue<bool>() == true) { results[key] = hit; continue; }

                tasks.Add(Task.Run(async () =>
                {
                    await musSem.WaitAsync(ct);
                    try
                    {
                        var fetched = await EnrichSingleMusicAsync(artist, title, null, ct);
                        if (fetched != null)
                        {
                            results[key] = fetched;
                            Interlocked.Increment(ref newlyFetchedCount);
                        }
                    }
                    catch { }
                    finally { musSem.Release(); }
                }, ct));
            }
            await Task.WhenAll(tasks);
        }

        if (newlyFetchedCount > 0)
        {
            // Clear cached /api/discover/* page JSON so subsequent loads immediately embed newly hydrated advisories/ratings!
            try { DiscoverResponseCache.ClearAll(); } catch { }
        }

        return new { ok = true, domain, hydrated = results.Count, newlyFetched = newlyFetchedCount, data = results };
    }

    public async Task<object> GetParentsGuideNotesAsync(string imdbId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imdbId) || !imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = "Valid IMDb ID required." };
        string tt = imdbId.Trim();

        // Check local film or TV caches first for already-stored nonSpoilerNotes
        JsonObject? cachedPg = null;
        var filmHit = (_taste?.GetFilmImdbCache(false) ?? LoadDict(_cinemaImdbDbPath)).Values
            .FirstOrDefault(v => string.Equals(v["imdbId"]?.GetValue<string>(), tt, StringComparison.OrdinalIgnoreCase));
        if (filmHit?["parentsGuide"] is JsonObject fpg) cachedPg = fpg;
        else if (GetTvImdbEntry(tt)?["parentsGuide"] is JsonObject tpg) cachedPg = tpg;

        if (cachedPg != null && cachedPg.Any(kv => (kv.Value?["nonSpoilerNotes"] as JsonArray)?.Count > 0))
        {
            var cachedOut = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in cachedPg)
                cachedOut[kv.Key] = (kv.Value?["nonSpoilerNotes"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new();
            return new { ok = true, imdbId = tt, cached = true, notes = cachedOut };
        }

        // Fetch live non-spoiler items via IMDb GraphQL
        const string gql = """
            query($id: ID!) {
              title(id: $id) {
                parentsGuide {
                  categories {
                    category { id }
                    guideItems(first: 15) {
                      edges { node { isSpoiler text { plainText } } }
                    }
                  }
                }
              }
            }
            """;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.graphql.imdb.com/");
            req.Headers.Add("x-imdb-client-name", "imdb-web-next");
            req.Content = new StringContent(JsonSerializer.Serialize(new { query = gql, variables = new { id = tt } }), Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return new { ok = false, message = $"IMDb returned {(int)resp.StatusCode}." };
            string body = await resp.Content.ReadAsStringAsync(ct);
            var cats = JsonNode.Parse(body)?["data"]?["title"]?["parentsGuide"]?["categories"]?.AsArray();
            var notes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (cats != null)
            {
                foreach (var c in cats)
                {
                    string cid = (c?["category"]?["id"]?.GetValue<string>() ?? "").ToLowerInvariant();
                    if (!PgKeys.Contains(cid.ToUpperInvariant())) continue;
                    var list = new List<string>();
                    if (c?["guideItems"]?["edges"] is JsonArray edges)
                    {
                        foreach (var e in edges)
                        {
                            if (e?["node"]?["isSpoiler"]?.GetValue<bool>() == true) continue;
                            string txt = (e?["node"]?["text"]?["plainText"]?.GetValue<string>() ?? "").Trim();
                            if (string.IsNullOrWhiteSpace(txt)) continue;
                            if (txt.Length > 260) txt = txt[..260] + "…";
                            list.Add(txt);
                            if (list.Count >= 10) break;
                        }
                    }
                    notes[cid] = list;
                }
            }

            // Persist back into film or TV cache if entry exists
            lock (_fileLock)
            {
                var fmap = LoadDict(_cinemaImdbDbPath);
                var fkv = fmap.FirstOrDefault(kv => string.Equals(kv.Value["imdbId"]?.GetValue<string>(), tt, StringComparison.OrdinalIgnoreCase));
                if (fkv.Value?["parentsGuide"] is JsonObject fpgObj)
                {
                    foreach (var nkv in notes)
                        if (fpgObj[nkv.Key] is JsonObject co)
                            co["nonSpoilerNotes"] = new JsonArray(nkv.Value.Select(s => (JsonNode)s).ToArray());
                    SaveDict(_cinemaImdbDbPath, fmap);
                }
            }
            _taste?.GetFilmImdbCache(true);
            lock (_tvLock)
            {
                if (_tvCache != null && _tvCache.TryGetValue(tt, out var tvRow) && tvRow["parentsGuide"] is JsonObject tpgObj)
                {
                    foreach (var nkv in notes)
                        if (tpgObj[nkv.Key] is JsonObject co)
                            co["nonSpoilerNotes"] = new JsonArray(nkv.Value.Select(s => (JsonNode)s).ToArray());
                    SaveDict(_tvImdbDbPath, _tvCache);
                }
            }
            return new { ok = true, imdbId = tt, cached = false, notes };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    // ==================== SAVED FILTER PRESETS ("SMART COLLECTIONS") ====================

    private static List<JsonObject> BuildStarterPresets()
    {
        string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        JsonObject Mk(string id, string name, string scope, string stateJson) => new()
        {
            ["id"] = id,
            ["name"] = name,
            ["scope"] = scope,
            ["state"] = JsonNode.Parse(stateJson),
            ["updatedAt"] = now,
            ["isStarter"] = true
        };
        return new List<JsonObject>
        {
            Mk("starter_cozy_4k", "Cozy 4K Date Night", "films_lib",
                """{"query":"","facets":{"tech":{"mode":"and","include":["4K UHD","HDR / DoVi"],"exclude":[]},"status":{"mode":"or","include":["Unstarted"],"exclude":[]},"genres":{"mode":"or","include":[],"exclude":["Horror"]}},"ranges":{"imdbRating":{"min":7.5,"max":null},"runtimeMin":{"min":85,"max":130}},"advisories":{"nudity":"mild","violence":"mild","profanity":"any","alcohol":"any","frightening":"mild"},"hideUnknownAdvisory":false,"sort":"couple","sortDir":"desc"}"""),
            Mk("starter_family_pg13", "Family / <= Mild", "films_lib",
                """{"query":"","facets":{},"ranges":{"imdbRating":{"min":6.5,"max":null}},"advisories":{"nudity":"mild","violence":"mild","profanity":"mild","alcohol":"mild","frightening":"mild"},"hideUnknownAdvisory":false,"sort":"bayesian","sortDir":"desc"}"""),
            Mk("starter_mc_85", "Critics 85+ Masterpieces", "films_lib",
                """{"query":"","facets":{},"ranges":{"metacritic":{"min":85,"max":null}},"advisories":{},"hideUnknownAdvisory":false,"sort":"metacritic","sortDir":"desc"}"""),
            Mk("starter_weekend_games", "Short Weekend Gems", "games_lib",
                """{"query":"","facets":{"features":{"mode":"or","include":["Installed"],"exclude":[]}},"ranges":{"estHours":{"min":0.5,"max":10},"scorePct":{"min":85,"max":null}},"advisories":{},"hideUnknownAdvisory":false,"sort":"score","sortDir":"desc"}"""),
            Mk("starter_couch_coop", "Couch Co-Op Nights", "games_lib",
                """{"query":"","facets":{"features":{"mode":"or","include":["Couch Co-Op"],"exclude":[]}},"ranges":{},"advisories":{},"hideUnknownAdvisory":false,"sort":"match","sortDir":"desc"}"""),
            Mk("starter_lossless_clean", "Lossless Clean", "music_local",
                """{"query":"","facets":{"lossless":{"mode":"or","include":["Lossless"],"exclude":[]},"explicit":{"mode":"or","include":["Clean"],"exclude":[]}},"ranges":{},"advisories":{},"hideUnknownAdvisory":false,"sort":"title","sortDir":"asc"}""")
        };
    }

    public object GetPresets(string? scope = null)
    {
        lock (_presetLock)
        {
            if (_presetsCache == null)
            {
                _presetsCache = new List<JsonObject>();
                if (File.Exists(_presetsPath))
                {
                    try
                    {
                        var arr = JsonNode.Parse(File.ReadAllText(_presetsPath))?.AsArray();
                        if (arr != null)
                        {
                            foreach (var x in arr)
                                if (x is JsonObject jo) _presetsCache.Add(jo);
                        }
                    }
                    catch { }
                }
                else
                {
                    _presetsCache = BuildStarterPresets();
                    AtomicWriteJson(_presetsPath, new JsonArray(_presetsCache.Select(x => x.DeepClone()).ToArray()).ToJsonString(PrettyOpts));
                }
            }
            var items = string.IsNullOrWhiteSpace(scope)
                ? _presetsCache
                : _presetsCache.Where(p => string.Equals(p["scope"]?.GetValue<string>(), scope, StringComparison.OrdinalIgnoreCase)).ToList();
            return new { ok = true, presets = items };
        }
    }

    // ==================== OPTIONAL TMDB v3 KEY & SERVER-SIDE DISCOVER ====================

    private string ReadTmdbApiKey()
    {
        try
        {
            if (!File.Exists(_tmdbConfigPath)) return "";
            var j = JsonNode.Parse(File.ReadAllText(_tmdbConfigPath));
            return (j?["apiKey"]?.GetValue<string>() ?? "").Trim();
        }
        catch { return ""; }
    }

    public object GetTmdbConfig()
    {
        string key = ReadTmdbApiKey();
        string masked = key.Length >= 8 ? $"{key[..4]}...{key[^4..]}" : (key.Length > 0 ? "****" : "");
        return new { ok = true, hasKey = key.Length > 0, maskedKey = masked };
    }

    public object SaveTmdbConfig(JsonElement body)
    {
        string key = body.TryGetProperty("apiKey", out var kEl) ? (kEl.GetString() ?? "").Trim() : "";
        bool clear = body.TryGetProperty("clear", out var cEl) && cEl.ValueKind == JsonValueKind.True;
        if (clear || string.IsNullOrWhiteSpace(key))
        {
            try { if (File.Exists(_tmdbConfigPath)) File.Delete(_tmdbConfigPath); } catch { }
            return new { ok = true, hasKey = false, maskedKey = "", message = "Cleared TMDB API key — running 100% keyless." };
        }
        AtomicWriteJson(_tmdbConfigPath, new JsonObject { ["apiKey"] = key, ["updatedAt"] = DateTime.UtcNow.ToString("o") }.ToJsonString(PrettyOpts));
        return new { ok = true, hasKey = true, maskedKey = key.Length >= 8 ? $"{key[..4]}...{key[^4..]}" : "****", message = "Saved optional TMDB v3 API key locally." };
    }

    public async Task<object> TmdbDiscoverAsync(string mediaType, Dictionary<string, string> queryParams, CancellationToken ct = default)
    {
        string key = ReadTmdbApiKey();
        if (string.IsNullOrWhiteSpace(key))
            return new { ok = true, needsKey = true, totalResults = 0, results = Array.Empty<object>(), message = "No TMDB v3 API key configured — add an optional free key in System Setup to enable server-side TMDB Discover." };

        string kind = mediaType.Equals("tv", StringComparison.OrdinalIgnoreCase) ? "tv" : "movie";
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sort_by", "page", "with_genres", "without_genres", "with_keywords", "without_keywords",
            "certification_country", "certification", "certification.lte", "certification.gte",
            "vote_count.gte", "vote_average.gte", "vote_average.lte",
            "with_runtime.gte", "with_runtime.lte", "with_original_language", "with_origin_country",
            "with_networks", "primary_release_date.gte", "primary_release_date.lte",
            "first_air_date.gte", "first_air_date.lte"
        };
        var qs = new List<string> { $"api_key={Uri.EscapeDataString(key)}" };
        foreach (var kv in queryParams)
        {
            if (allowed.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                qs.Add($"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}");
        }
        try
        {
            string raw = await Http.GetStringAsync($"https://api.themoviedb.org/3/discover/{kind}?{string.Join("&", qs)}", ct);
            var root = JsonNode.Parse(raw);
            var results = new List<object>();
            if (root?["results"] is JsonArray arr)
            {
                foreach (var it in arr)
                {
                    string poster = it?["poster_path"]?.GetValue<string>() ?? "";
                    results.Add(new
                    {
                        tmdbId = it?["id"]?.GetValue<int>() ?? 0,
                        title = (kind == "tv" ? it?["name"]?.GetValue<string>() : it?["title"]?.GetValue<string>()) ?? "",
                        year = ((kind == "tv" ? it?["first_air_date"]?.GetValue<string>() : it?["release_date"]?.GetValue<string>()) ?? "") is string dt && dt.Length >= 4 ? dt[..4] : "",
                        rating = it?["vote_average"]?.GetValue<double>() ?? 0,
                        votes = it?["vote_count"]?.GetValue<int>() ?? 0,
                        language = it?["original_language"]?.GetValue<string>() ?? "",
                        overview = it?["overview"]?.GetValue<string>() ?? "",
                        posterUrl = !string.IsNullOrEmpty(poster) ? $"https://image.tmdb.org/t/p/w342{poster}" : ""
                    });
                }
            }
            return new { ok = true, mediaType = kind, page = root?["page"]?.GetValue<int>() ?? 1, totalResults = root?["total_results"]?.GetValue<int>() ?? 0, results };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"TMDB Discover failed: {ex.Message}" };
        }
    }

    public object SavePreset(JsonElement body)
    {
        string action = body.TryGetProperty("action", out var aEl) ? (aEl.GetString() ?? "save").ToLowerInvariant() : "save";
        lock (_presetLock)
        {
            GetPresets(); // ensure loaded
            if (action == "delete")
            {
                string delId = body.TryGetProperty("id", out var dEl) ? (dEl.GetString() ?? "") : "";
                _presetsCache!.RemoveAll(p => string.Equals(p["id"]?.GetValue<string>(), delId, StringComparison.OrdinalIgnoreCase));
                AtomicWriteJson(_presetsPath, new JsonArray(_presetsCache.Select(x => x.DeepClone()).ToArray()).ToJsonString(PrettyOpts));
                return new { ok = true, presets = _presetsCache, message = "Preset removed." };
            }

            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "").Trim() : "";
            string name = body.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "").Trim() : "";
            string scope = body.TryGetProperty("scope", out var sEl) ? (sEl.GetString() ?? "").Trim().ToLowerInvariant() : "";
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(scope))
                return new { ok = false, message = "Preset name and scope are required." };

            string stateJson = body.TryGetProperty("state", out var stEl) ? stEl.GetRawText() : "{}";
            var existing = string.IsNullOrEmpty(id) ? null : _presetsCache!.FirstOrDefault(p => string.Equals(p["id"]?.GetValue<string>(), id, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                existing = new JsonObject { ["id"] = "fp_" + Guid.NewGuid().ToString("N")[..10] };
                _presetsCache!.Add(existing);
            }
            existing["name"] = name;
            existing["scope"] = scope;
            existing["state"] = JsonNode.Parse(stateJson);
            existing["updatedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

            AtomicWriteJson(_presetsPath, new JsonArray(_presetsCache!.Select(x => x.DeepClone()).ToArray()).ToJsonString(PrettyOpts));
            return new { ok = true, preset = existing, presets = _presetsCache!.Where(p => p["scope"]?.GetValue<string>() == scope).ToList(), message = $"Saved preset '{name}'!" };
        }
    }

    // ==================== HELPERS ====================

    /// <summary>
    /// Optional SteamGridDB v2 API fallback (`steamgriddb.com/api/v2`) for non-Steam / DRM-Free / GOG / Epic
    /// vertical 600x900 cover grids and wide hero banners when `steamGridDbApiKey` is configured locally.
    /// </summary>
    public async Task<JsonObject?> FetchSteamGridDbArtworkAsync(string gameName, string? steamAppId = null, CancellationToken ct = default)
    {
        string key = ReadMetaConfigFull().SteamGridDbApiKey;
        if (string.IsNullOrWhiteSpace(key) || (string.IsNullOrWhiteSpace(gameName) && string.IsNullOrWhiteSpace(steamAppId)))
            return null;

        try
        {
            async Task<JsonNode?> SgdbGetAsync(string relPath)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.steamgriddb.com/api/v2{relPath}");
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                using var resp = await Http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode) return null;
                return JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            }

            int sgdbId = 0;
            string resolvedTitle = gameName ?? "";
            if (!string.IsNullOrWhiteSpace(steamAppId) && steamAppId.Trim().All(char.IsDigit))
            {
                var bySteam = await SgdbGetAsync($"/games/steam/{Uri.EscapeDataString(steamAppId.Trim())}");
                if (bySteam?["success"]?.GetValue<bool>() == true)
                {
                    sgdbId = bySteam["data"]?["id"]?.GetValue<int>() ?? 0;
                    resolvedTitle = bySteam["data"]?["name"]?.GetValue<string>() ?? resolvedTitle;
                }
            }
            if (sgdbId <= 0 && !string.IsNullOrWhiteSpace(gameName))
            {
                var ac = await SgdbGetAsync($"/search/autocomplete/{Uri.EscapeDataString(gameName.Trim())}");
                if (ac?["success"]?.GetValue<bool>() == true && ac["data"] is JsonArray arr && arr.Count > 0)
                {
                    string want = NormKey(gameName);
                    var best = arr.OfType<JsonObject>().FirstOrDefault(x => NormKey(x["name"]?.GetValue<string>()) == want)
                            ?? arr[0] as JsonObject;
                    if (best != null)
                    {
                        sgdbId = best["id"]?.GetValue<int>() ?? 0;
                        resolvedTitle = best["name"]?.GetValue<string>() ?? resolvedTitle;
                    }
                }
            }
            if (sgdbId <= 0) return null;

            string gridUrl = "";
            var grids = await SgdbGetAsync($"/grids/game/{sgdbId}?dimensions=600x900");
            if (grids?["success"]?.GetValue<bool>() == true && grids["data"] is JsonArray gArr && gArr.Count > 0)
                gridUrl = gArr[0]?["url"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(gridUrl))
            {
                var anyGrids = await SgdbGetAsync($"/grids/game/{sgdbId}");
                if (anyGrids?["success"]?.GetValue<bool>() == true && anyGrids["data"] is JsonArray agArr && agArr.Count > 0)
                    gridUrl = agArr[0]?["url"]?.GetValue<string>() ?? "";
            }

            string heroUrl = "";
            var heroes = await SgdbGetAsync($"/heroes/game/{sgdbId}");
            if (heroes?["success"]?.GetValue<bool>() == true && heroes["data"] is JsonArray hArr && hArr.Count > 0)
                heroUrl = hArr[0]?["url"]?.GetValue<string>() ?? "";

            if (string.IsNullOrWhiteSpace(gridUrl) && string.IsNullOrWhiteSpace(heroUrl))
                return null;

            var res = new JsonObject
            {
                ["sgdbGameId"] = sgdbId,
                ["sgdbTitle"] = resolvedTitle
            };
            if (!string.IsNullOrWhiteSpace(gridUrl)) res["sgdbGridUrl"] = gridUrl;
            if (!string.IsNullOrWhiteSpace(heroUrl)) res["sgdbHeroUrl"] = heroUrl;
            return res;
        }
        catch
        {
            return null;
        }
    }

    public async Task<object> TestSteamGridDbAsync(string? query, CancellationToken ct = default)
    {
        string key = ReadMetaConfigFull().SteamGridDbApiKey;
        if (string.IsNullOrWhiteSpace(key))
            return new { ok = true, needsKey = true, message = "No SteamGridDB API key configured — add an optional free key to fetch non-Steam 600×900 grids & hero banners." };

        string q = string.IsNullOrWhiteSpace(query) ? "Hades" : query.Trim();
        var art = await FetchSteamGridDbArtworkAsync(q, null, ct);
        if (art == null)
            return new { ok = false, message = $"SteamGridDB returned no artwork for '{q}' (verify key or try another title)." };

        return new
        {
            ok = true,
            sgdbGameId = art["sgdbGameId"]?.GetValue<int>() ?? 0,
            title = art["sgdbTitle"]?.GetValue<string>() ?? q,
            gridUrl = art["sgdbGridUrl"]?.GetValue<string>() ?? "",
            heroUrl = art["sgdbHeroUrl"]?.GetValue<string>() ?? ""
        };
    }

    // ==================== OPTIONAL IGDB v4 (TWITCH OAUTH CLIENT CREDENTIALS) ====================

    private async Task<string?> GetOrFetchIgdbAccessTokenAsync(string clientId, string clientSecret, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            return null;

        if (!string.IsNullOrEmpty(_igdbAccessToken)
            && string.Equals(_igdbTokenClientId, clientId, StringComparison.Ordinal)
            && _igdbTokenExpiresUtc > DateTime.UtcNow.AddMinutes(2))
        {
            return _igdbAccessToken;
        }

        await _igdbAuthLock.WaitAsync(ct);
        try
        {
            if (!string.IsNullOrEmpty(_igdbAccessToken)
                && string.Equals(_igdbTokenClientId, clientId, StringComparison.Ordinal)
                && _igdbTokenExpiresUtc > DateTime.UtcNow.AddMinutes(2))
            {
                return _igdbAccessToken;
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://id.twitch.tv/oauth2/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = clientId.Trim(),
                    ["client_secret"] = clientSecret.Trim(),
                    ["grant_type"] = "client_credentials"
                })
            };
            using var resp = await Http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            string tok = (node?["access_token"]?.GetValue<string>() ?? "").Trim();
            int expiresIn = node?["expires_in"]?.GetValue<int>() ?? 3600;
            if (string.IsNullOrEmpty(tok)) return null;

            _igdbAccessToken = tok;
            _igdbTokenClientId = clientId;
            _igdbTokenExpiresUtc = DateTime.UtcNow.AddSeconds(Math.Max(300, expiresIn - 300));
            return _igdbAccessToken;
        }
        catch
        {
            return null;
        }
        finally
        {
            _igdbAuthLock.Release();
        }
    }

    /// <summary>
    /// Optional IGDB v4 lookup (`https://api.igdb.com/v4/games` via cached Twitch OAuth client_credentials token).
    /// Queries `name,summary,rating,first_release_date,genres.name,cover.image_id` and never fails offline or without keys.
    /// </summary>
    public async Task<JsonObject?> LookupIgdbGameSummaryAsync(string title, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var cfg = ReadMetaConfigModel();
        if (string.IsNullOrWhiteSpace(cfg.IgdbClientId) || string.IsNullOrWhiteSpace(cfg.IgdbClientSecret))
            return null;

        try
        {
            string? token = await GetOrFetchIgdbAccessTokenAsync(cfg.IgdbClientId, cfg.IgdbClientSecret, ct);
            if (string.IsNullOrWhiteSpace(token)) return null;

            string escaped = title.Trim().Replace("\\", "\\\\").Replace("\"", "\\\"");
            string apicalypse = $"search \"{escaped}\"; fields name,summary,rating,first_release_date,genres.name,cover.image_id; limit 5;";

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.igdb.com/v4/games")
            {
                Content = new StringContent(apicalypse, Encoding.UTF8, "text/plain")
            };
            req.Headers.TryAddWithoutValidation("Client-ID", cfg.IgdbClientId.Trim());
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            using var resp = await Http.SendAsync(req, cts.Token);
            if ((int)resp.StatusCode == 401)
            {
                _igdbAccessToken = "";
                _igdbTokenExpiresUtc = DateTime.MinValue;
                return null;
            }
            if (!resp.IsSuccessStatusCode) return null;

            var arr = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token)) as JsonArray;
            if (arr == null || arr.Count == 0) return null;

            string wantNorm = NormKey(title);
            JsonObject? best = arr.OfType<JsonObject>()
                .FirstOrDefault(g => NormKey(g["name"]?.GetValue<string>()) == wantNorm
                                  || IsStrictMetacriticTitleMatch(title, g["name"]?.GetValue<string>()))
                ?? arr[0] as JsonObject;
            if (best == null) return null;

            var res = new JsonObject
            {
                ["enrichedV2"] = true,
                ["enrichedSource"] = "igdb_v4",
                ["enrichedUtc"] = DateTime.UtcNow.ToString("o")
            };

            string igdbName = (best["name"]?.GetValue<string>() ?? "").Trim();
            if (!string.IsNullOrEmpty(igdbName)) res["igdbName"] = igdbName;

            string summary = (best["summary"]?.GetValue<string>() ?? "").Trim();
            if (!string.IsNullOrEmpty(summary))
                res["summary"] = summary.Length > 380 ? summary[..380] + "…" : summary;

            double rating = best["rating"]?.GetValue<double>() ?? 0;
            if (rating > 0)
            {
                res["igdbRating"] = Math.Round(rating, 1);
                res["scorePct"] = Math.Clamp((int)Math.Round(rating), 1, 100);
            }

            long firstRelUnix = best["first_release_date"]?.GetValue<long>() ?? 0;
            if (firstRelUnix > 0)
            {
                try
                {
                    int yr = DateTimeOffset.FromUnixTimeSeconds(firstRelUnix).UtcDateTime.Year;
                    if (yr is >= 1970 and <= 2035) res["releaseYear"] = yr;
                }
                catch { }
            }

            if (best["genres"] is JsonArray gArr && gArr.Count > 0)
            {
                var ga = new JsonArray();
                foreach (var g in gArr)
                {
                    string gn = (g?["name"]?.GetValue<string>() ?? "").Trim();
                    if (!string.IsNullOrEmpty(gn)) ga.Add(gn);
                }
                if (ga.Count > 0) res["genres"] = ga;
            }

            string imageId = (best["cover"]?["image_id"]?.GetValue<string>() ?? "").Trim();
            if (!string.IsNullOrEmpty(imageId))
            {
                res["igdbCoverImageId"] = imageId;
                res["igdbCoverUrl"] = $"https://images.igdb.com/igdb/image/upload/t_cover_big/{imageId}.jpg";
                res["igdbHeroUrl"] = $"https://images.igdb.com/igdb/image/upload/t_1080p/{imageId}.jpg";
            }

            return res;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Zero-Key GOG Catalog API fallback (`catalog.gog.com/v1/catalog`) so DRM-Free, GOG, Epic, and Hydra Vault
    /// games without a Steam AppID still receive genres, tags, developer, publisher, releaseYear, and review score!
    /// </summary>
    private async Task<JsonObject?> FetchGogCatalogMetadataAsync(string gameName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return null;
        try
        {
            string url = $"https://catalog.gog.com/v1/catalog?limit=4&query={Uri.EscapeDataString(gameName.Trim())}&order=desc:score&productType=in:game,pack&locale=en-US&countryCode=US&currencyCode=USD";
            string raw = await Http.GetStringAsync(url, ct);
            var products = JsonNode.Parse(raw)?["products"]?.AsArray();
            if (products == null || products.Count == 0) return null;

            string wantNorm = NormKey(gameName);
            JsonObject? best = products.OfType<JsonObject>()
                .FirstOrDefault(p => NormKey(p["title"]?.GetValue<string>()) == wantNorm
                                  || IsStrictMetacriticTitleMatch(gameName, p["title"]?.GetValue<string>()));
            if (best == null) return null;

            var res = new JsonObject();
            if (best["genres"] is JsonArray gArr && gArr.Count > 0)
            {
                var ga = new JsonArray();
                foreach (var g in gArr)
                {
                    string gn = g?["name"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(gn)) ga.Add(gn);
                }
                if (ga.Count > 0) res["genres"] = ga;
            }
            if (best["tags"] is JsonArray tArr && tArr.Count > 0)
            {
                var ta = new JsonArray();
                foreach (var t in tArr.Take(20))
                {
                    string tn = t?["name"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(tn)) ta.Add(tn);
                }
                if (ta.Count > 0) res["tags"] = ta;
            }
            if (best["developers"] is JsonArray devs && devs.Count > 0)
                res["developer"] = devs[0]?.GetValue<string>() ?? "";
            if (best["publishers"] is JsonArray pubs && pubs.Count > 0)
                res["publisher"] = pubs[0]?.GetValue<string>() ?? "";

            string relDate = best["releaseDate"]?.GetValue<string>() ?? "";
            var ym = FourDigitYearRx().Match(relDate);
            if (ym.Success && int.TryParse(ym.Groups[1].Value, out int yr))
                res["releaseYear"] = yr;

            int gogRating = best["reviewsRating"]?.GetValue<int>() ?? 0; // GOG scale 0..50 -> 0..100%
            if (gogRating > 0)
                res["scorePct"] = Math.Clamp(gogRating * 2, 1, 100);

            if (best["operatingSystems"] is JsonArray osArr)
            {
                var pa = new JsonArray();
                foreach (var o in osArr)
                {
                    string os = (o?.GetValue<string>() ?? "").ToLowerInvariant();
                    if (os == "windows") pa.Add("Windows");
                    else if (os is "osx" or "mac") pa.Add("macOS");
                    else if (os == "linux") pa.Add("Linux");
                }
                if (pa.Count > 0) res["platforms"] = pa;
            }

            res["enrichedV2"] = true;
            res["enrichedSource"] = "gog_catalog";
            res["enrichedUtc"] = DateTime.UtcNow.ToString("o");
            return res;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Non-AI Film/TV fallback chain when IMDb GraphQL is WAF-challenged or unreachable:
    /// 1) Optional TMDB /3/find/{imdbId}?external_source=imdb_id
    /// 2) Zero-Key Wikidata SPARQL lookup by P345 (IMDb ID)
    /// </summary>
    private async Task<JsonObject?> FetchTmdbOrWikidataFilmFallbackAsync(string imdbId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(imdbId) || !imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
            return null;

        string tmdbKey = ReadTmdbApiKey();
        if (!string.IsNullOrWhiteSpace(tmdbKey))
        {
            try
            {
                string raw = await Http.GetStringAsync($"https://api.themoviedb.org/3/find/{Uri.EscapeDataString(imdbId)}?api_key={Uri.EscapeDataString(tmdbKey)}&external_source=imdb_id", ct);
                var root = JsonNode.Parse(raw);
                var hit = (root?["movie_results"] as JsonArray)?.FirstOrDefault() as JsonObject
                       ?? (root?["tv_results"] as JsonArray)?.FirstOrDefault() as JsonObject;
                if (hit != null)
                {
                    double rating = hit["vote_average"]?.GetValue<double>() ?? 0;
                    int votes = hit["vote_count"]?.GetValue<int>() ?? 0;
                    string lang = hit["original_language"]?.GetValue<string>() ?? "";
                    return new JsonObject
                    {
                        ["imdbId"] = imdbId,
                        ["rating"] = Math.Round(rating, 1),
                        ["votes"] = votes,
                        ["languages"] = string.IsNullOrEmpty(lang) ? new JsonArray() : new JsonArray(lang),
                        ["enrichedV2"] = true,
                        ["enrichedSource"] = "tmdb_fallback",
                        ["enrichedUtc"] = DateTime.UtcNow.ToString("o")
                    };
                }
            }
            catch { }
        }

        // Zero-Key Wikidata SPARQL fallback by IMDb ID (wdt:P345)
        try
        {
            string sparql = $"SELECT ?genreLabel ?countryLabel WHERE {{ ?item wdt:P345 \"{imdbId}\" . OPTIONAL {{ ?item wdt:P136 ?genre . }} OPTIONAL {{ ?item wdt:P495 ?country . }} SERVICE wikibase:label {{ bd:serviceParam wikibase:language \"en\". }} }} LIMIT 12";
            using var wdReq = new HttpRequestMessage(HttpMethod.Get, $"https://query.wikidata.org/sparql?format=json&query={Uri.EscapeDataString(sparql)}");
            wdReq.Headers.UserAgent.TryParseAdd($"{AppVersionInfo.HttpUserAgent} (https://zuhal.dev)");
            using var wdResp = await Http.SendAsync(wdReq, ct);
            if (wdResp.IsSuccessStatusCode)
            {
                var bindings = JsonNode.Parse(await wdResp.Content.ReadAsStringAsync(ct))?["results"]?["bindings"]?.AsArray();
                if (bindings != null && bindings.Count > 0)
                {
                    var genres = bindings.Select(b => b?["genreLabel"]?["value"]?.GetValue<string>() ?? "").Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var countries = bindings.Select(b => b?["countryLabel"]?["value"]?.GetValue<string>() ?? "").Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    return new JsonObject
                    {
                        ["imdbId"] = imdbId,
                        ["genres"] = new JsonArray(genres.Select(g => (JsonNode)g).ToArray()),
                        ["countries"] = new JsonArray(countries.Select(c => (JsonNode)c).ToArray()),
                        ["enrichedV2"] = true,
                        ["enrichedSource"] = "wikidata_fallback",
                        ["enrichedUtc"] = DateTime.UtcNow.ToString("o")
                    };
                }
            }
        }
        catch { }

        return null;
    }

    private static JsonArray SplitLinesToJsonArray(string? raw)
    {
        var arr = new JsonArray();
        if (string.IsNullOrWhiteSpace(raw)) return arr;
        foreach (var part in raw.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string t = part.Trim();
            if (!string.IsNullOrWhiteSpace(t)) arr.Add(t);
        }
        return arr;
    }

    private static string StripHtml(string html) =>
        MultiWhitespaceRx().Replace(System.Net.WebUtility.HtmlDecode(HtmlTagRx().Replace(html ?? "", " ")), " ").Trim();

    private static async Task SafeDelayAsync(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); } catch (TaskCanceledException) { }
    }

    [GeneratedRegex(@"[^a-z0-9]")]
    private static partial Regex NonLowerAlnumRx();

    [GeneratedRegex(@"^tt\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex ImdbIdRx();

    [GeneratedRegex(@"(?i)^(Game\s+Migrated\b|Deprecated\b|Retired\b|Unassigned\b|App\s*\d+$|Unknown\s+App\b|Test\s+App\b)|Migrated\s+to\s+Another\s+Steam\s+Page|Removed\s+from\s+Steam")]
    private static partial Regex PlaceholderStoreTitleRx();

    [GeneratedRegex(@"(?i)\b(?:Storage|Hard\s*Drive|Hard\s*Disk(?:\s*Space)?|Disk\s*Space|Available\s*Space|Free\s*Space|Speicherplatz|minHD|recHD)\s*[:=]\s*(?:at\s+least\s+|approx\.?\s*|minimum\s+)?(\d+(?:[.,]\d+)?)\s*(?:SSD\s*|HDD\s*|NVMe\s*)?(TB|GB|MB)\b")]
    private static partial Regex LabeledStorageReqRx();

    [GeneratedRegex(@"(?i)\b(\d+(?:[.,]\d+)?)\s*(?:SSD\s*|HDD\s*|NVMe\s*)?(TB|GB|MB)s?\s+(?:of\s+)?(?:available|free)?\s*(?:hard\s*disk|hard\s*drive|disk|storage)\s*space\b|\b(\d+(?:[.,]\d+)?)\s*(?:SSD\s*|HDD\s*|NVMe\s*)?(TB|GB|MB)\s+(?:available|free)(?:\s+space)?\b")]
    private static partial Regex UnlabeledStorageReqRx();

    [GeneratedRegex(@"[™®©'’`]")]
    private static partial Regex TitlePunctStripRx();

    [GeneratedRegex(@"[a-z0-9]+")]
    private static partial Regex LowerAlnumWordRx();

    [GeneratedRegex(@"[™®©]")]
    private static partial Regex TrademarkSymbolsRx();

    [GeneratedRegex(@"\s*\((?:19|20)\d\d\)\s*$")]
    private static partial Regex TrailingParenYearRx();

    [GeneratedRegex(@"(?i)\s*[:\-]\s*(?:Reloaded|Stay\s+Human\s*:\s*Reloaded|Definitive|Complete|Enhanced|Ultimate|Deluxe|Digital\s+Deluxe|Game\s+of\s+the\s+Year|GOTY|Director'?s\s+Cut|Scholar\s+of\s+the\s+First\s+Sin|Remastered|Anniversary|Gold|Standard|Collector'?s)(?:\s+Edition)?\s*$")]
    private static partial Regex TrailingEditionSuffixRx();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugSeparatorRx();

    [GeneratedRegex(@"\{\{Infobox\s+game/row/reception\|Metacritic\|[^|}]*\|(\d{2,3})\}\}", RegexOptions.IgnoreCase)]
    private static partial Regex PcgwMetacriticRx();

    [GeneratedRegex(@"\{\{Infobox\s+game/row/reception\|Opencritic\|[^|}]*\|(\d{2,3})\}\}", RegexOptions.IgnoreCase)]
    private static partial Regex PcgwOpencriticRx();

    [GeneratedRegex(@"(?im)^\s*\|\s*(?:recHD|minHD)\s*=\s*([^\r\n|}]+)")]
    private static partial Regex PcgwHdFieldRx();

    [GeneratedRegex(@"\b(19\d\d|20\d\d)\b")]
    private static partial Regex FourDigitYearRx();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRx();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRx();
}
