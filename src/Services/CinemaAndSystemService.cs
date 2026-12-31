using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public record FilmEntry(
    string Id,
    string Title,
    string Year,
    string FilePath,
    string FolderPath,
    string DriveBadge,
    double SizeGb,
    bool Is4K,
    bool IsHdrOrDoVi,
    bool IsArchivalMaster,
    bool HasExternalSub,
    string RecommendedProfile,
    long FileAddedTs = 0
);

public sealed class CinemaUserState
{
    public HashSet<string> Watchlist { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Watched { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> AutoFinished { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> ProgressPct { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string LastPlayedId { get; set; } = "";
    public Dictionary<string, long> LastWatchedTs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> WifeScores { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> HusbandScores { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Notes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> WatchStatus { get; set; } = new(StringComparer.OrdinalIgnoreCase); // unstarted | in_progress | finished
    public Dictionary<string, string> ResumeAt { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string PreferredAudioLang { get; set; } = "de";
    public string SecondaryAudioLang { get; set; } = "en";
    public string PreferredSubLang { get; set; } = "de";
    public string SecondarySubLang { get; set; } = "en";
    public string SubtitlesMode { get; set; } = "auto"; // "auto" | "off"
    public string DualSubMode { get; set; } = "off";    // "off" | "en" | "tr" | "de" ... (Top+Bottom Bilingual Dual-Subtitles in mpv)
    public bool AutoFetchSubOnPlay { get; set; } = true;
    public Dictionary<string, string> AudioLangOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> SubLangOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> DualSubOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string CinemaPlayer { get; set; } = "mpv"; // "mpv" (Neural 4K) | "mpchc" (MPC-HC64)
    public string MpvUpscaler { get; set; } = "FSRCNNX_x2_16-0-4-1"; // "FSRCNNX_x2_16-0-4-1" (D3D11) | "ArtCNN_C4F32" (Vulkan) | "EWA_Lanczos" (D3D11)
    public bool MpvInverseToneMapping { get; set; } = false; // Optional SDR -> HDR expansion in mpv
}

public sealed record CastMemberDto(string Name, string Role, string PhotoUrl, string Kind);
public sealed record ExternalDubAudioDto(string Lang, string Label, string FileName, string FilePath, double SizeMb);

public sealed class JellyfinBridgeConfig
{
    [JsonPropertyName("serverUrl")]
    public string ServerUrl { get; set; } = "http://127.0.0.1:8096";

    [JsonPropertyName("apiKey")]
    public string ApiKey { get; set; } = "";

    [JsonPropertyName("autoRefreshOnDownload")]
    public bool AutoRefreshOnDownload { get; set; } = true;

    [JsonPropertyName("activeStreamGuard")]
    public bool ActiveStreamGuard { get; set; } = true;
}

public sealed partial class CinemaAndSystemService
{
    private static readonly HttpClient SharedMetaHttp = CreateMetaHttp();
    private static readonly HttpClient OpenSubHttp = CreateOpenSubHttp();
    private static readonly HttpClient LocalLoopbackHttp = CreateLocalLoopbackHttp();

    private static HttpClient CreateLocalLoopbackHttp()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            UseCookies = false,
            MaxConnectionsPerServer = 16,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromMilliseconds(500)
        };
        var c = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
        return c;
    }

    private static HttpClient CreateMetaHttp()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 24);
        var c = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppVersionInfo.UserAgent} (local desktop cinema library)");
        return c;
    }

    private static HttpClient CreateOpenSubHttp()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 16);
        var c = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("TemporaryUserAgent");
        c.DefaultRequestHeaders.Add("X-User-Agent", "TemporaryUserAgent");
        return c;
    }

    private readonly ProcessRunner _runner;
    private CoupleTasteEngineV2? _coupleTaste;
    private List<FilmEntry>? _cachedFilms;
    private volatile bool _ssdDirty;
    public event Action? FilmsCacheInvalidated;

    public void InvalidateFilmsCache()
    {
        _cachedFilms = null;
        _ssdDirty = true;
        try { FilmsCacheInvalidated?.Invoke(); } catch { }
    }

    public void AttachCoupleTasteV2(CoupleTasteEngineV2 svc) => _coupleTaste = svc;
    private volatile List<object>? _cachedBloat;
    private DateTime _lastBloatScan = DateTime.MinValue;
    private volatile bool _bloatScanning;
    private readonly Lock _bloatLock = new();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;
    private readonly string _filmCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "cinema-index-cache.json");
    private readonly string _cinemaUserStatePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "cinema-user-state.json");
    private readonly string _postersCacheDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "posters");
    private readonly string _castCacheDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "film-cast");

    public static string NormalizeLangCode(string? raw)
    {
        return NormalizeSubLang(raw).Iso2;
    }

    public static string BuildMpvLangLine(string? primary, string? secondary = "en")
    {
        string p = string.IsNullOrWhiteSpace(primary) ? "en" : primary.Trim();
        string s = string.IsNullOrWhiteSpace(secondary) ? "en" : secondary.Trim();
        return BuildLangPriorityList(p, s, includeAliases: true);
    }

    private static string BuildLangPriorityList(string primary, string secondary, bool includeAliases = true)
    {
        var (p2, p3, _) = NormalizeSubLang(primary);
        var (s2, s3, _) = NormalizeSubLang(secondary);
        var list = new List<string>();
        void AddAliases(string iso2, string iso3)
        {
            if (!list.Contains(iso2, StringComparer.OrdinalIgnoreCase)) list.Add(iso2);
            if (!list.Contains(iso3, StringComparer.OrdinalIgnoreCase)) list.Add(iso3);
            if (includeAliases)
            {
                if (iso2.Equals("de", StringComparison.OrdinalIgnoreCase) && !list.Contains("deu")) list.Add("deu");
                else if (iso2.Equals("fr", StringComparison.OrdinalIgnoreCase) && !list.Contains("fra")) list.Add("fra");
                else if (iso2.Equals("nl", StringComparison.OrdinalIgnoreCase) && !list.Contains("nld")) list.Add("nld");
            }
        }
        AddAliases(p2, p3);
        AddAliases(s2, s3);
        return string.Join(",", list);
    }

    private static string ResolveEffectiveLang(string? overrideArg, Dictionary<string, string> map, string fid, string globalDefault, bool allowOff = false)
    {
        string raw = !string.IsNullOrWhiteSpace(overrideArg)
            ? overrideArg.Trim().ToLowerInvariant()
            : (map.TryGetValue(fid, out var saved) && !string.IsNullOrWhiteSpace(saved) ? saved.Trim().ToLowerInvariant() : "");
        if (raw is "" or "default") return allowOff && globalDefault.Equals("off", StringComparison.OrdinalIgnoreCase) ? "off" : NormalizeSubLang(globalDefault).Iso2;
        if (allowOff && raw == "off") return "off";
        return NormalizeSubLang(raw).Iso2;
    }

    private static string BuildMpcLangOrder(string primary, string secondary)
    {
        var (_, pIso3, _) = NormalizeSubLang(primary);
        var (_, sIso3, _) = NormalizeSubLang(secondary);
        return pIso3.Equals(sIso3, StringComparison.OrdinalIgnoreCase) ? pIso3 : $"{pIso3} {sIso3}";
    }

    private static readonly Dictionary<string, (string Iso3, string Label)> SubLangMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["de"] = ("ger", "German"),
        ["en"] = ("eng", "English"),
        ["tr"] = ("tur", "Turkish"),
        ["fr"] = ("fre", "French"),
        ["es"] = ("spa", "Spanish"),
        ["it"] = ("ita", "Italian"),
        ["pt"] = ("por", "Portuguese"),
        ["ja"] = ("jpn", "Japanese"),
        ["ko"] = ("kor", "Korean"),
        ["ru"] = ("rus", "Russian"),
        ["ar"] = ("ara", "Arabic"),
        ["nl"] = ("dut", "Dutch"),
        ["pl"] = ("pol", "Polish")
    };

    private static readonly HttpClient PosterHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly SemaphoreSlim PosterGate = new(4, 4);
    private static readonly HashSet<string> NegativePosterLookup = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex TrackerSpamImageRegex = new(
        @"(?i)(yts|yify|torrent|nowpayments|jolly[\s_\.\-]*roger|rarbg|tgx|publichd|sample|back\.(jpg|png)|cd\.(jpg|png))",
        RegexOptions.Compiled);

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m2ts", ".avi", ".webm", ".mov", ".ts", ".wmv", ".mpg"
    };

    private static readonly HashSet<string> SubExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".sub", ".vtt"
    };

    private static readonly HashSet<string> DubAudioExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ac3", ".eac3", ".aac", ".mka", ".mp3", ".dts", ".flac", ".wav", ".ogg", ".opus", ".m4a"
    };

    private UserCustomizationAndRulesService? _userCustom;
    private Wave4SemanticMediaAndHardwareService? _wave4;
    private CloudPartyAndSyncService? _cloudParty;

    public void AttachUserCustomization(UserCustomizationAndRulesService userCustom)
    {
        _userCustom = userCustom;
    }

    public void AttachWave4Semantic(Wave4SemanticMediaAndHardwareService wave4)
    {
        _wave4 = wave4;
    }

    public void AttachCloudPartyForSubtitles(CloudPartyAndSyncService cloudParty)
    {
        _cloudParty = cloudParty;
    }

    public (string AudioLang, string SubLang) GetGlobalLanguages()
    {
        if (!File.Exists(_cinemaUserStatePath)) return ("", "");
        var st = LoadCinemaUserState();
        string a = (st.PreferredAudioLang ?? "").Trim();
        string s = (st.PreferredSubLang ?? "").Trim();
        return (a, s);
    }

    public void SyncGlobalLanguagesFromProfile(string? audioLang, string? subLang)
    {
        var st = LoadCinemaUserState();
        bool changed = false;
        if (!string.IsNullOrWhiteSpace(audioLang))
        {
            string normA = NormalizeSubLang(audioLang).Iso2;
            if (!string.Equals(st.PreferredAudioLang, normA, StringComparison.OrdinalIgnoreCase))
            {
                st.PreferredAudioLang = normA;
                changed = true;
            }
        }
        if (!string.IsNullOrWhiteSpace(subLang))
        {
            string normS = NormalizeSubLang(subLang).Iso2;
            if (!string.Equals(st.PreferredSubLang, normS, StringComparison.OrdinalIgnoreCase))
            {
                st.PreferredSubLang = normS;
                changed = true;
            }
        }
        if (!changed) return;
        SaveCinemaUserState(st);
        try
        {
            using var mpc = Registry.CurrentUser.CreateSubKey(@"Software\MPC-HC\MPC-HC\Settings");
            mpc.SetValue("AudioLanguageOrder", BuildMpcLangOrder(st.PreferredAudioLang, st.SecondaryAudioLang), RegistryValueKind.String);
            if (!string.Equals(st.SubtitlesMode, "off", StringComparison.OrdinalIgnoreCase))
                mpc.SetValue("SubtitlesLanguageOrder", BuildMpcLangOrder(st.PreferredSubLang, st.SecondarySubLang), RegistryValueKind.String);
        }
        catch { }
        try
        {
            string mpvConf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv", "mpv.conf");
            if (File.Exists(mpvConf))
            {
                string raw = File.ReadAllText(mpvConf);
                string alang = BuildLangPriorityList(st.PreferredAudioLang, st.SecondaryAudioLang, includeAliases: true);
                string slang = BuildLangPriorityList(st.PreferredSubLang, st.SecondarySubLang, includeAliases: true);
                string next = Regex.IsMatch(raw, @"(?m)^alang=.*$") ? Regex.Replace(raw, @"(?m)^alang=.*$", $"alang={alang}") : raw.TrimEnd() + $"\nalang={alang}\n";
                next = Regex.IsMatch(next, @"(?m)^slang=.*$") ? Regex.Replace(next, @"(?m)^slang=.*$", $"slang={slang}") : next.TrimEnd() + $"\nslang={slang}\n";
                if (next != raw) File.WriteAllText(mpvConf, next, new UTF8Encoding(false));
            }
        }
        catch { }
    }

    public CinemaAndSystemService(ProcessRunner runner)
    {
        _runner = runner;
    }

    // --- ZERO-SPIN 1,825+ FILM LIBRARY INDEXER ---
    public List<FilmEntry> GetFilms(bool refreshSsd = false, bool deepScanArchiveHdd = false, bool includeRescueVaults = true)
    {
        if (_ssdDirty)
        {
            refreshSsd = true;
            _ssdDirty = false;
        }
        if (!refreshSsd && !deepScanArchiveHdd && _cachedFilms != null)
            return MergeLiveDownloadsIntoFilms(_cachedFilms);

        if (!refreshSsd && !deepScanArchiveHdd && File.Exists(_filmCachePath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<List<FilmEntry>>(File.ReadAllText(_filmCachePath));
                if (loaded != null && loaded.Count > 0)
                {
                    _cachedFilms = DeduplicateFilms(loaded);
                    return MergeLiveDownloadsIntoFilms(_cachedFilms);
                }
            }
            catch { }
        }

        var list = new List<FilmEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Scan SSD roots recursively (fast ~65 ms, zero mechanical spin!)
        var ssdRoots = new List<(string Path, string Badge)>();
        foreach (var fr in PcProfileManager.Current.FilmRoots)
        {
            string drivePrefix = Path.GetPathRoot(fr)?.TrimEnd('\\') ?? "";
            ssdRoots.Add((fr, string.IsNullOrEmpty(drivePrefix) ? "Local SSD" : $"{drivePrefix} SSD"));
        }
        ssdRoots.Add((Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\E_Root_Films"), "E: SATA SSD"));
        if (includeRescueVaults)
        {
            foreach (var extraVault in PcProfileManager.Current.ExtraFilmVaults)
            {
                string exp = UniversalPlatformResolver.ExpandPortableTokens(extraVault);
                if (!string.IsNullOrWhiteSpace(exp) && Directory.Exists(exp))
                {
                    string dp = Path.GetPathRoot(exp)?.TrimEnd('\\') ?? "Extra";
                    ssdRoots.Add((exp, $"{dp} Extra Vault"));
                }
            }
        }

        foreach (var (root, badge) in ssdRoots)
        {
            if (!Directory.Exists(root)) continue;
            ScanFilmDirectoryRecursive(root, badge, list, seenPaths);
        }

        foreach(string configured in PcProfileManager.Current.MovieDriveRoots)
        {
            if(string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(configured))continue;
            string root=Path.GetFullPath(configured);
            string? drive=Path.GetPathRoot(root);
            if(string.IsNullOrEmpty(drive) || drive.Length!=3 || UniversalPlatformResolver.ShouldSkipSleepingStorage(root))continue;
            string badge=drive.TrimEnd('\\')+" Local";
            bool top=string.Equals(root,drive,StringComparison.OrdinalIgnoreCase);
            if(!Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))continue;
            ScanFilmDirectoryRecursive(root,badge,list,seenPaths,top,true);
            if(!top)continue;
            try
            {
                foreach(string child in Directory.EnumerateDirectories(root,"*",new EnumerationOptions{AttributesToSkip=FileAttributes.System|FileAttributes.Hidden|FileAttributes.ReparsePoint}))
                    if(IsMovieFolderName(Path.GetFileName(child)))ScanFilmDirectoryRecursive(child,badge,list,seenPaths,false,true);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){ /* Removable drive changed. */ }
        }
        // 2. Z_Root_Films on C:\ NVMe (107 items):
        //    If deepScanArchiveHdd == false, read top-level junction folder names & .strm pointers on C:\ WITHOUT touching Z:\ platters!
        string archRoot = PcProfileManager.Current.ArchiveFilmRoot;
        string archFallbackDir = !string.IsNullOrWhiteSpace(archRoot)
            ? archRoot
            : Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\Archive");
        string archDrivePrefix = !string.IsNullOrWhiteSpace(archRoot)
            ? (Path.GetPathRoot(archRoot)?.TrimEnd('\\') ?? "Archive")
            : "Archive";
        string archLabel = $"{archDrivePrefix} Archive HDD";

        string zRootCat = Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\Z_Root_Films");
        if (Directory.Exists(zRootCat))
        {
            if (deepScanArchiveHdd)
            {
                ScanFilmDirectoryRecursive(zRootCat, archLabel, list, seenPaths);
            }
            else
            {
                foreach (var dir in Directory.EnumerateDirectories(zRootCat))
                {
                    var di = new DirectoryInfo(dir);
                    bool isJunction = (di.Attributes & FileAttributes.ReparsePoint) != 0;
                    if (isJunction)
                    {
                        string targetGuess = Path.Combine(archFallbackDir, di.Name);
                        AddParsedFilmEntry(targetGuess, targetGuess, archLabel, 0, false, list, seenPaths, isFolderPlaceholder: true);
                    }
                    else
                    {
                        foreach (var strm in Directory.EnumerateFiles(dir, "*.strm"))
                        {
                            string target = File.ReadAllText(strm).Trim();
                            if (!string.IsNullOrWhiteSpace(target))
                                AddParsedFilmEntry(target, Path.GetDirectoryName(target) ?? archFallbackDir, archLabel, 0, false, list, seenPaths);
                        }
                    }
                }
            }
        }

        // 3. Optional Archive HDD film root (only scan live if deepScanArchiveHdd requested; otherwise merge prior cached entries)
        if (deepScanArchiveHdd && !string.IsNullOrWhiteSpace(archRoot) && Directory.Exists(archRoot))
        {
            ScanFilmDirectoryRecursive(archRoot, archLabel, list, seenPaths);
        }
        else if (!deepScanArchiveHdd && File.Exists(_filmCachePath))
        {
            try
            {
                var prev = JsonSerializer.Deserialize<List<FilmEntry>>(File.ReadAllText(_filmCachePath));
                if (prev != null)
                {
                    foreach (var pf in prev.Where(x => x.DriveBadge.Contains("Archive HDD", StringComparison.OrdinalIgnoreCase)
                                                    || UniversalPlatformResolver.ShouldSkipSleepingStorage(x.FilePath)))
                    {
                        if (seenPaths.Add(pf.FilePath)) list.Add(pf);
                    }
                }
            }
            catch { }
        }

        _cachedFilms = DeduplicateFilms(list);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filmCachePath)!);
            File.WriteAllText(_filmCachePath, JsonSerializer.Serialize(_cachedFilms), new UTF8Encoding(false));
        }
        catch { }

        return MergeLiveDownloadsIntoFilms(_cachedFilms);
    }

    private static List<FilmEntry> MergeLiveDownloadsIntoFilms(List<FilmEntry> baseFilms)
    {
        var merged = new List<FilmEntry>(baseFilms.Count + 8);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in baseFilms)
        {
            long ts = f.FileAddedTs;
            if (ts <= 0 && !f.DriveBadge.Contains("Archive HDD", StringComparison.OrdinalIgnoreCase)
                && !UniversalPlatformResolver.ShouldSkipSleepingStorage(f.FilePath) && !string.IsNullOrWhiteSpace(f.FilePath))
            {
                try
                {
                    if (File.Exists(f.FilePath))
                        ts = Math.Max(new DateTimeOffset(File.GetCreationTimeUtc(f.FilePath)).ToUnixTimeSeconds(),
                                      new DateTimeOffset(File.GetLastWriteTimeUtc(f.FilePath)).ToUnixTimeSeconds());
                }
                catch { }
            }
            var item = ts != f.FileAddedTs ? f with { FileAddedTs = ts } : f;
            if (seen.Add(item.FilePath)) merged.Add(item);
        }

        // Also live-scan DownloadsDir for standalone feature films (>=150 MB, skipping TV episodes S01E01 & samples)
        // so freshly downloaded films like Planet Earth III appear immediately even before moving out of Downloads!
        string dlDir = PcProfileManager.Current.DownloadsDir;
        if (!string.IsNullOrWhiteSpace(dlDir) && Directory.Exists(dlDir))
        {
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 3 };
                foreach (var fp in Directory.EnumerateFiles(dlDir, "*.*", opts))
                {
                    string ext = Path.GetExtension(fp);
                    if (!VideoExts.Contains(ext)) continue;
                    string leaf = Path.GetFileNameWithoutExtension(fp);
                    if (IsBonusOrExtraClip(fp, leaf, 0)) continue;
                    if (Regex.IsMatch(fp, @"(?i)(S\d{1,2}E\d{1,2}|\bSeason\s*\d+\b|\bComplete\s*Series\b)")) continue;
                    var fi = new FileInfo(fp);
                    if (fi.Length < 150L * 1024 * 1024) continue;
                    if (!seen.Add(fp)) continue;

                    string dir = fi.DirectoryName ?? dlDir;
                    bool hasSub = HasNearbySubtitle(dir, leaf);
                    double gb = Math.Round(fi.Length / (1024.0 * 1024 * 1024), 2);
                    long dlTs = Math.Max(new DateTimeOffset(fi.CreationTimeUtc).ToUnixTimeSeconds(),
                                         new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds());
                    var tmpList = new List<FilmEntry>(1);
                    AddParsedFilmEntry(fp, dir, "Downloads", gb, hasSub, tmpList, new HashSet<string>(StringComparer.OrdinalIgnoreCase), false, dlTs);
                    if (tmpList.Count > 0) merged.Add(tmpList[0]);
                }
            }
            catch { }
        }
        return merged;
    }

    public static string NormalizeCatalogJunctionPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string p = path.Trim();
        var prof = PcProfileManager.Current;
        string zCat = Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\Z_Root_Films") + "\\";
        string eRootCat = Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\E_Root_Films") + "\\";
        string dCat = Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\D_Films") + "\\";
        string eCat = Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\E_Films") + "\\";

        string archDrive = !string.IsNullOrWhiteSpace(prof.ArchiveFilmRoot)
            ? (Path.GetPathRoot(prof.ArchiveFilmRoot) ?? prof.ArchiveFilmRoot.TrimEnd('\\') + "\\")
            : "";
        string primaryFilm = !string.IsNullOrWhiteSpace(prof.PrimaryFilmDir)
            ? prof.PrimaryFilmDir.TrimEnd('\\') + "\\"
            : "";
        string secondaryFilm = prof.FilmRoots.Skip(1).FirstOrDefault() is { Length: > 0 } sf
            ? sf.TrimEnd('\\') + "\\"
            : primaryFilm;
        string secondaryDrive = !string.IsNullOrWhiteSpace(secondaryFilm)
            ? (Path.GetPathRoot(secondaryFilm) ?? secondaryFilm)
            : primaryFilm;

        if (!string.IsNullOrEmpty(archDrive) && p.StartsWith(zCat, StringComparison.OrdinalIgnoreCase)) return archDrive + p[zCat.Length..];
        if (!string.IsNullOrEmpty(secondaryDrive) && p.StartsWith(eRootCat, StringComparison.OrdinalIgnoreCase)) return secondaryDrive + p[eRootCat.Length..];
        if (!string.IsNullOrEmpty(primaryFilm) && p.StartsWith(dCat, StringComparison.OrdinalIgnoreCase)) return primaryFilm + p[dCat.Length..];
        if (!string.IsNullOrEmpty(secondaryFilm) && p.StartsWith(eCat, StringComparison.OrdinalIgnoreCase)) return secondaryFilm + p[eCat.Length..];
        return p;
    }

    private static readonly Regex BonusSubfolderRx = new(
        @"(?i)[\\/]((?:DVD|Blu-?Ray)[\s._-]*Extras?|Extras?|Featurettes?|Bonus(?:\s+Features?)?|Behind[\s._-]*the[\s._-]*Scenes?|Deleted[\s._-]*Scenes?|Trailers?|Samples?|Interviews?|Outtakes?|Making[\s._-]*Of)[\\/]",
        RegexOptions.Compiled);

    private static readonly Regex BonusLeafRx = new(
        @"(?i)^(sample|trailer|rarbg\.com|dvd\s*extra\s*[-:]|blu-?ray\s*extra\s*[-:]|featurette\s*[-:]|deleted\s*scenes?\s*[-:]|behind\s*the\s*scenes?\s*[-:]|interview\s*[-:]|(?:img|vid|dsc|mvi|dji|gopr|pxl)[_\-]\d+|\d{1,2}[.\-_]\d{1,2}[.\-_](?:19|20)\d{2}\b|(?:19|20)\d{2}[.\-_]\d{1,2}[.\-_]\d{1,2}(?:[_\-\s]|\b))",
        RegexOptions.Compiled);

    public static bool IsBonusOrExtraClip(string filePath, string title, double sizeGb)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            if (BonusSubfolderRx.IsMatch(filePath)) return true;
            string leaf = Path.GetFileNameWithoutExtension(filePath);
            if (BonusLeafRx.IsMatch(leaf)) return true;
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            if (BonusLeafRx.IsMatch(title)) return true;
            // Catch date-fragment titles (e.g. "16 09" from "16.09.2026 ...") or tiny <350 MB numeric clips
            if (Regex.IsMatch(title.Trim(), @"^(?:0[1-9]|[12]\d|3[01])\s+(?:0[1-9]|1[0-2])$")) return true;
            if (sizeGb > 0 && sizeGb < 0.35 && Regex.IsMatch(title.Trim(), @"^\d{1,2}\s+\d{2}$")) return true;
        }
        return false;
    }

    private static List<FilmEntry> DeduplicateFilms(IEnumerable<FilmEntry> raw)
    {
        var byKey = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in raw)
        {
            string normFile = NormalizeCatalogJunctionPath(f.FilePath);
            string normFolder = NormalizeCatalogJunctionPath(f.FolderPath);
            if (IsBonusOrExtraClip(normFile, f.Title, f.SizeGb)) continue;
            string normId = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(normFile.ToLowerInvariant())))[..12].ToLowerInvariant();
            var fixedEntry = f with { Id = normId, FilePath = normFile, FolderPath = normFolder };

            // Group duplicate Z: folder placeholders vs resolved Z: video files by drive letter + normalized title + year
            string drvPrefix = fixedEntry.DriveBadge.Split(':')[0];
            string cleanKey = $"{drvPrefix}|{Regex.Replace(fixedEntry.Title.ToLowerInvariant(), @"[^a-z0-9]", "")}|{fixedEntry.Year}";
            // Only collapse on cleanKey if one of them is a 0 GB Z: folder placeholder or exact same normalized path
            if (byKey.TryGetValue(normFile, out _)) continue;

            var placeholderMatch = byKey.FirstOrDefault(kv =>
                kv.Value.DriveBadge.StartsWith(drvPrefix + ":", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Regex.Replace(kv.Value.Title, @"[^A-Za-z0-9]", ""), Regex.Replace(fixedEntry.Title, @"[^A-Za-z0-9]", ""), StringComparison.OrdinalIgnoreCase) &&
                (kv.Value.SizeGb == 0 || fixedEntry.SizeGb == 0));

            if (!string.IsNullOrEmpty(placeholderMatch.Key))
            {
                if (fixedEntry.SizeGb > placeholderMatch.Value.SizeGb)
                {
                    byKey.Remove(placeholderMatch.Key);
                    byKey[normFile] = fixedEntry;
                }
                continue;
            }

            byKey[normFile] = fixedEntry;
        }
        return byKey.Values.OrderBy(f => f.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public CinemaUserState LoadCinemaUserState()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_cinemaUserStatePath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var st = JsonSerializer.Deserialize<CinemaUserState>(raw);
                if (st != null)
                {
                    st.Watchlist = new HashSet<string>(st.Watchlist ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
                    st.Watched = new HashSet<string>(st.Watched ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
                    st.AutoFinished = new HashSet<string>(st.AutoFinished ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
                    st.ProgressPct ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    st.ResumeAt ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    st.AudioLangOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    st.SubLangOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    // Scrub legacy corrupted >16h tick-unit ResumeAt strings (e.g. "1066:10:06")
                    var badResumeKeys = st.ResumeAt
                        .Where(kv => {
                            var parts = (kv.Value ?? "").Split(':');
                            return parts.Length == 3 && int.TryParse(parts[0], out int hrs) && hrs >= 16;
                        })
                        .Select(kv => kv.Key)
                        .ToList();
                    if (badResumeKeys.Count > 0)
                    {
                        foreach (var bk in badResumeKeys) st.ResumeAt.Remove(bk);
                        SaveCinemaUserState(st);
                    }
                    return st;
                }
            }
        }
        catch { }
        return new CinemaUserState();
    }

    private void SaveCinemaUserState(CinemaUserState st)
    {
        try
        {
            AtomicJsonStore.WriteJson(_cinemaUserStatePath, st);
        }
        catch { }
    }

    public List<object> GetFilmsForUi(bool refreshSsd = false, bool deepScanArchiveHdd = false)
    {
        var films = GetFilms(refreshSsd, deepScanArchiveHdd, includeRescueVaults: true);
        var st = LoadCinemaUserState();
        var hist = ReadMpcHcMediaHistory();
        return films.Select(f =>
        {
            var entry = LookupHistoryEntry(f.FilePath, hist);
            string manualResume = st.ResumeAt.TryGetValue(f.Id, out var ra) ? ra : "";
            string ws = ResolveWatchStatus(st, f.Id);
            if (ws == "unstarted" && entry != null && entry.PositionMs >= 10000)
                ws = "in_progress";
            string resolvedResume = !string.IsNullOrWhiteSpace(manualResume)
                ? manualResume
                : (ws != "finished" ? (entry?.ResumeFormatted ?? "") : "");
            bool resumeFromHistory = string.IsNullOrWhiteSpace(manualResume) && !string.IsNullOrEmpty(resolvedResume);
            long stTs = st.LastWatchedTs.TryGetValue(f.Id, out var wt)
                ? wt
                : (string.Equals(st.LastPlayedId, f.Id, StringComparison.OrdinalIgnoreCase) ? 1L : 0L);
            long lastTs = Math.Max(stTs, entry?.LastOpenedTs ?? 0);
            var editions = DetectFilmEditions(f.FilePath, f.Title);
            var extSubLangs = DetectFilmSubtitleLanguages(f.FilePath);
            var extDubLangs = DetectFilmDubAudioFiles(f.FilePath).Select(d => d.Lang.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return (object)new
            {
                f.Id,
                f.Title,
                f.Year,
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
                hasDedicatedFolder = !string.IsNullOrWhiteSpace(f.FolderPath) && !IsProtectedLibraryRoot(f.FolderPath),
                f.RecommendedProfile,
                editions,
                editionLabel = editions.FirstOrDefault() ?? "",
                isAlternateCut = IsAlternateCutEdition(editions),
                baseFilmKey = NormalizeBaseFilmKey(f.Title, f.Year),
                isWatchlist = st.Watchlist.Contains(f.Id),
                isWatched = st.Watched.Contains(f.Id),
                autoFinished = st.AutoFinished.Contains(f.Id),
                progressPct = st.ProgressPct.TryGetValue(f.Id, out var pp) ? (int)Math.Round(pp) : (ws == "finished" ? 100 : 0),
                isLastPlayed = string.Equals(st.LastPlayedId, f.Id, StringComparison.OrdinalIgnoreCase),
                lastWatchedTs = lastTs,
                lastWatched = lastTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(lastTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "",
                downloadedTs = f.FileAddedTs,
                downloadedAt = f.FileAddedTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(f.FileAddedTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "",
                wifeScore = st.WifeScores.TryGetValue(f.Id, out var ws2) ? ws2 : 0,
                husbandScore = st.HusbandScores.TryGetValue(f.Id, out var hs) ? hs : 0,
                coupleScore = ComputeCoupleScore(st.WifeScores.TryGetValue(f.Id, out var w2) ? w2 : 0, st.HusbandScores.TryGetValue(f.Id, out var h2) ? h2 : 0),
                notes = st.Notes.TryGetValue(f.Id, out var nt) ? nt : "",
                preferredAudioLang = st.AudioLangOverrides.TryGetValue(f.Id, out var pal) ? pal : "",
                preferredSubLang = st.SubLangOverrides.TryGetValue(f.Id, out var psl) ? psl : "",
                preferredDualSubLang = st.DualSubOverrides.TryGetValue(f.Id, out var pdsl) ? pdsl : "",
                watchStatus = ws,
                resumeAt = resolvedResume,
                resumeFromHistory
            };
        }).ToList();
    }

    public static long ParseResumeToMs(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        string s = text.Trim();
        var parts = s.Split(':');
        try
        {
            if (parts.Length == 3 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double h) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double m) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
                return (long)Math.Max(0, Math.Round((h * 3600 + m * 60 + sec) * 1000.0));
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double m2) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec2))
                return (long)Math.Max(0, Math.Round((m2 * 60 + sec2) * 1000.0));
            if (parts.Length == 1 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double rawSec))
                return (long)Math.Max(0, Math.Round(rawSec * 1000.0));
        }
        catch { }
        return 0;
    }

    public static string FormatMsToTimestamp(long posMs)
    {
        if (posMs < 5000) return "";
        var ts = TimeSpan.FromMilliseconds(posMs);
        return $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    public static MpcHistoryEntry? LookupHistoryEntry(string videoFile, Dictionary<string, MpcHistoryEntry>? history = null)
    {
        if (string.IsNullOrWhiteSpace(videoFile)) return null;
        var map = history ?? ReadMpcHcMediaHistory();
        string norm = NormalizeCatalogJunctionPath(videoFile).ToLowerInvariant();
        if (map.TryGetValue(norm, out var byPath)) return byPath;
        string leaf = Path.GetFileName(videoFile);
        if (!string.IsNullOrWhiteSpace(leaf) && map.TryGetValue(leaf, out var byLeaf)) return byLeaf;
        return null;
    }

    public static long ResolveBestResumeMs(string videoFile, CinemaUserState st, string? explicitResume = null, Dictionary<string, MpcHistoryEntry>? history = null)
    {
        // 1. Explicit timestamp override passed from UI (e.g. unsaved Dossier edit or TV episode Resume At)
        if (!string.IsNullOrWhiteSpace(explicitResume))
        {
            long expMs = ParseResumeToMs(explicitResume);
            if (expMs >= 1000) return expMs;
        }

        string normPath = NormalizeCatalogJunctionPath(videoFile);
        string fid = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(normPath.ToLowerInvariant())))[..12].ToLowerInvariant();

        // 2. Saved manual Resume At for this film
        if (st.ResumeAt.TryGetValue(fid, out var manual) && !string.IsNullOrWhiteSpace(manual))
        {
            long manMs = ParseResumeToMs(manual);
            if (manMs >= 1000) return manMs;
        }

        // 3. Most recent cross-player history (mpv watch-later OR MPC-HC64 MediaHistory), unless marked Finished
        if (ResolveWatchStatus(st, fid) != "finished")
        {
            var entry = LookupHistoryEntry(videoFile, history);
            if (entry != null && entry.PositionMs >= 10000)
                return entry.PositionMs;
        }

        return 0;
    }

    public sealed record MpcHistoryEntry(string FileName, long PositionMs, string ResumeFormatted, long LastOpenedTs);

    public static Dictionary<string, MpcHistoryEntry> ReadMpcHcMediaHistory()
    {
        var map = new Dictionary<string, MpcHistoryEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(@"Software\MPC-HC\MPC-HC\MediaHistory", false);
            if (root == null) return map;
            foreach (var subName in root.GetSubKeyNames())
            {
                try
                {
                    using var sub = root.OpenSubKey(subName, false);
                    string fn = (sub?.GetValue("Filename") as string ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(fn) || fn.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;

                    long posMs = 0;
                    object? posObj = sub?.GetValue("FilePosition");
                    if (posObj is int pi) posMs = pi;
                    else if (posObj is long pl) posMs = pl;
                    else if (posObj is string ps) long.TryParse(ps, out posMs);

                    string lastStr = sub?.GetValue("LastOpened") as string ?? "";
                    long lastTs = DateTimeOffset.TryParse(lastStr, out var dto) ? dto.ToUnixTimeSeconds() : 0;

                    var ts = TimeSpan.FromMilliseconds(Math.Max(0, posMs));
                    string fmt = posMs >= 10000 ? $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}" : "";

                    var entry = new MpcHistoryEntry(fn, posMs, fmt, lastTs);
                    string leaf = Path.GetFileName(fn);
                    if (!string.IsNullOrWhiteSpace(leaf))
                    {
                        if (!map.TryGetValue(leaf, out var prev) || lastTs >= prev.LastOpenedTs)
                            map[leaf] = entry;
                    }
                    string norm = NormalizeCatalogJunctionPath(fn).ToLowerInvariant();
                    if (!map.TryGetValue(norm, out var prevN) || lastTs >= prevN.LastOpenedTs)
                        map[norm] = entry;
                }
                catch { }
            }
        }
        catch { }

        // Also merge mpv watch-later resume files (# <filename> + start=<seconds>)
        try
        {
            string wlDir = Path.Combine(ProcessRunner.GameToolsDir, "mpv-watch-later");
            if (Directory.Exists(wlDir))
            {
                foreach (var wf in Directory.EnumerateFiles(wlDir))
                {
                    try
                    {
                        var lines = File.ReadAllLines(wf);
                        if (lines.Length == 0 || !lines[0].StartsWith("# ")) continue;
                        string fn = lines[0][2..].Trim();
                        if (string.IsNullOrWhiteSpace(fn) || fn.Equals("redirect entry", StringComparison.OrdinalIgnoreCase) || fn.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                            continue;

                        double startSec = 0;
                        foreach (var ln in lines)
                        {
                            if (ln.StartsWith("start=", StringComparison.OrdinalIgnoreCase))
                            {
                                double.TryParse(ln[6..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out startSec);
                                break;
                            }
                        }
                        if (startSec < 10) continue;

                        long posMs = (long)Math.Round(startSec * 1000.0);
                        long lastTs = new DateTimeOffset(File.GetLastWriteTimeUtc(wf)).ToUnixTimeSeconds();
                        var ts = TimeSpan.FromMilliseconds(posMs);
                        string fmt = $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
                        var entry = new MpcHistoryEntry(fn, posMs, fmt, lastTs);

                        string leaf = Path.GetFileName(fn);
                        if (!string.IsNullOrWhiteSpace(leaf) && (!map.TryGetValue(leaf, out var prev) || lastTs >= prev.LastOpenedTs))
                            map[leaf] = entry;
                        string norm = NormalizeCatalogJunctionPath(fn).ToLowerInvariant();
                        if (!map.TryGetValue(norm, out var prevN) || lastTs >= prevN.LastOpenedTs)
                            map[norm] = entry;
                    }
                    catch { }
                }
            }
        }
        catch { }
        return map;
    }

    public static string ResolveWatchStatus(CinemaUserState st, string filmId)
    {
        if (st.WatchStatus.TryGetValue(filmId, out var ws) && ws is "unstarted" or "in_progress" or "finished")
            return ws;
        if (st.Watched.Contains(filmId)) return "finished";
        return "unstarted";
    }

    public static double ComputeCoupleScore(int wife, int husband)
    {
        if (wife > 0 && husband > 0) return Math.Round((wife + husband) / 2.0, 1);
        return Math.Max(wife, husband);
    }

    public object SaveFilmReview(string filmId, bool? isWatched, int? wifeScore, int? husbandScore, string? notes, string? watchStatus = null, string? resumeAt = null, string? preferredAudioLang = null, string? preferredSubLang = null, string? preferredDualSubLang = null)
    {
        if (string.IsNullOrWhiteSpace(filmId)) return new { ok = false, message = "Missing film ID." };
        var st = LoadCinemaUserState();
        if (!string.IsNullOrWhiteSpace(watchStatus) && watchStatus is "unstarted" or "in_progress" or "finished")
        {
            st.WatchStatus[filmId] = watchStatus;
            if (watchStatus == "finished")
            {
                st.Watched.Add(filmId);
                if (!st.LastWatchedTs.ContainsKey(filmId))
                    st.LastWatchedTs[filmId] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
            else
            {
                st.Watched.Remove(filmId);
                if (watchStatus == "in_progress")
                    st.LastWatchedTs[filmId] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
        }
        else if (isWatched.HasValue)
        {
            if (isWatched.Value)
            {
                st.Watched.Add(filmId);
                st.WatchStatus[filmId] = "finished";
                if (!st.LastWatchedTs.ContainsKey(filmId))
                    st.LastWatchedTs[filmId] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
            else
            {
                st.Watched.Remove(filmId);
                st.WatchStatus[filmId] = "unstarted";
            }
        }
        if (resumeAt != null)
        {
            string rt = resumeAt.Trim();
            if (rt.Length > 0) st.ResumeAt[filmId] = rt; else st.ResumeAt.Remove(filmId);
        }
        else if (watchStatus == "finished" || isWatched == true)
        {
            st.ResumeAt.Remove(filmId);
        }
        if (wifeScore.HasValue)
        {
            int w = Math.Clamp(wifeScore.Value, 0, 10);
            if (w > 0) st.WifeScores[filmId] = w; else st.WifeScores.Remove(filmId);
        }
        if (husbandScore.HasValue)
        {
            int h = Math.Clamp(husbandScore.Value, 0, 10);
            if (h > 0) st.HusbandScores[filmId] = h; else st.HusbandScores.Remove(filmId);
        }
        if (notes != null)
        {
            string trimmed = notes.Trim();
            if (trimmed.Length > 0) st.Notes[filmId] = trimmed; else st.Notes.Remove(filmId);
        }
        if (preferredAudioLang != null)
        {
            string al = preferredAudioLang.Trim().ToLowerInvariant();
            if (al is "" or "default") st.AudioLangOverrides.Remove(filmId);
            else st.AudioLangOverrides[filmId] = NormalizeLangCode(al);
        }
        if (preferredSubLang != null)
        {
            string sl = preferredSubLang.Trim().ToLowerInvariant();
            if (sl is "" or "default") st.SubLangOverrides.Remove(filmId);
            else if (sl == "off") st.SubLangOverrides[filmId] = "off";
            else st.SubLangOverrides[filmId] = NormalizeLangCode(sl);
        }
        if (preferredDualSubLang != null)
        {
            string dl = preferredDualSubLang.Trim().ToLowerInvariant();
            if (dl is "" or "default") st.DualSubOverrides.Remove(filmId);
            else if (dl == "off") st.DualSubOverrides[filmId] = "off";
            else st.DualSubOverrides[filmId] = NormalizeLangCode(dl);
        }
        if (watchStatus == "unstarted") st.AutoFinished.Remove(filmId);
        SaveCinemaUserState(st);
        FilmsCacheInvalidated?.Invoke();
        _coupleTaste?.Recompute();

        int ws = st.WifeScores.TryGetValue(filmId, out var wOut) ? wOut : 0;
        int hs = st.HusbandScores.TryGetValue(filmId, out var hOut) ? hOut : 0;
        double cs = ComputeCoupleScore(ws, hs);
        bool wat = st.Watched.Contains(filmId);
        long wts = st.LastWatchedTs.TryGetValue(filmId, out var tOut) ? tOut : 0;
        string savedAudioLang = st.AudioLangOverrides.TryGetValue(filmId, out var paOut) ? paOut : "";
        string savedSubLang = st.SubLangOverrides.TryGetValue(filmId, out var psOut) ? psOut : "";
        string savedDualSubLang = st.DualSubOverrides.TryGetValue(filmId, out var pdOut) ? pdOut : "";
        string resolvedStatus = ResolveWatchStatus(st, filmId);
        _runner.Log("Cinema Diary", $"Saved review for film {filmId}: watched={wat}, Wife={ws}/10, Husband={hs}/10, Audio={(string.IsNullOrEmpty(savedAudioLang) ? "default" : savedAudioLang)}, Sub={(string.IsNullOrEmpty(savedSubLang) ? "default" : savedSubLang)}, DualSub={(string.IsNullOrEmpty(savedDualSubLang) ? "default" : savedDualSubLang)}.");
        LiveEventBus.Emit(
            category: "action_applied",
            title: "Cinema Progress Updated",
            summary: $"Updated film watch status ({resolvedStatus.Replace('_', ' ')}) & preferences.",
            severity: "info",
            refreshTargets: new[] { "films", "quickhub" },
            source: "Cinema");
        return new
        {
            ok = true,
            filmId,
            isWatched = wat,
            watchStatus = resolvedStatus,
            resumeAt = st.ResumeAt.TryGetValue(filmId, out var rOut) ? rOut : "",
            wifeScore = ws,
            husbandScore = hs,
            coupleScore = cs,
            notes = st.Notes.TryGetValue(filmId, out var nOut) ? nOut : "",
            preferredAudioLang = savedAudioLang,
            preferredSubLang = savedSubLang,
            preferredDualSubLang = savedDualSubLang,
            lastWatchedTs = wts,
            lastWatched = wts > 100000 ? DateTimeOffset.FromUnixTimeSeconds(wts).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "",
            message = $"Saved film status ({resolvedStatus.Replace('_', ' ')}) • Couple: {(cs > 0 ? cs + "/10" : "unrated")}!"
        };
    }

    private static readonly HashSet<string> SidecarExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".sub", ".idx", ".vtt", ".sup", ".nfo", ".jpg", ".jpeg", ".png", ".webp",
        ".ac3", ".eac3", ".aac", ".mka", ".mp3", ".dts", ".flac", ".wav", ".ogg", ".opus", ".m4a"
    };

    public static string[] GetProtectedLibraryRoots()
    {
        var p = PcProfileManager.Current;
        var extras = new[]
        {
            p.PrimaryFilmDir,
            p.MusicLibraryDir,
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\Z_Root_Films"),
            Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\E_Root_Films"),
            Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\D_Films"),
            Path.Combine(ProcessRunner.GameToolsDir, @"CinemaCatalog\E_Films"),
            UniversalPlatformResolver.SystemDriveRoot,
            UniversalPlatformResolver.UsersParentDir
        };
        return p.FilmRoots
            .Concat(p.ExtraFilmVaults)
            .Concat(p.ProtectedPaths)
            .Concat(p.SeriesRoots)
            .Concat(p.AllGameVaults())
            .Append(p.ArchiveFilmRoot)
            .Append(p.UserProfileDir)
            .Append(p.DownloadsDir)
            .Concat(extras)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => { try { return Path.GetFullPath(x).TrimEnd('\\'); } catch { return x.TrimEnd('\\'); } })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool IsProtectedLibraryRoot(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return true;
        string full;
        try { full = Path.GetFullPath(folderPath).TrimEnd('\\'); }
        catch { full = folderPath.Trim().TrimEnd('\\'); }
        if (full.Length < 4 || string.Equals(Path.GetPathRoot(full)?.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase))
            return true;
        if (full.Length < 10 && full.Count(c => c == '\\') <= 1)
        {
            // Short top-level paths like D:\films or C:\Games
            var roots = GetProtectedLibraryRoots();
            if (roots.Any(r => full.Equals(r, StringComparison.OrdinalIgnoreCase))) return true;
            return true;
        }
        return GetProtectedLibraryRoots().Any(r => full.Equals(r, StringComparison.OrdinalIgnoreCase));
    }

    internal static List<string> FindMatchingSidecarsInDirectory(string videoFilePath)
    {
        var matches = new List<string>();
        string? dir = Path.GetDirectoryName(videoFilePath);
        string baseName = Path.GetFileNameWithoutExtension(videoFilePath);
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(baseName) || baseName.Length < 3 || !Directory.Exists(dir))
            return matches;

        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", System.IO.SearchOption.TopDirectoryOnly))
            {
                if (string.Equals(f, videoFilePath, StringComparison.OrdinalIgnoreCase)) continue;
                string ext = Path.GetExtension(f);
                if (!SidecarExts.Contains(ext)) continue;
                string leafNoExt = Path.GetFileNameWithoutExtension(f);
                // Match exact baseName (e.g. Movie.srt) or language/artwork suffixes (e.g. Movie.de.srt, Movie.en.hi.srt, Movie-poster.jpg)
                if (leafNoExt.Equals(baseName, StringComparison.OrdinalIgnoreCase) ||
                    leafNoExt.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase) ||
                    leafNoExt.StartsWith(baseName + "-poster", StringComparison.OrdinalIgnoreCase) ||
                    leafNoExt.StartsWith(baseName + "-fanart", StringComparison.OrdinalIgnoreCase) ||
                    leafNoExt.StartsWith(baseName + "-thumb", StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(f);
                }
            }
        }
        catch { }
        return matches;
    }

    public object DeleteFilmSafely(string filmId, string pathOrFolder, string mode = "fileOnly", string? explicitFilePath = null)
    {
        string resolvedVideoFile = "";
        if (!string.IsNullOrWhiteSpace(explicitFilePath))
            resolvedVideoFile = ResolveRealVideoFile(explicitFilePath);
        if (string.IsNullOrWhiteSpace(resolvedVideoFile) && !string.IsNullOrWhiteSpace(pathOrFolder) && File.Exists(pathOrFolder))
            resolvedVideoFile = ResolveRealVideoFile(pathOrFolder);
        if (string.IsNullOrWhiteSpace(resolvedVideoFile) && !string.IsNullOrWhiteSpace(filmId))
        {
            var hit = GetFilms(false, false, true).FirstOrDefault(x => string.Equals(x.Id, filmId, StringComparison.OrdinalIgnoreCase));
            if (hit != null && !string.IsNullOrWhiteSpace(hit.FilePath))
                resolvedVideoFile = ResolveRealVideoFile(hit.FilePath);
        }

        bool wantFolder = mode.Equals("folder", StringComparison.OrdinalIgnoreCase);
        bool wantSidecars = mode.Equals("fileAndSidecars", StringComparison.OrdinalIgnoreCase);

        string targetPath = wantFolder
            ? (Directory.Exists(pathOrFolder) ? pathOrFolder : (Path.GetDirectoryName(!string.IsNullOrWhiteSpace(resolvedVideoFile) ? resolvedVideoFile : ResolveRealVideoFile(pathOrFolder)) ?? ""))
            : (!string.IsNullOrWhiteSpace(resolvedVideoFile) ? resolvedVideoFile : ResolveRealVideoFile(pathOrFolder));

        if (string.IsNullOrWhiteSpace(targetPath))
            return new { ok = false, message = "Could not resolve film path." };

        string full = Path.GetFullPath(targetPath).TrimEnd('\\');
        bool isProtectedRoot = IsProtectedLibraryRoot(full);

        // If user clicked "Delete Whole Folder" on a standalone flat file sitting directly inside a protected root (e.g. D:\films\Movie.mkv)
        // or a shared folder containing multiple movies, safely recycle ONLY this film's video + matching .srt sidecars instead of failing or wiping the root!
        bool fallbackFromSharedFolder = false;
        if (wantFolder)
        {
            int vidCountInDir = 0;
            if (!isProtectedRoot && Directory.Exists(full))
            {
                try
                {
                    vidCountInDir = Directory.EnumerateFiles(full, "*.*", System.IO.SearchOption.AllDirectories)
                        .Count(f => VideoExts.Contains(Path.GetExtension(f)));
                }
                catch { }
            }

            if (isProtectedRoot || vidCountInDir > 3)
            {
                if (!string.IsNullOrWhiteSpace(resolvedVideoFile) && File.Exists(resolvedVideoFile) && !IsProtectedLibraryRoot(resolvedVideoFile))
                {
                    wantFolder = false;
                    wantSidecars = true;
                    fallbackFromSharedFolder = true;
                    full = Path.GetFullPath(resolvedVideoFile);
                }
                else if (isProtectedRoot)
                {
                    return new { ok = false, message = $"Safety blocked deleting protected library root: {full}" };
                }
                else
                {
                    return new { ok = false, message = $"Safety guard: folder contains {vidCountInDir} video files — use 'Video File Only' instead." };
                }
            }
        }
        else if (isProtectedRoot && Directory.Exists(full))
        {
            return new { ok = false, message = $"Safety blocked deleting protected library root: {full}" };
        }

        try
        {
            double freedBytes = 0;
            int sidecarsDeleted = 0;
            if (wantFolder)
            {
                if (!Directory.Exists(full)) return new { ok = false, message = $"Folder not found: {full}" };
                foreach (var f in Directory.EnumerateFiles(full, "*", System.IO.SearchOption.AllDirectories))
                {
                    try { freedBytes += new FileInfo(f).Length; } catch { }
                }
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(full, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            else
            {
                if (!File.Exists(full)) return new { ok = false, message = $"Video file not found: {full}" };
                freedBytes = new FileInfo(full).Length;
                var sidecars = wantSidecars ? FindMatchingSidecarsInDirectory(full) : new List<string>();
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(full, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                foreach (var sc in sidecars)
                {
                    try
                    {
                        if (File.Exists(sc))
                        {
                            freedBytes += new FileInfo(sc).Length;
                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(sc, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                            sidecarsDeleted++;
                        }
                    }
                    catch { }
                }
            }

            InvalidateFilmsCache();
            if (File.Exists(_filmCachePath))
            {
                try { File.Delete(_filmCachePath); } catch { }
            }
            double freedGb = Math.Round(freedBytes / (1024.0 * 1024 * 1024), 2);
            string effMode = wantFolder ? "folder" : (wantSidecars ? $"file+{sidecarsDeleted}sidecars" : "fileOnly");
            _runner.Log("Cinema Delete", $"Moved to Recycle Bin ({effMode}): {full} (~{freedGb} GB freed)");
            string msg = fallbackFromSharedFolder
                ? $"Moved video{(sidecarsDeleted > 0 ? $" + {sidecarsDeleted} matching subtitle/sidecar(s)" : "")} to Windows Recycle Bin ({freedGb} GB freed; shared folder '{Path.GetDirectoryName(full)}' kept intact): {Path.GetFileName(full)}"
                : (sidecarsDeleted > 0
                    ? $"Moved video + {sidecarsDeleted} matching subtitle/sidecar(s) to Windows Recycle Bin ({freedGb} GB freed, recoverable): {Path.GetFileName(full)}"
                    : $"Moved to Windows Recycle Bin ({freedGb} GB freed, recoverable): {Path.GetFileName(full)}");
            return new
            {
                ok = true,
                filmId,
                deletedPath = full,
                sidecarsDeleted,
                freedGb,
                message = msg
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Delete failed: {ex.Message}" };
        }
    }

    public object MoveFilmToLibrary(string filmId, string filePath)
    {
        string srcFile = ResolveRealVideoFile(filePath);
        if (string.IsNullOrWhiteSpace(srcFile) || !File.Exists(srcFile))
            return new { ok = false, message = "Film file not found." };

        string dlRoot = Path.GetFullPath(PcProfileManager.Current.DownloadsDir ?? "").TrimEnd('\\');
        string filmRoot = Path.GetFullPath(PcProfileManager.Current.PrimaryFilmDir ?? "").TrimEnd('\\');
        if (string.IsNullOrWhiteSpace(dlRoot) || string.IsNullOrWhiteSpace(filmRoot))
            return new { ok = false, message = "Configure Downloads & Films folders under System, Setup & Help → Download Locations." };

        string fullFile = Path.GetFullPath(srcFile);
        if (!fullFile.StartsWith(dlRoot + "\\", StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = "Only films inside your Downloads folder can be moved with this button." };

        // Ensure file isn't currently locked by qBittorrent or a player
        try
        {
            using var fs = new FileStream(fullFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch
        {
            return new { ok = false, message = "File is currently in use (e.g. qBittorrent is seeding/downloading it, or a player is open). Stop/remove it there first." };
        }

        try
        {
            Directory.CreateDirectory(filmRoot);
            string? srcDir = Path.GetDirectoryName(fullFile);
            bool hasDedicatedSubdir = !string.IsNullOrWhiteSpace(srcDir)
                && !srcDir.TrimEnd('\\').Equals(dlRoot, StringComparison.OrdinalIgnoreCase)
                && srcDir.StartsWith(dlRoot + "\\", StringComparison.OrdinalIgnoreCase);

            string dstPath;
            if (hasDedicatedSubdir)
            {
                string folderName = Path.GetFileName(srcDir!);
                dstPath = Path.Combine(filmRoot, folderName);
                if (Directory.Exists(dstPath))
                    return new { ok = false, message = $"Destination folder already exists: {dstPath}" };

                bool sameVol = string.Equals(Path.GetPathRoot(srcDir), Path.GetPathRoot(filmRoot), StringComparison.OrdinalIgnoreCase);
                if (sameVol)
                {
                    Directory.Move(srcDir!, dstPath);
                }
                else
                {
                    CopyDirectoryRecursive(srcDir!, dstPath);
                    Directory.Delete(srcDir!, recursive: true);
                }
            }
            else
            {
                dstPath = Path.Combine(filmRoot, Path.GetFileName(fullFile));
                if (File.Exists(dstPath))
                    return new { ok = false, message = $"Destination file already exists: {dstPath}" };
                File.Move(fullFile, dstPath);
            }

            InvalidateFilmsCache();
            if (File.Exists(_filmCachePath)) try { File.Delete(_filmCachePath); } catch { }
            _runner.Log("Cinema Move", $"Moved from Downloads to Films Library: {dstPath}");
            return new { ok = true, filmId, destination = dstPath, message = $"Moved to {dstPath}!" };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Move failed: {ex.Message}" };
        }
    }

    private static void CopyDirectoryRecursive(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var f in Directory.EnumerateFiles(srcDir))
            File.Copy(f, Path.Combine(dstDir, Path.GetFileName(f)), overwrite: false);
        foreach (var d in Directory.EnumerateDirectories(srcDir))
            CopyDirectoryRecursive(d, Path.Combine(dstDir, Path.GetFileName(d)));
    }

    // --- WIKIDATA SPARQL CAST (ACTORS + CHARACTER ROLES + PHOTOS) & DIRECTORS (+ PHOTOS) + LIVE IMDB SUGGESTION/JSON-LD FALLBACK ---
    public async Task<object> GetFilmCastAndDirectorsAsync(string filmId, string? imdbId, string? title, string? year = null, bool forceRefresh = false)
    {
        Directory.CreateDirectory(_castCacheDir);
        string safeKey = !string.IsNullOrWhiteSpace(imdbId) ? Regex.Replace(imdbId.Trim(), @"[^a-zA-Z0-9_-]", "") : Regex.Replace(filmId, @"[^a-zA-Z0-9_-]", "");
        string cacheFile = Path.Combine(_castCacheDir, $"{safeKey}.json");

        if (!forceRefresh && File.Exists(cacheFile))
        {
            try
            {
                string? rawCached = AtomicJsonStore.ReadTextOrRecoverPrev(cacheFile);
                var cached = !string.IsNullOrWhiteSpace(rawCached) ? JsonNode.Parse(rawCached) : null;
                int cachedCast = cached?["cast"]?.AsArray()?.Count ?? 0;
                int cachedDirs = cached?["directors"]?.AsArray()?.Count ?? 0;
                if (cached != null && (cachedCast > 0 || cachedDirs > 0)) return cached;
            }
            catch { }
        }

        var directors = new List<CastMemberDto>();
        var cast = new List<CastMemberDto>();
        string cleanImdb = (imdbId ?? "").Trim();
        JsonObject? localDbEntry = null;
        string wantFilmKey = !string.IsNullOrWhiteSpace(title) ? NormalizeBaseFilmKey(title!, year ?? "") : "";

        foreach (var cacheName in new[] { "cinema-imdb-db.json", "film-imdb-cache.json", "discover-films-imdb-db.json" })
        {
            try
            {
                string p = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", cacheName);
                string? rawDb = AtomicJsonStore.ReadTextOrRecoverPrev(p);
                if (string.IsNullOrWhiteSpace(rawDb)) continue;
                var map = JsonNode.Parse(rawDb)?.AsObject();
                if (map == null) continue;

                if (!string.IsNullOrWhiteSpace(filmId) && map.TryGetPropertyValue(filmId, out var byId) && byId is JsonObject joById)
                {
                    localDbEntry = joById;
                }
                else if (Regex.IsMatch(cleanImdb, @"^tt\d{5,}$"))
                {
                    if (map.TryGetPropertyValue(cleanImdb, out var byTtKey) && byTtKey is JsonObject joTtKey)
                        localDbEntry = joTtKey;
                    else
                        localDbEntry = map.Select(kv => kv.Value as JsonObject)
                            .FirstOrDefault(v => v != null && string.Equals(v["imdbId"]?.GetValue<string>(), cleanImdb, StringComparison.OrdinalIgnoreCase));
                }

                if (localDbEntry == null && !string.IsNullOrEmpty(wantFilmKey))
                {
                    localDbEntry = map.Select(kv => kv.Value as JsonObject)
                        .FirstOrDefault(v =>
                        {
                            if (v == null) return false;
                            string vt = v["title"]?.GetValue<string>() ?? "";
                            string vy = v["year"]?.ToString() ?? "";
                            return !string.IsNullOrEmpty(vt) && NormalizeBaseFilmKey(vt, vy).Equals(wantFilmKey, StringComparison.OrdinalIgnoreCase);
                        });
                }

                if (localDbEntry != null)
                {
                    if (!Regex.IsMatch(cleanImdb, @"^tt\d{5,}$"))
                    {
                        string cand = localDbEntry["imdbId"]?.GetValue<string>() ?? "";
                        if (Regex.IsMatch(cand, @"^tt\d{5,}$")) cleanImdb = cand;
                    }
                    break;
                }
            }
            catch { }
        }

        try
        {
            // 1. Resolve missing IMDb tt-ID from live zero-key IMDb suggestion endpoint when not in local DB
            if (!Regex.IsMatch(cleanImdb, @"^tt\d{5,}$") && !string.IsNullOrWhiteSpace(title))
            {
                cleanImdb = await ResolveImdbIdFromTitleAsync(filmId, title!, year);
            }

            // 2. Primary Wikidata SPARQL (actors + character roles + Wikimedia photos)
            if (Regex.IsMatch(cleanImdb, @"^tt\d{5,}$"))
            {
                try
                {
                    string sparql = $@"
SELECT DISTINCT ?kind ?personLabel ?roleLabel ?img ?ord WHERE {{
  ?film wdt:P345 ""{cleanImdb}"" .
  {{
    ?film p:P57 ?stmt . ?stmt ps:P57 ?person .
    BIND(""director"" AS ?kind)
    OPTIONAL {{ ?person wdt:P18 ?img . }}
    OPTIONAL {{ ?stmt pq:P1545 ?ord . }}
  }} UNION {{
    ?film p:P161 ?stmt . ?stmt ps:P161 ?person .
    BIND(""cast"" AS ?kind)
    OPTIONAL {{ ?stmt pq:P453 ?role . }}
    OPTIONAL {{ ?person wdt:P18 ?img . }}
    OPTIONAL {{ ?stmt pq:P1545 ?ord . }}
  }}
  SERVICE wikibase:label {{ bd:serviceParam wikibase:language ""en,tr,de"". }}
}} LIMIT 120";

                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    string url = "https://query.wikidata.org/sparql?format=json&query=" + Uri.EscapeDataString(sparql);
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Accept.ParseAdd("application/sparql-results+json");
                    using var resp = await SharedMetaHttp.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        string raw = await resp.Content.ReadAsStringAsync(cts.Token);
                        var bindings = JsonNode.Parse(raw)?["results"]?["bindings"]?.AsArray();

                        var dirMap = new Dictionary<string, (string Role, string Img, int Ord)>(StringComparer.OrdinalIgnoreCase);
                        var castMap = new Dictionary<string, (string Role, string Img, int Ord)>(StringComparer.OrdinalIgnoreCase);

                        if (bindings != null)
                        {
                            foreach (var row in bindings)
                            {
                                string kind = row?["kind"]?["value"]?.GetValue<string>() ?? "";
                                string name = row?["personLabel"]?["value"]?.GetValue<string>() ?? "";
                                if (string.IsNullOrWhiteSpace(name) || Regex.IsMatch(name, @"^Q\d+$")) continue;
                                string role = row?["roleLabel"]?["value"]?.GetValue<string>() ?? "";
                                if (Regex.IsMatch(role, @"^Q\d+$")) role = "";
                                string img = NormalizeWikimediaThumb(row?["img"]?["value"]?.GetValue<string>() ?? "");
                                int ord = int.TryParse(row?["ord"]?["value"]?.GetValue<string>(), out int oVal) ? oVal : 9999;

                                var target = kind == "director" ? dirMap : castMap;
                                if (!target.TryGetValue(name, out var prev))
                                {
                                    target[name] = (role, img, ord);
                                }
                                else
                                {
                                    target[name] = (
                                        !string.IsNullOrEmpty(prev.Role) ? prev.Role : role,
                                        !string.IsNullOrEmpty(prev.Img) ? prev.Img : img,
                                        Math.Min(prev.Ord, ord));
                                }
                            }
                        }

                        directors = dirMap
                            .OrderBy(kv => kv.Value.Ord)
                            .ThenByDescending(kv => kv.Value.Img.Length > 0)
                            .Take(6)
                            .Select(kv => new CastMemberDto(kv.Key, "Director", kv.Value.Img, "director"))
                            .ToList();

                        cast = castMap
                            .OrderBy(kv => kv.Value.Ord)
                            .ThenByDescending(kv => kv.Value.Role.Length > 0 ? 1 : 0)
                            .ThenByDescending(kv => kv.Value.Img.Length > 0 ? 1 : 0)
                            .Take(24)
                            .Select(kv => new CastMemberDto(kv.Key, kv.Value.Role, kv.Value.Img, "cast"))
                            .ToList();
                    }
                }
                catch { }
            }

            // 3. Fallback: Live IMDb Title Page JSON-LD (actor / director) when Wikidata lacks P345 link or returns 0 people
            if (directors.Count == 0 && cast.Count == 0 && Regex.IsMatch(cleanImdb, @"^tt\d{5,}$"))
            {
                try
                {
                    using var imdbCts = new CancellationTokenSource(TimeSpan.FromSeconds(7));
                    using var imdbReq = new HttpRequestMessage(HttpMethod.Get, $"https://www.imdb.com/title/{cleanImdb}/");
                    imdbReq.Headers.TryAddWithoutValidation("User-Agent", AppVersionInfo.BrowserUserAgent);
                    imdbReq.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
                    using var imdbResp = await SharedMetaHttp.SendAsync(imdbReq, imdbCts.Token);
                    if (imdbResp.IsSuccessStatusCode)
                    {
                        string html = await imdbResp.Content.ReadAsStringAsync(imdbCts.Token);
                        var ldMatch = Regex.Match(html, @"<script[^>]*type=[""']application/ld\+json[""'][^>]*>([\s\S]*?)</script>", RegexOptions.IgnoreCase);
                        if (ldMatch.Success)
                        {
                            var ld = JsonNode.Parse(ldMatch.Groups[1].Value);
                            static IEnumerable<string> ExtractPersonNames(JsonNode? node)
                            {
                                if (node is JsonArray arr)
                                {
                                    foreach (var item in arr)
                                    {
                                        string n = item?["name"]?.GetValue<string>() ?? "";
                                        if (!string.IsNullOrWhiteSpace(n)) yield return WebUtility.HtmlDecode(n).Trim();
                                    }
                                }
                                else if (node is JsonObject obj)
                                {
                                    string n = obj["name"]?.GetValue<string>() ?? "";
                                    if (!string.IsNullOrWhiteSpace(n)) yield return WebUtility.HtmlDecode(n).Trim();
                                }
                            }

                            directors = ExtractPersonNames(ld?["director"])
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .Take(6)
                                .Select(n => new CastMemberDto(n, "Director", "", "director"))
                                .ToList();

                            cast = ExtractPersonNames(ld?["actor"])
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .Take(24)
                                .Select(n => new CastMemberDto(n, "Cast", "", "cast"))
                                .ToList();
                        }
                    }
                }
                catch { }
            }
        }
        catch { }

        // 4. Offline Fallback: Populate from local cinema-imdb-db.json `stars` + `directors` whenever Wikidata/IMDb is offline or empty!
        bool usedOfflineDbFallback = false;
        if (localDbEntry != null && (directors.Count == 0 || cast.Count == 0))
        {
            if (directors.Count == 0 && localDbEntry["directors"] is JsonArray dArr)
            {
                directors = dArr
                    .Select(x => x is JsonObject xo ? (xo["name"]?.ToString() ?? "") : (x?.ToString() ?? ""))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(6)
                    .Select(n => new CastMemberDto(n.Trim(), "Director", "", "director"))
                    .ToList();
                if (directors.Count > 0) usedOfflineDbFallback = true;
            }
            var starsArr = (localDbEntry["stars"] as JsonArray) ?? (localDbEntry["cast"] as JsonArray);
            if (cast.Count == 0 && starsArr != null)
            {
                cast = starsArr
                    .Select(x => x is JsonObject xo ? (xo["name"]?.ToString() ?? "") : (x?.ToString() ?? ""))
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(24)
                    .Select(n => new CastMemberDto(n.Trim(), "Top Cast", "", "cast"))
                    .ToList();
                if (cast.Count > 0) usedOfflineDbFallback = true;
            }
        }

        var payload = new { ok = true, filmId, imdbId = cleanImdb, offlineFallback = usedOfflineDbFallback, directors, cast };
        try
        {
            if (!usedOfflineDbFallback && (directors.Count > 0 || cast.Count > 0))
            {
                AtomicJsonStore.WriteJson(cacheFile, payload);
                if (!string.IsNullOrWhiteSpace(cleanImdb) && !safeKey.Equals(cleanImdb, StringComparison.OrdinalIgnoreCase))
                {
                    string byImdbFile = Path.Combine(_castCacheDir, $"{cleanImdb}.json");
                    if (!File.Exists(byImdbFile))
                        AtomicJsonStore.WriteJson(byImdbFile, payload);
                }
            }
        }
        catch { }
        return payload;
    }

    private static async Task<string> ResolveImdbIdFromTitleAsync(string filmId, string title, string? year)
    {
        try
        {
            string cleanSearchTitle = Regex.Replace(title, @"^\d{1,2}\s{2,}", "").Trim();
            cleanSearchTitle = Regex.Replace(cleanSearchTitle, @"\s*\((19|20)\d{2}\)\s*$", "").Trim();
            string q = string.IsNullOrWhiteSpace(year) ? cleanSearchTitle : $"{cleanSearchTitle} {year}";
            q = Regex.Replace(q, @"[^\p{L}\p{N}\s\-']", " ").Trim();
            q = Regex.Replace(q, @"\s+", " ");
            if (string.IsNullOrWhiteSpace(q)) return "";

            if (!PosterHttp.DefaultRequestHeaders.UserAgent.Any())
                PosterHttp.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);

            string firstBucket = char.IsLetterOrDigit(q[0]) ? char.ToLowerInvariant(q[0]).ToString() : "x";
            string imdbUrl = $"https://v3.sg.media-imdb.com/suggestion/{firstBucket}/{Uri.EscapeDataString(q)}.json";
            string imdbJson = await PosterHttp.GetStringAsync(imdbUrl);
            var dArr = JsonNode.Parse(imdbJson)?["d"]?.AsArray();
            if (dArr == null || dArr.Count == 0) return "";

            int.TryParse(year, out int targetYr);
            var candidates = dArr.OfType<JsonObject>()
                .Where(x => Regex.IsMatch(x["id"]?.GetValue<string>() ?? "", @"^tt\d{5,}$"))
                .ToList();
            if (candidates.Count == 0) return "";

            JsonObject? chosen = null;
            if (targetYr > 1900)
            {
                chosen = candidates.FirstOrDefault(x =>
                    x["y"] != null && int.TryParse(x["y"]!.ToString(), out int yVal) && Math.Abs(yVal - targetYr) <= 2);
            }
            chosen ??= candidates.FirstOrDefault(x =>
            {
                string qid = x["qid"]?.GetValue<string>() ?? "";
                return qid is "movie" or "tvMovie" or "video";
            }) ?? candidates[0];

            string resolvedId = chosen?["id"]?.GetValue<string>() ?? "";
            if (Regex.IsMatch(resolvedId, @"^tt\d{5,}$") && !string.IsNullOrWhiteSpace(filmId))
            {
                try
                {
                    string imdbCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "film-imdb-cache.json");
                    JsonObject root = File.Exists(imdbCachePath)
                        ? (JsonNode.Parse(File.ReadAllText(imdbCachePath)) as JsonObject ?? new JsonObject())
                        : new JsonObject();
                    if (root[filmId] is JsonObject existingObj)
                    {
                        existingObj["imdbId"] = resolvedId;
                    }
                    else
                    {
                        root[filmId] = new JsonObject
                        {
                            ["imdbId"] = resolvedId,
                            ["title"] = chosen?["l"]?.GetValue<string>() ?? title
                        };
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(imdbCachePath)!);
                    File.WriteAllText(imdbCachePath, root.ToJsonString(), new UTF8Encoding(false));
                }
                catch { }
            }
            return resolvedId;
        }
        catch
        {
            return "";
        }
    }

    private static string NormalizeWikimediaThumb(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string u = raw.Trim();
        if (u.StartsWith("http://commons.wikimedia.org/", StringComparison.OrdinalIgnoreCase))
            u = "https://" + u[7..];
        if (u.Contains("Special:FilePath/", StringComparison.OrdinalIgnoreCase) && !u.Contains("width="))
            u += (u.Contains('?') ? "&" : "?") + "width=260";
        return u;
    }

    public object ToggleFilmUserFlag(string filmId, string flag)
    {
        var st = LoadCinemaUserState();
        bool active;
        if (flag.Equals("watchlist", StringComparison.OrdinalIgnoreCase))
        {
            if (st.Watchlist.Contains(filmId)) { st.Watchlist.Remove(filmId); active = false; }
            else { st.Watchlist.Add(filmId); active = true; }
            SaveCinemaUserState(st);
            return new { ok = true, filmId, isWatchlist = active, message = active ? "Added to Husband & Wife Watchlist!" : "Removed from Watchlist." };
        }
        else
        {
            if (st.Watched.Contains(filmId)) { st.Watched.Remove(filmId); st.WatchStatus[filmId] = "unstarted"; active = false; }
            else
            {
                st.Watched.Add(filmId);
                st.WatchStatus[filmId] = "finished";
                st.LastWatchedTs[filmId] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                active = true;
            }
            SaveCinemaUserState(st);
            return new { ok = true, filmId, isWatched = active, watchStatus = active ? "finished" : "unstarted", message = active ? "✓ Added to Finished Films Diary!" : "Set back to Not Started." };
        }
    }

    public object SetFilmWatchedExplicit(string filmId, bool watched)
    {
        var st = LoadCinemaUserState();
        if (watched)
        {
            st.Watched.Add(filmId);
            st.WatchStatus[filmId] = "finished";
            if (!st.LastWatchedTs.ContainsKey(filmId) || st.LastWatchedTs[filmId] < 100000)
                st.LastWatchedTs[filmId] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        else
        {
            st.Watched.Remove(filmId);
            st.AutoFinished.Remove(filmId);
            st.WatchStatus[filmId] = "in_progress";
        }
        SaveCinemaUserState(st);
        _coupleTaste?.Recompute();
        return new { ok = true, filmId, isWatched = watched, watchStatus = watched ? "finished" : "in_progress" };
    }

    // --- 4-TIER ZERO-HDD-SPIN MOVIE POSTER & CINEMA STILL RESOLVER ---
    public async Task<(string? FilePath, string? SvgContent, string ContentType)> ResolveFilmPosterAsync(string filmId)
    {
        Directory.CreateDirectory(_postersCacheDir);
        string cachedJpg = Path.Combine(_postersCacheDir, $"{filmId}.jpg");
        if (File.Exists(cachedJpg) && new FileInfo(cachedJpg).Length > 800)
            return (cachedJpg, null, "image/jpeg");

        var film = GetFilms(false, false, true).FirstOrDefault(f => f.Id.Equals(filmId, StringComparison.OrdinalIgnoreCase));
        if (film == null)
            return (null, GenerateSvgPoster("Cinema Film", "", false, false), "image/svg+xml");

        bool isArchiveHdd = UniversalPlatformResolver.ShouldSkipSleepingStorage(film.FilePath)
                         || film.DriveBadge.Contains("Archive HDD", StringComparison.OrdinalIgnoreCase);

        await PosterGate.WaitAsync();
        try
        {
            if (File.Exists(cachedJpg) && new FileInfo(cachedJpg).Length > 800)
                return (cachedJpg, null, "image/jpeg");

            // Tier 1: Clean local folder cover (ONLY on SSDs so Z:\ HDD never spins up, strictly excluding YTS/tracker spam!)
            if (!isArchiveHdd && Directory.Exists(film.FolderPath))
            {
                try
                {
                    var cleanImgs = Directory.EnumerateFiles(film.FolderPath)
                        .Where(p =>
                        {
                            string ext = Path.GetExtension(p);
                            if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                             && !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                             && !ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
                                return false;
                            if (TrackerSpamImageRegex.IsMatch(Path.GetFileName(p))) return false;
                            return new FileInfo(p).Length > 5000;
                        })
                        .ToList();

                    string? bestLocal = cleanImgs.FirstOrDefault(p => Regex.IsMatch(Path.GetFileName(p), @"(?i)(poster|cover|folder|front)"))
                                     ?? cleanImgs.FirstOrDefault();
                    if (bestLocal != null)
                    {
                        File.Copy(bestLocal, cachedJpg, overwrite: true);
                        return (cachedJpg, null, MimeForImg(bestLocal));
                    }
                }
                catch { }
            }

            // Tier 2: Pre-enriched cinema-imdb-db.json PosterUrl OR Zero-key IMDb Theatrical Movie Poster CDN (+ iTunes fallback) — ZERO Z:\ HDD spin!
            if (!PosterHttp.DefaultRequestHeaders.UserAgent.Any())
                PosterHttp.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);

            string imdbDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "cinema-imdb-db.json");
            if (File.Exists(imdbDbPath))
            {
                try
                {
                    var preUrl = JsonNode.Parse(File.ReadAllText(imdbDbPath))?[filmId]?["posterUrl"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(preUrl))
                    {
                        byte[] preBytes = await PosterHttp.GetByteArrayAsync(preUrl);
                        if (preBytes.Length > 2500)
                        {
                            await File.WriteAllBytesAsync(cachedJpg, preBytes);
                            return (cachedJpg, null, "image/jpeg");
                        }
                    }
                }
                catch { }
            }

            if (!NegativePosterLookup.Contains(filmId))
            {
                try
                {
                    // Clean leading disc numbers like "1  1900 (Novecento)" -> "1900 (Novecento)"
                    string cleanSearchTitle = Regex.Replace(film.Title, @"^\d{1,2}\s{2,}", "").Trim();
                    string q = string.IsNullOrWhiteSpace(film.Year) ? cleanSearchTitle : $"{cleanSearchTitle} {film.Year}";
                    q = Regex.Replace(q, @"[^\p{L}\p{N}\s\-']", " ").Trim();
                    q = Regex.Replace(q, @"\s+", " ");

                    string imdbUrl = $"https://v3.sg.media-imdb.com/suggestion/x/{Uri.EscapeDataString(q)}.json";
                    string imdbJson = await PosterHttp.GetStringAsync(imdbUrl);
                    var dArr = JsonNode.Parse(imdbJson)?["d"]?.AsArray();
                    if (dArr != null && dArr.Count > 0)
                    {
                        int.TryParse(film.Year, out int targetYr);
                        var candidates = dArr.OfType<JsonObject>()
                            .Where(x => (x["id"]?.GetValue<string>() ?? "").StartsWith("tt", StringComparison.OrdinalIgnoreCase)
                                     && !string.IsNullOrWhiteSpace(x["i"]?["imageUrl"]?.GetValue<string>()))
                            .ToList();

                        JsonObject? chosen = null;
                        if (targetYr > 1900)
                        {
                            chosen = candidates.FirstOrDefault(x =>
                                x["y"] != null && int.TryParse(x["y"]!.ToString(), out int yVal) && Math.Abs(yVal - targetYr) <= 2);
                        }
                        chosen ??= candidates.FirstOrDefault();

                        string rawImg = chosen?["i"]?["imageUrl"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrWhiteSpace(rawImg))
                        {
                            string sizedUrl = Regex.Replace(rawImg, @"\._V1_.*$", "._V1_QL82_UX480_.jpg");
                            byte[] imgBytes = await PosterHttp.GetByteArrayAsync(sizedUrl);
                            if (imgBytes.Length > 2500)
                            {
                                await File.WriteAllBytesAsync(cachedJpg, imgBytes);
                                return (cachedJpg, null, "image/jpeg");
                            }
                        }
                    }

                    // Secondary fallback: Apple iTunes Movie Search
                    string itUrl = $"https://itunes.apple.com/search?term={Uri.EscapeDataString(cleanSearchTitle)}&media=movie&entity=movie&limit=3";
                    string itJson = await PosterHttp.GetStringAsync(itUrl);
                    var itRes = JsonNode.Parse(itJson)?["results"]?.AsArray();
                    string artUrl = itRes?.FirstOrDefault()?["artworkUrl100"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(artUrl))
                    {
                        string hiResUrl = Regex.Replace(artUrl, @"100x100bb\.(jpg|png)", "600x900bb.jpg", RegexOptions.IgnoreCase);
                        byte[] imgBytes = await PosterHttp.GetByteArrayAsync(hiResUrl);
                        if (imgBytes.Length > 2500)
                        {
                            await File.WriteAllBytesAsync(cachedJpg, imgBytes);
                            return (cachedJpg, null, "image/jpeg");
                        }
                    }

                    NegativePosterLookup.Add(filmId);
                }
                catch
                {
                    NegativePosterLookup.Add(filmId);
                }
            }

            // Tier 3: Fast ~90ms FFmpeg Dark-Frame-Guarded Cinema Still (HDR10/DoVi -> SDR Hable tonemapped on SSDs, never wakes sleeping Archive HDD!)
            if (!isArchiveHdd && File.Exists(film.FilePath) && File.Exists(ProcessRunner.FfmpegExe))
            {
                const string hdrTonemapVf = "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p,scale=480:-1";
                const string sdrScaleVf = "scale=480:-1";

                bool needsHdrTonemap = film.IsHdrOrDoVi
                    || Regex.IsMatch(Path.GetFileName(film.FilePath), @"(?i)(\bHDR|HDR10|\bDV\b|DoVi|Dolby[\s._-]*Vision|10[\s._-]*bit|2160p)");

                string probeExe = File.Exists(ProcessRunner.FfprobeExe)
                    ? ProcessRunner.FfprobeExe
                    : Path.Combine(ProcessRunner.GameToolsDir, @"JellyfinServer\jellyfin\ffprobe.exe");
                if (File.Exists(probeExe))
                {
                    try
                    {
                        var pr = await _runner.RunProcessAsync(probeExe,
                            new[] { "-v", "quiet", "-select_streams", "v:0", "-show_entries", "stream=color_transfer,side_data_list", "-of", "json", film.FilePath },
                            timeoutMs: 2500);
                        if (pr.Ok && !string.IsNullOrWhiteSpace(pr.StdOut))
                        {
                            bool probedHdr = pr.StdOut.Contains("smpte2084", StringComparison.OrdinalIgnoreCase)
                                || pr.StdOut.Contains("arib-std-b67", StringComparison.OrdinalIgnoreCase)
                                || pr.StdOut.Contains("DOVI", StringComparison.OrdinalIgnoreCase);
                            if (probedHdr)
                                needsHdrTonemap = true;
                            else if (!film.IsHdrOrDoVi && pr.StdOut.Contains("bt709", StringComparison.OrdinalIgnoreCase))
                                needsHdrTonemap = false;
                        }
                    }
                    catch { }
                }

                bool zscaleAvailable = true;
                foreach (var seekTs in new[] { "00:08:00", "00:14:00", "00:02:15" })
                {
                    if (needsHdrTonemap && zscaleAvailable)
                    {
                        var ffHdr = await _runner.RunProcessAsync(ProcessRunner.FfmpegExe,
                            new[] { "-hide_banner", "-loglevel", "error", "-ss", seekTs, "-i", film.FilePath, "-frames:v", "1", "-vf", hdrTonemapVf, "-q:v", "3", "-y", cachedJpg },
                            timeoutMs: 8500);
                        if (ffHdr.Ok && File.Exists(cachedJpg) && new FileInfo(cachedJpg).Length >= 7168)
                            return (cachedJpg, null, "image/jpeg");

                        if (!ffHdr.Ok && (ffHdr.Combined.Contains("zscale", StringComparison.OrdinalIgnoreCase)
                            || ffHdr.Combined.Contains("tonemap", StringComparison.OrdinalIgnoreCase)
                            || ffHdr.Combined.Contains("No such filter", StringComparison.OrdinalIgnoreCase)))
                        {
                            zscaleAvailable = false;
                        }
                    }

                    var ffRes = await _runner.RunProcessAsync(ProcessRunner.FfmpegExe,
                        new[] { "-hide_banner", "-loglevel", "error", "-ss", seekTs, "-i", film.FilePath, "-frames:v", "1", "-vf", sdrScaleVf, "-q:v", "3", "-y", cachedJpg },
                        timeoutMs: 7000);
                    if (ffRes.Ok && File.Exists(cachedJpg) && new FileInfo(cachedJpg).Length >= 7168)
                        return (cachedJpg, null, "image/jpeg");
                }
                if (File.Exists(cachedJpg) && new FileInfo(cachedJpg).Length > 1200)
                    return (cachedJpg, null, "image/jpeg");
            }
        }
        finally
        {
            PosterGate.Release();
        }

        // Tier 4: Procedural OLED Cinema SVG Poster
        return (null, GenerateSvgPoster(film.Title, film.Year, film.Is4K, film.IsHdrOrDoVi), "image/svg+xml");
    }

    private static string MimeForImg(string path) =>
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";

    private static string GenerateSvgPoster(string title, string year, bool is4K, bool isHdr)
    {
        string safeTitle = System.Net.WebUtility.HtmlEncode(title.Length > 34 ? title[..32] + "…" : title);
        string safeYear = System.Net.WebUtility.HtmlEncode(year);
        string badge = is4K && isHdr ? "4K UHD • HDR / DoVi" : (is4K ? "4K ULTRA HD" : (isHdr ? "HDR10 / DoVi" : "35MM ARCHIVE"));
        int hue = Math.Abs(title.GetHashCode()) % 360;
        return $@"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 400 600'>
  <defs>
    <linearGradient id='g' x1='0' y1='0' x2='1' y2='1'>
      <stop offset='0%' stop-color='hsl({hue},45%,16%)'/>
      <stop offset='55%' stop-color='#0b101b'/>
      <stop offset='100%' stop-color='#05070c'/>
    </linearGradient>
  </defs>
  <rect width='400' height='600' fill='url(#g)'/>
  <rect x='18' y='18' width='364' height='564' rx='12' fill='none' stroke='rgba(255,184,0,0.28)' stroke-width='2'/>
  <text x='200' y='72' text-anchor='middle' fill='#ffb800' font-family='Segoe UI,sans-serif' font-size='15' font-weight='700' letter-spacing='2'>{badge}</text>
  <circle cx='200' cy='240' r='54' fill='rgba(255,255,255,0.04)' stroke='rgba(0,229,255,0.35)' stroke-width='2'/>
  <polygon points='188,216 188,264 226,240' fill='#ffb800'/>
  <text x='200' y='430' text-anchor='middle' fill='#f3f7ff' font-family='Segoe UI,sans-serif' font-size='23' font-weight='700'>{safeTitle}</text>
  <text x='200' y='468' text-anchor='middle' fill='#8b9bb8' font-family='Segoe UI,sans-serif' font-size='18'>{safeYear}</text>
</svg>";
    }

    internal static bool IsDriveExtra(string path)=>Regex.IsMatch(path,
        @"(?i)(?:^|[\s._\\/-])(?:extras|sample)(?:$|[\s._\\/()-])");
    internal static bool IsMovieFolderName(string name) =>
        !Regex.IsMatch(name,@"(?i)^(?:\$|photos?|fotos?|dcim|camera|personal|private|system volume information|recycler|windows|users|games|videos?)(?:\W|$)") &&
        Regex.IsMatch(name,@"(?i)(?:^|[ ._\[(\-])(?:[1-4]\d{3}p|720p|blu-?ray|web-?dl|bdrip|x26[45]|(?:19|20)\d{2})(?=$|[\W_])");

    private static void ScanFilmDirectoryRecursive(string root, string badge, List<FilmEntry> list, HashSet<string> seen,bool top=false,bool localDrive=false)
    {
        try
        {
            var files=localDrive?Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=!top,IgnoreInaccessible=true,
                AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System}):Directory.EnumerateFiles(root,"*.*",SearchOption.AllDirectories);
            foreach (var f in files)
            {
                if(top && !IsMovieFolderName(Path.GetFileName(f)))continue;
                if(localDrive && IsDriveExtra(f))continue;
                string ext = Path.GetExtension(f);
                if(localDrive && ext.Equals(".strm",StringComparison.OrdinalIgnoreCase))continue;
                if (ext.Equals(".strm", StringComparison.OrdinalIgnoreCase))
                {
                    string target = File.ReadAllText(f).Trim();
                    if (!string.IsNullOrWhiteSpace(target))
                        AddParsedFilmEntry(target, Path.GetDirectoryName(target) ?? root, badge, 0, false, list, seen);
                    continue;
                }
                if (!VideoExts.Contains(ext)) continue;
                string leaf = Path.GetFileNameWithoutExtension(f);
                if (IsBonusOrExtraClip(f, leaf, 0)) continue;

                var fi = new FileInfo(f);
                if (fi.Length < 45 * 1024 * 1024) continue; // skip tiny <45MB extras/samples
                double gbCheck = Math.Round(fi.Length / (1024.0 * 1024 * 1024), 2);
                if (IsBonusOrExtraClip(f, leaf, gbCheck)) continue;

                string dir = fi.DirectoryName ?? root;
                bool hasSub = HasNearbySubtitle(dir, leaf);
                double gb = Math.Round(fi.Length / (1024.0 * 1024 * 1024), 2);
                long fileTs = Math.Max(new DateTimeOffset(fi.CreationTimeUtc).ToUnixTimeSeconds(), new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds());
                AddParsedFilmEntry(f, dir, badge, gb, hasSub, list, seen, false, fileTs);
            }
        }
        catch { }
    }

    internal static bool IsSharedMultiMovieFolder(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return true;
        if (IsProtectedLibraryRoot(dir)) return true;
        try
        {
            int videoCount = 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
            {
                if (!VideoExts.Contains(Path.GetExtension(f))) continue;
                string leaf = Path.GetFileNameWithoutExtension(f);
                if (BonusLeafRx.IsMatch(leaf)) continue;
                videoCount++;
                if (videoCount >= 2) return true;
            }
        }
        catch { }
        return false;
    }

    internal static bool DoesSidecarStemMatchVideo(string sidecarPath, string videoBaseName)
    {
        if (string.IsNullOrWhiteSpace(videoBaseName)) return false;
        string stem = Path.GetFileNameWithoutExtension(sidecarPath);
        return stem.Equals(videoBaseName, StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith(videoBaseName + ".", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith(videoBaseName + "_", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith(videoBaseName + "-", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith(videoBaseName + " ", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractLangBadgeFromTokens(string suffixOrName, string fallbackCode)
    {
        if (string.IsNullOrWhiteSpace(suffixOrName)) return fallbackCode;
        var tokens = Regex.Split(suffixOrName.ToLowerInvariant(), @"[^a-z0-9ğüşiöçäöß]+")
            .Where(t => t.Length >= 2)
            .ToArray();
        foreach (var tok in tokens)
        {
            if (tok is "dub" or "dublaj" or "sub" or "subs" or "sdh" or "hi" or "forced" or "default" or "utf8" or "ac3" or "eac3" or "aac" or "mp3" or "dts" or "mka" or "srt" or "ass")
                continue;
            if (SubLangMap.ContainsKey(tok)) return tok.ToUpperInvariant();
            foreach (var kv in SubLangMap)
            {
                if (kv.Value.Iso3.Equals(tok, StringComparison.OrdinalIgnoreCase) ||
                    kv.Value.Label.Equals(tok, StringComparison.OrdinalIgnoreCase))
                    return kv.Key.ToUpperInvariant();
            }
            string? alias = tok switch
            {
                "turkce" or "türkçe" or "turkish" or "trdub" => "TR",
                "deutsch" or "deu" or "german" => "DE",
                "english" => "EN",
                "fra" or "francais" or "french" => "FR",
                "espanol" or "castellano" or "latino" => "ES",
                "italiano" => "IT",
                "portugues" or "ptbr" => "PT",
                "nld" or "nederlands" => "NL",
                "russian" or "rus" => "RU",
                "arabic" => "AR",
                "japanese" => "JA",
                "korean" => "KO",
                "polish" or "polski" => "PL",
                _ => null
            };
            if (alias != null) return alias;
        }
        return fallbackCode;
    }

    public static List<string> DetectFilmSubtitleLanguages(string? videoFilePath)
    {
        var langs = new List<string>();
        if (string.IsNullOrWhiteSpace(videoFilePath) || UniversalPlatformResolver.ShouldSkipSleepingStorage(videoFilePath))
            return langs;
        string? dir = Path.GetDirectoryName(videoFilePath);
        string baseName = Path.GetFileNameWithoutExtension(videoFilePath);
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(baseName) || !Directory.Exists(dir))
            return langs;

        bool requireStemMatch = IsSharedMultiMovieFolder(dir);
        void AddLang(string code)
        {
            if (!string.IsNullOrWhiteSpace(code) && !langs.Contains(code, StringComparer.OrdinalIgnoreCase))
                langs.Add(code.ToUpperInvariant());
        }

        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
            {
                if (!SubExts.Contains(Path.GetExtension(f))) continue;
                bool stemMatches = DoesSidecarStemMatchVideo(f, baseName);
                if (requireStemMatch && !stemMatches) continue;
                string stem = Path.GetFileNameWithoutExtension(f);
                string suffix = stemMatches && stem.Length > baseName.Length ? stem[baseName.Length..] : stem;
                AddLang(ExtractLangBadgeFromTokens(suffix, "SRT"));
            }

            foreach (var subFolder in new[] { "Subs", "subs", "Subtitles", "subtitles" })
            {
                string sp = Path.Combine(dir, subFolder);
                if (!Directory.Exists(sp)) continue;
                if (requireStemMatch)
                {
                    foreach (var f in Directory.EnumerateFiles(sp, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        if (!SubExts.Contains(Path.GetExtension(f)) || !DoesSidecarStemMatchVideo(f, baseName)) continue;
                        string stem = Path.GetFileNameWithoutExtension(f);
                        string suffix = stem.Length > baseName.Length ? stem[baseName.Length..] : stem;
                        AddLang(ExtractLangBadgeFromTokens(suffix, "SRT"));
                    }
                    string dedicatedSub = Path.Combine(sp, baseName);
                    if (!Directory.Exists(dedicatedSub)) continue;
                    foreach (var f in Directory.EnumerateFiles(dedicatedSub, "*.*", SearchOption.AllDirectories))
                    {
                        if (!SubExts.Contains(Path.GetExtension(f))) continue;
                        AddLang(ExtractLangBadgeFromTokens(Path.GetFileNameWithoutExtension(f), "SRT"));
                    }
                }
                else
                {
                    foreach (var f in Directory.EnumerateFiles(sp, "*.*", SearchOption.AllDirectories))
                    {
                        if (!SubExts.Contains(Path.GetExtension(f))) continue;
                        AddLang(ExtractLangBadgeFromTokens(Path.GetFileNameWithoutExtension(f) + " " + Path.GetFileName(Path.GetDirectoryName(f) ?? ""), "SRT"));
                    }
                }
            }
        }
        catch { }

        if (langs.Count > 1 && langs.Contains("SRT", StringComparer.OrdinalIgnoreCase))
            langs.RemoveAll(x => x.Equals("SRT", StringComparison.OrdinalIgnoreCase));
        return langs;
    }

    public static List<ExternalDubAudioDto> DetectFilmDubAudioFiles(string? videoFilePath)
    {
        var list = new List<ExternalDubAudioDto>();
        if (string.IsNullOrWhiteSpace(videoFilePath) || UniversalPlatformResolver.ShouldSkipSleepingStorage(videoFilePath))
            return list;
        string? dir = Path.GetDirectoryName(videoFilePath);
        string baseName = Path.GetFileNameWithoutExtension(videoFilePath);
        if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(baseName) || !Directory.Exists(dir))
            return list;

        bool isShared = IsSharedMultiMovieFolder(dir);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void InspectCandidate(string filePath, bool insideDubSubfolder)
        {
            if (string.Equals(filePath, videoFilePath, StringComparison.OrdinalIgnoreCase)) return;
            if (!DubAudioExts.Contains(Path.GetExtension(filePath))) return;
            string stem = Path.GetFileNameWithoutExtension(filePath);
            bool stemMatches = DoesSidecarStemMatchVideo(filePath, baseName);
            bool hasDubHint = Regex.IsMatch(stem, @"(?i)(\bdub\b|dublaj|dubbed|audio)");
            if (isShared && !stemMatches) return;
            if (!isShared && !stemMatches && !insideDubSubfolder && !hasDubHint) return;
            if (!seen.Add(filePath)) return;

            string suffix = stemMatches && stem.Length > baseName.Length ? stem[baseName.Length..] : stem;
            string codeUpper = ExtractLangBadgeFromTokens(suffix, "DUB");
            string langLower = codeUpper.ToLowerInvariant();
            string label = SubLangMap.TryGetValue(langLower, out var m) ? m.Label : "Custom Dub";
            double mb = 0;
            try { mb = Math.Round(new FileInfo(filePath).Length / (1024.0 * 1024.0), 1); } catch { }
            list.Add(new ExternalDubAudioDto(langLower, label, Path.GetFileName(filePath), filePath, mb));
        }

        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
                InspectCandidate(f, insideDubSubfolder: false);

            if (!isShared)
            {
                foreach (var dubDirName in new[] { "Dub", "Dubs", "Dublaj", "Audio" })
                {
                    string dp = Path.Combine(dir, dubDirName);
                    if (!Directory.Exists(dp)) continue;
                    foreach (var f in Directory.EnumerateFiles(dp, "*.*", SearchOption.TopDirectoryOnly))
                        InspectCandidate(f, insideDubSubfolder: true);
                }
            }
        }
        catch { }

        return list;
    }

    private static bool HasNearbySubtitle(string dir, string videoBaseName)
    {
        try
        {
            bool requireStem = IsSharedMultiMovieFolder(dir);
            if (Directory.EnumerateFiles(dir).Any(x => SubExts.Contains(Path.GetExtension(x)) && (!requireStem || DoesSidecarStemMatchVideo(x, videoBaseName))))
                return true;
            foreach (var subFolder in new[] { "Subs", "subs", "Subtitles", "subtitles" })
            {
                string sp = Path.Combine(dir, subFolder);
                if (!Directory.Exists(sp)) continue;
                if (requireStem)
                {
                    string dedicated = Path.Combine(sp, videoBaseName);
                    if (Directory.Exists(dedicated) && Directory.EnumerateFiles(dedicated, "*.*", SearchOption.AllDirectories).Any(x => SubExts.Contains(Path.GetExtension(x))))
                        return true;
                }
                else if (Directory.EnumerateFiles(sp, "*.*", SearchOption.AllDirectories).Any(x => SubExts.Contains(Path.GetExtension(x))))
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static void AddParsedFilmEntry(string filePath, string folderPath, string badge, double sizeGb, bool hasSub, List<FilmEntry> list, HashSet<string> seen, bool isFolderPlaceholder = false, long fileAddedTs = 0)
    {
        if (!seen.Add(filePath)) return;
        string rawName = isFolderPlaceholder ? Path.GetFileName(filePath) : Path.GetFileNameWithoutExtension(filePath);
        if (rawName.Length < 4 || Regex.IsMatch(rawName, @"^(video_ts|stream|bdmv)$", RegexOptions.IgnoreCase))
            rawName = Path.GetFileName(folderPath);

        rawName = Regex.Replace(rawName, @"^www\.[^\s\-]+\s*-\s*", "", RegexOptions.IgnoreCase);

        string year = "";
        var ym = Regex.Match(rawName, @"\b(19[2-9]\d|20[0-2]\d)\b");
        if (ym.Success) year = ym.Groups[1].Value;

        string cleanTitle = ym.Success ? rawName[..ym.Index] : rawName;
        cleanTitle = cleanTitle.Replace('.', ' ').Replace('_', ' ').Trim(' ', '-', '[', '(', ']');
        if (string.IsNullOrWhiteSpace(cleanTitle)) cleanTitle = rawName;

        string fullCheck = filePath + " " + rawName;
        bool is4K = Regex.IsMatch(fullCheck, @"(?i)(2160p|\b4K\b|\bUHD\b)");
        bool isHdr = Regex.IsMatch(fullCheck, @"(?i)(\bHDR|\bDV\b|DoVi|Dolby\.?Vision)");
        bool isMaster = sizeGb >= 7.5 || is4K || isHdr || Regex.IsMatch(fullCheck, @"(?i)(REMUX|Criterion|SARTRE|\bMOC\b|\bWAC\b|\bBFI\b)");
        string recProfile = isMaster ? "Reference35mm" : "Restoration4K";

        string id = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(filePath)))[..12].ToLowerInvariant();
        list.Add(new FilmEntry(id, cleanTitle, year, filePath, folderPath, badge, sizeGb, is4K, isHdr, isMaster, hasSub, recProfile, fileAddedTs));
    }

    public static (string LuaPath, string TelemetryDir) EnsureMpvWatchTrackerScript()
    {
        string luaDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "mpv-scripts");
        string telDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "watch-telemetry");
        Directory.CreateDirectory(luaDir);
        Directory.CreateDirectory(telDir);
        string luaPath = Path.Combine(luaDir, "ucc_watch_tracker.lua");

        string luaCode = "-- Ultimate Control Center " + AppVersionInfo.DisplayVersion + @": Automatic Watch Progress, Completion Telemetry & Global Media Key IPC
local mp = require 'mp'
local options = require 'mp.options'

local opts = { ucc_out = '', ucc_ext_audio = '', ucc_sec_slang = '' }
options.read_options(opts, 'ucc')

local last_write = 0
local max_pos = 0
local last_dur = 0
local saw_eof = false
local cur_path = ''

local function hash_name(s)
  local h = 5381
  for i = 1, #s do h = (h * 33 + string.byte(s, i)) % 2147483647 end
  return string.format('wt_%08x.json', h)
end

local function json_esc(s)
  s = tostring(s or '')
  s = s:gsub('\\', '\\\\'):gsub('""', '\\""'):gsub('\r', ''):gsub('\n', '')
  return s
end

local function flush(force, eof_flag)
  if opts.ucc_out == '' or cur_path == '' then return end
  if not cur_path:match('^%a:[/\\]') and not cur_path:match('^\\\\') then return end
  local now = os.time()
  if not force and (now - last_write) < 15 then return end
  last_write = now
  local pos = max_pos
  local dur = last_dur
  local pct = 0
  if dur > 10 then pct = math.min(100, (pos / dur) * 100) end
  if eof_flag or saw_eof then
    pct = 100
    eof_flag = true
  end
  if pos < 30 and not eof_flag then return end
  local fp = opts.ucc_out .. '/' .. hash_name(cur_path:lower())
  local f = io.open(fp, 'w')
  if not f then return end
  f:write(string.format('{""path"":""%s"",""posSec"":%.2f,""durSec"":%.2f,""pct"":%.2f,""eof"":%s,""ts"":%d}',
    json_esc(cur_path), pos, dur, pct, eof_flag and 'true' or 'false', now))
  f:close()
end

local function smart_next()
  local pl_count = mp.get_property_number('playlist-count', 1) or 1
  local pl_pos = mp.get_property_number('playlist-pos', 0) or 0
  if pl_count > 1 and pl_pos + 1 < pl_count then
    mp.commandv('playlist-next')
    mp.osd_message('Next Track / Episode')
    return
  end
  local ch_count = mp.get_property_number('chapters', 0) or 0
  local ch_cur = mp.get_property_number('chapter', -1) or -1
  if ch_count > 1 and ch_cur + 1 < ch_count then
    mp.commandv('add', 'chapter', 1)
    mp.osd_message(string.format('Chapter %d / %d', ch_cur + 2, ch_count))
    return
  end
  mp.commandv('seek', 15, 'relative')
  mp.osd_message('Forward +15s')
end

local function smart_prev()
  local ch_count = mp.get_property_number('chapters', 0) or 0
  local ch_cur = mp.get_property_number('chapter', -1) or -1
  if ch_count > 1 and ch_cur > 0 then
    mp.commandv('add', 'chapter', -1)
    mp.osd_message(string.format('Chapter %d / %d', ch_cur, ch_count))
    return
  end
  local pl_count = mp.get_property_number('playlist-count', 1) or 1
  local pl_pos = mp.get_property_number('playlist-pos', 0) or 0
  if pl_count > 1 and pl_pos > 0 then
    mp.commandv('playlist-prev')
    mp.osd_message('Previous Track / Episode')
    return
  end
  mp.commandv('seek', -15, 'relative')
  mp.osd_message('Rewind -15s')
end

local function smart_toggle()
  mp.commandv('cycle', 'pause')
  local paused = mp.get_property_bool('pause', false)
  mp.osd_message(paused and 'Paused' or 'Playing')
  flush(true, false)
end

local function smart_stop()
  mp.set_property_bool('pause', true)
  mp.commandv('write-watch-later-config')
  flush(true, false)
  mp.osd_message('Stopped (Progress Saved)')
end

mp.register_script_message('ucc-media-next', smart_next)
mp.register_script_message('ucc-media-prev', smart_prev)
mp.register_script_message('ucc-media-toggle', smart_toggle)
mp.register_script_message('ucc-media-stop', smart_stop)
mp.add_forced_key_binding('NEXT', 'ucc_key_next', smart_next)
mp.add_forced_key_binding('PREV', 'ucc_key_prev', smart_prev)
mp.add_forced_key_binding('STOP', 'ucc_key_stop', smart_stop)

mp.register_event('file-loaded', function()
  cur_path = mp.get_property('path', '')
  max_pos = 0
  last_dur = mp.get_property_number('duration', 0) or 0
  saw_eof = false
  if opts.ucc_ext_audio == '1' then
    local tracks = mp.get_property_native('track-list') or {}
    for _, tr in ipairs(tracks) do
      if tr.type == 'audio' and tr.external == true and tr.id then
        mp.set_property_number('aid', tr.id)
        break
      end
    end
  end
  if opts.ucc_sec_slang ~= '' then
    local wanted = {}
    for tok in string.gmatch(opts.ucc_sec_slang:lower(), '[^,]+') do
      wanted[tok] = true
    end
    local tracks = mp.get_property_native('track-list') or {}
    local prim_sid = mp.get_property_number('sid', -1) or -1
    for _, tr in ipairs(tracks) do
      if tr.type == 'sub' and tr.id and tr.id ~= prim_sid then
        local tl = tostring(tr.lang or ''):lower()
        local tt = tostring(tr.title or ''):lower()
        local matched = wanted[tl]
        if not matched then
          for w, _ in pairs(wanted) do
            if (tl ~= '' and tl:find(w, 1, true)) or (tt ~= '' and tt:find('.' .. w .. '.', 1, true)) then
              matched = true
              break
            end
          end
        end
        if matched then
          mp.set_property_number('secondary-sid', tr.id)
          mp.set_property_number('secondary-sub-pos', 8)
          break
        end
      end
    end
  end
end)

mp.observe_property('time-pos', 'number', function(_, v)
  if v and v > max_pos then max_pos = v end
  local d = mp.get_property_number('duration', 0) or 0
  if d > 0 then last_dur = d end
  if max_pos >= 30 then flush(false, false) end
end)

mp.observe_property('eof-reached', 'bool', function(_, v)
  if v then saw_eof = true; flush(true, true) end
end)

mp.register_event('end-file', function(ev)
  if ev and ev.reason == 'eof' then saw_eof = true end
  flush(true, saw_eof)
end)

mp.register_event('shutdown', function()
  flush(true, saw_eof)
end)
";
        try
        {
            if (!File.Exists(luaPath) || File.ReadAllText(luaPath) != luaCode)
                File.WriteAllText(luaPath, luaCode, new UTF8Encoding(false));
        }
        catch { }
        return (luaPath.Replace('\\', '/'), telDir.Replace('\\', '/'));
    }

    public int IngestWatchTelemetry(TvSeriesService? tvSvc = null)
    {
        int updated = 0;
        var st = LoadCinemaUserState();
        bool cinChanged = false;
        bool needRecompute = false;

        var films = GetFilms(false, false, true);
        var byNorm = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
        var byLeaf = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in films)
        {
            byNorm[NormalizeCatalogJunctionPath(f.FilePath).ToLowerInvariant()] = f;
            string leaf = Path.GetFileName(f.FilePath);
            if (!string.IsNullOrEmpty(leaf)) byLeaf[leaf] = f;
        }

        string telDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "watch-telemetry");
        if (Directory.Exists(telDir))
        {
            foreach (var jf in Directory.EnumerateFiles(telDir, "wt_*.json").ToList())
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(jf));
                    var r = doc.RootElement;
                    string path = r.TryGetProperty("path", out var pEl) ? (pEl.GetString() ?? "") : "";
                    double posSec = r.TryGetProperty("posSec", out var ps) ? ps.GetDouble() : 0;
                    double durSec = r.TryGetProperty("durSec", out var ds) ? ds.GetDouble() : 0;
                    double pct = r.TryGetProperty("pct", out var pc) ? pc.GetDouble() : (durSec > 10 ? Math.Min(100, posSec * 100.0 / durSec) : 0);
                    bool eof = r.TryGetProperty("eof", out var ef) && ef.GetBoolean();
                    long ts = r.TryGetProperty("ts", out var tsEl) ? tsEl.GetInt64() : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    if (string.IsNullOrWhiteSpace(path)) continue;

                    string norm = NormalizeCatalogJunctionPath(path).ToLowerInvariant();
                    FilmEntry? film = null;
                    if (!byNorm.TryGetValue(norm, out film))
                        byLeaf.TryGetValue(Path.GetFileName(path), out film);

                    if (film != null)
                    {
                        if (eof || pct >= 88.0)
                        {
                            if (!st.Watched.Contains(film.Id) || ResolveWatchStatus(st, film.Id) != "finished")
                            {
                                st.Watched.Add(film.Id);
                                st.AutoFinished.Add(film.Id);
                                st.WatchStatus[film.Id] = "finished";
                                st.ResumeAt.Remove(film.Id);
                                st.ProgressPct[film.Id] = 100;
                                st.LastWatchedTs[film.Id] = Math.Max(st.LastWatchedTs.TryGetValue(film.Id, out var prev) ? prev : 0, ts);
                                cinChanged = true;
                                needRecompute = true;
                                updated++;
                                _runner.Log("Watch Tracker", $"Auto-marked Film FINISHED ({Math.Round(pct)}%): {film.Title}");
                            }
                            try { File.Delete(jf); } catch { }
                        }
                        else if (posSec >= 30.0)
                        {
                            if (ResolveWatchStatus(st, film.Id) != "finished")
                            {
                                var span = TimeSpan.FromSeconds(posSec);
                                st.WatchStatus[film.Id] = "in_progress";
                                st.ResumeAt[film.Id] = $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}";
                                st.ProgressPct[film.Id] = Math.Round(pct, 1);
                                st.LastWatchedTs[film.Id] = Math.Max(st.LastWatchedTs.TryGetValue(film.Id, out var prev) ? prev : 0, ts);
                                cinChanged = true;
                                updated++;
                            }
                        }
                    }
                    else if (tvSvc != null)
                    {
                        if (tvSvc.ApplyEpisodeTelemetry(path, posSec, durSec, pct, eof, ts))
                        {
                            updated++;
                            if (eof || pct >= 88.0)
                            {
                                _runner.Log("Watch Tracker", $"Auto-marked TV Episode FINISHED ({Math.Round(pct)}%): {Path.GetFileName(path)}");
                                try { File.Delete(jf); } catch { }
                            }
                        }
                    }
                }
                catch { }
            }
        }

        // Check MPC-HC64 MediaHistory vs IMDb runtimeMin (>= 88% watched -> auto-finished!)
        try
        {
            string imdbDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "cinema-imdb-db.json");
            if (File.Exists(imdbDbPath))
            {
                var imdb = JsonNode.Parse(File.ReadAllText(imdbDbPath)) as JsonObject;
                var mpc = ReadMpcHcMediaHistory();
                if (imdb != null && mpc.Count > 0)
                {
                    foreach (var f in films)
                    {
                        if (ResolveWatchStatus(st, f.Id) == "finished") continue;
                        var entry = LookupHistoryEntry(f.FilePath, mpc);
                        if (entry == null || entry.PositionMs < 30000) continue;
                        int rtMin = imdb[f.Id]?["runtimeMin"]?.GetValue<int>() ?? 0;
                        if (rtMin < 20) continue;
                        double pct = (entry.PositionMs / (rtMin * 60000.0)) * 100.0;
                        if (pct >= 88.0)
                        {
                            st.Watched.Add(f.Id);
                            st.AutoFinished.Add(f.Id);
                            st.WatchStatus[f.Id] = "finished";
                            st.ResumeAt.Remove(f.Id);
                            st.ProgressPct[f.Id] = 100;
                            st.LastWatchedTs[f.Id] = Math.Max(st.LastWatchedTs.TryGetValue(f.Id, out var prev) ? prev : 0, entry.LastOpenedTs);
                            cinChanged = true;
                            needRecompute = true;
                            updated++;
                            _runner.Log("Watch Tracker", $"Auto-marked Film FINISHED from history ({Math.Round(pct)}%): {f.Title}");
                        }
                        else if (pct >= 1.0)
                        {
                            double prevPct = st.ProgressPct.TryGetValue(f.Id, out var pp) ? pp : 0;
                            if (pct > prevPct + 0.5)
                            {
                                st.ProgressPct[f.Id] = Math.Round(pct, 1);
                                cinChanged = true;
                            }
                        }
                    }
                }
            }
        }
        catch { }

        // 3. Parse VLC RecentsMRL (vlc-qt-interface.ini -> list=... & times=... in seconds)
        try
        {
            string vlcIni = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vlc", "vlc-qt-interface.ini");
            if (File.Exists(vlcIni))
            {
                var lines = File.ReadAllLines(vlcIni);
                bool inRecents = false;
                string[]? mrlList = null;
                string[]? timeList = null;
                foreach (var ln in lines)
                {
                    string tr = ln.Trim();
                    if (tr.StartsWith("[", StringComparison.Ordinal))
                    {
                        inRecents = tr.Equals("[RecentsMRL]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    if (!inRecents) continue;
                    if (tr.StartsWith("list=", StringComparison.OrdinalIgnoreCase))
                        mrlList = tr[5..].Split(new[] { ", " }, StringSplitOptions.None);
                    else if (tr.StartsWith("times=", StringComparison.OrdinalIgnoreCase))
                        timeList = tr[6..].Split(new[] { ", " }, StringSplitOptions.None);
                }

                if (mrlList != null && timeList != null)
                {
                    string imdbDbPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "cinema-imdb-db.json");
                    var imdb = File.Exists(imdbDbPath) ? JsonNode.Parse(File.ReadAllText(imdbDbPath)) as JsonObject : null;
                    long vlcTs = new DateTimeOffset(File.GetLastWriteTimeUtc(vlcIni)).ToUnixTimeSeconds();
                    int n = Math.Min(mrlList.Length, timeList.Length);
                    for (int i = 0; i < n; i++)
                    {
                        string rawMrl = mrlList[i].Trim();
                        if (!rawMrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!int.TryParse(timeList[i].Trim(), out int sec) || sec < 30) continue;
                        string localPath;
                        try { localPath = new Uri(rawMrl).LocalPath; } catch { continue; }
                        string norm = NormalizeCatalogJunctionPath(localPath).ToLowerInvariant();
                        FilmEntry? film = null;
                        if (!byNorm.TryGetValue(norm, out film))
                            byLeaf.TryGetValue(Path.GetFileName(localPath), out film);

                        if (film != null)
                        {
                            if (ResolveWatchStatus(st, film.Id) == "finished") continue;
                            int rtMin = imdb?[film.Id]?["runtimeMin"]?.GetValue<int>() ?? 0;
                            double pct = rtMin >= 20 ? Math.Min(100, (sec / (rtMin * 60.0)) * 100.0) : 0;
                            if (pct >= 88.0)
                            {
                                st.Watched.Add(film.Id);
                                st.AutoFinished.Add(film.Id);
                                st.WatchStatus[film.Id] = "finished";
                                st.ResumeAt.Remove(film.Id);
                                st.ProgressPct[film.Id] = 100;
                                st.LastWatchedTs[film.Id] = Math.Max(st.LastWatchedTs.TryGetValue(film.Id, out var prev) ? prev : 0, vlcTs);
                                cinChanged = true;
                                needRecompute = true;
                                updated++;
                                _runner.Log("Watch Tracker", $"Auto-marked Film FINISHED from VLC ({Math.Round(pct)}%): {film.Title}");
                            }
                            else
                            {
                                var span = TimeSpan.FromSeconds(sec);
                                st.WatchStatus[film.Id] = "in_progress";
                                st.ResumeAt[film.Id] = $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}";
                                if (pct >= 1.0) st.ProgressPct[film.Id] = Math.Round(pct, 1);
                                st.LastWatchedTs[film.Id] = Math.Max(st.LastWatchedTs.TryGetValue(film.Id, out var prev) ? prev : 0, vlcTs);
                                cinChanged = true;
                            }
                        }
                        else if (tvSvc != null)
                        {
                            if (tvSvc.ApplyEpisodeTelemetry(localPath, sec, 0, 0, false, vlcTs))
                                updated++;
                        }
                    }
                }
            }
        }
        catch { }

        if (cinChanged)
        {
            SaveCinemaUserState(st);
            FilmsCacheInvalidated?.Invoke();
        }
        if (updated > 0)
        {
            LiveEventBus.Emit(
                category: "action_applied",
                title: "Watch Progress Synced",
                summary: $"Synced watch progress across {updated} media item(s).",
                severity: "info",
                refreshTargets: new[] { "films", "tv", "quickhub" },
                source: "Watch Tracker");
        }
        if (needRecompute) _coupleTaste?.Recompute();
        return updated;
    }

    private static string ResolveRealVideoFile(string pathOrFolder)
    {
        if (File.Exists(pathOrFolder))
        {
            if (pathOrFolder.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
                return File.ReadAllText(pathOrFolder).Trim();
            return pathOrFolder;
        }
        if (Directory.Exists(pathOrFolder))
        {
            return Directory.EnumerateFiles(pathOrFolder, "*.*", SearchOption.AllDirectories)
                .Where(f => VideoExts.Contains(Path.GetExtension(f)))
                .OrderByDescending(f => new FileInfo(f).Length)
                .FirstOrDefault() ?? pathOrFolder;
        }
        return pathOrFolder;
    }

    public static int EnsureMediaPlayersVrrOptOut(bool force = false)
    {
        if (_mediaPlayersVrrOptOutApplied && !force) return 0;
        _mediaPlayersVrrOptOutApplied = true;
        int updated = 0;
        try
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var candidates = new[]
            {
                ProcessRunner.MpvExe,
                UniversalPlatformResolver.ResolveToolExe("mpv"),
                ProcessRunner.VlcExe,
                UniversalPlatformResolver.ResolveToolExe("vlc"),
                UniversalPlatformResolver.ResolveToolExe("mpc-hc"),
                UniversalPlatformResolver.ResolveToolExe("kodi"),
                Path.Combine(pf, @"MPV Player\mpv.exe"),
                Path.Combine(pf, @"VideoLAN\VLC\vlc.exe"),
                Path.Combine(userProf, @"VLC\vlc.exe"),
                Path.Combine(pf86, @"K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe"),
                Path.Combine(pf, @"MPC-HC\mpc-hc64.exe"),
                Path.Combine(pf, @"MPC-BE x64\mpc-be64.exe"),
                Path.Combine(pf, @"DAUM\PotPlayer\PotPlayerMini64.exe"),
                Path.Combine(localApp, @"Programs\Jellyfin Media Player\JellyfinMediaPlayer.exe")
            };
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            if (key == null) return 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in candidates)
            {
                if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
                string full;
                try { full = Path.GetFullPath(raw); } catch { continue; }
                if (!seen.Add(full)) continue;
                string desired = "AutoHDREnable=0;GpuPreference=2;SwapEffectUpgradeEnable=0;VRROptimizeEnable=0;";
                string existing = key.GetValue(full) as string ?? "";
                if (!string.Equals(existing, desired, StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue(full, desired, RegistryValueKind.String);
                    updated++;
                }
            }
        }
        catch { }
        return updated;
    }

    private static bool _mediaPlayersVrrOptOutApplied;

    public static bool PatchMpvConfForZeroFlash240Hz(string mpvConfPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(mpvConfPath) || !File.Exists(mpvConfPath)) return false;
            string raw = File.ReadAllText(mpvConfPath);
            string next = raw;
            if (Regex.IsMatch(next, @"(?m)^d3d11-flip=.*$"))
                next = Regex.Replace(next, @"(?m)^d3d11-flip=.*$", "d3d11-flip=no");
            else if (Regex.IsMatch(next, @"(?m)^gpu-api=.*$"))
                next = Regex.Replace(next, @"(?m)^gpu-api=.*$", "$0\nd3d11-flip=no");
            else
                next = next.TrimEnd() + "\nd3d11-flip=no\n";

            if (Regex.IsMatch(next, @"(?m)^video-sync=.*$"))
                next = Regex.Replace(next, @"(?m)^video-sync=.*$", "video-sync=audio");
            else
                next = next.TrimEnd() + "\nvideo-sync=audio\n";

            if (Regex.IsMatch(next, @"(?m)^interpolation=.*$"))
                next = Regex.Replace(next, @"(?m)^interpolation=.*$", "interpolation=no");

            if (Regex.IsMatch(next, @"(?m)^target-colorspace-hint=.*$"))
                next = Regex.Replace(next, @"(?m)^target-colorspace-hint=.*$", "target-colorspace-hint=auto");

            if (next != raw)
            {
                File.WriteAllText(mpvConfPath, next, new UTF8Encoding(false));
                return true;
            }
        }
        catch { }
        return false;
    }

    // --- PER-FILM PLAYBACK, FFPROBE HDR/DOVI INSPECTOR & 1-CLICK SUBTITLE AUTO-PATCHER ---
    public async Task<object> PlayFilmAsync(string pathOrFolder, string profile = "Auto", string player = "SmartCinema", string? resumeOverride = null, bool startFromZero = false, string? audioLangOverride = null, string? subLangOverride = null, bool recordFilmState = true, string? secondarySubOverride = null, int subDelayMs = 0, int audioDelayMs = 0)
    {
        EnsureMediaPlayersVrrOptOut();
        string videoFile = ResolveRealVideoFile(pathOrFolder);
        if (!File.Exists(videoFile))
            return new { ok = false, message = $"Video file not found: {videoFile}" };

        if(EmptyMatroskaHeader(videoFile))
            return new {ok=false,message="Empty MKV header. Restore the original from a verified backup before playback. No media or subtitle changes were made."};

        // Resolve resume timestamp BEFORE updating state (hash normalized real videoFile path!)
        var playState = LoadCinemaUserState();
        string normVideoPath = NormalizeCatalogJunctionPath(videoFile);
        string fid = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(normVideoPath.ToLowerInvariant())))[..12].ToLowerInvariant();
        long startMs = startFromZero ? 0 : ResolveBestResumeMs(videoFile, playState, resumeOverride);
        string resumedLabel = (!startFromZero && startMs >= 5000) ? FormatMsToTimestamp(startMs) : "";

        // Record in Last Watched & mark "in_progress" (Started — Not Finished!) unless already Finished or playing a TV episode!
        if (recordFilmState)
        {
            try
            {
                playState.LastPlayedId = fid;
                if (!playState.Watched.Contains(fid))
                    playState.WatchStatus[fid] = "in_progress";
                if (startFromZero)
                    playState.ResumeAt.Remove(fid);
                else if (!string.IsNullOrWhiteSpace(resumeOverride) && startMs >= 5000)
                    playState.ResumeAt[fid] = resumedLabel;
                playState.LastWatchedTs[fid] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                SaveCinemaUserState(playState);
            }
            catch { }
        }

        // Resolve effective Audio & Text/Subtitle languages (per-call -> per-film override -> global default)
        string effAudioLang = ResolveEffectiveLang(audioLangOverride, playState.AudioLangOverrides, fid, string.IsNullOrWhiteSpace(playState.PreferredAudioLang) ? "de" : playState.PreferredAudioLang, allowOff: false);
        string globalSubDefault = string.Equals(playState.SubtitlesMode, "off", StringComparison.OrdinalIgnoreCase)
            ? "off"
            : (string.IsNullOrWhiteSpace(playState.PreferredSubLang) ? "de" : playState.PreferredSubLang);
        string effSubLang = ResolveEffectiveLang(subLangOverride, playState.SubLangOverrides, fid, globalSubDefault, allowOff: true);
        string globalDualSubDefault = !string.IsNullOrWhiteSpace(playState.DualSubMode) && !string.Equals(playState.DualSubMode, "off", StringComparison.OrdinalIgnoreCase)
            ? playState.DualSubMode
            : (_wave4?.GetDefaultSecondarySubLang() ?? "off");
        string effDualSub = ResolveEffectiveLang(secondarySubOverride, playState.DualSubOverrides, fid, globalDualSubDefault, allowOff: true);
        if (effSubLang == "off" || string.Equals(effDualSub, effSubLang, StringComparison.OrdinalIgnoreCase))
            effDualSub = "off";
        string secAudio = string.IsNullOrWhiteSpace(playState.SecondaryAudioLang) ? "en" : playState.SecondaryAudioLang;
        string secSub = string.IsNullOrWhiteSpace(playState.SecondarySubLang) ? "en" : playState.SecondarySubLang;
        string alangList = BuildLangPriorityList(effAudioLang, secAudio, includeAliases: true);
        string slangList = effSubLang == "off" ? "" : BuildLangPriorityList(effSubLang, secSub, includeAliases: true);
        string dualSlangList = effDualSub == "off" ? "" : BuildLangPriorityList(effDualSub, effDualSub, includeAliases: true);
        string dualTag = effDualSub == "off" ? "" : $" + Top Sub: {effDualSub.ToUpperInvariant()}";
        string langTag = $" [Audio: {effAudioLang.ToUpperInvariant()} | Text: {(effSubLang == "off" ? "OFF" : effSubLang.ToUpperInvariant())}{dualTag}]";

        string mpvExe = ProcessRunner.MpvExe;
        bool useMpv = File.Exists(mpvExe) && (player == "mpv" || ((player is "SmartCinema" or "CoupleCouchTv" or "TvSpeakersCinema" or "TvPlusSpeakersCinema") && playState.CinemaPlayer.Equals("mpv", StringComparison.OrdinalIgnoreCase)));

        // Auto-fetch missing primary (and optional bilingual secondary) subtitle:
        // - For mpv: NEVER block playback startup! Launch mpv in <0.3s and hot-attach any missing synced .srt live over \\.\pipe\ucc-mpv.
        // - For legacy players without live IPC sub-add (MPC-HC / VLC): fetch before launch if missing.
        bool needBgPrimarySub = false;
        bool needBgDualSub = false;
        try
        {
            if (playState.AutoFetchSubOnPlay && effSubLang != "off")
            {
                var existingSubs = DetectFilmSubtitleLanguages(videoFile);
                bool hasWantedLang = existingSubs.Contains(effSubLang, StringComparer.OrdinalIgnoreCase)
                    || (existingSubs.Contains("SRT", StringComparer.OrdinalIgnoreCase) && existingSubs.Count == 1);
                needBgPrimarySub = !hasWantedLang;
                needBgDualSub = effDualSub != "off" && !existingSubs.Contains(effDualSub, StringComparer.OrdinalIgnoreCase);

                if (!useMpv)
                {
                    if (needBgPrimarySub)
                        await AutoPatchFilmSubtitlesAsync(videoFile, effSubLang, null, allowBrowserFallback: false);
                    if (needBgDualSub)
                        await AutoPatchFilmSubtitlesAsync(videoFile, effDualSub, null, allowBrowserFallback: false);
                }
            }
        }
        catch { }

        // Detect attached external dubbing audio files (.dub.ac3 / .mka / .aac / .mp3)
        var attachedDubs = DetectFilmDubAudioFiles(videoFile);
        bool hasExplicitAudioChoice = !string.IsNullOrWhiteSpace(audioLangOverride) || playState.AudioLangOverrides.ContainsKey(fid);
        var preferredDub = attachedDubs.FirstOrDefault(d => d.Lang.Equals(effAudioLang, StringComparison.OrdinalIgnoreCase))
            ?? (!hasExplicitAudioChoice && attachedDubs.Count == 1 ? attachedDubs[0] : null);
        if (preferredDub != null)
            langTag = $" [Dub Audio: {preferredDub.Lang.ToUpperInvariant()} ({preferredDub.FileName}) | Text: {(effSubLang == "off" ? "OFF" : effSubLang.ToUpperInvariant())}]";

        if (player is "CoupleCouchTv" or "TvSpeakersCinema" or "TvPlusSpeakersCinema")
        {
            await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-CouchTvMode.ps1"), new[] { "-Mode", "TV" }, 35000, true, "Switch to 48\" LG TV Cinema");
            await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-CinemaAudioMode.ps1"), new[] { "-Target", "TV" }, 8000, true, "HDMI Atmos Bitstream -> 48\" LG C1");
            // Keep mpv & MPC-VR peak luminance synced to canonical TV Peak Nits (hdr-nits-config.json) immediately before launching
            try
            {
                int tvNits = new HdrGuardAndModUpdaterService(_runner).LoadNitsConfig().Tv48PeakNits;
                if (tvNits < 400) tvNits = 800;
                // mpv output is scoped to this file through launch options.
                using var vrKey = Registry.CurrentUser.OpenSubKey(@"Software\MPC-BE Filters\MPC Video Renderer", writable: true);
                vrKey?.SetValue("HdrDisplayNits", tvNits, RegistryValueKind.DWord);
            }
            catch { }

            if (player == "CoupleCouchTv")
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-AudioMatrix.ps1"), new[] { "-Mode", "DualHeadphonesSame", "-NoPopup" }, 12000, true, "2 Headphones Couple Movie Sync");
            else if (player == "TvPlusSpeakersCinema")
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-AudioMatrix.ps1"), new[] { "-Mode", "TvPlusSpeakers", "-NoPopup" }, 12000, true, "48\" LG TV + Logitech Surround Cinema");
            // TvSpeakersCinema keeps Switch-CouchTvMode's direct LG TV SSCR2 HDMI 2.1 speaker output
        }
        else if (player is "SmartCinema" or "mpv")
        {
            // Sync mpv & MPC-VR peak luminance to the ACTUAL active display (TV vs Desk), never blindly overwriting with the wrong panel!
            try
            {
                var nCfg = new HdrGuardAndModUpdaterService(_runner).LoadNitsConfig();
                bool onTvNow = NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode.Contains("TV", StringComparison.OrdinalIgnoreCase);
                int activeNits = onTvNow ? nCfg.Tv48PeakNits : NativeDisplaySwitchHelper.GetPrimaryRefreshRateHz() >= 360
                    ? nCfg.Desk480PeakNits : nCfg.Desk32PeakNits;
                if (activeNits < 400) activeNits = onTvNow ? 800 : 1200;
                string mpvConf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv", "mpv.conf");
                if (File.Exists(mpvConf))
                {
                    string raw = File.ReadAllText(mpvConf);
                    string next = Regex.Replace(raw, @"(?m)^target-peak=\d+", $"target-peak={activeNits}");
                    if (next != raw) File.WriteAllText(mpvConf, next, new UTF8Encoding(false));
                }
                using var vrKey = Registry.CurrentUser.OpenSubKey(@"Software\MPC-BE Filters\MPC Video Renderer", writable: true);
                vrKey?.SetValue("HdrDisplayNits", activeNits, RegistryValueKind.DWord);
            }
            catch { }
        }

        string resumeSuffix = !string.IsNullOrEmpty(resumedLabel) ? $" (resumed from {resumedLabel})" : (startFromZero ? " (from 00:00:00)" : "");

        if (player == "vlc")
        {
            string vlcStart = startFromZero ? " --start-time=0" : (startMs >= 5000 ? $" --start-time={(startMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)}" : "");
            string vlcLang = $" --audio-language={alangList}" + (effSubLang == "off" ? " --sub-track=-1" : $" --sub-language={slangList}");
            string vlcDub = preferredDub != null ? $" --input-slave=\"{preferredDub.FilePath}\"" : "";
            string vlcHttp = $" --extraintf=http --http-host=127.0.0.1 --http-port=8080 --http-password={ResolveVlcHttpPassword()}";
            _runner.LaunchDetached(ProcessRunner.VlcExe, $"\"{videoFile}\" --fullscreen{vlcHttp}{vlcStart}{vlcLang}{vlcDub}");
            return new { ok = true, audioLang = effAudioLang, subLang = effSubLang, dubAudio = preferredDub?.FileName ?? "", resumedAt = resumedLabel, message = $"Playing in VLC: {Path.GetFileName(videoFile)}{langTag}{resumeSuffix}" };
        }
        if (useMpv)
        {
            try
            {
                string mpvConfHeal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv", "mpv.conf");
                PatchMpvConfForZeroFlash240Hz(mpvConfHeal);
            }
            catch { }
            string wlDir = Path.Combine(ProcessRunner.GameToolsDir, "mpv-watch-later").Replace('\\', '/');
            string shaderCacheDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "mpv-shader-cache").Replace('\\', '/');
            try { Directory.CreateDirectory(wlDir); Directory.CreateDirectory(shaderCacheDir); } catch { }
            var (luaPath, telDir) = EnsureMpvWatchTrackerScript();
            string startArg = startFromZero
                ? " --start=0"
                : (startMs >= 5000 ? $" --start={(startMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture)}" : "");
            string mpvLang = $" --alang={alangList}" + (effSubLang == "off" ? " --sid=no" : $" --slang={slangList}");
            var orderedDubs = new List<ExternalDubAudioDto>();
            if (preferredDub != null) orderedDubs.Add(preferredDub);
            foreach (var d in attachedDubs)
                if (!orderedDubs.Any(x => x.FilePath.Equals(d.FilePath, StringComparison.OrdinalIgnoreCase)))
                    orderedDubs.Add(d);
            string mpvDubArgs = orderedDubs.Count > 0
                ? string.Concat(orderedDubs.Select(d => $" --audio-file=\"{d.FilePath}\""))
                : "";
            string extAudioOpt = preferredDub != null ? ",ucc_ext_audio=1" : "";
            string secSubOpt = !string.IsNullOrEmpty(dualSlangList) ? $",ucc_sec_slang={dualSlangList}" : "";
            string subFilesAutoArg = !string.IsNullOrEmpty(dualSlangList) ? " --sub-auto=fuzzy --secondary-sub-pos=8" : "";
            var media = await ProbeAvAsync(videoFile);
            var activeScreen = ScreenNow();
            var outputs = Outputs();
            string avKey = AvKey("film", videoFile);
            var policy = ActiveRules(avKey, activeScreen, outputs);
            var german = effSubLang is "de" or "deu" or "ger" ? GermanSidecar(videoFile) : null;
            var measured = KnownTiming(avKey, videoFile, german);
            var options = AvOptions(media, activeScreen, policy with {Timing="off"}, null, false, subDelayMs, audioDelayMs);
            string inputArgs=options.Remove("vf-add",out string? filter)?" --vf-add="+filter:"";
            string delayArgs = string.Concat(options.Select(opt => $" --{opt.Key}={opt.Value}"));
            if (outputs.Any(o=>o.Id==policy.Route) && WasapiRoute(policy.Route) is {} route)
                delayArgs += " --audio-device=" + route;
            else delayArgs += " --audio-device=auto";
            if (german != null && effDualSub == "off")
                delayArgs += $" --sub-auto=no --sub-file=\"{german}\"";
            string native4KShaderOverride = ShaderPolicy(policy, media, activeScreen, playState.MpvUpscaler);

            string scriptArg = File.Exists(luaPath) ? $" --script=\"{luaPath}\" --script-opts=ucc_out=\"{telDir}\"{extAudioOpt}{secSubOpt}" : "";
            string mpvArgs = $"--{{ \"{videoFile}\"{inputArgs} --}} --reset-on-next-file=vf --fullscreen --d3d11-flip=no --video-sync=audio --idle=no --gpu-shader-cache-dir=\"{shaderCacheDir}\"{native4KShaderOverride} --input-ipc-server=\\\\.\\pipe\\ucc-mpv --save-position-on-quit=yes --resume-playback=yes --write-filename-in-watch-later-config=yes --watch-later-dir=\"{wlDir}\"{startArg}{mpvLang}{subFilesAutoArg}{delayArgs}{mpvDubArgs}{scriptArg}";
            _runner.LaunchDetached(mpvExe, mpvArgs);
            _ = FollowPlaybackAsync(videoFile, media, activeScreen, german, german!=null && measured==null && media.Subs.Length>0, subDelayMs, audioDelayMs, measured);

            if (needBgPrimarySub || needBgDualSub)
            {
                _ = FetchAndHotAttachSubtitlesToRunningMpvAsync(videoFile, effSubLang, needBgPrimarySub, effDualSub, needBgDualSub);
            }
            string msg = $"mpv • {Path.GetFileName(videoFile)} • {media.Width}×{media.Height} • {media.Transfer} → {options.GetValueOrDefault("target-trc","player")} • {activeScreen.Mode}{langTag}{resumeSuffix}";
            return new
            {
                ok = true,
                player = "mpv",
                upscaler = native4KShaderOverride.Length > 0 ? "native" : playState.MpvUpscaler,
                requested = options,
                audioLang = effAudioLang,
                subLang = effSubLang,
                resumedAt = resumedLabel,
                message = msg
            };
        }

        // Sync effective Audio & Subtitle order + Loopback Web Server (:13579) to MPC-HC64 registry before launching
        try
        {
            using var mpcLangKey = Registry.CurrentUser.CreateSubKey(@"Software\MPC-HC\MPC-HC\Settings");
            mpcLangKey?.SetValue("AllowWebServer", 1, RegistryValueKind.DWord);
            mpcLangKey?.SetValue("ListenPort", 13579, RegistryValueKind.DWord);
            mpcLangKey?.SetValue("LocalHostOnly", 1, RegistryValueKind.DWord);
            mpcLangKey?.SetValue("EnableWebServer", 1, RegistryValueKind.DWord);
            mpcLangKey?.SetValue("WebServerPort", 13579, RegistryValueKind.DWord);
            mpcLangKey?.SetValue("WebServerLocalhostOnly", 1, RegistryValueKind.DWord);
            mpcLangKey?.SetValue("AudioLanguageOrder", BuildMpcLangOrder(effAudioLang, secAudio), RegistryValueKind.String);
            if (effSubLang == "off")
            {
                mpcLangKey?.SetValue("SubtitlesLanguageOrder", "", RegistryValueKind.String);
            }
            else
            {
                mpcLangKey?.SetValue("SubtitlesLanguageOrder", BuildMpcLangOrder(effSubLang, secSub), RegistryValueKind.String);
            }
        }
        catch { }

        string smartScript = Path.Combine(ProcessRunner.GameToolsDir, "Start-SmartCinema.ps1");
        bool suppressPopup = !File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "notification-policy.json"))
                          || File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "quiet-popups.flag"));
        string popupArg = suppressPopup ? " -NoPopup" : "";
        string startMsArg = (startFromZero || startMs >= 5000) ? $" -StartMs {(startFromZero ? 0 : startMs)}" : "";
        string dubScriptArg = preferredDub != null ? $" -DubPath \"{preferredDub.FilePath}\"" : "";
        if (File.Exists(smartScript))
        {
            _runner.LaunchDetached(ProcessRunner.PsExe, $"-NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{smartScript}\" -Profile {profile} -MoviePath \"{videoFile}\"{dubScriptArg}{startMsArg}{popupArg}");
        }
        else
        {
            string mpcDirect = UniversalPlatformResolver.ResolveToolExe("mpc-hc");
            string mpcDub = preferredDub != null ? $" /dub \"{preferredDub.FilePath}\"" : "";
            string mpcStart = (startFromZero || startMs >= 5000) ? $" /start {(startFromZero ? 0 : startMs)}" : "";
            if (File.Exists(mpcDirect))
                _runner.LaunchDetached(mpcDirect, $"\"{videoFile}\" /play /fullscreen{mpcStart}{mpcDub}");
            else if (File.Exists(ProcessRunner.VlcExe))
                _runner.LaunchDetached(ProcessRunner.VlcExe, $"\"{videoFile}\" --fullscreen" + (preferredDub != null ? $" --input-slave=\"{preferredDub.FilePath}\"" : ""));
            else
                _runner.LaunchDetached(videoFile);
        }
        return new
        {
            ok = true,
            audioLang = effAudioLang,
            subLang = effSubLang,
            resumedAt = resumedLabel,
            message = player == "CoupleCouchTv"
                ? $"Date-Night Movie Started on 48\" LG OLED TV + Both Headphones Synchronized: {Path.GetFileName(videoFile)}{langTag}{resumeSuffix}!"
                : $"Launched {Path.GetFileName(videoFile)} in MPC-HC64 Smart Cinema ({profile}){langTag}{resumeSuffix}!"
        };
    }

    public async Task<object> InspectFilmWithFfprobeAsync(string pathOrFolder)
    {
        string videoFile = ResolveRealVideoFile(pathOrFolder);
        if (!File.Exists(videoFile)) return new { ok = false, message = "Video file not found." };

        string probe = File.Exists(ProcessRunner.FfprobeExe)
            ? ProcessRunner.FfprobeExe
            : Path.Combine(ProcessRunner.GameToolsDir, @"JellyfinServer\jellyfin\ffprobe.exe");
        if (!File.Exists(probe)) return new { ok = false, message = "ffprobe.exe not found." };

        var res = await _runner.RunProcessAsync(probe,
            new[] { "-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", videoFile },
            15000, logActivity: true, logTitle: $"FFprobe Inspect: {Path.GetFileName(videoFile)}");

        if (!res.Ok || string.IsNullOrWhiteSpace(res.StdOut))
            return new { ok = false, message = res.Combined };

        try
        {
            var root = JsonNode.Parse(res.StdOut);
            var streams = root?["streams"]?.AsArray();
            var fmt = root?["format"];

            var vid = streams?.FirstOrDefault(s => s?["codec_type"]?.GetValue<string>() == "video");
            var auds = streams?.Where(s => s?["codec_type"]?.GetValue<string>() == "audio")
                .Select(a => $"{a?["codec_name"]?.GetValue<string>()?.ToUpperInvariant()} {a?["channels"]}ch ({a?["tags"]?["language"]?.GetValue<string>() ?? "und"})")
                .ToList() ?? new List<string>();
            var subs = streams?.Where(s => s?["codec_type"]?.GetValue<string>() == "subtitle")
                .Select((s, idx) => new
                {
                    index = idx,
                    streamIndex = s?["index"]?.GetValue<int>() ?? 0,
                    codec = s?["codec_name"]?.GetValue<string>() ?? "",
                    lang = s?["tags"]?["language"]?.GetValue<string>() ?? "und",
                    title = s?["tags"]?["title"]?.GetValue<string>() ?? ""
                }).ToList();

            bool hasDovi = vid?.ToJsonString().Contains("DOVI", StringComparison.OrdinalIgnoreCase) == true;
            string transfer = vid?["color_transfer"]?.GetValue<string>() ?? "bt709";
            bool isHdr = hasDovi || transfer.Contains("smpte2084", StringComparison.OrdinalIgnoreCase) || transfer.Contains("arib-std-b67", StringComparison.OrdinalIgnoreCase);

            double durationMin = double.TryParse(fmt?["duration"]?.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dSec)
                ? Math.Round(dSec / 60.0, 1) : 0;
            double bitrateMbps = double.TryParse(fmt?["bit_rate"]?.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out double br)
                ? Math.Round(br / 1_000_000.0, 2) : 0;

            return new
            {
                ok = true,
                file = videoFile,
                resolution = $"{vid?["width"]}x{vid?["height"]}",
                videoCodec = vid?["codec_name"]?.GetValue<string>()?.ToUpperInvariant() ?? "",
                pixelFormat = vid?["pix_fmt"]?.GetValue<string>() ?? "",
                dynamicRange = hasDovi ? "Dolby Vision + HDR10" : (isHdr ? "HDR10 (PQ 10-bit)" : "SDR"),
                durationMin,
                bitrateMbps,
                audioTracks = auds,
                embeddedSubtitles = subs
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    private static (string Iso2, string Iso3, string Label) NormalizeSubLang(string? raw)
    {
        string key = (raw ?? "de").Trim().ToLowerInvariant();
        if (SubLangMap.TryGetValue(key, out var val)) return (key, val.Iso3, val.Label);
        foreach (var kv in SubLangMap)
            if (kv.Value.Iso3.Equals(key, StringComparison.OrdinalIgnoreCase))
                return (kv.Key, kv.Value.Iso3, kv.Value.Label);
        return ("de", "ger", "German");
    }

    public async Task<object> AutoPatchFilmSubtitlesAsync(string pathOrFolder, string? preferredLang = null, string? imdbId = null, bool allowBrowserFallback = true)
    {
        string videoFile = ResolveRealVideoFile(pathOrFolder);
        if (!File.Exists(videoFile)) return new { ok = false, message = "Video file not found." };

        var stCfg = LoadCinemaUserState();
        var (lang2, lang3, langLabel) = NormalizeSubLang(string.IsNullOrWhiteSpace(preferredLang) ? stCfg.PreferredSubLang : preferredLang);

        var fi = new FileInfo(videoFile);
        string baseNoExt = Path.Combine(fi.DirectoryName!, Path.GetFileNameWithoutExtension(fi.Name));

        // 0. Probe exact video runtime, FPS, and embedded stream inventory + parse SxxExx / moviehash / release tokens
        var (durationSec, videoFps, _, embeddedSubStreams) = await UniversalSubtitleMatchAndSyncEngine.ProbeVideoTimingFastAsync(_runner, videoFile);

        string cleanImdb = (imdbId ?? "").Trim();
        string normPath = NormalizeCatalogJunctionPath(videoFile);
        string fid = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(normPath.ToLowerInvariant())))[..12].ToLowerInvariant();
        string imdbCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "film-imdb-cache.json");

        if (!Regex.IsMatch(cleanImdb, @"^tt\d{5,}$"))
        {
            try
            {
                if (File.Exists(imdbCachePath))
                {
                    var map = JsonNode.Parse(File.ReadAllText(imdbCachePath))?.AsObject();
                    if (map != null && map.TryGetPropertyValue(fid, out var rec))
                        cleanImdb = rec?["imdbId"]?.GetValue<string>() ?? "";
                }
            }
            catch { }
        }

        var desc = UniversalSubtitleMatchAndSyncEngine.ParseVideoTargetDescriptor(videoFile, cleanImdb, durationSec, videoFps);
        if (string.IsNullOrWhiteSpace(desc.ImdbId))
        {
            string resolvedImdb = await UniversalSubtitleMatchAndSyncEngine.ResolveImdbIdBestEffortAsync(desc);
            if (Regex.IsMatch(resolvedImdb, @"^tt\d{5,}$"))
            {
                cleanImdb = resolvedImdb;
                desc = desc with { ImdbId = resolvedImdb };
                if (!desc.IsEpisode)
                {
                    try
                    {
                        JsonObject root = File.Exists(imdbCachePath)
                            ? (JsonNode.Parse(File.ReadAllText(imdbCachePath)) as JsonObject ?? new JsonObject())
                            : new JsonObject();
                        root[fid] = new JsonObject { ["imdbId"] = resolvedImdb, ["title"] = desc.CleanTitle };
                        Directory.CreateDirectory(Path.GetDirectoryName(imdbCachePath)!);
                        File.WriteAllText(imdbCachePath, root.ToJsonString(), new UTF8Encoding(false));
                    }
                    catch { }
                }
            }
        }
        else
        {
            cleanImdb = desc.ImdbId;
        }

        bool isSilentOrShort = (desc.Year is > 0 and < 1930) || (durationSec is > 0 and < 1500);

        // Lazy reference onset cache across candidates so we only scan audio/embedded packets once per movie/episode!
        List<long>? cachedReferenceOnsetsMs = null;
        string cachedReferenceSource = "";
        async Task<(List<long> Onsets, string Source)> GetReferenceOnsetsForVideoAsync(bool allowFullPacketScan)
        {
            if (cachedReferenceOnsetsMs != null)
                return (cachedReferenceOnsetsMs, cachedReferenceSource);

            // Tier A: Embedded text subtitle stream (< 2s)
            if (embeddedSubStreams > 0)
            {
                var (embRefSrt, embLang, _) = await UniversalSubtitleMatchAndSyncEngine.TryExtractEmbeddedTextSubtitleSrtAsync(
                    _runner, videoFile, lang2, durationSec, videoFps, allowAnyFullReference: true);
                if (!string.IsNullOrWhiteSpace(embRefSrt))
                {
                    var embCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(embRefSrt);
                    if (embCues.Count >= 12)
                    {
                        cachedReferenceOnsetsMs = embCues.Where(c => c.IsSpokenDialogue).Select(c => c.StartMs).ToList();
                        cachedReferenceSource = $"embedded_text_sub ({embLang})";
                        return (cachedReferenceOnsetsMs, cachedReferenceSource);
                    }
                }

                // Tier B: Embedded DVD VobSub / BluRay PGS packet PTS scan when explicitly requested
                if (allowFullPacketScan)
                {
                    var pkts = await UniversalSubtitleMatchAndSyncEngine.ExtractEmbeddedSubtitlePacketTimestampsMsAsync(_runner, videoFile);
                    if (pkts.Count >= 16)
                    {
                        cachedReferenceOnsetsMs = pkts;
                        cachedReferenceSource = $"embedded_packet_pts ({pkts.Count} pkts)";
                        return (cachedReferenceOnsetsMs, cachedReferenceSource);
                    }
                }
            }

            // Tier C: Fast 5-window distributed speech-band VAD (~2s even on 10 GB MKV!)
            cachedReferenceOnsetsMs = await UniversalSubtitleMatchAndSyncEngine.DetectDistributedVideoSpeechOnsetsFastAsync(_runner, videoFile, durationSec);
            cachedReferenceSource = "distributed_5win_vad";
            return (cachedReferenceOnsetsMs, cachedReferenceSource);
        }

        async Task<(bool Accepted, string FinalSrt, SubtitleHealthVerdict Verdict, LinearSyncSolution Sync)> ValidateAndAutoSyncCandidateAsync(
            string rawCandidateText,
            string providerTag,
            bool isExactMovieHash)
        {
            var (cleanSrt, _, _) = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(rawCandidateText, videoFps);
            var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(cleanSrt);
            var verdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(cues, cleanSrt, durationSec, isSilentOrShort);
            if (!verdict.IsValidForSave)
            {
                _runner.Log("Subtitle Gatekeeper", $"Rejected {providerTag} candidate for {fi.Name}: {verdict.IssueCode} — {verdict.Summary}");
                return (false, "", verdict, new LinearSyncSolution(1.0, 0, "rejected", 0, 0, false));
            }

            var sync = new LinearSyncSolution(1.0, 0, isExactMovieHash ? "exact_moviehash" : "not_needed", 0, 1.0, false);
            if (!isExactMovieHash && durationSec >= 180 && cues.Count >= 10)
            {
                var (refOnsets, _) = await GetReferenceOnsetsForVideoAsync(allowFullPacketScan: embeddedSubStreams > 0);
                if (refOnsets.Count >= 8)
                {
                    var measuredFit = CinemaTiming.Measure(cues.Select(x=>x.StartMs), refOnsets);
                    sync = new LinearSyncSolution(measuredFit.Reliable ? measuredFit.Speed : 1,
                        measuredFit.Reliable ? measuredFit.DelayMs : 0, measuredFit.Reason, measuredFit.After,
                        measuredFit.After/(double)Math.Max(1,measuredFit.Samples),measuredFit.Reliable);
                    if (sync.HasChange)
                    {
                        cleanSrt = UniversalSubtitleMatchAndSyncEngine.TransformSrtTimestampsLinear(cleanSrt, sync.Scale, sync.OffsetMs);
                        cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(cleanSrt);
                        var postVerdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(cues, cleanSrt, durationSec, isSilentOrShort);
                        if (!postVerdict.IsValidForSave) return (false, "", postVerdict, sync);
                        verdict = postVerdict;
                    }
                }
            }

            return (true, cleanSrt, verdict, sync);
        }

        async Task SaveBackupAndWriteSrtAsync(string outSrtPath, string cleanSrtContent)
        {
            if (File.Exists(outSrtPath))
            {
                string bakPath = outSrtPath + ".ucc_sub_bak";
                try
                {
                    if (!File.Exists(bakPath))
                        File.Copy(outSrtPath, bakPath, overwrite: false);
                }
                catch { }
            }
            await File.WriteAllTextAsync(outSrtPath, cleanSrtContent, new UTF8Encoding(true));
            InvalidateFilmsCache();
        }

        // 1. Embedded Target-Language MKV/MP4 Text Stream Check FIRST (0 network latency, 100% exact timestamps!)
        if (embeddedSubStreams > 0)
        {
            var (embSrt, _, _) = await UniversalSubtitleMatchAndSyncEngine.TryExtractEmbeddedTextSubtitleSrtAsync(
                _runner, videoFile, lang2, durationSec, videoFps, allowAnyFullReference: false);
            if (!string.IsNullOrWhiteSpace(embSrt))
            {
                string outExt = $"{baseNoExt}.{lang2}.srt";
                await SaveBackupAndWriteSrtAsync(outExt, embSrt);
                var updatedSubLangs = DetectFilmSubtitleLanguages(videoFile);
                _runner.Log("Subtitle Patch", $"Extracted verified embedded {langLabel} subtitle -> {Path.GetFileName(outExt)}");
                return new
                {
                    ok = true,
                    lang = lang2,
                    savedPath = outExt,
                    externalSubLangs = updatedSubLangs,
                    source = "Embedded MKV",
                    synced = true,
                    message = $"Extracted verified embedded {langLabel} subtitle: {Path.GetFileName(outExt)}!"
                };
            }
        }

        var epSubCfg = _userCustom?.GetRawStateSnapshot().Endpoints;
        string subProvider = (epSubCfg?.SubtitleProvider ?? "opensubtitles").Trim().ToLowerInvariant();
        string osApiKey = (epSubCfg?.OpenSubtitlesApiKey ?? "").Trim();
        string subdlApiKey = (epSubCfg?.SubdlApiKey ?? "").Trim();

        // Reusable multi-provider fetcher that returns the first candidate passing all 7 layers (Hash -> Kind/Year/SxxExx -> Runtime/Density -> Linear FPS Sync)
        async Task<(bool Found, string CleanSrt, string SourceProvider, LinearSyncSolution Sync)> FetchVerifiedOnlineSubtitleForLangAsync(
            string tLang2,
            string tLang3)
        {
            // A) OpenSubtitles REST Exact 64-bit moviehash + moviebytesize (byte-exact video release match!)
            if (desc.OpenSubHash != 0UL && desc.FileByteSize >= 131_072L)
            {
                try
                {
                    string hashUrl = $"https://rest.opensubtitles.org/search/moviebytesize-{desc.FileByteSize}/moviehash-{desc.OpenSubHashHex}/sublanguageid-{tLang3}";
                    using var hResp = await OpenSubHttp.GetAsync(hashUrl);
                    if (hResp.IsSuccessStatusCode)
                    {
                        var hArr = JsonNode.Parse(await hResp.Content.ReadAsStringAsync())?.AsArray();
                        if (hArr != null && hArr.Count > 0)
                        {
                            foreach (var item in hArr.Take(3))
                            {
                                string dl = item?["SubDownloadLink"]?.GetValue<string>() ?? "";
                                if (string.IsNullOrWhiteSpace(dl)) continue;
                                byte[] gz = await OpenSubHttp.GetByteArrayAsync(dl);
                                using var ms = new MemoryStream(gz);
                                using var gzs = new GZipStream(ms, CompressionMode.Decompress);
                                using var outMs = new MemoryStream();
                                await gzs.CopyToAsync(outMs);
                                byte[] raw = outMs.ToArray();
                                if (raw.Length < 100) continue;
                                string txt = DecodeSubtitleBytesSmart(raw, tLang2);
                                var chk = await ValidateAndAutoSyncCandidateAsync(txt, "OpenSubtitles Exact MovieHash", isExactMovieHash: true);
                                if (chk.Accepted)
                                    return (true, chk.FinalSrt, "OpenSubtitles MovieHash", chk.Sync);
                            }
                        }
                    }
                }
                catch { }
            }

            // B) SubDL Official REST API (with strict movie/tv type + season_number + episode_number + multi-candidate ZIP validation)
            if (!string.IsNullOrWhiteSpace(subdlApiKey))
            {
                try
                {
                    string sdLang = tLang2.ToUpperInvariant();
                    string typeParam = $"&type={(desc.IsEpisode ? "tv" : "movie")}";
                    string epParam = desc.IsEpisode && desc.Season > 0 && desc.Episode > 0
                        ? $"&season_number={desc.Season}&episode_number={desc.Episode}"
                        : "";
                    string yearParam = desc.Year > 0 ? $"&year={desc.Year}" : "";
                    string sdUrl = Regex.IsMatch(cleanImdb, @"^tt(\d{5,})$")
                        ? $"https://api.subdl.com/api/v1/subtitles?api_key={Uri.EscapeDataString(subdlApiKey)}&imdb_id={Uri.EscapeDataString(cleanImdb)}{typeParam}{epParam}&languages={sdLang}&subs_per_page=10"
                        : $"https://api.subdl.com/api/v1/subtitles?api_key={Uri.EscapeDataString(subdlApiKey)}&film_name={Uri.EscapeDataString(desc.CleanTitle)}{yearParam}{typeParam}{epParam}&languages={sdLang}&subs_per_page=10";

                    string sdJson = await OpenSubHttp.GetStringAsync(sdUrl);
                    var sdRoot = JsonNode.Parse(sdJson);
                    if (sdRoot?["status"]?.GetValue<bool>() == true && sdRoot["subtitles"] is JsonArray sdArr && sdArr.Count > 0)
                    {
                        var rankedSd = sdArr
                            .OfType<JsonObject>()
                            .OrderByDescending(s =>
                            {
                                string rel = (s["release_name"]?.GetValue<string>() ?? "") + " " + (s["name"]?.GetValue<string>() ?? "");
                                int sc = 0;
                                foreach (var tok in desc.ReleaseTokens)
                                    if (rel.Contains(tok, StringComparison.OrdinalIgnoreCase)) sc += 25;
                                if (Regex.IsMatch(rel, @"(?i)\b(forced|foreign)\b")) sc -= 400;
                                return sc;
                            })
                            .Take(4);

                        foreach (var subObj in rankedSd)
                        {
                            string relZip = subObj["url"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(relZip)) continue;
                            string fullZip = relZip.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                                ? relZip
                                : $"https://dl.subdl.com{(relZip.StartsWith('/') ? "" : "/")}{relZip}";
                            byte[] zipBytes = await OpenSubHttp.GetByteArrayAsync(fullZip);
                            string? srtText = UniversalSubtitleMatchAndSyncEngine.ExtractBestSubtitleFromZipBytes(
                                zipBytes, tLang2, DecodeSubtitleBytesSmart,
                                desc.IsEpisode ? desc.Season : null,
                                desc.IsEpisode ? desc.Episode : null,
                                durationSec, videoFps);
                            if (string.IsNullOrWhiteSpace(srtText)) continue;
                            var chk = await ValidateAndAutoSyncCandidateAsync(srtText, "SubDL API", isExactMovieHash: false);
                            if (chk.Accepted)
                                return (true, chk.FinalSrt, "SubDL API", chk.Sync);
                        }
                    }
                }
                catch { }
            }

            // C) OpenSubtitles v1 API (when API key configured)
            if (!string.IsNullOrWhiteSpace(osApiKey))
            {
                try
                {
                    var v1Urls = new List<string>();
                    if (!string.IsNullOrEmpty(desc.OpenSubHashHex))
                        v1Urls.Add($"https://api.opensubtitles.com/api/v1/subtitles?moviehash={desc.OpenSubHashHex}&languages={tLang2}");
                    string epQs = desc.IsEpisode && desc.Season > 0 && desc.Episode > 0
                        ? $"&type=episode&season_number={desc.Season}&episode_number={desc.Episode}"
                        : "&type=movie";
                    if (Regex.IsMatch(cleanImdb, @"^tt(\d{5,})$"))
                        v1Urls.Add($"https://api.opensubtitles.com/api/v1/subtitles?imdb_id={cleanImdb[2..]}&languages={tLang2}{epQs}");
                    else
                        v1Urls.Add($"https://api.opensubtitles.com/api/v1/subtitles?query={Uri.EscapeDataString(desc.CleanTitle)}{(desc.Year > 0 ? $"&year={desc.Year}" : "")}&languages={tLang2}{epQs}");

                    foreach (var v1Query in v1Urls)
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, v1Query);
                        req.Headers.TryAddWithoutValidation("Api-Key", osApiKey);
                        req.Headers.TryAddWithoutValidation("Accept", "application/json");
                        using var resp = await OpenSubHttp.SendAsync(req);
                        if (!resp.IsSuccessStatusCode) continue;
                        var dataArr = JsonNode.Parse(await resp.Content.ReadAsStringAsync())?["data"]?.AsArray();
                        if (dataArr == null || dataArr.Count == 0) continue;

                        foreach (var row in dataArr.OfType<JsonObject>()
                            .Where(r => r["attributes"]?["foreign_parts_only"]?.GetValue<bool>() != true)
                            .Take(3))
                        {
                            int fileId = row["attributes"]?["files"]?.AsArray()?.FirstOrDefault()?["file_id"]?.GetValue<int>() ?? 0;
                            if (fileId <= 0) continue;
                            using var dlReq = new HttpRequestMessage(HttpMethod.Post, "https://api.opensubtitles.com/api/v1/download")
                            {
                                Content = new StringContent(JsonSerializer.Serialize(new { file_id = fileId }), Encoding.UTF8, "application/json")
                            };
                            dlReq.Headers.TryAddWithoutValidation("Api-Key", osApiKey);
                            dlReq.Headers.TryAddWithoutValidation("Accept", "application/json");
                            using var dlResp = await OpenSubHttp.SendAsync(dlReq);
                            if (!dlResp.IsSuccessStatusCode) continue;
                            string? link = JsonNode.Parse(await dlResp.Content.ReadAsStringAsync())?["link"]?.GetValue<string>();
                            if (string.IsNullOrWhiteSpace(link)) continue;
                            string srtText = await OpenSubHttp.GetStringAsync(link);
                            bool exactHash = v1Query.Contains("moviehash=", StringComparison.Ordinal);
                            var chk = await ValidateAndAutoSyncCandidateAsync(srtText, "OpenSubtitles v1 API", exactHash);
                            if (chk.Accepted)
                                return (true, chk.FinalSrt, "OpenSubtitles API", chk.Sync);
                        }
                    }
                }
                catch { }
            }

            // D) Zero-Key OpenSubtitles REST API with strict MovieKind, Year (±1), IMDb ID, SxxExx & Release/FPS Scoring
            try
            {
                var restUrls = new List<(string Url, bool IsTextQuery)>();
                if (Regex.IsMatch(cleanImdb, @"^tt(\d{5,})$"))
                {
                    string num = Regex.Match(cleanImdb, @"^tt0*(\d+)$").Groups[1].Value;
                    string fullNum = cleanImdb[2..];
                    if (desc.IsEpisode && desc.Season > 0 && desc.Episode > 0)
                        restUrls.Add(($"https://rest.opensubtitles.org/search/episode-{desc.Episode}/imdbid-{fullNum}/season-{desc.Season}/sublanguageid-{tLang3}", false));
                    else
                        restUrls.Add(($"https://rest.opensubtitles.org/search/imdbid-{fullNum}/sublanguageid-{tLang3}", false));
                    if (num != fullNum && !desc.IsEpisode)
                        restUrls.Add(($"https://rest.opensubtitles.org/search/imdbid-{num}/sublanguageid-{tLang3}", false));
                }
                if (!string.IsNullOrWhiteSpace(desc.CleanTitle))
                {
                    if (desc.IsEpisode && desc.Season > 0 && desc.Episode > 0)
                        restUrls.Add(($"https://rest.opensubtitles.org/search/episode-{desc.Episode}/query-{Uri.EscapeDataString(desc.CleanTitle)}/season-{desc.Season}/sublanguageid-{tLang3}", true));
                    else
                        restUrls.Add(($"https://rest.opensubtitles.org/search/query-{Uri.EscapeDataString(desc.CleanTitle)}/sublanguageid-{tLang3}", true));
                }

                string expectedNumericImdb = Regex.IsMatch(cleanImdb, @"^tt0*(\d+)$")
                    ? Regex.Match(cleanImdb, @"^tt0*(\d+)$").Groups[1].Value
                    : "";

                foreach (var (url, isTextQuery) in restUrls)
                {
                    try
                    {
                        using var resp = await OpenSubHttp.GetAsync(url);
                        if (!resp.IsSuccessStatusCode) continue;
                        var arr = JsonNode.Parse(await resp.Content.ReadAsStringAsync())?.AsArray();
                        if (arr == null || arr.Count == 0) continue;

                        string[] okFormats = ["srt", "ass", "ssa", "vtt", "sub"];
                        var filtered = new List<(JsonObject Node, int Score)>();
                        foreach (var rawNode in arr.OfType<JsonObject>())
                        {
                            string fmt = (rawNode["SubFormat"]?.GetValue<string>() ?? "").ToLowerInvariant();
                            string dlUrl = rawNode["SubDownloadLink"]?.GetValue<string>() ?? "";
                            if (!okFormats.Contains(fmt) || string.IsNullOrWhiteSpace(dlUrl)) continue;

                            string kind = (rawNode["MovieKind"]?.GetValue<string>() ?? "").ToLowerInvariant();
                            int itemYear = int.TryParse(rawNode["MovieYear"]?.ToString(), out int my) ? my : 0;
                            int itemSeason = int.TryParse(rawNode["SeriesSeason"]?.ToString(), out int ss) ? ss : 0;
                            int itemEp = int.TryParse(rawNode["SeriesEpisode"]?.ToString(), out int se) ? se : 0;
                            string itemImdb = (rawNode["IDMovieImdb"]?.ToString() ?? "").TrimStart('0');

                            // HARD KIND & METADATA GATES (prevents TV episodes like Rome S01E01 "Titus" from EVER matching a feature film!)
                            if (!desc.IsEpisode && kind is "episode" or "tv" or "tv series")
                                continue;
                            if (desc.IsEpisode && kind == "movie")
                                continue;
                            if (desc.IsEpisode && desc.Season > 0 && desc.Episode > 0 && (itemSeason > 0 || itemEp > 0))
                            {
                                if (itemSeason != desc.Season || itemEp != desc.Episode)
                                    continue;
                            }
                            if (isTextQuery && !string.IsNullOrEmpty(expectedNumericImdb) && !string.IsNullOrEmpty(itemImdb) && !desc.IsEpisode)
                            {
                                if (!string.Equals(itemImdb, expectedNumericImdb, StringComparison.Ordinal))
                                    continue;
                            }
                            if (!desc.IsEpisode && desc.Year > 0 && itemYear > 0 && Math.Abs(itemYear - desc.Year) > 1)
                                continue;

                            string subFile = rawNode["SubFileName"]?.GetValue<string>() ?? "";
                            string relName = rawNode["MovieReleaseName"]?.GetValue<string>() ?? "";
                            string combinedName = $"{subFile} {relName}";
                            bool subBad = (rawNode["SubBad"]?.ToString() ?? "0") != "0";
                            bool foreignOnly = (rawNode["SubForeignPartsOnly"]?.ToString() ?? "0") == "1"
                                            || Regex.IsMatch(combinedName, @"(?i)\b(forced|foreign)\b");
                            if (subBad || foreignOnly) continue;

                            int score = fmt == "srt" ? 120 : 70;
                            if (!string.IsNullOrEmpty(expectedNumericImdb) && itemImdb == expectedNumericImdb) score += 250;
                            if (desc.Year > 0 && itemYear == desc.Year) score += 80;
                            foreach (var tok in desc.ReleaseTokens)
                                if (combinedName.Contains(tok, StringComparison.OrdinalIgnoreCase)) score += 35;

                            if (double.TryParse(rawNode["MovieFPS"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double subFps) && subFps > 10)
                            {
                                if (Math.Abs(subFps - videoFps) < 0.08) score += 65;
                                else if (Math.Abs(subFps - videoFps) > 0.8) score -= 45;
                            }

                            int dlCnt = int.TryParse(rawNode["SubDownloadsCnt"]?.ToString(), out int dc) ? dc : 0;
                            score += Math.Min(90, (int)(Math.Log10(Math.Max(1, dlCnt)) * 22));
                            if ((rawNode["SubHearingImpaired"]?.ToString() ?? "0") == "1") score -= 15;

                            filtered.Add((rawNode, score));
                        }

                        foreach (var cand in filtered.OrderByDescending(x => x.Score).Take(5))
                        {
                            try
                            {
                                string dlUrl = cand.Node["SubDownloadLink"]!.GetValue<string>();
                                byte[] gzBytes = await OpenSubHttp.GetByteArrayAsync(dlUrl);
                                using var ms = new MemoryStream(gzBytes);
                                using var gz = new GZipStream(ms, CompressionMode.Decompress);
                                using var outMs = new MemoryStream();
                                await gz.CopyToAsync(outMs);
                                byte[] rawSub = outMs.ToArray();
                                if (rawSub.Length < 100) continue;
                                // Skip binary VobSub .sub
                                if (rawSub.Length >= 4 && rawSub[0] == 0x00 && rawSub[1] == 0x00 && rawSub[2] == 0x01 && rawSub[3] == 0xBA)
                                    continue;

                                string srtText = DecodeSubtitleBytesSmart(rawSub, tLang2);
                                var chk = await ValidateAndAutoSyncCandidateAsync(srtText, "OpenSubtitles", isExactMovieHash: false);
                                if (chk.Accepted)
                                    return (true, chk.FinalSrt, "OpenSubtitles", chk.Sync);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            // E) Zero-Key Podnapisi XML + Direct ZIP Fallback (tries both podnapisi.net and www.podnapisi.net for DNS resilience)
            if (!string.IsNullOrWhiteSpace(desc.CleanTitle))
            {
                string podYear = !desc.IsEpisode && desc.Year > 0 ? $"&sY={desc.Year}" : "";
                string podEp = desc.IsEpisode && desc.Season > 0 && desc.Episode > 0 ? $"&sTS={desc.Season}&sTE={desc.Episode}" : "";
                foreach (var podHost in new[] { "https://podnapisi.net", "https://www.podnapisi.net" })
                {
                    try
                    {
                        string podSearchUrl = $"{podHost}/subtitles/search/old?sXML=1&sL={Uri.EscapeDataString(tLang2)}&sK={Uri.EscapeDataString(desc.CleanTitle)}{podYear}{podEp}";
                        using var podReq = new HttpRequestMessage(HttpMethod.Get, podSearchUrl);
                        podReq.Headers.Accept.TryParseAdd("application/xml, text/xml");
                        using var podResp = await SharedMetaHttp.SendAsync(podReq);
                        if (!podResp.IsSuccessStatusCode) continue;

                        string xml = await podResp.Content.ReadAsStringAsync();
                        var subBlocks = Regex.Matches(xml, @"<subtitle>([\s\S]*?)</subtitle>");
                        int tried = 0;
                        foreach (Match blk in subBlocks)
                        {
                            if (tried >= 3) break;
                            string inner = blk.Groups[1].Value;
                            var pidMatch = Regex.Match(inner, @"<pid>([A-Za-z0-9_-]{3,12})</pid>");
                            if (!pidMatch.Success) continue;
                            if (!desc.IsEpisode && desc.Year > 0)
                            {
                                var yrM = Regex.Match(inner, @"<year>(\d{4})</year>");
                                if (yrM.Success && int.TryParse(yrM.Groups[1].Value, out int py) && Math.Abs(py - desc.Year) > 1)
                                    continue;
                            }

                            tried++;
                            string pid = pidMatch.Groups[1].Value;
                            byte[] zipBytes = await SharedMetaHttp.GetByteArrayAsync($"{podHost}/subtitles/{pid}/download");
                            string? srtText = UniversalSubtitleMatchAndSyncEngine.ExtractBestSubtitleFromZipBytes(
                                zipBytes, tLang2, DecodeSubtitleBytesSmart,
                                desc.IsEpisode ? desc.Season : null,
                                desc.IsEpisode ? desc.Episode : null,
                                durationSec, videoFps);
                            if (string.IsNullOrWhiteSpace(srtText)) continue;
                            var chk = await ValidateAndAutoSyncCandidateAsync(srtText, "Podnapisi", isExactMovieHash: false);
                            if (chk.Accepted)
                                return (true, chk.FinalSrt, "Podnapisi", chk.Sync);
                        }
                        break; // Host responded cleanly; no need to retry www mirror
                    }
                    catch { }
                }
            }

            return (false, "", "", new LinearSyncSolution(1.0, 0, "none", 0, 0, false));
        }

        // 2. Fetch & Verify Direct Target-Language Subtitle Online (Layers 1-4)
        var directHit = await FetchVerifiedOnlineSubtitleForLangAsync(lang2, lang3);
        if (directHit.Found)
        {
            string outSrt = $"{baseNoExt}.{lang2}.srt";
            await SaveBackupAndWriteSrtAsync(outSrt, directHit.CleanSrt);
            var updatedSubLangs = DetectFilmSubtitleLanguages(videoFile);
            string syncBadge = directHit.Sync.HasChange
                ? $" (Auto-synced: {directHit.Sync.ScaleReason}, {directHit.Sync.OffsetMs:+#;-#;0} ms)"
                : "";
            _runner.Log("Subtitle Patch", $"Saved verified {langLabel} .srt via {directHit.SourceProvider}{syncBadge} -> {Path.GetFileName(outSrt)}");
            return new
            {
                ok = true,
                lang = lang2,
                savedPath = outSrt,
                externalSubLangs = updatedSubLangs,
                source = directHit.SourceProvider,
                synced = true,
                appliedFpsScale = Math.Round(directHit.Sync.Scale, 6),
                appliedOffsetMs = directHit.Sync.OffsetMs,
                message = $"Downloaded & verified {langLabel} subtitle via {directHit.SourceProvider}{syncBadge}: {Path.GetFileName(outSrt)}!"
            };
        }

        // 3. Layer 5 Guaranteed Exact-Timed Cross-Language AI Fallback!
        //    When 0 valid target-language subtitles exist online (e.g. Titus 1999 tt0120866 has 0 German uploads on OpenSubtitles),
        //    acquire a runtime-verified & VobSub/VAD-synced English/original reference .SRT and translate every cue into lang2
        //    while preserving 100.0% of the exact reference millisecond timestamps!
        if (!lang2.Equals("en", StringComparison.OrdinalIgnoreCase) && !PcProfileManager.PortableIsolatedMode)
        {
            string verifiedRefSrt = "";
            string refLang2 = "en";
            string refOrigin = "";

            // 3a) Check if the video embeds a full English/reference text subtitle
            if (embeddedSubStreams > 0)
            {
                var (embRef, embLang, _) = await UniversalSubtitleMatchAndSyncEngine.TryExtractEmbeddedTextSubtitleSrtAsync(
                    _runner, videoFile, "en", durationSec, videoFps, allowAnyFullReference: true);
                if (!string.IsNullOrWhiteSpace(embRef))
                {
                    verifiedRefSrt = embRef;
                    refLang2 = string.IsNullOrWhiteSpace(embLang) ? "auto" : NormalizeSubLang(embLang).Iso2;
                    refOrigin = "Embedded Reference";
                }
            }

            // 3b) Otherwise fetch & runtime-verify an official English (en/eng) .SRT for this exact movie/episode
            if (string.IsNullOrWhiteSpace(verifiedRefSrt))
            {
                var enHit = await FetchVerifiedOnlineSubtitleForLangAsync("en", "eng");
                if (enHit.Found && !string.IsNullOrWhiteSpace(enHit.CleanSrt))
                {
                    verifiedRefSrt = enHit.CleanSrt;
                    refLang2 = "en";
                    refOrigin = $"{enHit.SourceProvider} EN Reference";

                    // If the MKV has embedded VobSub/PGS subtitle packets (like Titus 1999 Stream #6 dvd_subtitle!),
                    // lock the English reference .SRT directly to those exact packet PTS timestamps before translating!
                    if (embeddedSubStreams > 0)
                    {
                        var pkts = await UniversalSubtitleMatchAndSyncEngine.ExtractEmbeddedSubtitlePacketTimestampsMsAsync(_runner, videoFile);
                        var refCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(verifiedRefSrt);
                        if (pkts.Count >= 20 && refCues.Count >= 20)
                        {
                            var pktSync = UniversalSubtitleMatchAndSyncEngine.SolveLinearSubtitleSync(pkts, refCues);
                            if (pktSync.HasChange)
                            {
                                verifiedRefSrt = UniversalSubtitleMatchAndSyncEngine.TransformSrtTimestampsLinear(verifiedRefSrt, pktSync.Scale, pktSync.OffsetMs);
                                refOrigin += $" + Packet-Locked ({pktSync.OffsetMs:+#;-#;0} ms)";
                            }
                        }
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(verifiedRefSrt))
            {
                var (translatedSrt, transProv, changedCues) = await UniversalSubtitleMatchAndSyncEngine.TranslateVerifiedSrtCuesPreservingExactTimestampsAsync(
                    verifiedRefSrt,
                    refLang2,
                    lang2,
                    langLabel,
                    TryTranslateCueSliceViaCloudTurboAsync);

                if (!string.IsNullOrWhiteSpace(translatedSrt) && changedCues > 5)
                {
                    var transCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(translatedSrt);
                    var transVerdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(transCues, translatedSrt, durationSec, isSilentOrShort);
                    if (transVerdict.IsValidForSave)
                    {
                        string outSrt = $"{baseNoExt}.{lang2}.srt";
                        await SaveBackupAndWriteSrtAsync(outSrt, translatedSrt);
                        var updatedSubLangs = DetectFilmSubtitleLanguages(videoFile);
                        _runner.Log("Subtitle Patch (Layer 5)", $"Built 100%-timed {langLabel} .srt ({transCues.Count} cues) from {refOrigin} via {transProv} -> {Path.GetFileName(outSrt)}");
                        return new
                        {
                            ok = true,
                            lang = lang2,
                            savedPath = outSrt,
                            externalSubLangs = updatedSubLangs,
                            source = $"{refOrigin} -> {transProv}",
                            synced = true,
                            cueCount = transCues.Count,
                            message = $"Built exact-timed {langLabel} subtitle ({transCues.Count} cues synced to full {durationSec / 60.0:0.0}m video via {refOrigin} + {transProv}): {Path.GetFileName(outSrt)}!"
                        };
                    }
                }
            }
        }

        // 4. Optional pre-filled browser fallback in exact selected language & configured subtitle provider
        string cleanSearch = desc.Year > 0 ? $"{desc.CleanTitle} {desc.Year}" : desc.CleanTitle;
        string searchUrl = subProvider == "subdl"
            ? $"https://subdl.com/search/{Uri.EscapeDataString(cleanSearch.Trim())}"
            : (Regex.IsMatch(cleanImdb, @"^tt(\d+)$")
                ? $"https://www.opensubtitles.org/en/search/sublanguageid-{lang3}/imdbid-{cleanImdb[2..]}"
                : $"https://www.opensubtitles.org/en/search2/sublanguageid-{lang3}/moviename-{Uri.EscapeDataString(cleanSearch.Trim())}");

        if (allowBrowserFallback)
            _runner.LaunchDetached(searchUrl);

        return new
        {
            ok = false,
            lang = lang2,
            openedSearch = allowBrowserFallback,
            searchUrl,
            message = allowBrowserFallback
                ? $"No verified {langLabel} .srt match found; opened OpenSubtitles ({langLabel}) search for '{cleanSearch.Trim()}'."
                : $"No verified {langLabel} .srt found for '{cleanSearch.Trim()}'."
        };
    }

    private async Task<IReadOnlyList<string>?> TryTranslateCueSliceViaCloudTurboAsync(
        IReadOnlyList<string> cueTexts,
        string targetLang2,
        string targetLangLabel,
        CancellationToken ct)
    {
        if (cueTexts.Count == 0 || _cloudParty == null) return null;
        var (primaryRelay, secondaryRelay, roomId, roomTok) = _cloudParty.GetRelayCredentials();
        if (string.IsNullOrWhiteSpace(roomTok) || string.IsNullOrWhiteSpace(primaryRelay))
            return null;

        string roomSeg = string.IsNullOrWhiteSpace(roomId) ? "ucc_turbo_default" : roomId.Trim();
        var numberedInput = new JsonArray();
        foreach (var t in cueTexts)
            numberedInput.Add(t);

        string prompt = $"Translate this JSON array of {cueTexts.Count} movie subtitle dialogue cues into natural, idiomatic {targetLangLabel} ({targetLang2}). Keep the EXACT array length ({cueTexts.Count} strings in the exact same order), preserve line breaks (\\n) and speaker dashes (- ), and output ONLY a valid JSON array of {cueTexts.Count} translated strings with zero markdown fences:\n{numberedInput.ToJsonString()}";
        string reqJson = JsonSerializer.Serialize(new
        {
            max_tokens = 3600,
            temperature = 0.15,
            messages = new object[]
            {
                new { role = "system", content = "You are a professional cinema subtitle translator. Return strictly a JSON string array with the exact same element count as the input." },
                new { role = "user", content = prompt }
            }
        });

        foreach (var relayBase in new[] { primaryRelay, secondaryRelay }.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(22));
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{relayBase!.TrimEnd('/')}/api/room/{Uri.EscapeDataString(roomSeg)}/turbo/chat")
                {
                    Content = new StringContent(reqJson, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("X-Room-Token", roomTok);
                req.Headers.TryAddWithoutValidation("X-UCC-Client", AppVersionInfo.UserAgent);

                using var resp = await SharedMetaHttp.SendAsync(req, cts.Token);
                if (!resp.IsSuccessStatusCode) continue;
                var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                string content = (node?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "").Trim();
                content = Regex.Replace(content, @"^```(?:json)?\s*|\s*```$", "", RegexOptions.IgnoreCase).Trim();
                int bStart = content.IndexOf('[');
                int bEnd = content.LastIndexOf(']');
                if (bStart >= 0 && bEnd > bStart)
                    content = content[bStart..(bEnd + 1)];

                var parsedArr = JsonNode.Parse(content)?.AsArray();
                if (parsedArr != null && parsedArr.Count == cueTexts.Count)
                {
                    return parsedArr.Select(x => x?.GetValue<string>() ?? "").ToList();
                }
            }
            catch { }
        }
        return null;
    }

    public async Task<object> BatchPatchMissingSubtitlesAsync(List<(string FilePath, string? ImdbId)> items, string? preferredLang = null, int maxCount = 15)
    {
        var (lang2, _, langLabel) = NormalizeSubLang(preferredLang);
        int okCount = 0, missCount = 0;
        var results = new List<object>();

        foreach (var (fp, imdb) in items.Take(Math.Clamp(maxCount, 1, 30)))
        {
            dynamic res = await AutoPatchFilmSubtitlesAsync(fp, lang2, imdb, allowBrowserFallback: false);
            bool ok = res.ok;
            if (ok) okCount++; else missCount++;
            results.Add(new { file = Path.GetFileName(fp), ok, message = (string)res.message });
            await Task.Delay(250);
        }
        return new
        {
            ok = true,
            downloaded = okCount,
            missed = missCount,
            lang = lang2,
            results,
            message = $"Batch {langLabel} Subtitles complete: {okCount} downloaded/extracted, {missCount} not found."
        };
    }

    // --- 1-CLICK LOCAL SUBTITLE (.SRT/.ASS/.VTT/.ZIP) IMPORT & EXTERNAL DUBBING (DUBLAJ) STUDIO ---
    private static string DecodeSubtitleBytesSmart(byte[] rawBytes, string lang2)
    {
        if (rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF)
            return Encoding.UTF8.GetString(rawBytes, 3, rawBytes.Length - 3);
        if (rawBytes.Length >= 2 && rawBytes[0] == 0xFF && rawBytes[1] == 0xFE)
            return Encoding.Unicode.GetString(rawBytes, 2, rawBytes.Length - 2);
        if (rawBytes.Length >= 2 && rawBytes[0] == 0xFE && rawBytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(rawBytes, 2, rawBytes.Length - 2);

        try
        {
            var strictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(rawBytes);
        }
        catch
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            int cp = lang2.ToLowerInvariant() switch
            {
                "tr" => 1254, // Turkish Windows-1254 (ğüşiöçĞÜŞİÖÇ)
                "ru" => 1251,
                "ar" => 1256,
                "pl" => 1250,
                _ => 1252     // Western European (German äöüß, French, Spanish)
            };
            return Encoding.GetEncoding(cp).GetString(rawBytes);
        }
    }

    public async Task<object> ImportFilmSubtitleAsync(string pathOrFolder, string? lang, string? sourceFileName, byte[]? rawBytes, string? sourcePath = null)
    {
        string videoFile = ResolveRealVideoFile(pathOrFolder);
        if (!File.Exists(videoFile))
            return new { ok = false, message = "Movie video file not found on disk." };

        var (lang2, _, langLabel) = NormalizeSubLang(string.IsNullOrWhiteSpace(lang) ? LoadCinemaUserState().PreferredSubLang : lang);
        byte[]? data = rawBytes;
        string origName = sourceFileName ?? "";

        if ((data == null || data.Length == 0) && !string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
        {
            data = await File.ReadAllBytesAsync(sourcePath);
            if (string.IsNullOrWhiteSpace(origName)) origName = Path.GetFileName(sourcePath);
        }

        if (data == null || data.Length < 10)
            return new { ok = false, message = "Subtitle file is empty or missing." };

        var (durSec, videoFps, _, _) = await UniversalSubtitleMatchAndSyncEngine.ProbeVideoTimingFastAsync(_runner, videoFile);
        var desc = UniversalSubtitleMatchAndSyncEngine.ParseVideoTargetDescriptor(videoFile, null, durSec, videoFps);

        string targetSubExt = Path.GetExtension(origName).ToLowerInvariant();
        string cleanSrt;

        // Auto-extract best matching episode (SxxExx) or merged CD1+CD2 .SRT/.ASS/.VTT from .ZIP packages!
        if (targetSubExt == ".zip" || (data.Length >= 4 && data[0] == 0x50 && data[1] == 0x4B && data[2] == 0x03 && data[3] == 0x04))
        {
            try
            {
                string? extracted = UniversalSubtitleMatchAndSyncEngine.ExtractBestSubtitleFromZipBytes(
                    data, lang2, DecodeSubtitleBytesSmart,
                    desc.IsEpisode ? desc.Season : null,
                    desc.IsEpisode ? desc.Episode : null,
                    durSec, videoFps);
                if (string.IsNullOrWhiteSpace(extracted))
                    return new { ok = false, message = "No matching .SRT, .ASS, .VTT, or MicroDVD subtitle file found inside the .ZIP archive." };
                cleanSrt = extracted;
            }
            catch (Exception ex)
            {
                return new { ok = false, message = $"Could not extract subtitle .ZIP: {ex.Message}" };
            }
        }
        else
        {
            string decodedText = DecodeSubtitleBytesSmart(data, lang2);
            if (string.IsNullOrWhiteSpace(decodedText) || decodedText.Trim().Length < 10)
                return new { ok = false, message = "Subtitle text content appears empty." };
            cleanSrt = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(decodedText, videoFps).CleanSrt;
        }

        var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(cleanSrt);
        var verdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(
            cues, cleanSrt, durSec, (desc.Year is > 0 and < 1930) || (durSec is > 0 and < 1500));

        var fi = new FileInfo(videoFile);
        string outPath = Path.Combine(fi.DirectoryName!, $"{Path.GetFileNameWithoutExtension(fi.Name)}.{lang2}.srt");
        if (File.Exists(outPath))
        {
            try
            {
                string bak = outPath + ".ucc_sub_bak";
                if (!File.Exists(bak)) File.Copy(outPath, bak, overwrite: false);
            }
            catch { }
        }
        await File.WriteAllTextAsync(outPath, cleanSrt, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        InvalidateFilmsCache();
        var subLangs = DetectFilmSubtitleLanguages(videoFile);
        _runner.Log("Subtitle Import", $"Attached {langLabel} subtitle -> {Path.GetFileName(outPath)} (from {origName}, {cues.Count} cues, {verdict.IssueCode})");
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Subtitle Attached ({lang2.ToUpperInvariant()})",
            summary: $"Saved {Path.GetFileName(outPath)} ({cues.Count} cues • {verdict.Summary})",
            severity: verdict.IsValidForSave ? "success" : "warn",
            afterValue: $"SUB: {string.Join(" • ", subLangs)}",
            refreshTargets: new[] { "films" },
            source: "Cinema Subtitles");

        return new
        {
            ok = true,
            lang = lang2,
            savedPath = outPath,
            externalSubLangs = subLangs,
            cueCount = cues.Count,
            healthVerdict = verdict.IssueCode,
            isRuntimeHealthy = verdict.IsValidForSave,
            coverageRatio = Math.Round(verdict.CoverageRatio, 3),
            warning = verdict.IsValidForSave ? "" : verdict.Summary,
            message = verdict.IsValidForSave
                ? $"Attached verified {langLabel} subtitle ({Path.GetFileName(outPath)} • {cues.Count} cues) — ready for playback!"
                : $"Attached {Path.GetFileName(outPath)}, but warning: {verdict.Summary}"
        };
    }

    // =========================================================================
    // LAYER 6: LIBRARY-WIDE SUBTITLE HEALTH AUDITOR & 1-CLICK BATCH AUTO-HEALER
    // =========================================================================

    private sealed class CachedVideoTimingEntry
    {
        public double DurationSec { get; set; }
        public double Fps { get; set; } = 23.976;
        public long FileBytes { get; set; }
        public long LastWriteUtcTicks { get; set; }
    }

    private List<(string Domain, string VideoPath, string SrtPath, string LangCode)> DiscoverAllLocalVideoSubtitlePairs(string domain)
    {
        var pairs = new List<(string Domain, string VideoPath, string SrtPath, string LangCode)>();
        var seenSrts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prof = PcProfileManager.Current;
        string dom = (domain ?? "all").Trim().ToLowerInvariant();

        var roots = new List<(string Root, string Dom)>();
        void TryAddRoot(string? candidate, string tag)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            string exp = NormalizeCatalogJunctionPath(UniversalPlatformResolver.ExpandPortableTokens(candidate));
            if (string.IsNullOrWhiteSpace(exp) || !Directory.Exists(exp) || UniversalPlatformResolver.ShouldSkipSleepingStorage(exp))
                return;
            string clean = exp.TrimEnd('\\');
            // Skip if already covered by a parent root of the same domain
            if (roots.Any(x => x.Dom == tag && (clean.Equals(x.Root, StringComparison.OrdinalIgnoreCase)
                || clean.StartsWith(x.Root + "\\", StringComparison.OrdinalIgnoreCase))))
            {
                return;
            }
            roots.Add((clean, tag));
        }

        if (dom is "all" or "films" or "cinema")
        {
            foreach (var r in prof.FilmRoots.Concat(prof.ExtraFilmVaults))
                TryAddRoot(r, "films");
            foreach (var f in GetFilms(false, false, includeRescueVaults: true))
            {
                if (!f.DriveBadge.Contains("Archive HDD", StringComparison.OrdinalIgnoreCase))
                    TryAddRoot(!string.IsNullOrWhiteSpace(f.FolderPath) ? f.FolderPath : Path.GetDirectoryName(f.FilePath), "films");
            }
        }
        if (dom is "all" or "tv" or "series" or "tvseries")
        {
            foreach (var r in prof.SeriesRoots)
                TryAddRoot(r, "tv");
            try
            {
                string tvTracker = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tv-series-tracker.json");
                if (File.Exists(tvTracker))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(tvTracker));
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in doc.RootElement.EnumerateArray())
                        {
                            string lf = el.TryGetProperty("LocalFolder", out var l1) ? (l1.GetString() ?? "")
                                      : (el.TryGetProperty("localFolder", out var l2) ? (l2.GetString() ?? "") : "");
                            TryAddRoot(lf, "tv");
                        }
                    }
                }
            }
            catch { }
        }

        var enumOpts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 5 };
        foreach (var (root, dTag) in roots)
        {
            try
            {
                foreach (var rawSubFile in Directory.EnumerateFiles(root, "*.*", enumOpts))
                {
                    string subFile = NormalizeCatalogJunctionPath(rawSubFile);
                    string ext = Path.GetExtension(subFile);
                    if (!ext.Equals(".srt", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".ass", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".vtt", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (subFile.EndsWith(".ucc_sub_bak", StringComparison.OrdinalIgnoreCase)
                        || subFile.EndsWith(".ucc_align_bak", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!seenSrts.Add(subFile)) continue;

                    string? dir = Path.GetDirectoryName(subFile);
                    if (string.IsNullOrEmpty(dir) || BonusSubfolderRx.IsMatch(subFile)) continue;

                    // Locate matching video in same folder or parent folder (if inside Subs/ subfolder)
                    string searchDir = Path.GetFileName(dir).Equals("Subs", StringComparison.OrdinalIgnoreCase)
                                    || Path.GetFileName(dir).Equals("Subtitles", StringComparison.OrdinalIgnoreCase)
                        ? (Path.GetDirectoryName(dir) ?? dir)
                        : dir;
                    if (!Directory.Exists(searchDir)) continue;

                    var dirVideos = Directory.EnumerateFiles(searchDir, "*.*", SearchOption.TopDirectoryOnly)
                        .Where(v => VideoExts.Contains(Path.GetExtension(v)) && !BonusLeafRx.IsMatch(Path.GetFileNameWithoutExtension(v)))
                        .ToList();
                    if (dirVideos.Count == 0) continue;

                    string? matchedVid = dirVideos.FirstOrDefault(v => DoesSidecarStemMatchVideo(subFile, Path.GetFileNameWithoutExtension(v)));
                    if (matchedVid == null && dirVideos.Count == 1)
                        matchedVid = dirVideos[0];
                    if (matchedVid == null) continue;

                    string vidStem = Path.GetFileNameWithoutExtension(matchedVid);
                    string subStem = Path.GetFileNameWithoutExtension(subFile);
                    string suffix = subStem.StartsWith(vidStem, StringComparison.OrdinalIgnoreCase) && subStem.Length > vidStem.Length
                        ? subStem[vidStem.Length..]
                        : subStem;
                    string langBadge = ExtractLangBadgeFromTokens(suffix, LoadCinemaUserState().PreferredSubLang);
                    string lang2 = NormalizeSubLang(langBadge.Equals("SRT", StringComparison.OrdinalIgnoreCase) ? LoadCinemaUserState().PreferredSubLang : langBadge).Iso2;

                    pairs.Add((dTag, matchedVid, subFile, lang2));
                }
            }
            catch { }
        }

        return pairs;
    }

    public async Task<object> AuditLibrarySubtitlesAsync(string domain = "all", bool forceReprobe = false)
    {
        var sw = Stopwatch.StartNew();
        var pairs = DiscoverAllLocalVideoSubtitlePairs(domain);
        string durCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "subtitle-duration-cache.json");
        var durCache = forceReprobe
            ? new Dictionary<string, CachedVideoTimingEntry>(StringComparer.OrdinalIgnoreCase)
            : AtomicJsonStore.ReadJsonOrDefault(durCachePath, null, () => new Dictionary<string, CachedVideoTimingEntry>(StringComparer.OrdinalIgnoreCase));

        bool cacheDirty = false;
        var uniqueVideos = pairs.Select(p => p.VideoPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        using (var gate = new SemaphoreSlim(6, 6))
        {
            var probeTasks = uniqueVideos.Select(async vp =>
            {
                FileInfo vfi;
                try { vfi = new FileInfo(vp); if (!vfi.Exists) return; } catch { return; }

                lock (durCache)
                {
                    if (durCache.TryGetValue(vp, out var existing)
                        && existing.DurationSec > 5
                        && existing.FileBytes == vfi.Length
                        && existing.LastWriteUtcTicks == vfi.LastWriteTimeUtc.Ticks)
                    {
                        return;
                    }
                }

                await gate.WaitAsync();
                try
                {
                    var (dur, fps, _, _) = await UniversalSubtitleMatchAndSyncEngine.ProbeVideoTimingFastAsync(_runner, vp);
                    if (dur > 5)
                    {
                        lock (durCache)
                        {
                            durCache[vp] = new CachedVideoTimingEntry
                            {
                                DurationSec = dur,
                                Fps = fps,
                                FileBytes = vfi.Length,
                                LastWriteUtcTicks = vfi.LastWriteTimeUtc.Ticks
                            };
                            cacheDirty = true;
                        }
                    }
                }
                finally
                {
                    gate.Release();
                }
            });
            await Task.WhenAll(probeTasks);
        }

        if (cacheDirty)
            AtomicJsonStore.WriteJson(durCachePath, durCache);

        var findings = new List<object>();
        int healthyCount = 0;
        int adSpamOnlyCount = 0;
        int driftCount = 0;
        int brokenOrWrongCount = 0;

        foreach (var (dom, vidPath, srtPath, lang2) in pairs)
        {
            double durSec = durCache.TryGetValue(vidPath, out var ce) ? ce.DurationSec : 0;
            double fps = ce?.Fps ?? 23.976;
            string rawText;
            try { rawText = DecodeSubtitleBytesSmart(await File.ReadAllBytesAsync(srtPath), lang2); }
            catch { continue; }

            var directCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(rawText);
            var (_, _, detectedFmt) = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(rawText, fps);
            var desc = UniversalSubtitleMatchAndSyncEngine.ParseVideoTargetDescriptor(vidPath, null, durSec, fps);
            bool isSilentOrShort = (desc.Year is > 0 and < 1930) || (durSec is > 0 and < 1500);

            SubtitleHealthVerdict verdict;
            string effectiveIssue;
            if (directCues.Count == 0 && detectedFmt is "microdvd" or "ass" or "vtt")
            {
                var (normSrt, hadSpam, _) = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(rawText, fps);
                var normCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(normSrt);
                var normVerdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(normCues, normSrt, durSec, isSilentOrShort);
                effectiveIssue = normVerdict.IsValidForSave ? "unconverted_format" : normVerdict.IssueCode;
                verdict = normVerdict with
                {
                    IssueCode = effectiveIssue,
                    Summary = normVerdict.IsValidForSave
                        ? $"Saved as {detectedFmt.ToUpperInvariant()} inside {Path.GetExtension(srtPath)} — 1-click convert to clean UTF-8 .SRT ({normCues.Count} cues)."
                        : normVerdict.Summary
                };
            }
            else
            {
                verdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(directCues, rawText, durSec, isSilentOrShort);
                effectiveIssue = verdict.IssueCode;
            }

            if (effectiveIssue == "healthy")
            {
                healthyCount++;
                continue;
            }

            if (effectiveIssue == "ad_spam") adSpamOnlyCount++;
            else if (effectiveIssue is "fps_speed_drift" or "unconverted_format") driftCount++;
            else brokenOrWrongCount++;

            string epBadge = desc.IsEpisode && desc.Season > 0 && desc.Episode > 0 ? $"S{desc.Season:D2}E{desc.Episode:D2}" : "";
            findings.Add(new
            {
                domain = dom,
                title = desc.CleanTitle,
                year = desc.Year,
                isEpisode = desc.IsEpisode,
                episodeCode = epBadge,
                lang = lang2.ToUpperInvariant(),
                videoPath = vidPath,
                srtPath,
                srtFileName = Path.GetFileName(srtPath),
                issueCode = effectiveIssue,
                severity = effectiveIssue is "wrong_work_or_cut" or "forced_only" or "corrupted_timestamps" or "empty_or_corrupt" ? "critical" : "warn",
                cueCount = verdict.CueCount,
                subSpanMin = Math.Round(verdict.LastCueSec / 60.0, 1),
                videoDurationMin = Math.Round(durSec / 60.0, 1),
                coveragePct = durSec > 0 ? (int)Math.Round(verdict.CoverageRatio * 100.0) : 100,
                hasBackup = File.Exists(srtPath + ".ucc_sub_bak"),
                summary = verdict.Summary
            });
        }

        sw.Stop();
        return new
        {
            ok = true,
            domain,
            scannedMs = sw.ElapsedMilliseconds,
            totalScanned = pairs.Count,
            healthyCount,
            issueCount = findings.Count,
            brokenOrWrongCount,
            driftOrFormatCount = driftCount,
            adSpamCount = adSpamOnlyCount,
            findings
        };
    }

    public async Task<object> HealLibrarySubtitlesAsync(
        string? srtPath = null,
        string? videoPath = null,
        string? lang = null,
        bool healAll = false,
        string domain = "all",
        int maxHeal = 150)
    {
        var targets = new List<(string Domain, string VideoPath, string SrtPath, string Lang2)>();

        if (!healAll && (!string.IsNullOrWhiteSpace(srtPath) || !string.IsNullOrWhiteSpace(videoPath)))
        {
            string vFile = !string.IsNullOrWhiteSpace(videoPath) ? ResolveRealVideoFile(videoPath) : "";
            string sFile = (srtPath ?? "").Trim();
            if (string.IsNullOrEmpty(vFile) && File.Exists(sFile))
            {
                string? dir = Path.GetDirectoryName(sFile);
                if (!string.IsNullOrEmpty(dir))
                    vFile = ResolveRealVideoFile(dir);
            }
            string l2 = NormalizeSubLang(string.IsNullOrWhiteSpace(lang)
                ? ExtractLangBadgeFromTokens(Path.GetFileNameWithoutExtension(sFile), LoadCinemaUserState().PreferredSubLang)
                : lang).Iso2;
            if (File.Exists(vFile))
                targets.Add(("single", vFile, sFile, l2));
        }
        else
        {
            var pairs = DiscoverAllLocalVideoSubtitlePairs(domain);
            string durCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "subtitle-duration-cache.json");
            var durCache = AtomicJsonStore.ReadJsonOrDefault(durCachePath, null, () => new Dictionary<string, CachedVideoTimingEntry>(StringComparer.OrdinalIgnoreCase));

            var prioritized = new List<(int Priority, (string Domain, string VideoPath, string SrtPath, string Lang2) Item)>();
            foreach (var p in pairs)
            {
                double durSec = durCache.TryGetValue(p.VideoPath, out var ce) ? ce.DurationSec : 0;
                if (durSec <= 5)
                {
                    var probed = await UniversalSubtitleMatchAndSyncEngine.ProbeVideoTimingFastAsync(_runner, p.VideoPath);
                    durSec = probed.DurationSec;
                }
                string raw;
                try { raw = DecodeSubtitleBytesSmart(await File.ReadAllBytesAsync(p.SrtPath), p.LangCode); }
                catch { continue; }
                var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(raw);
                var desc = UniversalSubtitleMatchAndSyncEngine.ParseVideoTargetDescriptor(p.VideoPath, null, durSec);
                var verdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(
                    cues, raw, durSec, (desc.Year is > 0 and < 1930) || (durSec is > 0 and < 1500));
                if (verdict.IssueCode != "healthy")
                {
                    int prio = verdict.IssueCode == "ad_spam" ? 2 : 0; // Heal critical wrong_work_or_cut / forced / drift FIRST!
                    prioritized.Add((prio, p));
                }
            }
            targets.AddRange(prioritized.OrderBy(x => x.Priority).Take(Math.Clamp(maxHeal, 1, 400)).Select(x => x.Item));
        }

        if (targets.Count == 0)
            return new { ok = true, healedCount = 0, failedCount = 0, results = Array.Empty<object>(), message = "All scanned subtitles are already 100% healthy & matched!" };

        int healedCount = 0;
        int failedCount = 0;
        var results = new List<object>();

        foreach (var (dom, vPath, sPath, l2) in targets)
        {
            try
            {
                var (durSec, fps, _, _) = await UniversalSubtitleMatchAndSyncEngine.ProbeVideoTimingFastAsync(_runner, vPath);
                var desc = UniversalSubtitleMatchAndSyncEngine.ParseVideoTargetDescriptor(vPath, null, durSec, fps);
                bool isSilentOrShort = (desc.Year is > 0 and < 1930) || (durSec is > 0 and < 1500);

                if (File.Exists(sPath))
                {
                    string bak = sPath + ".ucc_sub_bak";
                    try { if (!File.Exists(bak)) File.Copy(sPath, bak, overwrite: false); } catch { }

                    string raw = DecodeSubtitleBytesSmart(await File.ReadAllBytesAsync(sPath), l2);
                    var (cleanNorm, _, fmt) = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(raw, fps);
                    var normCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(cleanNorm);
                    var verdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(normCues, cleanNorm, durSec, isSilentOrShort);

                    // Case A: Subtitle was actually healthy runtime-wise, just polluted with ad-spam or saved in MicroDVD/ASS/VTT format!
                    if (verdict.IsValidForSave && verdict.IssueCode == "healthy" && (raw != cleanNorm || fmt != "srt"))
                    {
                        await File.WriteAllTextAsync(sPath, cleanNorm, new UTF8Encoding(true));
                        healedCount++;
                        results.Add(new { file = Path.GetFileName(sPath), ok = true, action = "cleaned_and_normalized", cueCount = normCues.Count });
                        continue;
                    }

                    // Case B: PAL/NTSC FPS speed drift -> align linearly via Wave4 AutoAlignSubtitleAsync!
                    if (verdict.IsValidForSave && verdict.IssueCode == "fps_speed_drift" && _wave4 != null)
                    {
                        await File.WriteAllTextAsync(sPath, cleanNorm, new UTF8Encoding(true));
                        await _wave4.AutoAlignSubtitleAsync(vPath, sPath, manualShiftMs: null, dryRun: false);
                        healedCount++;
                        results.Add(new { file = Path.GetFileName(sPath), ok = true, action = "linear_fps_resynced", cueCount = normCues.Count });
                        continue;
                    }
                }

                // Case C: Wrong movie/episode (e.g. Titus 48m Rome TV sub on 162m film), forced-only 4-cue sub, or collapsed timestamps!
                // Replace with 7-Layer verified target-language .SRT (or Layer 5 exact-timed English -> target AI translation)!
                dynamic patchRes = await AutoPatchFilmSubtitlesAsync(vPath, l2, imdbId: null, allowBrowserFallback: false);
                bool patchedOk = patchRes.ok;
                if (patchedOk)
                {
                    string savedPath = (string)patchRes.savedPath;
                    // If old broken subtitle had a non-standard filename (e.g. Movie.srt instead of Movie.de.srt), update/remove stale duplicate so mpv loads the healed one!
                    if (!string.IsNullOrEmpty(sPath) && File.Exists(sPath) && !string.Equals(Path.GetFullPath(sPath), Path.GetFullPath(savedPath), StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Copy(savedPath, sPath, overwrite: true); } catch { }
                    }
                    healedCount++;
                    results.Add(new { file = Path.GetFileName(string.IsNullOrEmpty(sPath) ? savedPath : sPath), ok = true, action = "replaced_with_verified_synced_srt", message = (string)patchRes.message });
                }
                else
                {
                    failedCount++;
                    results.Add(new { file = Path.GetFileName(string.IsNullOrEmpty(sPath) ? vPath : sPath), ok = false, action = "unmatched", message = (string)patchRes.message });
                }
            }
            catch (Exception ex)
            {
                failedCount++;
                results.Add(new { file = Path.GetFileName(string.IsNullOrEmpty(sPath) ? vPath : sPath), ok = false, action = "error", message = ex.Message });
            }
        }

        InvalidateFilmsCache();
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Healed {healedCount} Library Subtitle(s)",
            summary: $"Auto-healed {healedCount}/{targets.Count} mismatched, drifted, or ad-polluted subtitle(s) (.ucc_sub_bak backups saved).",
            severity: healedCount > 0 ? "success" : "warn",
            refreshTargets: new[] { "films", "cinema", "tv" },
            source: "Universal Subtitle Healer");

        return new
        {
            ok = healedCount > 0 || failedCount == 0,
            attemptedCount = targets.Count,
            healedCount,
            failedCount,
            results,
            message = $"Auto-healed {healedCount}/{targets.Count} subtitle(s) across {domain.ToUpperInvariant()} (originals backed up to .ucc_sub_bak)!"
        };
    }

    public object GetFilmSubAndDubState(string pathOrFolder)
    {
        string videoFile = ResolveRealVideoFile(pathOrFolder);
        if (!File.Exists(videoFile))
            return new { ok = false, externalSubLangs = Array.Empty<string>(), externalDubLangs = Array.Empty<string>(), dubFiles = Array.Empty<object>(), message = "Movie file not found." };
        var subs = DetectFilmSubtitleLanguages(videoFile);
        var dubs = DetectFilmDubAudioFiles(videoFile);
        return new
        {
            ok = true,
            externalSubLangs = subs,
            externalDubLangs = dubs.Select(d => d.Lang.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            dubFiles = dubs
        };
    }

    public async Task<object> ImportFilmDubAudioAsync(string pathOrFolder, string? lang, string? sourceFileName, Stream? uploadStream = null, string? sourcePath = null)
    {
        string videoFile = ResolveRealVideoFile(pathOrFolder);
        if (!File.Exists(videoFile))
            return new { ok = false, message = "Movie video file not found on disk." };

        var (lang2, _, langLabel) = NormalizeSubLang(string.IsNullOrWhiteSpace(lang) ? LoadCinemaUserState().PreferredAudioLang : lang);
        var fi = new FileInfo(videoFile);
        string movieDir = fi.DirectoryName!;
        string movieStem = Path.GetFileNameWithoutExtension(fi.Name);

        string srcExt = Path.GetExtension(!string.IsNullOrWhiteSpace(sourceFileName) ? sourceFileName : (sourcePath ?? "")).ToLowerInvariant();
        bool isDonorVideo = VideoExts.Contains(srcExt);
        if (!DubAudioExts.Contains(srcExt) && !isDonorVideo)
            return new { ok = false, message = $"Unsupported audio format '{srcExt}'. Pick an audio track (.ac3, .eac3, .aac, .mka, .mp3, .dts, .flac, .wav, .m4a) or a dubbed video file (.mp4/.mkv) to extract audio from." };

        string finalOutPath;
        if (isDonorVideo)
        {
            if (!File.Exists(ProcessRunner.FfmpegExe))
                return new { ok = false, message = "FFmpeg is required to extract dubbing audio from a video file (install FFmpeg in Companion Setup Hub)." };

            string tempDonor = !string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath)
                ? sourcePath
                : Path.Combine(movieDir, $".ucc_tmp_donor_{Guid.NewGuid():N}{srcExt}");
            bool cleanupTemp = tempDonor != sourcePath;
            try
            {
                if (cleanupTemp)
                {
                    if (uploadStream == null)
                        return new { ok = false, message = "No dubbing source stream received." };
                    await using var tfs = new FileStream(tempDonor, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);
                    await uploadStream.CopyToAsync(tfs);
                }

                finalOutPath = Path.Combine(movieDir, $"{movieStem}.{lang2}.dub.mka");
                var ffRes = await _runner.RunProcessAsync(ProcessRunner.FfmpegExe,
                    new[] { "-y", "-i", tempDonor, "-vn", "-map", "0:a:0", "-c:a", "copy", finalOutPath },
                    timeoutMs: 180000, logActivity: true, logTitle: $"Extract {langLabel} Dub Audio -> {Path.GetFileName(finalOutPath)}");
                if (!ffRes.Ok || !File.Exists(finalOutPath) || new FileInfo(finalOutPath).Length < 4096)
                    return new { ok = false, message = $"Could not extract audio track from video: {ffRes.Combined}" };
            }
            finally
            {
                if (cleanupTemp && File.Exists(tempDonor))
                    try { File.Delete(tempDonor); } catch { }
            }
        }
        else
        {
            finalOutPath = Path.Combine(movieDir, $"{movieStem}.{lang2}.dub{srcExt}");
            if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
            {
                if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(finalOutPath), StringComparison.OrdinalIgnoreCase))
                    File.Copy(sourcePath, finalOutPath, overwrite: true);
            }
            else if (uploadStream != null)
            {
                await using var fs = new FileStream(finalOutPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);
                await uploadStream.CopyToAsync(fs);
            }
            else
            {
                return new { ok = false, message = "No dubbing audio file provided." };
            }
        }

        if (!File.Exists(finalOutPath) || new FileInfo(finalOutPath).Length < 1024)
            return new { ok = false, message = "Saved dubbing audio file was empty." };

        // Auto-set this film's preferred audio language override to the newly attached dub language so pressing Play immediately uses it!
        string normVideoPath = NormalizeCatalogJunctionPath(videoFile);
        string fid = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(normVideoPath.ToLowerInvariant())))[..12].ToLowerInvariant();
        var st = LoadCinemaUserState();
        st.AudioLangOverrides[fid] = lang2;
        SaveCinemaUserState(st);

        InvalidateFilmsCache();
        var dubs = DetectFilmDubAudioFiles(videoFile);
        var dubLangs = dubs.Select(d => d.Lang.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _runner.Log("Cinema Dubbing", $"Attached {langLabel} dubbing track -> {Path.GetFileName(finalOutPath)}");
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Dubbing Audio Attached ({lang2.ToUpperInvariant()})",
            summary: $"Saved {Path.GetFileName(finalOutPath)} & set film audio to {langLabel}",
            severity: "success",
            afterValue: $"DUB: {string.Join(" • ", dubLangs)}",
            refreshTargets: new[] { "films" },
            source: "Cinema Dubbing");

        return new
        {
            ok = true,
            lang = lang2,
            savedPath = finalOutPath,
            preferredAudioLang = lang2,
            externalDubLangs = dubLangs,
            dubFiles = dubs,
            message = $"Attached {langLabel} dubbing audio ({Path.GetFileName(finalOutPath)})! Pressing Play will automatically play it (or click 'Merge Into MKV' to embed it permanently)."
        };
    }

    public async Task<object> MuxFilmDubAudioToMkvAsync(string pathOrFolder, string? dubFilePath = null, string? lang = null)
    {
        string videoFile = ResolveRealVideoFile(pathOrFolder);
        if (!File.Exists(videoFile))
            return new { ok = false, message = "Movie video file not found." };
        if (!File.Exists(ProcessRunner.FfmpegExe))
            return new { ok = false, message = "FFmpeg not found — install FFmpeg in Companion Setup Hub to mux MKV files." };

        var dubs = DetectFilmDubAudioFiles(videoFile);
        ExternalDubAudioDto? chosen = null;
        if (!string.IsNullOrWhiteSpace(dubFilePath))
            chosen = dubs.FirstOrDefault(d => d.FilePath.Equals(dubFilePath, StringComparison.OrdinalIgnoreCase));
        if (chosen == null && !string.IsNullOrWhiteSpace(lang))
            chosen = dubs.FirstOrDefault(d => d.Lang.Equals(NormalizeSubLang(lang).Iso2, StringComparison.OrdinalIgnoreCase));
        chosen ??= dubs.FirstOrDefault();

        if (chosen == null || !File.Exists(chosen.FilePath))
            return new { ok = false, message = "Attach a dubbing audio file first before merging into MKV." };

        var (lang2, iso3, langLabel) = NormalizeSubLang(string.IsNullOrWhiteSpace(lang) ? chosen.Lang : lang);
        int existingAudioCount = 0;
        if (File.Exists(ProcessRunner.FfprobeExe))
        {
            try
            {
                var pr = await _runner.RunProcessAsync(ProcessRunner.FfprobeExe,
                    new[] { "-v", "quiet", "-print_format", "json", "-show_streams", "-select_streams", "a", videoFile }, 12000);
                if (pr.Ok && !string.IsNullOrWhiteSpace(pr.StdOut))
                    existingAudioCount = JsonNode.Parse(pr.StdOut)?["streams"]?.AsArray()?.Count ?? 0;
            }
            catch { }
        }

        var vInfo = new FileInfo(videoFile);
        string dir = vInfo.DirectoryName!;
        string stem = Path.GetFileNameWithoutExtension(vInfo.Name);
        string tempMkv = Path.Combine(dir, $"{stem}.ucc_muxing_{Guid.NewGuid():N}.mkv");
        string finalMkv = Path.Combine(dir, $"{stem}.mkv");

        try
        {
            var ffArgs = new[]
            {
                "-y",
                "-i", videoFile,
                "-i", chosen.FilePath,
                "-map", "0",
                "-map", "1:a:0",
                "-c", "copy",
                "-disposition:a", "0",
                $"-metadata:s:a:{existingAudioCount}", $"language={iso3}",
                $"-metadata:s:a:{existingAudioCount}", $"title={langLabel} Dubbing",
                $"-disposition:a:{existingAudioCount}", "default",
                tempMkv
            };

            var muxRes = await _runner.RunProcessAsync(ProcessRunner.FfmpegExe, ffArgs,
                timeoutMs: 360000, logActivity: true, logTitle: $"Lossless MKV Dub Mux: {vInfo.Name} + {chosen.FileName}");

            if (!muxRes.Ok || !File.Exists(tempMkv) || new FileInfo(tempMkv).Length < (long)(vInfo.Length * 0.80))
            {
                if (File.Exists(tempMkv)) try { File.Delete(tempMkv); } catch { }
                return new { ok = false, message = $"FFmpeg lossless MKV mux failed: {muxRes.Combined}" };
            }

            // Safely send pre-mux video + external .dub. sidecar to Windows Recycle Bin so nothing is permanently lost
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(videoFile, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(chosen.FilePath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            File.Move(tempMkv, finalMkv, overwrite: true);

            string normFinal = NormalizeCatalogJunctionPath(finalMkv);
            string newFid = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(normFinal.ToLowerInvariant())))[..12].ToLowerInvariant();
            var st = LoadCinemaUserState();
            st.AudioLangOverrides[newFid] = lang2;
            SaveCinemaUserState(st);

            InvalidateFilmsCache();
            var remainingDubs = DetectFilmDubAudioFiles(finalMkv);
            _runner.Log("Cinema Dubbing", $"Losslessly embedded {langLabel} dubbing track into {Path.GetFileName(finalMkv)}!");
            LiveEventBus.Emit(
                category: "action_applied",
                title: $"Merged {langLabel} Dub Into MKV",
                summary: $"Losslessly embedded {chosen.FileName} into {Path.GetFileName(finalMkv)} (0 quality loss, works on Smart TV Wi-Fi Cast & Watch Parties!)",
                severity: "success",
                beforeValue: Path.GetFileName(videoFile),
                afterValue: $"{Path.GetFileName(finalMkv)} (+{lang2.ToUpperInvariant()} Dub)",
                refreshTargets: new[] { "films", "cinema" },
                source: "Cinema Dubbing");

            return new
            {
                ok = true,
                lang = lang2,
                muxedPath = finalMkv,
                newFilmId = newFid,
                dubFiles = remainingDubs,
                externalDubLangs = remainingDubs.Select(d => d.Lang.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                message = $"Losslessly embedded {langLabel} dubbing audio inside {Path.GetFileName(finalMkv)} (originals safely kept in Recycle Bin)!"
            };
        }
        catch (Exception ex)
        {
            if (File.Exists(tempMkv)) try { File.Delete(tempMkv); } catch { }
            return new { ok = false, message = $"MKV dub mux error: {ex.Message}" };
        }
    }

    public object RemoveFilmDubAudio(string pathOrFolder, string dubFilePath)
    {
        string videoFile = ResolveRealVideoFile(pathOrFolder);
        var dubs = DetectFilmDubAudioFiles(videoFile);
        var target = dubs.FirstOrDefault(d => d.FilePath.Equals(dubFilePath, StringComparison.OrdinalIgnoreCase));
        if (target == null || !File.Exists(target.FilePath))
            return new { ok = false, message = "Dubbing audio file not found." };

        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(target.FilePath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            InvalidateFilmsCache();
            var remaining = DetectFilmDubAudioFiles(videoFile);
            return new
            {
                ok = true,
                dubFiles = remaining,
                externalDubLangs = remaining.Select(d => d.Lang.ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                message = $"Moved '{target.FileName}' to Windows Recycle Bin."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not remove dubbing file: {ex.Message}" };
        }
    }

    // --- LIVE CINEMA RENDERER, SUBTITLE & LAV AUDIO CUSTOMIZER ---
    public object GetCinemaEngineSettings()
    {
        using var vr = Registry.CurrentUser.OpenSubKey(@"Software\MPC-BE Filters\MPC Video Renderer");
        using var mpc = Registry.CurrentUser.OpenSubKey(@"Software\MPC-HC\MPC-HC\Settings");
        using var lav = Registry.CurrentUser.OpenSubKey(@"Software\MPC-HC\MPC-HC\Internal Filters\LAVAudio");

        string curProfileFile = Path.Combine(ProcessRunner.GameToolsDir, "cinema-visual-mode.txt");
        string activeVisualProfile = File.Exists(curProfileFile) ? File.ReadAllText(curProfileFile).Trim() : "Auto";

        string spStyle = (mpc?.GetValue("SPDefaultStyle") as string)
            ?? "20;20;20;20;2;0;2.000000;2.000000;3.000000;3.000000;0xc8c8c8;0x00ffff;0x000000;0x000000;0x00;0x00;0x00;0x80;1;Calibri;18.000000;100.000000;100.000000;0.000000;700;0;0;0;0;0.000000;0.000000;0.000000;0.000000;2";
        var parts = spStyle.Split(';');
        string bgr = parts.Length > 10 ? parts[10].Replace("0x", "").PadLeft(6, '0') : "c8c8c8";
        string rgbHex = bgr.Length == 6 ? $"#{bgr.Substring(4, 2)}{bgr.Substring(2, 2)}{bgr.Substring(0, 2)}".ToUpperInvariant() : "#C8C8C8";
        string fontName = parts.Length > 19 ? parts[19] : "Calibri";
        double fontSize = parts.Length > 20 && double.TryParse(parts[20], NumberStyles.Float, CultureInfo.InvariantCulture, out double fs) ? fs : 18.0;
        bool fontBold = parts.Length > 24 && parts[24] == "700";

        var userSt = LoadCinemaUserState();
        return new
        {
            activeVisualProfile,
            cinemaPlayer = string.IsNullOrWhiteSpace(userSt.CinemaPlayer) ? "mpv" : userSt.CinemaPlayer,
            mpvUpscaler = string.IsNullOrWhiteSpace(userSt.MpvUpscaler) ? "FSRCNNX_x2_16-0-4-1" : userSt.MpvUpscaler,
            mpvInverseToneMapping = userSt.MpvInverseToneMapping,
            mpvInstalled = File.Exists(ProcessRunner.MpvExe) || File.Exists(UniversalPlatformResolver.ResolveToolExe("mpv")),
            preferredAudioLang = string.IsNullOrWhiteSpace(userSt.PreferredAudioLang) ? "de" : userSt.PreferredAudioLang,
            secondaryAudioLang = string.IsNullOrWhiteSpace(userSt.SecondaryAudioLang) ? "en" : userSt.SecondaryAudioLang,
            preferredSubLang = string.IsNullOrWhiteSpace(userSt.PreferredSubLang) ? "de" : userSt.PreferredSubLang,
            secondarySubLang = string.IsNullOrWhiteSpace(userSt.SecondarySubLang) ? "en" : userSt.SecondarySubLang,
            subtitlesMode = string.Equals(userSt.SubtitlesMode, "off", StringComparison.OrdinalIgnoreCase) ? "off" : "auto",
            dualSubMode = string.IsNullOrWhiteSpace(userSt.DualSubMode) ? "off" : userSt.DualSubMode,
            autoFetchSubOnPlay = userSt.AutoFetchSubOnPlay,
            availableSubLangs = SubLangMap.Select(kv => new { code = kv.Key, iso3 = kv.Value.Iso3, label = kv.Value.Label }).ToList(),
            mpcvr = new
            {
                textureFormat = (int)(vr?.GetValue("TextureFormat", 16) ?? 16),
                hdrPassthrough = ((int)(vr?.GetValue("HdrPassthrough", 1) ?? 1)) == 1,
                hdrPreferDoVi = ((int)(vr?.GetValue("HdrPreferDoVi", 1) ?? 1)) == 1,
                hdrDisplayNits = (int)(vr?.GetValue("HdrDisplayNits", 1300) ?? 1300),
                hdrOsdBrightness = (int)(vr?.GetValue("HdrOsdBrightness", 1) ?? 1),
                showStatisticsOverlay = ((int)(vr?.GetValue("ShowStatistics", 0) ?? 0)) == 1,
                vpSuperResolution = (int)(vr?.GetValue("VPSuperResolution", 2) ?? 2),
                upscaling = (int)(vr?.GetValue("Upscaling", 5) ?? 5),
                dither = ((int)(vr?.GetValue("Dither", 1) ?? 1)) == 1
            },
            subtitlesAndOsd = new
            {
                colorHex = rgbHex,
                fontFamily = fontName,
                fontSize = (int)Math.Round(fontSize),
                bold = fontBold,
                verticalPosPct = (int)(mpc?.GetValue("SPVerPos", 90) ?? 90),
                overrideAllStyles = ((int)(mpc?.GetValue("OverrideAllStyles", 1) ?? 1)) == 1,
                autoDownload = ((int)(mpc?.GetValue("AutoDownloadSubtitles", 1) ?? 1)) == 1,
                launchFullScreen = ((int)(mpc?.GetValue("LaunchFullScreen", 1) ?? 1)) == 1,
                showSeekOsd = ((int)(mpc?.GetValue("ShowOSD", 0) ?? 0)) == 1,
                audioSyncDelayMs = ((int)(mpc?.GetValue("EnableAudioTimeShift", 0) ?? 0)) == 1 ? (int)(mpc?.GetValue("AudioTimeShift", 0) ?? 0) : 0
            },
            lavAudio = new
            {
                discreteSurround = ((int)(lav?.GetValue("Mixing", 0) ?? 0)) == 0,
                hdmiAtmosBitstream = ((int)(lav?.GetValue("Bitstreaming_eac3", 0) ?? 0)) == 1
            }
        };
    }

    private async Task FetchAndHotAttachSubtitlesToRunningMpvAsync(
        string videoFile,
        string primaryLang,
        bool fetchPrimary,
        string dualLang,
        bool fetchDual)
    {
        try
        {
            await Task.Delay(950);

            // Check if mpv already selected an embedded subtitle track matching primaryLang (0ms zero-demux fast exit!)
            bool primarySatisfiedByEmbedded = false;
            var props = await QueryMpvIpcPropertiesAsync(new[] { "path", "track-list" }, 650);
            if (props != null && props.TryGetValue(2, out var tlEl) && tlEl.ValueKind == JsonValueKind.Array)
            {
                var (iso2, iso3, _) = NormalizeSubLang(primaryLang);
                foreach (var tr in tlEl.EnumerateArray())
                {
                    string tType = tr.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String ? (tp.GetString() ?? "") : "";
                    bool sel = tr.TryGetProperty("selected", out var sl) && sl.ValueKind == JsonValueKind.True;
                    string tLang = tr.TryGetProperty("lang", out var lg) && lg.ValueKind == JsonValueKind.String ? (lg.GetString() ?? "") : "";
                    if (tType.Equals("sub", StringComparison.OrdinalIgnoreCase) && sel
                        && (tLang.Equals(iso2, StringComparison.OrdinalIgnoreCase) || tLang.Equals(iso3, StringComparison.OrdinalIgnoreCase)))
                    {
                        primarySatisfiedByEmbedded = true;
                        break;
                    }
                }
            }

            if (fetchPrimary && !primarySatisfiedByEmbedded && primaryLang != "off")
            {
                _ = await SendMpvIpcCommandsAsync(new[]
                {
                    new object[] { "show-text", $"Syncing {primaryLang.ToUpperInvariant()} subtitle in background…", 2600 }
                }, 450);

                var subObj = await AutoPatchFilmSubtitlesAsync(videoFile, primaryLang, null, allowBrowserFallback: false);
                var subEl = JsonSerializer.SerializeToElement(subObj);
                if (subEl.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True
                    && subEl.TryGetProperty("savedPath", out var spEl) && spEl.ValueKind == JsonValueKind.String)
                {
                    string savedSrt = spEl.GetString() ?? "";
                    if (File.Exists(savedSrt) && await IsMpvStillPlayingFileAsync(videoFile))
                    {
                        await SendMpvIpcCommandsAsync(new[]
                        {
                            new object[] { "sub-add", savedSrt, "select" },
                            new object[] { "show-text", $"Synced {primaryLang.ToUpperInvariant()} subtitle ✓", 3200 }
                        }, 800);
                    }
                }
            }

            if (fetchDual && dualLang != "off")
            {
                var dualObj = await AutoPatchFilmSubtitlesAsync(videoFile, dualLang, null, allowBrowserFallback: false);
                var dualEl = JsonSerializer.SerializeToElement(dualObj);
                if (dualEl.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True
                    && dualEl.TryGetProperty("savedPath", out var spEl) && spEl.ValueKind == JsonValueKind.String)
                {
                    string savedDualSrt = spEl.GetString() ?? "";
                    if (File.Exists(savedDualSrt) && await IsMpvStillPlayingFileAsync(videoFile))
                    {
                        await SendMpvIpcCommandsAsync(new[]
                        {
                            new object[] { "sub-add", savedDualSrt, "auto" }
                        }, 800);
                    }
                }
            }
        }
        catch { }
    }

    private static async Task<bool> IsMpvStillPlayingFileAsync(string expectedVideoFile)
    {
        var props = await QueryMpvIpcPropertiesAsync(new[] { "path" }, 500);
        if (props == null || !props.TryGetValue(1, out var pEl) || pEl.ValueKind != JsonValueKind.String)
            return false;
        string cur = (pEl.GetString() ?? "").Trim().Trim('"');
        return string.Equals(Path.GetFileName(cur), Path.GetFileName(expectedVideoFile), StringComparison.OrdinalIgnoreCase);
    }

    public static void ApplyMpcSmartCinemaProfileNative(string prof)
    {
        if (prof is not ("Reference35mm" or "Restoration4K")) return;
        bool is35mm = prof == "Reference35mm";
        try
        {
            using (var vr = Registry.CurrentUser.OpenSubKey(@"Software\MPC-BE Filters\MPC Video Renderer", writable: true))
            {
                if (vr != null)
                {
                    vr.SetValue("VPScaling", is35mm ? 0 : 1, RegistryValueKind.DWord);
                    vr.SetValue("VPSuperResolution", is35mm ? 0 : 2, RegistryValueKind.DWord);
                    vr.SetValue("Upscaling", 5, RegistryValueKind.DWord);
                    vr.SetValue("Dither", 1, RegistryValueKind.DWord);
                    vr.SetValue("TextureFormat", 16, RegistryValueKind.DWord);
                }
            }
            using (var mpc = Registry.CurrentUser.OpenSubKey(@"Software\MPC-HC\MPC-HC\Settings", writable: true))
            {
                if (mpc != null)
                {
                    mpc.SetValue("Shaders11PreScale", is35mm ? "" : "Debanding.hlsl|", RegistryValueKind.String);
                    mpc.SetValue("Shaders11PostScale", is35mm ? "" : "Adaptive sharpen.hlsl|", RegistryValueKind.String);
                    mpc.SetValue("ToggleShader", is35mm ? 0 : 1, RegistryValueKind.DWord);
                    mpc.SetValue("ToggleShader11", is35mm ? 0 : 1, RegistryValueKind.DWord);
                }
            }
            File.WriteAllText(Path.Combine(ProcessRunner.GameToolsDir, "cinema-visual-mode.txt"), prof, Encoding.ASCII);
        }
        catch { }
    }

    public async Task<object> SaveCinemaEngineSettingsAsync(JsonElement p, bool persistDisplayPeakNits = true)
    {
        if (p.TryGetProperty("visualProfile", out var vp))
        {
            string prof = vp.GetString() ?? "";
            if (prof is "Reference35mm" or "Restoration4K")
            {
                // Apply natively in <0.2ms instead of spawning a cold 2-second external powershell.exe Start-SmartCinema.ps1 process!
                ApplyMpcSmartCinemaProfileNative(prof);
            }
        }

        using (var vr = Registry.CurrentUser.CreateSubKey(@"Software\MPC-BE Filters\MPC Video Renderer"))
        {
            if (p.TryGetProperty("textureFormat", out var tf)) vr.SetValue("TextureFormat", tf.GetInt32(), RegistryValueKind.DWord);
            if (p.TryGetProperty("hdrPassthrough", out var hp)) vr.SetValue("HdrPassthrough", hp.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
            if (p.TryGetProperty("hdrPreferDoVi", out var dv)) vr.SetValue("HdrPreferDoVi", dv.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
            if (p.TryGetProperty("hdrDisplayNits", out var nits))
            {
                int clampedNits = Math.Clamp(nits.GetInt32(), 400, 4000);
                vr.SetValue("HdrDisplayNits", clampedNits, RegistryValueKind.DWord);
                // Only persist into canonical hdr-nits-config.json (+ pc-profile.json) on explicit user calibration saves,
                // never from automatic per-film/per-TV playback recipes (prevents TV 800 nits from poisoning Desk OLED 1300 nits!).
                if (persistDisplayPeakNits)
                {
                    try
                    {
                        var hdrSvc = new HdrGuardAndModUpdaterService(_runner);
                        var nCfg = hdrSvc.LoadNitsConfig();
                        bool onTvNow = NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode.Contains("TV", StringComparison.OrdinalIgnoreCase);
                        if (onTvNow) nCfg.Tv48PeakNits = Math.Clamp(clampedNits, 400, 1500);
                        else if (NativeDisplaySwitchHelper.GetPrimaryRefreshRateHz() >= 360) nCfg.Desk480PeakNits = Math.Clamp(clampedNits, 400, 2000);
                        else nCfg.Desk32PeakNits = Math.Clamp(clampedNits, 400, 2000);
                        hdrSvc.SaveNitsConfig(nCfg);
                    }
                    catch { }
                }
            }
            if (p.TryGetProperty("hdrOsdBrightness", out var osdB)) vr.SetValue("HdrOsdBrightness", Math.Clamp(osdB.GetInt32(), 0, 2), RegistryValueKind.DWord);
            if (p.TryGetProperty("showStatisticsOverlay", out var st)) vr.SetValue("ShowStatistics", st.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
        }

        using (var mpc = Registry.CurrentUser.CreateSubKey(@"Software\MPC-HC\MPC-HC\Settings"))
        {
            string spStyle = (mpc.GetValue("SPDefaultStyle") as string)
                ?? "20;20;20;20;2;0;2.000000;2.000000;3.000000;3.000000;0xc8c8c8;0x00ffff;0x000000;0x000000;0x00;0x00;0x00;0x80;1;Calibri;18.000000;100.000000;100.000000;0.000000;700;0;0;0;0;0.000000;0.000000;0.000000;0.000000;2";
            var parts = spStyle.Split(';');
            if (parts.Length >= 34)
            {
                if (p.TryGetProperty("colorHex", out var ch))
                {
                    string hex = (ch.GetString() ?? "#C8C8C8").TrimStart('#');
                    if (hex.Length == 6)
                        parts[10] = $"0x{hex.Substring(4, 2).ToLowerInvariant()}{hex.Substring(2, 2).ToLowerInvariant()}{hex.Substring(0, 2).ToLowerInvariant()}";
                }
                if (p.TryGetProperty("fontFamily", out var ff) && !string.IsNullOrWhiteSpace(ff.GetString()))
                    parts[19] = ff.GetString()!.Replace(";", "");
                if (p.TryGetProperty("fontSize", out var fs))
                    parts[20] = string.Create(CultureInfo.InvariantCulture, $"{Math.Clamp(fs.GetInt32(), 10, 42):F6}");
                if (p.TryGetProperty("bold", out var bd))
                    parts[24] = bd.GetBoolean() ? "700" : "400";
                mpc.SetValue("SPDefaultStyle", string.Join(";", parts), RegistryValueKind.String);
            }

            if (p.TryGetProperty("verticalPosPct", out var vpos)) mpc.SetValue("SPVerPos", Math.Clamp(vpos.GetInt32(), 60, 98), RegistryValueKind.DWord);
            if (p.TryGetProperty("overrideAllStyles", out var oas))
            {
                mpc.SetValue("OverrideDefaultStyle", 1, RegistryValueKind.DWord);
                mpc.SetValue("OverrideAllStyles", oas.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
            }
            bool hasExplicitAutoDownload = p.TryGetProperty("autoDownload", out var ad)
                && (ad.ValueKind == JsonValueKind.True || ad.ValueKind == JsonValueKind.False);
            if (hasExplicitAutoDownload)
            {
                mpc.SetValue("AutoDownloadSubtitles", ad.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
                mpc.SetValue("AutoSaveDownloadedSubtitles", ad.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
            }
            if (p.TryGetProperty("launchFullScreen", out var lfs)) mpc.SetValue("LaunchFullScreen", lfs.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
            if (p.TryGetProperty("showSeekOsd", out var so)) mpc.SetValue("ShowOSD", so.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
            if (p.TryGetProperty("audioSyncDelayMs", out var syncMs))
            {
                int ms = Math.Clamp(syncMs.GetInt32(), -5000, 5000);
                mpc.SetValue("EnableAudioTimeShift", ms != 0 ? 1 : 0, RegistryValueKind.DWord);
                mpc.SetValue("AudioTimeShift", ms, RegistryValueKind.DWord);
            }

            // Persist preferred & secondary Audio + Text/Subtitle languages (Default: German 'de' + English 'en') & sync to MPC-HC64!
            if (p.TryGetProperty("preferredAudioLang", out _) || p.TryGetProperty("secondaryAudioLang", out _) || p.TryGetProperty("preferredSubLang", out _) || p.TryGetProperty("secondarySubLang", out _) || p.TryGetProperty("subtitlesMode", out _) || p.TryGetProperty("dualSubMode", out _) || p.TryGetProperty("autoFetchSubOnPlay", out _))
            {
                var st = LoadCinemaUserState();
                if (p.TryGetProperty("preferredAudioLang", out var paEl))
                    st.PreferredAudioLang = NormalizeSubLang(paEl.GetString()).Iso2;
                if (p.TryGetProperty("secondaryAudioLang", out var saEl))
                    st.SecondaryAudioLang = NormalizeSubLang(saEl.GetString()).Iso2;
                if (p.TryGetProperty("preferredSubLang", out var prefEl))
                    st.PreferredSubLang = NormalizeSubLang(prefEl.GetString()).Iso2;
                if (p.TryGetProperty("secondarySubLang", out var secEl))
                    st.SecondarySubLang = NormalizeSubLang(secEl.GetString()).Iso2;
                bool hasSubtitlesMode = p.TryGetProperty("subtitlesMode", out var smEl);
                if (hasSubtitlesMode)
                    st.SubtitlesMode = string.Equals(smEl.GetString(), "off", StringComparison.OrdinalIgnoreCase) ? "off" : "auto";
                if (p.TryGetProperty("dualSubMode", out var dsmEl) && dsmEl.ValueKind == JsonValueKind.String)
                {
                    string dsmRaw = (dsmEl.GetString() ?? "").Trim();
                    st.DualSubMode = string.IsNullOrEmpty(dsmRaw) || string.Equals(dsmRaw, "off", StringComparison.OrdinalIgnoreCase)
                        ? "off"
                        : NormalizeSubLang(dsmRaw).Iso2;
                }
                if (p.TryGetProperty("autoFetchSubOnPlay", out var afEl))
                    st.AutoFetchSubOnPlay = afEl.GetBoolean();
                SaveCinemaUserState(st);
                FilmsCacheInvalidated?.Invoke();
                try { _userCustom?.SyncLanguagesFromCinema(st.PreferredAudioLang, st.PreferredSubLang); } catch { }

                mpc.SetValue("AudioLanguageOrder", BuildMpcLangOrder(st.PreferredAudioLang, st.SecondaryAudioLang), RegistryValueKind.String);
                string subOrder = st.SubtitlesMode == "off" ? "" : BuildMpcLangOrder(st.PreferredSubLang, st.SecondarySubLang);
                mpc.SetValue("SubtitlesLanguageOrder", subOrder, RegistryValueKind.String);
                if (!hasExplicitAutoDownload && hasSubtitlesMode)
                {
                    mpc.SetValue("AutoDownloadSubtitles", st.SubtitlesMode == "off" ? 0 : 1, RegistryValueKind.DWord);
                    mpc.SetValue("AutoSaveDownloadedSubtitles", st.SubtitlesMode == "off" ? 0 : 1, RegistryValueKind.DWord);
                }
            }
        }

        if (p.TryGetProperty("audioTarget", out var at))
        {
            string target = (at.GetString() ?? "Desk") == "TV" ? "TV" : "Desk";
            await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-CinemaAudioMode.ps1"),
                new[] { "-Target", target }, 8000, true, $"Cinema Audio -> {target}");
        }

        // Persist mpv Neural 4K player / upscaler choices and sync mpv.conf live
        try
        {
            var stMpv = LoadCinemaUserState();
            bool mpvChanged = false;
            if (p.TryGetProperty("cinemaPlayer", out var cpEl))
            {
                string cp = (cpEl.GetString() ?? "mpv").ToLowerInvariant();
                if (cp is "mpv" or "mpchc") { stMpv.CinemaPlayer = cp; mpvChanged = true; }
            }
            if (p.TryGetProperty("mpvUpscaler", out var muEl))
            {
                string mu = muEl.GetString() ?? "FSRCNNX_x2_16-0-4-1";
                if (mu is "ArtCNN_C4F32" or "FSRCNNX_x2_16-0-4-1" or "EWA_Lanczos") { stMpv.MpvUpscaler = mu; mpvChanged = true; }
            }
            if (p.TryGetProperty("mpvInverseToneMapping", out var itmEl))
            {
                stMpv.MpvInverseToneMapping = itmEl.GetBoolean();
                mpvChanged = true;
            }
            if (mpvChanged) SaveCinemaUserState(stMpv);

            string mpvConf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv", "mpv.conf");
            if (File.Exists(mpvConf))
            {
                string raw = File.ReadAllText(mpvConf);
                // Guard: ArtCNN_C4F32 MUST use Vulkan (D3D11 FXC hangs compiling its unrolled compute loop at 4K fullscreen!)
                string gpuApiLine = stMpv.MpvUpscaler == "ArtCNN_C4F32" ? "gpu-api=vulkan" : "gpu-api=d3d11";
                string shaderLine = stMpv.MpvUpscaler switch
                {
                    "ArtCNN_C4F32" => "glsl-shaders=\"~~/shaders/ArtCNN_C4F32.glsl;~~/shaders/KrigBilateral.glsl;~~/shaders/SSimDownscaler.glsl\"",
                    "EWA_Lanczos" => "glsl-shaders=\"~~/shaders/KrigBilateral.glsl;~~/shaders/SSimDownscaler.glsl\"",
                    _ => "glsl-shaders=\"~~/shaders/FSRCNNX_x2_16-0-4-1.glsl;~~/shaders/KrigBilateral.glsl;~~/shaders/SSimDownscaler.glsl\""
                };
                string next = Regex.Replace(raw, @"(?m)^gpu-api=.*$", gpuApiLine);
                next = Regex.Replace(next, @"(?m)^glsl-shaders=.*$", shaderLine);
                bool itmOn = stMpv.MpvInverseToneMapping;
                next = Regex.Replace(next, @"(?m)^inverse-tone-mapping=.*$", $"inverse-tone-mapping={(itmOn ? "yes" : "no")}");
                next = Regex.Replace(next, @"(?m)^target-prim=.*$", $"target-prim={(itmOn ? "bt.2020" : "auto")}");
                next = Regex.Replace(next, @"(?m)^target-trc=.*$", $"target-trc={(itmOn ? "pq" : "auto")}");
                if (p.TryGetProperty("hdrDisplayNits", out var nitsEl))
                    next = Regex.Replace(next, @"(?m)^target-peak=\d+", $"target-peak={Math.Clamp(nitsEl.GetInt32(), 400, 4000)}");
                if (p.TryGetProperty("colorHex", out var chEl))
                {
                    string hx = (chEl.GetString() ?? "#C8C8C8").Trim();
                    if (Regex.IsMatch(hx, @"^#[0-9a-fA-F]{6}$"))
                        next = Regex.Replace(next, @"(?m)^sub-color=.*$", $"sub-color=\"{hx.ToUpperInvariant()}\"");
                }
                if (p.TryGetProperty("preferredAudioLang", out _) || p.TryGetProperty("secondaryAudioLang", out _))
                {
                    string alang = BuildLangPriorityList(stMpv.PreferredAudioLang, stMpv.SecondaryAudioLang, includeAliases: true);
                    if (Regex.IsMatch(next, @"(?m)^alang=.*$"))
                        next = Regex.Replace(next, @"(?m)^alang=.*$", $"alang={alang}");
                    else
                        next = next.TrimEnd() + $"\nalang={alang}\n";
                }
                if (p.TryGetProperty("preferredSubLang", out _) || p.TryGetProperty("secondarySubLang", out _) || p.TryGetProperty("subtitlesMode", out _))
                {
                    string slang = BuildLangPriorityList(stMpv.PreferredSubLang, stMpv.SecondarySubLang, includeAliases: true);
                    if (Regex.IsMatch(next, @"(?m)^slang=.*$"))
                        next = Regex.Replace(next, @"(?m)^slang=.*$", $"slang={slang}");
                    else
                        next = next.TrimEnd() + $"\nslang={slang}\n";
                }
                if (next != raw) File.WriteAllText(mpvConf, next, new UTF8Encoding(false));
            }
        }
        catch { }

        _runner.Log("Cinema Engine", "Updated Cinema Engine (mpv Neural 4K + MPC-HC64/MPCVR HDR/Subtitle/Audio)");
        return new { ok = true, message = "Saved Cinema Engine (mpv Neural 4K + MPC-HC64), Subtitle & Audio settings!" };
    }

    // --- MEDIA SERVERS & YT-DLP 4K STREAMER / DOWNLOADER ---
    public async Task<object> ControlMediaServerOrYtDlpAsync(string action, JsonElement payload)
    {
        switch (action)
        {
            case "launchKodi":
            {
                string? kodiExe = ResolveKodiExePath();
                if (string.IsNullOrWhiteSpace(kodiExe) || !File.Exists(kodiExe))
                {
                    return new
                    {
                        ok = false,
                        message = "Kodi (kodi.exe) is not installed on this PC yet — install 'Kodi' in System, Setup & Help → Companion Setup Hub."
                    };
                }
                string gtPrefix = Path.GetFullPath(ProcessRunner.GameToolsDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                bool isPortableGameToolsKodi = Path.GetFullPath(kodiExe).StartsWith(gtPrefix, StringComparison.OrdinalIgnoreCase);
                string kodiArgs = isPortableGameToolsKodi ? "-p" : "";
                _runner.LaunchDetached(kodiExe, kodiArgs);
                return new
                {
                    ok = true,
                    exePath = kodiExe,
                    portable = isPortableGameToolsKodi,
                    message = $"Launched Kodi 4K OLED Couch Cinema ({(isPortableGameToolsKodi ? "Portable -p" : "System / WinGet")})!"
                };
            }
            case "startJellyfin":
            {
                var ep = _userCustom?.GetRawStateSnapshot().Endpoints;
                string serverName = string.IsNullOrWhiteSpace(ep?.MediaServerName) ? "Jellyfin" : ep!.MediaServerName.Trim();
                if (ep != null && !ep.MediaServerEnabled)
                    return new { ok = false, message = $"{serverName} Media Server is disabled in Customization Studio → External Service Endpoints." };

                string portableScript = ProcessRunner.ResolveScriptPath(Path.Combine(ProcessRunner.GameToolsDir, "Start-JellyfinCinemaServer.ps1"));
                bool hasPortableDir = Directory.Exists(Path.Combine(ProcessRunner.GameToolsDir, "JellyfinServer"));
                if (File.Exists(portableScript) && hasPortableDir)
                {
                    var res = await _runner.RunPsScriptAsync(portableScript,
                        new[] { "-Action", "Start" }, 15000, true, $"Start {serverName} Cinema Server");
                    return new { ok = res.Ok, message = string.IsNullOrWhiteSpace(res.Combined) ? $"Started {serverName} Cinema Server." : res.Combined };
                }

                return await StartWinGetOrPortableJellyfinAsync(serverName);
            }
            case "stopJellyfin":
            {
                var ep = _userCustom?.GetRawStateSnapshot().Endpoints;
                string serverName = string.IsNullOrWhiteSpace(ep?.MediaServerName) ? "Jellyfin" : ep!.MediaServerName.Trim();
                bool forceStop = payload.ValueKind == JsonValueKind.Object
                    && payload.TryGetProperty("force", out var fEl)
                    && (fEl.ValueKind == JsonValueKind.True || (fEl.ValueKind == JsonValueKind.String && fEl.GetString() == "true"));

                var jfCfg = LoadJellyfinBridgeConfig();
                if (jfCfg.ActiveStreamGuard && !forceStop && !string.IsNullOrWhiteSpace(jfCfg.ApiKey))
                {
                    var activeCheck = await ProbeJellyfinActiveStreamsInternalAsync(jfCfg);
                    if (activeCheck.HasActiveStream)
                    {
                        return new
                        {
                            ok = false,
                            blockedByStreamGuard = true,
                            activeStreams = activeCheck.Streams,
                            message = $"Active Stream Guard kept {serverName} running ({activeCheck.Streams.Count} active stream(s) currently playing)."
                        };
                    }
                }

                string portableScript = ProcessRunner.ResolveScriptPath(Path.Combine(ProcessRunner.GameToolsDir, "Start-JellyfinCinemaServer.ps1"));
                bool hasPortableDir = Directory.Exists(Path.Combine(ProcessRunner.GameToolsDir, "JellyfinServer"));
                if (File.Exists(portableScript) && hasPortableDir)
                {
                    var res = await _runner.RunPsScriptAsync(portableScript,
                        new[] { "-Action", "Stop" }, 10000, true, $"Stop {serverName} Server");
                    return new { ok = res.Ok, message = string.IsNullOrWhiteSpace(res.Combined) ? $"Stopped {serverName} Server." : res.Combined };
                }

                return await StopWinGetOrPortableJellyfinAsync(serverName);
            }
            case "openJellyfinWeb":
            {
                var ep = _userCustom?.GetRawStateSnapshot().Endpoints;
                string serverName = string.IsNullOrWhiteSpace(ep?.MediaServerName) ? "Jellyfin" : ep!.MediaServerName.Trim();
                if (ep != null && !ep.MediaServerEnabled)
                    return new { ok = false, message = $"{serverName} Media Server is disabled in Customization Studio → External Service Endpoints." };
                string mediaUrl = ResolveEffectiveJellyfinUrl(LoadJellyfinBridgeConfig());
                _runner.LaunchDetached(mediaUrl);
                return new { ok = true, message = $"Opened {serverName} Web UI ({mediaUrl})." };
            }
            case "streamUrlMpc":
            {
                string url = payload.GetProperty("url").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(url)) return new { ok = false, message = "Enter a video or trailer URL." };
                string mpcExe = UniversalPlatformResolver.ResolveToolExe("mpc-hc");
                if (!string.IsNullOrWhiteSpace(mpcExe) && File.Exists(mpcExe))
                {
                    _runner.LaunchDetached(mpcExe, $"\"{url}\" /play /fullscreen");
                    return new { ok = true, message = "Streaming trailer in MPC-HC64." };
                }
                _runner.LaunchDetached(url);
                return new { ok = true, message = "MPC-HC64 not installed — opened trailer URL in your browser." };
            }
            case "downloadUrlYtDlp":
            {
                string url = payload.GetProperty("url").GetString() ?? "";
                string destFolder = payload.TryGetProperty("dest", out var d) && d.GetString() == "films"
                    ? PcProfileManager.Current.PrimaryFilmDir
                    : PcProfileManager.Current.DownloadsDir;
                if (string.IsNullOrWhiteSpace(url)) return new { ok = false, message = "Enter a URL to download." };
                if (!File.Exists(ProcessRunner.YtDlpExe)) return new { ok = false, message = "yt-dlp.exe not found." };

                var args = new List<string>
                {
                    "--no-playlist",
                    "--concurrent-fragments", "8", "--buffer-size", "64K", "--socket-timeout", "15",
                    "-f", "bv*+ba/b",
                    "--merge-output-format", "mkv",
                    "-o", Path.Combine(destFolder, "%(title)s [%(height)sp].%(ext)s")
                };
                if (File.Exists(ProcessRunner.FfmpegExe))
                {
                    args.Add("--ffmpeg-location");
                    args.Add(Path.GetDirectoryName(ProcessRunner.FfmpegExe)!);
                }
                args.Add(url);

                var res = await _runner.RunProcessAsync(ProcessRunner.YtDlpExe, args, 300000, destFolder, true, $"yt-dlp Download -> {destFolder}");
                if (string.Equals(destFolder, PcProfileManager.Current.PrimaryFilmDir, StringComparison.OrdinalIgnoreCase))
                {
                    _cachedFilms = null;
                    if (res.Ok)
                    {
                        var jfCfg = LoadJellyfinBridgeConfig();
                        if (jfCfg.AutoRefreshOnDownload && !string.IsNullOrWhiteSpace(jfCfg.ApiKey))
                            _ = Task.Run(TriggerJellyfinLibraryRefreshAsync);
                    }
                }
                return new { ok = res.Ok, message = res.Ok ? $"Downloaded cleanly into {destFolder}!\n{res.Combined}" : res.Combined };
            }
            default:
                return new { ok = false, message = $"Unknown media action: {action}" };
        }
    }

    // =========================================================================
    // UNIFIED LIVE SOLO CINEMA PLAYER BIDIRECTIONAL IPC & REMOTE
    // (1: mpv \\.\pipe\ucc-mpv JSON-IPC | 2: MPC-HC :13579 | 3: VLC :8080)
    // =========================================================================

    private readonly Lock _liveResumeGate = new();
    private string _lastLiveResumePath = "";
    private double _lastLiveResumePosSec = -100;
    private DateTime _lastLiveResumeSaveUtc = DateTime.MinValue;

    private static double ReadNodeDouble(JsonNode? node, double fallback = 0)
    {
        if (node == null) return fallback;
        try
        {
            if (node is JsonValue jv && jv.TryGetValue<double>(out double d)) return d;
            if (double.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double p)) return p;
        }
        catch { }
        return fallback;
    }

    private static int ReadNodeInt(JsonNode? node, int fallback = 0)
    {
        if (node == null) return fallback;
        try
        {
            if (node is JsonValue jv && jv.TryGetValue<int>(out int v)) return v;
            if (int.TryParse(node.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p)) return p;
            if (double.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return (int)Math.Round(d);
        }
        catch { }
        return fallback;
    }

    private static long ReadNodeLong(JsonNode? node, long fallback = 0)
    {
        if (node == null) return fallback;
        try
        {
            if (node is JsonValue jv && jv.TryGetValue<long>(out long v)) return v;
            if (long.TryParse(node.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long p)) return p;
            if (double.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return (long)Math.Round(d);
        }
        catch { }
        return fallback;
    }

    private static bool ReadNodeBool(JsonNode? node, bool fallback = false)
    {
        if (node == null) return fallback;
        try
        {
            if (node is JsonValue jv && jv.TryGetValue<bool>(out bool b)) return b;
            if (bool.TryParse(node.ToString(), out bool p)) return p;
        }
        catch { }
        return fallback;
    }

    private static string ResolveVlcHttpPassword()
    {
        try
        {
            string vlcrc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "vlc", "vlcrc");
            if (File.Exists(vlcrc))
            {
                foreach (var raw in File.ReadLines(vlcrc))
                {
                    string ln = raw.Trim();
                    if (ln.StartsWith('#') || !ln.StartsWith("http-password=", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string val = ln["http-password=".Length..].Trim();
                    if (!string.IsNullOrEmpty(val))
                        return val;
                }
            }
        }
        catch { }
        return "ucc";
    }

    private void UpdateLivePlayerResumeProgress(string? rawFilePath, double posSec, double durSec)
    {
        if (string.IsNullOrWhiteSpace(rawFilePath) || posSec < 10.0) return;
        string trimmed = rawFilePath.Trim().Trim('"');
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return;

        double pct = durSec > 10.0 ? Math.Clamp(posSec * 100.0 / durSec, 0.0, 100.0) : 0.0;
        bool reachedFinish = durSec >= 60.0 && pct >= 88.0;

        lock (_liveResumeGate)
        {
            bool samePath = string.Equals(_lastLiveResumePath, trimmed, StringComparison.OrdinalIgnoreCase);
            if (samePath
                && !reachedFinish
                && Math.Abs(posSec - _lastLiveResumePosSec) < 5.0
                && (DateTime.UtcNow - _lastLiveResumeSaveUtc).TotalSeconds < 10.0)
            {
                return;
            }
            _lastLiveResumePath = trimmed;
            _lastLiveResumePosSec = posSec;
            _lastLiveResumeSaveUtc = DateTime.UtcNow;
        }

        try
        {
            string norm = NormalizeCatalogJunctionPath(trimmed).ToLowerInvariant();
            string leaf = Path.GetFileName(trimmed);
            var films = GetFilms(false, false, true);
            var film = films.FirstOrDefault(f => string.Equals(NormalizeCatalogJunctionPath(f.FilePath), norm, StringComparison.OrdinalIgnoreCase))
                    ?? (!string.IsNullOrEmpty(leaf) ? films.FirstOrDefault(f => string.Equals(Path.GetFileName(f.FilePath), leaf, StringComparison.OrdinalIgnoreCase)) : null);

            string fid = film?.Id ?? Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(norm)))[..12].ToLowerInvariant();
            bool isLikelyEpisode = film == null && Regex.IsMatch(trimmed, @"(?i)S\d{1,2}E\d{1,3}\b");
            if (isLikelyEpisode)
            {
                ApplyExternalEpisodeSync(null, trimmed, null, 0, 0, reachedFinish, posSec, durSec);
                return;
            }

            var st = LoadCinemaUserState();
            long nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            bool changed = false;

            if (reachedFinish)
            {
                if (!st.Watched.Contains(fid) || ResolveWatchStatus(st, fid) != "finished")
                {
                    st.Watched.Add(fid);
                    st.AutoFinished.Add(fid);
                    st.WatchStatus[fid] = "finished";
                    st.ResumeAt.Remove(fid);
                    st.ProgressPct[fid] = 100;
                    st.LastWatchedTs[fid] = nowTs;
                    st.LastPlayedId = fid;
                    changed = true;
                }
            }
            else if (ResolveWatchStatus(st, fid) != "finished")
            {
                string fmt = FormatMsToTimestamp((long)Math.Round(posSec * 1000.0));
                if (!string.IsNullOrEmpty(fmt))
                {
                    st.LastPlayedId = fid;
                    st.WatchStatus[fid] = "in_progress";
                    st.ResumeAt[fid] = fmt;
                    if (pct >= 0.5)
                        st.ProgressPct[fid] = Math.Round(pct, 1);
                    st.LastWatchedTs[fid] = nowTs;
                    changed = true;
                }
            }

            if (changed)
            {
                SaveCinemaUserState(st);
                if (reachedFinish)
                {
                    FilmsCacheInvalidated?.Invoke();
                    _coupleTaste?.Recompute();
                }
            }
        }
        catch { }
    }

    private static string ClassifyMpvShaderPreset(IReadOnlyList<string> shaders)
    {
        if (shaders.Count == 0) return "clean";
        string joined = string.Join(";", shaders);
        if (joined.Contains("Anime4K", StringComparison.OrdinalIgnoreCase) || joined.Contains("ArtCNN", StringComparison.OrdinalIgnoreCase))
            return "anime";
        if (joined.Contains("FSRCNNX", StringComparison.OrdinalIgnoreCase))
            return "fsrcnnx";
        return "custom";
    }

    private static string[] ResolveMpvShaderListForPreset(string? presetRaw)
    {
        string p = (presetRaw ?? "").Trim().ToLowerInvariant();
        if (p is "clean" or "off" or "none" or "clear")
            return Array.Empty<string>();

        string shadersDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv", "shaders");
        if (p is "anime" or "anime4k" or "artcnn")
        {
            if (Directory.Exists(shadersDir))
            {
                var animeFiles = Directory.EnumerateFiles(shadersDir, "Anime4K*.glsl", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .Select(n => $"~~/shaders/{n}")
                    .ToList();
                if (animeFiles.Count > 0)
                {
                    if (File.Exists(Path.Combine(shadersDir, "KrigBilateral.glsl")))
                        animeFiles.Add("~~/shaders/KrigBilateral.glsl");
                    return animeFiles.ToArray();
                }
                if (File.Exists(Path.Combine(shadersDir, "ArtCNN_C4F32.glsl")))
                {
                    return new[]
                    {
                        "~~/shaders/ArtCNN_C4F32.glsl",
                        "~~/shaders/KrigBilateral.glsl",
                        "~~/shaders/SSimDownscaler.glsl"
                    };
                }
            }
            return new[]
            {
                "~~/shaders/ArtCNN_C4F32.glsl",
                "~~/shaders/KrigBilateral.glsl"
            };
        }

        // Default: "fsrcnnx"
        return new[]
        {
            "~~/shaders/FSRCNNX_x2_16-0-4-1.glsl",
            "~~/shaders/KrigBilateral.glsl",
            "~~/shaders/SSimDownscaler.glsl"
        };
    }

    private static async Task<Dictionary<int, JsonElement>?> QueryMpvIpcPropertiesAsync(IReadOnlyList<string> properties, int timeoutMs = 450)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            await using var pipe = new NamedPipeClientStream(".", "ucc-mpv", PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeoutMs, cts.Token);

            var sb = new StringBuilder();
            for (int i = 0; i < properties.Count; i++)
            {
                string reqJson = JsonSerializer.Serialize(new
                {
                    command = new object[] { "get_property", properties[i] },
                    request_id = i + 1
                });
                sb.Append(reqJson).Append('\n');
            }

            byte[] outBytes = Encoding.UTF8.GetBytes(sb.ToString());
            await pipe.WriteAsync(outBytes, cts.Token);
            await pipe.FlushAsync(cts.Token);

            var results = new Dictionary<int, JsonElement>(properties.Count);
            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
            while (results.Count < properties.Count && !cts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(cts.Token);
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("request_id", out var idEl) || idEl.ValueKind != JsonValueKind.Number)
                        continue;
                    int reqId = idEl.GetInt32();
                    if (root.TryGetProperty("data", out var dataEl))
                        results[reqId] = dataEl.Clone();
                    else
                        results[reqId] = default;
                }
                catch { }
            }

            return results;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(bool Ok, string Error)> SendMpvIpcCommandsAsync(IEnumerable<object[]> commands, int timeoutMs = 450)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            await using var pipe = new NamedPipeClientStream(".", "ucc-mpv", PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeoutMs, cts.Token);

            var sb = new StringBuilder();
            int reqId = 1;
            foreach (var cmd in commands)
            {
                sb.Append(JsonSerializer.Serialize(new { command = cmd, request_id = reqId++ })).Append('\n');
            }

            byte[] payload = Encoding.UTF8.GetBytes(sb.ToString());
            await pipe.WriteAsync(payload, cts.Token);
            await pipe.FlushAsync(cts.Token);

            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            int expected = reqId - 1;
            int seen = 0;
            string lastErr = "";
            while (seen < expected && !cts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(cts.Token);
                if (line == null) break;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (!doc.RootElement.TryGetProperty("request_id", out var idEl) || idEl.ValueKind != JsonValueKind.Number)
                        continue;
                    seen++;
                    string err = doc.RootElement.TryGetProperty("error", out var eEl) ? (eEl.GetString() ?? "") : "";
                    if (!string.IsNullOrEmpty(err) && !err.Equals("success", StringComparison.OrdinalIgnoreCase))
                        lastErr = err;
                }
                catch { }
            }
            return (seen == expected && string.IsNullOrEmpty(lastErr), seen == expected ? lastErr : "Missing mpv acknowledgement");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static Dictionary<string, string> ParseMpcHcVariablesHtml(string html)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(html)) return map;
        foreach (Match m in Regex.Matches(html, @"<p\s+id=[""'](?<k>[a-zA-Z0-9_-]+)[""'][^>]*>(?<v>[\s\S]*?)</p>", RegexOptions.IgnoreCase))
        {
            string k = m.Groups["k"].Value.Trim();
            string v = WebUtility.HtmlDecode(m.Groups["v"].Value).Trim();
            if (!string.IsNullOrEmpty(k))
                map[k] = v;
        }
        return map;
    }

    private static async Task<Dictionary<string, string>?> ProbeMpcHcVariablesAsync(int timeoutMs = 600)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            using var resp = await LocalLoopbackHttp.GetAsync("http://127.0.0.1:13579/variables.html", cts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            string html = await resp.Content.ReadAsStringAsync(cts.Token);
            var parsed = ParseMpcHcVariablesHtml(html);
            return parsed.Count > 0 ? parsed : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<JsonObject?> SendVlcHttpRequestAsync(string querySuffix = "", int timeoutMs = 600)
    {
        string url = string.IsNullOrEmpty(querySuffix)
            ? "http://127.0.0.1:8080/requests/status.json"
            : $"http://127.0.0.1:8080/requests/status.json?{querySuffix.TrimStart('?')}";

        foreach (var pwd in new[] { ResolveVlcHttpPassword(), "ucc", "" }.Distinct(StringComparer.Ordinal))
        {
            try
            {
                using var cts = new CancellationTokenSource(timeoutMs);
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                string token = Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pwd));
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
                using var resp = await LocalLoopbackHttp.SendAsync(req, cts.Token);
                if (resp.StatusCode == HttpStatusCode.Unauthorized)
                    continue;
                if (!resp.IsSuccessStatusCode)
                    return null;
                string raw = await resp.Content.ReadAsStringAsync(cts.Token);
                return JsonNode.Parse(raw) as JsonObject;
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    public async Task<object> GetLiveSoloCinemaPlayerStateAsync()
    {
        // 1) Solo mpv via \\.\pipe\ucc-mpv (450 ms connect/read timeout)
        string[] mpvProps =
        {
            "filename",
            "path",
            "time-pos",
            "duration",
            "pause",
            "volume",
            "sub-delay",
            "audio-delay",
            "dropped-frame-count",
            "frame-drop-count",
            "glsl-shaders",
            "track-list"
        };

        var mpvMap = await QueryMpvIpcPropertiesAsync(mpvProps, timeoutMs: 450);
        if (mpvMap != null)
        {
            static string GetStr(Dictionary<int, JsonElement> d, int idx) =>
                d.TryGetValue(idx, out var el) && el.ValueKind == JsonValueKind.String ? (el.GetString() ?? "") : "";
            static double GetDbl(Dictionary<int, JsonElement> d, int idx, double def = 0) =>
                d.TryGetValue(idx, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double v) ? v : def;
            static bool GetBool(Dictionary<int, JsonElement> d, int idx, bool def = false) =>
                d.TryGetValue(idx, out var el) && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False) ? el.GetBoolean() : def;
            static long GetLong(Dictionary<int, JsonElement> d, int idx, long def = -1) =>
                d.TryGetValue(idx, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v) ? v : def;

            string filename = GetStr(mpvMap, 1);
            string mediaPath = GetStr(mpvMap, 2);
            double timePos = Math.Max(0, GetDbl(mpvMap, 3));
            double duration = Math.Max(0, GetDbl(mpvMap, 4));
            bool paused = GetBool(mpvMap, 5);
            double volume = Math.Round(GetDbl(mpvMap, 6, 100), 1);
            double subDelay = Math.Round(GetDbl(mpvMap, 7, 0), 3);
            double audioDelay = Math.Round(GetDbl(mpvMap, 8, 0), 3);
            long droppedFrames = GetLong(mpvMap, 9, -1);
            if (droppedFrames < 0) droppedFrames = Math.Max(0, GetLong(mpvMap, 10, 0));

            var shaders = new List<string>();
            if (mpvMap.TryGetValue(11, out var shEl))
            {
                if (shEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in shEl.EnumerateArray())
                    {
                        string s = item.ValueKind == JsonValueKind.String ? (item.GetString() ?? "").Trim() : "";
                        if (!string.IsNullOrEmpty(s)) shaders.Add(s);
                    }
                }
                else if (shEl.ValueKind == JsonValueKind.String)
                {
                    string rawSh = shEl.GetString() ?? "";
                    shaders.AddRange(rawSh.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }
            }

            var audioTracks = new List<object>();
            var subtitleTracks = new List<object>();
            var allTracks = new List<object>();
            if (mpvMap.TryGetValue(12, out var trEl) && trEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var tr in trEl.EnumerateArray())
                {
                    if (tr.ValueKind != JsonValueKind.Object) continue;
                    string type = tr.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.String ? (tEl.GetString() ?? "") : "";
                    if (type is not ("audio" or "sub")) continue;
                    int id = tr.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt32() : 0;
                    string lang = tr.TryGetProperty("lang", out var lEl) && lEl.ValueKind == JsonValueKind.String ? (lEl.GetString() ?? "und") : "und";
                    string title = tr.TryGetProperty("title", out var tiEl) && tiEl.ValueKind == JsonValueKind.String ? (tiEl.GetString() ?? "") : "";
                    string codec = tr.TryGetProperty("codec", out var cEl) && cEl.ValueKind == JsonValueKind.String ? (cEl.GetString() ?? "") : "";
                    bool selected = tr.TryGetProperty("selected", out var sEl) && sEl.ValueKind == JsonValueKind.True;
                    bool external = tr.TryGetProperty("external", out var exEl) && exEl.ValueKind == JsonValueKind.True;

                    var dto = new { id, type, lang, title, codec, selected, external };
                    allTracks.Add(dto);
                    if (type == "audio") audioTracks.Add(dto);
                    else subtitleTracks.Add(dto);
                }
            }

            UpdateLivePlayerResumeProgress(mediaPath, timePos, duration);
            double pct = duration > 1 ? Math.Round(Math.Clamp(timePos * 100.0 / duration, 0, 100), 1) : 0;

            return new
            {
                ok = true,
                active = true,
                player = "mpv",
                state = paused ? "paused" : "playing",
                paused,
                filename = !string.IsNullOrEmpty(filename) ? filename : Path.GetFileName(mediaPath),
                path = mediaPath,
                timePosSec = Math.Round(timePos, 2),
                durationSec = Math.Round(duration, 2),
                progressPct = pct,
                positionFormatted = FormatMsToTimestamp((long)Math.Round(timePos * 1000.0)),
                durationFormatted = FormatMsToTimestamp((long)Math.Round(duration * 1000.0)),
                volume,
                subDelaySec = subDelay,
                audioDelaySec = audioDelay,
                droppedFrames,
                glslShaders = shaders,
                shaderPreset = ClassifyMpvShaderPreset(shaders),
                audioTracks,
                subtitleTracks,
                trackList = allTracks
            };
        }

        var procSnap = ActiveProcessSnapshotService.Shared.GetSnapshot();

        // 2) MPC-HC (http://127.0.0.1:13579/variables.html, 600 ms timeout)
        if (procSnap.IsRunning("mpc-hc64") || procSnap.IsRunning("mpc-hc"))
        {
            var mpcVars = await ProbeMpcHcVariablesAsync(timeoutMs: 600);
            if (mpcVars != null)
            {
                string filepath = mpcVars.TryGetValue("filepath", out var fp) && !string.IsNullOrWhiteSpace(fp)
                    ? fp
                    : (mpcVars.TryGetValue("file", out var fn) ? fn : "");
                long posMs = mpcVars.TryGetValue("position", out var pStr) && long.TryParse(pStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long pm) ? Math.Max(0, pm) : 0;
                long durMs = mpcVars.TryGetValue("duration", out var dStr) && long.TryParse(dStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long dm) ? Math.Max(0, dm) : 0;
                int stateCode = mpcVars.TryGetValue("state", out var sStr) && int.TryParse(sStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sc) ? sc : 0;
                double vol = mpcVars.TryGetValue("volumelevel", out var vStr) && double.TryParse(vStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double vl) ? Math.Clamp(vl, 0, 100) : 100;

                double timePosSec = posMs / 1000.0;
                double durationSec = durMs / 1000.0;
                UpdateLivePlayerResumeProgress(filepath, timePosSec, durationSec);

                string stateLabel = stateCode == 2 ? "playing" : (stateCode == 1 ? "paused" : "stopped");
                bool paused = stateCode == 1;
                double pct = durationSec > 1 ? Math.Round(Math.Clamp(timePosSec * 100.0 / durationSec, 0, 100), 1) : 0;

                return new
                {
                    ok = true,
                    active = true,
                    player = "mpc-hc",
                    state = stateLabel,
                    paused,
                    filename = Path.GetFileName(filepath),
                    path = filepath,
                    timePosSec = Math.Round(timePosSec, 2),
                    durationSec = Math.Round(durationSec, 2),
                    progressPct = pct,
                    positionFormatted = FormatMsToTimestamp(posMs),
                    durationFormatted = FormatMsToTimestamp(durMs),
                    volume = vol,
                    subDelaySec = 0.0,
                    audioDelaySec = 0.0,
                    droppedFrames = 0L,
                    glslShaders = Array.Empty<string>(),
                    shaderPreset = "mpcvr",
                    audioTracks = Array.Empty<object>(),
                    subtitleTracks = Array.Empty<object>(),
                    trackList = Array.Empty<object>()
                };
            }
        }

        // 3) VLC (http://127.0.0.1:8080/requests/status.json, 600 ms timeout)
        if (procSnap.IsRunning("vlc"))
        {
            var vlcJson = await SendVlcHttpRequestAsync("", timeoutMs: 600);
            if (vlcJson != null)
            {
                double timeSec = Math.Max(0, ReadNodeDouble(vlcJson["time"]));
                double lenSec = Math.Max(0, ReadNodeDouble(vlcJson["length"]));
                string vlcState = (vlcJson["state"]?.ToString() ?? "stopped").ToLowerInvariant();
                double rawVol = ReadNodeDouble(vlcJson["volume"], 256);
                double volPct = Math.Round(Math.Clamp(rawVol * 100.0 / 256.0, 0, 125), 0);
                double subDelay = ReadNodeDouble(vlcJson["subtitledelay"]);
                double audDelay = ReadNodeDouble(vlcJson["audiodelay"]);
                string vlcFile = vlcJson["information"]?["category"]?["meta"]?["filename"]?.ToString() ?? "";
                double pct = lenSec > 1 ? Math.Round(Math.Clamp(timeSec * 100.0 / lenSec, 0, 100), 1) : 0;

                return new
                {
                    ok = true,
                    active = true,
                    player = "vlc",
                    state = vlcState,
                    paused = vlcState == "paused",
                    filename = vlcFile,
                    path = vlcFile,
                    timePosSec = Math.Round(timeSec, 2),
                    durationSec = Math.Round(lenSec, 2),
                    progressPct = pct,
                    positionFormatted = FormatMsToTimestamp((long)Math.Round(timeSec * 1000.0)),
                    durationFormatted = FormatMsToTimestamp((long)Math.Round(lenSec * 1000.0)),
                    volume = volPct,
                    subDelaySec = Math.Round(subDelay, 3),
                    audioDelaySec = Math.Round(audDelay, 3),
                    droppedFrames = 0L,
                    glslShaders = Array.Empty<string>(),
                    shaderPreset = "none",
                    audioTracks = Array.Empty<object>(),
                    subtitleTracks = Array.Empty<object>(),
                    trackList = Array.Empty<object>()
                };
            }
        }

        return new
        {
            ok = true,
            active = false,
            player = "none",
            state = "idle",
            paused = false,
            filename = "",
            path = "",
            timePosSec = 0.0,
            durationSec = 0.0,
            progressPct = 0.0,
            positionFormatted = "",
            durationFormatted = "",
            volume = 100.0,
            subDelaySec = 0.0,
            audioDelaySec = 0.0,
            droppedFrames = 0L,
            glslShaders = Array.Empty<string>(),
            shaderPreset = "none",
            audioTracks = Array.Empty<object>(),
            subtitleTracks = Array.Empty<object>(),
            trackList = Array.Empty<object>()
        };
    }

    public async Task<object> ControlLiveSoloCinemaPlayerAsync(string command, string? value = null)
    {
        string cmd = (command ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(cmd))
            return new { ok = false, message = "Missing live cinema player command." };

        string val = (value ?? "").Trim();
        double.TryParse(val.TrimStart('+'), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedNum);
        if (val.StartsWith('-'))
            double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedNum);

        // 1) Try Solo mpv pipe first
        bool mpvPipeProbe = false;
        try
        {
            await using var probePipe = new NamedPipeClientStream(".", "ucc-mpv", PipeDirection.Out, PipeOptions.Asynchronous);
            using var pCts = new CancellationTokenSource(220);
            await probePipe.ConnectAsync(220, pCts.Token);
            mpvPipeProbe = true;
        }
        catch { }

        if (mpvPipeProbe)
        {
            var mpvCmds = new List<object[]>();
            switch (cmd)
            {
                case "toggle_pause":
                    mpvCmds.Add(new object[] { "cycle", "pause" });
                    break;
                case "play":
                    mpvCmds.Add(new object[] { "set_property", "pause", false });
                    break;
                case "pause":
                    mpvCmds.Add(new object[] { "set_property", "pause", true });
                    break;
                case "seek":
                    mpvCmds.Add(new object[] { "seek", Math.Max(0, parsedNum), "absolute" });
                    break;
                case "seek_relative":
                {
                    double delta = string.IsNullOrEmpty(val) ? 10.0 : parsedNum;
                    mpvCmds.Add(new object[] { "seek", delta, "relative" });
                    break;
                }
                case "set_volume":
                    mpvCmds.Add(new object[] { "set_property", "volume", Math.Clamp(parsedNum, 0, 130) });
                    break;
                case "set_aid":
                {
                    if (string.IsNullOrEmpty(val) || val.Equals("cycle", StringComparison.OrdinalIgnoreCase) || val.Equals("next", StringComparison.OrdinalIgnoreCase))
                        mpvCmds.Add(new object[] { "cycle", "aid" });
                    else if (val is "no" or "off" or "false" or "-1")
                        mpvCmds.Add(new object[] { "set_property", "aid", "no" });
                    else if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int aid))
                        mpvCmds.Add(new object[] { "set_property", "aid", aid });
                    else
                        mpvCmds.Add(new object[] { "set_property", "aid", val });
                    break;
                }
                case "set_sid":
                {
                    if (string.IsNullOrEmpty(val) || val.Equals("cycle", StringComparison.OrdinalIgnoreCase) || val.Equals("next", StringComparison.OrdinalIgnoreCase))
                        mpvCmds.Add(new object[] { "cycle", "sid" });
                    else if (val is "no" or "off" or "false" or "-1")
                        mpvCmds.Add(new object[] { "set_property", "sid", "no" });
                    else if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sid))
                        mpvCmds.Add(new object[] { "set_property", "sid", sid });
                    else
                        mpvCmds.Add(new object[] { "set_property", "sid", val });
                    break;
                }
                case "nudge_sub_delay":
                {
                    double delta = string.IsNullOrEmpty(val) ? 0.1 : parsedNum;
                    mpvCmds.Add(new object[] { "add", "sub-delay", delta });
                    break;
                }
                case "nudge_audio_delay":
                {
                    double delta = string.IsNullOrEmpty(val) ? 0.05 : parsedNum;
                    mpvCmds.Add(new object[] { "add", "audio-delay", delta });
                    break;
                }
                case "shader_preset":
                {
                    var shaderArr = ResolveMpvShaderListForPreset(val);
                    mpvCmds.Add(new object[] { "set_property", "glsl-shaders", shaderArr });
                    string label = shaderArr.Length == 0 ? "Clean (Shaders OFF)" : $"Neural Shader Preset: {val.ToUpperInvariant()}";
                    mpvCmds.Add(new object[] { "show-text", label, 1800 });
                    break;
                }
                case "quit":
                    mpvCmds.Add(new object[] { "write-watch-later-config" });
                    mpvCmds.Add(new object[] { "quit" });
                    break;
                default:
                    return new { ok = false, player = "mpv", message = $"Unsupported live player command: '{command}'." };
            }

            var (sentOk, errMsg) = await SendMpvIpcCommandsAsync(mpvCmds, timeoutMs: 450);
            return new
            {
                ok = sentOk,
                player = "mpv",
                command = cmd,
                value = val,
                message = sentOk ? $"Sent '{cmd}' to Solo mpv." : $"mpv IPC error: {errMsg}"
            };
        }

        var procSnap = ActiveProcessSnapshotService.Shared.GetSnapshot();

        // 2) MPC-HC (:13579/command.html?wm_command=...)
        if (procSnap.IsRunning("mpc-hc64") || procSnap.IsRunning("mpc-hc"))
        {
            if (cmd == "shader_preset")
            {
                return new
                {
                    ok = false,
                    player = "mpc-hc",
                    command = cmd,
                    message = "Live GLSL shader presets apply to Solo mpv (MPC-HC uses MPC Video Renderer settings)."
                };
            }

            string query;
            switch (cmd)
            {
                case "toggle_pause":
                    query = "wm_command=889";
                    break;
                case "play":
                    query = "wm_command=887";
                    break;
                case "pause":
                    query = "wm_command=888";
                    break;
                case "seek":
                {
                    var ts = TimeSpan.FromSeconds(Math.Max(0, parsedNum));
                    string posStr = $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
                    query = $"wm_command=-1&position={Uri.EscapeDataString(posStr)}";
                    break;
                }
                case "seek_relative":
                {
                    double delta = string.IsNullOrEmpty(val) ? 10.0 : parsedNum;
                    var curVars = await ProbeMpcHcVariablesAsync(timeoutMs: 450);
                    if (curVars != null
                        && curVars.TryGetValue("position", out var pStr)
                        && long.TryParse(pStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long curMs))
                    {
                        long durMs = curVars.TryGetValue("duration", out var dStr) && long.TryParse(dStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long dm) && dm > 0
                            ? dm : long.MaxValue;
                        long targetMs = Math.Clamp(curMs + (long)Math.Round(delta * 1000.0), 0, durMs);
                        var ts = TimeSpan.FromMilliseconds(targetMs);
                        string posStr = $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
                        query = $"wm_command=-1&position={Uri.EscapeDataString(posStr)}";
                    }
                    else
                    {
                        query = delta >= 0 ? "wm_command=901" : "wm_command=900";
                    }
                    break;
                }
                case "set_volume":
                    query = $"wm_command=-2&volume={(int)Math.Round(Math.Clamp(parsedNum, 0, 100))}";
                    break;
                case "set_aid":
                    query = "wm_command=952";
                    break;
                case "set_sid":
                    query = (val is "off" or "no" or "false" or "-1") ? "wm_command=956" : "wm_command=954";
                    break;
                case "nudge_sub_delay":
                    query = (string.IsNullOrEmpty(val) || parsedNum >= 0) ? "wm_command=24000" : "wm_command=24001";
                    break;
                case "nudge_audio_delay":
                    query = (string.IsNullOrEmpty(val) || parsedNum >= 0) ? "wm_command=905" : "wm_command=906";
                    break;
                case "quit":
                    query = "wm_command=816";
                    break;
                default:
                    return new { ok = false, player = "mpc-hc", message = $"Unsupported MPC-HC command: '{command}'." };
            }

            try
            {
                using var cts = new CancellationTokenSource(600);
                using var resp = await LocalLoopbackHttp.GetAsync($"http://127.0.0.1:13579/command.html?{query}", cts.Token);
                return new
                {
                    ok = resp.IsSuccessStatusCode,
                    player = "mpc-hc",
                    command = cmd,
                    value = val,
                    message = resp.IsSuccessStatusCode
                        ? $"Sent '{cmd}' to MPC-HC (:13579)."
                        : $"MPC-HC web server returned HTTP {(int)resp.StatusCode}."
                };
            }
            catch (Exception ex)
            {
                return new
                {
                    ok = false,
                    player = "mpc-hc",
                    command = cmd,
                    message = $"MPC-HC loopback API (:13579) did not respond: {ex.Message}"
                };
            }
        }

        // 3) VLC (:8080/requests/status.json?command=...)
        if (procSnap.IsRunning("vlc"))
        {
            if (cmd == "shader_preset")
            {
                return new
                {
                    ok = false,
                    player = "vlc",
                    command = cmd,
                    message = "Live GLSL shader presets require Solo mpv."
                };
            }

            if (cmd == "quit")
            {
                int closed = 0;
                foreach (var p in Process.GetProcessesByName("vlc"))
                {
                    try
                    {
                        if (!p.CloseMainWindow()) p.Kill();
                        closed++;
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
                return new { ok = closed > 0, player = "vlc", command = cmd, message = closed > 0 ? "Closed VLC." : "Could not close VLC." };
            }

            string vlcQuery;
            switch (cmd)
            {
                case "toggle_pause":
                    vlcQuery = "command=pl_pause";
                    break;
                case "play":
                    vlcQuery = "command=pl_forceresume";
                    break;
                case "pause":
                    vlcQuery = "command=pl_forcepause";
                    break;
                case "seek":
                    vlcQuery = $"command=seek&val={(int)Math.Round(Math.Max(0, parsedNum))}";
                    break;
                case "seek_relative":
                {
                    int deltaSec = (int)Math.Round(string.IsNullOrEmpty(val) ? 10.0 : parsedNum);
                    string rel = deltaSec >= 0 ? $"+{deltaSec}" : deltaSec.ToString(CultureInfo.InvariantCulture);
                    vlcQuery = $"command=seek&val={Uri.EscapeDataString(rel)}";
                    break;
                }
                case "set_volume":
                {
                    int vlcVol = (int)Math.Round(Math.Clamp(parsedNum, 0, 125) * 256.0 / 100.0);
                    vlcQuery = $"command=volume&val={vlcVol}";
                    break;
                }
                case "set_aid":
                {
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int aid))
                        return new { ok = false, player = "vlc", command = cmd, message = "VLC requires an integer audio track ID." };
                    vlcQuery = $"command=audio_track&val={aid}";
                    break;
                }
                case "set_sid":
                {
                    int sid = (val is "off" or "no" or "false" or "-1") ? -1
                        : (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) ? s : -1);
                    vlcQuery = $"command=subtitle_track&val={sid}";
                    break;
                }
                case "nudge_sub_delay":
                {
                    var cur = await SendVlcHttpRequestAsync("", timeoutMs: 450);
                    double curDelay = ReadNodeDouble(cur?["subtitledelay"]);
                    double nextDelay = curDelay + (string.IsNullOrEmpty(val) ? 0.1 : parsedNum);
                    vlcQuery = $"command=subdelay&val={nextDelay.ToString("0.###", CultureInfo.InvariantCulture)}";
                    break;
                }
                case "nudge_audio_delay":
                {
                    var cur = await SendVlcHttpRequestAsync("", timeoutMs: 450);
                    double curDelay = ReadNodeDouble(cur?["audiodelay"]);
                    double nextDelay = curDelay + (string.IsNullOrEmpty(val) ? 0.05 : parsedNum);
                    vlcQuery = $"command=audiodelay&val={nextDelay.ToString("0.###", CultureInfo.InvariantCulture)}";
                    break;
                }
                default:
                    return new { ok = false, player = "vlc", message = $"Unsupported VLC command: '{command}'." };
            }

            var vlcRes = await SendVlcHttpRequestAsync(vlcQuery, timeoutMs: 600);
            return new
            {
                ok = vlcRes != null,
                player = "vlc",
                command = cmd,
                value = val,
                message = vlcRes != null
                    ? $"Sent '{cmd}' to VLC (:8080)."
                    : "VLC HTTP interface (:8080) did not respond — launch VLC via UCC or enable VLC Lua HTTP interface."
            };
        }

        return new
        {
            ok = false,
            player = "none",
            command = cmd,
            message = "No active Solo Cinema player detected (mpv, MPC-HC, or VLC is not currently running)."
        };
    }

    // =========================================================================
    // TOOL #26: KODI WINGET PATH RESOLVER & JSON-RPC 2-WAY WATCHED/RESUME SYNC
    // =========================================================================

    private static string? ResolveKodiExePath()
    {
        string?[] candidates =
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"Kodi\kodi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kodi", "kodi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Kodi", "kodi.exe"),
            PcProfileManager.FindOnLivePath("kodi.exe"),
            UniversalPlatformResolver.ResolveToolExe("kodi")
        };
        return candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
    }

    private static string NormalizeKodiBaseUrl(string? kodiBaseUrl)
    {
        string url = string.IsNullOrWhiteSpace(kodiBaseUrl) ? "http://127.0.0.1:8080" : kodiBaseUrl.Trim();
        url = url.TrimEnd('/');
        if (url.EndsWith("/jsonrpc", StringComparison.OrdinalIgnoreCase))
            url = url[..^8];
        return url;
    }

    private static async Task<(bool Ok, JsonObject? Root, string Error)> PostKodiJsonRpcAsync(string baseUrl, string method, object? rpcParams = null, int timeoutMs = 4500)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            string bodyJson = rpcParams == null
                ? JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method })
                : JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = rpcParams });

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/jsonrpc")
            {
                Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
            };
            using var resp = await LocalLoopbackHttp.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
                return (false, null, $"HTTP {(int)resp.StatusCode}");
            string raw = await resp.Content.ReadAsStringAsync(cts.Token);
            var root = JsonNode.Parse(raw) as JsonObject;
            if (root?["error"] != null)
                return (false, root, root["error"]!.ToJsonString());
            return (true, root, "");
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    private Dictionary<string, FilmEntry> BuildImdbToFilmMap(IReadOnlyList<FilmEntry> films)
    {
        var byId = films.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var cacheFile in new[] { "cinema-imdb-db.json", "film-imdb-cache.json" })
        {
            try
            {
                string path = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", cacheFile);
                string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(path);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var obj = JsonNode.Parse(raw) as JsonObject;
                if (obj == null) continue;
                foreach (var kv in obj)
                {
                    if (!byId.TryGetValue(kv.Key, out var film)) continue;
                    string tt = kv.Value?["imdbId"]?.GetValue<string>() ?? "";
                    if (Regex.IsMatch(tt, @"^tt\d{5,}$") && !map.ContainsKey(tt))
                        map[tt] = film;
                }
            }
            catch { }
        }
        return map;
    }

    private static FilmEntry? MatchExternalMovieToUccFilm(
        string? rawFilePath,
        string? imdbId,
        string? title,
        string? year,
        Dictionary<string, FilmEntry> byNormPath,
        Dictionary<string, FilmEntry> byLeafName,
        Dictionary<string, FilmEntry> byImdb,
        Dictionary<string, FilmEntry> byBaseKey)
    {
        if (!string.IsNullOrWhiteSpace(rawFilePath))
        {
            string cleanFile = rawFilePath.Trim();
            if (cleanFile.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try { cleanFile = new Uri(cleanFile).LocalPath; } catch { }
            }
            string norm = NormalizeCatalogJunctionPath(cleanFile).ToLowerInvariant();
            if (byNormPath.TryGetValue(norm, out var hitPath))
                return hitPath;
            string leaf = Path.GetFileName(cleanFile.Replace('/', '\\'));
            if (!string.IsNullOrEmpty(leaf) && byLeafName.TryGetValue(leaf, out var hitLeaf))
                return hitLeaf;
        }

        if (!string.IsNullOrWhiteSpace(imdbId) && byImdb.TryGetValue(imdbId.Trim(), out var hitImdb))
            return hitImdb;

        if (!string.IsNullOrWhiteSpace(title))
        {
            string keyWithYear = NormalizeBaseFilmKey(title, year ?? "");
            if (!string.IsNullOrEmpty(keyWithYear) && byBaseKey.TryGetValue(keyWithYear, out var hitKey))
                return hitKey;
            string keyTitleOnly = NormalizeBaseFilmKey(title, "");
            if (!string.IsNullOrEmpty(keyTitleOnly) && byBaseKey.TryGetValue(keyTitleOnly, out var hitTitleOnly))
                return hitTitleOnly;
        }

        return null;
    }

    private static bool ApplyExternalEpisodeSync(
        TvSeriesService? tvSvc,
        string? filePath,
        string? showTitle,
        int season,
        int episode,
        bool watched,
        double resumePosSec,
        double totalSec)
    {
        long nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        double pct = watched ? 100.0 : (totalSec > 30 ? Math.Clamp(resumePosSec * 100.0 / totalSec, 0, 100) : 0);

        if (tvSvc != null && !string.IsNullOrWhiteSpace(filePath))
        {
            if (tvSvc.ApplyEpisodeTelemetry(filePath, resumePosSec, totalSec, pct, watched, nowTs))
                return true;
        }

        if (string.IsNullOrWhiteSpace(showTitle) || season <= 0 || episode <= 0)
            return false;

        string epCode = $"S{season:D2}E{episode:D2}";
        string wantShowKey = Regex.Replace(showTitle.ToLowerInvariant(), @"[^a-z0-9]", "");
        if (string.IsNullOrEmpty(wantShowKey)) return false;

        if (tvSvc != null)
        {
            var matched = tvSvc.GetRawSeriesSnapshot()
                .FirstOrDefault(s => Regex.Replace((s.Title ?? "").ToLowerInvariant(), @"[^a-z0-9]", "") == wantShowKey);
            if (matched != null)
            {
                if (watched && !matched.WatchedEpisodes.Contains(epCode))
                {
                    using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
                    {
                        id = matched.Id,
                        toggleEpisode = epCode,
                        episodeWatched = true
                    }));
                    tvSvc.AddOrUpdateTrackedSeries(doc.RootElement);
                    return true;
                }
                if (!watched && resumePosSec > 60 && !matched.WatchedEpisodes.Contains(epCode))
                {
                    string fmt = FormatMsToTimestamp((long)Math.Round(resumePosSec * 1000.0));
                    using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
                    {
                        id = matched.Id,
                        watchStatus = "in_progress",
                        lastWatchedEp = epCode,
                        resumeAt = fmt
                    }));
                    tvSvc.AddOrUpdateTrackedSeries(doc.RootElement);
                    return true;
                }
            }
            return false;
        }

        // Fallback direct tracker update when TvSeriesService instance was not supplied
        try
        {
            string trackerPath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tv-series-tracker.json");
            if (!File.Exists(trackerPath)) return false;
            var list = AtomicJsonStore.ReadJsonOrDefault(trackerPath, null, () => new List<TrackedTvSeries>());
            var target = list.FirstOrDefault(s => Regex.Replace((s.Title ?? "").ToLowerInvariant(), @"[^a-z0-9]", "") == wantShowKey);
            if (target == null) return false;

            bool changed = false;
            if (watched)
            {
                if (target.WatchedEpisodes.Add(epCode))
                {
                    target.LastWatchedEp = epCode;
                    target.LastWatchedTs = Math.Max(target.LastWatchedTs, nowTs);
                    target.LastWatched = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    if (target.TotalEpisodes > 0 && target.WatchedEpisodes.Count >= target.TotalEpisodes)
                        target.WatchStatus = "finished";
                    else if (target.WatchStatus == "unstarted")
                        target.WatchStatus = "in_progress";
                    changed = true;
                }
            }
            else if (resumePosSec > 60 && !target.WatchedEpisodes.Contains(epCode))
            {
                target.LastWatchedEp = epCode;
                target.ResumeAt = FormatMsToTimestamp((long)Math.Round(resumePosSec * 1000.0));
                if (target.WatchStatus == "unstarted") target.WatchStatus = "in_progress";
                target.LastWatchedTs = Math.Max(target.LastWatchedTs, nowTs);
                target.LastWatched = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                changed = true;
            }

            if (changed)
                AtomicJsonStore.WriteJson(trackerPath, list, UccJson.Indented);
            return changed;
        }
        catch
        {
            return false;
        }
    }

    public async Task<object> TriggerKodiLibraryScanAsync(string? kodiBaseUrl = null)
    {
        string baseUrl = NormalizeKodiBaseUrl(kodiBaseUrl);
        var (ok, root, err) = await PostKodiJsonRpcAsync(baseUrl, "VideoLibrary.Scan", rpcParams: null, timeoutMs: 4000);
        if (!ok)
        {
            return new
            {
                ok = false,
                kodiUrl = baseUrl,
                message = $"Could not reach Kodi JSON-RPC at {baseUrl}/jsonrpc ({err}). Enable 'Allow remote control via HTTP' in Kodi Settings → Services → Control."
            };
        }

        _runner.Log("Kodi Sync", $"Triggered Kodi VideoLibrary.Scan via {baseUrl}/jsonrpc");
        return new
        {
            ok = true,
            kodiUrl = baseUrl,
            result = root?["result"]?.ToString() ?? "OK",
            message = $"Triggered Kodi VideoLibrary.Scan ({baseUrl})!"
        };
    }

    public async Task<object> SyncKodiTwoWayWatchedStateAsync(string? kodiBaseUrl = null, TvSeriesService? tvSvc = null)
    {
        string baseUrl = NormalizeKodiBaseUrl(kodiBaseUrl);
        var moviesRpc = await PostKodiJsonRpcAsync(
            baseUrl,
            "VideoLibrary.GetMovies",
            new { properties = new[] { "title", "year", "playcount", "resume", "file", "imdbnumber" } },
            timeoutMs: 6000);

        if (!moviesRpc.Ok)
        {
            return new
            {
                ok = false,
                kodiUrl = baseUrl,
                message = $"Kodi JSON-RPC unreachable at {baseUrl}/jsonrpc ({moviesRpc.Error}). Ensure Kodi is open with HTTP Remote Control enabled on port 8080."
            };
        }

        var episodesRpc = await PostKodiJsonRpcAsync(
            baseUrl,
            "VideoLibrary.GetEpisodes",
            new { properties = new[] { "showtitle", "season", "episode", "playcount", "resume", "file" } },
            timeoutMs: 6000);

        var films = GetFilms(false, false, true);
        var byNorm = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
        var byLeaf = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
        var byBaseKey = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in films)
        {
            byNorm[NormalizeCatalogJunctionPath(f.FilePath).ToLowerInvariant()] = f;
            string lf = Path.GetFileName(f.FilePath);
            if (!string.IsNullOrEmpty(lf) && !byLeaf.ContainsKey(lf)) byLeaf[lf] = f;
            string kYr = NormalizeBaseFilmKey(f.Title, f.Year);
            if (!string.IsNullOrEmpty(kYr) && !byBaseKey.ContainsKey(kYr)) byBaseKey[kYr] = f;
            string kTitle = NormalizeBaseFilmKey(f.Title, "");
            if (!string.IsNullOrEmpty(kTitle) && !byBaseKey.ContainsKey(kTitle)) byBaseKey[kTitle] = f;
        }
        var byImdb = BuildImdbToFilmMap(films);

        var st = LoadCinemaUserState();
        bool stChanged = false;
        int pulledMoviesWatched = 0;
        int pulledMoviesResumed = 0;
        int pushedMoviesToKodi = 0;
        int pulledEpisodesUpdated = 0;
        long nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (moviesRpc.Root?["result"]?["movies"] is JsonArray kodiMovies)
        {
            foreach (var km in kodiMovies.OfType<JsonObject>())
            {
                int movieId = ReadNodeInt(km["movieid"]);
                string title = km["title"]?.ToString() ?? "";
                string year = km["year"]?.ToString() ?? "";
                int playCount = ReadNodeInt(km["playcount"]);
                string file = km["file"]?.ToString() ?? "";
                string imdb = km["imdbnumber"]?.ToString() ?? "";
                double resumePos = ReadNodeDouble(km["resume"]?["position"]);
                double resumeTot = ReadNodeDouble(km["resume"]?["total"]);

                var uccFilm = MatchExternalMovieToUccFilm(file, imdb, title, year, byNorm, byLeaf, byImdb, byBaseKey);
                if (uccFilm == null) continue;

                bool uccFinished = st.Watched.Contains(uccFilm.Id) || ResolveWatchStatus(st, uccFilm.Id) == "finished";
                if (playCount > 0)
                {
                    if (!uccFinished)
                    {
                        st.Watched.Add(uccFilm.Id);
                        st.WatchStatus[uccFilm.Id] = "finished";
                        st.ResumeAt.Remove(uccFilm.Id);
                        st.ProgressPct[uccFilm.Id] = 100;
                        if (!st.LastWatchedTs.ContainsKey(uccFilm.Id))
                            st.LastWatchedTs[uccFilm.Id] = nowTs;
                        stChanged = true;
                        pulledMoviesWatched++;
                    }
                }
                else if (uccFinished && movieId > 0)
                {
                    var pushRes = await PostKodiJsonRpcAsync(
                        baseUrl,
                        "VideoLibrary.SetMovieDetails",
                        new { movieid = movieId, playcount = 1 },
                        timeoutMs: 3000);
                    if (pushRes.Ok) pushedMoviesToKodi++;
                }
                else if (resumePos > 60 && !uccFinished)
                {
                    string fmt = FormatMsToTimestamp((long)Math.Round(resumePos * 1000.0));
                    if (!string.IsNullOrEmpty(fmt))
                    {
                        st.WatchStatus[uccFilm.Id] = "in_progress";
                        st.ResumeAt[uccFilm.Id] = fmt;
                        if (resumeTot > 60)
                            st.ProgressPct[uccFilm.Id] = Math.Round(Math.Clamp(resumePos * 100.0 / resumeTot, 1.0, 99.0), 1);
                        if (!st.LastWatchedTs.ContainsKey(uccFilm.Id))
                            st.LastWatchedTs[uccFilm.Id] = nowTs;
                        stChanged = true;
                        pulledMoviesResumed++;
                    }
                }
            }
        }

        if (episodesRpc.Ok && episodesRpc.Root?["result"]?["episodes"] is JsonArray kodiEps)
        {
            foreach (var ke in kodiEps.OfType<JsonObject>())
            {
                string showTitle = ke["showtitle"]?.ToString() ?? "";
                int season = ReadNodeInt(ke["season"]);
                int episode = ReadNodeInt(ke["episode"]);
                int playCount = ReadNodeInt(ke["playcount"]);
                string file = ke["file"]?.ToString() ?? "";
                double resumePos = ReadNodeDouble(ke["resume"]?["position"]);
                double resumeTot = ReadNodeDouble(ke["resume"]?["total"]);

                if (playCount > 0 || resumePos > 60)
                {
                    if (ApplyExternalEpisodeSync(tvSvc, file, showTitle, season, episode, playCount > 0, resumePos, resumeTot))
                        pulledEpisodesUpdated++;
                }
            }
        }

        if (stChanged)
        {
            SaveCinemaUserState(st);
            FilmsCacheInvalidated?.Invoke();
            _coupleTaste?.Recompute();
        }

        string summary = $"Kodi 2-Way Sync complete: {pulledMoviesWatched} watched + {pulledMoviesResumed} resumed movie(s) & {pulledEpisodesUpdated} episode(s) pulled into UCC, {pushedMoviesToKodi} watched movie(s) pushed to Kodi.";
        _runner.Log("Kodi Sync", summary);
        return new
        {
            ok = true,
            kodiUrl = baseUrl,
            pulledMoviesWatched,
            pulledMoviesResumed,
            pulledEpisodesUpdated,
            pushedMoviesToKodi,
            message = summary
        };
    }

    // =========================================================================
    // TOOL #27: JELLYFIN WINGET SUPPORT, 2-WAY REST SYNC & ACTIVE STREAM GUARD
    // =========================================================================

    private string JellyfinBridgeConfigPath =>
        Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "jellyfin-bridge.json");

    private JellyfinBridgeConfig LoadJellyfinBridgeConfig() =>
        AtomicJsonStore.ReadJsonOrDefault(JellyfinBridgeConfigPath, UccJson.WebIndented, () => new JellyfinBridgeConfig());

    private void SaveJellyfinBridgeConfig(JellyfinBridgeConfig cfg) =>
        AtomicJsonStore.WriteJson(JellyfinBridgeConfigPath, cfg, UccJson.WebIndented);

    private string ResolveEffectiveJellyfinUrl(JellyfinBridgeConfig cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.ServerUrl))
            return cfg.ServerUrl.Trim().TrimEnd('/');
        string? customUrl = _userCustom?.GetRawStateSnapshot().Endpoints?.MediaServerUrl;
        if (!string.IsNullOrWhiteSpace(customUrl))
            return customUrl.Trim().TrimEnd('/');
        return "http://127.0.0.1:8096";
    }

    private static string? ResolveJellyfinExePath()
    {
        string?[] candidates =
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"JellyfinServer\jellyfin\jellyfin.exe"),
            Path.Combine(ProcessRunner.GameToolsDir, @"JellyfinServer\jellyfin.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Jellyfin", "Server", "jellyfin.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Jellyfin", "Server", "jellyfin.exe"),
            PcProfileManager.FindOnLivePath("jellyfin.exe"),
            UniversalPlatformResolver.ResolveToolExe("jellyfin")
        };
        return candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
    }

    private async Task<object> StartWinGetOrPortableJellyfinAsync(string serverName)
    {
        if (ActiveProcessSnapshotService.Shared.GetSnapshot().IsRunning("jellyfin"))
            return new { ok = true, alreadyRunning = true, message = $"{serverName} Server is already running." };

        // 1) Try starting JellyfinServer Windows service if registered and accessible
        bool serviceStarted = await Task.Run(() =>
        {
            try
            {
                using var sc = new ServiceController("JellyfinServer");
                if (sc.Status == ServiceControllerStatus.Running) return true;
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(8));
                return sc.Status == ServiceControllerStatus.Running;
            }
            catch
            {
                return false;
            }
        });

        if (serviceStarted)
        {
            _runner.Log("Jellyfin", $"Started {serverName} Windows Service (JellyfinServer).");
            return new { ok = true, mode = "service", message = $"Started {serverName} Windows Service (JellyfinServer)!" };
        }

        // 2) Launch WinGet / ProgramFiles\Jellyfin\Server\jellyfin.exe with user-writable --datadir
        string? jfExe = ResolveJellyfinExePath();
        if (string.IsNullOrWhiteSpace(jfExe) || !File.Exists(jfExe))
        {
            return new
            {
                ok = false,
                message = $"{serverName} (jellyfin.exe) is not installed yet — install 'Jellyfin Server' in System, Setup & Help → Companion Setup Hub."
            };
        }

        string progDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Jellyfin", "Server");
        string userDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "jellyfin");
        string dataDir = userDataDir;
        if (Directory.Exists(progDataDir))
        {
            try
            {
                string probe = Path.Combine(progDataDir, ".ucc_probe");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                dataDir = progDataDir;
            }
            catch
            {
                dataDir = userDataDir;
            }
        }
        Directory.CreateDirectory(dataDir);

        _runner.LaunchDetached(jfExe, $"--datadir \"{dataDir}\"");
        _runner.Log("Jellyfin", $"Launched {jfExe} (--datadir \"{dataDir}\").");
        return new
        {
            ok = true,
            mode = "process",
            exePath = jfExe,
            dataDir,
            message = $"Launched {serverName} Server ({jfExe})!"
        };
    }

    private async Task<object> StopWinGetOrPortableJellyfinAsync(string serverName)
    {
        bool stoppedService = await Task.Run(() =>
        {
            try
            {
                using var sc = new ServiceController("JellyfinServer");
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                    return true;
                }
            }
            catch { }
            return false;
        });

        int killedProcs = 0;
        foreach (var p in Process.GetProcessesByName("jellyfin"))
        {
            try
            {
                if (!p.CloseMainWindow())
                    p.Kill(entireProcessTree: true);
                killedProcs++;
            }
            catch { }
            finally { try { p.Dispose(); } catch { } }
        }

        bool anyStopped = stoppedService || killedProcs > 0 || !ActiveProcessSnapshotService.Shared.GetSnapshot(maxAgeMs: 0).IsRunning("jellyfin");
        _runner.Log("Jellyfin", $"Stopped {serverName} Server (service={stoppedService}, procs={killedProcs}).");
        return new
        {
            ok = anyStopped,
            stoppedService,
            stoppedProcesses = killedProcs,
            message = anyStopped
                ? $"Stopped {serverName} Server."
                : $"{serverName} is running as an elevated Windows Service — stop 'JellyfinServer' in Windows Services if needed."
        };
    }

    public object ConfigureJellyfinBridge(
        string? serverUrl,
        string? apiKey,
        bool? autoRefreshOnDownload = null,
        bool? activeStreamGuard = null)
    {
        var cfg = LoadJellyfinBridgeConfig();
        if (serverUrl != null)
        {
            string cleanUrl = serverUrl.Trim().TrimEnd('/');
            cfg.ServerUrl = string.IsNullOrWhiteSpace(cleanUrl) ? "http://127.0.0.1:8096" : cleanUrl;
        }
        if (apiKey != null)
            cfg.ApiKey = apiKey.Trim();
        if (autoRefreshOnDownload.HasValue)
            cfg.AutoRefreshOnDownload = autoRefreshOnDownload.Value;
        if (activeStreamGuard.HasValue)
            cfg.ActiveStreamGuard = activeStreamGuard.Value;

        SaveJellyfinBridgeConfig(cfg);
        _runner.Log("Jellyfin Bridge", $"Updated config: url={cfg.ServerUrl}, apiKeySet={!string.IsNullOrEmpty(cfg.ApiKey)}, autoRefresh={cfg.AutoRefreshOnDownload}, streamGuard={cfg.ActiveStreamGuard}");

        return new
        {
            ok = true,
            serverUrl = cfg.ServerUrl,
            hasApiKey = !string.IsNullOrWhiteSpace(cfg.ApiKey),
            autoRefreshOnDownload = cfg.AutoRefreshOnDownload,
            activeStreamGuard = cfg.ActiveStreamGuard,
            message = "Saved Jellyfin Bridge configuration!"
        };
    }

    private async Task<(bool SessionsQueried, bool HasActiveStream, List<object> Streams, string? AuthError)> ProbeJellyfinActiveStreamsInternalAsync(JellyfinBridgeConfig cfg)
    {
        var streams = new List<object>();
        if (string.IsNullOrWhiteSpace(cfg.ApiKey))
            return (false, false, streams, null);

        string baseUrl = ResolveEffectiveJellyfinUrl(cfg);
        try
        {
            using var cts = new CancellationTokenSource(2500);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/Sessions");
            req.Headers.TryAddWithoutValidation("X-Emby-Token", cfg.ApiKey);
            using var resp = await LocalLoopbackHttp.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
                return (false, false, streams, $"HTTP {(int)resp.StatusCode}");

            var arr = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token)) as JsonArray;
            if (arr != null)
            {
                foreach (var s in arr.OfType<JsonObject>())
                {
                    if (s["NowPlayingItem"] is not JsonObject npi) continue;
                    string itemTitle = npi["Name"]?.ToString() ?? "";
                    string seriesName = npi["SeriesName"]?.ToString() ?? "";
                    string displayTitle = !string.IsNullOrWhiteSpace(seriesName) ? $"{seriesName} — {itemTitle}" : itemTitle;
                    string mediaType = npi["Type"]?.ToString() ?? "";
                    string client = s["Client"]?.ToString() ?? "";
                    string deviceName = s["DeviceName"]?.ToString() ?? "";
                    string user = s["UserName"]?.ToString() ?? "";
                    bool isPaused = ReadNodeBool(s["PlayState"]?["IsPaused"]);
                    long posTicks = ReadNodeLong(s["PlayState"]?["PositionTicks"]);
                    long runTicks = ReadNodeLong(npi["RunTimeTicks"]);
                    long posMs = posTicks / 10_000L;
                    var ts = TimeSpan.FromMilliseconds(Math.Max(0, posMs));
                    string playPos = $"{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
                    double pct = runTicks > 0 ? Math.Round(Math.Clamp(posTicks * 100.0 / runTicks, 0, 100), 1) : 0;

                    streams.Add(new
                    {
                        title = displayTitle,
                        itemTitle,
                        seriesName,
                        mediaType,
                        client,
                        deviceName,
                        user,
                        isPaused,
                        playPosition = playPos,
                        positionSec = Math.Round(posTicks / 10_000_000.0, 1),
                        progressPct = pct
                    });
                }
            }
            return (true, streams.Count > 0, streams, null);
        }
        catch (Exception ex)
        {
            return (false, false, streams, ex.Message);
        }
    }

    public async Task<object> GetJellyfinStatusAndSessionsAsync()
    {
        var cfg = LoadJellyfinBridgeConfig();
        string baseUrl = ResolveEffectiveJellyfinUrl(cfg);
        string? jfExe = ResolveJellyfinExePath();
        bool procRunning = ActiveProcessSnapshotService.Shared.GetSnapshot().IsRunning("jellyfin");

        bool reachable = false;
        string serverName = "Jellyfin";
        string version = "";
        string serverId = "";
        bool startupCompleted = false;

        try
        {
            using var cts = new CancellationTokenSource(2200);
            using var resp = await LocalLoopbackHttp.GetAsync($"{baseUrl}/System/Info/Public", cts.Token);
            if (resp.IsSuccessStatusCode)
            {
                reachable = true;
                var info = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token)) as JsonObject;
                serverName = info?["ServerName"]?.GetValue<string>() ?? serverName;
                version = info?["Version"]?.GetValue<string>() ?? "";
                serverId = info?["Id"]?.GetValue<string>() ?? "";
                startupCompleted = info?["StartupWizardCompleted"]?.GetValue<bool>() ?? true;
            }
        }
        catch { }

        bool hasApiKey = !string.IsNullOrWhiteSpace(cfg.ApiKey);
        var sessionInfo = reachable && hasApiKey
            ? await ProbeJellyfinActiveStreamsInternalAsync(cfg)
            : (SessionsQueried: false, HasActiveStream: false, Streams: new List<object>(), AuthError: (string?)null);

        return new
        {
            ok = true,
            installed = !string.IsNullOrEmpty(jfExe),
            exePath = jfExe ?? "",
            running = procRunning || reachable,
            reachable,
            serverUrl = baseUrl,
            serverName,
            version,
            serverId,
            startupWizardCompleted = startupCompleted,
            hasApiKey,
            sessionsAuthenticated = sessionInfo.SessionsQueried,
            authError = sessionInfo.AuthError ?? "",
            autoRefreshOnDownload = cfg.AutoRefreshOnDownload,
            activeStreamGuard = cfg.ActiveStreamGuard,
            hasActiveStream = sessionInfo.HasActiveStream,
            activeStreamGuardActive = cfg.ActiveStreamGuard && sessionInfo.HasActiveStream,
            activeStreamCount = sessionInfo.Streams.Count,
            activeStreams = sessionInfo.Streams,
            message = !reachable
                ? $"Jellyfin is currently offline at {baseUrl}."
                : (sessionInfo.HasActiveStream
                    ? $"{serverName} {version} online — {sessionInfo.Streams.Count} active stream(s) playing."
                    : $"{serverName} {version} online & idle.")
        };
    }

    public async Task<object> TriggerJellyfinLibraryRefreshAsync()
    {
        var cfg = LoadJellyfinBridgeConfig();
        string baseUrl = ResolveEffectiveJellyfinUrl(cfg);
        if (string.IsNullOrWhiteSpace(cfg.ApiKey))
        {
            return new
            {
                ok = false,
                serverUrl = baseUrl,
                message = "Configure a Jellyfin API Key first (Jellyfin Dashboard → Administration → API Keys)."
            };
        }

        try
        {
            using var cts = new CancellationTokenSource(5000);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/Library/Refresh");
            req.Headers.TryAddWithoutValidation("X-Emby-Token", cfg.ApiKey);
            using var resp = await LocalLoopbackHttp.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return new
                {
                    ok = false,
                    serverUrl = baseUrl,
                    statusCode = (int)resp.StatusCode,
                    message = $"Jellyfin /Library/Refresh failed with HTTP {(int)resp.StatusCode} — verify your API key."
                };
            }

            _runner.Log("Jellyfin Bridge", $"Triggered Jellyfin /Library/Refresh on {baseUrl}");
            return new
            {
                ok = true,
                serverUrl = baseUrl,
                message = $"Triggered Jellyfin Library Refresh ({baseUrl})!"
            };
        }
        catch (Exception ex)
        {
            return new
            {
                ok = false,
                serverUrl = baseUrl,
                message = $"Could not reach Jellyfin at {baseUrl}: {ex.Message}"
            };
        }
    }

    public async Task<object> SyncJellyfinTwoWayWatchedStateAsync(TvSeriesService? tvSvc = null)
    {
        var cfg = LoadJellyfinBridgeConfig();
        string baseUrl = ResolveEffectiveJellyfinUrl(cfg);
        if (string.IsNullOrWhiteSpace(cfg.ApiKey))
        {
            return new
            {
                ok = false,
                serverUrl = baseUrl,
                message = "Configure your Jellyfin API Key first to enable 2-Way Watched & Resume Sync."
            };
        }

        try
        {
            // 1) GET /Users -> pick first active user
            string userId = "";
            string userName = "";
            using (var uCts = new CancellationTokenSource(4000))
            using (var uReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/Users"))
            {
                uReq.Headers.TryAddWithoutValidation("X-Emby-Token", cfg.ApiKey);
                using var uResp = await LocalLoopbackHttp.SendAsync(uReq, uCts.Token);
                if (!uResp.IsSuccessStatusCode)
                {
                    return new
                    {
                        ok = false,
                        serverUrl = baseUrl,
                        message = $"Jellyfin GET /Users returned HTTP {(int)uResp.StatusCode} — verify your API key."
                    };
                }

                var usersArr = JsonNode.Parse(await uResp.Content.ReadAsStringAsync(uCts.Token)) as JsonArray;
                var chosenUser = usersArr?.OfType<JsonObject>()
                    .Where(u => !(u["Policy"]?["IsDisabled"]?.GetValue<bool>() ?? false))
                    .OrderByDescending(u => u["LastActivityDate"]?.GetValue<string>() ?? "")
                    .FirstOrDefault()
                    ?? usersArr?.OfType<JsonObject>().FirstOrDefault();

                userId = chosenUser?["Id"]?.GetValue<string>() ?? "";
                userName = chosenUser?["Name"]?.GetValue<string>() ?? "";
            }

            if (string.IsNullOrWhiteSpace(userId))
                return new { ok = false, serverUrl = baseUrl, message = "No active user profile found on Jellyfin Server." };

            // 2) GET /Users/{userId}/Items?Recursive=true&IncludeItemTypes=Movie,Episode&Fields=Path,ProviderIds,UserData
            JsonArray? itemsArr;
            string itemsUrl = $"{baseUrl}/Users/{Uri.EscapeDataString(userId)}/Items?Recursive=true&IncludeItemTypes=Movie,Episode&Fields=Path,ProviderIds,UserData";
            using (var iCts = new CancellationTokenSource(12000))
            using (var iReq = new HttpRequestMessage(HttpMethod.Get, itemsUrl))
            {
                iReq.Headers.TryAddWithoutValidation("X-Emby-Token", cfg.ApiKey);
                using var iResp = await LocalLoopbackHttp.SendAsync(iReq, iCts.Token);
                if (!iResp.IsSuccessStatusCode)
                {
                    return new
                    {
                        ok = false,
                        serverUrl = baseUrl,
                        message = $"Jellyfin GET Items returned HTTP {(int)iResp.StatusCode}."
                    };
                }
                itemsArr = JsonNode.Parse(await iResp.Content.ReadAsStringAsync(iCts.Token))?["Items"] as JsonArray;
            }

            var films = GetFilms(false, false, true);
            var byNorm = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
            var byLeaf = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
            var byBaseKey = new Dictionary<string, FilmEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in films)
            {
                byNorm[NormalizeCatalogJunctionPath(f.FilePath).ToLowerInvariant()] = f;
                string lf = Path.GetFileName(f.FilePath);
                if (!string.IsNullOrEmpty(lf) && !byLeaf.ContainsKey(lf)) byLeaf[lf] = f;
                string kYr = NormalizeBaseFilmKey(f.Title, f.Year);
                if (!string.IsNullOrEmpty(kYr) && !byBaseKey.ContainsKey(kYr)) byBaseKey[kYr] = f;
                string kTitle = NormalizeBaseFilmKey(f.Title, "");
                if (!string.IsNullOrEmpty(kTitle) && !byBaseKey.ContainsKey(kTitle)) byBaseKey[kTitle] = f;
            }
            var byImdb = BuildImdbToFilmMap(films);

            var st = LoadCinemaUserState();
            bool stChanged = false;
            int pulledMoviesWatched = 0;
            int pulledMoviesResumed = 0;
            int pushedMoviesToJellyfin = 0;
            int pulledEpisodesUpdated = 0;
            long nowTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            if (itemsArr != null)
            {
                foreach (var item in itemsArr.OfType<JsonObject>())
                {
                    string itemId = item["Id"]?.ToString() ?? "";
                    string type = item["Type"]?.ToString() ?? "";
                    string name = item["Name"]?.ToString() ?? "";
                    string year = item["ProductionYear"]?.ToString() ?? "";
                    string itemPath = item["Path"]?.ToString() ?? "";
                    string imdbId = item["ProviderIds"]?["Imdb"]?.ToString()
                                 ?? item["ProviderIds"]?["IMDB"]?.ToString()
                                 ?? "";
                    var userData = item["UserData"] as JsonObject;
                    bool played = ReadNodeBool(userData?["Played"]);
                    long posTicks = ReadNodeLong(userData?["PlaybackPositionTicks"]);
                    long runTicks = ReadNodeLong(item["RunTimeTicks"]);
                    double posSec = posTicks / 10_000_000.0;
                    double durSec = runTicks / 10_000_000.0;

                    if (type.Equals("Movie", StringComparison.OrdinalIgnoreCase))
                    {
                        var uccFilm = MatchExternalMovieToUccFilm(itemPath, imdbId, name, year, byNorm, byLeaf, byImdb, byBaseKey);
                        if (uccFilm == null) continue;

                        bool uccFinished = st.Watched.Contains(uccFilm.Id) || ResolveWatchStatus(st, uccFilm.Id) == "finished";
                        if (played)
                        {
                            if (!uccFinished)
                            {
                                st.Watched.Add(uccFilm.Id);
                                st.WatchStatus[uccFilm.Id] = "finished";
                                st.ResumeAt.Remove(uccFilm.Id);
                                st.ProgressPct[uccFilm.Id] = 100;
                                if (!st.LastWatchedTs.ContainsKey(uccFilm.Id))
                                    st.LastWatchedTs[uccFilm.Id] = nowTs;
                                stChanged = true;
                                pulledMoviesWatched++;
                            }
                        }
                        else if (uccFinished && !string.IsNullOrWhiteSpace(itemId))
                        {
                            try
                            {
                                using var pCts = new CancellationTokenSource(3500);
                                string pushUrl = $"{baseUrl}/Users/{Uri.EscapeDataString(userId)}/PlayedItems/{Uri.EscapeDataString(itemId)}";
                                using var pReq = new HttpRequestMessage(HttpMethod.Post, pushUrl);
                                pReq.Headers.TryAddWithoutValidation("X-Emby-Token", cfg.ApiKey);
                                using var pResp = await LocalLoopbackHttp.SendAsync(pReq, pCts.Token);
                                if (pResp.IsSuccessStatusCode)
                                    pushedMoviesToJellyfin++;
                            }
                            catch { }
                        }
                        else if (posSec > 60 && !uccFinished)
                        {
                            string fmt = FormatMsToTimestamp((long)Math.Round(posSec * 1000.0));
                            if (!string.IsNullOrEmpty(fmt))
                            {
                                st.WatchStatus[uccFilm.Id] = "in_progress";
                                st.ResumeAt[uccFilm.Id] = fmt;
                                if (durSec > 60)
                                    st.ProgressPct[uccFilm.Id] = Math.Round(Math.Clamp(posSec * 100.0 / durSec, 1.0, 99.0), 1);
                                if (!st.LastWatchedTs.ContainsKey(uccFilm.Id))
                                    st.LastWatchedTs[uccFilm.Id] = nowTs;
                                stChanged = true;
                                pulledMoviesResumed++;
                            }
                        }
                    }
                    else if (type.Equals("Episode", StringComparison.OrdinalIgnoreCase))
                    {
                        string seriesName = item["SeriesName"]?.ToString() ?? "";
                        int season = ReadNodeInt(item["ParentIndexNumber"]);
                        int episode = ReadNodeInt(item["IndexNumber"]);
                        if (played || posSec > 60)
                        {
                            if (ApplyExternalEpisodeSync(tvSvc, itemPath, seriesName, season, episode, played, posSec, durSec))
                                pulledEpisodesUpdated++;
                        }
                    }
                }
            }

            if (stChanged)
            {
                SaveCinemaUserState(st);
                FilmsCacheInvalidated?.Invoke();
                _coupleTaste?.Recompute();
            }

            string summary = $"Jellyfin 2-Way Sync complete ({userName}): {pulledMoviesWatched} watched + {pulledMoviesResumed} resumed movie(s) & {pulledEpisodesUpdated} episode(s) pulled into UCC, {pushedMoviesToJellyfin} watched movie(s) pushed to Jellyfin.";
            _runner.Log("Jellyfin Sync", summary);
            return new
            {
                ok = true,
                serverUrl = baseUrl,
                userId,
                userName,
                pulledMoviesWatched,
                pulledMoviesResumed,
                pulledEpisodesUpdated,
                pushedMoviesToJellyfin,
                message = summary
            };
        }
        catch (Exception ex)
        {
            return new
            {
                ok = false,
                serverUrl = baseUrl,
                message = $"Jellyfin sync failed ({baseUrl}): {ex.Message}"
            };
        }
    }

    // --- DAEMONS, DIAGNOSTICS, SAFE SSD CLEANER & 32-CHECKPOINT ROLLBACK VAULT ---
    private readonly Lock _adminMetaLock = new();
    private JsonNode? _cachedTasksNode;
    private List<object>? _cachedUndoFiles;
    private DateTime _lastAdminMetaUtc = DateTime.MinValue;
    private bool _adminMetaRefreshing;

    private async Task RefreshAdminTasksAndRollbacksCacheAsync()
    {
        try
        {
            var tasksRes = await _runner.RunPsCommandAsync(@"
@(Get-ScheduledTask | Where-Object { $_.TaskName -like 'GameTools*' -or $_.TaskPath -like '*LGTV*' } | ForEach-Object {
    [pscustomobject]@{
        name = $_.TaskName
        path = $_.TaskPath
        state = [string]$_.State
        runLevel = [string]$_.Principal.RunLevel
        description = [string]$_.Description
    }
}) | ConvertTo-Json -Compress
", 10000);

            JsonNode? tasks = null;
            if (tasksRes.Ok && !string.IsNullOrWhiteSpace(tasksRes.StdOut))
            {
                try { tasks = JsonNode.Parse(tasksRes.StdOut.Trim()); } catch { }
            }

            var undoFiles = new List<object>();
            foreach (var dir in new[]
            {
                ProcessRunner.GameToolsDir,
                ProcessRunner.WorkspaceDir,
                Path.Combine(ProcessRunner.WorkspaceDir, "undo")
            })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "Undo-*.ps1").OrderByDescending(File.GetLastWriteTime))
                {
                    var fi = new FileInfo(f);
                    string content = "";
                    try { content = File.ReadAllText(f); } catch { }
                    bool needsAdmin = f.Contains("Admin", StringComparison.OrdinalIgnoreCase);
                    bool supportsWhatIf = content.Contains("SupportsShouldProcess", StringComparison.OrdinalIgnoreCase)
                                       || content.Contains("$WhatIf", StringComparison.OrdinalIgnoreCase);
                    undoFiles.Add(new
                    {
                        name = fi.Name,
                        fullPath = fi.FullName,
                        modified = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        needsAdmin,
                        supportsWhatIf,
                        location = dir.Contains("GameTools", StringComparison.OrdinalIgnoreCase) ? "GameTools" : "UltimateSetup"
                    });
                }
            }

            lock (_adminMetaLock)
            {
                _cachedTasksNode = tasks;
                _cachedUndoFiles = undoFiles;
                _lastAdminMetaUtc = DateTime.UtcNow;
            }
        }
        finally
        {
            lock (_adminMetaLock) { _adminMetaRefreshing = false; }
        }
    }

    public async Task<object> GetScheduledTasksAndRollbacksAsync(bool refreshBloat = false)
    {
        bool hasCache;
        bool stale;
        lock (_adminMetaLock)
        {
            hasCache = _cachedUndoFiles != null;
            stale = (DateTime.UtcNow - _lastAdminMetaUtc).TotalMinutes >= 5;
        }

        if (!hasCache || refreshBloat)
        {
            bool shouldRun = false;
            lock (_adminMetaLock)
            {
                if (!_adminMetaRefreshing) { _adminMetaRefreshing = true; shouldRun = true; }
            }
            if (shouldRun)
                await RefreshAdminTasksAndRollbacksCacheAsync();
        }
        else if (stale)
        {
            bool shouldBg = false;
            lock (_adminMetaLock)
            {
                if (!_adminMetaRefreshing) { _adminMetaRefreshing = true; shouldBg = true; }
            }
            if (shouldBg)
                _ = Task.Run(RefreshAdminTasksAndRollbacksCacheAsync);
        }

        // Live Reclaimable Bloat Sizes (NEVER read stale CSV snapshots — always scan real drives asynchronously)
        if (refreshBloat || _cachedBloat == null || (DateTime.UtcNow - _lastBloatScan).TotalMinutes > 10)
        {
            TriggerBloatRefreshIfIdle();
        }

        JsonNode? tasksSnap;
        List<object> rollbacksSnap;
        lock (_adminMetaLock)
        {
            tasksSnap = _cachedTasksNode;
            rollbacksSnap = _cachedUndoFiles ?? new List<object>();
        }

        return new
        {
            tasks = tasksSnap,
            rollbacks = rollbacksSnap,
            reclaimableBloat = _cachedBloat ?? new List<object>(),
            bloatScanning = _bloatScanning
        };
    }

    private void TriggerBloatRefreshIfIdle()
    {
        lock (_bloatLock)
        {
            if (_bloatScanning) return;
            _bloatScanning = true;
        }
        _ = Task.Run(RefreshBloatCacheLive);
    }

    private void RefreshBloatCacheLive()
    {
        try
        {
            var bloat = new List<object>();
            var drives = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => d.Name.TrimEnd('\\'))
                .OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var drv in drives)
            {
                string rb = drv + @"\$Recycle.Bin";
                if (!Directory.Exists(rb)) continue;
                var (bytes, files) = SafeDirStats(rb);
                if (bytes > 1L * 1024 * 1024)
                {
                    bloat.Add(new
                    {
                        id = $"recycle_{drv[0]}",
                        label = $"{drv} Recycle Bin ({rb})",
                        sizeGb = Math.Round(bytes / (1024.0 * 1024 * 1024), 2),
                        fileCount = files
                    });
                }
            }

            string tempDir = Path.GetTempPath().TrimEnd('\\');
            var (tempBytes, tempFiles) = SafeDirStats(tempDir);
            if (tempBytes > 10L * 1024 * 1024)
            {
                bloat.Add(new
                {
                    id = "local_temp",
                    label = $"Windows User Temp ({tempDir})",
                    sizeGb = Math.Round(tempBytes / (1024.0 * 1024 * 1024), 2),
                    fileCount = tempFiles
                });
            }

            string crashDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps");
            var (crashBytes, crashFiles) = SafeDirStats(crashDir);
            if (crashBytes > 1L * 1024 * 1024)
            {
                bloat.Add(new
                {
                    id = "crash_dumps",
                    label = $"App Crash Dumps ({crashDir})",
                    sizeGb = Math.Round(crashBytes / (1024.0 * 1024 * 1024), 2),
                    fileCount = crashFiles
                });
            }

            _cachedBloat = bloat;
            _lastBloatScan = DateTime.UtcNow;
        }
        finally
        {
            lock (_bloatLock) { _bloatScanning = false; }
        }
    }

    private static (long Bytes, long Files) SafeDirStats(string path)
    {
        if (!Directory.Exists(path)) return (0, 0);
        long sum = 0;
        long files = 0;
        var stack = new Stack<string>();
        stack.Push(path);
        while (stack.Count > 0)
        {
            string cur = stack.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(cur).EnumerateFileSystemInfos())
                {
                    try
                    {
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (entry is DirectoryInfo di)
                            stack.Push(di.FullName);
                        else if (entry is FileInfo fi)
                        {
                            sum += fi.Length;
                            files++;
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
        return (sum, files);
    }

    public async Task<object> ControlScheduledTaskAsync(string taskName, string action)
    {
        // action: start | stop | enable | disable
        if (taskName == "GameTools-FpsWatch" && action == "stop")
        {
            File.WriteAllText(Path.Combine(ProcessRunner.GameToolsDir, @"logs\stop-fps-watch.flag"), "stopped");
            return new { ok = true, message = "Signaled GameTools-FpsWatch to stop via stop-fps-watch.flag." };
        }
        if (taskName == "GameTools-FpsWatch" && action == "start")
        {
            string fl = Path.Combine(ProcessRunner.GameToolsDir, @"logs\stop-fps-watch.flag");
            if (File.Exists(fl)) File.Delete(fl);
        }

        string cmd = action switch
        {
            "start" => $"Start-ScheduledTask -TaskName '{taskName.Replace("'", "''")}'",
            "stop" => $"Stop-ScheduledTask -TaskName '{taskName.Replace("'", "''")}'",
            "enable" => $"Enable-ScheduledTask -TaskName '{taskName.Replace("'", "''")}' | Out-Null",
            "disable" => $"Disable-ScheduledTask -TaskName '{taskName.Replace("'", "''")}' | Out-Null",
            _ => ""
        };
        var res = await _runner.RunPsCommandAsync(cmd, 12000, true, $"Daemon {taskName} -> {action}");
        lock (_adminMetaLock) { _lastAdminMetaUtc = DateTime.MinValue; }
        _ = Task.Run(RefreshAdminTasksAndRollbacksCacheAsync);
        return new { ok = res.Ok, message = res.Ok ? $"Task '{taskName}': {action} succeeded." : res.Combined };
    }

    public async Task<object> RunDiagnosticOrCleanerAsync(string id, JsonElement payload)
    {
        switch (id)
        {
            case "cpuRamBenchmark":
                return await RunNativeCpuAndRamLatencyBenchmarkAsync();
            case "nvmeHealth":
            {
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Check-DriveHealth.ps1"), null, 25000, true, "NVMe SMART Drive Health Audit");
                string logFile = Path.Combine(ProcessRunner.GameToolsDir, @"logs\drive_health.txt");
                string extra = File.Exists(logFile) ? File.ReadAllText(logFile) : "";
                return new { ok = res.Ok, message = (res.Combined + "\n" + extra).Trim() };
            }
            case "lanJitterTest":
                return await RunNativeLanAndGatewayJitterTestAsync();
            case "lgTvDiscovery":
            {
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Fix-LGTV-Discovery.ps1"), null, 35000, true, "48\" LG TV Network Discovery Scan");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "tuningCheck":
            {
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Check-Tuning.ps1"), null, 25000, true, "GPU OC + DDR5-5600 + Power Plan Check");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "applyNetAndJellyfinAdmin":
            {
                _runner.StartElevatedPsScript(Path.Combine(ProcessRunner.GameToolsDir, "Apply-NetworkAndJellyfin-Admin.ps1"));
                return new { ok = true, message = "Launched UAC prompt for Jellyfin LG TV/Tailscale Firewall + Realtek 2.5GbE Zero-Jitter Tuning!" };
            }
            case "applyLinuxParityAdmin":
            {
                _runner.StartElevatedPsScript(Path.Combine(ProcessRunner.GameToolsDir, "Apply-LinuxParity-WindowsFixes-Admin.ps1"));
                return new { ok = true, message = "Launched UAC prompt for Windows 11 -> Linux Gaming Parity Kernel & MPO Fixes!" };
            }
            case "toggleBareMetalBoot":
                return ToggleNativeBareMetalHypervisor(payload);
            case "launchHwTool":
            {
                string tool = payload.GetProperty("tool").GetString() ?? "";
                string exe = tool switch
                {
                    "gpuz" => Path.Combine(ProcessRunner.GameToolsDir, @"HardwareTuning\GPU-Z.exe"),
                    "occt" => Path.Combine(ProcessRunner.GameToolsDir, @"HardwareTuning\OCCT.exe"),
                    "zentimings" => Path.Combine(ProcessRunner.GameToolsDir, @"HardwareTuning\ZenTimings\ZenTimings.exe"),
                    _ => ""
                };
                if (File.Exists(exe)) { _runner.LaunchDetached(exe); return new { ok = true, message = $"Launched {Path.GetFileName(exe)}!" }; }
                return new { ok = false, message = $"Tool not found: {exe}" };
            }
            case "cleanSelectedBloat":
            {
                var targets = payload.GetProperty("targets").EnumerateArray().Select(x => x.GetString() ?? "").ToList();
                var logs = new List<string>();
                long totalReclaimedBytes = 0;
                int totalDeleted = 0;
                int totalSkipped = 0;

                await Task.Run(() =>
                {
                    foreach (var t in targets)
                    {
                        if (t.StartsWith("recycle_") && t.Length == 9 && char.IsLetter(t[8]))
                        {
                            char drv = char.ToUpperInvariant(t[8]);
                            string rb = $@"{drv}:\$Recycle.Bin";
                            var (before, _) = SafeDirStats(rb);
                            int hr = SHEmptyRecycleBinW(IntPtr.Zero, $@"{drv}:\", SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                            var (after, _) = SafeDirStats(rb);
                            long freed = Math.Max(0, before - after);
                            totalReclaimedBytes += freed;
                            double freedGb = freed / (1024.0 * 1024 * 1024);
                            if (hr == 0)
                                logs.Add($"{drv}: Recycle Bin emptied ({freedGb:F2} GB freed).");
                            else if (hr == unchecked((int)0x8000FFFF))
                                logs.Add($"{drv}: Recycle Bin was already empty.");
                            else
                                logs.Add($"{drv}: Recycle Bin partial ({freedGb:F2} GB freed, HR=0x{hr:X8}).");
                        }
                        else if (t == "local_temp")
                        {
                            var (del, skip, freed) = CleanFolderSafe(Path.GetTempPath());
                            totalDeleted += del;
                            totalSkipped += skip;
                            totalReclaimedBytes += freed;
                            logs.Add($"%TEMP%: {del:N0} files deleted ({freed / (1024.0 * 1024 * 1024):F2} GB freed, {skip:N0} in-use/locked skipped).");
                        }
                        else if (t == "crash_dumps")
                        {
                            string cd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps");
                            var (del, skip, freed) = CleanFolderSafe(cd);
                            totalDeleted += del;
                            totalSkipped += skip;
                            totalReclaimedBytes += freed;
                            logs.Add($"CrashDumps: {del:N0} files deleted ({freed / (1024.0 * 1024 * 1024):F2} GB freed, {skip:N0} skipped).");
                        }
                    }
                    RefreshBloatCacheLive();
                });

                string summary = logs.Count > 0 ? string.Join(" • ", logs) : "No valid targets selected.";
                _runner.Log("Space Cleaner", "Safe SSD Space Cleanup Completed", summary);
                return new
                {
                    ok = true,
                    reclaimedGb = Math.Round(totalReclaimedBytes / (1024.0 * 1024 * 1024), 2),
                    deletedFiles = totalDeleted,
                    skippedFiles = totalSkipped,
                    reclaimableBloat = _cachedBloat ?? new List<object>(),
                    message = summary
                };
            }
            default:
                return new { ok = false, message = $"Unknown diagnostic: {id}" };
        }
    }

    private static (int Deleted, int Skipped, long ReclaimedBytes) CleanFolderSafe(string rootFolder)
    {
        if (!Directory.Exists(rootFolder)) return (0, 0, 0);
        int deleted = 0;
        int skipped = 0;
        long reclaimed = 0;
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
                        long len = fi.Length;
                        try
                        {
                            if ((fi.Attributes & FileAttributes.ReadOnly) != 0)
                                fi.Attributes &= ~FileAttributes.ReadOnly;
                            fi.Delete();
                            deleted++;
                            reclaimed += len;
                        }
                        catch
                        {
                            skipped++;
                        }
                    }
                }
                catch { skipped++; }
            }
        }

        // Remove empty subdirectories bottom-up
        for (int i = dirsBottomUp.Count - 1; i >= 0; i--)
        {
            try
            {
                string d = dirsBottomUp[i];
                if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any())
                    Directory.Delete(d, false);
            }
            catch { }
        }

        return (deleted, skipped, reclaimed);
    }

    public async Task<object> ExecuteRollbackScriptAsync(string fullPath, bool whatIf)
    {
        string normalized;
        try { normalized = Path.GetFullPath(fullPath ?? ""); } catch { return new { ok = false, message = "Invalid rollback script path." }; }
        string leaf = Path.GetFileName(normalized);
        string gtRoot = Path.GetFullPath(ProcessRunner.GameToolsDir).TrimEnd('\\') + "\\";
        string bundledScripts = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "scripts")).TrimEnd('\\') + "\\";
        bool insideAllowedRoot = normalized.StartsWith(gtRoot, StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(bundledScripts, StringComparison.OrdinalIgnoreCase);

        if (!insideAllowedRoot
            || !File.Exists(normalized)
            || !leaf.StartsWith("Undo-", StringComparison.OrdinalIgnoreCase)
            || !leaf.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = "Safety Guard: Only Undo-*.ps1 scripts inside GameTools or bundled scripts can be executed." };

        bool needsAdmin = leaf.Contains("Admin", StringComparison.OrdinalIgnoreCase);
        if (needsAdmin && !whatIf)
        {
            _runner.StartElevatedPsScript(normalized);
            return new { ok = true, message = $"Launched elevated rollback via UAC: {leaf}" };
        }

        var args = whatIf ? new[] { "-WhatIf" } : Array.Empty<string>();
        var res = await _runner.RunPsScriptAsync(normalized, args, 90000, true, $"{(whatIf ? "[Preview -WhatIf]" : "[EXECUTE ROLLBACK]")} {leaf}");
        return new { ok = res.Ok, message = string.IsNullOrWhiteSpace(res.Combined) ? "Completed with no output." : res.Combined };
    }

    // --- FILM EDITION / CUT DETECTION & OFFICIAL ALTERNATE-CUTS METADATA LOOKUP ---
    private static readonly (string Label, Regex Pattern)[] EditionPatterns =
    {
        ("Director's Cut", new Regex(@"(?i)director'?s?\s*[._ -]?\s*cut", RegexOptions.Compiled)),
        ("Extended", new Regex(@"(?i)\bextended(?:\s*[._ -]?(?:edition|cut|version))?\b", RegexOptions.Compiled)),
        ("Unrated", new Regex(@"(?i)\bunrated(?:\s*[._ -]?(?:edition|cut|version))?\b", RegexOptions.Compiled)),
        ("Final Cut", new Regex(@"(?i)\bfinal\s*[._ -]?\s*cut\b", RegexOptions.Compiled)),
        ("Ultimate Edition", new Regex(@"(?i)\bultimate\s*[._ -]?(?:edition|cut)\b", RegexOptions.Compiled)),
        ("Special Edition", new Regex(@"(?i)\bspecial\s*[._ -]?edition\b", RegexOptions.Compiled)),
        ("Redux", new Regex(@"(?i)\bredux\b", RegexOptions.Compiled)),
        ("Uncut", new Regex(@"(?i)\buncut\b", RegexOptions.Compiled)),
        ("Theatrical", new Regex(@"(?i)\btheatrical(?:\s*[._ -]?(?:cut|edition))?\b", RegexOptions.Compiled)),
        ("Open Matte", new Regex(@"(?i)\bopen\s*[._ -]?\s*matte\b", RegexOptions.Compiled)),
        ("IMAX", new Regex(@"(?i)\bimax(?:\s*[._ -]?(?:enhanced|edition))?\b", RegexOptions.Compiled)),
        ("Criterion", new Regex(@"(?i)\bcriterion\b", RegexOptions.Compiled)),
        ("Remastered", new Regex(@"(?i)\bremastered\b", RegexOptions.Compiled))
    };

    private static readonly HashSet<string> AlternateCutLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Director's Cut", "Extended", "Unrated", "Final Cut", "Ultimate Edition",
        "Special Edition", "Redux", "Uncut", "Theatrical", "Open Matte"
    };

    public static List<string> DetectFilmEditions(string filePath, string title)
    {
        string hay = $"{Path.GetFileNameWithoutExtension(filePath ?? "")} {Path.GetFileName(Path.GetDirectoryName(filePath ?? "") ?? "")} {title ?? ""}";
        var found = new List<string>();
        foreach (var (label, rx) in EditionPatterns)
        {
            if (rx.IsMatch(hay)) found.Add(label);
        }
        return found;
    }

    public static bool IsAlternateCutEdition(IEnumerable<string> editions) =>
        editions.Any(e => AlternateCutLabels.Contains(e));

    public static string NormalizeBaseFilmKey(string title, string year)
    {
        string t = title ?? "";
        t = Regex.Replace(t, @"(?i)\b(director'?s?\s*cut|extended(?:\s*(?:edition|cut|version))?|unrated(?:\s*(?:edition|cut|version))?|final\s*cut|ultimate\s*(?:edition|cut)|special\s*edition|theatrical(?:\s*(?:cut|edition))?|redux|uncut|open\s*matte|imax(?:\s*(?:enhanced|edition))?|criterion|remastered|uhd|hdr10\+?|dovi|4k|2160p|1080p|bluray|blu-ray|remux)\b", "");
        t = Regex.Replace(t, @"[^a-zA-Z0-9]+", " ").Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(t) ? "" : $"{t}|{year?.Trim() ?? ""}";
    }

    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, object Payload)> AltCutsCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<object> LookupAlternateFilmCutsAsync(string title, string? year = null, string? imdbId = null)
    {
        string cleanTitle = (title ?? "").Trim();
        if (string.IsNullOrEmpty(cleanTitle))
            return new { ok = false, message = "Title is required." };

        string cleanYear = (year ?? "").Trim();
        string cleanImdb = (imdbId ?? "").Trim();
        string cacheKey = $"{cleanTitle.ToLowerInvariant()}|{cleanYear}|{cleanImdb.ToLowerInvariant()}";
        if (AltCutsCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            return cached.Payload;

        string query = string.IsNullOrEmpty(cleanYear) ? cleanTitle : $"{cleanTitle} {cleanYear}";
        string encQ = Uri.EscapeDataString(query);
        string encT = Uri.EscapeDataString(cleanTitle);

        string imdbAltUrl = Regex.IsMatch(cleanImdb, @"^tt\d{5,}$")
            ? $"https://www.imdb.com/title/{cleanImdb}/alternateversions/"
            : $"https://www.imdb.com/find/?q={encT}&s=tt";
        string blurayUrl = $"https://www.blu-ray.com/search/?quicksearch=1&quicksearch_country=all&quicksearch_keyword={encQ}";
        string justWatchUrl = $"https://www.justwatch.com/us/search?q={encT}";
        string tmdbUrl = $"https://www.themoviedb.org/search/movie?query={encQ}";

        var mentionedCuts = new List<string>();
        var snippets = new List<string>();
        var runtimesMin = new List<int>();
        string wikiUrl = "";
        string wikiTitle = "";

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string srQuery = Uri.EscapeDataString($"{cleanTitle} {(string.IsNullOrEmpty(cleanYear) ? "" : cleanYear + " ")}film");
            string srJson = await SharedMetaHttp.GetStringAsync($"https://en.wikipedia.org/w/api.php?action=query&list=search&srsearch={srQuery}&srlimit=3&format=json", cts.Token);
            using var srDoc = JsonDocument.Parse(srJson);
            if (srDoc.RootElement.TryGetProperty("query", out var qObj) &&
                qObj.TryGetProperty("search", out var arr) && arr.GetArrayLength() > 0)
            {
                JsonElement chosen = arr[0];
                foreach (var item in arr.EnumerateArray())
                {
                    string tt = item.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
                    if (tt.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase) &&
                        (tt.Contains("film", StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrEmpty(cleanYear) && tt.Contains(cleanYear))))
                    {
                        chosen = item;
                        break;
                    }
                }
                wikiTitle = chosen.TryGetProperty("title", out var wt) ? (wt.GetString() ?? "") : "";
                if (!string.IsNullOrWhiteSpace(wikiTitle))
                {
                    wikiUrl = $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(wikiTitle.Replace(' ', '_'))}";
                    string exJson = await SharedMetaHttp.GetStringAsync($"https://en.wikipedia.org/w/api.php?action=query&titles={Uri.EscapeDataString(wikiTitle)}&prop=extracts&explaintext=1&exlimit=1&format=json", cts.Token);
                    using var exDoc = JsonDocument.Parse(exJson);
                    if (exDoc.RootElement.TryGetProperty("query", out var eq) &&
                        eq.TryGetProperty("pages", out var pages))
                    {
                        foreach (var prop in pages.EnumerateObject())
                        {
                            string extract = prop.Value.TryGetProperty("extract", out var exEl) ? (exEl.GetString() ?? "") : "";
                            if (string.IsNullOrWhiteSpace(extract)) continue;

                            var cutSearch = new[]
                            {
                                ("Director's Cut", @"(?i)director'?s\s+cut"),
                                ("Extended Edition", @"(?i)extended\s+(?:edition|cut|version|release)"),
                                ("Unrated Cut", @"(?i)unrated\s+(?:edition|cut|version|release)"),
                                ("Final Cut", @"(?i)final\s+cut"),
                                ("Ultimate Edition", @"(?i)ultimate\s+(?:edition|cut)"),
                                ("Special Edition", @"(?i)special\s+edition"),
                                ("Redux", @"(?i)\bredux\b"),
                                ("Theatrical Cut", @"(?i)theatrical\s+(?:cut|edition|version|release)"),
                                ("Workprint", @"(?i)\bworkprint\b")
                            };

                            foreach (var (lbl, rx) in cutSearch)
                            {
                                if (Regex.IsMatch(extract, rx)) mentionedCuts.Add(lbl);
                            }

                            var sentences = Regex.Split(extract, @"(?<=[.!?])\s+");
                            foreach (var s in sentences)
                            {
                                if (snippets.Count >= 5) break;
                                if (s.Length < 25 || s.Length > 340) continue;
                                if (Regex.IsMatch(s, @"(?i)(director'?s\s+cut|extended\s+(?:edition|cut|version)|unrated\s+(?:edition|cut|version)|final\s+cut|theatrical\s+cut|ultimate\s+edition|special\s+edition|\bredux\b|\bworkprint\b)"))
                                {
                                    snippets.Add(s.Trim().Trim('=').Trim());
                                    foreach (Match rm in Regex.Matches(s, @"\b(\d{2,3})[- ]minute\b", RegexOptions.IgnoreCase))
                                    {
                                        if (int.TryParse(rm.Groups[1].Value, out int mins) && mins >= 60 && mins <= 360 && !runtimesMin.Contains(mins))
                                            runtimesMin.Add(mins);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        catch { }

        var payload = new
        {
            ok = true,
            title = cleanTitle,
            year = cleanYear,
            mentionedCuts = mentionedCuts.Distinct().ToList(),
            runtimesMin = runtimesMin.OrderBy(x => x).ToList(),
            snippets,
            wikiTitle,
            wikiUrl,
            links = new
            {
                imdbAlternateUrl = imdbAltUrl,
                blurayComUrl = blurayUrl,
                justWatchUrl,
                tmdbUrl
            }
        };
        AltCutsCache[cacheKey] = (DateTime.UtcNow.AddHours(12), payload);
        return payload;
    }

    // --- GLOBAL KEYBOARD MEDIA KEYS -> SMARTCINEMA (MPV NAMED PIPE IPC + MPC-HC64 / VLC WM_APPCOMMAND) ---
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    private const uint WM_APPCOMMAND = 0x0319;

    public bool TryDispatchGlobalCinemaMediaKey(string action, out string handledTarget, bool forceEvenIfForeground = false)
    {
        handledTarget = "";
        int appCmd = action switch
        {
            "MediaPlayPause" => 14, // APPCOMMAND_MEDIA_PLAY_PAUSE
            "MediaStop" => 13,      // APPCOMMAND_MEDIA_STOP
            "MediaNext" => 11,      // APPCOMMAND_MEDIA_NEXTTRACK
            "MediaPrev" => 12,      // APPCOMMAND_MEDIA_PREVIOUSTRACK
            _ => 0
        };
        if (appCmd == 0) return false;

        uint fgPid = 0;
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero) GetWindowThreadProcessId(fg, out fgPid);
        }
        catch { }

        // 1. SmartCinema mpv Neural 4K (via \\.\pipe\ucc-mpv JSON IPC, with WM_APPCOMMAND fallback)
        var mpvProcs = System.Diagnostics.Process.GetProcessesByName("mpv");
        if (mpvProcs.Length > 0)
        {
            try
            {
                bool mpvIsForeground = !forceEvenIfForeground && mpvProcs.Any(p => (uint)p.Id == fgPid);
                if (mpvIsForeground)
                {
                    // mpv is already focused and our ucc_watch_tracker.lua binds NEXT/PREV/STOP + native PLAY/PAUSE
                    handledTarget = "SmartCinema (mpv Focused)";
                    return true;
                }

                string scriptMsg = action switch
                {
                    "MediaNext" => "ucc-media-next",
                    "MediaPrev" => "ucc-media-prev",
                    "MediaStop" => "ucc-media-stop",
                    _ => "ucc-media-toggle"
                };
                string ipcJson = $"{{\"command\":[\"script-message\",\"{scriptMsg}\"]}}\n";

                try
                {
                    using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", "ucc-mpv", System.IO.Pipes.PipeDirection.Out);
                    pipe.Connect(55);
                    byte[] bytes = Encoding.UTF8.GetBytes(ipcJson);
                    pipe.Write(bytes, 0, bytes.Length);
                    pipe.Flush();
                    handledTarget = "SmartCinema (mpv Neural 4K IPC)";
                    return true;
                }
                catch
                {
                    // Fallback if mpv was started externally without --input-ipc-server
                    var winProc = mpvProcs.FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
                    if (winProc != null)
                    {
                        IntPtr h = winProc.MainWindowHandle;
                        PostMessage(h, WM_APPCOMMAND, h, (IntPtr)(appCmd << 16));
                        handledTarget = "SmartCinema (mpv Window)";
                        return true;
                    }
                }
            }
            finally
            {
                foreach (var p in mpvProcs) { try { p.Dispose(); } catch { } }
            }
        }

        // 2. MPC-HC64 / MPC-BE64 / VLC running in background or on 2nd OLED screen
        foreach (string pName in new[] { "mpc-hc64", "mpc-hc", "mpc-be64", "vlc" })
        {
            var procs = System.Diagnostics.Process.GetProcessesByName(pName);
            if (procs.Length == 0) continue;
            try
            {
                bool isFg = !forceEvenIfForeground && procs.Any(p => (uint)p.Id == fgPid);
                if (isFg)
                {
                    handledTarget = $"SmartCinema ({pName} Focused)";
                    return true;
                }
                var winProc = procs.FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
                if (winProc != null)
                {
                    IntPtr h = winProc.MainWindowHandle;
                    PostMessage(h, WM_APPCOMMAND, h, (IntPtr)(appCmd << 16));
                    handledTarget = $"SmartCinema ({pName} Background)";
                    return true;
                }
            }
            finally
            {
                foreach (var p in procs) { try { p.Dispose(); } catch { } }
            }
        }

        return false;
    }

    // =========================================================================
    // NATIVE C# CPU CACHE / DDR5 LATENCY BENCHMARK, 2.5GbE LAN JITTER & HYPERVISOR TOGGLE
    // =========================================================================
    private static volatile int _benchSink;

    private static double MeasurePointerChaseLatencyNs(int byteWorkingSet, int hops)
    {
        int count = Math.Max(1024, byteWorkingSet / sizeof(int));
        var next = new int[count];
        for (int i = 0; i < count; i++) next[i] = i;

        // Sattolo's algorithm guarantees a single full Hamiltonian cycle of length `count` with defeated stride prefetcher
        var rng = new Random(0x5A17_810);
        for (int i = count - 1; i > 0; i--)
        {
            int j = rng.Next(i); // 0 <= j < i (strictly < i produces 1 single cycle!)
            (next[i], next[j]) = (next[j], next[i]);
        }

        // Warm working set into target cache level
        int idx = 0;
        int warm = Math.Min(count * 2, 2_000_000);
        for (int i = 0; i < warm; i++) idx = next[idx];

        long t0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < hops; i++)
        {
            idx = next[idx];
        }
        long elapsedTicks = Stopwatch.GetTimestamp() - t0;
        _benchSink = idx;

        double totalNs = elapsedTicks * (1_000_000_000.0 / Stopwatch.Frequency);
        return Math.Round(totalNs / hops, 2);
    }

    private static double MeasureSequentialCopyBandwidthGbS()
    {
        const int blockBytes = 32 * 1024 * 1024; // 32 MB src + 32 MB dst
        const int loops = 16;                    // 512 MB moved (1 GB read+write traffic)
        var src = GC.AllocateUninitializedArray<byte>(blockBytes, pinned: true);
        var dst = GC.AllocateUninitializedArray<byte>(blockBytes, pinned: true);
        src[0] = 0x42;
        Buffer.BlockCopy(src, 0, dst, 0, blockBytes); // warm pages

        long t0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < loops; i++)
        {
            Buffer.BlockCopy(src, 0, dst, 0, blockBytes);
        }
        long ticks = Stopwatch.GetTimestamp() - t0;
        _benchSink ^= dst[0];

        double sec = (double)ticks / Stopwatch.Frequency;
        // Count both read + write DRAM traffic (2 * blockBytes per copy)
        double totalGb = (2.0 * blockBytes * loops) / (1024.0 * 1024.0 * 1024.0);
        return sec > 0 ? Math.Round(totalGb / sec, 1) : 0;
    }

    private async Task<object> RunNativeCpuAndRamLatencyBenchmarkAsync()
    {
        return await Task.Run(() =>
        {
            string cpuName = "x64 Processor";
            string ramSpec = "System RAM";
            try
            {
                using var cpuSearch = new System.Management.ManagementObjectSearcher("SELECT Name, L3CacheSize FROM Win32_Processor");
                foreach (System.Management.ManagementObject mo in cpuSearch.Get())
                {
                    string nm = (mo["Name"]?.ToString() ?? "").Trim();
                    uint l3Kb = mo["L3CacheSize"] != null ? Convert.ToUInt32(mo["L3CacheSize"]) : 0;
                    if (!string.IsNullOrEmpty(nm))
                        cpuName = l3Kb > 0 ? $"{nm} ({Math.Round(l3Kb / 1024.0, 0)} MB L3)" : nm;
                    break;
                }
                using var memSearch = new System.Management.ManagementObjectSearcher("SELECT ConfiguredClockSpeed, Speed, Capacity FROM Win32_PhysicalMemory");
                long totalBytes = 0;
                uint mhz = 0;
                int sticks = 0;
                foreach (System.Management.ManagementObject mo in memSearch.Get())
                {
                    sticks++;
                    if (mo["Capacity"] != null) totalBytes += Convert.ToInt64(mo["Capacity"]);
                    uint cs = mo["ConfiguredClockSpeed"] != null ? Convert.ToUInt32(mo["ConfiguredClockSpeed"])
                            : (mo["Speed"] != null ? Convert.ToUInt32(mo["Speed"]) : 0);
                    if (cs > mhz) mhz = cs;
                }
                if (totalBytes > 0)
                    ramSpec = $"{Math.Round(totalBytes / (1024.0 * 1024 * 1024), 0)} GB ({sticks} DIMMs{(mhz > 0 ? $" @ {mhz} MT/s" : "")})";
            }
            catch { }

            var prevPrio = Thread.CurrentThread.Priority;
            double l1Ns, l2Ns, l3Ns, ramNs, bwGbS;
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.Highest;
                l1Ns = MeasurePointerChaseLatencyNs(16 * 1024, 4_000_000);          // 16 KB (L1D)
                l2Ns = MeasurePointerChaseLatencyNs(512 * 1024, 2_000_000);         // 512 KB (L2)
                l3Ns = MeasurePointerChaseLatencyNs(8 * 1024 * 1024, 1_000_000);    // 8 MB (L3)
                ramNs = MeasurePointerChaseLatencyNs(128 * 1024 * 1024, 350_000);   // 128 MB (Main DRAM — outside L3)
                bwGbS = MeasureSequentialCopyBandwidthGbS();
            }
            finally
            {
                Thread.CurrentThread.Priority = prevPrio;
            }

            string verdict = ramNs <= 72 ? "Tuned Low-Latency Gaming Tier (Excellent 1% Lows)"
                           : ramNs <= 92 ? "Healthy Standard EXPO/XMP Gaming Tier"
                           : "Elevated DRAM Latency — verify EXPO/XMP & UCLK=MEMCLK 1:1 in BIOS";

            string report =
                $"CPU: {cpuName} | RAM: {ramSpec}\n" +
                $"L1 Cache (16 KB): {l1Ns:F2} ns | L2 Cache (512 KB): {l2Ns:F2} ns | L3 Cache (8 MB): {l3Ns:F2} ns\n" +
                $"Main DRAM Latency (128 MB Random Pointer-Chase): {ramNs:F1} ns | Single-Core Copy Throughput: {bwGbS:F1} GB/s\n" +
                $"Verdict: {verdict}";

            _runner.Log("CPU/RAM Bench", $"L1 {l1Ns:F2}ns • L2 {l2Ns:F2}ns • L3 {l3Ns:F2}ns • DRAM {ramNs:F1}ns • {bwGbS:F1} GB/s", report);
            return (object)new
            {
                ok = true,
                cpuName,
                ramSpec,
                l1Ns,
                l2Ns,
                l3Ns,
                ramNs,
                copyBandwidthGbS = bwGbS,
                verdict,
                message = report
            };
        });
    }

    private async Task<object> RunNativeLanAndGatewayJitterTestAsync()
    {
        string nicName = "Active Network Adapter";
        string nicType = "Ethernet";
        long linkMbps = 0;
        string localIp = "";
        string gatewayIp = "";

        try
        {
            var activeNic = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                         && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                         && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .Select(n =>
                {
                    var ipProps = n.GetIPProperties();
                    var gw = ipProps.GatewayAddresses
                        .Select(g => g.Address)
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.Equals(IPAddress.Any));
                    var uni = ipProps.UnicastAddresses
                        .Select(u => u.Address)
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                    return (Nic: n, Gw: gw, Ip: uni);
                })
                .Where(x => x.Gw != null && x.Ip != null)
                .OrderByDescending(x => x.Nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 2 : 1)
                .ThenByDescending(x => x.Nic.Speed)
                .FirstOrDefault();

            if (activeNic.Nic != null)
            {
                nicName = $"{activeNic.Nic.Description} ({activeNic.Nic.Name})";
                nicType = activeNic.Nic.NetworkInterfaceType.ToString();
                linkMbps = activeNic.Nic.Speed > 0 ? activeNic.Nic.Speed / 1_000_000 : 0;
                localIp = activeNic.Ip!.ToString();
                gatewayIp = activeNic.Gw!.ToString();
            }
        }
        catch { }

        static async Task<(int Sent, int Lost, double MinMs, double AvgMs, double MaxMs, double JitterMs)> ProbeHostAsync(string host, int count)
        {
            if (string.IsNullOrWhiteSpace(host)) return (0, 0, 0, 0, 0, 0);
            var samples = new List<double>(count);
            int lost = 0;
            using var ping = new Ping();
            // 1 warmup packet (ARP / route cache)
            try { await ping.SendPingAsync(host, 900); } catch { }

            for (int i = 0; i < count; i++)
            {
                try
                {
                    long t0 = Stopwatch.GetTimestamp();
                    var reply = await ping.SendPingAsync(host, 1000);
                    long ticks = Stopwatch.GetTimestamp() - t0;
                    if (reply.Status == IPStatus.Success)
                    {
                        double preciseMs = ticks * (1000.0 / Stopwatch.Frequency);
                        // Use sub-ms Stopwatch precision for <2 ms LAN hops; blend with ICMP RoundtripTime on WAN
                        double ms = reply.RoundtripTime <= 1 ? preciseMs : Math.Min(preciseMs, reply.RoundtripTime + 0.45);
                        samples.Add(ms);
                    }
                    else lost++;
                }
                catch { lost++; }
            }

            if (samples.Count == 0) return (count, count, 0, 0, 0, 0);
            double min = Math.Round(samples.Min(), 2);
            double avg = Math.Round(samples.Average(), 2);
            double max = Math.Round(samples.Max(), 2);
            double jitter = 0;
            if (samples.Count > 1)
            {
                double diffSum = 0;
                for (int i = 1; i < samples.Count; i++) diffSum += Math.Abs(samples[i] - samples[i - 1]);
                jitter = Math.Round(diffSum / (samples.Count - 1), 2);
            }
            return (count, lost, min, avg, max, jitter);
        }

        var gwTask = !string.IsNullOrEmpty(gatewayIp) ? ProbeHostAsync(gatewayIp, 14) : Task.FromResult((Sent: 0, Lost: 0, MinMs: 0.0, AvgMs: 0.0, MaxMs: 0.0, JitterMs: 0.0));
        var cfTask = ProbeHostAsync("1.1.1.1", 10);
        var ggTask = ProbeHostAsync("8.8.8.8", 10);
        var dnsTask = Task.Run(async () =>
        {
            try
            {
                long t0 = Stopwatch.GetTimestamp();
                await Dns.GetHostAddressesAsync("store.steampowered.com");
                return Math.Round((Stopwatch.GetTimestamp() - t0) * (1000.0 / Stopwatch.Frequency), 2);
            }
            catch { return -1.0; }
        });

        await Task.WhenAll(gwTask, cfTask, ggTask, dnsTask);
        var gw = gwTask.Result;
        var cf = cfTask.Result;
        var gg = ggTask.Result;
        double dnsMs = dnsTask.Result;

        int totalSent = gw.Sent + cf.Sent + gg.Sent;
        int totalLost = gw.Lost + cf.Lost + gg.Lost;
        double lossPct = totalSent > 0 ? Math.Round(100.0 * totalLost / totalSent, 1) : 0;

        string verdict = (lossPct == 0 && gw.JitterMs <= 1.0 && cf.JitterMs <= 3.5)
            ? "Esports Zero-Jitter Grade (0% packet loss, rock-steady LAN & WAN)"
            : (lossPct > 0 ? $"Packet Loss Detected ({lossPct}%) — inspect cable/Wi-Fi or router bufferbloat"
                           : "Moderate Jitter Detected — prefer wired Ethernet & Realtek Zero-Jitter profile");

        string gwLine = !string.IsNullOrEmpty(gatewayIp)
            ? $"Router Gateway ({gatewayIp}): Avg {gw.AvgMs:F2} ms (Min {gw.MinMs:F2} / Max {gw.MaxMs:F2} ms) • Jitter {gw.JitterMs:F2} ms • Loss {gw.Lost}/{gw.Sent}"
            : "Router Gateway: not detected";
        string report =
            $"NIC: {nicName} [{nicType}{(linkMbps > 0 ? $" • {linkMbps} Mbps" : "")} • IP {localIp}]\n" +
            $"{gwLine}\n" +
            $"Cloudflare 1.1.1.1: Avg {cf.AvgMs:F2} ms (Min {cf.MinMs:F2} / Max {cf.MaxMs:F2} ms) • Jitter {cf.JitterMs:F2} ms | Google 8.8.8.8: Avg {gg.AvgMs:F2} ms • Jitter {gg.JitterMs:F2} ms\n" +
            $"DNS Lookup: {(dnsMs >= 0 ? $"{dnsMs:F2} ms" : "Failed")} • Packet Loss: {lossPct}% — {verdict}";

        _runner.Log("LAN Jitter", $"GW {gw.AvgMs:F2}ms (±{gw.JitterMs:F2}ms) • 1.1.1.1 {cf.AvgMs:F2}ms (±{cf.JitterMs:F2}ms) • Loss {lossPct}%", report, lossPct > 0);
        return new
        {
            ok = true,
            adapter = nicName,
            interfaceType = nicType,
            linkMbps,
            localIp,
            gatewayIp,
            gatewayAvgMs = gw.AvgMs,
            gatewayJitterMs = gw.JitterMs,
            cloudflareAvgMs = cf.AvgMs,
            cloudflareJitterMs = cf.JitterMs,
            googleAvgMs = gg.AvgMs,
            googleJitterMs = gg.JitterMs,
            dnsLookupMs = dnsMs,
            packetLossPct = lossPct,
            verdict,
            message = report
        };
    }

    private object ToggleNativeBareMetalHypervisor(JsonElement payload)
    {
        bool dryRun = payload.ValueKind == JsonValueKind.Object
                   && payload.TryGetProperty("dryRun", out var dr)
                   && (dr.ValueKind == JsonValueKind.True || (dr.ValueKind == JsonValueKind.String && dr.GetString() == "true"));

        bool hypervisorActive = false;
        try
        {
            using var cs = new System.Management.ManagementObjectSearcher("SELECT HypervisorPresent FROM Win32_ComputerSystem");
            foreach (System.Management.ManagementObject mo in cs.Get())
            {
                if (mo["HypervisorPresent"] != null)
                    hypervisorActive = Convert.ToBoolean(mo["HypervisorPresent"]);
                break;
            }
        }
        catch { }

        string nextBcdValue = hypervisorActive ? "off" : "auto";
        string currentModeLabel = hypervisorActive ? "Hypervisor / VBS ACTIVE (VirtualBox / WSL2 / HVCI Mode)" : "Bare-Metal Gaming Mode ACTIVE (0% Hypervisor / VBS Overhead)";
        string nextModeLabel = hypervisorActive ? "Bare-Metal Gaming Mode (hypervisorlaunchtype = off)" : "Standard Hypervisor / WSL2 / VirtualBox Mode (hypervisorlaunchtype = auto)";

        if (dryRun)
        {
            return new
            {
                ok = true,
                dryRun = true,
                hypervisorPresent = hypervisorActive,
                currentMode = currentModeLabel,
                nextBcdeditValue = nextBcdValue,
                message = $"Current state: {currentModeLabel}. Toggling will run elevated `bcdedit /set hypervisorlaunchtype {nextBcdValue}` (takes effect on next reboot)."
            };
        }

        try
        {
            string sysBcd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "bcdedit.exe");
            Process.Start(new ProcessStartInfo
            {
                FileName = File.Exists(sysBcd) ? sysBcd : "bcdedit.exe",
                Arguments = $"/set hypervisorlaunchtype {nextBcdValue}",
                Verb = "RunAs",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            string msg = $"Current: {currentModeLabel} -> Triggered UAC `bcdedit /set hypervisorlaunchtype {nextBcdValue}` ({nextModeLabel}; takes effect after reboot).";
            _runner.Log("Bare-Metal Boot", msg);
            return new
            {
                ok = true,
                hypervisorPresent = hypervisorActive,
                nextBcdeditValue = nextBcdValue,
                message = msg
            };
        }
        catch (Exception ex)
        {
            return new
            {
                ok = false,
                hypervisorPresent = hypervisorActive,
                message = $"UAC elevation cancelled or declined ({currentModeLabel} unchanged): {ex.Message}"
            };
        }
    }
}
