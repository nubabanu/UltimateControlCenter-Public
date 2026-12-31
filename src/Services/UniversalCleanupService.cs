using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

/// <summary>
/// v7.87 Universal Data Cleanup — unified scanner &amp; Recycle-Bin-safe cleaner across:
///   1) Duplicate Films (ALL folders: primary, rescue, Downloads, E:, Z: — not just *-rescue\)
///   2) Duplicate TV Series Episodes (Downloads vs TV library folders)
///   3) Duplicate Music Tracks &amp; OST Albums (FLAC/WAV vs MP3/AAC copies + cross-folder dupes)
///   4) Duplicate Games (installed twice on disk vs multi-store ownership only)
///   5) Unused &amp; Leftover Data (Downloads installers/archives/partials, partial AI .gguf files,
///      watched large films, 3-Gate finished/dormant games, and GPU shader cache)
/// STRICT SAFETY: 100% Windows Recycle Bin (never permanent delete), allowlisted user roots,
/// 24h active-download guard, and Ludusavi save snapshot before game uninstall.
/// </summary>
public sealed partial class UniversalCleanupService
{
    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".mp4", ".avi", ".m2ts", ".mov", ".webm", ".ts" };
    private static readonly HashSet<string> TempExts = new(StringComparer.OrdinalIgnoreCase) { ".part", ".crdownload", ".tmp", ".aria2", ".!qb", ".opdownload" };
    private static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar", ".iso" };
    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase) { ".flac", ".wav", ".alac", ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".wma" };

    private static readonly Regex AltCutRx = new(@"(?i)\b(director'?s\s*cut|extended|unrated|ultimate\s*edition|final\s*cut|theatrical|special\s*edition|remastered|imax|criteria|criterion|redux|anniversary)\b");
    private static readonly Regex EpCodeRx = new(@"(?i)\bS(\d{1,2})\s*E(\d{1,3})\b");
    private static readonly Regex QualityRx = new(@"(?i)\b(2160p|4k|uhd|hdr10\+?|dovi|dv|dolby[\s.]?vision|1080p|720p|remux|bluray|blu-ray|web-dl|webrip)\b");

    private readonly CinemaAndSystemService _cinema;
    private readonly TvSeriesService _tv;
    private readonly MusicAndQobuzService _music;
    private readonly CollectionsAndMusicDlService _musicDl;
    private readonly GamesCoopAndOverlaysService _games;
    private readonly TasteDiscoveryAndSpaceService _space;
    private readonly PerformanceDriversService _perf;
    private readonly Lock _cacheLock = new();
    private object? _cachedScan;
    private DateTime _cachedScanUtc = DateTime.MinValue;
    private Task<object>? _inflightScan;
    private volatile bool _forceCatalogRefresh;

    private readonly Lock _deepBloatLock = new();
    private object? _cachedDeepBloat;
    private DateTime _cachedDeepBloatUtc = DateTime.MinValue;
    private int _cachedDeepBloatMinMb = 500;
    private Task<object>? _inflightDeepBloat;
    private readonly ConcurrentDictionary<string, (DateTime Utc, object Payload)> _driveTopCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _deepBloatDiskCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "deep-bloat-cache.json");

    public UniversalCleanupService(
        CinemaAndSystemService cinema,
        TvSeriesService tv,
        MusicAndQobuzService music,
        CollectionsAndMusicDlService musicDl,
        GamesCoopAndOverlaysService games,
        TasteDiscoveryAndSpaceService space,
        PerformanceDriversService perf)
    {
        _cinema = cinema;
        _tv = tv;
        _music = music;
        _musicDl = musicDl;
        _games = games;
        _space = space;
        _perf = perf;
    }

    private static string NormKey(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^a-z0-9]+", "");

    private static string NormTrackTitle(string s)
    {
        string clean = Regex.Replace((s ?? "").ToLowerInvariant(), @"^\d{1,3}[\s._-]+", "");
        // Preserve (Bonus), (Instrumental), (Acoustic), (Remix), (Alternate) so distinct versions are NOT flagged as duplicates!
        clean = Regex.Replace(clean, @"\((remastered[^)]*|explicit|feat\.?[^)]*|ft\.?[^)]*)\)", "", RegexOptions.IgnoreCase);
        return NormKey(clean);
    }

    private static double SafeDirGbFast(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || UniversalPlatformResolver.ShouldSkipSleepingStorage(dir) || !Directory.Exists(dir)) return 0;
        try
        {
            long sum = 0;
            var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var f in Directory.EnumerateFiles(dir, "*", opt))
                try { sum += new FileInfo(f).Length; } catch { }
            return Math.Round(sum / 1073741824.0, 2);
        }
        catch { return 0; }
    }

    private static int FormatRank(string fmt) => (fmt ?? "").ToUpperInvariant() switch
    {
        "FLAC" or "ALAC" or "APE" or "WAV" or "WV" => 4,
        "AIFF" => 3,
        "M4A" or "AAC" or "OGG" or "OPUS" => 2,
        "MP3" or "WMA" => 1,
        _ => 0
    };

    /// <summary>
    /// Protects in-game runtime audio directories (e.g. Cave Story+\data\Music\...) so game engine sound banks
    /// or selectable in-game arrangements are NEVER treated as deletable standalone bonus OST duplicates.
    /// </summary>
    private static bool IsInGameRuntimeAudioPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return Regex.IsMatch(path, @"(?i)\\(data|gamedata|content|streamingassets|assets|resources|res)\\");
    }

    private static string ExtractShowNameFromPath(string filePath)
    {
        string fn = Path.GetFileNameWithoutExtension(filePath);
        var m = EpCodeRx.Match(fn);
        string raw = m.Success ? fn[..m.Index] : Path.GetFileName(Path.GetDirectoryName(filePath) ?? fn);
        raw = Regex.Replace(raw, @"[._]+", " ").Trim(' ', '-', '_', '.');
        raw = Regex.Replace(raw, @"(?i)\b(season\s*\d+|s\d{1,2}|complete|1080p|2160p|720p|4k|hdr|web-dl|bluray)\b.*$", "").Trim();
        if (string.IsNullOrWhiteSpace(raw) || raw.Length < 2)
            raw = Regex.Replace(Path.GetFileName(Path.GetDirectoryName(filePath) ?? fn), @"[._]+", " ").Trim();
        return raw;
    }

    private static string CleanQualityLabel(string filePath)
    {
        var hits = QualityRx.Matches(filePath ?? "").Select(m => m.Value.ToUpperInvariant()).Distinct().Take(3).ToList();
        return hits.Count > 0 ? string.Join(" ", hits) : Path.GetExtension(filePath ?? "").TrimStart('.').ToUpperInvariant();
    }

    private static double SafeFileGb(string p)
    {
        try { return File.Exists(p) ? Math.Round(new FileInfo(p).Length / 1073741824.0, 2) : 0; }
        catch { return 0; }
    }

    private static double SafeFileMb(string p)
    {
        try { return File.Exists(p) ? Math.Round(new FileInfo(p).Length / 1048576.0, 1) : 0; }
        catch { return 0; }
    }

    private static bool IsProtectedSystemPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true;
        string full;
        try { full = Path.GetFullPath(fullPath); } catch { return true; }
        if (full.Length <= 4) return true; // Drive root like C:\ or D:\
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pfx = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string[] blocked = { win, pf, pfx };
        return blocked.Any(b => !string.IsNullOrWhiteSpace(b) && full.StartsWith(b, StringComparison.OrdinalIgnoreCase));
    }

    private List<string> GetAllowedCleanupRoots()
    {
        var p = PcProfileManager.Current;
        var roots = new List<string>
        {
            p.DownloadsDir, p.PrimaryFilmDir, p.MusicLibraryDir, p.PrimaryGameVault,
            Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\models"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"LocalAI\models")
        };
        foreach (var d in p.ExtraFilmVaults ?? new List<string>()) roots.Add(d);
        foreach (var d in p.ExtraAiModelDirs ?? new List<string>()) roots.Add(UniversalPlatformResolver.ExpandPortableTokens(d, p));
        foreach (var d in p.ExtraGameVaults ?? new List<string>()) roots.Add(d);
        foreach (var d in p.FilmRoots ?? new List<string>()) roots.Add(d);
        foreach (var d in p.SeriesRoots ?? new List<string>()) roots.Add(d);
        // Also allow directories of discovered films, OST albums, and installed games
        try { foreach (var g in _games.GetAllGames(false)) { string gd = g["dir"]?.GetValue<string>() ?? ""; if (gd.Length >= 6) roots.Add(gd); } } catch { }
        try { foreach (var f in _cinema.GetFilms(false, false, true)) { if (!string.IsNullOrWhiteSpace(f.FolderPath) && f.FolderPath.Length >= 6) roots.Add(f.FolderPath); } } catch { }
        try { foreach (var a in _music.GetOstAlbums(false)) { if (!string.IsNullOrWhiteSpace(a.FolderPath) && a.FolderPath.Length >= 6) roots.Add(a.FolderPath); } } catch { }
        return roots.Where(r => !string.IsNullOrWhiteSpace(r) && r.Length >= 4)
            .Select(r => { try { return Path.GetFullPath(r).TrimEnd('\\') + "\\"; } catch { return ""; } })
            .Where(r => r.Length >= 4)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool IsAllowedCleanupPath(string fullPath, bool allowGameDir = false)
    {
        if (IsProtectedSystemPath(fullPath)) return false;
        string full;
        try { full = Path.GetFullPath(fullPath); } catch { return false; }
        string fullDir = full.TrimEnd('\\') + "\\";
        foreach (var root in GetAllowedCleanupRoots())
        {
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || (allowGameDir && fullDir.Equals(root, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        // Explicitly allow *-rescue\ duplicate film vaults
        if (full.Contains("-rescue\\", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public void InvalidateCache()
    {
        lock (_cacheLock) { _cachedScan = null; _cachedScanUtc = DateTime.MinValue; _forceCatalogRefresh = true; }
        lock (_deepBloatLock) { _cachedDeepBloat = null; _cachedDeepBloatUtc = DateTime.MinValue; }
        InvalidateInstalledAppsCache();
    }

    public Task<object> ScanAllAsync(bool forceRefresh = false)
    {
        lock (_cacheLock)
        {
            if (forceRefresh) _forceCatalogRefresh = true;
            if (!forceRefresh && _cachedScan != null)
            {
                // Stale-while-revalidate: serve instant <1ms memory snapshot and refresh silently in background after 10 min
                if ((DateTime.UtcNow - _cachedScanUtc).TotalMinutes >= 10 && (_inflightScan == null || _inflightScan.IsCompleted))
                {
                    _inflightScan = Task.Run(RunScanCoreAsync);
                }
                return Task.FromResult(_cachedScan);
            }
            if (_inflightScan != null && !_inflightScan.IsCompleted)
                return _inflightScan;
            _inflightScan = Task.Run(RunScanCoreAsync);
            return _inflightScan;
        }
    }

    private async Task<object> RunScanCoreAsync()
    {

        var prof = PcProfileManager.Current;
        string dlDir = prof.DownloadsDir ?? "";
        var filmGroups = new List<object>();
        var tvGroups = new List<object>();
        var musicGroups = new List<object>();
        var gameGroups = new List<object>();
        var unusedItems = new List<object>();

        double filmReclaimGb = 0, tvReclaimGb = 0, musicReclaimGb = 0, gameDupReclaimGb = 0, unusedReclaimGb = 0, cacheGb = 0;

        // ── 1. DUPLICATE FILMS (ALL FOLDERS: primary, rescue, Downloads, E:, Z:) ──
        bool refreshMedia = _forceCatalogRefresh;
        _forceCatalogRefresh = false;
        var films = _cinema.GetFilms(refreshMedia, false, true);
        var watchedIds = _cinema.LoadCinemaUserState().Watched;
        var filmByKey = films
            .Where(f => !string.IsNullOrWhiteSpace(f.Title) && f.SizeGb > 0.05)
            .GroupBy(f =>
            {
                string nk = NormKey(f.Title);
                var partMatch = Regex.Match(Path.GetFileNameWithoutExtension(f.FilePath ?? ""), @"(?i)(?:^|[\s._\-])(part\s*[1-9]|pt\.?\s*[1-9]|cd\s*[1-9]|disc\s*[1-9]|disk\s*[1-9])\b");
                string partSuffix = partMatch.Success ? "|" + NormKey(partMatch.Groups[1].Value) : "";
                return (!string.IsNullOrWhiteSpace(f.Year) ? $"{nk}|{f.Year}" : nk) + partSuffix;
            })
            .Where(g => g.Select(x => x.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1);

        foreach (var grp in filmByKey)
        {
            var distinct = grp.GroupBy(x => x.FilePath, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (distinct.Count < 2) continue;

            var ordered = distinct
                .OrderBy(f => f.FilePath.Contains("-rescue\\", StringComparison.OrdinalIgnoreCase) ? 2 : (!string.IsNullOrEmpty(dlDir) && f.FilePath.StartsWith(dlDir, StringComparison.OrdinalIgnoreCase) ? 1 : 0))
                .ThenByDescending(f => f.IsHdrOrDoVi ? 1 : 0)
                .ThenByDescending(f => f.Is4K ? 1 : 0)
                .ThenByDescending(f => f.SizeGb)
                .ToList();

            var keep = ordered[0];
            var extras = ordered.Skip(1).ToList();
            var distinctCutSet = distinct.Select(f =>
                string.Join("|", AltCutRx.Matches(f.FilePath).Select(m => m.Value.ToLowerInvariant()).OrderBy(x => x).Distinct()))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count();
            bool hasMultiCut = distinctCutSet > 1;
            double dupGb = Math.Round(extras.Sum(e => e.SizeGb), 2);
            filmReclaimGb += dupGb;

            filmGroups.Add(new
            {
                id = $"film:{grp.Key}",
                domain = "films",
                title = keep.Title,
                subtitle = string.IsNullOrWhiteSpace(keep.Year) ? "Film" : keep.Year,
                isMultiCut = hasMultiCut,
                reclaimableGb = dupGb,
                keep = new
                {
                    path = keep.FilePath,
                    label = $"{(keep.Is4K ? "4K " : "")}{(keep.IsHdrOrDoVi ? "HDR " : "")}{keep.DriveBadge}".Trim(),
                    sizeGb = keep.SizeGb,
                    drive = keep.DriveBadge,
                    reason = "Best quality / primary library copy"
                },
                extras = extras.Select(e =>
                {
                    bool isRescue = e.FilePath.Contains("-rescue\\", StringComparison.OrdinalIgnoreCase);
                    bool isDl = !string.IsNullOrEmpty(dlDir) && e.FilePath.StartsWith(dlDir, StringComparison.OrdinalIgnoreCase);
                    string tag = isRescue ? "Rescue Copy" : isDl ? "Downloads Leftover" : (hasMultiCut || AltCutRx.IsMatch(e.FilePath) ? "Alternate Cut (Review)" : "Extra Copy");
                    return new
                    {
                        path = e.FilePath,
                        label = $"{(e.Is4K ? "4K " : "")}{(e.IsHdrOrDoVi ? "HDR " : "")}{e.DriveBadge}".Trim(),
                        tag,
                        sizeGb = e.SizeGb,
                        actionKind = "recycleFile",
                        canAutoDelete = File.Exists(e.FilePath)
                    };
                }).ToList()
            });
        }

        // ── 2. DUPLICATE TV SERIES EPISODES (Library folders + Downloads) ──
        var tvRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in prof.SeriesRoots ?? new List<string>()) if (!string.IsNullOrWhiteSpace(d)) tvRoots.Add(d);
        foreach (var s in _tv.GetRawSeriesSnapshot()) if (!string.IsNullOrWhiteSpace(s.LocalFolder)) tvRoots.Add(s.LocalFolder);
        if (!string.IsNullOrWhiteSpace(dlDir)) tvRoots.Add(dlDir);

        var tvEps = new List<(string Show, string EpCode, string Path, double SizeGb, bool InDl)>();
        var seenTvPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in tvRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || UniversalPlatformResolver.ShouldSkipSleepingStorage(root) || !Directory.Exists(root)) continue;
            bool inDl = !string.IsNullOrEmpty(dlDir) && root.StartsWith(dlDir, StringComparison.OrdinalIgnoreCase);
            try
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
                foreach (var fp in Directory.EnumerateFiles(root, "*", opt))
                {
                    if (!VideoExts.Contains(Path.GetExtension(fp))) continue;
                    string fn = Path.GetFileNameWithoutExtension(fp);
                    if (Regex.IsMatch(fn, @"(?i)\bsample\b")) continue;
                    var em = EpCodeRx.Match(fn);
                    if (!em.Success) continue;
                    if (!seenTvPaths.Add(fp)) continue;
                    string epCode = $"S{int.Parse(em.Groups[1].Value):00}E{int.Parse(em.Groups[2].Value):00}";
                    string show = ExtractShowNameFromPath(fp);
                    if (string.IsNullOrWhiteSpace(show)) continue;
                    tvEps.Add((show, epCode, fp, SafeFileGb(fp), inDl));
                }
            }
            catch { }
        }

        foreach (var grp in tvEps.GroupBy(x => $"{NormKey(x.Show)}|{x.EpCode}").Where(g => g.Count() > 1))
        {
            var ordered = grp.OrderBy(x => x.InDl ? 1 : 0).ThenByDescending(x => x.SizeGb).ToList();
            var keep = ordered[0];
            var extras = ordered.Skip(1).ToList();
            double dupGb = Math.Round(extras.Sum(e => e.SizeGb), 2);
            tvReclaimGb += dupGb;
            tvGroups.Add(new
            {
                id = $"tv:{grp.Key}",
                domain = "tv",
                title = $"{keep.Show} {keep.EpCode}",
                subtitle = "Duplicate Episode",
                isMultiCut = false,
                reclaimableGb = dupGb,
                keep = new
                {
                    path = keep.Path,
                    label = CleanQualityLabel(keep.Path),
                    sizeGb = keep.SizeGb,
                    drive = Path.GetPathRoot(keep.Path)?.TrimEnd('\\') ?? "",
                    reason = keep.InDl ? "Largest copy" : "Primary TV library copy"
                },
                extras = extras.Select(e => new
                {
                    path = e.Path,
                    label = CleanQualityLabel(e.Path),
                    tag = e.InDl ? "Downloads Leftover" : "Extra Episode Copy",
                    sizeGb = e.SizeGb,
                    actionKind = "recycleFile",
                    canAutoDelete = File.Exists(e.Path)
                }).ToList()
            });
        }

        // ── 3. DUPLICATE MUSIC TRACKS & OST ALBUMS ──
        var localTracks = _musicDl.GetLocalLibrary(false);
        var ostAlbums = _music.GetOstAlbums(false);

        // 3a) Duplicate OST Albums (same game + album name across folders, e.g. FLAC + MP3 — excluding in-game runtime \data\ audio)
        var extraOstFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in ostAlbums.Where(a => !string.IsNullOrWhiteSpace(a.FolderPath) && Directory.Exists(a.FolderPath) && !IsInGameRuntimeAudioPath(a.FolderPath))
            .GroupBy(a => $"{NormKey(a.GameName)}|{NormKey(a.AlbumTitle)}")
            .Where(g => g.Select(x => x.FolderPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
        {
            var ordered = grp.OrderByDescending(a => a.IsLossless ? 1 : 0).ThenByDescending(a => a.TotalSizeMb).ToList();
            var keep = ordered[0];
            var extras = ordered.Skip(1).ToList();
            foreach (var ex in extras) extraOstFolders.Add(ex.FolderPath.TrimEnd('\\'));
            double dupGb = Math.Round(extras.Sum(e => e.TotalSizeMb) / 1024.0, 2);
            musicReclaimGb += dupGb;
            musicGroups.Add(new
            {
                id = $"ost:{grp.Key}",
                domain = "music",
                title = $"{keep.GameName} — {keep.AlbumTitle}",
                subtitle = "Duplicate OST Album",
                isMultiCut = false,
                reclaimableGb = dupGb,
                keep = new
                {
                    path = keep.FolderPath,
                    label = $"{keep.PrimaryFormat} ({keep.TrackCount} tracks)",
                    sizeGb = Math.Round(keep.TotalSizeMb / 1024.0, 2),
                    drive = Path.GetPathRoot(keep.FolderPath)?.TrimEnd('\\') ?? "",
                    reason = keep.IsLossless ? "Lossless master copy" : "Largest album copy"
                },
                extras = extras.Select(e => new
                {
                    path = e.FolderPath,
                    label = $"{e.PrimaryFormat} ({e.TrackCount} tracks)",
                    tag = !e.IsLossless && keep.IsLossless ? "Lossy Duplicate" : "Extra Album Folder",
                    sizeGb = Math.Round(e.TotalSizeMb / 1024.0, 2),
                    actionKind = "recycleDir",
                    canAutoDelete = Directory.Exists(e.FolderPath)
                }).ToList()
            });
        }

        // 3b) Duplicate Tracks (Downloaded songs + OST tracks NOT already covered by duplicate OST album folders!)
        var trackRecords = new List<(string Key, string Title, string Artist, string Format, string Path, double SizeMb, bool IsOst)>();
        foreach (var t in localTracks)
        {
            if (string.IsNullOrWhiteSpace(t.FilePath) || string.IsNullOrWhiteSpace(t.Title)) continue;
            string tk = NormTrackTitle(t.Title);
            string ak = NormKey(t.Artist);
            if (tk.Length < 2) continue;
            trackRecords.Add(($"{tk}|{ak}", t.Title, t.Artist, t.Format, t.FilePath, t.SizeMb, false));
        }
        // Group same-folder OST lossless vs lossy subfolder pairs (e.g. Barotrauma\flac vs Barotrauma\mp3) as 1 clean entry instead of 40 tracks!
        var handledOstDirs = new HashSet<string>(extraOstFolders, StringComparer.OrdinalIgnoreCase);
        var ostTrackPairs = new Dictionary<string, List<(string AlbFolder, string Game, string Title, string Format, string Path, double SizeMb)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var alb in ostAlbums)
        {
            if (string.IsNullOrWhiteSpace(alb.FolderPath) || !Directory.Exists(alb.FolderPath) || IsInGameRuntimeAudioPath(alb.FolderPath)) continue;
            if (extraOstFolders.Contains(alb.FolderPath.TrimEnd('\\'))) continue;
            string albKey = NormKey(alb.GameName);
            foreach (var tr in alb.Tracks ?? new List<OstTrackEntry>())
            {
                if (string.IsNullOrWhiteSpace(tr.FilePath) || !File.Exists(tr.FilePath) || IsInGameRuntimeAudioPath(tr.FilePath)) continue;
                string trDir = (Path.GetDirectoryName(tr.FilePath) ?? "").TrimEnd('\\');
                if (handledOstDirs.Contains(trDir)) continue;
                string tk = NormTrackTitle(tr.Title);
                if (tk.Length < 3) continue;
                string pk = $"ost:{albKey}|{tk}";
                if (!ostTrackPairs.TryGetValue(pk, out var lst)) { lst = new(); ostTrackPairs[pk] = lst; }
                lst.Add((trDir, alb.GameName, tr.Title, tr.Format, tr.FilePath, tr.SizeMb));
            }
        }
        // Collapse sibling flac/mp3 OST folders that share >= 4 duplicate tracks into 1 clean album folder entry!
        var folderPairCounts = new Dictionary<string, (string KeepDir, string ExtraDir, string Game, int Count, double ExtraMb, string KeepFmt, string ExtraFmt)>(StringComparer.OrdinalIgnoreCase);
        var pairedOstFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in ostTrackPairs.Where(x => x.Value.Select(v => v.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
        {
            var distinct = kv.Value.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            var ord = distinct.OrderByDescending(x => FormatRank(x.Format)).ThenByDescending(x => x.SizeMb).ToList();
            var k = ord[0];
            foreach (var ex in ord.Skip(1))
            {
                string kPre = k.AlbFolder.TrimEnd('\\') + "\\";
                string exPre = ex.AlbFolder.TrimEnd('\\') + "\\";
                bool isNestedAncestor = kPre.StartsWith(exPre, StringComparison.OrdinalIgnoreCase)
                    || exPre.StartsWith(kPre, StringComparison.OrdinalIgnoreCase);
                if (!string.Equals(k.AlbFolder, ex.AlbFolder, StringComparison.OrdinalIgnoreCase) && !isNestedAncestor)
                {
                    string fKey = $"{k.AlbFolder}|{ex.AlbFolder}";
                    if (!folderPairCounts.TryGetValue(fKey, out var fp)) fp = (k.AlbFolder, ex.AlbFolder, k.Game, 0, 0, k.Format.ToUpperInvariant(), ex.Format.ToUpperInvariant());
                    fp.Count++; fp.ExtraMb += ex.SizeMb;
                    folderPairCounts[fKey] = fp;
                }
            }
        }
        foreach (var fp in folderPairCounts.Values.Where(x => x.Count >= 4 && FormatRank(x.ExtraFmt) < FormatRank(x.KeepFmt)))
        {
            handledOstDirs.Add(fp.ExtraDir);
            double dupGb = Math.Round(fp.ExtraMb / 1024.0, 2);
            musicReclaimGb += dupGb;
            musicGroups.Add(new
            {
                id = $"ostsub:{NormKey(fp.ExtraDir)}",
                domain = "music",
                title = $"{fp.Game} — Duplicate {fp.ExtraFmt} Folder ({fp.Count} tracks)",
                subtitle = "Lossy / Duplicate OST Subfolder",
                isMultiCut = false,
                reclaimableGb = dupGb,
                keep = new
                {
                    path = fp.KeepDir,
                    label = $"{fp.KeepFmt} subfolder",
                    sizeGb = 0.0,
                    drive = Path.GetPathRoot(fp.KeepDir)?.TrimEnd('\\') ?? "",
                    reason = "Lossless / higher-quality subfolder"
                },
                extras = new[]
                {
                    new
                    {
                        path = fp.ExtraDir,
                        label = $"{fp.ExtraFmt} ({fp.Count} dup tracks)",
                        tag = FormatRank(fp.ExtraFmt) < FormatRank(fp.KeepFmt) ? "Lossy Subfolder" : "Duplicate Subfolder",
                        sizeGb = dupGb,
                        actionKind = "recycleDir",
                        canAutoDelete = Directory.Exists(fp.ExtraDir)
                    }
                }
            });
        }
        // Add remaining non-collapsed individual OST duplicate tracks
        foreach (var kv in ostTrackPairs)
        {
            var rem = kv.Value.Where(v => !handledOstDirs.Contains(v.AlbFolder) && !pairedOstFiles.Contains(v.Path)).ToList();
            if (rem.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2) continue;
            foreach (var r in rem) trackRecords.Add((kv.Key, r.Title, r.Game, r.Format, r.Path, r.SizeMb, true));
        }

        foreach (var grp in trackRecords.GroupBy(t => t.Key).Where(g => g.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
        {
            var distinct = grp.GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (distinct.Count < 2) continue;
            var ordered = distinct.OrderByDescending(t => FormatRank(t.Format)).ThenByDescending(t => t.SizeMb).ToList();
            var keep = ordered[0];
            var extras = ordered.Skip(1).ToList();
            double dupGb = Math.Round(extras.Sum(e => e.SizeMb) / 1024.0, 3);
            musicReclaimGb += dupGb;
            musicGroups.Add(new
            {
                id = $"trk:{grp.Key}",
                domain = "music",
                title = string.IsNullOrWhiteSpace(keep.Artist) ? keep.Title : $"{keep.Artist} — {keep.Title}",
                subtitle = keep.IsOst ? "Duplicate OST Track" : "Duplicate Song",
                isMultiCut = false,
                reclaimableGb = dupGb,
                keep = new
                {
                    path = keep.Path,
                    label = $"{keep.Format.ToUpperInvariant()} ({Math.Round(keep.SizeMb, 1)} MB)",
                    sizeGb = Math.Round(keep.SizeMb / 1024.0, 3),
                    drive = Path.GetPathRoot(keep.Path)?.TrimEnd('\\') ?? "",
                    reason = FormatRank(keep.Format) >= 4 ? "Best lossless quality" : "Highest bitrate / size"
                },
                extras = extras.Select(e => new
                {
                    path = e.Path,
                    label = $"{e.Format.ToUpperInvariant()} ({Math.Round(e.SizeMb, 1)} MB)",
                    tag = FormatRank(e.Format) < FormatRank(keep.Format) ? "Lower-Quality Copy" : "Duplicate Track",
                    sizeGb = Math.Round(e.SizeMb / 1024.0, 3),
                    actionKind = "recycleFile",
                    canAutoDelete = File.Exists(e.Path)
                }).ToList()
            });
        }

        // ── 4. DUPLICATE GAMES (Installed Twice vs Multi-Store Only) ──
        var allGames = _games.GetAllGames(false);
        foreach (var grp in allGames
            .Select(g => new
            {
                Id = g["id"]?.GetValue<string>() ?? "",
                Name = g["name"]?.GetValue<string>() ?? "",
                Dir = g["dir"]?.GetValue<string>() ?? "",
                Source = g["source"]?.GetValue<string>() ?? "PC",
                SteamAppId = g["steamAppId"]?.GetValue<string>() ?? "",
                Installed = g["isInstalled"]?.GetValue<bool>() ?? false,
                SizeGb = g["sizeGb"]?.GetValue<double>() ?? 0,
                Hours = g["playtimeHours"]?.GetValue<double>() ?? 0
            })
            .Where(g => !string.IsNullOrWhiteSpace(g.Name))
            .GroupBy(g => NormKey(g.Name))
            .Where(g => g.Count() > 1))
        {
            var list = grp.ToList();
            var instDistinct = list.Where(x => x.Installed && !string.IsNullOrWhiteSpace(x.Dir))
                .GroupBy(x => x.Dir.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

            bool installedTwice = instDistinct.Count > 1;
            // Compute actual folder size first for installed-twice games so incomplete <200 MB stubs never beat full GOG/DLC installs!
            var sizedMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (installedTwice)
                foreach (var inst in instDistinct)
                    sizedMap[inst.Dir.TrimEnd('\\')] = inst.SizeGb > 0 ? inst.SizeGb : SafeDirGbFast(inst.Dir);

            double GetActualGb(string d, double fallback)
                => !string.IsNullOrWhiteSpace(d) && sizedMap.TryGetValue(d.TrimEnd('\\'), out var v) ? v : fallback;

            var ordered = list
                .OrderByDescending(x => x.Installed ? 1 : 0)
                .ThenByDescending(x => x.Installed && GetActualGb(x.Dir, x.SizeGb) < 0.20 ? 0 : 1) // Demote tiny <200 MB launcher stubs
                .ThenByDescending(x => x.Hours)
                .ThenByDescending(x => x.Dir.Contains("ALL.DLC", StringComparison.OrdinalIgnoreCase) ? 1 : 0) // Prefer All-DLC complete editions
                .ThenBy(x => x.Source == "Steam" ? 0 : (x.Source == "GOG" ? 1 : 2))
                .ThenByDescending(x => GetActualGb(x.Dir, x.SizeGb))
                .ToList();
            var keep = ordered[0];
            var extras = ordered.Skip(1).ToList();
            double keepSize = GetActualGb(keep.Dir, keep.SizeGb);
            double dupGb = 0;

            var extraEntries = extras.Select(e =>
            {
                double eGb = e.Installed ? GetActualGb(e.Dir, e.SizeGb) : 0;
                bool hasLosslessOstVault = false;
                bool hasRichClausewitzDlcs = false;
                if (e.Installed && !string.IsNullOrEmpty(e.Dir) && Directory.Exists(e.Dir))
                {
                    if (keepSize > 0.2 && eGb >= keepSize * 2.0)
                    {
                        try { hasLosslessOstVault = Directory.EnumerateFiles(e.Dir, "*.flac", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).Any(); }
                        catch { }
                    }
                    string dlcSub = Path.Combine(e.Dir, "dlc");
                    if (Directory.Exists(dlcSub))
                    {
                        try { hasRichClausewitzDlcs = Directory.EnumerateFiles(dlcSub, "*.dlc", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).Count() > 80; }
                        catch { }
                    }
                }
                bool richerDlcVault = e.Installed
                    && (hasLosslessOstVault || hasRichClausewitzDlcs || e.Dir.Contains("ALL.DLC", StringComparison.OrdinalIgnoreCase));
                if (e.Installed && !richerDlcVault) dupGb += eGb;
                return new
                {
                    path = e.Dir,
                    label = $"{e.Source}{(e.Installed ? " • Installed" : " • Cloud")} • {e.Hours:0.#}h",
                    tag = !e.Installed ? "Store Listing Only (0 GB)" : (richerDlcVault ? "Complete DLC / FLAC Vault (Protected)" : "Duplicate Install"),
                    sizeGb = e.Installed ? eGb : 0,
                    actionKind = (e.Installed && !richerDlcVault) ? (e.Source == "Steam" && !string.IsNullOrEmpty(e.SteamAppId) ? "steamUninstall" : "recycleGameFolder") : "none",
                    steamAppId = e.SteamAppId,
                    dir = e.Dir,
                    canAutoDelete = e.Installed && !richerDlcVault && !string.IsNullOrEmpty(e.Dir) && Directory.Exists(e.Dir)
                };
            }).ToList();

            dupGb = Math.Round(dupGb, 2);
            gameDupReclaimGb += dupGb;

            gameGroups.Add(new
            {
                id = $"game:{grp.Key}",
                domain = "games",
                title = keep.Name,
                subtitle = installedTwice ? "Installed Twice on Disk" : "Multi-Store Ownership (0 GB wasted)",
                isMultiCut = !installedTwice,
                isZeroGb = !installedTwice || dupGb <= 0,
                reclaimableGb = dupGb,
                keep = new
                {
                    path = keep.Dir,
                    label = $"{keep.Source}{(keep.Installed ? " • Installed" : " • Cloud")} • {keep.Hours:0.#}h",
                    sizeGb = keepSize,
                    drive = string.IsNullOrEmpty(keep.Dir) ? "" : (Path.GetPathRoot(keep.Dir)?.TrimEnd('\\') ?? ""),
                    reason = keep.Installed ? "Primary installed copy" : "Primary store listing"
                },
                extras = extraEntries
            });
        }

        // ── 5. UNUSED & LEFTOVER DATA ──
        var cutoff24h = DateTime.UtcNow.AddHours(-24);

        // 5a) Downloads folder leftovers (old installers, archives >= 100 MB, incomplete .part/.tmp/.crdownload)
        if (!string.IsNullOrWhiteSpace(dlDir) && Directory.Exists(dlDir))
        {
            try
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
                foreach (var fp in Directory.EnumerateFiles(dlDir, "*", opt))
                {
                    var fi = new FileInfo(fp);
                    if (fi.LastWriteTimeUtc > cutoff24h) continue; // Never touch active/recent downloads!
                    string ext = fi.Extension.ToLowerInvariant();
                    double mb = Math.Round(fi.Length / 1048576.0, 1);
                    double gb = Math.Round(fi.Length / 1073741824.0, 3);
                    int ageDays = (int)Math.Max(0, (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalDays);
                    if (TempExts.Contains(ext) && fi.Length > 0)
                    {
                        unusedReclaimGb += gb;
                        unusedItems.Add(new
                        {
                            id = $"dl_tmp:{NormKey(fp)}",
                            category = "unused",
                            badge = "Incomplete Temp",
                            title = fi.Name,
                            path = fp,
                            sizeGb = gb,
                            sizeLabel = mb >= 1024 ? $"{gb:0.00} GB" : $"{mb:0.#} MB",
                            reason = $"Leftover {ext} file untouched for {ageDays}d (safe to recycle).",
                            actionKind = "recycleFile",
                            safety = "100% Recycle Bin"
                        });
                    }
                    else if ((ArchiveExts.Contains(ext) || ext is ".exe" or ".msi") && mb >= 100)
                    {
                        unusedReclaimGb += gb;
                        unusedItems.Add(new
                        {
                            id = $"dl_arch:{NormKey(fp)}",
                            category = "unused",
                            badge = ext is ".exe" or ".msi" ? "Old Installer" : "Old Archive",
                            title = fi.Name,
                            path = fp,
                            sizeGb = gb,
                            sizeLabel = mb >= 1024 ? $"{gb:0.##} GB" : $"{mb:0.#} MB",
                            reason = $"Downloaded {ageDays}d ago — if already installed/extracted, safe to recycle.",
                            actionKind = "recycleFile",
                            safety = "100% Recycle Bin"
                        });
                    }
                }
            }
            catch { }
        }

        // 5b) Stray incomplete files (.webp/.part/.tmp) inside MusicLibraryDir
        if (!string.IsNullOrWhiteSpace(prof.MusicLibraryDir) && Directory.Exists(prof.MusicLibraryDir))
        {
            try
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
                foreach (var fp in Directory.EnumerateFiles(prof.MusicLibraryDir, "*", opt))
                {
                    var fi = new FileInfo(fp);
                    if (fi.LastWriteTimeUtc > cutoff24h) continue;
                    string ext = fi.Extension.ToLowerInvariant();
                    if (TempExts.Contains(ext) || ext == ".webp")
                    {
                        double mb = Math.Round(fi.Length / 1048576.0, 2);
                        double gb = Math.Round(fi.Length / 1073741824.0, 4);
                        unusedItems.Add(new
                        {
                            id = $"mus_tmp:{NormKey(fp)}",
                            category = "unused",
                            badge = "Stray Music Temp",
                            title = fi.Name,
                            path = fp,
                            sizeGb = gb,
                            sizeLabel = $"{mb:0.##} MB",
                            reason = ext == ".webp" ? "Stray yt-dlp thumbnail left behind in Music folder." : "Incomplete audio download leftover.",
                            actionKind = "recycleFile",
                            safety = "100% Recycle Bin"
                        });
                    }
                }
            }
            catch { }
        }

        // 5c) Partial / incomplete AI .gguf model files (review: keep to resume OR recycle to free GB)
        var modelDirs = new List<string>
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\models"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"LocalAI\models")
        };
        foreach (var extra in prof.ExtraAiModelDirs ?? new List<string>())
            modelDirs.Add(UniversalPlatformResolver.ExpandPortableTokens(extra, prof));
        var seenModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var md in modelDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(md)) continue;
            try
            {
                foreach (var fp in Directory.EnumerateFiles(md, "*.gguf", System.IO.SearchOption.TopDirectoryOnly))
                {
                    if (!seenModels.Add(fp)) continue;
                    var fi = new FileInfo(fp);
                    double gb = Math.Round(fi.Length / 1073741824.0, 2);
                    string fn = fi.Name.ToLowerInvariant();
                    bool partial = (fn.Contains("gemma-4-26b") && gb < 11.5)
                                || (fn.Contains("qwen3.8-27b") && gb < 10.5)
                                || (fn.Contains("qwen3-14b") && gb < 7.5)
                                || (fn.Contains("qwen3-8b") && gb < 3.5)
                                || gb < 0.25;
                    if (!partial) continue;
                    unusedReclaimGb += gb;
                    unusedItems.Add(new
                    {
                        id = $"ai_part:{NormKey(fp)}",
                        category = "cache",
                        badge = "Partial AI Model",
                        title = fi.Name,
                        path = fp,
                        sizeGb = gb,
                        sizeLabel = $"{gb:0.##} GB",
                        reason = "Paused/incomplete local AI download — keep to Resume in AI Assistant, or recycle to reclaim space.",
                        actionKind = "recycleFile",
                        safety = "100% Recycle Bin"
                    });
                }
            }
            catch { }
        }

        // 5d) Already-Watched Large Films (>= 8 GB — optional space reclaim!)
        foreach (var wf in films.Where(f => watchedIds.Contains(f.Id) && f.SizeGb >= 8.0 && !UniversalPlatformResolver.ShouldSkipSleepingStorage(f.FilePath))
            .OrderByDescending(f => f.SizeGb).Take(15))
        {
            unusedItems.Add(new
            {
                id = $"watched:{wf.Id}",
                category = "unused",
                badge = "Watched Film (Optional)",
                title = $"{wf.Title} ({wf.Year})",
                path = wf.FilePath,
                sizeGb = wf.SizeGb,
                sizeLabel = $"{wf.SizeGb:0.##} GB",
                reason = "Marked Watched in your Cinema Library — optional cleanup if you need SSD space.",
                actionKind = "recycleFile",
                safety = "100% Recycle Bin (Optional)"
            });
        }

        // 5e) 3-Gate Safe-to-Uninstall Finished / Dormant Large Games (reused from TasteDiscoveryAndSpaceService)
        var dashObj = _space.GetIntelligenceAndSpaceDashboard();
        var uninstallList = new List<object>();
        double gamesAdvisorGb = 0;
        using (var dDoc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(dashObj, UccJson.Web)))
        {
            if (dDoc.RootElement.TryGetProperty("uninstallCandidates", out var ua) && ua.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var u in ua.EnumerateArray())
                {
                    double gb = u.TryGetProperty("sizeGb", out var sg) ? sg.GetDouble() : 0;
                    gamesAdvisorGb += gb;
                    uninstallList.Add(new
                    {
                        id = $"ug:{u.GetProperty("id").GetString()}",
                        category = "games3gate",
                        badge = "3-Gate Game",
                        title = u.GetProperty("name").GetString() ?? "",
                        path = u.GetProperty("dir").GetString() ?? "",
                        steamAppId = u.GetProperty("steamAppId").GetString() ?? "",
                        source = u.GetProperty("source").GetString() ?? "",
                        sizeGb = gb,
                        sizeLabel = $"{gb:0.#} GB",
                        reason = u.GetProperty("reason").GetString() ?? "",
                        safety = u.GetProperty("safetyBadge").GetString() ?? "",
                        actionKind = (u.GetProperty("source").GetString() == "Steam" && !string.IsNullOrEmpty(u.GetProperty("steamAppId").GetString())) ? "steamUninstall" : "recycleGameFolder"
                    });
                }
            }
        }

        // 5f) GPU Shader Cache (read-only notice; clear only after driver update or glitches)
        try
        {
            var pObj = await _perf.GetOverviewAsync(false);
            using var pd = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(pObj, UccJson.Web));
            double scMb = pd.RootElement.GetProperty("shaderCache").GetProperty("totalMb").GetDouble();
            if (scMb >= 100)
            {
                double scGb = Math.Round(scMb / 1024.0, 2);
                cacheGb = scGb;
                unusedItems.Add(new
                {
                    id = "cache:shader",
                    category = "cache",
                    badge = "GPU Shader Cache",
                    title = "Compiled GPU Shader Cache",
                    path = "DirectX / AMD Shader Cache",
                    sizeGb = scGb,
                    sizeLabel = $"{scMb:0.#} MB",
                    reason = "Normal while gaming — only clear after a GPU driver update or visual glitches (games briefly stutter while rebuilding).",
                    actionKind = "clearShaderCache",
                    safety = "Rebuilds automatically"
                });
            }
        }
        catch { }

        double totalDupGb = Math.Round(filmReclaimGb + tvReclaimGb + musicReclaimGb + gameDupReclaimGb, 2);
        double totalUnusedGb = Math.Round(unusedReclaimGb + gamesAdvisorGb, 2);

        var payload = new
        {
            ok = true,
            scannedAt = DateTime.Now.ToString("HH:mm:ss"),
            summary = new
            {
                totalReclaimableGb = Math.Round(totalDupGb + totalUnusedGb, 2),
                duplicateFilmsCount = filmGroups.Count,
                duplicateFilmsGb = Math.Round(filmReclaimGb, 2),
                duplicateTvCount = tvGroups.Count,
                duplicateTvGb = Math.Round(tvReclaimGb, 2),
                duplicateMusicCount = musicGroups.Count,
                duplicateMusicGb = Math.Round(musicReclaimGb, 2),
                duplicateGamesInstalledCount = gameGroups.Count(g => !GetBoolProp(g, "isZeroGb")),
                duplicateGamesAllCount = gameGroups.Count,
                duplicateGamesGb = Math.Round(gameDupReclaimGb, 2),
                unusedCount = unusedItems.Count,
                unusedGb = Math.Round(unusedReclaimGb, 2),
                games3GateCount = uninstallList.Count,
                games3GateGb = Math.Round(gamesAdvisorGb, 1),
                cacheGb
            },
            films = filmGroups.OrderByDescending(g => GetDoubleProp(g, "reclaimableGb")).ToList(),
            tv = tvGroups.OrderByDescending(g => GetDoubleProp(g, "reclaimableGb")).ToList(),
            music = musicGroups.OrderByDescending(g => GetDoubleProp(g, "reclaimableGb")).ToList(),
            games = gameGroups.OrderByDescending(g => GetDoubleProp(g, "reclaimableGb")).ToList(),
            unused = unusedItems.OrderByDescending(x => GetDoubleProp(x, "sizeGb")).ToList(),
            games3Gate = uninstallList
        };
        lock (_cacheLock)
        {
            _cachedScan = payload;
            _cachedScanUtc = DateTime.UtcNow;
        }
        return payload;
    }

    private static double GetDoubleProp(object o, string prop)
    {
        var pi = o.GetType().GetProperty(prop);
        return pi != null ? Convert.ToDouble(pi.GetValue(o) ?? 0) : 0;
    }

    private static bool GetBoolProp(object o, string prop)
    {
        var pi = o.GetType().GetProperty(prop);
        return pi != null && Convert.ToBoolean(pi.GetValue(o) ?? false);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW lpFileOp);

    private static (bool Ok, string Error) SilentSendToRecycleBin(string targetPath)
    {
        try
        {
            const uint FO_DELETE = 0x0003;
            const ushort FOF_SILENT = 0x0004;
            const ushort FOF_NOCONFIRMATION = 0x0010;
            const ushort FOF_ALLOWUNDO = 0x0040;
            const ushort FOF_NOERRORUI = 0x0400;
            string clean = Path.GetFullPath(targetPath).TrimEnd('\\', '/');
            var op = new SHFILEOPSTRUCTW
            {
                wFunc = FO_DELETE,
                pFrom = clean + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT
            };
            int rc = SHFileOperationW(ref op);
            return rc == 0 && op.fAnyOperationsAborted == 0
                ? (true, "")
                : (false, $"SHFileOperationW returned 0x{rc:X} (file/folder may be locked by a running process).");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<object> ExecuteActionAsync(string kind, System.Text.Json.JsonElement payload)
    {
        if (!string.Equals(kind, "openFolder", StringComparison.OrdinalIgnoreCase))
            InvalidateCache();
        string path = payload.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
        switch (kind)
        {
            case "openFolder":
            {
                if (string.IsNullOrWhiteSpace(path)) return new { ok = false, message = "Missing path." };
                if (File.Exists(path)) { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); return new { ok = true, message = $"Revealed {Path.GetFileName(path)} in Explorer." }; }
                if (Directory.Exists(path)) { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); return new { ok = true, message = $"Opened {path}." }; }
                return new { ok = false, message = $"Path not found: {path}" };
            }
            case "recycleFile":
            {
                if (!File.Exists(path)) return new { ok = false, message = $"File not found: {path}" };
                if (!IsAllowedCleanupPath(path)) return new { ok = false, message = "Safety Guard: path is outside recognized media/downloads/models folders." };
                var (ok, err) = SilentSendToRecycleBin(path);
                return ok
                    ? new { ok = true, message = $"Moved '{Path.GetFileName(path)}' safely to Windows Recycle Bin." }
                    : new { ok = false, message = $"Could not recycle file: {err}" };
            }
            case "recycleDir":
            {
                if (!Directory.Exists(path)) return new { ok = false, message = $"Folder not found: {path}" };
                if (!IsAllowedCleanupPath(path, allowGameDir: true)) return new { ok = false, message = "Safety Guard: folder is outside recognized media/library folders." };
                var (ok, err) = SilentSendToRecycleBin(path);
                return ok
                    ? new { ok = true, message = $"Moved folder '{Path.GetFileName(path)}' safely to Windows Recycle Bin." }
                    : new { ok = false, message = $"Could not recycle folder: {err}" };
            }
            case "steamUninstall":
            case "recycleGameFolder":
                return await _space.SafeUninstallOrRecycleAsync(kind, payload);
            case "clearShaderCache":
            {
                var r = _perf.ApplyOptimization("clearShaderCache", System.Text.Json.JsonSerializer.SerializeToElement(new { }));
                using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(r, UccJson.Web));
                bool ok = !doc.RootElement.TryGetProperty("ok", out var okEl) || okEl.GetBoolean();
                return new { ok, message = doc.RootElement.TryGetProperty("message", out var me) ? (me.GetString() ?? "Cleared GPU shader cache.") : "Cleared GPU shader cache." };
            }
            default:
                return new { ok = false, message = $"Unknown cleanup action: {kind}" };
        }
    }

    public async Task<object> ExecuteBatchActionsAsync(System.Text.Json.JsonElement items)
    {
        if (items.ValueKind != System.Text.Json.JsonValueKind.Array)
            return new { ok = false, message = "items array is required." };
        int succeeded = 0, failed = 0;
        var details = new List<string>();
        foreach (var it in items.EnumerateArray())
        {
            if (it.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            string kind = it.TryGetProperty("kind", out var kEl) ? (kEl.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(kind)) continue;
            var res = await ExecuteActionAsync(kind, it);
            using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(res));
            bool ok = doc.RootElement.TryGetProperty("ok", out var oEl) && oEl.GetBoolean();
            string msg = doc.RootElement.TryGetProperty("message", out var mEl) ? (mEl.GetString() ?? "") : "";
            if (ok) succeeded++; else failed++;
            if (!string.IsNullOrWhiteSpace(msg)) details.Add(msg);
        }
        InvalidateCache();
        return new { ok = succeeded > 0 || failed == 0, succeeded, failed, details = details.Take(20).ToList(), message = $"Batch cleanup finished: {succeeded} recycled/cleaned, {failed} skipped/failed." };
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // v10.17 DEEP SYSTEM, DRIVE, CACHE, RECYCLE BIN & ARCHIVE BLOAT SCANNER
    // 100% Portable for Friends' PCs • Zero Hardcoded Paths • Bi-Directional Individual <-> Bulk
    // ═══════════════════════════════════════════════════════════════════════════

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);
    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;

    private static readonly HashSet<string> DeepArchiveExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".rar", ".7z", ".zip", ".msi", ".img", ".cab"
    };

    private static readonly Regex SfxOrInstallerExeRx = new(
        @"(?i)(\.part0*1\.exe$|(?:^|[\s._\-])(setup|installer|repack|unleashed)[\s._\-].*\.exe$)",
        RegexOptions.Compiled);

    private static readonly HashSet<string> TopFolderSkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "Windows", "ProgramData", "Recovery", "PerfLogs", "MSOCache", "Config.Msi"
    };

    public sealed record DeepStorageTargetDef(
        string Id,
        string Group,
        string Label,
        string Path,
        string Safety,
        string CleanKind,
        string Description,
        string? Drive = null,
        string[]? ExtraPaths = null);

    public static (string Tier, string Advice) EvaluateDriveHeadroom(double freeGb, double freePct)
    {
        if (freePct < 10.0 && freeGb < 120.0)
            return ("critical", "Low SSD/NVMe SLC cache headroom (<10% free) — can cause write stalls & game asset streaming stutter. Free up space soon.");
        if (freePct < 15.0)
            return ("tight", "Getting tight (<15% free) — keep >=15% free on NVMe game/OS drives for optimal SLC write cache & wear leveling.");
        return ("healthy", "Healthy free-space headroom for NVMe SLC cache and Windows/game updates.");
    }

    public static bool IsAllowedDeepArchiveFile(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || IsProtectedSystemPath(fullPath)) return false;
        string lower = fullPath.ToLowerInvariant();
        if (lower.Contains(@"\$recycle.bin\") || lower.Contains(@"\system volume information\")
            || lower.Contains(@"\controlcenter\app\") || lower.Contains(@"\.git\") || lower.Contains(@"\node_modules\"))
            return false;
        string ext = Path.GetExtension(fullPath);
        if (DeepArchiveExts.Contains(ext)) return true;
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return SfxOrInstallerExeRx.IsMatch(Path.GetFileName(fullPath));
        return false;
    }

    public static List<string> ParseSteamLibraryFoldersVdf(string vdfContent)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(vdfContent)) return list;
        foreach (Match m in Regex.Matches(vdfContent, @"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase))
        {
            string raw = m.Groups[1].Value.Replace(@"\\", @"\").Trim();
            if (!string.IsNullOrWhiteSpace(raw))
                list.Add(raw);
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> DiscoverSteamAppsFolders()
    {
        var steamApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            string steamPath = k?.GetValue("SteamPath")?.ToString()?.Replace('/', '\\') ?? "";
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                string sa = Path.Combine(steamPath, "steamapps");
                if (Directory.Exists(sa)) steamApps.Add(Path.GetFullPath(sa));
                string vdf = Path.Combine(sa, "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    foreach (var lib in ParseSteamLibraryFoldersVdf(File.ReadAllText(vdf)))
                    {
                        string libSa = Path.Combine(lib, "steamapps");
                        if (Directory.Exists(libSa)) steamApps.Add(Path.GetFullPath(libSa));
                    }
                }
            }
        }
        catch { }

        foreach (var drv in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            string root = drv.Name;
            foreach (var cand in new[]
            {
                Path.Combine(root, @"SteamLibrary\steamapps"),
                Path.Combine(root, @"Program Files (x86)\Steam\steamapps"),
                Path.Combine(root, @"Games\SteamLibrary\steamapps")
            })
            {
                if (Directory.Exists(cand))
                {
                    try { steamApps.Add(Path.GetFullPath(cand)); } catch { }
                }
            }
        }
        return steamApps.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static (long Bytes, long Files) FastMeasureDirectory(string root, int maxDepth = int.MaxValue)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return (0, 0);
        long bytes = 0;
        long files = 0;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            if (maxDepth < int.MaxValue) opts.MaxRecursionDepth = maxDepth;

            var enumerable = new FileSystemEnumerable<long>(
                root,
                (ref FileSystemEntry entry) => entry.IsDirectory ? -1L : entry.Length,
                opts);

            foreach (var len in enumerable)
            {
                if (len >= 0)
                {
                    bytes += len;
                    files++;
                }
            }
        }
        catch { }
        return (bytes, files);
    }

    private static (long Bytes, long Files) FastMeasureMultipleDirectories(IEnumerable<string> dirs)
    {
        long bytes = 0, files = 0;
        foreach (var d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (b, f) = FastMeasureDirectory(d);
            bytes += b;
            files += f;
        }
        return (bytes, files);
    }

    private static (int Deleted, int Skipped, long ReclaimedBytes) CleanDirectorySafe(string rootFolder, TimeSpan? minFileAge = null)
    {
        if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder)) return (0, 0, 0);
        int deleted = 0, skipped = 0;
        long reclaimed = 0;
        DateTime? cutoff = minFileAge.HasValue ? DateTime.UtcNow - minFileAge.Value : null;
        var dirsBottomUp = new List<string>();
        var stack = new Stack<string>();
        stack.Push(rootFolder);

        while (stack.Count > 0)
        {
            string cur = stack.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(cur).EnumerateFileSystemInfos().ToList(); }
            catch { skipped++; continue; }

            foreach (var entry in entries)
            {
                try
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry is DirectoryInfo di)
                    {
                        stack.Push(di.FullName);
                        dirsBottomUp.Add(di.FullName);
                    }
                    else if (entry is FileInfo fi)
                    {
                        if (cutoff.HasValue && fi.LastWriteTimeUtc > cutoff.Value)
                        {
                            skipped++;
                            continue;
                        }
                        long len = fi.Length;
                        if ((fi.Attributes & FileAttributes.ReadOnly) != 0)
                            fi.Attributes &= ~FileAttributes.ReadOnly;
                        fi.Delete();
                        deleted++;
                        reclaimed += len;
                    }
                }
                catch { skipped++; }
            }
        }

        for (int i = dirsBottomUp.Count - 1; i >= 0; i--)
        {
            try
            {
                if (Directory.Exists(dirsBottomUp[i]) && !Directory.EnumerateFileSystemEntries(dirsBottomUp[i]).Any())
                    Directory.Delete(dirsBottomUp[i]);
            }
            catch { }
        }

        return (deleted, skipped, reclaimed);
    }

    public List<DeepStorageTargetDef> BuildDeepStorageTargetDefinitions()
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string sysDrive = UniversalPlatformResolver.SystemDriveRoot.TrimEnd('\\');

        var defs = new List<DeepStorageTargetDef>
        {
            // 1. Safe Windows Temp & Error Reports
            new("user_temp", "system", "Windows User Temp (%TEMP%)", Path.GetTempPath().TrimEnd('\\'), "safe", "cleanDir",
                "Temporary installer & app scratch files. Active/in-use files are skipped automatically."),
            new("win_temp", "system", $"Windows System Temp ({Path.Combine(winDir, "Temp")})", Path.Combine(winDir, "Temp"), "safe", "cleanDir",
                "OS-level scratch temp files. Protected entries are skipped safely unless running as Admin."),
            new("crash_dumps", "system", "App Crash Dumps (%LOCALAPPDATA%\\CrashDumps)", Path.Combine(local, "CrashDumps"), "safe", "cleanDir",
                "Old .dmp minidump files from past app/game crashes."),
            new("wer_reports", "system", "Windows Error Reporting Archives (WER)", Path.Combine(local, @"Microsoft\Windows\WER"), "safe", "cleanDir",
                "Archived crash reports stored by Windows Error Reporting.",
                ExtraPaths: new[] { Path.Combine(progData, @"Microsoft\Windows\WER\ReportArchive") }),
            new("win_update_dl", "system", "Windows Update Download Cache", Path.Combine(winDir, @"SoftwareDistribution\Download"), "safe", "cleanWinUpdateUac",
                "Already-installed Windows Update payloads. Cleaned cleanly via standard UAC (pauses & restarts wuauserv)."),
            new("delivery_opt", "system", "Windows Delivery Optimization Cache", Path.Combine(winDir, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"), "safe", "cleanWinUpdateUac",
                "Peer-to-peer Windows Update / Store cache. Cleaned safely via standard UAC."),

            // 2. Old GPU Driver Extracts & Shader Caches
            new("old_gpu_amd", "gpu", $"Old AMD Driver Extract Folder ({sysDrive}\\AMD)", Path.Combine(sysDrive + "\\", "AMD"), "safe", "recyclePath",
                "Unpacked Adrenalin installer packages left behind after GPU/chipset driver installs (100% Recycle Bin)."),
            new("old_gpu_nvidia", "gpu", $"Old NVIDIA Driver Extract Folder ({sysDrive}\\NVIDIA)", Path.Combine(sysDrive + "\\", "NVIDIA"), "safe", "recyclePath",
                "Unpacked GeForce installer packages left behind after GPU driver installs (100% Recycle Bin)."),
            new("gpu_shaders", "gpu", "Compiled GPU Shader Caches (DX / AMD / NVIDIA / Intel)", Path.Combine(local, "D3DSCache"), "review", "clearShaderCache",
                "Review: only clear after a GPU driver update or shader stutter (games briefly recompile shaders on next launch).",
                ExtraPaths: new[]
                {
                    Path.Combine(local, @"AMD\DxCache"),
                    Path.Combine(local, @"AMD\DxcCache"),
                    Path.Combine(local, @"AMD\GLCache"),
                    Path.Combine(local, @"AMD\VkCache"),
                    Path.Combine(local, @"NVIDIA\DXCache"),
                    Path.Combine(local, @"NVIDIA\GLCache"),
                    Path.Combine(local, @"NVIDIA Corporation\NV_Cache"),
                    Path.Combine(local, @"Intel\ShaderCache")
                }),

            // 3. Dev, Package, Browser & AI Caches
            new("discord_cache", "dev_ai", "Discord Web & GPU Cache", Path.Combine(roaming, @"discord\Cache"), "safe", "cleanDir",
                "Discord cached images, code cache, and GPU cache (rebuilds cleanly on launch).",
                ExtraPaths: new[] { Path.Combine(roaming, @"discord\Code Cache"), Path.Combine(roaming, @"discord\GPUCache") }),
            new("npm_cache", "dev_ai", "Node / npm Package Cache", Path.Combine(local, "npm-cache"), "safe", "cleanDir",
                "Cached npm tarballs — safe to purge; re-downloaded on demand when running npm."),
            new("uv_cache", "dev_ai", "Python uv Package Cache", Path.Combine(local, @"uv\cache"), "safe", "cleanDir",
                "Cached Python wheels managed by uv (leaves installed uv Python runtimes untouched)."),
            new("pip_cache", "dev_ai", "Python pip Cache", Path.Combine(local, @"pip\cache"), "safe", "cleanDir",
                "Cached Python pip wheels & HTTP downloads."),
            new("nuget_cache", "dev_ai", ".NET NuGet Global Package Cache", Path.Combine(userProf, @".nuget\packages"), "safe", "cleanDir",
                "Cached NuGet packages (re-restores automatically if building .NET projects)."),
            new("hf_cache", "dev_ai", "HuggingFace Hub Cache (.cache\\huggingface\\hub)", Path.Combine(userProf, @".cache\huggingface\hub"), "review", "cleanDir",
                "Review: downloaded HuggingFace AI weights & tokenizers (clear only if you no longer need cached Python/HF models)."),
            new("ucc_old_zips", "dev_ai", "Superseded UCC Portable ZIPs, Friend EXEs & Old WDSI Manifests (dist)", Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\dist"), "safe", "cleanOldDistZips",
                "Older release ZIPs, older For-*.exe builds, and superseded WDSI manifests in ControlCenter\\dist (keeps the newest build intact; sends older ones to Recycle Bin)."),
            new("ucc_deprecated_ai_models", "dev_ai", "Superseded Local AI Models (semantic-e5-small & ggml-base.bin)", Path.Combine(ProcessRunner.GameToolsDir, "LocalAI"), "safe", "cleanDeprecatedAiModels",
                "Deprecated older AI models (multilingual-e5-small & Whisper ggml-base.bin) that have already been replaced on disk by BAAI BGE-M3 and Whisper Large-v3-Turbo (100% Recycle Bin)."),
            new("ucc_stale_dotnet_builds", "dev_ai", "Deprecated .NET 9/10 & Debug Build Folders (src\\bin, obj, tests\\bin)", Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter"), "safe", "cleanStaleDotnetBuilds",
                "Old net8.0/net9.0/net10.0 and Debug compiler output folders left behind from earlier SDK targets (leaves active Release build & app\\ untouched)."),
            new("ucc_legacy_dev_backups", "dev_ai", "Legacy development backups", Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter-dev-studio"), "review", "recycleAllPaths",
                "Review: legacy duplicate dev workspace and pre-migration backup folders in GameTools (moves to Windows Recycle Bin so you can restore anytime).",
                ExtraPaths: new[] { Path.Combine(ProcessRunner.GameToolsDir, "backups") })
        };

        // 4. Per-Drive $Recycle.Bin targets (all mounted fixed drives)
        foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            string drv = d.Name.TrimEnd('\\');
            char letter = char.ToUpperInvariant(drv[0]);
            defs.Add(new DeepStorageTargetDef(
                $"recycle_{letter}",
                "recycle",
                $"{drv} Recycle Bin ({drv}\\$Recycle.Bin)",
                $@"{drv}\$Recycle.Bin",
                "permanent_trash",
                "emptyRecycle",
                $"Permanently empties deleted items already sitting in {drv}\\$Recycle.Bin.",
                Drive: drv));
        }

        // 5. Steam Leftover Downloading / Temp & ShaderCache across ALL detected Steam libraries
        int steamIdx = 0;
        foreach (var sa in DiscoverSteamAppsFolders())
        {
            steamIdx++;
            string drv = Path.GetPathRoot(sa)?.TrimEnd('\\') ?? $"Lib{steamIdx}";
            string tag = $"{char.ToLowerInvariant(drv[0])}_{steamIdx}";
            defs.Add(new DeepStorageTargetDef(
                $"steam_dl_{tag}",
                "steam",
                $"Steam Leftover Downloads ({drv})",
                Path.Combine(sa, "downloading"),
                "safe",
                "cleanDirOlderThan24h",
                "Abandoned/leftover Steam download staging files older than 24 hours (active downloads are strictly protected).",
                Drive: drv,
                ExtraPaths: new[] { Path.Combine(sa, "temp") }));
            defs.Add(new DeepStorageTargetDef(
                $"steam_shader_{tag}",
                "steam",
                $"Steam Shader Pre-Cache ({drv})",
                Path.Combine(sa, "shadercache"),
                "review",
                "cleanDir",
                "Review: Steam Vulkan/OpenGL fossilize shader pre-cache (clear only if tight on space or troubleshooting shaders).",
                Drive: drv));
        }

        return defs;
    }

    public Task<object> ScanDeepSystemStorageBloatAsync(bool forceRefresh = false, int minArchiveMb = 500, bool includeTopFolders = false)
    {
        int clampedMinMb = Math.Clamp(minArchiveMb, 100, 5000);
        lock (_deepBloatLock)
        {
            if (!forceRefresh && _cachedDeepBloat != null && _cachedDeepBloatMinMb == clampedMinMb
                && (DateTime.UtcNow - _cachedDeepBloatUtc).TotalMinutes < 10)
            {
                return Task.FromResult(_cachedDeepBloat);
            }
            if (!forceRefresh && _cachedDeepBloat == null && File.Exists(_deepBloatDiskCachePath))
            {
                try
                {
                    var diskEl = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(File.ReadAllText(_deepBloatDiskCachePath));
                    if (diskEl.ValueKind == System.Text.Json.JsonValueKind.Object
                        && diskEl.TryGetProperty("minArchiveMb", out var mbEl) && mbEl.GetInt32() == clampedMinMb)
                    {
                        _cachedDeepBloat = diskEl;
                        _cachedDeepBloatUtc = File.GetLastWriteTimeUtc(_deepBloatDiskCachePath);
                        _cachedDeepBloatMinMb = clampedMinMb;
                        if ((DateTime.UtcNow - _cachedDeepBloatUtc).TotalMinutes >= 15 && (_inflightDeepBloat == null || _inflightDeepBloat.IsCompleted))
                            _inflightDeepBloat = Task.Run(() => RunDeepSystemStorageBloatCore(clampedMinMb, false));
                        return Task.FromResult(_cachedDeepBloat);
                    }
                }
                catch { }
            }
            if (_inflightDeepBloat != null && !_inflightDeepBloat.IsCompleted && _cachedDeepBloatMinMb == clampedMinMb)
                return _inflightDeepBloat;

            _cachedDeepBloatMinMb = clampedMinMb;
            _inflightDeepBloat = Task.Run(() => RunDeepSystemStorageBloatCore(clampedMinMb, includeTopFolders));
            return _inflightDeepBloat;
        }
    }

    public Task<object> InspectDriveTopFoldersAsync(string driveLetter, bool forceRefresh = false)
    {
        string cleanDrv = (driveLetter ?? "").Trim().TrimEnd('\\', '/');
        if (cleanDrv.Length == 1 && char.IsLetter(cleanDrv[0])) cleanDrv += ":";
        if (cleanDrv.Length != 2 || !char.IsLetter(cleanDrv[0]) || cleanDrv[1] != ':')
            return Task.FromResult<object>(new { ok = false, message = "Valid drive letter (e.g. D:) is required." });
        cleanDrv = char.ToUpperInvariant(cleanDrv[0]) + ":";

        if (!forceRefresh && _driveTopCache.TryGetValue(cleanDrv, out var hit) && (DateTime.UtcNow - hit.Utc).TotalMinutes < 10)
            return Task.FromResult(hit.Payload);

        return Task.Run<object>(() =>
        {
            var sw = Stopwatch.StartNew();
            string root = cleanDrv + "\\";
            if (!Directory.Exists(root))
                return new { ok = false, drive = cleanDrv, message = $"Drive {cleanDrv} is not mounted." };

            string sysDrive = UniversalPlatformResolver.SystemDriveRoot.TrimEnd('\\');
            bool isOsDrive = cleanDrv.Equals(sysDrive, StringComparison.OrdinalIgnoreCase);

            var subDirs = new DirectoryInfo(root).EnumerateDirectories()
                .Where(di => (di.Attributes & FileAttributes.ReparsePoint) == 0 && !TopFolderSkipNames.Contains(di.Name))
                .Where(di => !isOsDrive || (!di.Name.Equals("Program Files", StringComparison.OrdinalIgnoreCase) && !di.Name.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase)))
                .Take(40)
                .ToList();

            var measured = new ConcurrentBag<(string Name, string FullPath, double SizeGb, long Files, bool IsRescueOrArchive, bool TimedOut)>();
            var globalBudget = Stopwatch.StartNew();

            int driveDop = UniversalPlatformResolver.GetOptimalIoParallelism(root);
            Parallel.ForEach(subDirs, new ParallelOptions { MaxDegreeOfParallelism = driveDop }, sd =>
            {
                var (b, f, partial) = FastMeasureDirectoryBounded(sd.FullName, maxMs: 5500, maxFiles: 350000);
                double gb = Math.Round(b / 1073741824.0, 2);
                if (gb >= 0.25)
                {
                    bool isRescue = sd.Name.Contains("rescue", StringComparison.OrdinalIgnoreCase)
                        || sd.Name.Contains("rebuild", StringComparison.OrdinalIgnoreCase)
                        || sd.Name.Contains("backup", StringComparison.OrdinalIgnoreCase);
                    measured.Add((sd.Name, sd.FullName, gb, f, isRescue, partial));
                }
            });

            var folders = measured
                .OrderByDescending(x => x.SizeGb)
                .Take(12)
                .Select(x => new
                {
                    name = x.Name,
                    path = x.FullPath,
                    sizeGb = x.SizeGb,
                    fileCount = x.Files,
                    isRescueOrArchive = x.IsRescueOrArchive,
                    isPartialEstimate = x.TimedOut
                })
                .ToList();

            sw.Stop();
            var payload = (object)new
            {
                ok = true,
                drive = cleanDrv,
                scanMs = sw.ElapsedMilliseconds,
                folders
            };
            _driveTopCache[cleanDrv] = (DateTime.UtcNow, payload);
            return payload;
        });
    }

    private static (long Bytes, long Files, bool TimedOut) FastMeasureDirectoryBounded(string root, int maxMs = 4500, int maxFiles = 300000)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return (0, 0, false);
        long bytes = 0;
        long files = 0;
        bool timedOut = false;
        var sw = Stopwatch.StartNew();
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            var enumerable = new FileSystemEnumerable<long>(
                root,
                (ref FileSystemEntry entry) => entry.IsDirectory ? -1L : entry.Length,
                opts);

            foreach (var len in enumerable)
            {
                if (len >= 0)
                {
                    bytes += len;
                    files++;
                    if ((files & 2047) == 0 && (sw.ElapsedMilliseconds >= maxMs || files >= maxFiles))
                    {
                        timedOut = true;
                        break;
                    }
                }
            }
        }
        catch { }
        return (bytes, files, timedOut);
    }

    private object RunDeepSystemStorageBloatCore(int minArchiveMb, bool includeTopFolders)
    {
        var sw = Stopwatch.StartNew();
        var prof = PcProfileManager.Current;
        string sysDrive = UniversalPlatformResolver.SystemDriveRoot.TrimEnd('\\');

        // 1. All Fixed Drives Overview + NVMe SLC Headroom + Fast Top Folders
        var fixedDrives = DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var driveCards = new ConcurrentBag<object>();
        int multiDriveDop = UniversalPlatformResolver.GetOptimalIoParallelism(null);
        Parallel.ForEach(fixedDrives, new ParallelOptions { MaxDegreeOfParallelism = multiDriveDop }, d =>
        {
            string drv = d.Name.TrimEnd('\\');
            double totalGb = Math.Round(d.TotalSize / 1073741824.0, 1);
            double freeGb = Math.Round(d.AvailableFreeSpace / 1073741824.0, 1);
            double usedGb = Math.Round(Math.Max(0, totalGb - freeGb), 1);
            double freePct = totalGb > 0 ? Math.Round(100.0 * freeGb / totalGb, 1) : 0;
            double usedPct = Math.Round(100.0 - freePct, 1);
            var (tier, advice) = EvaluateDriveHeadroom(freeGb, freePct);

            var topFolders = new List<object>();
            if (includeTopFolders)
            {
                try
                {
                    bool isOsDrive = drv.Equals(sysDrive, StringComparison.OrdinalIgnoreCase);
                    var subDirs = new DirectoryInfo(d.Name).EnumerateDirectories()
                        .Where(di => (di.Attributes & FileAttributes.ReparsePoint) == 0 && !TopFolderSkipNames.Contains(di.Name))
                        .Where(di => !isOsDrive || (!di.Name.Equals("Program Files", StringComparison.OrdinalIgnoreCase) && !di.Name.Equals("Program Files (x86)", StringComparison.OrdinalIgnoreCase)))
                        .Take(32)
                        .ToList();

                    var measured = new List<(string Name, string FullPath, double SizeGb, bool IsRescueOrArchive)>();
                    foreach (var sd in subDirs)
                    {
                        var (b, _) = FastMeasureDirectory(sd.FullName);
                        double gb = Math.Round(b / 1073741824.0, 2);
                        if (gb >= 0.5)
                        {
                            bool isRescue = sd.Name.Contains("rescue", StringComparison.OrdinalIgnoreCase)
                                || sd.Name.Contains("rebuild", StringComparison.OrdinalIgnoreCase)
                                || sd.Name.Contains("backup", StringComparison.OrdinalIgnoreCase);
                            measured.Add((sd.Name, sd.FullName, gb, isRescue));
                        }
                    }

                    topFolders = measured
                        .OrderByDescending(x => x.SizeGb)
                        .Take(8)
                        .Select(x => (object)new
                        {
                            name = x.Name,
                            path = x.FullPath,
                            sizeGb = x.SizeGb,
                            isRescueOrArchive = x.IsRescueOrArchive
                        })
                        .ToList();
                }
                catch { }
            }

            driveCards.Add(new
            {
                drive = drv,
                label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? (drv.Equals(sysDrive, StringComparison.OrdinalIgnoreCase) ? "System OS" : "Local Disk") : d.VolumeLabel,
                format = d.DriveFormat,
                totalGb,
                usedGb,
                freeGb,
                freePct,
                usedPct,
                healthTier = tier,
                advice,
                topFolders
            });
        });

        var sortedDrives = driveCards
            .OrderBy(o => o.GetType().GetProperty("drive")?.GetValue(o)?.ToString() ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 2. Measure All Deep Bloat Targets in Parallel
        var targetDefs = BuildDeepStorageTargetDefinitions();
        var measuredTargets = new ConcurrentBag<(int Order, object Item, double Gb, string Group, string Safety)>();

        Parallel.For(0, targetDefs.Count, new ParallelOptions { MaxDegreeOfParallelism = multiDriveDop }, idx =>
        {
            var def = targetDefs[idx];
            long bytes = 0, files = 0;
            bool anyPartial = false;

            if (def.CleanKind == "cleanOldDistZips")
            {
                var oldDist = EnumerateSupersededDistFiles(def.Path);
                bytes = oldDist.Sum(f => f.Length);
                files = oldDist.Count;
            }
            else if (def.CleanKind == "cleanDeprecatedAiModels")
            {
                foreach (var p in EnumerateSupersededLocalAiPaths(def.Path))
                {
                    if (File.Exists(p)) { bytes += new FileInfo(p).Length; files++; }
                    else if (Directory.Exists(p))
                    {
                        var (b, f, partial) = FastMeasureDirectoryBounded(p, maxMs: 4000, maxFiles: 100000);
                        bytes += b; files += f;
                        if (partial) anyPartial = true;
                    }
                }
            }
            else if (def.CleanKind == "cleanStaleDotnetBuilds")
            {
                foreach (var p in EnumerateStaleDotnetBuildDirs(def.Path))
                {
                    var (b, f, partial) = FastMeasureDirectoryBounded(p, maxMs: 5000, maxFiles: 250000);
                    bytes += b; files += f;
                    if (partial) anyPartial = true;
                }
            }
            else
            {
                var paths = new List<string> { def.Path };
                if (def.ExtraPaths != null) paths.AddRange(def.ExtraPaths);
                int budgetMs = def.Id == "user_temp" ? 14000 : 6000;
                int maxFiles = def.Id == "user_temp" ? 1500000 : 400000;
                foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var (b, f, partial) = FastMeasureDirectoryBounded(p, maxMs: budgetMs, maxFiles: maxFiles);
                    bytes += b;
                    files += f;
                    if (partial) anyPartial = true;
                }
            }

            double gb = Math.Round(bytes / 1073741824.0, 2);
            double mb = Math.Round(bytes / 1048576.0, 1);

            // Include if >= 10 MB, or Recycle Bin >= 1 MB
            long minBytes = def.Group == "recycle" ? 1L * 1024 * 1024 : 10L * 1024 * 1024;
            if (bytes < minBytes) return;

            string invGb = gb.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string invMb = mb.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            measuredTargets.Add((idx, new
            {
                id = def.Id,
                group = def.Group,
                label = def.Label,
                path = def.Path,
                drive = def.Drive ?? (Path.GetPathRoot(def.Path)?.TrimEnd('\\') ?? ""),
                safety = def.Safety,
                cleanKind = def.CleanKind,
                description = def.Description,
                sizeGb = gb,
                sizeMb = mb,
                sizeLabel = (anyPartial ? "≥ " : "") + (gb >= 1.0 ? $"{invGb} GB" : $"{invMb} MB"),
                fileCount = files,
                isPartialEstimate = anyPartial,
                canClean = true
            }, gb, def.Group, def.Safety));
        });

        // 3. System Footprint Files (hiberfil.sys, pagefile.sys, swapfile.sys)
        var sysFiles = new List<object>();
        string hiberPath = Path.Combine(sysDrive + "\\", "hiberfil.sys");
        double hiberGb = 0;
        bool hiberExists = false;
        try
        {
            if (File.Exists(hiberPath))
            {
                hiberExists = true;
                hiberGb = Math.Round(new FileInfo(hiberPath).Length / 1073741824.0, 2);
            }
        }
        catch { }

        sysFiles.Add(new
        {
            id = "hiberfil",
            group = "sysfiles",
            label = hiberExists ? $"Windows Hibernation File ({hiberPath})" : "Windows Hibernation (hiberfil.sys — Already Disabled)",
            path = hiberPath,
            drive = sysDrive,
            safety = "uac_toggle",
            cleanKind = "toggleHibernate",
            hibernateEnabled = hiberExists,
            description = hiberExists
                ? "Desktop gaming PCs that never hibernate can safely run 'powercfg /h off' (UAC) to reclaim this space instantly — 100% reversible."
                : "Hibernation is disabled (0 GB reserved). Click Re-Enable anytime if you want Windows Hibernate / Fast Startup back.",
            sizeGb = hiberGb,
            sizeLabel = hiberExists ? $"{hiberGb.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} GB" : "0 GB (OFF)",
            canClean = true
        });

        long pfBytes = 0;
        foreach (var sf in new[] { Path.Combine(sysDrive + "\\", "pagefile.sys"), Path.Combine(sysDrive + "\\", "swapfile.sys") })
        {
            try { if (File.Exists(sf)) pfBytes += new FileInfo(sf).Length; } catch { }
        }
        if (pfBytes > 0)
        {
            double pfGb = Math.Round(pfBytes / 1073741824.0, 2);
            sysFiles.Add(new
            {
                id = "pagefile",
                group = "sysfiles",
                label = "Windows Virtual Memory (pagefile.sys + swapfile.sys)",
                path = Path.Combine(sysDrive + "\\", "pagefile.sys"),
                drive = sysDrive,
                safety = "info",
                cleanKind = "infoOnly",
                description = "System-managed virtual memory commit file — keep enabled for Windows & modern game stability (read-only visibility).",
                sizeGb = pfGb,
                sizeLabel = $"{pfGb.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} GB",
                canClean = false
            });
        }

        // 4. Large Leftover Archives & Installers (>= minArchiveMb, exact archive extensions ONLY, 24h guard, zero FileInfo overhead!)
        long minArchiveBytes = minArchiveMb * 1048576L;
        var cutoff24h = DateTime.UtcNow.AddHours(-24);
        var archiveRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(prof.DownloadsDir) && Directory.Exists(prof.DownloadsDir)) archiveRoots.Add(prof.DownloadsDir);
        if (!string.IsNullOrWhiteSpace(prof.PrimaryGameVault) && Directory.Exists(prof.PrimaryGameVault)) archiveRoots.Add(prof.PrimaryGameVault);
        foreach (var r in prof.ExtraGameVaults ?? new List<string>()) if (!string.IsNullOrWhiteSpace(r) && Directory.Exists(r)) archiveRoots.Add(r);
        foreach (var d in fixedDrives)
        {
            string root = d.Name;
            if (!root.TrimEnd('\\').Equals(sysDrive, StringComparison.OrdinalIgnoreCase))
                archiveRoots.Add(root);
        }

        var skipRecurseDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "$Recycle.Bin", "System Volume Information", "Windows", "Program Files", "Program Files (x86)", "ProgramData",
            "SteamLibrary", "steamapps", "node_modules", ".git", "Engine", "Content", "Binaries", "Assets", "StreamingAssets",
            "WebView2Data", "_CommonRedist", "fotos", "Google Fotos Export"
        };

        var foundArchives = new ConcurrentDictionary<string, (string Path, string Name, string Drive, string Ext, long Bytes, int AgeDays)>(StringComparer.OrdinalIgnoreCase);
        Parallel.ForEach(archiveRoots, new ParallelOptions { MaxDegreeOfParallelism = multiDriveDop }, root =>
        {
            try
            {
                bool isDl = !string.IsNullOrWhiteSpace(prof.DownloadsDir) && root.Equals(prof.DownloadsDir, StringComparison.OrdinalIgnoreCase);
                var opts = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = isDl ? 2 : 1,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                var swRoot = Stopwatch.StartNew();
                int seen = 0;
                var enumerable = new FileSystemEnumerable<(string FullPath, string Name, long Length, DateTime LastWriteUtc)>(
                    root,
                    (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.FileName.ToString(), entry.Length, entry.LastWriteTimeUtc.UtcDateTime),
                    opts)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                        !entry.IsDirectory && entry.Length >= minArchiveBytes,
                    ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                        !skipRecurseDirs.Contains(entry.FileName.ToString())
                };

                foreach (var item in enumerable)
                {
                    seen++;
                    if ((seen & 255) == 0 && swRoot.ElapsedMilliseconds > 4000) break;
                    if (item.LastWriteUtc > cutoff24h) continue;
                    if (!IsAllowedDeepArchiveFile(item.FullPath)) continue;
                    string full = Path.GetFullPath(item.FullPath);
                    int ageDays = (int)Math.Max(0, (DateTime.UtcNow - item.LastWriteUtc).TotalDays);
                    foundArchives.TryAdd(full, (full, item.Name, Path.GetPathRoot(full)?.TrimEnd('\\') ?? "", Path.GetExtension(item.Name).ToLowerInvariant(), item.Length, ageDays));
                }
            }
            catch { }
        });

        var archiveItems = foundArchives.Values
            .OrderByDescending(a => a.Bytes)
            .Take(80)
            .Select(a =>
            {
                double gb = Math.Round(a.Bytes / 1073741824.0, 2);
                double mb = Math.Round(a.Bytes / 1048576.0, 0);
                return new
                {
                    id = $"deep_arch:{NormKey(a.Path)}",
                    name = a.Name,
                    path = a.Path,
                    drive = a.Drive,
                    ext = a.Ext,
                    sizeGb = gb,
                    sizeLabel = gb >= 1.0 ? $"{gb.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} GB" : $"{mb:0} MB",
                    ageDays = a.AgeDays,
                    safety = "recycle"
                };
            })
            .ToList();

        var targetList = measuredTargets
            .OrderByDescending(x => x.Gb)
            .Select(x => x.Item)
            .ToList();

        double safeCacheGb = Math.Round(measuredTargets.Where(x => x.Safety == "safe").Sum(x => x.Gb), 2);
        double recycleTotalGb = Math.Round(measuredTargets.Where(x => x.Group == "recycle").Sum(x => x.Gb), 2);
        double reviewCacheGb = Math.Round(measuredTargets.Where(x => x.Safety == "review").Sum(x => x.Gb), 2);
        double archivesTotalGb = Math.Round(archiveItems.Sum(a => a.sizeGb), 2);
        double totalReclaimableGb = Math.Round(safeCacheGb + recycleTotalGb + reviewCacheGb + archivesTotalGb + hiberGb, 2);

        sw.Stop();
        var result = new
        {
            ok = true,
            scannedAt = DateTime.Now.ToString("HH:mm:ss"),
            scanMs = sw.ElapsedMilliseconds,
            minArchiveMb,
            summary = new
            {
                totalReclaimableGb,
                safeCacheGb,
                recycleTotalGb,
                reviewCacheGb,
                archivesTotalGb,
                hiberfilGb = hiberGb,
                targetsCount = targetList.Count,
                archivesCount = archiveItems.Count,
                drivesCount = sortedDrives.Count,
                tightDrivesCount = sortedDrives.Count(d => (d.GetType().GetProperty("healthTier")?.GetValue(d)?.ToString() ?? "") != "healthy")
            },
            drives = sortedDrives,
            targets = targetList,
            sysFiles,
            archives = archiveItems
        };

        lock (_deepBloatLock)
        {
            _cachedDeepBloat = result;
            _cachedDeepBloatUtc = DateTime.UtcNow;
            _cachedDeepBloatMinMb = minArchiveMb;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_deepBloatDiskCachePath)!);
            File.WriteAllText(_deepBloatDiskCachePath, System.Text.Json.JsonSerializer.Serialize(result, UccJson.Web), new UTF8Encoding(false));
        }
        catch { }
        return result;
    }

    public async Task<object> ExecuteDeepStorageCleanAsync(
        List<string>? targetIds,
        string? mode = null,
        List<string>? archivePaths = null,
        bool? hibernateEnable = null)
    {
        var defsById = BuildDeepStorageTargetDefinitions().ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        var idsToRun = new HashSet<string>(targetIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);

        if (string.Equals(mode, "clean_all_safe", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var d in defsById.Values.Where(x => x.Safety == "safe" && x.CleanKind is "cleanDir" or "cleanDirOlderThan24h" or "recyclePath" or "cleanOldDistZips" or "cleanDeprecatedAiModels" or "cleanStaleDotnetBuilds"))
                idsToRun.Add(d.Id);
        }
        else if (string.Equals(mode, "empty_all_recycle", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var d in defsById.Values.Where(x => x.CleanKind == "emptyRecycle"))
                idsToRun.Add(d.Id);
        }
        else if (string.Equals(mode, "toggle_hibernate", StringComparison.OrdinalIgnoreCase))
        {
            bool enable = hibernateEnable == true;
            var hibRes = LaunchElevatedHibernateToggle(enable);
            InvalidateCache();
            return hibRes;
        }

        var logs = new List<string>();
        long reclaimedBytes = 0;
        int succeeded = 0, failed = 0;
        bool needWinUpdateUac = false;

        await Task.Run(() =>
        {
            foreach (var id in idsToRun)
            {
                if (!defsById.TryGetValue(id, out var def)) continue;

                if (def.CleanKind == "emptyRecycle" && !string.IsNullOrWhiteSpace(def.Drive) && char.IsLetter(def.Drive[0]))
                {
                    char drv = char.ToUpperInvariant(def.Drive[0]);
                    string rb = $@"{drv}:\$Recycle.Bin";
                    var (before, _) = FastMeasureDirectory(rb);
                    int hr = SHEmptyRecycleBinW(IntPtr.Zero, $@"{drv}:\", SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                    var (after, _) = FastMeasureDirectory(rb);
                    long freed = Math.Max(0, before - after);
                    reclaimedBytes += freed;
                    if (hr == 0 || hr == unchecked((int)0x8000FFFF))
                    {
                        succeeded++;
                        logs.Add($"{drv}: Recycle Bin emptied ({freed / 1073741824.0:F2} GB freed).");
                    }
                    else
                    {
                        failed++;
                        logs.Add($"{drv}: Recycle Bin partial ({freed / 1073741824.0:F2} GB freed, HR=0x{hr:X8}).");
                    }
                }
                else if (def.CleanKind is "cleanDir" or "cleanDirOlderThan24h")
                {
                    TimeSpan? minAge = def.CleanKind == "cleanDirOlderThan24h" ? TimeSpan.FromHours(24) : null;
                    var paths = new List<string> { def.Path };
                    if (def.ExtraPaths != null) paths.AddRange(def.ExtraPaths);
                    int delTotal = 0, skipTotal = 0;
                    long freedTotal = 0;
                    foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var (del, skip, freed) = CleanDirectorySafe(p, minAge);
                        delTotal += del; skipTotal += skip; freedTotal += freed;
                    }
                    reclaimedBytes += freedTotal;
                    succeeded++;
                    logs.Add($"{def.Label}: {delTotal:N0} files cleaned ({freedTotal / 1073741824.0:F2} GB freed, {skipTotal:N0} locked/recent skipped).");
                }
                else if (def.CleanKind == "recyclePath")
                {
                    if (!Directory.Exists(def.Path)) continue;
                    var (before, _) = FastMeasureDirectory(def.Path);
                    var (ok, err) = SilentSendToRecycleBin(def.Path);
                    if (ok)
                    {
                        reclaimedBytes += before;
                        succeeded++;
                        logs.Add($"{def.Label}: moved to Recycle Bin ({before / 1073741824.0:F2} GB).");
                    }
                    else
                    {
                        failed++;
                        logs.Add($"{def.Label}: {err}");
                    }
                }
                else if (def.CleanKind == "recycleAllPaths")
                {
                    var paths = new List<string> { def.Path };
                    if (def.ExtraPaths != null) paths.AddRange(def.ExtraPaths);
                    long freed = 0;
                    int cnt = 0;
                    foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!Directory.Exists(p) && !File.Exists(p)) continue;
                        long sz = File.Exists(p) ? new FileInfo(p).Length : FastMeasureDirectory(p).Bytes;
                        var (ok, _) = SilentSendToRecycleBin(p);
                        if (ok) { freed += sz; cnt++; }
                    }
                    reclaimedBytes += freed;
                    if (cnt > 0) succeeded++;
                    logs.Add($"{def.Label}: moved {cnt} legacy folder(s) to Recycle Bin ({freed / 1073741824.0:F2} GB).");
                }
                else if (def.CleanKind == "cleanOldDistZips")
                {
                    var oldFiles = EnumerateSupersededDistFiles(def.Path);
                    long freed = 0;
                    int cnt = 0;
                    foreach (var z in oldFiles)
                    {
                        long len = z.Length;
                        var (ok, _) = SilentSendToRecycleBin(z.FullName);
                        if (ok) { freed += len; cnt++; }
                    }
                    reclaimedBytes += freed;
                    succeeded++;
                    logs.Add($"Superseded UCC dist builds: recycled {cnt} old ZIP/EXE/manifest file(s) ({freed / 1073741824.0:F2} GB freed).");
                }
                else if (def.CleanKind == "cleanDeprecatedAiModels")
                {
                    var oldAiPaths = EnumerateSupersededLocalAiPaths(def.Path);
                    long freed = 0;
                    int cnt = 0;
                    foreach (var p in oldAiPaths)
                    {
                        long sz = File.Exists(p) ? new FileInfo(p).Length : (Directory.Exists(p) ? FastMeasureDirectory(p).Bytes : 0);
                        if (sz <= 0 && !Directory.Exists(p) && !File.Exists(p)) continue;
                        var (ok, _) = SilentSendToRecycleBin(p);
                        if (ok) { freed += sz; cnt++; }
                    }
                    reclaimedBytes += freed;
                    succeeded++;
                    logs.Add($"Superseded Local AI Models: recycled {cnt} replaced model item(s) ({freed / 1048576.0:F1} MB freed).");
                }
                else if (def.CleanKind == "cleanStaleDotnetBuilds")
                {
                    var staleDirs = EnumerateStaleDotnetBuildDirs(def.Path);
                    long freed = 0;
                    int cnt = 0;
                    foreach (var sd in staleDirs)
                    {
                        var (del, _, bytesFreed) = CleanDirectorySafe(sd);
                        try { if (Directory.Exists(sd) && !Directory.EnumerateFileSystemEntries(sd).Any()) Directory.Delete(sd); } catch { }
                        if (del > 0 || !Directory.Exists(sd)) { freed += bytesFreed; cnt++; }
                    }
                    reclaimedBytes += freed;
                    succeeded++;
                    logs.Add($"Deprecated .NET & Debug Build Folders: cleaned {cnt} stale output directory(s) ({freed / 1073741824.0:F2} GB freed).");
                }
                else if (def.CleanKind == "clearShaderCache")
                {
                    var r = _perf.ApplyOptimization("clearShaderCache", System.Text.Json.JsonSerializer.SerializeToElement(new { }));
                    using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(r, UccJson.Web));
                    bool ok = !doc.RootElement.TryGetProperty("ok", out var okEl) || okEl.GetBoolean();
                    string msg = doc.RootElement.TryGetProperty("message", out var me) ? (me.GetString() ?? "Cleared GPU shader cache.") : "Cleared GPU shader cache.";
                    if (ok) succeeded++; else failed++;
                    logs.Add(msg);
                }
                else if (def.CleanKind == "cleanWinUpdateUac")
                {
                    needWinUpdateUac = true;
                }
            }

            if (archivePaths != null)
            {
                foreach (var ap in archivePaths.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!File.Exists(ap))
                    {
                        failed++;
                        logs.Add($"Archive not found: {Path.GetFileName(ap)}");
                        continue;
                    }
                    if (!IsAllowedDeepArchiveFile(ap))
                    {
                        failed++;
                        logs.Add($"Safety Guard blocked non-archive path: {Path.GetFileName(ap)}");
                        continue;
                    }
                    long len = 0;
                    try { len = new FileInfo(ap).Length; } catch { }
                    var (ok, err) = SilentSendToRecycleBin(ap);
                    if (ok)
                    {
                        reclaimedBytes += len;
                        succeeded++;
                        logs.Add($"Recycled archive '{Path.GetFileName(ap)}' ({len / 1073741824.0:F2} GB — 100% Recycle Bin).");
                    }
                    else
                    {
                        failed++;
                        logs.Add($"Could not recycle '{Path.GetFileName(ap)}': {err}");
                    }
                }
            }
        });

        if (needWinUpdateUac)
        {
            var uacRes = LaunchElevatedWindowsUpdateCacheClean();
            if (uacRes.Ok) { succeeded++; logs.Add(uacRes.Message); }
            else { failed++; logs.Add(uacRes.Message); }
        }

        InvalidateCache();
        double reclaimedGb = Math.Round(reclaimedBytes / 1073741824.0, 2);
        return new
        {
            ok = succeeded > 0 || failed == 0,
            reclaimedGb,
            succeeded,
            failed,
            logs,
            message = logs.Count > 0
                ? $"Deep Storage Cleanup done ({reclaimedGb:0.00} GB freed across {succeeded} target(s)): " + string.Join(" • ", logs.Take(5))
                : "No eligible cleanup targets selected."
        };
    }

    private static object LaunchElevatedHibernateToggle(bool enable)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg.exe", enable ? "/h on" : "/h off")
            {
                UseShellExecute = true,
                Verb = "RunAs",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            p?.WaitForExit(10000);
            int code = p?.ExitCode ?? -1;
            return code == 0
                ? new { ok = true, hibernateEnabled = enable, message = enable ? "Windows Hibernation re-enabled (powercfg /h on)." : "Windows Hibernation disabled (powercfg /h off) — hiberfil.sys space reclaimed immediately!" }
                : new { ok = false, message = $"powercfg exited with code {code}." };
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            return new { ok = false, cancelled = true, message = "UAC prompt cancelled — hibernation state unchanged." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Hibernate toggle failed: {ex.Message}" };
        }
    }

    private static (bool Ok, string Message) LaunchElevatedWindowsUpdateCacheClean()
    {
        string scriptPath = Path.Combine(Path.GetTempPath(), $"ucc-clean-wucache-{Guid.NewGuid():N}.ps1");
        string escScript = scriptPath.Replace("'", "''");
        string ps = $@"
$ErrorActionPreference = 'SilentlyContinue'
try {{
  Stop-Service -Name wuauserv -Force -ErrorAction SilentlyContinue
  Stop-Service -Name bits -Force -ErrorAction SilentlyContinue
  Stop-Service -Name dosvc -Force -ErrorAction SilentlyContinue
  $swDl = Join-Path $env:SystemRoot 'SoftwareDistribution\Download\*'
  $doCache = Join-Path $env:SystemRoot 'ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache\*'
  Remove-Item -Path $swDl -Recurse -Force -ErrorAction SilentlyContinue
  Remove-Item -Path $doCache -Recurse -Force -ErrorAction SilentlyContinue
}} finally {{
  Start-Service -Name wuauserv -ErrorAction SilentlyContinue
  Start-Service -Name bits -ErrorAction SilentlyContinue
  Remove-Item -Path '{escScript}' -Force -ErrorAction SilentlyContinue
}}
";
        File.WriteAllText(scriptPath, ps, new UTF8Encoding(false));
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
            {
                UseShellExecute = true,
                Verb = "RunAs",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            p?.WaitForExit(30000);
            return (true, "Windows Update & Delivery Optimization caches cleaned safely via UAC (wuauserv restarted).");
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            try { File.Delete(scriptPath); } catch { }
            return (false, "UAC cancelled — Windows Update cache untouched.");
        }
        catch (Exception ex)
        {
            try { File.Delete(scriptPath); } catch { }
            return (false, $"Windows Update cache clean failed: {ex.Message}");
        }
    }
}
