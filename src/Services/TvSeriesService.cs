using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class TrackedTvSeries
{
    public string Id { get; set; } = "";
    public int TvMazeId { get; set; }
    public string ImdbId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Year { get; set; } = "";
    public string PosterUrl { get; set; } = "";
    public string Summary { get; set; } = "";
    public double Rating { get; set; }
    public List<string> Genres { get; set; } = new();
    public string ShowStatus { get; set; } = ""; // Running / Ended
    public string LocalFolder { get; set; } = "";
    public string WatchStatus { get; set; } = "unstarted"; // unstarted | in_progress | finished
    public string LastWatchedEp { get; set; } = ""; // e.g. S01E03
    public string ResumeAt { get; set; } = "";
    public long LastWatchedTs { get; set; }
    public string LastWatched { get; set; } = "";
    public HashSet<string> WatchedEpisodes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int WifeScore { get; set; }
    public int HusbandScore { get; set; }
    public double CoupleScore { get; set; }
    public string Notes { get; set; } = "";
    public string PreferredAudioLang { get; set; } = ""; // "" = Global Default
    public string PreferredSubLang { get; set; } = "";   // "" = Global Default, "off" = Off
    public bool AutoFinished { get; set; }
    public int TotalSeasons { get; set; }
    public int TotalEpisodes { get; set; }
}

public sealed record LocalEpisodeDto(string Code, int Season, int Episode, string FilePath, string FileName, double SizeGb);

public sealed class TvSeriesService
{
    private readonly ProcessRunner _runner;
    private readonly CinemaAndSystemService _cinema;
    private MetadataEnrichmentService? _metaEnrich;
    private CoupleTasteEngineV2? _coupleTaste;
    private static readonly HttpClient Http = CreateHttp();

    public void AttachMetadataEnrichment(MetadataEnrichmentService svc) => _metaEnrich = svc;
    public void AttachCoupleTasteV2(CoupleTasteEngineV2 svc) => _coupleTaste = svc;
    private UserCustomizationAndRulesService? _userCustom;
    public void AttachUserCustomization(UserCustomizationAndRulesService svc) => _userCustom = svc;

    public List<TrackedTvSeries> GetRawSeriesSnapshot()
    {
        lock (_lock) { return _tracked.ToList(); }
    }

