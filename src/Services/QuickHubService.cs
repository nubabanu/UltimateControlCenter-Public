using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class MusicPlayHistoryEntry
{
    public string Id { get; set; } = "";
    public string Source { get; set; } = "ost"; // ost | local | online
    public string ExperienceKey { get; set; } = "";
    public string TrackId { get; set; } = "";
    public string AlbumId { get; set; } = "";
    public int TrackIndex { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Format { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string QueryOrUrl { get; set; } = "";
    public long PlayedAtTs { get; set; }
    public string PlayedAt { get; set; } = "";
    public int PlayCount { get; set; } = 1;
    public bool Finished { get; set; }
    internal MusicPlayHistoryEntry Snapshot() => (MusicPlayHistoryEntry)MemberwiseClone();
}

public sealed class QuickHubState
{
    public HashSet<string> HiddenKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> DismissedRecKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class QuickHubService
{
    private readonly TasteDiscoveryAndSpaceService _taste;
    private readonly TvSeriesService _tv;
    private readonly MusicAndQobuzService _music;
    private readonly CollectionsAndMusicDlService _dl;

    private readonly Lock _histLock = new();
    private readonly string _musicHistPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "music-play-history.json");
    private readonly string _statePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "quick-hub-state.json");
    private List<MusicPlayHistoryEntry> _musicHist = new();
    private QuickHubState _state = new();
    private const int MaxMusicHistoryEntries = 250;
    private static readonly JsonSerializerOptions CamelOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "from", "that", "this", "edition", "complete", "director", "directors",
        "cut", "extended", "unrated", "remastered", "definitive", "ultimate", "game", "year", "part", "vol",
        "ost", "soundtrack", "original", "score", "music", "series", "season", "bonus", "pack", "collection",
        "enhanced", "goty", "hd", "uhd", "4k", "hdr", "bluray", "brrip", "web", "dl", "x264", "x265", "hevc",
        "time", "call", "life", "world", "dark", "dead", "star", "wars", "love", "back", "home", "city",
        "last", "lost", "zero", "mini", "live", "side", "bside", "remake", "shadow", "night", "light",
        "first", "great", "black", "white", "blood", "heart", "power", "travel", "multiverse", "special"
    };

    public QuickHubService(
        TasteDiscoveryAndSpaceService taste,
        TvSeriesService tv,
        MusicAndQobuzService music,
        CollectionsAndMusicDlService dl)
    {
        _taste = taste;
        _tv = tv;
        _music = music;
        _dl = dl;
        LoadMusicHistory();
    }

    private void LoadMusicHistory()
    {
        lock (_histLock)
        {
            try
            {
                if (File.Exists(_musicHistPath))
                {
                    var list = JsonSerializer.Deserialize<List<MusicPlayHistoryEntry>>(File.ReadAllText(_musicHistPath));
                    if (list != null) _musicHist = list;
                }
            }
            catch
            {
                _musicHist = new();
            }
            try
            {
                if (File.Exists(_statePath))
                {
                    var st = JsonSerializer.Deserialize<QuickHubState>(File.ReadAllText(_statePath));
                    if (st != null)
                        _state = new QuickHubState
                        {
                            HiddenKeys = new HashSet<string>(st.HiddenKeys ?? new(), StringComparer.OrdinalIgnoreCase),
                            DismissedRecKeys = new HashSet<string>(st.DismissedRecKeys ?? new(), StringComparer.OrdinalIgnoreCase)
                        };
                }
            }
            catch
            {
                _state = new();
            }
        }
    }

    private void SaveStateLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllText(
                _statePath,
                JsonSerializer.Serialize(_state, UccJson.Indented),
                new UTF8Encoding(false));
        }
        catch { }
    }

    public object SetItemFinished(JsonElement body)
    {
        string domain = GetElemStr(body, "domain").ToLowerInvariant();
        string id = GetElemStr(body, "id").Trim();
        bool finished = !body.TryGetProperty("finished", out var fEl) || fEl.ValueKind != JsonValueKind.False;
        if (string.IsNullOrWhiteSpace(id))
            return new { ok = false, message = "Missing item id." };

        if (domain == "game")
        {
            _taste.UpdateItemStatusOrRating("game", id, finished ? "finished" : "in_progress", null, finished ? 100 : null, null, null);
            return new { ok = true, domain, id, isFinished = finished, message = finished ? "Marked game as Finished." : "Moved game back to In Progress." };
        }
        if (domain == "film")
        {
            _taste.UpdateItemStatusOrRating("film", id, finished ? "finished" : "in_progress", null, finished ? 100 : null, null, null);
            return new { ok = true, domain, id, isFinished = finished, message = finished ? "Marked movie as Finished (Watched)." : "Moved movie back to In Progress." };
        }
        if (domain == "tv")
        {
            return _tv.SetSeriesWatchStatus(id, finished ? "finished" : "in_progress");
        }
        if (domain == "music")
        {
            lock (_histLock)
            {
                var entry = _musicHist.FirstOrDefault(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (entry == null) return new { ok = false, message = "Track not found in history." };
                entry.Finished = finished;
                SaveMusicHistoryLocked();
                return new { ok = true, domain, id, isFinished = finished, message = finished ? "Marked track as Finished." : "Unmarked track." };
            }
        }
        return new { ok = false, message = $"Unsupported domain: {domain}" };
    }

    public object HideOrRestoreItem(JsonElement body)
    {
        bool restoreAll = body.TryGetProperty("restoreAll", out var raEl) && raEl.ValueKind == JsonValueKind.True;
        lock (_histLock)
        {
            if (restoreAll)
            {
                int prev = _state.HiddenKeys.Count + _state.DismissedRecKeys.Count;
                _state.HiddenKeys.Clear();
                _state.DismissedRecKeys.Clear();
                SaveStateLocked();
                return new { ok = true, hiddenCount = 0, dismissedRecCount = 0, message = prev > 0 ? $"Restored {prev} hidden item(s)." : "No hidden items to restore." };
            }

            // Batch clear mode (used by "Clear All Finished")
            if (body.TryGetProperty("items", out var arrEl) && arrEl.ValueKind == JsonValueKind.Array)
            {
                int cleared = 0;
                bool touchedMusic = false;
                bool touchedState = false;
                foreach (var el in arrEl.EnumerateArray())
                {
                    string d = GetElemStr(el, "domain").ToLowerInvariant();
                    string itemId = GetElemStr(el, "id").Trim();
                    if (string.IsNullOrWhiteSpace(itemId)) continue;
                    if (d == "music")
                    {
                        int rem = _musicHist.RemoveAll(e => e.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrEmpty(e.TrackId) && e.TrackId.Equals(itemId, StringComparison.OrdinalIgnoreCase)));
                        if (rem > 0) { cleared += rem; touchedMusic = true; }
                    }
                    else
                    {
                        if (_state.HiddenKeys.Add($"{d}:{itemId}")) { cleared++; touchedState = true; }
                    }
                }
                if (touchedMusic) SaveMusicHistoryLocked();
                if (touchedState) SaveStateLocked();
                return new { ok = true, cleared, hiddenCount = _state.HiddenKeys.Count, dismissedRecCount = _state.DismissedRecKeys.Count, message = cleared > 0 ? $"Cleared {cleared} finished item(s) from Quick & Continue (files untouched)." : "No finished items to clear." };
            }

            string domain = GetElemStr(body, "domain").ToLowerInvariant();
            string id = GetElemStr(body, "id").Trim();
            bool hide = !body.TryGetProperty("hide", out var hEl) || hEl.ValueKind != JsonValueKind.False;
            if (string.IsNullOrWhiteSpace(id))
                return new { ok = false, message = "Missing item id." };

            if (domain == "music" && hide)
            {
                int removed = _musicHist.RemoveAll(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrEmpty(e.TrackId) && e.TrackId.Equals(id, StringComparison.OrdinalIgnoreCase)));
                SaveMusicHistoryLocked();
                return new { ok = removed > 0, hiddenCount = _state.HiddenKeys.Count, dismissedRecCount = _state.DismissedRecKeys.Count, message = removed > 0 ? "Removed from listening history (audio file untouched)." : "Track not found in history." };
            }

            string key = $"{domain}:{id}";
            if (hide) _state.HiddenKeys.Add(key);
            else _state.HiddenKeys.Remove(key);
            SaveStateLocked();
            return new { ok = true, hiddenCount = _state.HiddenKeys.Count, dismissedRecCount = _state.DismissedRecKeys.Count, message = hide ? "Cleared from Quick & Continue (files untouched)." : "Restored item to Quick & Continue." };
        }
    }

    public object DismissOrRestoreRec(JsonElement body)
    {
        bool restoreAll = body.TryGetProperty("restoreAll", out var raEl) && raEl.ValueKind == JsonValueKind.True;
        if (restoreAll)
        {
            lock (_histLock)
            {
                int prev = _state.DismissedRecKeys.Count;
                _state.DismissedRecKeys.Clear();
                SaveStateLocked();
                return new { ok = true, dismissedRecCount = 0, message = prev > 0 ? $"Restored {prev} skipped recommendation(s)." : "No skipped recommendations." };
            }
        }

        string domain = GetElemStr(body, "domain").ToLowerInvariant();
        string id = GetElemStr(body, "id").Trim();
        string title = GetElemStr(body, "title").Trim();
        bool restoreSingle = body.TryGetProperty("restore", out var rEl) && rEl.ValueKind == JsonValueKind.True;
        if (string.IsNullOrWhiteSpace(id))
            return new { ok = false, message = "Missing item id." };

        if (restoreSingle)
        {
            string key = $"{domain}:{id}";
            lock (_histLock)
            {
                _state.DismissedRecKeys.Remove(key);
                SaveStateLocked();
            }
            if (domain is "game" or "film")
            {
                try { _taste.UpdateItemStatusOrRating(domain, id, null, "", null, null, null); } catch { }
            }
            return new
            {
                ok = true,
                dismissedRecCount = _state.DismissedRecKeys.Count,
                message = $"Restored '{(string.IsNullOrWhiteSpace(title) ? id : title)}' back into recommendations!"
            };
        }

        var genres = new List<string>();
        if (body.TryGetProperty("genres", out var gEl) && gEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in gEl.EnumerateArray())
            {
                var gs = x.GetString();
                if (!string.IsNullOrWhiteSpace(gs)) genres.Add(gs.Trim());
            }
        }

        lock (_histLock)
        {
            _state.DismissedRecKeys.Add($"{domain}:{id}");
            SaveStateLocked();
        }

        bool learned = false;
        if (domain is "game" or "film")
        {
            _taste.UpdateItemStatusOrRating(domain, id, null, "dislike", null, null, genres.Count > 0 ? genres : null);
            learned = true;
        }

        string label = string.IsNullOrWhiteSpace(title) ? "pick" : $"'{title}'";
        return new
        {
            ok = true,
            dismissedRecCount = _state.DismissedRecKeys.Count,
            message = learned
                ? $"Skipped {label} & tuned taste weights against similar picks."
                : $"Skipped {label} from recommendations."
        };
    }

    private void SaveMusicHistoryLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_musicHistPath)!);
            File.WriteAllText(
                _musicHistPath,
                JsonSerializer.Serialize(_musicHist, UccJson.Indented),
                new UTF8Encoding(false));
        }
        catch { }
    }

    internal static MusicPlayHistoryEntry? ResolvePlay(List<MusicPlayHistoryEntry> history, string key, string legacyKey)
    {
        var current = history.FirstOrDefault(e => string.Equals(e.Id, key, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(legacyKey) || key.Equals(legacyKey, StringComparison.OrdinalIgnoreCase)) return current;
        var legacy = history.FirstOrDefault(e => string.Equals(e.Id, legacyKey, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrEmpty(e.ExperienceKey) || e.ExperienceKey.Equals(key, StringComparison.Ordinal)));
        if (legacy == null) return current;
        if (current == null)
        {
            legacy.Id = key;
            legacy.ExperienceKey = key;
            return legacy;
        }
        current.PlayCount += legacy.PlayCount;
        current.Finished |= legacy.Finished;
        history.Remove(legacy);
        return current;
    }

    public object RecordMusicPlay(JsonElement body)
    {
        string source = GetElemStr(body, "source").ToLowerInvariant();
        if (source is not ("ost" or "local" or "online")) source = "ost";
        string title = GetElemStr(body, "title").Trim();
        if (string.IsNullOrWhiteSpace(title))
            return new { ok = false, message = "Track title is required." };

        string artist = GetElemStr(body, "artist").Trim();
        string album = GetElemStr(body, "album").Trim();
        string trackId = GetElemStr(body, "trackId").Trim();
        string albumId = GetElemStr(body, "albumId").Trim();
        int trackIndex = body.TryGetProperty("trackIndex", out var tiEl) && tiEl.TryGetInt32(out var tiVal) ? Math.Max(0, tiVal) : 0;
        string format = GetElemStr(body, "format").Trim();
        string coverUrl = GetElemStr(body, "coverUrl").Trim();
        string queryOrUrl = GetElemStr(body, "queryOrUrl").Trim();

        string experienceKey=GetElemStr(body,"experienceKey").Trim();
        if(source=="online" || experienceKey.Length!=30 || !experienceKey.StartsWith("music-",StringComparison.Ordinal)
            || !experienceKey.Skip(6).All(char.IsAsciiHexDigit))experienceKey="";
        if(coverUrl.StartsWith("/api/",StringComparison.OrdinalIgnoreCase))coverUrl="";
        if(source!="online")queryOrUrl="";

        string legacyKey =
            !string.IsNullOrWhiteSpace(albumId) && source == "ost"
            ? $"ost::{albumId}::{trackIndex}"
            : !string.IsNullOrWhiteSpace(trackId) && source == "local"
                ? $"local::{trackId}"
                : $"{source}::{artist.ToLowerInvariant()}::{title.ToLowerInvariant()}";

        long nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string nowLabel = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

        lock (_histLock)
        {
            string key = experienceKey != "" ? experienceKey : legacyKey;
            var existing = ResolvePlay(_musicHist, key, source == "ost" && albumId != "" || source == "local" && trackId != "" ? legacyKey : "");
            if (existing != null)
            {
                existing.ExperienceKey=experienceKey;
                existing.Title=title;
                existing.Source=source;
                existing.TrackId=trackId;
                existing.AlbumId=albumId;
                existing.TrackIndex=trackIndex;
                existing.PlayCount++;
                existing.PlayedAtTs = nowTs;
                existing.PlayedAt = nowLabel;
                if (!string.IsNullOrWhiteSpace(artist)) existing.Artist = artist;
                if (!string.IsNullOrWhiteSpace(album)) existing.Album = album;
                if (!string.IsNullOrWhiteSpace(format)) existing.Format = format;
                if (!string.IsNullOrWhiteSpace(coverUrl)) existing.CoverUrl = coverUrl;
                if (!string.IsNullOrWhiteSpace(queryOrUrl)) existing.QueryOrUrl = queryOrUrl;
            }
            else
            {
                _musicHist.Add(new MusicPlayHistoryEntry
                {
                    Id = key,
                    Source = source,
                    ExperienceKey=experienceKey,
                    TrackId = trackId,
                    AlbumId = albumId,
                    TrackIndex = trackIndex,
                    Title = title,
                    Artist = artist,
                    Album = album,
                    Format = format,
                    CoverUrl = coverUrl,
                    QueryOrUrl = queryOrUrl,
                    PlayedAtTs = nowTs,
                    PlayedAt = nowLabel,
                    PlayCount = 1
                });
            }

            _musicHist = _musicHist
                .OrderByDescending(x => x.PlayedAtTs)
                .Take(MaxMusicHistoryEntries)
                .ToList();
            SaveMusicHistoryLocked();
            return new { ok = true, count = _musicHist.Count };
        }
    }

    public object GetQuickHubSnapshot()
    {
        var nowLocal = DateTime.Now;
        var monthStartLocal = new DateTimeOffset(nowLocal.Year, nowLocal.Month, 1, 0, 0, 0, TimeZoneInfo.Local.GetUtcOffset(nowLocal));
        long monthStartTs = monthStartLocal.ToUnixTimeSeconds();
        long historyStartTs = monthStartLocal.AddMonths(-11).ToUnixTimeSeconds();
        long last30StartTs = DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeSeconds();
        long freshCutoffTs = DateTimeOffset.UtcNow.AddDays(-14).ToUnixTimeSeconds();
        string currentMonthKey = nowLocal.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        string monthLabel = nowLocal.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        HashSet<string> hiddenCopy;
        HashSet<string> dismissedCopy;
        lock (_histLock)
        {
            hiddenCopy = new HashSet<string>(_state.HiddenKeys, StringComparer.OrdinalIgnoreCase);
            dismissedCopy = new HashSet<string>(_state.DismissedRecKeys, StringComparer.OrdinalIgnoreCase);
        }

        var weights = _taste.GetWeights();
        var genreAffinity = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var recentTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var artistAffinity = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var recentGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recentFilmIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recentTvIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recentMusicKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in weights.LearnedGenreBoosts)
        {
            if (kv.Value != 0) AddAffinity(genreAffinity, kv.Key, kv.Value * 0.6);
        }

        int lovedCount = 0;
        double recentHrsSum = 0;
        int recentHrsCnt = 0;

        // ── 1. GAMES ──
        var allGames = _taste.GetEnrichedGames(false);
        var gameContinue = new List<object>();
        var gameRecCandidates = new List<(JsonObject Obj, double Score, string Tag, string Why, string Id, string Title, bool IsCoop, bool IsFresh)>();
        var monthGameTitles = new List<string>();

        foreach (var g in allGames)
        {
            string id = GetStr(g, "id");
            string name = GetStr(g, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

            long lastTs = GetLong(g, "lastPlayedTs");
            string lastLabel = GetStr(g, "lastPlayed");
            string compStatus = GetStr(g, "completionStatus").ToLowerInvariant();
            string userRating = GetStr(g, "userRating").ToLowerInvariant();
            double hrs = GetDouble(g, "playtimeHours");
            bool isInstalled = GetBool(g, "isInstalled");
            bool isFavorite = GetBool(g, "isFavorite");
            bool isCoop = GetBool(g, "isCoop") || GetBool(g, "isLocalCoop") || GetBool(g, "isSplitScreen");
            int matchPct = GetInt(g, "matchPct");
            int mc = GetInt(g, "metacriticScore");
            var genres = GetStrList(g, "genres");
            var reasons = GetStrList(g, "matchReasons");

            if (userRating == "love")
            {
                lovedCount++;
                foreach (var gn in genres) AddAffinity(genreAffinity, gn, 4.5);
            }
            if (lastTs >= last30StartTs)
            {
                foreach (var gn in genres) AddAffinity(genreAffinity, gn, 3.0);
                AddTokens(recentTokens, name);
                recentGameIds.Add(id);
                if (hrs > 0) { recentHrsSum += hrs; recentHrsCnt++; }
            }
            else if (compStatus == "in_progress" || isFavorite)
            {
                foreach (var gn in genres) AddAffinity(genreAffinity, gn, 1.8);
            }
            if (lastTs >= monthStartTs) monthGameTitles.Add(name);

            bool inMonth = lastTs >= monthStartTs;
            bool inHistory = lastTs >= historyStartTs;
            bool inLast30 = lastTs >= last30StartTs;
            bool isFinished = compStatus is "finished" or "mastered";
            bool inProgress = compStatus == "in_progress" || (inMonth && !isFinished && compStatus != "shelved");
            string installDir = GetStr(g, "dir");
            if (string.IsNullOrWhiteSpace(installDir)) installDir = GetStr(g, "installDir");
            bool steamVerified=g["verifiedSteamInstall"]?.GetValue<bool>()==true;
            string steamAppId = steamVerified ? GetStr(g, "steamAppId") : "";
            bool steamNeedsReview=!steamVerified && GetStr(g,"source").Equals("Steam",StringComparison.OrdinalIgnoreCase);
            string yearMonth = lastTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(lastTs).LocalDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture) : "";

            if ((inMonth || inHistory || inLast30 || inProgress || compStatus == "in_progress") && !hiddenCopy.Contains($"game:{id}"))
            {
                string hrsTxt = hrs.ToString("0.#", CultureInfo.InvariantCulture);
                string resumeLbl = isFinished
                    ? (hrs > 0 ? $"Finished · {hrsTxt}h" : "Finished")
                    : hrs > 0
                        ? (compStatus == "in_progress" ? $"In Progress · {hrsTxt}h" : $"{hrsTxt}h played")
                        : (compStatus == "in_progress" ? "In Progress" : "Recently Played");

                gameContinue.Add(new
                {
                    domain = "game",
                    id,
                    title = name,
                    subtitle = GetStr(g, "source") is { Length: > 0 } src ? src : "Game",
                    playniteId = GetStr(g, "playniteId"),
                    steamAppId,
                    storeGameId = GetStr(g, "storeGameId"),
                    source = GetStr(g, "source"),
                    installDir,
                    filePath = "",
                    sizeGb = 0.0,
                    genres,
                    lastTs,
                    yearMonth,
                    lastLabel = !string.IsNullOrWhiteSpace(lastLabel)
                        ? lastLabel
                        : (lastTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(lastTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "In Progress"),
                    resumeLabel = resumeLbl,
                    status = string.IsNullOrWhiteSpace(compStatus) ? (inProgress ? "in_progress" : "played") : compStatus,
                    playtimeHours = Math.Round(hrs, 1),
                    matchPct,
                    matchReasons = reasons,
                    metacriticScore = mc,
                    isInstalled,
                    isFavorite,
                    isCoop,
                    isFinished,
                    canDeleteFile = isInstalled && !steamNeedsReview && (!string.IsNullOrWhiteSpace(steamAppId) || !string.IsNullOrWhiteSpace(installDir)),
                    inThisMonth = inMonth,
                    inLast30,
                    isInProgress = inProgress,
                    hasResume = true
                });
            }

            if (userRating == "dislike" || dismissedCopy.Contains($"game:{id}") || compStatus is "finished" or "mastered" or "shelved") continue;
            bool isFresh = lastTs < freshCutoffTs;
            double affBonus = ComputeGenreBonus(genres, genreAffinity, out var topHit);
            double score = matchPct
                + Math.Min(16, affBonus)
                + (isInstalled ? 14 : -18)
                + (isFavorite ? 6 : 0)
                + (isFresh ? 6 : -10)
                + (mc >= 85 ? 5 : (mc >= 75 ? 2 : 0));
            if (inMonth && compStatus == "in_progress") score -= 24; // Already prominent in Continue

            string tag = mc >= 88 ? "Critic Gem"
                : (isFresh && hrs < 1.0 ? "Fresh Pick"
                : (!string.IsNullOrEmpty(topHit) ? "Past-Data Match"
                : (isCoop ? "Co-Op Pick" : "Top Match")));
            string why = BuildGameWhy(reasons, topHit, hrs, mc, isInstalled, isCoop);
            gameRecCandidates.Add((g, score, tag, why, id, name, isCoop, isFresh));
        }

        // ── 2. MOVIES (FILMS) ──
        var filmsNode = JsonSerializer.SerializeToNode(_taste.GetEnrichedFilms(false, false), CamelOpts) as JsonArray ?? new JsonArray();
        var filmContinue = new List<object>();
        var seenFilmContinueNorm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filmRecCandidates = new List<(JsonObject Obj, double Score, string Tag, string Why, string Id, string Title)>();

        foreach (var node in filmsNode)
        {
            if (node is not JsonObject f) continue;
            string id = GetStr(f, "id");
            string title = GetStr(f, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

            long lastTs = GetLong(f, "lastWatchedTs");
            string lastLabel = GetStr(f, "lastWatched");
            string watchStatus = GetStr(f, "watchStatus").ToLowerInvariant();
            string userRating = GetStr(f, "userRating").ToLowerInvariant();
            string resumeAt = GetStr(f, "resumeAt");
            bool resumeFromHistory = GetBool(f, "resumeFromHistory");
            bool isWatchlist = GetBool(f, "isWatchlist");
            bool isWatched = GetBool(f, "isWatched");
            bool is4K = GetBool(f, "is4K");
            bool isHdr = GetBool(f, "isHdrOrDoVi");
            double imdb = GetDouble(f, "imdbRating");
            int mc = GetInt(f, "metacriticScore");
            int runtimeMin = GetInt(f, "runtimeMin");
            int matchPct = GetInt(f, "matchPct");
            double coupleScore = GetDouble(f, "coupleScore");
            var genres = GetStrList(f, "genres");
            var reasons = GetStrList(f, "matchReasons");

            if (userRating == "love" || coupleScore >= 8)
            {
                lovedCount++;
                foreach (var gn in genres) AddAffinity(genreAffinity, gn, 4.0);
            }
            if (lastTs >= last30StartTs || watchStatus == "in_progress")
            {
                foreach (var gn in genres) AddAffinity(genreAffinity, gn, 2.8);
                AddTokens(recentTokens, title);
                recentFilmIds.Add(id);
            }

            bool inMonth = lastTs >= monthStartTs;
            bool inHistory = lastTs >= historyStartTs;
            bool inLast30 = lastTs >= last30StartTs;
            bool hasResume = !string.IsNullOrWhiteSpace(resumeAt);
            bool isFinished = isWatched || watchStatus == "finished";
            bool inProgress = watchStatus == "in_progress" || (hasResume && !isFinished);
            string filePath = GetStr(f, "filePath");
            double sizeGb = GetDouble(f, "sizeGb");
            string yearMonth = lastTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(lastTs).LocalDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture) : "";

            string normFilmKey = Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]+", "") + "|" + GetStr(f, "year");
            if ((inMonth || inHistory || inLast30 || inProgress) && !hiddenCopy.Contains($"film:{id}") && seenFilmContinueNorm.Add(normFilmKey))
            {
                string resumeLbl = isFinished
                    ? "Finished"
                    : hasResume
                        ? $"Resume {resumeAt}"
                        : (inProgress ? "In Progress" : "Recently Opened");

                filmContinue.Add(new
                {
                    domain = "film",
                    id,
                    title,
                    year = GetStr(f, "year"),
                    subtitle = BuildFilmSubtitle(GetStr(f, "year"), is4K, isHdr, runtimeMin),
                    filePath,
                    installDir = "",
                    sizeGb = Math.Round(sizeGb, 2),
                    genres,
                    lastTs,
                    yearMonth,
                    lastLabel = !string.IsNullOrWhiteSpace(lastLabel)
                        ? lastLabel
                        : (lastTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(lastTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "In Progress"),
                    resumeAt,
                    resumeFromHistory,
                    resumeLabel = resumeLbl,
                    status = string.IsNullOrWhiteSpace(watchStatus) ? (isFinished ? "finished" : "unstarted") : watchStatus,
                    is4K,
                    isHdrOrDoVi = isHdr,
                    imdbRating = imdb,
                    metacriticScore = mc,
                    runtimeMin,
                    coupleScore,
                    matchPct,
                    matchReasons = reasons,
                    driveBadge = GetStr(f, "driveBadge"),
                    editionLabel = GetStr(f, "editionLabel"),
                    isFinished,
                    canDeleteFile = !string.IsNullOrWhiteSpace(filePath),
                    inThisMonth = inMonth,
                    inLast30,
                    isInProgress = inProgress,
                    hasResume
                });
            }

            if (isWatched || watchStatus == "finished" || userRating == "dislike" || dismissedCopy.Contains($"film:{id}")) continue;
            double coupleMatch = GetDouble(f, "coupleMatchPct");
            double effFilmMatch = coupleMatch > 0 ? coupleMatch : matchPct;
            double affBonus = ComputeGenreBonus(genres, genreAffinity, out var topHit);
            double score = effFilmMatch
                + Math.Min(14, affBonus)
                + (isWatchlist ? 10 : 0)
                + (is4K && isHdr ? 5 : (is4K ? 2 : 0))
                + (imdb >= 8.0 ? 5 : 0)
                + (inProgress ? -20 : 0);

            string tag = isWatchlist ? "Watchlist"
                : (is4K && isHdr ? "4K HDR Gem"
                : (!string.IsNullOrEmpty(topHit) ? "Past-Data Match" : "Top Match"));
            string why = BuildFilmWhy(reasons, topHit, imdb, mc, is4K, isHdr, isWatchlist);
            filmRecCandidates.Add((f, score, tag, why, id, title));
        }

        // ── 3. TV SERIES ──
        var tvNode = JsonSerializer.SerializeToNode(_tv.GetSeriesLibrary(false), CamelOpts);
        var tvArr = tvNode?["series"] as JsonArray ?? new JsonArray();
        var tvContinue = new List<object>();
        var tvRecCandidates = new List<(JsonObject Obj, double Score, string Tag, string Why, string Id, string Title)>();

        foreach (var node in tvArr)
        {
            if (node is not JsonObject s) continue;
            string id = GetStr(s, "id");
            string title = GetStr(s, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

            long lastTs = GetLong(s, "lastWatchedTs");
            string lastLabel = GetStr(s, "lastWatched");
            string watchStatus = GetStr(s, "watchStatus").ToLowerInvariant();
            string resumeEp = GetStr(s, "resumeEpisode");
            string resumeAt = GetStr(s, "resumeAt");
            string nextLocalEp = GetStr(s, "nextLocalEpisode");
            int localEpCount = GetInt(s, "localEpisodeCount");
            int watchedCount = GetInt(s, "watchedCount");
            int totalEps = GetInt(s, "totalEpisodes");
            double rating = GetDouble(s, "rating");
            double coupleScore = GetDouble(s, "coupleScore");
            var genres = GetStrList(s, "genres");

            if (coupleScore >= 8) lovedCount++;
            if (lastTs >= last30StartTs || watchStatus == "in_progress" || watchedCount > 0)
            {
                foreach (var gn in genres) AddAffinity(genreAffinity, gn, 2.5);
                AddTokens(recentTokens, title);
                recentTvIds.Add(id);
            }

            bool inMonth = lastTs >= monthStartTs;
            bool inHistory = lastTs >= historyStartTs;
            bool inLast30 = lastTs >= last30StartTs;
            bool isFinished = watchStatus == "finished";
            bool inProgress = watchStatus == "in_progress" || (!string.IsNullOrEmpty(resumeEp) && !string.IsNullOrEmpty(resumeAt)) || (watchedCount > 0 && !isFinished);
            bool hasResume = !string.IsNullOrEmpty(resumeEp) || !string.IsNullOrEmpty(nextLocalEp);
            string yearMonth = lastTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(lastTs).LocalDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture) : "";

            if ((inMonth || inHistory || inLast30 || inProgress) && !hiddenCopy.Contains($"tv:{id}"))
            {
                string resumeLbl = isFinished
                    ? "Finished"
                    : !string.IsNullOrEmpty(resumeEp) && !string.IsNullOrEmpty(resumeAt)
                        ? $"Resume {resumeEp} · {resumeAt}"
                        : (!string.IsNullOrEmpty(nextLocalEp) ? $"Next {nextLocalEp}" : (watchedCount > 0 ? $"{watchedCount}/{(totalEps > 0 ? totalEps.ToString() : "?")} eps" : "Tracked"));

                tvContinue.Add(new
                {
                    domain = "tv",
                    id,
                    title,
                    year = GetStr(s, "year"),
                    posterUrl = GetStr(s, "posterUrl"),
                    subtitle = $"{(totalEps > 0 ? totalEps + " eps" : localEpCount + " local")}{(rating > 0 ? $" · ★ {rating.ToString("0.#", CultureInfo.InvariantCulture)}" : "")}",
                    genres,
                    lastTs,
                    yearMonth,
                    lastLabel = !string.IsNullOrWhiteSpace(lastLabel) ? lastLabel : (inProgress ? "In Progress" : ""),
                    resumeEpisode = resumeEp,
                    resumeAt,
                    nextLocalEpisode = nextLocalEp,
                    localEpisodeCount = localEpCount,
                    watchedCount,
                    totalEpisodes = totalEps,
                    resumeLabel = resumeLbl,
                    status = string.IsNullOrWhiteSpace(watchStatus) ? "unstarted" : watchStatus,
                    rating,
                    coupleScore,
                    matchPct = GetInt(s, "matchPct"),
                    tvMazeId = GetInt(s, "tvMazeId"),
                    filePath = "",
                    installDir = "",
                    sizeGb = 0.0,
                    isFinished,
                    canDeleteFile = true, // Deletes from TV tracker safely
                    inThisMonth = inMonth,
                    inLast30,
                    isInProgress = inProgress,
                    hasResume
                });
            }

            if (watchStatus == "finished" || dismissedCopy.Contains($"tv:{id}")) continue;
            double tvMatch = GetDouble(s, "coupleMatchPct");
            double baseTvScore = tvMatch > 0 ? tvMatch : (rating * 10);
            double affBonus = ComputeGenreBonus(genres, genreAffinity, out var topHit);
            double score = baseTvScore
                + Math.Min(12, affBonus)
                + (localEpCount > 0 ? 15 : 0)
                + (!string.IsNullOrEmpty(nextLocalEp) ? 6 : 0)
                + (inProgress ? -8 : 0);
            string tag = localEpCount > 0 ? (inProgress ? "Next Episode" : "Ready Locally") : "Tracked Show";
            string why = localEpCount > 0
                ? $"{localEpCount} local episode(s) ready{(rating > 0 ? $" · ★ {rating.ToString("0.#", CultureInfo.InvariantCulture)}" : "")}{(!string.IsNullOrEmpty(topHit) ? $" · {topHit}" : "")}"
                : $"Tracked in TV library{(rating > 0 ? $" · ★ {rating.ToString("0.#", CultureInfo.InvariantCulture)}" : "")}";
            tvRecCandidates.Add((s, score, tag, why, id, title));
        }

        // ── 4. MUSIC HISTORY ──
        List<MusicPlayHistoryEntry> histCopy;
        lock (_histLock)
        {
            histCopy = _musicHist.Select(e => e.Snapshot()).ToList();
        }
        var musicContinue = new List<object>();
        foreach (var h in histCopy)
        {
            bool inMonth = h.PlayedAtTs >= monthStartTs;
            bool inLast30 = h.PlayedAtTs >= last30StartTs;
            if (inLast30 && !string.IsNullOrWhiteSpace(h.Artist))
                AddAffinity(artistAffinity, h.Artist, Math.Min(18, h.PlayCount * 4.0));
            if (inLast30)
            {
                recentMusicKeys.Add(h.Id);
                if (!string.IsNullOrWhiteSpace(h.AlbumId)) recentMusicKeys.Add(h.AlbumId);
                AddTokens(recentTokens, $"{h.Album} {h.Artist}");
            }
            if (!inMonth && !inLast30 && h.PlayedAtTs < historyStartTs) continue;
            string yearMonth = h.PlayedAtTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(h.PlayedAtTs).LocalDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture) : "";

            musicContinue.Add(new
            {
                domain = "music",
                id = h.Id,
                source = h.Source,
                experienceKey=h.ExperienceKey,
                trackId = h.TrackId,
                albumId = h.AlbumId,
                trackIndex = h.TrackIndex,
                title = h.Title,
                artist = h.Artist,
                album = h.Album,
                subtitle = string.Join(" · ", new[] { h.Artist, h.Album }.Where(x => !string.IsNullOrWhiteSpace(x))),
                format = h.Format,
                coverUrl = h.CoverUrl,
                queryOrUrl = h.QueryOrUrl,
                lastTs = h.PlayedAtTs,
                yearMonth,
                lastLabel = h.PlayedAt,
                resumeLabel = h.Finished ? "Finished" : (h.PlayCount > 1 ? $"Played {h.PlayCount}×" : "Recently Played"),
                playCount = h.PlayCount,
                status = h.Finished ? "finished" : "played",
                isFinished = h.Finished,
                filePath = "",
                installDir = "",
                sizeGb = 0.0,
                canDeleteFile = h.Source == "local" && h.TrackId!=h.ExperienceKey && !string.IsNullOrWhiteSpace(h.TrackId),
                inThisMonth = inMonth,
                inLast30,
                isInProgress = !h.Finished,
                hasResume = true
            });
        }

        // ── 5. MUSIC RECOMMENDATIONS (LOCAL + OST ALBUMS, ZERO DEEP HDD SCAN) ──
        var musicRecPool = BuildMusicRecommendations(weights, recentTokens, artistAffinity, recentMusicKeys, monthGameTitles, dismissedCopy, 18);

        // ── 6. BUILD CURATED RECOMMENDATION POOLS (for instant Shuffle + Skip) ──
        var playRecPool = PickDiverseGames(gameRecCandidates, 18);
        var filmRecPool = new List<object>();
        var seenFilmKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fc in filmRecCandidates.OrderByDescending(x => x.Score))
        {
            if (filmRecPool.Count >= 12) break;
            string dedupeKey = GetStr(fc.Obj, "baseFilmKey");
            if (string.IsNullOrWhiteSpace(dedupeKey)) dedupeKey = Regex.Replace(fc.Title.ToLowerInvariant(), @"[^a-z0-9]+", "");
            if (!seenFilmKeys.Add(dedupeKey)) continue;
            filmRecPool.Add(new
            {
                domain = "film",
                id = fc.Id,
                title = fc.Title,
                year = GetStr(fc.Obj, "year"),
                genres = GetStrList(fc.Obj, "genres"),
                subtitle = BuildFilmSubtitle(GetStr(fc.Obj, "year"), GetBool(fc.Obj, "is4K"), GetBool(fc.Obj, "isHdrOrDoVi"), GetInt(fc.Obj, "runtimeMin")),
                tag = fc.Tag,
                why = fc.Why,
                matchPct = GetInt(fc.Obj, "matchPct"),
                imdbRating = GetDouble(fc.Obj, "imdbRating"),
                metacriticScore = GetInt(fc.Obj, "metacriticScore"),
                is4K = GetBool(fc.Obj, "is4K"),
                isHdrOrDoVi = GetBool(fc.Obj, "isHdrOrDoVi")
            });
        }
        var tvRecPool = new List<object>();
        foreach (var tc in tvRecCandidates.OrderByDescending(x => x.Score).Take(6))
        {
            tvRecPool.Add(new
            {
                domain = "tv",
                id = tc.Id,
                title = tc.Title,
                year = GetStr(tc.Obj, "year"),
                posterUrl = GetStr(tc.Obj, "posterUrl"),
                nextLocalEpisode = GetStr(tc.Obj, "nextLocalEpisode"),
                localEpisodeCount = GetInt(tc.Obj, "localEpisodeCount"),
                genres = GetStrList(tc.Obj, "genres"),
                subtitle = GetStr(tc.Obj, "nextLocalEpisode") is { Length: > 0 } ep ? $"Up next: {ep}" : "TV Series",
                tag = tc.Tag,
                why = tc.Why,
                rating = GetDouble(tc.Obj, "rating")
            });
        }
        var watchRecs = filmRecPool.Take(4).Concat(tvRecPool.Take(2)).ToList();
        var playRecs = playRecPool.Take(6).ToList();
        var musicRecs = musicRecPool.Take(6).ToList();

        // Combine & sort all continue items newest-first (items without ts go after dated items)
        var allContinue = gameContinue
            .Concat(filmContinue)
            .Concat(tvContinue)
            .Concat(musicContinue)
            .OrderByDescending(GetAnonTs)
            .ToList();

        var topGenres = genreAffinity
            .OrderByDescending(kv => kv.Value)
            .Take(6)
            .Select(kv => kv.Key)
            .ToList();

        string avgSession = recentHrsCnt > 0 ? $"{Math.Round(recentHrsSum / recentHrsCnt, 1).ToString("0.#", CultureInfo.InvariantCulture)}h avg game" : "";

        // Build month archive pills (always includes current month even if empty)
        var monthCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [currentMonthKey] = 0 };
        foreach (var it in allContinue)
        {
            var ym = it.GetType().GetProperty("yearMonth")?.GetValue(it) as string ?? "";
            if (!string.IsNullOrEmpty(ym))
                monthCounts[ym] = monthCounts.TryGetValue(ym, out var c) ? c + 1 : 1;
        }
        var availableMonths = monthCounts
            .OrderByDescending(kv => kv.Key)
            .Select(kv => new
            {
                key = kv.Key,
                label = DateTime.TryParseExact(kv.Key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                    ? dt.ToString("MMMM yyyy", CultureInfo.InvariantCulture)
                    : kv.Key,
                count = kv.Value
            })
            .ToList();

        return new
        {
            ok = true,
            generatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            currentMonthKey,
            monthLabel,
            monthStartTs,
            last30StartTs,
            availableMonths,
            hiddenCount = hiddenCopy.Count,
            dismissedRecCount = dismissedCopy.Count,
            hiddenKeys = hiddenCopy.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            dismissedRecKeys = dismissedCopy.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            counts = new
            {
                thisMonth = new
                {
                    games = gameContinue.Count(x => GetAnonBool(x, "inThisMonth")),
                    films = filmContinue.Count(x => GetAnonBool(x, "inThisMonth")),
                    tv = tvContinue.Count(x => GetAnonBool(x, "inThisMonth")),
                    music = musicContinue.Count(x => GetAnonBool(x, "inThisMonth")),
                    finished = allContinue.Count(x => GetAnonBool(x, "inThisMonth") && GetAnonBool(x, "isFinished"))
                },
                last30 = new
                {
                    games = gameContinue.Count(x => GetAnonBool(x, "inLast30")),
                    films = filmContinue.Count(x => GetAnonBool(x, "inLast30")),
                    tv = tvContinue.Count(x => GetAnonBool(x, "inLast30")),
                    music = musicContinue.Count(x => GetAnonBool(x, "inLast30")),
                    finished = allContinue.Count(x => GetAnonBool(x, "inLast30") && GetAnonBool(x, "isFinished"))
                },
                inProgress = new
                {
                    games = gameContinue.Count(x => GetAnonBool(x, "isInProgress")),
                    films = filmContinue.Count(x => GetAnonBool(x, "isInProgress")),
                    tv = tvContinue.Count(x => GetAnonBool(x, "isInProgress")),
                    music = musicContinue.Count(x => !GetAnonBool(x, "isFinished")),
                    finished = 0
                }
            },
            dataSignals = new
            {
                recentGameCount = recentGameIds.Count,
                recentFilmCount = recentFilmIds.Count,
                recentTvCount = recentTvIds.Count,
                recentMusicCount = recentMusicKeys.Count,
                lovedCount,
                topGenres,
                avgSessionLabel = avgSession,
                totalGamesCatalog = allGames.Count,
                totalFilmsCatalog = filmsNode.Count
            },
            continueItems = allContinue,
            recommendations = new
            {
                play = playRecs,
                watch = watchRecs,
                listen = musicRecs
            },
            recPools = new
            {
                play = playRecPool,
                watchFilms = filmRecPool,
                watchTv = tvRecPool,
                listen = musicRecPool
            }
        };
    }

    private List<object> BuildMusicRecommendations(
        WhiteBoxTasteWeights weights,
        HashSet<string> recentTokens,
        Dictionary<string, double> artistAffinity,
        HashSet<string> recentMusicKeys,
        List<string> monthGameTitles,
        HashSet<string> dismissedRecs,
        int maxCount)
    {
        var cands = new List<(double Score, string GroupKey, object Payload)>();

        // Local downloaded library albums (if already cached or in SSD LibraryRootDir)
        try
        {
            var localTracks = _dl.GetLocalLibrary(false);
            foreach (var grp in localTracks.GroupBy(t => t.Album, StringComparer.OrdinalIgnoreCase).Take(60))
            {
                var first = grp.First();
                if (dismissedRecs.Contains($"music:{first.Id}")) continue;
                double score = 56;
                string tag = "Offline Album";
                var whyParts = new List<string>();
                if (first.Format.Equals("FLAC", StringComparison.OrdinalIgnoreCase) || first.Format.Equals("WAV", StringComparison.OrdinalIgnoreCase))
                {
                    score += 10;
                    whyParts.Add($"{first.Format} lossless");
                }
                if (!string.IsNullOrWhiteSpace(first.Artist) && artistAffinity.TryGetValue(first.Artist, out var aa))
                {
                    score += Math.Min(18, aa);
                    tag = "Favorite Artist";
                    whyParts.Add($"matches recent listening ({first.Artist})");
                }
                var hitToken = FindTokenMatch($"{grp.Key} {first.Artist}", recentTokens);
                if (!string.IsNullOrEmpty(hitToken))
                {
                    score += 22;
                    tag = "Pairs w/ Recent";
                    whyParts.Add($"matches '{hitToken}'");
                }
                if (recentMusicKeys.Contains(first.Id)) score -= 8;
                whyParts.Add($"{grp.Count()} track(s)");

                string grpKey = $"local::{grp.Key.ToLowerInvariant()}";
                cands.Add((score, grpKey, new
                {
                    domain = "music",
                    source = "local",
                    id = first.Id,
                    trackId = first.Id,
                    albumId = "",
                    title = grp.Key,
                    artist = first.Artist,
                    album = grp.Key,
                    subtitle = string.IsNullOrWhiteSpace(first.Artist) ? $"{grp.Count()} track(s) · {first.Format}" : $"{first.Artist} · {grp.Count()} track(s)",
                    format = first.Format,
                    isLossless = first.Format.Equals("FLAC", StringComparison.OrdinalIgnoreCase) || first.Format.Equals("WAV", StringComparison.OrdinalIgnoreCase),
                    hasCover = !string.IsNullOrEmpty(first.CoverPath),
                    coverTrackId = grp.FirstOrDefault(x => !string.IsNullOrEmpty(x.CoverPath))?.Id ?? "",
                    trackCount = grp.Count(),
                    tag,
                    why = string.Join(" · ", whyParts)
                }));
            }
        }
        catch { }

        // Cached OST albums (from ost-albums-cache.json — zero HDD spin-up when cached)
        try
        {
            var ostAlbums = _music.GetOstAlbums(false);
            foreach (var alb in ostAlbums)
            {
                if (dismissedRecs.Contains($"music:{alb.Id}")) continue;
                double score = 50 + (weights.EpicGameAndFilmSoundtracks - 75) * 0.4;
                string tag = alb.IsLossless ? "Hi-Res OST" : "Game OST";
                var whyParts = new List<string>();

                // Check direct match against games played this month first
                string? monthHit = monthGameTitles.FirstOrDefault(gt =>
                    gt.Length >= 4 && (alb.GameName.Contains(gt, StringComparison.OrdinalIgnoreCase) || alb.AlbumTitle.Contains(gt, StringComparison.OrdinalIgnoreCase)));
                if (!string.IsNullOrEmpty(monthHit))
                {
                    score += 34;
                    tag = "Pairs w/ This Month";
                    whyParts.Add($"soundtrack for {monthHit}");
                }
                else
                {
                    var hitToken = FindTokenMatch($"{alb.GameName} {alb.AlbumTitle}", recentTokens);
                    if (!string.IsNullOrEmpty(hitToken))
                    {
                        score += 20;
                        tag = "Pairs w/ Recent";
                        whyParts.Add($"matches recent '{hitToken}'");
                    }
                }
                if (alb.IsLossless)
                {
                    score += 9;
                    whyParts.Add($"{alb.PrimaryFormat} lossless");
                }
                if (alb.TrackCount >= 10) score += 4;
                if (recentMusicKeys.Contains(alb.Id)) score -= 12;
                whyParts.Add($"{alb.TrackCount} track(s)");

                string displayTitle = Regex.IsMatch(alb.AlbumTitle.Trim(), @"^(?i)(vol\s*\d+|cd\s*\d+|disc\s*\d+|masters\s*digital.*|ost|soundtrack|b-side|bonus\s*ost|ost\s*\([^)]+\))$")
                    ? $"{alb.GameName} — {alb.AlbumTitle}"
                    : alb.AlbumTitle;
                string grpKey = "ost::" + Regex.Replace(alb.GameName.ToLowerInvariant(), @"[^a-z0-9]+", "");
                if (grpKey == "ost::") grpKey = "ost::" + alb.Id;

                cands.Add((score, grpKey, new
                {
                    domain = "music",
                    source = "ost",
                    id = alb.Id,
                    trackId = "",
                    albumId = alb.Id,
                    title = displayTitle,
                    artist = alb.GameName,
                    album = displayTitle,
                    subtitle = $"{alb.GameName} · {alb.TrackCount} track(s)",
                    format = alb.PrimaryFormat,
                    isLossless = alb.IsLossless,
                    hasCover = !string.IsNullOrEmpty(alb.LocalCoverPath),
                    coverTrackId = "",
                    trackCount = alb.TrackCount,
                    tag,
                    why = string.Join(" · ", whyParts)
                }));
            }
        }
        catch { }

        // Deduplicate by GameName/Album so e.g. FLAC + MP3 copies of the same OST never appear twice
        var seenGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var picked = new List<object>();
        foreach (var c in cands.OrderByDescending(x => x.Score))
        {
            if (picked.Count >= maxCount) break;
            if (!seenGroups.Add(c.GroupKey)) continue;
            picked.Add(c.Payload);
        }
        return picked;
    }

    private static List<object> PickDiverseGames(
        List<(JsonObject Obj, double Score, string Tag, string Why, string Id, string Title, bool IsCoop, bool IsFresh)> cands,
        int maxCount)
    {
        var sorted = cands.OrderByDescending(x => x.Score).ToList();
        var picked = new List<(JsonObject Obj, double Score, string Tag, string Why, string Id, string Title, bool IsCoop, bool IsFresh)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd((JsonObject Obj, double Score, string Tag, string Why, string Id, string Title, bool IsCoop, bool IsFresh) item, string? overrideTag = null)
        {
            if (picked.Count >= maxCount || !used.Add(item.Id)) return;
            picked.Add((item.Obj, item.Score, overrideTag ?? item.Tag, item.Why, item.Id, item.Title, item.IsCoop, item.IsFresh));
        }

        // Top 3 overall matches (keep tags diverse, not all "Co-Op Pick")
        foreach (var c in sorted.Take(3)) TryAdd(c);
        // Ensure at least 1 dedicated Co-Op pick if available
        var coop = sorted.FirstOrDefault(x => x.IsCoop && !used.Contains(x.Id));
        if (coop.Id != null) TryAdd(coop, "Co-Op Pick");
        // Ensure at least 1 Fresh unplayed pick
        var fresh = sorted.FirstOrDefault(x => x.IsFresh && !used.Contains(x.Id));
        if (fresh.Id != null) TryAdd(fresh, "Fresh Pick");
        // Fill remaining slots
        foreach (var c in sorted) TryAdd(c);

        return picked.Select(p => (object)new
        {
            domain = "game",
            id = p.Id,
            title = p.Title,
            subtitle = GetStr(p.Obj, "source") is { Length: > 0 } src ? src : "Game",
            playniteId = GetStr(p.Obj, "playniteId"),
            steamAppId = GetStr(p.Obj, "steamAppId"),
            storeGameId = GetStr(p.Obj, "storeGameId"),
            source = GetStr(p.Obj, "source"),
            genres = GetStrList(p.Obj, "genres"),
            matchPct = GetInt(p.Obj, "matchPct"),
            metacriticScore = GetInt(p.Obj, "metacriticScore"),
            playtimeHours = Math.Round(GetDouble(p.Obj, "playtimeHours"), 1),
            isInstalled = GetBool(p.Obj, "isInstalled"),
            isCoop = p.IsCoop,
            tag = p.Tag,
            why = p.Why
        }).ToList();
    }

    private static string BuildGameWhy(List<string> reasons, string topHit, double hrs, int mc, bool isInstalled, bool isCoop)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(topHit)) parts.Add($"Matches recent {topHit}");
        if (isCoop) parts.Add("Co-Op ready");
        if (mc >= 75) parts.Add($"MC {mc}");
        if (hrs > 0.5) parts.Add($"{hrs.ToString("0.#", CultureInfo.InvariantCulture)}h logged");
        else if (isInstalled) parts.Add("Installed & ready");
        if (parts.Count < 2 && reasons.Count > 0) parts.Add(reasons[0]);
        return string.Join(" · ", parts.Take(3));
    }

    private static string BuildFilmWhy(List<string> reasons, string topHit, double imdb, int mc, bool is4K, bool isHdr, bool isWatchlist)
    {
        var parts = new List<string>();
        if (isWatchlist) parts.Add("On your Watchlist");
        if (!string.IsNullOrEmpty(topHit)) parts.Add($"Matches recent {topHit}");
        if (imdb >= 6.8) parts.Add($"IMDb {imdb.ToString("F1", CultureInfo.InvariantCulture)}");
        if (mc >= 75) parts.Add($"MC {mc}");
        if (is4K && isHdr) parts.Add("4K HDR");
        if (parts.Count < 2 && reasons.Count > 0) parts.Add(reasons[0]);
        return string.Join(" · ", parts.Take(3));
    }

    private static string BuildFilmSubtitle(string year, bool is4K, bool isHdr, int runtimeMin)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(year)) parts.Add(year);
        if (is4K) parts.Add(isHdr ? "4K HDR" : "4K");
        if (runtimeMin > 0) parts.Add($"{runtimeMin}m");
        return string.Join(" · ", parts);
    }

    private static void AddAffinity(Dictionary<string, double> map, string raw, double delta)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        foreach (var tok in raw.Split(new[] { ',', '/', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (tok.Length < 2) continue;
            map[tok] = map.TryGetValue(tok, out var cur) ? cur + delta : delta;
        }
    }

    private static double ComputeGenreBonus(List<string> genres, Dictionary<string, double> affinity, out string topHit)
    {
        double sum = 0;
        double best = 0;
        topHit = "";
        foreach (var g in genres)
        {
            if (affinity.TryGetValue(g, out var v) && v > 0)
            {
                sum += v;
                if (v > best) { best = v; topHit = g; }
            }
        }
        return sum;
    }

    private static void AddTokens(HashSet<string> tokens, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        foreach (Match m in Regex.Matches(text.ToLowerInvariant(), @"[a-z0-9]{4,}"))
        {
            string w = m.Value;
            if (!StopWords.Contains(w) && !int.TryParse(w, out _))
                tokens.Add(w);
        }
    }

    private static string FindTokenMatch(string candidateText, HashSet<string> recentTokens)
    {
        if (string.IsNullOrWhiteSpace(candidateText) || recentTokens.Count == 0) return "";
        foreach (Match m in Regex.Matches(candidateText.ToLowerInvariant(), @"[a-z0-9]{4,}"))
        {
            if (recentTokens.Contains(m.Value)) return m.Value;
        }
        return "";
    }

    private static long GetAnonTs(object obj)
    {
        var p = obj.GetType().GetProperty("lastTs");
        return p?.GetValue(obj) is long l ? l : 0;
    }

    private static bool GetAnonBool(object obj, string prop)
    {
        var p = obj.GetType().GetProperty(prop);
        return p?.GetValue(obj) is bool b && b;
    }

    private static string GetElemStr(JsonElement e, string prop)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";

    private static string GetStr(JsonObject o, string prop)
    {
        if (!o.TryGetPropertyValue(prop, out var n) || n == null) return "";
        try { return n is JsonValue jv && jv.TryGetValue<string>(out var s) ? (s ?? "") : n.ToString(); } catch { return ""; }
    }

    private static long GetLong(JsonObject o, string prop)
    {
        if (!o.TryGetPropertyValue(prop, out var n) || n == null) return 0;
        try { return n.GetValue<long>(); } catch { try { return (long)n.GetValue<double>(); } catch { return 0; } }
    }

    private static int GetInt(JsonObject o, string prop)
    {
        if (!o.TryGetPropertyValue(prop, out var n) || n == null) return 0;
        try { return n.GetValue<int>(); } catch { try { return (int)Math.Round(n.GetValue<double>()); } catch { return 0; } }
    }

    private static double GetDouble(JsonObject o, string prop)
    {
        if (!o.TryGetPropertyValue(prop, out var n) || n == null) return 0;
        try { return n.GetValue<double>(); } catch { return 0; }
    }

    private static bool GetBool(JsonObject o, string prop)
    {
        if (!o.TryGetPropertyValue(prop, out var n) || n == null) return false;
        try { return n.GetValue<bool>(); } catch { return false; }
    }

    private static List<string> GetStrList(JsonObject o, string prop)
    {
        var res = new List<string>();
        if (!o.TryGetPropertyValue(prop, out var n) || n is not JsonArray arr) return res;
        foreach (var x in arr)
        {
            var s = x?.ToString();
            if (!string.IsNullOrWhiteSpace(s)) res.Add(s.Trim());
        }
        return res;
    }
}