    private static readonly string TrackerPath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tv-series-tracker.json");
    private static readonly string EpisodesCachePath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tv-episodes-cache.json");
    private static string DefaultSeriesRoot =>
        PcProfileManager.Current.SeriesRoots.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r))
        ?? Path.Combine(PcProfileManager.Current.DownloadsDir, "Series");
    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".m2ts", ".mov", ".webm", ".ts" };

    private readonly Lock _lock = new();
    private List<TrackedTvSeries> _tracked = new();
    private DateTime _lastAutoRootCheckUtc = DateTime.MinValue;
    private long _lastSeriesRootsWriteSig;

    private static readonly Regex LooseEpisodePrefixRx = new(
        @"(?i)^(.+?)[\s._\-]+(?:S(\d{1,2})[\s._\-]*E(\d{1,3})|(\d{1,2})x(\d{2,3}))\b",
        RegexOptions.Compiled);

    private static string NormalizeSeriesKey(string? title) =>
        Regex.Replace((title ?? "").ToLowerInvariant(), @"[^a-z0-9]", "");

    private static long ComputeSeriesRootsWriteSignature()
    {
        long sig = 17;
        var roots = PcProfileManager.Current.SeriesRoots
            .Append(PcProfileManager.Current.DownloadsDir)
            .Where(x => !string.IsNullOrWhiteSpace(x) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(x))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var r in roots)
        {
            try
            {
                if (Directory.Exists(r))
                    sig = unchecked(sig * 31 + Directory.GetLastWriteTimeUtc(r).Ticks);
            }
            catch { }
        }
        return sig;
    }

    private static HttpClient CreateHttp()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 32);
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UltimateControlCenter", AppVersionInfo.Version));
        return c;
    }

    public TvSeriesService(ProcessRunner runner, CinemaAndSystemService cinema)
    {
        _runner = runner;
        _cinema = cinema;
        LoadTracker();
    }

    public List<(string SeriesTitle, string EpisodeCode, string FilePath, double SizeGb)> GetAllLocalEpisodesForCast(int maxCount = 160)
    {
        var results = new List<(string SeriesTitle, string EpisodeCode, string FilePath, double SizeGb)>();
        List<TrackedTvSeries> snap;
        lock (_lock) snap = _tracked.ToList();
        foreach (var s in snap)
        {
            if (string.IsNullOrWhiteSpace(s.LocalFolder) || !Directory.Exists(s.LocalFolder)) continue;
            foreach (var ep in ScanEpisodesForSeries(s))
            {
                results.Add((s.Title, ep.Code, ep.FilePath, ep.SizeGb));
                if (results.Count >= maxCount) return results;
            }
        }
        return results;
    }

    private void LoadTracker()
    {
        lock (_lock)
        {
            _tracked = AtomicJsonStore.ReadJsonOrDefault(TrackerPath, null, () => new List<TrackedTvSeries>());
            if (_tracked.Count > 0)
            {
                _lastSeriesRootsWriteSig = ComputeSeriesRootsWriteSignature();
                _lastAutoRootCheckUtc = DateTime.UtcNow;
            }
        }
    }

    private void SaveTrackerLocked()
    {
        AtomicJsonStore.WriteJson(TrackerPath, _tracked, UccJson.Indented);
    }

    private static readonly Lock EpisodesCacheLock = new();

    private static void SaveOfflineShowEpisodeCache(int tvMazeId, string rawShowJson)
    {
        if (tvMazeId <= 0 || string.IsNullOrWhiteSpace(rawShowJson) || PcProfileManager.PortableIsolatedMode) return;
        _ = Task.Run(() =>
        {
            try
            {
                lock (EpisodesCacheLock)
                {
                    var dict = AtomicJsonStore.ReadJsonOrDefault(EpisodesCachePath, null, () => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                    dict[tvMazeId.ToString()] = rawShowJson;
                    if (dict.Count > 180)
                    {
                        foreach (var oldKey in dict.Keys.Take(dict.Count - 180).ToList())
                            dict.Remove(oldKey);
                    }
                    AtomicJsonStore.WriteJson(EpisodesCachePath, dict);
                }
            }
            catch { }
        });
    }

    private static string? LoadOfflineShowEpisodeCache(int tvMazeId)
    {
        if (tvMazeId <= 0) return null;
        try
        {
            lock (EpisodesCacheLock)
            {
                var dict = AtomicJsonStore.ReadJsonOrDefault(EpisodesCachePath, null, () => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
                return dict.TryGetValue(tvMazeId.ToString(), out var raw) ? raw : null;
            }
        }
        catch { return null; }
    }

    public object GetSeriesLibrary(bool rescanLocal = false)
    {
        bool autoDirChanged = false;
        if (!rescanLocal && PcProfileManager.Current.AutoIngestDownloadsToLibrary && (DateTime.UtcNow - _lastAutoRootCheckUtc).TotalSeconds >= 2.5)
        {
            _lastAutoRootCheckUtc = DateTime.UtcNow;
            long curSig = ComputeSeriesRootsWriteSignature();
            if (curSig != _lastSeriesRootsWriteSig)
            {
                _lastSeriesRootsWriteSig = curSig;
                autoDirChanged = true;
            }
        }

        if (rescanLocal || _tracked.Count == 0 || autoDirChanged)
        {
            ScanAndMergeLocalSeries(rescanLocal);
            _lastSeriesRootsWriteSig = ComputeSeriesRootsWriteSignature();
        }

        var hist = CinemaAndSystemService.ReadMpcHcMediaHistory();
        lock (_lock)
        {
            var enriched = _tracked.Select(s =>
            {
                bool skipSleeping = !rescanLocal && !string.IsNullOrWhiteSpace(s.LocalFolder) && UniversalPlatformResolver.ShouldSkipSleepingStorage(s.LocalFolder);
                var localEps = !skipSleeping && !string.IsNullOrWhiteSpace(s.LocalFolder) && Directory.Exists(s.LocalFolder)
                    ? ScanEpisodesForSeries(s)
                    : new List<LocalEpisodeDto>();

                // Find most recent unwatched episode with player history (mpv watch-later / MPC-HC MediaHistory)
                LocalEpisodeDto? histEp = null;
                CinemaAndSystemService.MpcHistoryEntry? histEntry = null;
                foreach (var le in localEps)
                {
                    if (s.WatchedEpisodes.Contains(le.Code)) continue;
                    var me = CinemaAndSystemService.LookupHistoryEntry(le.FilePath, hist);
                    if (me != null && me.PositionMs >= 10000 && (histEntry == null || me.LastOpenedTs > histEntry.LastOpenedTs))
                    {
                        histEp = le;
                        histEntry = me;
                    }
                }

                // Prefer manual LastWatchedEp + ResumeAt if still unwatched; else newest in-progress episode from player history
                string resumeEp = "";
                string resumeAt = "";
                bool resumeFromHistory = false;
                if (!string.IsNullOrWhiteSpace(s.LastWatchedEp) && !string.IsNullOrWhiteSpace(s.ResumeAt) && !s.WatchedEpisodes.Contains(s.LastWatchedEp) && CinemaAndSystemService.ParseResumeToMs(s.ResumeAt) >= 5000)
                {
                    resumeEp = s.LastWatchedEp;
                    resumeAt = s.ResumeAt;
                }
                else if (histEp != null && histEntry != null)
                {
                    resumeEp = histEp.Code;
                    resumeAt = histEntry.ResumeFormatted;
                    resumeFromHistory = true;
                }
                else
                {
                    resumeAt = s.ResumeAt;
                }

                string nextLocal = !string.IsNullOrEmpty(resumeEp) && localEps.Any(e => e.Code.Equals(resumeEp, StringComparison.OrdinalIgnoreCase))
                    ? resumeEp
                    : (localEps.FirstOrDefault(e => !s.WatchedEpisodes.Contains(e.Code))?.Code ?? "");
                string ws = s.WatchStatus;
                if (ws == "unstarted" && histEntry != null) ws = "in_progress";
                long lastTs = Math.Max(s.LastWatchedTs, histEntry?.LastOpenedTs ?? 0);
                long downloadedTs = 0;
                foreach (var ep in localEps)
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(ep.FilePath) || UniversalPlatformResolver.ShouldSkipSleepingStorage(ep.FilePath)) continue;
                        if (!File.Exists(ep.FilePath)) continue;
                        var epTs = new DateTimeOffset(File.GetLastWriteTimeUtc(ep.FilePath)).ToUnixTimeSeconds();
                        var epCr = new DateTimeOffset(File.GetCreationTimeUtc(ep.FilePath)).ToUnixTimeSeconds();
                        downloadedTs = Math.Max(downloadedTs, Math.Max(epTs, epCr));
                    }
                    catch { }
                }
                if (downloadedTs == 0 && !string.IsNullOrWhiteSpace(s.LocalFolder) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(s.LocalFolder) && Directory.Exists(s.LocalFolder))
                {
                    try { downloadedTs = new DateTimeOffset(Directory.GetLastWriteTimeUtc(s.LocalFolder)).ToUnixTimeSeconds(); } catch { }
                }

                var tvIm = _metaEnrich?.GetTvImdbEntry(s.ImdbId, s.TvMazeId);
                var tvScore = _coupleTaste != null ? _coupleTaste.ScoreTvSeries(s, tvIm) : (CouplePct: 70, WifePct: 70, HusbandPct: 70, Reasons: new List<string>());
                return new
                {
                    s.Id,
                    s.TvMazeId,
                    s.ImdbId,
                    s.Title,
                    s.Year,
                    s.PosterUrl,
                    s.Summary,
                    s.Rating,
                    s.Genres,
                    s.ShowStatus,
                    s.LocalFolder,
                    localEpisodeCount = localEps.Count,
                    nextLocalEpisode = nextLocal,
                    resumeEpisode = resumeEp,
                    resumeFromHistory,
                    watchStatus = ws,
                    autoFinished = s.AutoFinished,
                    s.LastWatchedEp,
                    resumeAt,
                    lastWatchedTs = lastTs,
                    lastWatched = lastTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(lastTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : s.LastWatched,
                    downloadedTs,
                    downloadedAt = downloadedTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(downloadedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "",
                    watchedEpisodes = s.WatchedEpisodes.OrderBy(x => x).ToList(),
                    watchedCount = s.WatchedEpisodes.Count,
                    s.WifeScore,
                    s.HusbandScore,
                    coupleScore = CinemaAndSystemService.ComputeCoupleScore(s.WifeScore, s.HusbandScore),
                    matchPct = tvScore.CouplePct,
                    coupleMatchPct = tvScore.CouplePct,
                    wifeMatchPct = tvScore.WifePct,
                    husbandMatchPct = tvScore.HusbandPct,
                    matchReasons = tvScore.Reasons,
                    s.Notes,
                    preferredAudioLang = s.PreferredAudioLang ?? "",
                    preferredSubLang = s.PreferredSubLang ?? "",
                    s.TotalSeasons,
                    s.TotalEpisodes,
                    certificate = tvIm?["certificate"]?.GetValue<string>() ?? "",
                    fsk = tvIm?["fsk"]?.GetValue<string>() ?? "",
                    ratingReason = tvIm?["ratingReason"]?.GetValue<string>() ?? "",
                    parentsGuide = tvIm?["parentsGuide"]?.DeepClone() as JsonObject ?? new JsonObject(),
                    keywords = tvIm?["keywords"]?.DeepClone() as JsonArray ?? new JsonArray(),
                    countries = tvIm?["countries"]?.DeepClone() as JsonArray ?? new JsonArray(),
                    languages = tvIm?["languages"]?.DeepClone() as JsonArray ?? new JsonArray(),
                    studios = tvIm?["studios"]?.DeepClone() as JsonArray ?? new JsonArray(),
                    network = tvIm?["network"]?.GetValue<string>() ?? "",
                    avgRuntimeMin = tvIm?["avgRuntimeMin"]?.GetValue<int>() ?? 0,
                    imdbRating = tvIm?["rating"]?.GetValue<double>() ?? 0.0,
                    imdbVotes = tvIm?["votes"]?.GetValue<int>() ?? 0,
                    metacriticScore = tvIm?["metacriticScore"]?.GetValue<int>() ?? 0,
                    enrichedV2 = tvIm?["enrichedV2"]?.GetValue<bool>() ?? false
                };
            }).OrderByDescending(x => x.lastWatchedTs).ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToList();

            return new { ok = true, defaultSeriesRoot = DefaultSeriesRoot, series = enriched };
        }
    }

    public int ScanAndMergeLocalSeries(bool explicitRescan = false)
    {
        int added = 0;
        var roots = PcProfileManager.Current.SeriesRoots
            .Concat(PcProfileManager.Current.FilmRoots)
            .Append(PcProfileManager.Current.DownloadsDir)
            .Where(x => !string.IsNullOrWhiteSpace(x) && (explicitRescan || !UniversalPlatformResolver.ShouldSkipSleepingStorage(x)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        string dlRoot = (PcProfileManager.Current.DownloadsDir ?? "").TrimEnd('\\');
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            bool isDownloadsRoot = !string.IsNullOrEmpty(dlRoot) && root.TrimEnd('\\').Equals(dlRoot, StringComparison.OrdinalIgnoreCase);
            bool isDedicatedSeriesRoot = !isDownloadsRoot && (root.EndsWith("Series", StringComparison.OrdinalIgnoreCase) || root.EndsWith("TV", StringComparison.OrdinalIgnoreCase));

            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root); } catch { continue; }

            foreach (var dir in dirs)
            {
                string folderName = Path.GetFileName(dir);
                if (folderName.StartsWith(".", StringComparison.Ordinal) ||
                    folderName.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                    folderName.Equals("TheUltimateGamingSetup", StringComparison.OrdinalIgnoreCase) ||
                    folderName.Equals("ControlCenter", StringComparison.OrdinalIgnoreCase) ||
                    folderName.Equals("WebView2Data", StringComparison.OrdinalIgnoreCase))
                    continue;
                var eps = ScanEpisodesInFolder(dir);
                bool hasEpTags = eps.Any(e => Regex.IsMatch(e.FileName, @"(?i)(S\d{1,2}[\s._-]*E\d{1,3}|\b\d{1,2}x\d{2,3}\b|episode[\s._-]*\d+|ep[\s._-]*\d+|folge[\s._-]*\d+|dekalog[\s._-]*\d+)"));
                bool hasSeriesName = Regex.IsMatch(folderName, @"(?i)(season\s*\d|staffel\s*\d|\bs\d{2}\b|dekalog|miniseries|tv[\s._-]*series|complete[\s._-]*series)");
                bool looksLikeSeries = isDedicatedSeriesRoot
                    ? eps.Count > 0
                    : (isDownloadsRoot ? (eps.Count >= 1 && (hasEpTags || hasSeriesName)) : (eps.Count >= 2 && (hasEpTags || hasSeriesName)));
                if (!looksLikeSeries) continue;

                string cleanTitle = CleanSeriesTitle(folderName);
                string norm = Regex.Replace(cleanTitle.ToLowerInvariant(), @"[^a-z0-9]", "");
                if (norm.Length < 2) continue;

                lock (_lock)
                {
                    var existing = _tracked.FirstOrDefault(s =>
                        (!string.IsNullOrEmpty(s.LocalFolder) && s.LocalFolder.Equals(dir, StringComparison.OrdinalIgnoreCase)) ||
                        Regex.Replace(s.Title.ToLowerInvariant(), @"[^a-z0-9]", "") == norm);
                    if (existing != null)
                    {
                        if (string.IsNullOrWhiteSpace(existing.LocalFolder)) existing.LocalFolder = dir;
                        if (eps.Count > existing.TotalEpisodes) existing.TotalEpisodes = eps.Count;
                        int maxS = eps.Count > 0 ? eps.Max(e => e.Season) : 0;
                        if (maxS > existing.TotalSeasons) existing.TotalSeasons = maxS;
                    }
                    else
                    {
                        var ym = Regex.Match(folderName, @"\b(19\d\d|20\d\d)\b");
                        _tracked.Add(new TrackedTvSeries
                        {
                            Id = "local_" + norm,
                            Title = cleanTitle,
                            Year = ym.Success ? ym.Groups[1].Value : "",
                            LocalFolder = dir,
                            WatchStatus = "unstarted",
                            TotalSeasons = eps.Count > 0 ? eps.Max(e => e.Season) : 1,
                            TotalEpisodes = eps.Count
                        });
                        added++;
                    }
                }
            }

            // Also ingest standalone loose episode video files sitting directly in SeriesRoots or DownloadsDir (e.g. Downloads\Severance.S02E01.1080p.mkv)
            if (isDedicatedSeriesRoot || isDownloadsRoot)
            {
                try
                {
                    var looseGroups = new Dictionary<string, (string CleanTitle, string Year, List<LocalEpisodeDto> Eps)>(StringComparer.OrdinalIgnoreCase);
                    foreach (var fp in Directory.EnumerateFiles(root, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        if (!VideoExts.Contains(Path.GetExtension(fp))) continue;
                        string fn = Path.GetFileNameWithoutExtension(fp);
                        if (Regex.IsMatch(fn, @"(?i)\bsample\b")) continue;
                        var lm = LooseEpisodePrefixRx.Match(fn);
                        if (!lm.Success) continue;

                        string rawShow = lm.Groups[1].Value;
                        string cleanShow = CleanSeriesTitle(rawShow);
                        string normShow = NormalizeSeriesKey(cleanShow);
                        if (normShow.Length < 2) continue;

                        int sNum = lm.Groups[2].Success ? int.Parse(lm.Groups[2].Value) : int.Parse(lm.Groups[4].Value);
                        int eNum = lm.Groups[3].Success ? int.Parse(lm.Groups[3].Value) : int.Parse(lm.Groups[5].Value);
                        double sz = 0;
                        try { sz = Math.Round(new FileInfo(fp).Length / (1024.0 * 1024 * 1024), 2); } catch { }
                        var dto = new LocalEpisodeDto($"S{sNum:D2}E{eNum:D2}", sNum, eNum, fp, Path.GetFileName(fp), sz);

                        if (!looseGroups.TryGetValue(normShow, out var grp))
                        {
                            var ym = Regex.Match(rawShow, @"\b(19\d\d|20\d\d)\b");
                            grp = (cleanShow, ym.Success ? ym.Groups[1].Value : "", new List<LocalEpisodeDto>());
                            looseGroups[normShow] = grp;
                        }
                        grp.Eps.Add(dto);
                    }

                    foreach (var kv in looseGroups)
                    {
                        string normShow = kv.Key;
                        var (cleanShow, yr, eps) = kv.Value;
                        lock (_lock)
                        {
                            var existing = _tracked.FirstOrDefault(s => NormalizeSeriesKey(s.Title) == normShow);
                            if (existing != null)
                            {
                                if (string.IsNullOrWhiteSpace(existing.LocalFolder)) existing.LocalFolder = root;
                                if (eps.Count > existing.TotalEpisodes) existing.TotalEpisodes = eps.Count;
                                int maxS = eps.Max(e => e.Season);
                                if (maxS > existing.TotalSeasons) existing.TotalSeasons = maxS;
                            }
                            else
                            {
                                _tracked.Add(new TrackedTvSeries
                                {
                                    Id = "local_" + normShow,
                                    Title = cleanShow,
                                    Year = yr,
                                    LocalFolder = root,
                                    WatchStatus = "unstarted",
                                    TotalSeasons = eps.Max(e => e.Season),
                                    TotalEpisodes = eps.Count
                                });
                                added++;
                            }
                        }
                    }
                }
                catch { }
            }
        }
        lock (_lock) SaveTrackerLocked();
        return added;
    }

    private static string CleanSeriesTitle(string folder)
    {
        string s = Regex.Replace(folder, @"\.(19|20)\d\d.*$", "");
        s = Regex.Replace(s, @"\s*\(?(19|20)\d\d\)?.*$", "");
        s = Regex.Replace(s, @"(?i)(complete|multisubs|1080p|2160p|720p|4k|web-?dl|webrip|bluray|brrip|hdtv|x264|x265|hevc|season\s*\d+|s\d{2}).*$", "");
        s = Regex.Replace(s, @"[\._]+", " ").Trim(" -".ToCharArray());
        return string.IsNullOrWhiteSpace(s) ? folder : s;
    }

    public static List<LocalEpisodeDto> ScanEpisodesForSeries(TrackedTvSeries s)
    {
        if (s == null || string.IsNullOrWhiteSpace(s.LocalFolder) || !Directory.Exists(s.LocalFolder))
            return new List<LocalEpisodeDto>();

        if (CinemaAndSystemService.IsProtectedLibraryRoot(s.LocalFolder))
        {
            string targetKey = NormalizeSeriesKey(s.Title);
            if (string.IsNullOrEmpty(targetKey)) return new List<LocalEpisodeDto>();
            var filtered = new List<LocalEpisodeDto>();
            try
            {
                foreach (var fp in Directory.EnumerateFiles(s.LocalFolder, "*.*", SearchOption.TopDirectoryOnly))
                {
                    if (!VideoExts.Contains(Path.GetExtension(fp))) continue;
                    string fn = Path.GetFileNameWithoutExtension(fp);
                    var lm = LooseEpisodePrefixRx.Match(fn);
                    if (!lm.Success) continue;
                    string showKey = NormalizeSeriesKey(CleanSeriesTitle(lm.Groups[1].Value));
                    if (!showKey.Equals(targetKey, StringComparison.OrdinalIgnoreCase)) continue;
                    int sNum = lm.Groups[2].Success ? int.Parse(lm.Groups[2].Value) : int.Parse(lm.Groups[4].Value);
                    int eNum = lm.Groups[3].Success ? int.Parse(lm.Groups[3].Value) : int.Parse(lm.Groups[5].Value);
                    double sz = 0;
                    try { sz = Math.Round(new FileInfo(fp).Length / (1024.0 * 1024 * 1024), 2); } catch { }
                    filtered.Add(new LocalEpisodeDto($"S{sNum:D2}E{eNum:D2}", sNum, eNum, fp, Path.GetFileName(fp), sz));
                }
            }
            catch { }
            return filtered.OrderBy(e => e.Season).ThenBy(e => e.Episode).ThenBy(e => e.FileName).ToList();
        }

        return ScanEpisodesInFolder(s.LocalFolder);
    }

    public static List<LocalEpisodeDto> ScanEpisodesInFolder(string folder)
    {
        var list = new List<LocalEpisodeDto>();
        if (!Directory.Exists(folder)) return list;
        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            MaxRecursionDepth = 3,
            IgnoreInaccessible = true
        };
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*.*", enumOpts))
            {
                if (!VideoExts.Contains(Path.GetExtension(f))) continue;
                string fn = Path.GetFileNameWithoutExtension(f);
                if (Regex.IsMatch(fn, @"(?i)\bsample\b")) continue;
                int season = 1, ep = 0;

                var m1 = Regex.Match(fn, @"(?i)S(\d{1,2})[\s._-]*E(\d{1,3})");
                var m2 = Regex.Match(fn, @"(?i)\b(\d{1,2})x(\d{2,3})\b");
                var m3 = Regex.Match(fn, @"(?i)(?:dekalog|part|episode|ep|folge)[\s._-]*(\d{1,2})");
                var ms = Regex.Match(Path.GetDirectoryName(f) ?? "", @"(?i)(?:season|staffel|s)[\s._-]*(\d{1,2})\b");
                if (m1.Success)
                {
                    season = int.Parse(m1.Groups[1].Value);
                    ep = int.Parse(m1.Groups[2].Value);
                }
                else if (m2.Success)
                {
                    season = int.Parse(m2.Groups[1].Value);
                    ep = int.Parse(m2.Groups[2].Value);
                }
                else if (m3.Success)
                {
                    season = ms.Success ? int.Parse(ms.Groups[1].Value) : 1;
                    ep = int.Parse(m3.Groups[1].Value);
                }
                else
                {
                    var mDirNum = Regex.Match(Path.GetFileName(Path.GetDirectoryName(f) ?? ""), @"\b(\d{1,2})\b");
                    if (mDirNum.Success) ep = int.Parse(mDirNum.Groups[1].Value);
                }

                string code = $"S{season:D2}E{ep:D2}";
                double sz = 0;
                try { sz = Math.Round(new FileInfo(f).Length / (1024.0 * 1024 * 1024), 2); } catch { }
                list.Add(new LocalEpisodeDto(code, season, ep, f, Path.GetFileName(f), sz));
            }
        }
        catch { }
        return list.OrderBy(e => e.Season).ThenBy(e => e.Episode).ThenBy(e => e.FileName).ToList();
    }

    // --- TVMAZE LIVE SEARCH, SHOW DETAILS (SEASONS, EPISODES & CAST WITH ROLES + PHOTOS) ---
    public async Task<object> SearchTvShowsAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return new { ok = true, results = Array.Empty<object>() };
        try
        {
            string url = $"https://api.tvmaze.com/search/shows?q={Uri.EscapeDataString(query.Trim())}";
            string raw = await Http.GetStringAsync(url);
            var arr = JsonNode.Parse(raw)?.AsArray();
            var list = new List<object>();
            if (arr != null)
            {
                foreach (var it in arr.Take(16))
                {
                    var sh = it?["show"];
                    if (sh == null) continue;
                    string prem = sh["premiered"]?.GetValue<string>() ?? "";
                    list.Add(new
                    {
                        tvMazeId = sh["id"]?.GetValue<int>() ?? 0,
                        title = sh["name"]?.GetValue<string>() ?? "",
                        year = prem.Length >= 4 ? prem[..4] : "",
                        imdbId = sh["externals"]?["imdb"]?.GetValue<string>() ?? "",
                        rating = sh["rating"]?["average"]?.GetValue<double>() ?? 0.0,
                        showStatus = sh["status"]?.GetValue<string>() ?? "",
                        posterUrl = sh["image"]?["medium"]?.GetValue<string>() ?? sh["image"]?["original"]?.GetValue<string>() ?? "",
                        genres = sh["genres"]?.AsArray()?.Select(g => g?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new(),
                        summary = StripHtml(sh["summary"]?.GetValue<string>() ?? "")
                    });
                }
            }
            return new { ok = true, results = list };
        }
        catch (Exception ex)
        {
            return new { ok = false, results = Array.Empty<object>(), message = ex.Message };
        }
    }

    public async Task<object> GetShowDetailsAsync(string id, int tvMazeId = 0, string? title = null)
    {
        TrackedTvSeries? s;
        lock (_lock) s = _tracked.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || (tvMazeId > 0 && x.TvMazeId == tvMazeId));

        int mzId = tvMazeId > 0 ? tvMazeId : (s?.TvMazeId ?? 0);
        if (mzId <= 0 && (!string.IsNullOrWhiteSpace(title) || s != null))
        {
            // Lookup by title on TVMaze automatically
            try
            {
                string q = title ?? s!.Title;
                string sr = await Http.GetStringAsync($"https://api.tvmaze.com/singlesearch/shows?q={Uri.EscapeDataString(q)}");
                var node = JsonNode.Parse(sr);
                if (node != null)
                {
                    mzId = node["id"]?.GetValue<int>() ?? 0;
                    if (s != null && mzId > 0)
                    {
                        lock (_lock)
                        {
                            s.TvMazeId = mzId;
                            s.ImdbId = string.IsNullOrEmpty(s.ImdbId) ? (node["externals"]?["imdb"]?.GetValue<string>() ?? "") : s.ImdbId;
                            s.PosterUrl = string.IsNullOrEmpty(s.PosterUrl) ? (node["image"]?["medium"]?.GetValue<string>() ?? "") : s.PosterUrl;
                            s.Summary = string.IsNullOrEmpty(s.Summary) ? StripHtml(node["summary"]?.GetValue<string>() ?? "") : s.Summary;
                            s.Rating = s.Rating > 0 ? s.Rating : (node["rating"]?["average"]?.GetValue<double>() ?? 0);
                            SaveTrackerLocked();
                        }
                    }
                }
            }
            catch { }
        }

        var localEps = s != null && !string.IsNullOrWhiteSpace(s.LocalFolder) ? ScanEpisodesForSeries(s) : new List<LocalEpisodeDto>();
        var localByCode = localEps.GroupBy(e => e.Code, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var hist = CinemaAndSystemService.ReadMpcHcMediaHistory();

        string ResolveEpResume(string epCode, string? localPath, out bool fromHist)
        {
            fromHist = false;
            if (s != null && s.LastWatchedEp.Equals(epCode, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(s.ResumeAt))
                return s.ResumeAt;
            if (!string.IsNullOrWhiteSpace(localPath) && !(s?.WatchedEpisodes.Contains(epCode) ?? false))
            {
                var me = CinemaAndSystemService.LookupHistoryEntry(localPath, hist);
                if (me != null && me.PositionMs >= 10000)
                {
                    fromHist = true;
                    return me.ResumeFormatted;
                }
            }
            return "";
        }

        var seasons = new List<object>();
        var cast = new List<object>();
        string imdbId = s?.ImdbId ?? "";
        string poster = s?.PosterUrl ?? "";
        string summary = s?.Summary ?? "";
        double rating = s?.Rating ?? 0;
        string showTitle = s?.Title ?? title ?? "";
        string showStatus = s?.ShowStatus ?? "";

        if (mzId > 0)
        {
            string? raw = null;
            try
            {
                raw = await Http.GetStringAsync($"https://api.tvmaze.com/shows/{mzId}?embed[]=episodes&embed[]=cast");
                if (!string.IsNullOrWhiteSpace(raw))
                    SaveOfflineShowEpisodeCache(mzId, raw);
            }
            catch
            {
                // Offline / TVMaze outage fallback -> serve complete episode guide & cast from local tv-episodes-cache.json!
                raw = LoadOfflineShowEpisodeCache(mzId);
            }

            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    var node = JsonNode.Parse(raw);
                    if (node != null)
                    {
                        showTitle = node["name"]?.GetValue<string>() ?? showTitle;
                        imdbId = node["externals"]?["imdb"]?.GetValue<string>() ?? imdbId;
                        poster = node["image"]?["original"]?.GetValue<string>() ?? node["image"]?["medium"]?.GetValue<string>() ?? poster;
                        summary = StripHtml(node["summary"]?.GetValue<string>() ?? summary);
                        rating = node["rating"]?["average"]?.GetValue<double>() ?? rating;
                        showStatus = node["status"]?.GetValue<string>() ?? showStatus;

                    var epsArr = node["_embedded"]?["episodes"]?.AsArray();
                    if (epsArr != null)
                    {
                        var bySeason = epsArr
                            .Select(ep => new
                            {
                                season = ep?["season"]?.GetValue<int>() ?? 1,
                                episode = ep?["number"]?.GetValue<int>() ?? 0,
                                code = $"S{(ep?["season"]?.GetValue<int>() ?? 1):D2}E{(ep?["number"]?.GetValue<int>() ?? 0):D2}",
                                name = ep?["name"]?.GetValue<string>() ?? "",
                                airdate = ep?["airdate"]?.GetValue<string>() ?? "",
                                runtime = ep?["runtime"]?.GetValue<int>() ?? 0,
                                summary = StripHtml(ep?["summary"]?.GetValue<string>() ?? "")
                            })
                            .GroupBy(e => e.season)
                            .OrderBy(g => g.Key);

                        foreach (var grp in bySeason)
                        {
                            var epObjs = grp.Select(e =>
                            {
                                localByCode.TryGetValue(e.code, out var loc);
                                string epRes = ResolveEpResume(e.code, loc?.FilePath, out bool epHist);
                                return new
                                {
                                    e.code,
                                    e.season,
                                    e.episode,
                                    e.name,
                                    e.airdate,
                                    e.runtime,
                                    e.summary,
                                    watched = s?.WatchedEpisodes.Contains(e.code) ?? false,
                                    localPath = loc?.FilePath ?? "",
                                    hasLocalFile = loc != null,
                                    sizeGb = loc?.SizeGb ?? 0,
                                    externalSubLangs = loc != null ? CinemaAndSystemService.DetectFilmSubtitleLanguages(loc.FilePath) : new List<string>(),
                                    resumeAt = epRes,
                                    resumeFromHistory = epHist
                                };
                            }).ToList();
                            seasons.Add(new { season = grp.Key, episodeCount = epObjs.Count, episodes = epObjs });
                        }
                    }

                    var castArr = node["_embedded"]?["cast"]?.AsArray();
                    if (castArr != null)
                    {
                        foreach (var c in castArr.Take(20))
                        {
                            string actor = c?["person"]?["name"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(actor)) continue;
                            cast.Add(new
                            {
                                name = actor,
                                role = c?["character"]?["name"]?.GetValue<string>() ?? "",
                                photoUrl = c?["person"]?["image"]?["medium"]?.GetValue<string>() ?? c?["character"]?["image"]?["medium"]?.GetValue<string>() ?? ""
                            });
                        }
                    }
                }
                }
                catch { }
            }
        }

        // Fallback if offline / local-only series (e.g. Dekalog)
        if (seasons.Count == 0 && localEps.Count > 0)
        {
            foreach (var grp in localEps.GroupBy(e => e.Season).OrderBy(g => g.Key))
            {
                seasons.Add(new
                {
                    season = grp.Key,
                    episodeCount = grp.Count(),
                    episodes = grp.Select(e =>
                    {
                        string epRes = ResolveEpResume(e.Code, e.FilePath, out bool epHist);
                        return new
                        {
                            code = e.Code,
                            season = e.Season,
                            episode = e.Episode,
                            name = e.FileName,
                            airdate = "",
                            runtime = 0,
                            summary = "",
                            watched = s?.WatchedEpisodes.Contains(e.Code) ?? false,
                            localPath = e.FilePath,
                            hasLocalFile = true,
                            sizeGb = e.SizeGb,
                            externalSubLangs = CinemaAndSystemService.DetectFilmSubtitleLanguages(e.FilePath),
                            resumeAt = epRes,
                            resumeFromHistory = epHist
                        };
                    }).ToList()
                });
            }
        }

        return new
        {
            ok = true,
            id = s?.Id ?? $"tvmaze_{mzId}",
            tvMazeId = mzId,
            imdbId,
            title = showTitle,
            posterUrl = poster,
            summary,
            rating,
            showStatus,
            seasons,
            cast,
            tracked = s
        };
    }

    public object AddOrUpdateTrackedSeries(JsonElement body)
    {
        int mzId = body.TryGetProperty("tvMazeId", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 0;
        string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(id) && mzId > 0) id = $"tvmaze_{mzId}";
        string title = body.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(title))
            id = "series_" + Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]", "");
        if (string.IsNullOrWhiteSpace(id)) return new { ok = false, message = "Missing series ID or title." };

        lock (_lock)
        {
            var s = _tracked.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || (mzId > 0 && x.TvMazeId == mzId));
            if (s == null)
            {
                s = new TrackedTvSeries { Id = id, TvMazeId = mzId, Title = title };
                _tracked.Add(s);
            }
            if (mzId > 0) s.TvMazeId = mzId;
            if (!string.IsNullOrWhiteSpace(title)) s.Title = title;
            if (body.TryGetProperty("imdbId", out var im) && im.ValueKind == JsonValueKind.String) s.ImdbId = im.GetString() ?? s.ImdbId;
            if (body.TryGetProperty("year", out var yr) && yr.ValueKind == JsonValueKind.String) s.Year = yr.GetString() ?? s.Year;
            if (body.TryGetProperty("posterUrl", out var pu) && pu.ValueKind == JsonValueKind.String) s.PosterUrl = pu.GetString() ?? s.PosterUrl;
            if (body.TryGetProperty("summary", out var sm) && sm.ValueKind == JsonValueKind.String) s.Summary = sm.GetString() ?? s.Summary;
            if (body.TryGetProperty("rating", out var rt) && rt.ValueKind == JsonValueKind.Number) s.Rating = rt.GetDouble();
            if (body.TryGetProperty("showStatus", out var ss) && ss.ValueKind == JsonValueKind.String) s.ShowStatus = ss.GetString() ?? s.ShowStatus;
            if (body.TryGetProperty("totalSeasons", out var ts) && ts.ValueKind == JsonValueKind.Number) s.TotalSeasons = ts.GetInt32();
            if (body.TryGetProperty("totalEpisodes", out var te) && te.ValueKind == JsonValueKind.Number) s.TotalEpisodes = te.GetInt32();
            if (body.TryGetProperty("genres", out var ga) && ga.ValueKind == JsonValueKind.Array)
                s.Genres = ga.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList();

            if (body.TryGetProperty("watchStatus", out var wsEl) && wsEl.ValueKind == JsonValueKind.String)
            {
                string st = wsEl.GetString() ?? "unstarted";
                if (st is "unstarted" or "in_progress" or "finished")
                {
                    s.WatchStatus = st;
                    if (st != "unstarted")
                    {
                        s.LastWatchedTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        s.LastWatched = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    }
                }
            }
            if (body.TryGetProperty("resumeAt", out var ra) && ra.ValueKind == JsonValueKind.String) s.ResumeAt = (ra.GetString() ?? "").Trim();
            if (body.TryGetProperty("lastWatchedEp", out var lwe) && lwe.ValueKind == JsonValueKind.String) s.LastWatchedEp = (lwe.GetString() ?? "").Trim();
            if (body.TryGetProperty("notes", out var nt) && nt.ValueKind == JsonValueKind.String) s.Notes = (nt.GetString() ?? "").Trim();
            if (body.TryGetProperty("preferredAudioLang", out var pal) && pal.ValueKind == JsonValueKind.String)
            {
                string al = (pal.GetString() ?? "").Trim().ToLowerInvariant();
                s.PreferredAudioLang = al is "" or "default" ? "" : CinemaAndSystemService.NormalizeLangCode(al);
            }
            if (body.TryGetProperty("preferredSubLang", out var psl) && psl.ValueKind == JsonValueKind.String)
            {
                string sl = (psl.GetString() ?? "").Trim().ToLowerInvariant();
                s.PreferredSubLang = sl is "" or "default" ? "" : (sl == "off" ? "off" : CinemaAndSystemService.NormalizeLangCode(sl));
            }
            if (body.TryGetProperty("wifeScore", out var wfs) && wfs.ValueKind == JsonValueKind.Number) s.WifeScore = Math.Clamp(wfs.GetInt32(), 0, 10);
            if (body.TryGetProperty("husbandScore", out var hbs) && hbs.ValueKind == JsonValueKind.Number) s.HusbandScore = Math.Clamp(hbs.GetInt32(), 0, 10);
            s.CoupleScore = CinemaAndSystemService.ComputeCoupleScore(s.WifeScore, s.HusbandScore);

            if (body.TryGetProperty("toggleEpisode", out var epEl) && epEl.ValueKind == JsonValueKind.String)
            {
                string epCode = epEl.GetString() ?? "";
                bool markOn = !body.TryGetProperty("episodeWatched", out var ewEl) || ewEl.GetBoolean();
                if (markOn && !string.IsNullOrEmpty(epCode))
                {
                    s.WatchedEpisodes.Add(epCode);
                    s.LastWatchedEp = epCode;
                    s.LastWatchedTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    s.LastWatched = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    if (s.TotalEpisodes > 0 && s.WatchedEpisodes.Count >= s.TotalEpisodes) s.WatchStatus = "finished";
                    else s.WatchStatus = "in_progress";
                }
                else if (!string.IsNullOrEmpty(epCode))
                {
                    s.WatchedEpisodes.Remove(epCode);
                    if (s.WatchedEpisodes.Count == 0 && s.WatchStatus == "finished") s.WatchStatus = "unstarted";
                }
            }

            if (body.TryGetProperty("batchEpisodes", out var beEl) && beEl.ValueKind == JsonValueKind.Array)
            {
                bool markOn = !body.TryGetProperty("episodeWatched", out var ewEl) || ewEl.GetBoolean();
                string lastCode = "";
                foreach (var item in beEl.EnumerateArray())
                {
                    string epCode = (item.GetString() ?? "").Trim();
                    if (string.IsNullOrEmpty(epCode)) continue;
                    if (markOn) { s.WatchedEpisodes.Add(epCode); lastCode = epCode; }
                    else s.WatchedEpisodes.Remove(epCode);
                }
                if (markOn && !string.IsNullOrEmpty(lastCode))
                {
                    s.LastWatchedEp = lastCode;
                    s.LastWatchedTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    s.LastWatched = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                }
                if (s.TotalEpisodes > 0 && s.WatchedEpisodes.Count >= s.TotalEpisodes) s.WatchStatus = "finished";
                else if (s.WatchedEpisodes.Count == 0) s.WatchStatus = "unstarted";
                else s.WatchStatus = "in_progress";
            }

            SaveTrackerLocked();
            _coupleTaste?.Recompute();
            _runner.Log("TV Series", $"Updated '{s.Title}': {s.WatchStatus} (Ep={s.LastWatchedEp}, Couple={s.CoupleScore}/10).");
            return new { ok = true, series = s, message = $"Saved '{s.Title}' ({s.WatchStatus.Replace('_', ' ')})!" };
        }
    }

    public bool ApplyEpisodeTelemetry(string filePath, double posSec, double durSec, double pct, bool eof, long unixTs)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string normTarget = CinemaAndSystemService.NormalizeCatalogJunctionPath(filePath).ToLowerInvariant();
        bool changed = false;
        bool finishedSomething = false;
        lock (_lock)
        {
            foreach (var s in _tracked)
            {
                if (string.IsNullOrWhiteSpace(s.LocalFolder) || !Directory.Exists(s.LocalFolder)) continue;
                var eps = ScanEpisodesForSeries(s);
                var ep = eps.FirstOrDefault(e =>
                    string.Equals(CinemaAndSystemService.NormalizeCatalogJunctionPath(e.FilePath), normTarget, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.FileName, Path.GetFileName(filePath), StringComparison.OrdinalIgnoreCase));
                if (ep == null) continue;

                long ts = unixTs > 100000 ? unixTs : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (eof || pct >= 88.0)
                {
                    if (!s.WatchedEpisodes.Contains(ep.Code))
                    {
                        s.WatchedEpisodes.Add(ep.Code);
                        changed = true;
                        finishedSomething = true;
                    }
                    if (s.LastWatchedEp.Equals(ep.Code, StringComparison.OrdinalIgnoreCase))
                        s.ResumeAt = "";
                    s.LastWatchedEp = ep.Code;
                    s.LastWatchedTs = Math.Max(s.LastWatchedTs, ts);
                    s.LastWatched = DateTimeOffset.FromUnixTimeSeconds(s.LastWatchedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
                    bool allDone = (s.TotalEpisodes > 0 && s.WatchedEpisodes.Count >= s.TotalEpisodes)
                                || (s.TotalEpisodes == 0 && eps.Count > 0 && eps.All(x => s.WatchedEpisodes.Contains(x.Code)));
                    if (allDone && s.WatchStatus != "finished")
                    {
                        s.WatchStatus = "finished";
                        s.AutoFinished = true;
                        changed = true;
                        finishedSomething = true;
                    }
                    else if (s.WatchStatus == "unstarted")
                    {
                        s.WatchStatus = "in_progress";
                        changed = true;
                    }
                }
                else if (posSec >= 30.0)
                {
                    var span = TimeSpan.FromSeconds(posSec);
                    string fmt = $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}";
                    if (!s.WatchedEpisodes.Contains(ep.Code))
                    {
                        s.LastWatchedEp = ep.Code;
                        s.ResumeAt = fmt;
                        if (s.WatchStatus == "unstarted") s.WatchStatus = "in_progress";
                        s.LastWatchedTs = Math.Max(s.LastWatchedTs, ts);
                        s.LastWatched = DateTimeOffset.FromUnixTimeSeconds(s.LastWatchedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
                        changed = true;
                    }
                }
                if (changed) SaveTrackerLocked();
                break;
            }
        }
        if (finishedSomething) _coupleTaste?.Recompute();
        return changed;
    }

    public object DeleteTrackedSeriesEntry(string id)
    {
        lock (_lock)
        {
            _tracked.RemoveAll(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            SaveTrackerLocked();
        }
        return new { ok = true, message = "Removed series from tracker (local files untouched)." };
    }

    public object SetSeriesWatchStatus(string id, string status)
    {
        string normalized = status.ToLowerInvariant() is "finished" or "in_progress" or "unstarted"
            ? status.ToLowerInvariant()
            : "in_progress";
        lock (_lock)
        {
            var s = _tracked.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (s == null) return new { ok = false, message = "Series not found in tracker." };
            s.WatchStatus = normalized;
            if (normalized == "finished")
            {
                long nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (s.LastWatchedTs < 100000) s.LastWatchedTs = nowTs;
                s.LastWatched = DateTimeOffset.FromUnixTimeSeconds(s.LastWatchedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
            }
            SaveTrackerLocked();
            return new { ok = true, id = s.Id, watchStatus = s.WatchStatus, message = normalized == "finished" ? $"Marked '{s.Title}' as Finished." : $"Moved '{s.Title}' back to In Progress." };
        }
    }

    public async Task<object> PlayEpisodeAsync(string seriesId, string epCode, string filePath, string? resumeOverride = null, bool startFromZero = false, string? audioLangOverride = null, string? subLangOverride = null, bool measureWithMpv=false)
    {
        if (!File.Exists(filePath)) return new { ok = false, message = $"Episode file not found: {filePath}" };
        string? effectiveResume = resumeOverride;
        string? effAudio = string.IsNullOrWhiteSpace(audioLangOverride) ? null : audioLangOverride.Trim();
        string? effSub = string.IsNullOrWhiteSpace(subLangOverride) ? null : subLangOverride.Trim();
        lock (_lock)
        {
            var s = _tracked.FirstOrDefault(x => x.Id.Equals(seriesId, StringComparison.OrdinalIgnoreCase));
            if (s != null)
            {
                if (effAudio == null && !string.IsNullOrWhiteSpace(s.PreferredAudioLang)) effAudio = s.PreferredAudioLang;
                if (effSub == null && !string.IsNullOrWhiteSpace(s.PreferredSubLang)) effSub = s.PreferredSubLang;
                if (!startFromZero && string.IsNullOrWhiteSpace(effectiveResume) &&
                    s.LastWatchedEp.Equals(epCode, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(s.ResumeAt))
                {
                    effectiveResume = s.ResumeAt;
                }
            }
        }
        void RecordEpisodeStart()
        {
            lock (_lock)
            {
                var s = _tracked.FirstOrDefault(x => x.Id.Equals(seriesId, StringComparison.OrdinalIgnoreCase));
                if(s==null)return;
                if (startFromZero || !string.Equals(s.LastWatchedEp,epCode,StringComparison.OrdinalIgnoreCase))
                    s.ResumeAt = "";
                if (!string.Equals(s.WatchStatus, "finished", StringComparison.OrdinalIgnoreCase))
                    s.WatchStatus = "in_progress";
                s.LastWatchedEp = epCode;
                s.LastWatchedTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                s.LastWatched = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                try { SaveTrackerLocked(); }
                catch (Exception ex) { _runner.Log("TV Series","Playback started, but the episode tracker could not be saved.",ex.Message); }
            }
        }
        if(string.IsNullOrWhiteSpace(subLangOverride))
        {
            var profile=CinemaAndSystemService.ActiveRules(CinemaAndSystemService.AvKey("tv",filePath),
                CinemaAndSystemService.ScreenNow(),CinemaAndSystemService.Outputs());
            if(profile.Captions!="inherit")effSub=profile.Captions;
        }
        return await _cinema.PlayFilmAsync(filePath, "Auto", measureWithMpv?"mpv":"SmartCinema", effectiveResume, startFromZero, effAudio, effSub, recordFilmState: false, onStarted:RecordEpisodeStart);
    }

    internal async Task<object> PlayLocalKeyAsync(string key,string stamp,string? audio,string? sub,bool measureWithMpv=false)
    {
        List<TrackedTvSeries> shows;
        lock(_lock) shows=_tracked.ToList();
        foreach(var show in shows)
        {
            if(string.IsNullOrWhiteSpace(show.LocalFolder) || !Directory.Exists(show.LocalFolder))continue;
            var ep=ScanEpisodesForSeries(show).FirstOrDefault(e=>CinemaAndSystemService.AvKey("tv",e.FilePath)==key);
            if(ep==null)continue;
            if(stamp=="" || CinemaAndSystemService.VideoStamp(ep.FilePath)!=stamp)break;
            return await PlayEpisodeAsync(show.Id,ep.Code,ep.FilePath,audioLangOverride:audio,subLangOverride:sub,measureWithMpv:measureWithMpv);
        }
        return new {ok=false,message="Episode changed or unavailable. Refresh before playback."};
    }

    public async Task<object> PlaySelectionAsync(string seriesId, string? code, string? audio, string? sub)
    {
        if (string.IsNullOrWhiteSpace(code)) return await PlayNextEpisodeAsync(seriesId, audio, sub);
        TrackedTvSeries? show;
        lock (_lock) show = _tracked.FirstOrDefault(x => x.Id == seriesId);
        if (show == null || !Directory.Exists(show.LocalFolder))
            return new { ok = false, message = "No local episodes found for this series." };
        var ep = ScanEpisodesForSeries(show).FirstOrDefault(e => e.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
        if (ep == null) return new { ok = false, message = "Episode unavailable. Refresh the series." };
        return await PlayEpisodeAsync(seriesId, ep.Code, ep.FilePath, audioLangOverride: audio, subLangOverride: sub);
    }

    public async Task<object> PlayNextEpisodeAsync(string seriesId, string? audio = null, string? sub = null)
    {
        TrackedTvSeries? s;
        lock (_lock) s = _tracked.FirstOrDefault(x => x.Id.Equals(seriesId, StringComparison.OrdinalIgnoreCase));
        if (s == null || string.IsNullOrWhiteSpace(s.LocalFolder) || !Directory.Exists(s.LocalFolder))
            return new { ok = false, message = "No local episode folder found for this series yet." };

        var eps = ScanEpisodesForSeries(s);
        if (eps.Count == 0) return new { ok = false, message = "No video episodes found in folder." };

        // 1. Resume manual LastWatchedEp if it's still unwatched and has a saved ResumeAt
        if (!string.IsNullOrWhiteSpace(s.LastWatchedEp) && !string.IsNullOrWhiteSpace(s.ResumeAt) &&
            !s.WatchedEpisodes.Contains(s.LastWatchedEp) && CinemaAndSystemService.ParseResumeToMs(s.ResumeAt) >= 5000)
        {
            var manEp = eps.FirstOrDefault(e => e.Code.Equals(s.LastWatchedEp, StringComparison.OrdinalIgnoreCase));
            if (manEp != null)
                return await PlayEpisodeAsync(seriesId, manEp.Code, manEp.FilePath, s.ResumeAt, audioLangOverride: audio, subLangOverride: sub);
        }

        // 2. Resume most recently played unwatched episode from mpv watch-later / MPC-HC MediaHistory
        var hist = CinemaAndSystemService.ReadMpcHcMediaHistory();
        LocalEpisodeDto? resumeEp = null;
        CinemaAndSystemService.MpcHistoryEntry? bestHist = null;
        foreach (var e in eps)
        {
            if (s.WatchedEpisodes.Contains(e.Code)) continue;
            var me = CinemaAndSystemService.LookupHistoryEntry(e.FilePath, hist);
            if (me != null && me.PositionMs >= 10000 && (bestHist == null || me.LastOpenedTs > bestHist.LastOpenedTs))
            {
                resumeEp = e;
                bestHist = me;
            }
        }
        if (resumeEp != null && bestHist != null)
            return await PlayEpisodeAsync(seriesId, resumeEp.Code, resumeEp.FilePath, bestHist.ResumeFormatted, audioLangOverride: audio, subLangOverride: sub);

        // 3. Otherwise play the first unwatched episode
        var next = eps.FirstOrDefault(e => !s.WatchedEpisodes.Contains(e.Code)) ?? eps.FirstOrDefault()!;
        return await PlayEpisodeAsync(seriesId, next.Code, next.FilePath, audioLangOverride: audio, subLangOverride: sub);
    }

    public object GetCoupleDiaryStats(CinemaAndSystemService cinemaSys)
    {
        var films = cinemaSys.GetFilmsForUi(false, false);
        var st = cinemaSys.LoadCinemaUserState();
        var mpc = CinemaAndSystemService.ReadMpcHcMediaHistory();

        int filmsFinished = 0, filmsInProg = 0, wifeFilmSum = 0, wifeFilmCnt = 0, husFilmSum = 0, husFilmCnt = 0;
        double gapSum = 0; int gapCnt = 0;
        var topPicks = new List<(string Kind, string Title, int Wife, int Husband, double Couple, string Notes)>();

        foreach (dynamic f in films)
        {
            string id = f.Id;
            string ws = CinemaAndSystemService.ResolveWatchStatus(st, id);
            if (ws == "unstarted")
            {
                string fp = f.FilePath;
                if (mpc.TryGetValue(CinemaAndSystemService.NormalizeCatalogJunctionPath(fp).ToLowerInvariant(), out var me) && me.PositionMs >= 10000)
                    ws = "in_progress";
                else if (mpc.TryGetValue(Path.GetFileName(fp), out var me2) && me2.PositionMs >= 10000)
                    ws = "in_progress";
            }
            if (ws == "finished") filmsFinished++;
            else if (ws == "in_progress") filmsInProg++;

            int w = f.wifeScore;
            int h = f.husbandScore;
            double c = f.coupleScore;
            if (w > 0) { wifeFilmSum += w; wifeFilmCnt++; }
            if (h > 0) { husFilmSum += h; husFilmCnt++; }
            if (w > 0 && h > 0) { gapSum += Math.Abs(w - h); gapCnt++; }
            if (c > 0) topPicks.Add(("Film", (string)f.Title, w, h, c, (string)f.notes));
        }

        int tvFinished = 0, tvInProg = 0, tvEpsWatched = 0;
        lock (_lock)
        {
            foreach (var s in _tracked)
            {
                if (s.WatchStatus == "finished") tvFinished++;
                else if (s.WatchStatus == "in_progress") tvInProg++;
                tvEpsWatched += s.WatchedEpisodes.Count;
                if (s.WifeScore > 0) { wifeFilmSum += s.WifeScore; wifeFilmCnt++; }
                if (s.HusbandScore > 0) { husFilmSum += s.HusbandScore; husFilmCnt++; }
                if (s.WifeScore > 0 && s.HusbandScore > 0) { gapSum += Math.Abs(s.WifeScore - s.HusbandScore); gapCnt++; }
                double c = CinemaAndSystemService.ComputeCoupleScore(s.WifeScore, s.HusbandScore);
                if (c > 0) topPicks.Add(("TV", s.Title, s.WifeScore, s.HusbandScore, c, s.Notes));
            }
        }

        double wifeAvg = wifeFilmCnt > 0 ? Math.Round(wifeFilmSum / (double)wifeFilmCnt, 1) : 0;
        double husAvg = husFilmCnt > 0 ? Math.Round(husFilmSum / (double)husFilmCnt, 1) : 0;
        double agreementPct = gapCnt > 0 ? Math.Round(Math.Max(0, 100.0 - (gapSum / gapCnt) * 10.0), 0) : 0;

        return new
        {
            ok = true,
            filmsFinished,
            filmsInProgress = filmsInProg,
            tvFinished,
            tvInProgress = tvInProg,
            tvEpisodesWatched = tvEpsWatched,
            mpcAutoResumes = mpc.Values.Select(x => x.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count(f => mpc.TryGetValue(Path.GetFileName(f), out var e) && e.PositionMs >= 10000),
            wifeAvg,
            husbandAvg = husAvg,
            ratedCount = Math.Max(wifeFilmCnt, husFilmCnt),
            agreementPct,
            topCouplePicks = topPicks.OrderByDescending(x => x.Couple).Take(8)
                .Select(x => new { kind = x.Kind, title = x.Title, wifeScore = x.Wife, husbandScore = x.Husband, coupleScore = x.Couple, notes = x.Notes })
                .ToList()
        };
    }

    // --- 1-CLICK TV SERIES SEASON PACK & EPISODE FINDER (APIBAY + EZTV -> MAGNET TO BITTORRENT WEB!) ---
    public async Task<object> SearchSeasonDownloadsAsync(string title, int season, string? imdbId = null, string? preferredLang = null)
    {
        if (string.IsNullOrWhiteSpace(title)) return new { ok = false, results = Array.Empty<object>(), message = "Missing title." };
        string sTag = $"S{season:D2}";
        var results = new List<JsonObject>();
        var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Ensure D:\Series directory exists as clean home for downloaded shows
        try
        {
            string? srRoot = Path.GetPathRoot(DefaultSeriesRoot);
            if (!Directory.Exists(DefaultSeriesRoot) && !string.IsNullOrEmpty(srRoot) && Directory.Exists(srRoot))
                Directory.CreateDirectory(DefaultSeriesRoot);
        }
        catch { }

        var customSnap = _userCustom?.GetRawStateSnapshot();
        string effectiveLang = !string.IsNullOrWhiteSpace(preferredLang)
            ? preferredLang.Trim()
            : (!string.IsNullOrWhiteSpace(customSnap?.Profile.PreferredSubtitleLang) ? customSnap.Profile.PreferredSubtitleLang : "de");
        var apibayTvIdx = (customSnap?.MediaIndexers ?? new List<CustomMediaIndexerEntry>())
            .Where(x => x.Enabled && x.Kind.Equals("apibay", StringComparison.OrdinalIgnoreCase) && (x.Domain is "tv" or "both") && !string.IsNullOrWhiteSpace(x.Url))
            .Select(x => x.Url.Trim())
            .ToList();
        if (apibayTvIdx.Count == 0 && (customSnap == null || customSnap.MediaIndexers.Count == 0))
            apibayTvIdx.Add("https://apibay.org/q.php");

        var eztvTvIdx = (customSnap?.MediaIndexers ?? new List<CustomMediaIndexerEntry>())
            .Where(x => x.Enabled && x.Kind.Equals("eztv", StringComparison.OrdinalIgnoreCase) && (x.Domain is "tv" or "both") && !string.IsNullOrWhiteSpace(x.Url))
            .Select(x => x.Url.Trim())
            .ToList();
        if (eztvTvIdx.Count == 0 && (customSnap == null || customSnap.MediaIndexers.Count == 0))
            eztvTvIdx.Add("https://eztvx.to/api/get-torrents");

        var torznabTv = (customSnap?.MediaIndexers ?? new List<CustomMediaIndexerEntry>())
            .Where(x => x.Enabled && (x.Kind.Equals("torznab", StringComparison.OrdinalIgnoreCase) || x.Kind.Equals("custom_rss", StringComparison.OrdinalIgnoreCase)) && (x.Domain is "tv" or "both") && !string.IsNullOrWhiteSpace(x.Url))
            .ToList();

        // Run APIBay, EZTV, and custom Torznab/RSS queries in parallel (cuts 1.6s sequential latency to ~400ms!)
        var sourceTasks = new List<Task<List<(string Hash, JsonObject Item)>>>();
        var customTrackers = customSnap?.CustomTrackers;

        // 1) Apibay TV HD Season Pack Search (uses configured mirror URL & ranks full season packs first!)
        var queries = apibayTvIdx.Count > 0 ? new[] { $"{title.Trim()} {sTag}", $"{title.Trim()} Season {season}" } : Array.Empty<string>();
        foreach (var q in queries)
        {
            string localQ = q;
            string abBase = apibayTvIdx[0];
            string sep = abBase.Contains('?') ? "&" : "?";
            sourceTasks.Add(Task.Run(async () =>
            {
                var batch = new List<(string Hash, JsonObject Item)>();
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    string raw = await Http.GetStringAsync($"{abBase}{sep}q={Uri.EscapeDataString(localQ)}&cat=208", cts.Token);
                    var arr = JsonNode.Parse(raw)?.AsArray();
                    if (arr == null) return batch;
                    foreach (var it in arr.Take(20))
                    {
                        string name = it?["name"]?.GetValue<string>() ?? "";
                        string hash = it?["info_hash"]?.GetValue<string>() ?? "";
                        if (hash.Length < 30 || name.StartsWith("No results", StringComparison.OrdinalIgnoreCase)) continue;
                        int seeds = int.TryParse(it?["seeders"]?.ToString(), out int sd) ? sd : 0;
                        long szBytes = long.TryParse(it?["size"]?.ToString(), out long sb) ? sb : 0;
                        bool isPack = !Regex.IsMatch(name, @"(?i)S\d{2}E\d{2}") && (Regex.IsMatch(name, $@"(?i){sTag}\b|season\s*0?{season}\b|complete"));
                        bool isGerman = Regex.IsMatch(name, @"(?i)\b(german|deutsch|ger|dl\.|dual)\b");
                        string magnet = BuildMagnet(hash, name);
                        batch.Add((hash, new JsonObject
                        {
                            ["title"] = name,
                            ["source"] = "Apibay HD",
                            ["isSeasonPack"] = isPack,
                            ["isGerman"] = isGerman,
                            ["quality"] = DetectQuality(name),
                            ["seeds"] = seeds,
                            ["sizeGb"] = Math.Round(szBytes / (1024.0 * 1024 * 1024), 2),
                            ["magnet"] = magnet
                        }));
                    }
                }
                catch { }
                return batch;
            }));
        }

        // 2) EZTV API by IMDb ID (uses configured mirror URL & filters cleanly to the requested season!)
        string cleanNum = eztvTvIdx.Count > 0 ? Regex.Match(imdbId ?? "", @"(\d{5,})").Groups[1].Value : "";
        if (!string.IsNullOrEmpty(cleanNum))
        {
            string ezBase = eztvTvIdx[0];
            string ezSep = ezBase.Contains('?') ? "&" : "?";
            sourceTasks.Add(Task.Run(async () =>
            {
                var batch = new List<(string Hash, JsonObject Item)>();
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    string raw = await Http.GetStringAsync($"{ezBase}{ezSep}imdb_id={cleanNum}&limit=60", cts.Token);
                    var torrents = JsonNode.Parse(raw)?["torrents"]?.AsArray();
                    if (torrents != null)
                    {
                        foreach (var t in torrents)
                        {
                            int tSeason = int.TryParse(t?["season"]?.ToString(), out int ts) ? ts : -1;
                            string name = t?["title"]?.GetValue<string>() ?? "";
                            if (tSeason != season && !Regex.IsMatch(name, $@"(?i)\b{sTag}\b")) continue;
                            string hash = t?["hash"]?.GetValue<string>() ?? "";
                            string rawMag = t?["magnet_url"]?.GetValue<string>() ?? (hash.Length >= 30 ? $"magnet:?xt=urn:btih:{hash}&dn={Uri.EscapeDataString(name)}" : "");
                            if (string.IsNullOrEmpty(rawMag)) continue;
                            string magnet = DownloadsTrackerService.BoostMagnetTrackers(rawMag, customTrackers);
                            int seeds = t?["seeds"]?.GetValue<int>() ?? 0;
                            long szBytes = long.TryParse(t?["size_bytes"]?.ToString(), out long sb) ? sb : 0;
                            bool isPack = !Regex.IsMatch(name, @"(?i)S\d{2}E\d{2}");
                            batch.Add((hash, new JsonObject
                            {
                                ["title"] = name,
                                ["source"] = "EZTV",
                                ["isSeasonPack"] = isPack,
                                ["isGerman"] = Regex.IsMatch(name, @"(?i)\b(german|deutsch|ger|dual)\b"),
                                ["quality"] = DetectQuality(name),
                                ["seeds"] = seeds,
                                ["sizeGb"] = Math.Round(szBytes / (1024.0 * 1024 * 1024), 2),
                                ["magnet"] = magnet
                            }));
                        }
                    }
                }
                catch { }
                return batch;
            }));
        }

        // 3) User-configured Torznab / Prowlarr / Jackett / Custom RSS XML feeds
        foreach (var tz in torznabTv)
        {
            var localTz = tz;
            sourceTasks.Add(Task.Run(async () =>
            {
                var batch = new List<(string Hash, JsonObject Item)>();
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    string sep = localTz.Url.Contains('?') ? "&" : "?";
                    string reqUrl = localTz.Kind.Equals("torznab", StringComparison.OrdinalIgnoreCase)
                        ? $"{localTz.Url.Trim()}{sep}t=search&q={Uri.EscapeDataString($"{title.Trim()} {sTag}")}" + (!string.IsNullOrWhiteSpace(localTz.ApiKey) ? $"&apikey={Uri.EscapeDataString(localTz.ApiKey.Trim())}" : "")
                        : localTz.Url.Trim().Replace("{q}", Uri.EscapeDataString($"{title.Trim()} {sTag}"));
                    string xml = await Http.GetStringAsync(reqUrl, cts.Token);
                    var doc = System.Xml.Linq.XDocument.Parse(xml);
                    foreach (var item in doc.Descendants("item").Take(25))
                    {
                        string name = item.Element("title")?.Value ?? "";
                        string link = item.Element("link")?.Value ?? item.Element("enclosure")?.Attribute("url")?.Value ?? "";
                        var magAttr = item.Descendants().FirstOrDefault(e => e.Name.LocalName == "attr" && (string?)e.Attribute("name") == "magneturl")?.Attribute("value")?.Value;
                        string rawMag = !string.IsNullOrWhiteSpace(magAttr) ? magAttr : (link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? link : "");
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(rawMag)) continue;
                        string magnet = DownloadsTrackerService.BoostMagnetTrackers(rawMag, customTrackers);
                        var hm = Regex.Match(magnet, @"(?i)btih:([a-f0-9]{32,40})");
                        string hash = hm.Success ? hm.Groups[1].Value : "";
                        int seeds = int.TryParse(item.Descendants().FirstOrDefault(e => e.Name.LocalName == "attr" && (string?)e.Attribute("name") == "seeders")?.Attribute("value")?.Value, out int sd) ? sd : 10;
                        long szBytes = long.TryParse(item.Element("size")?.Value ?? item.Element("enclosure")?.Attribute("length")?.Value, out long sb) ? sb : 0;
                        batch.Add((hash, new JsonObject
                        {
                            ["title"] = name,
                            ["source"] = string.IsNullOrWhiteSpace(localTz.Name) ? "Torznab" : localTz.Name,
                            ["isSeasonPack"] = !Regex.IsMatch(name, @"(?i)S\d{2}E\d{2}"),
                            ["isGerman"] = Regex.IsMatch(name, @"(?i)\b(german|deutsch|ger|dual)\b"),
                            ["quality"] = DetectQuality(name),
                            ["seeds"] = seeds,
                            ["sizeGb"] = Math.Round(szBytes / (1024.0 * 1024 * 1024), 2),
                            ["magnet"] = magnet
                        }));
                    }
                }
                catch { }
                return batch;
            }));
        }

        var batches = await Task.WhenAll(sourceTasks);
        foreach (var batch in batches)
        {
            foreach (var (hash, item) in batch)
            {
                if (hash.Length >= 30 && !seenHashes.Add(hash)) continue;
                results.Add(item);
            }
        }

        // Rank: Full Season Packs first -> German if preferred -> Seeders descending!
        bool preferDe = effectiveLang.Equals("de", StringComparison.OrdinalIgnoreCase);
        var sorted = results
            .OrderByDescending(r => r["isSeasonPack"]?.GetValue<bool>() == true ? 1 : 0)
            .ThenByDescending(r => preferDe && r["isGerman"]?.GetValue<bool>() == true ? 1 : 0)
            .ThenByDescending(r => r["seeds"]?.GetValue<int>() ?? 0)
            .Take(25)
            .ToList();

        return new
        {
            ok = true,
            title,
            season,
            seasonTag = sTag,
            saveTip = DefaultSeriesRoot,
            results = sorted
        };
    }

    // --- 1-CLICK DUBBED / DUAL-AUDIO MOVIE RELEASE FINDER (TR DUBLAJ / DUAL / GERMAN DL / MULTI) ---
    public async Task<object> SearchDubbedFilmReleasesAsync(string title, string? year = null, string? imdbId = null, string? preferredLang = null)
    {
        if (string.IsNullOrWhiteSpace(title))
            return new { ok = false, results = Array.Empty<object>(), message = "Missing film title." };

        string cleanTitle = Regex.Replace(title.Trim(), @"^\d{1,2}\s{2,}", "").Trim();
        string yr = (year ?? "").Trim();
        string lang = CinemaAndSystemService.NormalizeLangCode(string.IsNullOrWhiteSpace(preferredLang) ? "tr" : preferredLang);

        string[] langQueries = lang switch
        {
            "tr" => new[]
            {
                $"{cleanTitle} Türkçe Dublaj",
                $"{cleanTitle} TR Dublaj",
                $"{cleanTitle} DUAL TR",
                string.IsNullOrEmpty(yr) ? $"{cleanTitle} DUAL" : $"{cleanTitle} {yr} DUAL"
            },
            "de" => new[]
            {
                string.IsNullOrEmpty(yr) ? $"{cleanTitle} German" : $"{cleanTitle} {yr} German",
                $"{cleanTitle} German DL",
                $"{cleanTitle} Deutsch"
            },
            "fr" => new[]
            {
                string.IsNullOrEmpty(yr) ? $"{cleanTitle} MULTI VFF" : $"{cleanTitle} {yr} MULTI",
                $"{cleanTitle} TrueFrench",
                $"{cleanTitle} French"
            },
            "es" => new[]
            {
                string.IsNullOrEmpty(yr) ? $"{cleanTitle} Castellano" : $"{cleanTitle} {yr} Español",
                $"{cleanTitle} Dual Latino"
            },
            "it" => new[]
            {
                string.IsNullOrEmpty(yr) ? $"{cleanTitle} ITA" : $"{cleanTitle} {yr} ITA",
                $"{cleanTitle} Italian Dual"
            },
            "ru" => new[]
            {
                string.IsNullOrEmpty(yr) ? $"{cleanTitle} RUS" : $"{cleanTitle} {yr} RUS",
                $"{cleanTitle} Dubbed"
            },
            _ => new[]
            {
                string.IsNullOrEmpty(yr) ? $"{cleanTitle} Dual Audio" : $"{cleanTitle} {yr} Dual Audio",
                $"{cleanTitle} MULTI",
                $"{cleanTitle} Dubbed"
            }
        };

        string dubMatchPattern = lang switch
        {
            "tr" => @"(?i)(dublaj|türkçe|turkce|\btr\b|turkish|\btur\b|\bdual\b|\bmulti\b)",
            "de" => @"(?i)(\bgerman\b|\bdeutsch\b|\bger\b|\bdl\b|\bdual\b|\bmulti\b)",
            "fr" => @"(?i)(\bfrench\b|\bvff\b|\bvfq\b|truefrench|\bmulti\b|\bdual\b)",
            "es" => @"(?i)(castellano|español|espanol|latino|spanish|\bdual\b|\bmulti\b)",
            "it" => @"(?i)(\bita\b|italian|italiano|\bdual\b|\bmulti\b)",
            "ru" => @"(?i)(\brus\b|russian|дубляж|\bdual\b|\bmulti\b)",
            _ => @"(?i)(\bdual\b|\bmulti\b|dubbed|dublaj)"
        };

        var customSnap = _userCustom?.GetRawStateSnapshot();
        var customTrackers = customSnap?.CustomTrackers;
        var apibayMovieIdx = (customSnap?.MediaIndexers ?? new List<CustomMediaIndexerEntry>())
            .Where(x => x.Enabled && x.Kind.Equals("apibay", StringComparison.OrdinalIgnoreCase) && (x.Domain is "film" or "movies" or "both" or "tv") && !string.IsNullOrWhiteSpace(x.Url))
            .Select(x => x.Url.Trim())
            .ToList();
        if (apibayMovieIdx.Count == 0) apibayMovieIdx.Add("https://apibay.org/q.php");

        var torznabMovie = (customSnap?.MediaIndexers ?? new List<CustomMediaIndexerEntry>())
            .Where(x => x.Enabled && (x.Kind.Equals("torznab", StringComparison.OrdinalIgnoreCase) || x.Kind.Equals("custom_rss", StringComparison.OrdinalIgnoreCase)) && !string.IsNullOrWhiteSpace(x.Url))
            .ToList();

        var tasks = new List<Task<List<(string Hash, JsonObject Item)>>>();
        string abBase = apibayMovieIdx[0];
        string abSep = abBase.Contains('?') ? "&" : "?";

        foreach (var q in langQueries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string localQ = q;
            tasks.Add(Task.Run(async () =>
            {
                var batch = new List<(string Hash, JsonObject Item)>();
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    string raw = await Http.GetStringAsync($"{abBase}{abSep}q={Uri.EscapeDataString(localQ)}&cat=200", cts.Token);
                    var arr = JsonNode.Parse(raw)?.AsArray();
                    if (arr == null) return batch;
                    foreach (var it in arr.Take(20))
                    {
                        string name = it?["name"]?.GetValue<string>() ?? "";
                        string hash = it?["info_hash"]?.GetValue<string>() ?? "";
                        if (hash.Length < 30 || name.StartsWith("No results", StringComparison.OrdinalIgnoreCase)) continue;
                        if (Regex.IsMatch(name, @"(?i)\bS\d{2}E\d{2}\b")) continue;
                        int seeds = int.TryParse(it?["seeders"]?.ToString(), out int sd) ? sd : 0;
                        long szBytes = long.TryParse(it?["size"]?.ToString(), out long sb) ? sb : 0;
                        bool isDubMatch = Regex.IsMatch(name, dubMatchPattern);
                        batch.Add((hash, new JsonObject
                        {
                            ["title"] = name,
                            ["source"] = "Apibay Cinema",
                            ["isDubMatch"] = isDubMatch,
                            ["lang"] = lang.ToUpperInvariant(),
                            ["quality"] = DetectQuality(name),
                            ["seeds"] = seeds,
                            ["sizeGb"] = Math.Round(szBytes / (1024.0 * 1024 * 1024), 2),
                            ["magnet"] = BuildMagnet(hash, name)
                        }));
                    }
                }
                catch { }
                return batch;
            }));
        }

        foreach (var tz in torznabMovie)
        {
            var localTz = tz;
            string q0 = langQueries[0];
            tasks.Add(Task.Run(async () =>
            {
                var batch = new List<(string Hash, JsonObject Item)>();
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                    string sep = localTz.Url.Contains('?') ? "&" : "?";
                    string reqUrl = localTz.Kind.Equals("torznab", StringComparison.OrdinalIgnoreCase)
                        ? $"{localTz.Url.Trim()}{sep}t=search&q={Uri.EscapeDataString(q0)}" + (!string.IsNullOrWhiteSpace(localTz.ApiKey) ? $"&apikey={Uri.EscapeDataString(localTz.ApiKey.Trim())}" : "")
                        : localTz.Url.Trim().Replace("{q}", Uri.EscapeDataString(q0));
                    string xml = await Http.GetStringAsync(reqUrl, cts.Token);
                    var doc = System.Xml.Linq.XDocument.Parse(xml);
                    foreach (var item in doc.Descendants("item").Take(20))
                    {
                        string name = item.Element("title")?.Value ?? "";
                        string link = item.Element("link")?.Value ?? item.Element("enclosure")?.Attribute("url")?.Value ?? "";
                        var magAttr = item.Descendants().FirstOrDefault(e => e.Name.LocalName == "attr" && (string?)e.Attribute("name") == "magneturl")?.Attribute("value")?.Value;
                        string rawMag = !string.IsNullOrWhiteSpace(magAttr) ? magAttr : (link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? link : "");
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(rawMag)) continue;
                        string magnet = DownloadsTrackerService.BoostMagnetTrackers(rawMag, customTrackers);
                        var hm = Regex.Match(magnet, @"(?i)btih:([a-f0-9]{32,40})");
                        string hash = hm.Success ? hm.Groups[1].Value : "";
                        int seeds = int.TryParse(item.Descendants().FirstOrDefault(e => e.Name.LocalName == "attr" && (string?)e.Attribute("name") == "seeders")?.Attribute("value")?.Value, out int sd) ? sd : 5;
                        long szBytes = long.TryParse(item.Element("size")?.Value ?? item.Element("enclosure")?.Attribute("length")?.Value, out long sb) ? sb : 0;
                        batch.Add((hash, new JsonObject
                        {
                            ["title"] = name,
                            ["source"] = string.IsNullOrWhiteSpace(localTz.Name) ? "Torznab" : localTz.Name,
                            ["isDubMatch"] = Regex.IsMatch(name, dubMatchPattern),
                            ["lang"] = lang.ToUpperInvariant(),
                            ["quality"] = DetectQuality(name),
                            ["seeds"] = seeds,
                            ["sizeGb"] = Math.Round(szBytes / (1024.0 * 1024 * 1024), 2),
                            ["magnet"] = magnet
                        }));
                    }
                }
                catch { }
                return batch;
            }));
        }

        var batches = await Task.WhenAll(tasks);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<JsonObject>();
        foreach (var b in batches)
        {
            foreach (var (hash, item) in b)
            {
                if (hash.Length >= 30 && !seen.Add(hash)) continue;
                merged.Add(item);
            }
        }

        var sortedDubs = merged
            .OrderByDescending(r => r["isDubMatch"]?.GetValue<bool>() == true ? 1 : 0)
            .ThenByDescending(r => r["seeds"]?.GetValue<int>() ?? 0)
            .Take(20)
            .ToList();

        return new
        {
            ok = true,
            title = cleanTitle,
            lang = lang.ToUpperInvariant(),
            results = sortedDubs,
            message = sortedDubs.Count > 0
                ? $"Found {sortedDubs.Count} release(s) for '{cleanTitle}' ({lang.ToUpperInvariant()} Dub / Dual-Audio)."
                : $"No {lang.ToUpperInvariant()} dubbed torrent releases found on active public indexers — attach any local .AC3/.AAC/.MP3/.MKA dubbing file above or add a Torznab indexer in Customization Studio."
        };
    }

    private static readonly SemaphoreSlim TvMazePoolLock = new(1, 1);
    private static List<JsonObject>? _tvMazeBrowsePool;
    private static int _tvMazeMaxLoadedPage = -1;
    private static DateTime _tvMazePoolLoadedUtc = DateTime.MinValue;

    private static async Task<List<JsonObject>> EnsureTvMazeBrowsePoolAsync(int minPagesNeeded = 4)
    {
        minPagesNeeded = Math.Clamp(minPagesNeeded, 4, 12);
        bool expired = (DateTime.UtcNow - _tvMazePoolLoadedUtc) > TimeSpan.FromHours(6);
        if (!expired && _tvMazeBrowsePool is { Count: > 0 } && (_tvMazeMaxLoadedPage + 1) >= minPagesNeeded)
            return _tvMazeBrowsePool;

        await TvMazePoolLock.WaitAsync();
        try
        {
            expired = (DateTime.UtcNow - _tvMazePoolLoadedUtc) > TimeSpan.FromHours(6);
            if (expired || _tvMazeBrowsePool == null)
            {
                _tvMazeBrowsePool = new List<JsonObject>();
                _tvMazeMaxLoadedPage = -1;
            }
            if ((_tvMazeMaxLoadedPage + 1) >= minPagesNeeded)
                return _tvMazeBrowsePool;

            int startPage = _tvMazeMaxLoadedPage + 1;
            var pageIndices = Enumerable.Range(startPage, minPagesNeeded - startPage).ToArray();
            var fetchedPages = await Task.WhenAll(pageIndices.Select(async p =>
            {
                try
                {
                    string raw = await Http.GetStringAsync($"https://api.tvmaze.com/shows?page={p}");
                    return (Page: p, Arr: JsonNode.Parse(raw)?.AsArray());
                }
                catch
                {
                    return (Page: p, Arr: (JsonArray?)null);
                }
            }));

            var seenIds = _tvMazeBrowsePool.Select(s => s["id"]?.GetValue<int>() ?? 0).Where(id => id > 0).ToHashSet();
            foreach (var fp in fetchedPages.OrderBy(x => x.Page))
            {
                if (fp.Arr == null) continue;
                foreach (var it in fp.Arr)
                {
                    if (it is JsonObject sh)
                    {
                        int id = sh["id"]?.GetValue<int>() ?? 0;
                        if (id <= 0 || seenIds.Add(id))
                            _tvMazeBrowsePool.Add(sh);
                    }
                }
                if (fp.Page > _tvMazeMaxLoadedPage) _tvMazeMaxLoadedPage = fp.Page;
            }
            _tvMazePoolLoadedUtc = DateTime.UtcNow;
            return _tvMazeBrowsePool;
        }
        finally
        {
            TvMazePoolLock.Release();
        }
    }

    public async Task<object> DiscoverTvShowsAsync(
        string query,
        string genre = "all",
        double minRating = 0.0,
        string status = "all",
        int page = 1,
        int limit = 60,
        string sortBy = "rating",
        string orderBy = "desc",
        int minYear = 0,
        int maxYear = 0,
        string language = "",
        string network = "")
    {
        page = Math.Max(1, page);
        limit = Math.Clamp(limit, 12, 72);
        string normSort = (sortBy ?? "rating").Trim().ToLowerInvariant();
        if (normSort == "year_asc")
        {
            normSort = "year";
            orderBy = "asc";
        }
        else if (normSort == "default")
        {
            normSort = string.IsNullOrWhiteSpace(query) ? "rating" : "relevance";
        }
        bool isAsc = string.Equals(orderBy, "asc", StringComparison.OrdinalIgnoreCase);

        HashSet<int> trackedMz;
        HashSet<string> trackedTitles;
        lock (_lock)
        {
            trackedMz = _tracked.Where(x => x.TvMazeId > 0).Select(x => x.TvMazeId).ToHashSet();
            trackedTitles = _tracked.Select(x => Regex.Replace(x.Title.ToLowerInvariant(), @"[^a-z0-9]", "")).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var rawShows = new List<JsonObject>();
            if (!string.IsNullOrWhiteSpace(query))
            {
                string raw = await Http.GetStringAsync($"https://api.tvmaze.com/search/shows?q={Uri.EscapeDataString(query.Trim())}");
                var arr = JsonNode.Parse(raw)?.AsArray();
                if (arr != null)
                {
                    foreach (var it in arr)
                        if (it?["show"] is JsonObject sh) rawShows.Add(sh);
                }
            }
            else
            {
                // Multi-page cached TVMaze browse pool (~2,000+ shows initially across 1948..2026, expanding automatically up to 60 pages / 15,000+ shows)
                int basePages = normSort is "year" or "title" ? 12 : 8;
                int neededPages = Math.Clamp(basePages + (page - 1) / 2, basePages, 60);
                rawShows = await EnsureTvMazeBrowsePoolAsync(neededPages);
            }

            List<(int TvMazeId, string Title, string Year, int YearNum, string ImdbId, double Rating, string ShowStatus, string PosterUrl, List<string> Genres, string Summary, bool AlreadyTracked, int Weight, string Language, string Network, int RuntimeMin, int OrderIdx)> BuildItems(bool applyStrict)
            {
                var acc = new List<(int, string, string, int, string, double, string, string, List<string>, string, bool, int, string, string, int, int)>();
                int idx = 0;
                foreach (var sh in rawShows)
                {
                    int mzId = sh["id"]?.GetValue<int>() ?? 0;
                    string title = (sh["name"]?.GetValue<string>() ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    string prem = sh["premiered"]?.GetValue<string>() ?? "";
                    string yr = prem.Length >= 4 ? prem[..4] : "";
                    int yrNum = yr.Length == 4 && int.TryParse(yr, out int py) ? py : 0;
                    string imdbId = sh["externals"]?["imdb"]?.GetValue<string>() ?? "";
                    double rating = sh["rating"]?["average"]?.GetValue<double>() ?? 0.0;
                    string st = sh["status"]?.GetValue<string>() ?? "";
                    int weight = sh["weight"]?.GetValue<int>() ?? 0;
                    string lang = sh["language"]?.GetValue<string>() ?? "";
                    string net = sh["network"]?["name"]?.GetValue<string>() ?? sh["webChannel"]?["name"]?.GetValue<string>() ?? "";
                    int rt = sh["averageRuntime"]?.GetValue<int>() ?? sh["runtime"]?.GetValue<int>() ?? 0;
                    string poster = sh["image"]?["medium"]?.GetValue<string>() ?? sh["image"]?["original"]?.GetValue<string>() ?? "";
                    var genres = sh["genres"]?.AsArray()?.Select(g => g?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new();

                    if (applyStrict)
                    {
                        if (minRating > 0 && rating < minRating) continue;
                        if (!string.IsNullOrWhiteSpace(genre) && !genre.Equals("all", StringComparison.OrdinalIgnoreCase) && !genres.Contains(genre, StringComparer.OrdinalIgnoreCase)) continue;
                        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase) && !st.Equals(status, StringComparison.OrdinalIgnoreCase)) continue;
                        if (minYear > 0 && (yrNum <= 0 || yrNum < minYear)) continue;
                        if (maxYear > 0 && (yrNum <= 0 || yrNum > maxYear)) continue;
                        if (!string.IsNullOrWhiteSpace(language) && !lang.Contains(language.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.IsNullOrWhiteSpace(network) && !net.Contains(network.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                    }

                    string norm = Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]", "");
                    bool tracked = (mzId > 0 && trackedMz.Contains(mzId)) || trackedTitles.Contains(norm);
                    acc.Add((mzId, title, yr, yrNum, imdbId, rating, st, poster, genres, StripHtml(sh["summary"]?.GetValue<string>() ?? ""), tracked, weight, lang, net, rt, idx++));
                }
                return acc;
            }

            var items = BuildItems(applyStrict: true);
            bool autoRelaxed = false;
            string relaxedNote = "";
            if (!string.IsNullOrWhiteSpace(query) && items.Count == 0 && rawShows.Count > 0)
            {
                items = BuildItems(applyStrict: false);
                if (items.Count > 0)
                {
                    autoRelaxed = true;
                    relaxedNote = $"No match under active filters for '{query.Trim()}' — auto-expanded to all shows ({items.Count} found).";
                }
            }

            var enrichedAll = items.Select(x =>
            {
                var cached = _metaEnrich?.GetTvImdbEntry(x.ImdbId, x.TvMazeId);
                var synth = new TrackedTvSeries { Title = x.Title, Year = x.Year, ImdbId = x.ImdbId, TvMazeId = x.TvMazeId, Rating = x.Rating, Genres = x.Genres };
                var tvScore = _coupleTaste != null ? _coupleTaste.ScoreTvSeries(synth, cached) : (CouplePct: 70, WifePct: 70, HusbandPct: 70, Reasons: new List<string>());
                double imdbRating = cached?["rating"]?.GetValue<double>() ?? 0.0;
                int imdbVotes = cached?["votes"]?.GetValue<int>() ?? 0;
                int mcScore = cached?["metacriticScore"]?.GetValue<int>() ?? 0;
                double effRating = imdbRating > 0 ? imdbRating : x.Rating;
                double effVotes = imdbVotes > 0 ? imdbVotes : Math.Max(150, x.Weight * 200);
                const double bayesM = 4000.0;
                double bayes = effRating > 0 ? (effVotes / (effVotes + bayesM)) * effRating + (bayesM / (effVotes + bayesM)) * 7.2 : 0.0;
                return (
                    Raw: x,
                    Cached: cached,
                    TvScore: tvScore,
                    ImdbRating: imdbRating,
                    ImdbVotes: imdbVotes,
                    McScore: mcScore,
                    EffRating: effRating,
                    Bayes: bayes
                );
            }).ToList();

            var sortedAll = normSort switch
            {
                "year" => (isAsc
                    ? enrichedAll.OrderBy(e => e.Raw.YearNum <= 0 ? 1 : 0).ThenBy(e => e.Raw.YearNum).ThenByDescending(e => e.EffRating)
                    : enrichedAll.OrderBy(e => e.Raw.YearNum <= 0 ? 1 : 0).ThenByDescending(e => e.Raw.YearNum).ThenByDescending(e => e.EffRating)).ToList(),
                "title" => (isAsc
                    ? enrichedAll.OrderBy(e => e.Raw.Title, StringComparer.OrdinalIgnoreCase)
                    : enrichedAll.OrderByDescending(e => e.Raw.Title, StringComparer.OrdinalIgnoreCase)).ToList(),
                "runtime" => (isAsc
                    ? enrichedAll.OrderBy(e => e.Raw.RuntimeMin <= 0 ? 1 : 0).ThenBy(e => e.Raw.RuntimeMin)
                    : enrichedAll.OrderBy(e => e.Raw.RuntimeMin <= 0 ? 1 : 0).ThenByDescending(e => e.Raw.RuntimeMin)).ToList(),
                "popularity" or "weight" => (isAsc
                    ? enrichedAll.OrderBy(e => e.Raw.Weight <= 0 ? 1 : 0).ThenBy(e => e.Raw.Weight)
                    : enrichedAll.OrderByDescending(e => e.Raw.Weight).ThenByDescending(e => e.EffRating)).ToList(),
                "match" or "couple" => (isAsc
                    ? enrichedAll.OrderBy(e => e.TvScore.CouplePct)
                    : enrichedAll.OrderByDescending(e => e.TvScore.CouplePct).ThenByDescending(e => e.EffRating)).ToList(),
                "wife" => (isAsc
                    ? enrichedAll.OrderBy(e => e.TvScore.WifePct)
                    : enrichedAll.OrderByDescending(e => e.TvScore.WifePct)).ToList(),
                "husband" => (isAsc
                    ? enrichedAll.OrderBy(e => e.TvScore.HusbandPct)
                    : enrichedAll.OrderByDescending(e => e.TvScore.HusbandPct)).ToList(),
                "bayesian" => (isAsc
                    ? enrichedAll.OrderBy(e => e.Bayes <= 0 ? 1 : 0).ThenBy(e => e.Bayes)
                    : enrichedAll.OrderBy(e => e.Bayes <= 0 ? 1 : 0).ThenByDescending(e => e.Bayes)).ToList(),
                "metacritic" => (isAsc
                    ? enrichedAll.OrderBy(e => e.McScore <= 0 ? 1 : 0).ThenBy(e => e.McScore)
                    : enrichedAll.OrderBy(e => e.McScore <= 0 ? 1 : 0).ThenByDescending(e => e.McScore).ThenByDescending(e => e.EffRating)).ToList(),
                "relevance" => (isAsc
                    ? enrichedAll.OrderByDescending(e => e.Raw.OrderIdx)
                    : enrichedAll.OrderBy(e => e.Raw.OrderIdx)).ToList(),
                _ => (!string.IsNullOrWhiteSpace(query) && normSort == "rating" && !isAsc
                    ? enrichedAll.OrderBy(e => e.Raw.OrderIdx).ToList()
                    : (isAsc
                        ? enrichedAll.OrderBy(e => e.EffRating <= 0 ? 1 : 0).ThenBy(e => e.EffRating).ThenByDescending(e => e.Raw.Weight)
                        : enrichedAll.OrderBy(e => e.EffRating <= 0 ? 1 : 0).ThenByDescending(e => e.EffRating).ThenByDescending(e => e.Raw.Weight)).ToList())
            };

            int total = sortedAll.Count;
            int skipCount = string.IsNullOrWhiteSpace(query) ? (page - 1) * limit : 0;
            var paged = string.IsNullOrWhiteSpace(query) ? sortedAll.Skip(skipCount).Take(limit).ToList() : sortedAll;

            return new
            {
                ok = true,
                page,
                limit,
                sort = normSort,
                order = isAsc ? "asc" : "desc",
                totalCount = total,
                hasMore = string.IsNullOrWhiteSpace(query) && ((skipCount + paged.Count) < total || (_tvMazeMaxLoadedPage < 59 && paged.Count >= limit)),
                autoRelaxed,
                relaxedNote,
                items = paged.Select(e =>
                {
                    var x = e.Raw;
                    var cached = e.Cached;
                    var tvScore = e.TvScore;
                    return new
                    {
                        tvMazeId = x.TvMazeId,
                        title = x.Title,
                        year = x.Year,
                        imdbId = x.ImdbId,
                        imdbUrl = !string.IsNullOrEmpty(x.ImdbId) ? $"https://www.imdb.com/title/{x.ImdbId}/" : "",
                        rating = e.EffRating,
                        imdbRating = e.ImdbRating,
                        imdbVotes = e.ImdbVotes,
                        metacriticScore = e.McScore,
                        weight = x.Weight,
                        showStatus = x.ShowStatus,
                        posterUrl = x.PosterUrl,
                        genres = x.Genres,
                        summary = x.Summary,
                        language = x.Language,
                        network = cached?["network"]?.GetValue<string>() is string cn && cn.Length > 0 ? cn : x.Network,
                        runtimeMin = x.RuntimeMin,
                        certificate = cached?["certificate"]?.GetValue<string>() ?? "",
                        fsk = cached?["fsk"]?.GetValue<string>() ?? "",
                        bbfc = cached?["bbfc"]?.GetValue<string>() ?? "",
                        hydrated = cached?["enrichedV2"]?.GetValue<bool>() == true,
                        parentsGuide = cached?["parentsGuide"]?.DeepClone() as JsonObject ?? new JsonObject(),
                        keywords = cached?["keywords"]?.DeepClone() as JsonArray ?? new JsonArray(),
                        countries = cached?["countries"]?.DeepClone() as JsonArray ?? new JsonArray(),
                        languages = cached?["languages"]?.DeepClone() as JsonArray ?? new JsonArray(),
                        studios = cached?["studios"]?.DeepClone() as JsonArray ?? new JsonArray(),
                        matchPct = tvScore.CouplePct,
                        coupleMatchPct = tvScore.CouplePct,
                        wifeMatchPct = tvScore.WifePct,
                        husbandMatchPct = tvScore.HusbandPct,
                        matchReasons = tvScore.Reasons,
                        alreadyTracked = x.AlreadyTracked
                    };
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"TV discovery failed: {ex.Message}", items = Array.Empty<object>() };
        }
    }

    public object LaunchMagnet(string magnet, string? label = null)
    {
        if (string.IsNullOrWhiteSpace(magnet) || !magnet.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = "Invalid magnet link." };
        if (!DownloadsTrackerService.IsProtocolHandlerRegistered("magnet"))
        {
            return new
            {
                ok = false,
                missingHandler = true,
                message = "No magnet/torrent client is registered on Windows — copy the link, install qBittorrent in Companion Setup Hub, or use Hydra Neo."
            };
        }
        try
        {
            string? srRoot = Path.GetPathRoot(DefaultSeriesRoot);
            if (!Directory.Exists(DefaultSeriesRoot) && !string.IsNullOrEmpty(srRoot) && Directory.Exists(srRoot))
                Directory.CreateDirectory(DefaultSeriesRoot);
        }
        catch { }
        _runner.LaunchDetached(magnet);
        _runner.Log("Season Download", $"Sent magnet to torrent client: {label ?? magnet[..Math.Min(60, magnet.Length)]}");
        return new { ok = true, message = $"Handed '{label ?? "Season Pack"}' magnet to your default torrent client (save under {DefaultSeriesRoot} to auto-appear)." };
    }

    private string BuildMagnet(string hash, string name)
    {
        var trackers = _userCustom?.GetRawStateSnapshot().CustomTrackers;
        return DownloadsTrackerService.BoostMagnetTrackers(
            $"magnet:?xt=urn:btih:{hash}&dn={Uri.EscapeDataString(name)}",
            trackers);
    }

    private static string DetectQuality(string name)
    {
        if (Regex.IsMatch(name, @"(?i)2160p|4k|uhd")) return "4K UHD";
        if (Regex.IsMatch(name, @"(?i)1080p")) return "1080p";
        if (Regex.IsMatch(name, @"(?i)720p")) return "720p";
        return "HD/SD";
    }

    private static string StripHtml(string html) =>
        Regex.Replace(System.Net.WebUtility.HtmlDecode(Regex.Replace(html ?? "", @"<[^>]+>", "")), @"\s+", " ").Trim();
}
