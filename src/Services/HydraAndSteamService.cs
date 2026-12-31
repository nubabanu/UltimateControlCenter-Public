using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public record SteamAppStats(
    string AppId,
    string Name,
    string InstallDir,
    string LibraryRoot,
    long SizeOnDiskBytes,
    int StateFlags,
    long BytesDownloaded,
    long BytesToDownload,
    int PlaytimeMinutes,
    long LastPlayedUnix,
    string LaunchOptions,
    bool IsFavorite,
    List<string> Collections,
    string BuildId="",
    string TargetBuildId=""
)
{
    public bool UpdateFlag => (StateFlags & 2)!=0;
    public bool PendingBytes => BytesToDownload>0 && BytesDownloaded>=0 && BytesDownloaded<BytesToDownload;
    public bool DifferentTarget => long.TryParse(TargetBuildId,out var target) && target>0 &&
        long.TryParse(BuildId,out var local) && local>0 && local!=target;
    public bool Queued => UpdateFlag && (PendingBytes || DifferentTarget);
    public bool CheckLauncher => UpdateFlag || DifferentTarget || PendingBytes;
}

public sealed class HydraAndSteamService
{
    private readonly ProcessRunner _runner;
    private HydraParityService? _hydraParity;
    private DownloadsTrackerService? _downloadsTracker;
    private MetadataEnrichmentService? _metaEnrich;
    private TasteDiscoveryAndSpaceService? _tasteSpace;
    private static readonly HttpClient Http = CreateHttpClient();

    public void AttachDownloadsTracker(DownloadsTrackerService dl) => _downloadsTracker = dl;
    public void AttachMetadataEnrichment(MetadataEnrichmentService meta, TasteDiscoveryAndSpaceService taste)
    {
        _metaEnrich = meta;
        _tasteSpace = taste;
    }

    private readonly Lock _steamScanLock = new();
    private Dictionary<string, SteamAppStats>? _steamByAppId;
    private Dictionary<string, SteamAppStats>? _steamByDir;
    private DateTime _lastSteamScan = DateTime.MinValue;
    private static readonly ConcurrentDictionary<string, (int Score, string Url)> GameMcCache = new(StringComparer.OrdinalIgnoreCase);

    public static string SteamRoot => PcProfileManager.Current.SteamRoot;
    public static string ActiveSteamUserId => PcProfileManager.Current.ActiveSteamUserId;
    public const string HydraApiBase = "https://hydra-api-us-east-1.losbroxas.org";
    public static string HydraExePath => PcProfileManager.Current.HydraExe;
    public static string HydraSevenZipExe => PcProfileManager.Current.HydraSevenZipExe;

    // All 24 active user download sources decoded from Roaming\hydralauncher-native\hydra-db
    public static readonly (string Id, string Name)[] ActiveHydraSources =
    {
        ("2RLK2Zga", "SteamRip"),
        ("89nGD7g6", "FitGirl"),
        ("8QjOZPL2", "GOG"),
        ("mbjQRYn3", "DODI"),
        ("v6n5BBgm", "OnlineFix (Co-Op)"),
        ("2RLKZga9", "Rutracker & Rutor"),
        ("KOnDXenE", "Iris Hub"),
        ("0Wg84gdM", "Shisuy"),
        ("YXLpGg14", "SteamGG"),
        ("kWgeevgz", "Xatab"),
        ("JZgdM9Lo", "nnmclub"),
        ("ykj6RjPz", "KaOsKrew"),
        ("9nG89Zyg", "RexaGames"),
        ("WgeerJ5g", "Kazumi"),
        ("qygRqnVJ", "AtopGames"),
        ("VjxXKG7j", "AnkerGames"),
        ("OnWrp93j", "Redump"),
        ("enJbGexn", "No-Intro"),
        ("enJbGoyn", "PsxRoms"),
        ("aqjvEKLP", "TinyRepacks"),
        ("BVnamDnv", "0xEMPRESS"),
        ("wnlZwYQL", "Anti Denuvo Sanctuary"),
        ("VnamV0on", "freetp"),
        ("ygR7xZ9L", "FONTE")
    };

    private static readonly HttpClient SteamStoreHttp = CreateSteamStoreHttp();
    private static HttpClient CreateSteamStoreHttp()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
        return c;
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            MaxConnectionsPerServer = 32,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"HydraNeo/5.0.2 (Windows NT 10.0; Win64; x64) {AppVersionInfo.UserAgent}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return c;
    }

    public HydraAndSteamService(ProcessRunner runner)
    {
        _runner = runner;
    }

    public void AttachHydraParity(HydraParityService hydraParity) => _hydraParity = hydraParity;
    internal HydraParityService? HydraParity => _hydraParity;
    private readonly ConcurrentDictionary<string, string> _extraDesktopSourceIds = new(StringComparer.OrdinalIgnoreCase);

    private string[] ResolveMergedHydraSourceIds()
    {
        var baseIds = _hydraParity?.GetActiveBuiltInSourceIds() ?? ActiveHydraSources.Select(s => s.Id).ToArray();
        if (_extraDesktopSourceIds.IsEmpty) return baseIds;
        return baseIds.Concat(_extraDesktopSourceIds.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // --- 1. STEAM 3-LIBRARY MANIFESTS, LOCALCONFIG PLAYTIME/LAUNCHOPTIONS & COLLECTIONS ---
    public (Dictionary<string, SteamAppStats> ByAppId, Dictionary<string, SteamAppStats> ByDir) GetSteamLibraryData(bool force = false)
    {
        var fastApp = _steamByAppId;
        var fastDir = _steamByDir;
        if (!force && fastApp != null && fastDir != null && (DateTime.UtcNow - _lastSteamScan).TotalSeconds < 20)
            return (fastApp, fastDir);

        lock (_steamScanLock)
        {
            if (!force && _steamByAppId != null && _steamByDir != null && (DateTime.UtcNow - _lastSteamScan).TotalSeconds < 20)
                return (_steamByAppId, _steamByDir);

            return ScanSteamLibraryDataLocked();
        }
    }

    private (Dictionary<string, SteamAppStats> ByAppId, Dictionary<string, SteamAppStats> ByDir) ScanSteamLibraryDataLocked()
    {

        var playtimeAndOpts = ParseSteamLocalConfig();
        var (favorites, collectionsByApp) = ParseSteamCollections();

        var byApp = new Dictionary<string, SteamAppStats>(StringComparer.OrdinalIgnoreCase);
        var byDir = new Dictionary<string, SteamAppStats>(StringComparer.OrdinalIgnoreCase);

        foreach (var libRoot in GetSteamLibraryRoots())
        {
            string steamapps = Path.Combine(libRoot, "steamapps");
            if (!Directory.Exists(steamapps)) continue;

            foreach (var acf in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                try
                {
                    string txt = File.ReadAllText(acf);
                    string appId = ExtractVdfValue(txt, "appid");
                    string name = ExtractVdfValue(txt, "name");
                    string installLeaf = ExtractVdfValue(txt, "installdir");
                    if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(name)) continue;
                    if (name.Contains("Steamworks Common Redistributables", StringComparison.OrdinalIgnoreCase)
                     || name.Contains("Proton ", StringComparison.OrdinalIgnoreCase)
                     || name.Contains("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase))
                        continue;

                    long.TryParse(ExtractVdfValue(txt, "SizeOnDisk"), out long sizeBytes);
                    int.TryParse(ExtractVdfValue(txt, "StateFlags"), out int stateFlags);
                    long.TryParse(ExtractVdfValue(txt, "BytesDownloaded"), out long dlDone);
                    long.TryParse(ExtractVdfValue(txt, "BytesToDownload"), out long dlTotal);
                    long.TryParse(ExtractVdfValue(txt, "LastPlayed"), out long acfLastPlayed);

                    string fullDir = !string.IsNullOrWhiteSpace(installLeaf)
                        ? Path.Combine(steamapps, "common", installLeaf)
                        : "";

                    playtimeAndOpts.TryGetValue(appId, out var lcfg);
                    int playMin = lcfg.PlaytimeMin;
                    long lastPlayed = lcfg.LastPlayedUnix > 0 ? lcfg.LastPlayedUnix : acfLastPlayed;
                    string launchOpts = lcfg.LaunchOptions ?? "";

                    bool isFav = favorites.Contains(appId);
                    collectionsByApp.TryGetValue(appId, out var colls);

                    var entry = new SteamAppStats(
                        appId,
                        name,
                        fullDir,
                        libRoot,
                        sizeBytes,
                        stateFlags,
                        dlDone,
                        dlTotal,
                        playMin,
                        lastPlayed,
                        launchOpts,
                        isFav,
                        colls ?? new List<string>(),
                        ExtractVdfValue(txt,"buildid"),
                        ExtractVdfValue(txt,"TargetBuildID")
                    );

                    byApp[appId] = entry;
                    if (!string.IsNullOrWhiteSpace(fullDir))
                        byDir[fullDir.TrimEnd('\\')] = entry;
                }
                catch { }
            }
        }

        _steamByAppId = byApp;
        _steamByDir = byDir;
        _lastSteamScan = DateTime.UtcNow;
        return (byApp, byDir);
    }

    public static List<string> GetSteamLibraryRoots()
    {
        // An isolated library may explicitly provide a local fixture. Never discover
        // host drives or follow the user's libraryfolders.vdf in this mode.
        if (PcProfileManager.PortableIsolatedMode)
            return Directory.Exists(SteamRoot) ? [SteamRoot] : [];
        var roots = new List<string> { SteamRoot };
        string vdf = Path.Combine(SteamRoot, @"steamapps\libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            try
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), @"""path""\s+""([^""]+)"""))
                {
                    string p = m.Groups[1].Value.Replace(@"\\", @"\");
                    if (Directory.Exists(p) && !roots.Contains(p, StringComparer.OrdinalIgnoreCase))
                        roots.Add(p);
                }
            }
            catch { }
        }
        try
        {
            foreach (var drv in DriveInfo.GetDrives())
            {
                if (drv.DriveType != DriveType.Fixed || !drv.IsReady) continue;
                string cand = Path.Combine(drv.RootDirectory.FullName, "SteamLibrary");
                if (Directory.Exists(cand) && !roots.Contains(cand, StringComparer.OrdinalIgnoreCase))
                    roots.Add(cand);
            }
        }
        catch { }
        return roots.Where(Directory.Exists).ToList();
    }

    private static string ExtractVdfValue(string vdfText, string key)
    {
        var m = Regex.Match(vdfText, $@"(?i)""{Regex.Escape(key)}""\s+""([^""]*)""");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static Dictionary<string, (int PlaytimeMin, long LastPlayedUnix, string LaunchOptions)> ParseSteamLocalConfig()
    {
        var candidates = new List<string>();
        string activePath = Path.Combine(SteamRoot, $@"userdata\{ActiveSteamUserId}\config\localconfig.vdf");
        if (File.Exists(activePath)) candidates.Add(activePath);
        string udRoot = Path.Combine(SteamRoot, "userdata");
        if (Directory.Exists(udRoot))
        {
            foreach (var dir in Directory.EnumerateDirectories(udRoot))
            {
                string lc = Path.Combine(dir, "config", "localconfig.vdf");
                if (File.Exists(lc) && !candidates.Contains(lc, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(lc);
            }
        }

        // Union max playtime & last-played across local household accounts (matching ParseSteamOfflineUserStats)
        // while prioritizing activePath's custom LaunchOptions when set.
        var merged = new Dictionary<string, (int PlaytimeMin, long LastPlayedUnix, string LaunchOptions)>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in candidates)
        {
            bool isActive = path.Equals(activePath, StringComparison.OrdinalIgnoreCase);
            var cur = ParseSingleLocalConfig(path);
            foreach (var kv in cur)
            {
                if (!merged.TryGetValue(kv.Key, out var prev))
                {
                    merged[kv.Key] = kv.Value;
                }
                else
                {
                    string opts = isActive && !string.IsNullOrWhiteSpace(kv.Value.LaunchOptions)
                        ? kv.Value.LaunchOptions
                        : (!string.IsNullOrWhiteSpace(prev.LaunchOptions) ? prev.LaunchOptions : kv.Value.LaunchOptions);
                    merged[kv.Key] = (
                        Math.Max(prev.PlaytimeMin, kv.Value.PlaytimeMin),
                        Math.Max(prev.LastPlayedUnix, kv.Value.LastPlayedUnix),
                        opts);
                }
            }
        }
        return merged;
    }

    private static Dictionary<string, (int PlaytimeMin, long LastPlayedUnix, string LaunchOptions)> ParseSingleLocalConfig(string path)
    {
        var dict = new Dictionary<string, (int, long, string)>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return dict;

        try
        {
            string[] lines = File.ReadAllLines(path);
            bool inAppsSection = false;
            int appsBraceDepth = 0;
            int braceDepth = 0;
            string? currentAppId = null;
            int currentAppDepth = 0;
            int playMin = 0;
            long lastPlayed = 0;
            string launchOpts = "";

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;

                if (line == "{")
                {
                    braceDepth++;
                    continue;
                }
                if (line == "}")
                {
                    if (currentAppId != null && braceDepth == currentAppDepth)
                    {
                        if (playMin > 0 || lastPlayed > 0 || !string.IsNullOrEmpty(launchOpts))
                            dict[currentAppId] = (playMin, lastPlayed, launchOpts);
                        currentAppId = null;
                    }
                    if (inAppsSection && braceDepth == appsBraceDepth)
                    {
                        inAppsSection = false;
                    }
                    braceDepth--;
                    continue;
                }

                if (!inAppsSection && line.Equals("\"apps\"", StringComparison.OrdinalIgnoreCase))
                {
                    // Verify next non-empty line is {
                    inAppsSection = true;
                    appsBraceDepth = braceDepth + 1;
                    continue;
                }

                if (inAppsSection)
                {
                    if (braceDepth == appsBraceDepth && line.StartsWith('"') && line.EndsWith('"'))
                    {
                        string token = line.Trim('"');
                        if (token.All(char.IsDigit) && token.Length > 0)
                        {
                            currentAppId = token;
                            currentAppDepth = braceDepth + 1;
                            playMin = 0;
                            lastPlayed = 0;
                            launchOpts = "";
                            continue;
                        }
                    }

                    if (currentAppId != null && braceDepth == currentAppDepth)
                    {
                        var kv = Regex.Match(line, @"^""([^""]+)""\s+""(.*)""$");
                        if (kv.Success)
                        {
                            string k = kv.Groups[1].Value;
                            string v = kv.Groups[2].Value;
                            if (k.Equals("Playtime", StringComparison.OrdinalIgnoreCase))
                                int.TryParse(v, out playMin);
                            else if (k.Equals("LastPlayed", StringComparison.OrdinalIgnoreCase))
                                long.TryParse(v, out lastPlayed);
                            else if (k.Equals("LaunchOptions", StringComparison.OrdinalIgnoreCase))
                                launchOpts = v.Replace(@"\""", "\"");
                        }
                    }
                }
            }
        }
        catch { }

        return dict;
    }

    private static (HashSet<string> Favorites, Dictionary<string, List<string>> CollectionsByApp) ParseSteamCollections()
    {
        var favs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var colls = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string path = Path.Combine(SteamRoot, $@"userdata\{ActiveSteamUserId}\config\cloudstorage\cloud-storage-namespace-1.json");
        if (!File.Exists(path)) return (favs, colls);

        try
        {
            var arr = JsonNode.Parse(File.ReadAllText(path))?.AsArray();
            if (arr == null) return (favs, colls);

            foreach (var tuple in arr)
            {
                if (tuple is not JsonArray pair || pair.Count < 2) continue;
                string key = pair[0]?.GetValue<string>() ?? "";
                if (!key.StartsWith("user-collections.", StringComparison.OrdinalIgnoreCase)) continue;
                var meta = pair[1]?.AsObject();
                if (meta == null || (meta["is_deleted"]?.GetValue<bool>() ?? false)) continue;

                string? valJson = meta["value"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(valJson)) continue;

                var valObj = JsonNode.Parse(valJson)?.AsObject();
                string collName = valObj?["name"]?.GetValue<string>() ?? "";
                bool isFavColl = key.Equals("user-collections.favorite", StringComparison.OrdinalIgnoreCase)
                              || collName.Equals("Favorites", StringComparison.OrdinalIgnoreCase);

                if (valObj?["added"] is JsonArray added)
                {
                    foreach (var idNode in added)
                    {
                        string aid = idNode?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(aid)) continue;
                        if (isFavColl) favs.Add(aid);
                        else if (!string.IsNullOrWhiteSpace(collName))
                        {
                            if (!colls.TryGetValue(aid, out var l)) { l = new List<string>(); colls[aid] = l; }
                            if (!l.Contains(collName)) l.Add(collName);
                        }
                    }
                }
            }
        }
        catch { }

        return (favs, colls);
    }

    public object GetSteamStatusAndDownloads()
    {
        var (byApp, _) = GetSteamLibraryData(force: true);
        var activeDownloads = new List<object>();
        var queuedUpdates = new List<object>();

        foreach (var a in byApp.Values)
        {
            bool isSharedOnlyInstalled = (a.StateFlags & 64) != 0 && (a.StateFlags & 4) != 0 && a.BytesToDownload == 0;
            if (isSharedOnlyInstalled && !a.CheckLauncher) continue; // HL2 Lost Coast/Ep1/Ep2 merged into HL2 shared depot, NOT paused downloads

            bool isActivelyDownloading = a.PendingBytes && (a.StateFlags & (1024|512))!=0;
            if (!isActivelyDownloading && !a.CheckLauncher) continue;
            string statusLabel = isActivelyDownloading ? "Downloading" : a.Queued ? "Update indicated" : "Check Steam";

            var row = new
            {
                a.AppId,
                a.Name,
                a.LibraryRoot,
                a.StateFlags,
                a.UpdateFlag,a.PendingBytes,a.DifferentTarget,a.BuildId,a.TargetBuildId,
                statusLabel,
                downloadedGb = Math.Round(a.BytesDownloaded / (1024.0 * 1024 * 1024), 2),
                totalGb = Math.Round(a.BytesToDownload / (1024.0 * 1024 * 1024), 2),
                totalMb = Math.Round(a.BytesToDownload / (1024.0 * 1024), 1),
                pct = a.BytesToDownload > 0 ? Math.Round((double)a.BytesDownloaded / a.BytesToDownload * 100.0, 1) : 0
            };

            if (isActivelyDownloading) activeDownloads.Add(row);
            else queuedUpdates.Add(row);
        }

        bool steamRunning = ActiveProcessSnapshotService.IsProcessRunning("steam");
        return new
        {
            steamRunning,
            installedSteamGames = byApp.Count,
            libraryCount = GetSteamLibraryRoots().Count,
            favoritesCount = byApp.Values.Count(x => x.IsFavorite),
            totalPlaytimeHours = Math.Round(byApp.Values.Sum(x => x.PlaytimeMinutes) / 60.0, 1),
            activeDownloads,
            queuedUpdates
        };
    }

    // --- 2. COVER ART, HERO BANNER & TRANSPARENT LOGO RESOLVER (PLAYNITE + STEAM DUAL-LAYOUT + EPIC + HYDRA) ---
    private Dictionary<string, (string CoverRel, string HeroRel)>? _playniteArtCache;
    private DateTime _playniteArtLoadedUtc = DateTime.MinValue;
    private Dictionary<string, (string CoverUrl, string HeroUrl)>? _epicArtCache;
    private readonly Lock _artCacheLock = new();

    private static string NormArtKey(string? s) =>
        string.IsNullOrWhiteSpace(s) ? "" : Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", "");

    private Dictionary<string, (string CoverRel, string HeroRel)> GetPlayniteArtIndex()
    {
        lock (_artCacheLock)
        {
            if (_playniteArtCache != null && (DateTime.UtcNow - _playniteArtLoadedUtc).TotalSeconds < 60)
                return _playniteArtCache;

            var dict = new Dictionary<string, (string CoverRel, string HeroRel)>(StringComparer.OrdinalIgnoreCase);
            string migratedSnap = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\ucc-migrated-library-snapshot.json");
            string snapPath = File.Exists(migratedSnap)
                ? migratedSnap
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Playnite\ExtensionsData\ultimate_library_snapshot.json");
            if (File.Exists(snapPath))
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(snapPath)) is JsonArray arr)
                    {
                        foreach (var item in arr.OfType<JsonObject>())
                        {
                            string id = item["id"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(id)) continue;
                            string cov = item["coverImage"]?.GetValue<string>() ?? "";
                            string bg = item["backgroundImage"]?.GetValue<string>() ?? "";
                            if (!string.IsNullOrWhiteSpace(cov) || !string.IsNullOrWhiteSpace(bg))
                                dict[id] = (cov, bg);
                        }
                    }
                }
                catch { }
            }
            _playniteArtCache = dict;
            _playniteArtLoadedUtc = DateTime.UtcNow;
            return dict;
        }
    }

    private Dictionary<string, (string CoverUrl, string HeroUrl)> GetEpicArtIndex()
    {
        lock (_artCacheLock)
        {
            if (_epicArtCache != null) return _epicArtCache;

            var dict = new Dictionary<string, (string CoverUrl, string HeroUrl)>(StringComparer.OrdinalIgnoreCase);
            string migratedEpicIdx = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\epic-art-index.json");
            if (File.Exists(migratedEpicIdx))
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(migratedEpicIdx)) is JsonObject idxObj)
                    {
                        foreach (var kv in idxObj)
                        {
                            if (kv.Value is JsonObject pairObj)
                            {
                                string c = pairObj["cover"]?.GetValue<string>() ?? "";
                                string h = pairObj["hero"]?.GetValue<string>() ?? "";
                                if (!string.IsNullOrEmpty(c) || !string.IsNullOrEmpty(h))
                                    dict[kv.Key] = (c, h);
                            }
                        }
                    }
                }
                catch { }
                if (dict.Count > 0)
                {
                    _epicArtCache = dict;
                    return dict;
                }
            }

            string epicCacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Playnite\ExtensionsData\00000002-dbd1-46c6-b5d0-b1ba559d10e4\catalogcache");
            if (Directory.Exists(epicCacheDir))
            {
                foreach (var file in Directory.EnumerateFiles(epicCacheDir, "*.json"))
                {
                    try
                    {
                        if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject root) continue;
                        foreach (var kv in root)
                        {
                            if (kv.Value is not JsonObject entry) continue;
                            string tall = "", wide = "";
                            if (entry["keyImages"] is JsonArray imgs)
                            {
                                foreach (var img in imgs.OfType<JsonObject>())
                                {
                                    string t = img["type"]?.GetValue<string>() ?? "";
                                    string u = img["url"]?.GetValue<string>() ?? "";
                                    if (string.IsNullOrWhiteSpace(u)) continue;
                                    if (t.Equals("DieselGameBoxTall", StringComparison.OrdinalIgnoreCase) ||
                                        t.Equals("OfferImageTall", StringComparison.OrdinalIgnoreCase))
                                        tall = u;
                                    else if (t.Equals("DieselGameBox", StringComparison.OrdinalIgnoreCase) ||
                                             t.Equals("OfferImageWide", StringComparison.OrdinalIgnoreCase) ||
                                             t.Equals("DieselStoreFrontWide", StringComparison.OrdinalIgnoreCase))
                                        wide = u;
                                    else if (string.IsNullOrEmpty(tall) && t.Equals("Thumbnail", StringComparison.OrdinalIgnoreCase))
                                        tall = u;
                                }
                            }
                            if (string.IsNullOrEmpty(tall) && string.IsNullOrEmpty(wide)) continue;
                            if (string.IsNullOrEmpty(tall)) tall = wide;
                            if (string.IsNullOrEmpty(wide)) wide = tall;

                            var pair = (tall, wide);
                            string cid = entry["id"]?.GetValue<string>() ?? "";
                            string ns = entry["namespace"]?.GetValue<string>() ?? "";
                            string title = entry["title"]?.GetValue<string>() ?? "";
                            if (!string.IsNullOrWhiteSpace(cid)) dict[cid] = pair;
                            if (!string.IsNullOrWhiteSpace(ns)) dict.TryAdd(ns, pair);
                            string normTitle = NormArtKey(title);
                            if (!string.IsNullOrWhiteSpace(normTitle)) dict.TryAdd("title:" + normTitle, pair);

                            if (entry["releaseInfo"] is JsonArray rels)
                            {
                                foreach (var r in rels.OfType<JsonObject>())
                                {
                                    string appId = r["appId"]?.GetValue<string>() ?? "";
                                    if (!string.IsNullOrWhiteSpace(appId)) dict[appId] = pair;
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            _epicArtCache = dict;
            return dict;
        }
    }

    public (string? LocalFilePath, string? RedirectUrl, string ContentType) ResolveGameArt(
        string? playniteId, string? steamAppId, string kind = "cover", string? storeGameId = null, string? title = null)
    {
        // kind: "cover" | "hero" | "logo"

        // A. Migrated Standalone Vault Transparent Logo (first) -> Playnite ExtraMetadata fallback
        if (kind == "logo" && !string.IsNullOrWhiteSpace(playniteId))
        {
            string migratedLogo = Path.Combine(ProcessRunner.GameToolsDir, $@"ControlCenter\migrated-art-vault\logos\{playniteId}\Logo.png");
            if (File.Exists(migratedLogo))
                return (migratedLogo, null, "image/png");

            string extraLogo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                $@"Playnite\ExtraMetadata\games\{playniteId}\Logo.png");
            if (File.Exists(extraLogo))
                return (extraLogo, null, "image/png");
        }

        // B. Steam User Custom Grid & Steam LibraryCache (supports BOTH direct <appid>\ and nested 40-hex SHA1 <appid>\<sha1>\)
        if (!string.IsNullOrWhiteSpace(steamAppId) && steamAppId.All(char.IsDigit))
        {
            string gridDir = Path.Combine(SteamRoot, $@"userdata\{ActiveSteamUserId}\config\grid");
            if (Directory.Exists(gridDir))
            {
                string[] gridPatterns = kind switch
                {
                    "hero" => new[] { $"{steamAppId}_hero.png", $"{steamAppId}_hero.jpg" },
                    "logo" => new[] { $"{steamAppId}_logo.png" },
                    _ => new[] { $"{steamAppId}p.png", $"{steamAppId}p.jpg", $"{steamAppId}p.webp", $"{steamAppId}.png", $"{steamAppId}.jpg" }
                };
                foreach (var gp in gridPatterns)
                {
                    string p = Path.Combine(gridDir, gp);
                    if (File.Exists(p)) return (p, null, MimeFor(p));
                }
            }

            string appCacheDir = Path.Combine(SteamRoot, $@"appcache\librarycache\{steamAppId}");
            if (Directory.Exists(appCacheDir))
            {
                string[] targetNames = kind switch
                {
                    "hero" => new[] { "library_hero.jpg", "library_hero.png", "header.jpg" },
                    "logo" => new[] { "logo.png" },
                    _ => new[] { "library_600x900.jpg", "library_capsule.jpg", "library_600x900.png", "library_header.jpg", "header.jpg" }
                };

                // Layout A: direct file under librarycache\<appid>\
                foreach (var tn in targetNames)
                {
                    string direct = Path.Combine(appCacheDir, tn);
                    if (File.Exists(direct)) return (direct, null, MimeFor(direct));
                }

                // Layout B: 1-level SHA1 subdirectories librarycache\<appid>\<sha1>\
                try
                {
                    var subDirs = Directory.GetDirectories(appCacheDir);
                    foreach (var tn in targetNames)
                    {
                        string? nested = subDirs
                            .Select(sd => Path.Combine(sd, tn))
                            .Where(File.Exists)
                            .OrderByDescending(File.GetLastWriteTimeUtc)
                            .FirstOrDefault();
                        if (nested != null) return (nested, null, MimeFor(nested));
                    }
                }
                catch { }
            }

            // Legacy Hydra local assets folder check
            string hydraAssetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                $@"hydralauncher\Assets\steam-{steamAppId}");
            if (Directory.Exists(hydraAssetDir))
            {
                string hFile = Path.Combine(hydraAssetDir, kind == "hero" ? "hero.jpg" : (kind == "logo" ? "logo.png" : "library.jpg"));
                if (File.Exists(hFile)) return (hFile, null, MimeFor(hFile));
            }
        }

        // C. Migrated Standalone Art Vault (first) -> Playnite library\files\<PlayniteGuid>\* fallback
        if (!string.IsNullOrWhiteSpace(playniteId) && Guid.TryParse(playniteId, out _))
        {
            string[] candidateRoots =
            {
                Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\migrated-art-vault\files"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Playnite\library\files")
            };
            var pnIndex = GetPlayniteArtIndex();
            foreach (var filesRoot in candidateRoots)
            {
                if (!Directory.Exists(filesRoot)) continue;
                if (pnIndex.TryGetValue(playniteId, out var relPair))
                {
                    string preferredRel = kind == "hero"
                        ? (!string.IsNullOrWhiteSpace(relPair.HeroRel) ? relPair.HeroRel : relPair.CoverRel)
                        : (!string.IsNullOrWhiteSpace(relPair.CoverRel) ? relPair.CoverRel : relPair.HeroRel);
                    if (!string.IsNullOrWhiteSpace(preferredRel) && !preferredRel.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        string exactPath = Path.Combine(filesRoot, preferredRel.TrimStart('\\', '/'));
                        if (File.Exists(exactPath))
                            return (exactPath, null, MimeFor(exactPath));
                    }
                    else if (!string.IsNullOrWhiteSpace(preferredRel) && preferredRel.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    {
                        return (null, preferredRel, "");
                    }
                }

                string pnDir = Path.Combine(filesRoot, playniteId);
                if (Directory.Exists(pnDir))
                {
                    try
                    {
                        var imgs = Directory.GetFiles(pnDir)
                            .Where(f =>
                            {
                                string ext = Path.GetExtension(f);
                                return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                                    || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                                    || ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                                    || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
                            })
                            .OrderBy(f => new FileInfo(f).Length)
                            .ToList();

                        if (imgs.Count > 0)
                        {
                            string chosen = kind == "hero" ? imgs[^1] : imgs[0];
                            return (chosen, null, MimeFor(chosen));
                        }
                    }
                    catch { }
                }
            }
        }

        // D. Epic Games Store Playnite CatalogCache (1200x1600 DieselGameBoxTall & 2560x1440 DieselGameBox)
        var epicIndex = GetEpicArtIndex();
        if (!string.IsNullOrWhiteSpace(storeGameId) && epicIndex.TryGetValue(storeGameId, out var epicById))
        {
            return (null, kind == "hero" ? epicById.HeroUrl : epicById.CoverUrl, "");
        }
        string normT = NormArtKey(title);
        if (!string.IsNullOrWhiteSpace(normT) && epicIndex.TryGetValue("title:" + normT, out var epicByTitle))
        {
            return (null, kind == "hero" ? epicByTitle.HeroUrl : epicByTitle.CoverUrl, "");
        }

        // E. Steam CDN Fallback if Steam AppID is known
        if (!string.IsNullOrWhiteSpace(steamAppId) && steamAppId.All(char.IsDigit))
        {
            string cdn = kind switch
            {
                "hero" => $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{steamAppId}/library_hero.jpg",
                "logo" => $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{steamAppId}/logo.png",
                _ => $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{steamAppId}/library_600x900.jpg"
            };
            return (null, cdn, "");
        }

        return (null, null, "");
    }

    private static string MimeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        _ => "image/jpeg"
    };

    // --- 3. HYDRA NEO 225,000+ GAME CATALOGUE SEARCH, HOT FEED, SERVER-SIDE FACETS & CUSTOM JSON FEEDS ---
    private static readonly (int Id, string Name)[] BuiltInSteamTags =
    {
        (19, "Action"), (21, "Adventure"), (122, "RPG"), (492, "Indie"), (597, "Casual"), (599, "Simulation"),
        (9, "Strategy"), (699, "Racing"), (701, "Sports"), (128, "Massively Multiplayer"), (4182, "Singleplayer"),
        (3859, "Multiplayer"), (1685, "Co-op"), (3843, "Online Co-Op"), (3841, "Local Co-Op"), (7368, "Local Multiplayer"),
        (4840, "4 Player Local"), (1695, "Open World"), (29482, "Souls-like"), (1716, "Rogue-like"), (3959, "Rogue-lite"),
        (1628, "Metroidvania"), (1667, "Horror"), (3978, "Survival Horror"), (1662, "Survival"), (1742, "Story Rich"),
        (1664, "Puzzle"), (1625, "Platformer"), (5379, "2D Platformer"), (5395, "3D Platformer"), (1774, "Shooter"),
        (1663, "FPS"), (3814, "Third-Person Shooter"), (1687, "Stealth"), (1646, "Hack and Slash"), (4231, "Action RPG"),
        (4434, "JRPG"), (21725, "Tactical RPG"), (1677, "Turn-Based"), (1741, "Turn-Based Strategy"), (4325, "Turn-Based Combat"),
        (1676, "RTS"), (3813, "Real Time Tactics"), (4328, "City Builder"), (7332, "Base Building"), (8945, "Resource Management"),
        (255534, "Automation"), (1702, "Crafting"), (1643, "Building"), (3810, "Sandbox"), (3942, "Sci-fi"),
        (4115, "Cyberpunk"), (1684, "Fantasy"), (4604, "Dark Fantasy"), (4085, "Anime"), (3871, "2D"), (4191, "3D"),
        (3964, "Pixel Graphics"), (4166, "Atmospheric"), (1756, "Great Soundtrack"), (4026, "Difficult"), (4136, "Funny"),
        (1719, "Comedy"), (4947, "Romance"), (1721, "Psychological Horror"), (5716, "Mystery"), (5613, "Detective"),
        (6426, "Choices Matter"), (6971, "Multiple Endings"), (11014, "Visual Novel"), (1666, "Card Game"),
        (791774, "Card Battler"), (32322, "Deckbuilding"), (17389, "Tabletop"), (1770, "Board Game"), (1734, "Fast-Paced"),
        (4637, "Top-Down Shooter"), (4255, "Shoot 'Em Up"), (4885, "Bullet Hell"), (1773, "Arcade"), (4004, "Retro"),
        (1743, "Fighting"), (4158, "Beat 'em up"), (1697, "Third Person"), (3839, "First-Person"), (21978, "VR"),
        (7481, "Controller"), (4747, "Character Customization"), (1755, "Space"), (3987, "Historical"), (4172, "Medieval"),
        (1678, "War"), (4168, "Military"), (1659, "Zombies"), (3835, "Post-apocalyptic"), (1647, "Western"),
        (4175, "Realistic"), (5350, "Family Friendly"), (1654, "Relaxing"), (97376, "Cozy")
    };

    private static readonly ConcurrentDictionary<int, string> SteamTagNameById = InitBuiltInSteamTags();
    private static readonly ConcurrentDictionary<string, int> SteamTagIdByNormName = InitBuiltInSteamTagLookup();
    private static int _steamTagsWarmStarted;

    private static string NormTagToken(string? s) =>
        Regex.Replace((s ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9]", "");

    private static ConcurrentDictionary<int, string> InitBuiltInSteamTags()
    {
        var d = new ConcurrentDictionary<int, string>();
        foreach (var (id, name) in BuiltInSteamTags) d[id] = name;
        return d;
    }

    private static ConcurrentDictionary<string, int> InitBuiltInSteamTagLookup()
    {
        var d = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in BuiltInSteamTags)
        {
            d[name] = id;
            string norm = NormTagToken(name);
            if (!string.IsNullOrEmpty(norm)) d[norm] = id;
        }
        return d;
    }

    private static async Task EnsureSteamPopularTagsLoadedAsync()
    {
        if (Interlocked.Exchange(ref _steamTagsWarmStarted, 1) == 1) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            string raw = await SteamStoreHttp.GetStringAsync("https://store.steampowered.com/tagdata/populartags/english", cts.Token);
            var arr = JsonNode.Parse(raw)?.AsArray();
            if (arr != null)
            {
                foreach (var el in arr.OfType<JsonObject>())
                {
                    int id = el["tagid"]?.GetValue<int>() ?? 0;
                    string nm = el["name"]?.GetValue<string>() ?? "";
                    if (id > 0 && !string.IsNullOrWhiteSpace(nm))
                    {
                        SteamTagNameById[id] = nm;
                        SteamTagIdByNormName[nm] = id;
                        string norm = NormTagToken(nm);
                        if (!string.IsNullOrEmpty(norm)) SteamTagIdByNormName[norm] = id;
                    }
                }
            }
        }
        catch { }
    }

    public static int[] ResolveSteamTagIds(string[]? rawTags)
    {
        if (rawTags is not { Length: > 0 }) return Array.Empty<int>();
        var resolved = new List<int>();
        foreach (var raw in rawTags)
        {
            string t = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(t)) continue;
            if (int.TryParse(t, out int directId) && directId > 0)
            {
                if (!resolved.Contains(directId)) resolved.Add(directId);
                continue;
            }
            if (SteamTagIdByNormName.TryGetValue(t, out int exactId) || SteamTagIdByNormName.TryGetValue(NormTagToken(t), out exactId))
            {
                if (!resolved.Contains(exactId)) resolved.Add(exactId);
                continue;
            }
            string needle = NormTagToken(t);
            if (needle.Length >= 3)
            {
                var fuzzy = SteamTagNameById.FirstOrDefault(kv => NormTagToken(kv.Value).Contains(needle, StringComparison.OrdinalIgnoreCase));
                if (fuzzy.Key > 0 && !resolved.Contains(fuzzy.Key))
                    resolved.Add(fuzzy.Key);
            }
        }
        return resolved.ToArray();
    }

    private static List<string> ExtractTagsFromSearchVector(string? searchVector)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(searchVector)) return list;
        foreach (Match m in Regex.Matches(searchVector, @"'(\d{1,7})':\d+[A-Z]"))
        {
            if (int.TryParse(m.Groups[1].Value, out int tid) && SteamTagNameById.TryGetValue(tid, out var tagName))
            {
                if (!list.Contains(tagName, StringComparer.OrdinalIgnoreCase))
                    list.Add(tagName);
            }
        }
        return list;
    }

    public async Task<object> SearchHydraCatalogueAsync(
        string query,
        int take = 48,
        int skip = 0,
        string[]? genres = null,
        string[]? tags = null,
        string[]? developers = null,
        string[]? publishers = null,
        string[]? deckCompatibility = null,
        string sortBy = "popularity",
        string sortOrder = "desc",
        string[]? protonTiers = null)
    {
        var customOfflineMatches = (!string.IsNullOrWhiteSpace(query) && _hydraParity != null)
            ? _hydraParity.MatchCustomJsonSourcesForGame(query, 24)
            : new List<object>();

        try
        {
            take = Math.Clamp(take, 6, 72);
            skip = Math.Max(0, skip);
            await EnsureSteamPopularTagsLoadedAsync();

            string rawSort = (sortBy ?? "popularity").Trim().ToLowerInvariant();
            if (rawSort == "year_asc")
            {
                rawSort = "year";
                sortOrder = "asc";
            }
            bool isAsc = string.Equals(sortOrder, "asc", StringComparison.OrdinalIgnoreCase);

            // Map unified UI sort keys cleanly to Hydra's server enum: 'popularity' | 'reviewScore' | 'alphabetical' | 'hydraScore' | 'releaseDate'
            string hydraSortBy = rawSort switch
            {
                "year" or "releasedate" or "release_date" => "releaseDate",
                "title" or "name" or "alphabetical" => "alphabetical",
                "score" or "reviewscore" or "bayesian" or "votes" => "reviewScore",
                "hydrascore" => "hydraScore",
                _ => "popularity"
            };
            bool isComputedPostSort = rawSort is "match" or "metacritic" or "bayesian" or "votes" or "esthours" or "size";
            string hydraSortOrder = isComputedPostSort ? "desc" : (isAsc ? "asc" : "desc");

            var sourceIds = ResolveMergedHydraSourceIds();
            var resolvedTagIds = ResolveSteamTagIds(tags);
            var normalizedDeck = (deckCompatibility ?? Array.Empty<string>())
                .Select(d => d.Trim().ToLowerInvariant())
                .Where(d => d.Length > 0)
                .Distinct()
                .ToArray();
            var normalizedProton = (protonTiers ?? Array.Empty<string>())
                .Select(p => p.Trim().ToLowerInvariant())
                .Where(p => p.Length > 0)
                .Distinct()
                .ToArray();
            bool hasRawTags = tags is { Length: > 0 };
            bool hasFacets = (genres is { Length: > 0 }) || hasRawTags || (developers is { Length: > 0 }) || (publishers is { Length: > 0 }) || (normalizedDeck.Length > 0) || (normalizedProton.Length > 0);
            bool isHotBrowse = string.IsNullOrWhiteSpace(query) && !hasFacets && hydraSortBy == "popularity" && hydraSortOrder == "desc" && !isComputedPostSort;

            // If user typed an unrecognized tag string that didn't map to a Steam tagid, fold it into title query rather than sending invalid string to Hydra!
            string effectiveTitle = (query ?? "").Trim();
            if (hasRawTags && resolvedTagIds.Length == 0 && string.IsNullOrWhiteSpace(effectiveTitle))
                effectiveTitle = string.Join(' ', tags!.Select(x => x.Trim()));

            var payload = new
            {
                title = effectiveTitle,
                sortBy = hydraSortBy,
                sortOrder = hydraSortOrder,
                downloadSourceFingerprints = Array.Empty<string>(),
                downloadSourceIds = sourceIds,
                tags = resolvedTagIds,
                publishers = publishers ?? Array.Empty<string>(),
                genres = genres ?? Array.Empty<string>(),
                developers = developers ?? Array.Empty<string>(),
                protondbSupportBadges = normalizedProton,
                deckCompatibility = normalizedDeck,
                take,
                skip
            };

            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync($"{HydraApiBase}/catalogue/search", content);
            string body = await resp.Content.ReadAsStringAsync();

            if (!resp.IsSuccessStatusCode && isHotBrowse)
            {
                // Fallback to /catalogue/hot if /catalogue/search is temporarily degraded
                string qs = string.Join("&", sourceIds.Select(id => $"downloadSourceIds[]={Uri.EscapeDataString(id)}"));
                string hotUrl = $"{HydraApiBase}/catalogue/hot?take={take}&skip={skip}&{qs}";
                string hotJson = await Http.GetStringAsync(hotUrl);
                var hotNode = JsonNode.Parse(hotJson);
                var hotItems = await NormalizeAndHydrateHydraItemsAsync(hotNode);
                return new
                {
                    ok = true,
                    mode = "hot",
                    skip,
                    take,
                    hasMore = hotItems.Count >= take,
                    sourcesActive = sourceIds.Length,
                    customJsonMatches = customOfflineMatches,
                    items = hotItems
                };
            }

            if (!resp.IsSuccessStatusCode)
                return new { ok = customOfflineMatches.Count > 0, mode = "offline-json", customJsonMatches = customOfflineMatches, items = Array.Empty<object>(), message = $"Hydra search HTTP {(int)resp.StatusCode}: {body}" };

            var root = JsonNode.Parse(body);
            int totalCount = root?["count"]?.GetValue<int>() ?? 0;
            var searchItems = await NormalizeAndHydrateHydraItemsAsync(root?["edges"] ?? root);

            // Auto-relax active facet filters (genre/tag/dev/deck) if an explicit title search returns 0 hits!
            bool autoRelaxed = false;
            string relaxedNote = "";
            if (!string.IsNullOrWhiteSpace(query) && hasFacets && searchItems.Count == 0)
            {
                var relaxedPayload = new
                {
                    title = query.Trim(),
                    sortBy = "popularity",
                    sortOrder = "desc",
                    downloadSourceFingerprints = Array.Empty<string>(),
                    downloadSourceIds = sourceIds,
                    tags = Array.Empty<int>(),
                    publishers = Array.Empty<string>(),
                    genres = Array.Empty<string>(),
                    developers = Array.Empty<string>(),
                    protondbSupportBadges = Array.Empty<string>(),
                    deckCompatibility = Array.Empty<string>(),
                    take,
                    skip
                };
                using var rContent = new StringContent(JsonSerializer.Serialize(relaxedPayload), Encoding.UTF8, "application/json");
                using var rResp = await Http.PostAsync($"{HydraApiBase}/catalogue/search", rContent);
                if (rResp.IsSuccessStatusCode)
                {
                    var rRoot = JsonNode.Parse(await rResp.Content.ReadAsStringAsync());
                    var rItems = await NormalizeAndHydrateHydraItemsAsync(rRoot?["edges"] ?? rRoot);
                    if (rItems.Count > 0)
                    {
                        searchItems = rItems;
                        totalCount = rRoot?["count"]?.GetValue<int>() ?? rItems.Count;
                        autoRelaxed = true;
                        relaxedNote = $"No match under active Genre/Tag/Deck filters for '{query.Trim()}' — auto-expanded to all games ({totalCount} found).";
                    }
                }
            }

            if (hydraSortBy == "releaseDate" && hydraSortOrder == "asc")
            {
                // Strip placeholder 0-year rows so Oldest First always starts with true 1980s/1990s classics
                searchItems = searchItems.Where(x => (int)((dynamic)x).releaseYear > 0).ToList();
            }
            else if (isComputedPostSort)
            {
                static double BayesGame(dynamic x)
                {
                    double r = (int)x.scorePct;
                    double v = (int)x.voteCount;
                    if (r <= 0 || v <= 0) return 0;
                    const double m = 1500.0;
                    return (v / (v + m)) * r + (m / (v + m)) * 78.0;
                }
                searchItems = rawSort switch
                {
                    "match" => (isAsc
                        ? searchItems.OrderBy(x => (int)((dynamic)x).matchPct)
                        : searchItems.OrderByDescending(x => (int)((dynamic)x).matchPct).ThenByDescending(x => (int)((dynamic)x).metacriticScore)).ToList(),
                    "metacritic" => (isAsc
                        ? searchItems.OrderBy(x => (int)((dynamic)x).metacriticScore <= 0 ? 1 : 0).ThenBy(x => (int)((dynamic)x).metacriticScore)
                        : searchItems.OrderBy(x => (int)((dynamic)x).metacriticScore <= 0 ? 1 : 0).ThenByDescending(x => (int)((dynamic)x).metacriticScore)).ToList(),
                    "bayesian" => (isAsc
                        ? searchItems.OrderBy(x => BayesGame(x) <= 0 ? 1 : 0).ThenBy(x => BayesGame(x))
                        : searchItems.OrderBy(x => BayesGame(x) <= 0 ? 1 : 0).ThenByDescending(x => BayesGame(x))).ToList(),
                    "votes" => (isAsc
                        ? searchItems.OrderBy(x => (int)((dynamic)x).voteCount <= 0 ? 1 : 0).ThenBy(x => (int)((dynamic)x).voteCount)
                        : searchItems.OrderBy(x => (int)((dynamic)x).voteCount <= 0 ? 1 : 0).ThenByDescending(x => (int)((dynamic)x).voteCount)).ToList(),
                    "esthours" => (isAsc
                        ? searchItems.OrderBy(x => (double)((dynamic)x).estHours <= 0 ? 1 : 0).ThenBy(x => (double)((dynamic)x).estHours)
                        : searchItems.OrderBy(x => (double)((dynamic)x).estHours <= 0 ? 1 : 0).ThenByDescending(x => (double)((dynamic)x).estHours)).ToList(),
                    "size" => (isAsc
                        ? searchItems.OrderBy(x => (double)((dynamic)x).sizeGb <= 0 ? 1 : 0).ThenBy(x => (double)((dynamic)x).sizeGb)
                        : searchItems.OrderBy(x => (double)((dynamic)x).sizeGb <= 0 ? 1 : 0).ThenByDescending(x => (double)((dynamic)x).sizeGb)).ToList(),
                    _ => searchItems
                };
            }

            return new
            {
                ok = true,
                mode = isHotBrowse ? "hot" : "search",
                sortBy = hydraSortBy,
                sortOrder = isAsc ? "asc" : "desc",
                skip,
                take,
                totalCatalogueMatches = totalCount,
                hasMore = (skip + take) < totalCount && searchItems.Count > 0,
                sourcesActive = sourceIds.Length,
                autoRelaxed,
                relaxedNote,
                customJsonMatches = customOfflineMatches,
                items = searchItems
            };
        }
        catch (Exception ex)
        {
            if (customOfflineMatches.Count > 0)
            {
                return new
                {
                    ok = true,
                    mode = "offline-json",
                    skip = 0,
                    take,
                    totalCatalogueMatches = customOfflineMatches.Count,
                    hasMore = false,
                    customJsonMatches = customOfflineMatches,
                    items = Array.Empty<object>(),
                    message = $"Hydra cloud unreachable — showing {customOfflineMatches.Count} offline Custom JSON feed match(es)."
                };
            }
            return new { ok = false, message = $"Hydra catalogue query failed: {ex.Message}" };
        }
    }

    private static async Task<(int Score, string Url)> FetchSteamMetacriticCachedAsync(string appId)
    {
        if (GameMcCache.TryGetValue(appId, out var cached)) return cached;
        if (!appId.All(char.IsDigit)) return (0, "");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            string url = $"https://store.steampowered.com/api/appdetails?appids={appId}&filters=metacritic";
            string body = await Http.GetStringAsync(url, cts.Token);
            var mc = JsonNode.Parse(body)?[appId]?["data"]?["metacritic"];
            int score = mc?["score"]?.GetValue<int>() ?? 0;
            string mcUrl = mc?["url"]?.GetValue<string>() ?? "";
            var res = (score, mcUrl);
            GameMcCache[appId] = res;
            return res;
        }
        catch
        {
            return (0, "");
        }
    }

    private async Task<List<object>> NormalizeAndHydrateHydraItemsAsync(JsonNode? node)
    {
        var raw = new List<(string Shop, string ObjectId, string Title, string CoverUrl, string HeaderUrl, List<string> Genres, bool Installed, int ReleaseYear, int? DeckStatus, string ProtonTier, List<string> VectorTags, bool HasAchievements, string[] AvailableShops)>();
        if (node is not JsonArray arr) return new List<object>();

        var (steamApps, _) = GetSteamLibraryData(false);
        var localGameMetaByAppId = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        var localGameMap = _tasteSpace?.GetGameMetaCache(false);
        if (localGameMap != null)
        {
            foreach (var v in localGameMap.Values)
            {
                string aid = v["steamAppId"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrEmpty(aid) && !localGameMetaByAppId.ContainsKey(aid))
                    localGameMetaByAppId[aid] = v;
            }
        }

        foreach (var item in arr.OfType<JsonObject>())
        {
            string shop = item["shop"]?.GetValue<string>() ?? "steam";
            string objectId = item["objectId"]?.ToString() ?? "";
            string title = item["title"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(objectId)) continue;

            string coverUrl = item["coverImageUrl"]?.GetValue<string>()
                           ?? $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{objectId}/library_600x900_2x.jpg";
            string headerUrl = item["libraryImageUrl"]?.GetValue<string>()
                            ?? $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{objectId}/header.jpg";

            var genres = item["genres"]?.AsArray()?.Select(g => g?.ToString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).Take(6).ToList()
                      ?? new List<string>();
            int relYear = item["releaseYear"]?.GetValue<int>() ?? 0;
            string deckStr = (item["deckCompatibility"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant();
            int? deckStatus = deckStr switch
            {
                "verified" => 3,
                "playable" => 2,
                "unsupported" => 1,
                "unknown" => 0,
                _ => null
            };
            string protonTier = item["tier"]?.GetValue<string>() ?? "";
            bool hasAch = !string.IsNullOrWhiteSpace(item["achievementsUpdatedAt"]?.ToString());
            var availShops = item["availableShops"]?.AsArray()?.Select(s => s?.ToString() ?? "").Where(s => s.Length > 0).ToArray() ?? new[] { shop };
            var vecTags = ExtractTagsFromSearchVector(item["searchVector"]?.GetValue<string>());

            raw.Add((shop, objectId, title, coverUrl, headerUrl, genres, steamApps.ContainsKey(objectId), relYear, deckStatus, protonTier, vecTags, hasAch, availShops));
        }

        // ZERO-WAIT Metacritic + Cached Rich Metadata Read: return cached scores immediately (0 ms) and warm uncached AppIDs in the background!
        var uncachedIds = new List<string>();
        var results = new List<object>(raw.Count);
        foreach (var r in raw)
        {
            int mcScore = 0;
            string mcUrl = "";
            if (GameMcCache.TryGetValue(r.ObjectId, out var cachedMc))
            {
                (mcScore, mcUrl) = cachedMc;
            }
            else if (r.ObjectId.All(char.IsDigit) && uncachedIds.Count < 16)
            {
                uncachedIds.Add(r.ObjectId);
            }

            JsonObject? cachedRich = _metaEnrich?.GetDiscoverGameEntry(r.ObjectId);
            if (cachedRich == null) localGameMetaByAppId.TryGetValue(r.ObjectId, out cachedRich);

            if (mcScore == 0 && cachedRich?["metacriticScore"]?.GetValue<int>() is int cmc && cmc > 0)
                mcScore = cmc;

            int finalYear = r.ReleaseYear > 0 ? r.ReleaseYear : (cachedRich?["releaseYear"]?.GetValue<int>() ?? 0);
            int? finalDeck = r.DeckStatus ?? (cachedRich?["deckStatus"] != null ? cachedRich["deckStatus"]!.GetValue<int>() : null);
            int scorePct = cachedRich?["scorePct"]?.GetValue<int>() ?? 0;
            int voteCount = cachedRich?["voteCount"]?.GetValue<int>() ?? 0;
            string esrb = cachedRich?["esrb"]?.GetValue<string>() ?? "";
            string pegi = cachedRich?["pegi"]?.GetValue<string>() ?? "";
            string usk = cachedRich?["usk"]?.GetValue<string>() ?? "";

            var mergedTags = new List<string>(r.VectorTags);
            if (cachedRich?["tags"] is JsonArray cTags)
            {
                foreach (var ct in cTags.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0))
                    if (!mergedTags.Contains(ct, StringComparer.OrdinalIgnoreCase)) mergedTags.Add(ct);
            }

            var esrbDesc = (cachedRich?["esrbDescriptors"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToArray() ?? Array.Empty<string>();
            var pegiDesc = (cachedRich?["pegiDescriptors"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToArray() ?? Array.Empty<string>();
            var uskDesc = (cachedRich?["uskDescriptors"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToArray() ?? Array.Empty<string>();
            var steamCats = (cachedRich?["steamCategories"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToArray() ?? Array.Empty<string>();
            var langs = (cachedRich?["languages"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToArray() ?? Array.Empty<string>();
            string dev = cachedRich?["developer"]?.GetValue<string>() ?? "";
            string pub = cachedRich?["publisher"]?.GetValue<string>() ?? "";
            string pcgwEng = cachedRich?["pcgwEngine"]?.GetValue<string>() ?? "";
            string pcgwHdr = cachedRich?["pcgwHdr"]?.GetValue<string>() ?? "";
            string pcgwUw = cachedRich?["pcgwUltrawide"]?.GetValue<string>() ?? "";
            string pcgwApi = cachedRich?["pcgwApis"]?.GetValue<string>() ?? "";
            double estHours = cachedRich?["estHours"]?.GetValue<double>() ?? 0;
            double sizeGb = cachedRich?["sizeGb"]?.GetValue<double>() ?? 0;

            int matchPct = 72;
            if (mcScore >= 85 || scorePct >= 90) matchPct += 12;
            else if (mcScore >= 78 || scorePct >= 82) matchPct += 7;
            if (r.Genres.Any(g => g.Equals("Action", StringComparison.OrdinalIgnoreCase) || g.Equals("RPG", StringComparison.OrdinalIgnoreCase) || g.Equals("Adventure", StringComparison.OrdinalIgnoreCase) || g.Equals("Strategy", StringComparison.OrdinalIgnoreCase)))
                matchPct += 6;
            if (mergedTags.Any(t => Regex.IsMatch(t, @"(?i)(co-op|story rich|open world|souls-like|roguelike|indie)")))
                matchPct += 5;
            if (finalDeck == 3 || r.ProtonTier.Equals("platinum", StringComparison.OrdinalIgnoreCase))
                matchPct += 3;
            matchPct = Math.Clamp(matchPct, 55, 98);

            results.Add(new
            {
                shop = r.Shop,
                availableShops = r.AvailableShops,
                objectId = r.ObjectId,
                title = r.Title,
                coverUrl = r.CoverUrl,
                headerUrl = r.HeaderUrl,
                genres = r.Genres,
                tags = mergedTags,
                steamCategories = steamCats,
                languages = langs,
                developer = dev,
                publisher = pub,
                pcgwEngine = pcgwEng,
                pcgwHdr,
                pcgwUltrawide = pcgwUw,
                pcgwApis = pcgwApi,
                estHours,
                sizeGb,
                hasAchievements = r.HasAchievements,
                matchPct,
                releaseYear = finalYear,
                deckStatus = finalDeck,
                protonTier = r.ProtonTier,
                scorePct,
                voteCount,
                esrb,
                pegi,
                usk,
                esrbDescriptors = esrbDesc,
                pegiDescriptors = pegiDesc,
                uskDescriptors = uskDesc,
                installedOnSteam = r.Installed,
                metacriticScore = mcScore,
                metacriticUrl = mcUrl
            });
        }

        if (uncachedIds.Count > 0)
        {
            _ = Task.Run(async () =>
            {
                using var bgSem = new SemaphoreSlim(6);
                await Task.WhenAll(uncachedIds.Select(async appId =>
                {
                    await bgSem.WaitAsync();
                    try { await FetchSteamMetacriticCachedAsync(appId); }
                    catch { }
                    finally { bgSem.Release(); }
                }));
            });
        }

        return await Task.FromResult(results);
    }

    public async Task<object> GetHydraGameDownloadSourcesAsync(string shop, string objectId, string? fallbackTitle = null)
    {
        var customOptions = (!string.IsNullOrWhiteSpace(fallbackTitle) && _hydraParity != null)
            ? _hydraParity.MatchCustomJsonSourcesForGame(fallbackTitle, 30)
            : new List<object>();

        if (string.IsNullOrWhiteSpace(objectId))
        {
            return new
            {
                ok = true,
                shop = string.IsNullOrWhiteSpace(shop) ? "steam" : shop,
                objectId = "",
                steamStoreUri = "",
                steamInstallUri = "",
                count = customOptions.Count,
                customJsonCount = customOptions.Count,
                options = customOptions,
                message = customOptions.Count > 0
                    ? $"Matched {customOptions.Count} custom source(s) by title."
                    : "Select a game or Steam AppID to query Hydra download sources."
            };
        }

        try
        {
            var activeIds = ResolveMergedHydraSourceIds();
            string qs = string.Join("&", activeIds.Select(id => $"downloadSourceIds[]={Uri.EscapeDataString(id)}"));
            string url = $"{HydraApiBase}/games/{Uri.EscapeDataString(shop)}/{Uri.EscapeDataString(objectId)}/download-sources?take=100&skip=0&include=hosterAvailability&{qs}";
            string json = await Http.GetStringAsync(url);
            var root = JsonNode.Parse(json);
            var itemsArr = root?["items"]?.AsArray() ?? (root as JsonArray);

            var allHashes = new List<string>();
            if (itemsArr != null)
            {
                foreach (var it in itemsArr.OfType<JsonObject>())
                {
                    if (it["uris"] is JsonArray ua)
                    {
                        foreach (var u in ua.Select(x => x?.GetValue<string>() ?? ""))
                        {
                            string h = HydraParityService.ExtractMagnetBtih(u);
                            if (!string.IsNullOrEmpty(h)) allHashes.Add(h);
                        }
                    }
                }
            }
            var debridCache = _hydraParity != null
                ? await _hydraParity.CheckDebridInstantCacheAsync(allHashes)
                : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            var options = new List<object>(customOptions);
            if (itemsArr != null)
            {
                foreach (var it in itemsArr.OfType<JsonObject>())
                {
                    string dlTitle = it["title"]?.GetValue<string>() ?? "";
                    string fileSize = it["fileSize"]?.ToString() ?? "Unknown size";
                    string uploadDate = it["uploadDate"]?.GetValue<string>() ?? "";
                    if (uploadDate.Length >= 10) uploadDate = uploadDate[..10];
                    string srcId = it["downloadSourceId"]?.GetValue<string>() ?? "";
                    string srcName = it["downloadSourceName"]?.GetValue<string>()
                                  ?? ActiveHydraSources.FirstOrDefault(s => s.Id == srcId).Name
                                  ?? "Hydra Source";

                    var uris = it["uris"]?.AsArray()?.Select(u => u?.GetValue<string>() ?? "").Where(u => !string.IsNullOrWhiteSpace(u)).ToList()
                            ?? new List<string>();

                    var parsedLinks = uris.Select(u =>
                    {
                        bool isMagnet = u.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
                        bool isGofile = u.Contains("gofile.io", StringComparison.OrdinalIgnoreCase);
                        bool isBuzz = u.Contains("buzzheavier", StringComparison.OrdinalIgnoreCase);
                        bool isPixel = u.Contains("pixeldrain", StringComparison.OrdinalIgnoreCase);
                        bool isFast = u.Contains("fuckingfast", StringComparison.OrdinalIgnoreCase);
                        bool isMediaFire = u.Contains("mediafire.com", StringComparison.OrdinalIgnoreCase);
                        string btih = HydraParityService.ExtractMagnetBtih(u);
                        bool debridCached = !string.IsNullOrEmpty(btih) && debridCache.TryGetValue(btih, out bool c) && c;
                        string label = isMagnet ? (debridCached ? "Magnet [Debrid Cached ⚡]" : "Magnet / Torrent")
                            : isPixel ? "Pixeldrain (In-App Direct)"
                            : isGofile ? "Gofile (In-App Direct)"
                            : isBuzz ? "Buzzheavier Direct"
                            : isFast ? "FuckingFast Direct"
                            : isMediaFire ? "MediaFire Direct"
                            : "Direct Hoster";
                        return new { uri = u, isMagnet, isGofile, isPixeldrain = isPixel, btih, debridCached, canInAppResolve = true, label };
                    }).ToList();

                    options.Add(new
                    {
                        sourceName = srcName,
                        isCustomJson = false,
                        title = dlTitle,
                        fileSize,
                        uploadDate,
                        password = it["filePassword"]?.GetValue<string>(),
                        links = parsedLinks
                    });
                }
            }

            return new
            {
                ok = true,
                shop,
                objectId,
                steamStoreUri = $"steam://store/{objectId}",
                steamInstallUri = $"steam://install/{objectId}",
                count = options.Count,
                customJsonCount = customOptions.Count,
                options
            };
        }
        catch (Exception ex)
        {
            if (customOptions.Count > 0)
            {
                return new
                {
                    ok = true,
                    shop,
                    objectId,
                    steamStoreUri = $"steam://store/{objectId}",
                    steamInstallUri = $"steam://install/{objectId}",
                    count = customOptions.Count,
                    customJsonCount = customOptions.Count,
                    options = customOptions
                };
            }
            return new { ok = false, message = $"Failed to fetch Hydra download sources: {ex.Message}" };
        }
    }

    // --- 4. DOWNLOAD TRIGGER, STEAM URI ACTIONS & D:\SPIELE 7Z ARCHIVE AUTO-EXTRACTOR ---
    public object GetPendingGameArchives()
    {
        var archives = new List<object>();
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".rar" };
        var vaultDirs = new HashSet<string>(PcProfileManager.Current.AllGameVaults().Where(d => !string.IsNullOrWhiteSpace(d)), StringComparer.OrdinalIgnoreCase);
        var scanDirs = vaultDirs
            .Append(PcProfileManager.Current.DownloadsDir)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var modRx = new Regex(@"(?i)(patch|unofficial|nexus|vortex|reshade|renodx|modpack|bepinex|script\s*hook|enbseries|skyrim\s*special\s*edition\s*patch)");
        var videoRx = new Regex(@"(?i)(hevc|x265|x264|remux|bluray|bdrip|web-?dl|webrip|2160p|1080p|4k\d{2}|hdr10|dovi|atmos)");

        foreach (var dir in scanDirs)
        {
            if (!Directory.Exists(dir)) continue;
            bool inVault = vaultDirs.Contains(dir);
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    string ext = Path.GetExtension(f);
                    if (!exts.Contains(ext)) continue;
                    var fi = new FileInfo(f);
                    if (fi.Length < 80L * 1024 * 1024) continue;
                    string category = inVault ? "game"
                        : videoRx.IsMatch(fi.Name) ? "video_archive"
                        : modRx.IsMatch(fi.Name) ? "mod_or_patch"
                        : "game";
                    archives.Add(new
                    {
                        name = fi.Name,
                        fullPath = fi.FullName,
                        location = inVault ? "Game Vault" : "Downloads",
                        category,
                        isLikelyGame = category == "game",
                        sizeGb = Math.Round(fi.Length / (1024.0 * 1024 * 1024), 2),
                        modified = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    });
                }
            }
            catch { }
        }
        return archives.OrderByDescending(x => ((dynamic)x).isLikelyGame ? 1 : 0).ThenByDescending(x => ((dynamic)x).modified).ToList();
    }

    public async Task<object> ExecuteHydraOrSteamActionAsync(string action, JsonElement payload)
    {
        switch (action)
        {
            case "openUri":
            {
                string uri = payload.GetProperty("uri").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(uri)) return new { ok = false, message = "Empty URI." };
                if (uri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                {
                    if (_downloadsTracker != null)
                    {
                        string? dom = payload.TryGetProperty("domain", out var dm) ? dm.GetString() : null;
                        string? ttl = payload.TryGetProperty("title", out var tt) ? tt.GetString() : null;
                        return await _downloadsTracker.RouteMagnetSmartAsync(uri, dom, ttl);
                    }
                    if (!DownloadsTrackerService.IsProtocolHandlerRegistered("magnet"))
                    {
                        return new
                        {
                            ok = false,
                            missingHandler = true,
                            message = "No magnet/torrent client is registered on Windows — copy the link, install a client (e.g. qBittorrent), or launch Hydra Neo."
                        };
                    }
                    _runner.LaunchDetached(uri);
                    string vault = PcProfileManager.Current.PrimaryGameVault;
                    return new
                    {
                        ok = true,
                        message = $"Handed Magnet link to your default torrent client{(string.IsNullOrWhiteSpace(vault) ? "" : $" (vault: {vault})")}."
                    };
                }
                _runner.LaunchDetached(uri);
                return new { ok = true, message = $"Opened {uri}" };
            }
            case "openHydra":
            {
                if (!File.Exists(HydraExePath)) return new { ok = false, message = "Hydra launcher executable not found." };
                _runner.LaunchDetached(HydraExePath);
                string ver = "";
                try { ver = FileVersionInfo.GetVersionInfo(HydraExePath).ProductVersion?.Split('+')[0].Trim() ?? ""; } catch { }
                return new { ok = true, message = string.IsNullOrWhiteSpace(ver) ? "Launched Hydra Launcher!" : $"Launched Hydra Launcher (v{ver})!" };
            }
            case "openSpieleFolder":
            {
                string vault = PcProfileManager.Current.PrimaryGameVault;
                if (Directory.Exists(vault)) _runner.LaunchDetached("explorer.exe", $"\"{vault}\"");
                return new { ok = Directory.Exists(vault), message = Directory.Exists(vault) ? $"Opened {vault} game vault!" : $"Game vault not found: {vault}" };
            }
            case "steamUri":
            {
                string cmd = payload.TryGetProperty("cmd", out var cEl) ? (cEl.GetString() ?? "") : "";
                string rawUri = payload.TryGetProperty("uri", out var uEl) ? (uEl.GetString() ?? "") : "";
                string appId = payload.TryGetProperty("appId", out var a) ? (a.GetString() ?? "") : "";
                if(cmd is "update" or "downloads")
                {
                    if(!DownloadsTrackerService.IsProtocolHandlerRegistered("steam"))
                        return new {ok=false,message="Open Steam and choose Library → Downloads."};
                    _runner.LaunchDetached("steam://open/downloads");
                    return new {ok=true,message="Requested Steam Downloads. Check the queue in Steam, then refresh here to check the installed build."};
                }
                string uri = !string.IsNullOrWhiteSpace(rawUri) && rawUri.StartsWith("steam://", StringComparison.OrdinalIgnoreCase)
                    ? rawUri
                    : cmd switch
                    {
                        "run" => $"steam://rungameid/{appId}",
                        "validate" => $"steam://validate/{appId}",
                        "install" => $"steam://install/{appId}",
                        "store" => $"steam://store/{appId}",
                        "details" => $"steam://nav/games/details/{appId}",
                            _ => "steam://open/main"
                    };
                _runner.LaunchDetached(uri);
                return new { ok = true, message = $"Triggered Steam command: {uri}" };
            }
            case "extractAndOptimizeArchive":
            {
                string archivePath = payload.GetProperty("archivePath").GetString() ?? "";
                if (!File.Exists(archivePath)) return new { ok = false, message = $"Archive not found: {archivePath}" };
                if (!File.Exists(HydraSevenZipExe)) return new { ok = false, message = "Bundled 7z.exe not found." };

                string baseName = Regex.Replace(Path.GetFileNameWithoutExtension(archivePath), @"\.part0*1$", "", RegexOptions.IgnoreCase);
                string reqVault = payload.TryGetProperty("targetVault", out var tvEl) ? (tvEl.GetString() ?? "").Trim() : "";
                string vault = (!string.IsNullOrWhiteSpace(reqVault) && Path.IsPathRooted(reqVault)) ? reqVault : PcProfileManager.Current.PrimaryGameVault;
                Directory.CreateDirectory(vault);
                string targetDir = Path.Combine(vault, baseName);
                Directory.CreateDirectory(targetDir);

                _runner.Log("7z Extractor", $"Extracting {Path.GetFileName(archivePath)} -> {targetDir}...");
                var exRes = await _runner.RunProcessAsync(HydraSevenZipExe,
                    new[] { "x", archivePath, $"-o{targetDir}", "-y" },
                    timeoutMs: 900000, workingDir: vault, logActivity: true, logTitle: $"Extract -> {targetDir}");

                if (!exRes.Ok)
                    return new { ok = false, message = $"Extraction error:\n{exRes.Combined}" };

                // Immediately auto-scan & optimize with Playbook!
                string scanPs1 = ProcessRunner.ResolveScriptPath(Path.Combine(ProcessRunner.GameToolsDir, @"Playbook\Scan-Game.ps1"));
                ExecResult? scanRes = null;
                if (File.Exists(scanPs1))
                {
                    scanRes = await _runner.RunPsScriptAsync(scanPs1, new[] { "-Dir", targetDir }, 90000, true, $"Playbook Auto-Optimize: {baseName}");
                }

                return new
                {
                    ok = true,
                    targetDir,
                    message = $"Extracted cleanly to {targetDir} and ran Playbook Auto-Optimizer!\n{scanRes?.Combined}"
                };
            }
            default:
                return new { ok = false, message = $"Unknown Hydra/Steam action: {action}" };
        }
    }

    // --- READ-ONLY OFFICIAL STEAM STORE DLC VIEWER (NO DRM / UNLOCKER INTERACTION) ---
    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, object Payload)> SteamDlcCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<object> GetOfficialSteamDlcInfoAsync(string appId)
    {
        string cleanId = (appId ?? "").Trim();
        if (!Regex.IsMatch(cleanId, @"^\d+$"))
            return new { ok = false, message = "Valid numeric Steam AppID required." };

        if (SteamDlcCache.TryGetValue(cleanId, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            return cached.Payload;

        // Read local appmanifest InstalledDepots purely for read-only status display
        var installedDepots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var root in GetSteamLibraryRoots())
            {
                string acf = Path.Combine(root, "steamapps", $"appmanifest_{cleanId}.acf");
                if (!File.Exists(acf)) continue;
                string txt = File.ReadAllText(acf);
                int idx = txt.IndexOf("\"InstalledDepots\"", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    string tail = txt[idx..];
                    foreach (Match dm in Regex.Matches(tail, @"""(\d{4,})""\s*\{"))
                        installedDepots.Add(dm.Groups[1].Value);
                }
                break;
            }
        }
        catch { }

        var dlcItems = new List<object>();
        int totalDlcCount = 0;
        try
        {
            var http = SteamStoreHttp;
            string mainJson = await http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={cleanId}&l=english");
            using var mainDoc = JsonDocument.Parse(mainJson);
            if (mainDoc.RootElement.TryGetProperty(cleanId, out var appObj) &&
                appObj.TryGetProperty("success", out var okEl) && okEl.GetBoolean() &&
                appObj.TryGetProperty("data", out var data) &&
                data.TryGetProperty("dlc", out var dlcArr) && dlcArr.ValueKind == JsonValueKind.Array)
            {
                var ids = new List<string>();
                foreach (var el in dlcArr.EnumerateArray())
                {
                    if (el.TryGetInt64(out long did)) ids.Add(did.ToString());
                }
                totalDlcCount = ids.Count;

                // Fetch details for up to 18 DLCs in parallel (polite small batch)
                var batch = ids.Take(18).ToList();
                var sem = new SemaphoreSlim(6, 6);
                var tasks = batch.Select(async did =>
                {
                    await sem.WaitAsync();
                    try
                    {
                        string j = await http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={did}&l=english&filters=basic,price_overview,release_date");
                        using var doc = JsonDocument.Parse(j);
                        if (doc.RootElement.TryGetProperty(did, out var dObj) &&
                            dObj.TryGetProperty("success", out var ds) && ds.GetBoolean() &&
                            dObj.TryGetProperty("data", out var dd))
                        {
                            string name = dd.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? $"DLC {did}") : $"DLC {did}";
                            bool isFree = dd.TryGetProperty("is_free", out var fEl) && fEl.GetBoolean();
                            string price = isFree ? "Free" : "";
                            if (string.IsNullOrEmpty(price) && dd.TryGetProperty("price_overview", out var po) && po.TryGetProperty("final_formatted", out var ff))
                                price = ff.GetString() ?? "";
                            string release = dd.TryGetProperty("release_date", out var rd) && rd.TryGetProperty("date", out var dt) ? (dt.GetString() ?? "") : "";
                            return (object?)new
                            {
                                appId = did,
                                name,
                                price,
                                isFree,
                                releaseDate = release,
                                depotDetected = installedDepots.Contains(did),
                                storeUrl = $"https://store.steampowered.com/app/{did}/",
                                steamUri = $"steam://store/{did}"
                            };
                        }
                    }
                    catch { }
                    finally { sem.Release(); }
                    return (object?)new
                    {
                        appId = did,
                        name = $"Steam DLC #{did}",
                        price = "",
                        isFree = false,
                        releaseDate = "",
                        depotDetected = installedDepots.Contains(did),
                        storeUrl = $"https://store.steampowered.com/app/{did}/",
                        steamUri = $"steam://store/{did}"
                    };
                }).ToList();

                var results = await Task.WhenAll(tasks);
                foreach (var r in results) if (r != null) dlcItems.Add(r);
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not fetch Steam Store DLC list: {ex.Message}" };
        }

        var payload = new
        {
            ok = true,
            appId = cleanId,
            totalDlcCount,
            shownCount = dlcItems.Count,
            items = dlcItems,
            allDlcStoreUrl = $"https://store.steampowered.com/dlc/{cleanId}/"
        };
        SteamDlcCache[cleanId] = (DateTime.UtcNow.AddHours(6), payload);
        return payload;
    }

    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, object Payload)> MultiStoreDlcCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<object> GetOfficialMultiStoreDlcsAsync(string title, string? steamAppId = null)
    {
        string cleanTitle = (title ?? "").Trim();
        string cleanSteamId = (steamAppId ?? "").Trim();
        if (string.IsNullOrEmpty(cleanTitle) && !Regex.IsMatch(cleanSteamId, @"^\d+$"))
            return new { ok = false, message = "Game title or Steam AppID required." };

        string cacheKey = $"{cleanTitle.ToLowerInvariant()}|{cleanSteamId}";
        if (MultiStoreDlcCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow)
            return cached.Payload;

        string encTitle = Uri.EscapeDataString(cleanTitle);
        string resolvedSteamId = Regex.IsMatch(cleanSteamId, @"^\d+$") ? cleanSteamId : "";
        var gogItems = new List<object>();
        object? steamPayload = null;

        var http = SteamStoreHttp;

        // 1. Resolve Steam AppID by official Store Search when game is non-Steam (e.g. GOG/Epic/Playnite)
        if (string.IsNullOrEmpty(resolvedSteamId) && !string.IsNullOrEmpty(cleanTitle))
        {
            try
            {
                string srJson = await http.GetStringAsync($"https://store.steampowered.com/api/storesearch/?term={encTitle}&cc=us&l=english");
                using var srDoc = JsonDocument.Parse(srJson);
                if (srDoc.RootElement.TryGetProperty("items", out var arr) && arr.GetArrayLength() > 0)
                {
                    string normTarget = Regex.Replace(cleanTitle.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
                    foreach (var it in arr.EnumerateArray())
                    {
                        string nm = it.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                        string normNm = Regex.Replace(nm.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
                        if (normNm == normTarget || normNm.StartsWith(normTarget, StringComparison.Ordinal))
                        {
                            if (it.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long sid))
                            {
                                resolvedSteamId = sid.ToString();
                                break;
                            }
                        }
                    }
                    if (string.IsNullOrEmpty(resolvedSteamId) && arr[0].TryGetProperty("id", out var fId) && fId.TryGetInt64(out long firstSid))
                        resolvedSteamId = firstSid.ToString();
                }
            }
            catch { }
        }

        var steamTask = !string.IsNullOrEmpty(resolvedSteamId)
            ? GetOfficialSteamDlcInfoAsync(resolvedSteamId)
            : Task.FromResult<object>(new { ok = true, appId = "", totalDlcCount = 0, shownCount = 0, items = Array.Empty<object>(), allDlcStoreUrl = "" });

        // 2. Query GOG official public catalog API for DLCs matching the game title
        var gogTask = Task.Run(async () =>
        {
            if (string.IsNullOrEmpty(cleanTitle)) return;
            try
            {
                string gogJson = await http.GetStringAsync($"https://catalog.gog.com/v1/catalog?productType=in:dlc&query=like:{encTitle}&limit=24");
                using var doc = JsonDocument.Parse(gogJson);
                if (!doc.RootElement.TryGetProperty("products", out var prods) || prods.ValueKind != JsonValueKind.Array) return;

                string normTarget = Regex.Replace(cleanTitle.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
                var tokens = normTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Where(t => t.Length >= 2 && t != "the" && t != "and" && t != "of").ToList();

                foreach (var p in prods.EnumerateArray())
                {
                    string pTitle = p.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
                    string normP = Regex.Replace(pTitle.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
                    bool matches = !string.IsNullOrEmpty(normTarget) && (normP.Contains(normTarget, StringComparison.Ordinal) ||
                        (tokens.Count >= 1 && tokens.All(tk => normP.Contains(tk, StringComparison.Ordinal))));
                    if (!matches) continue;

                    string id = p.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                    string storeLink = p.TryGetProperty("storeLink", out var slEl) ? (slEl.GetString() ?? "") : "";
                    if (string.IsNullOrEmpty(storeLink) && p.TryGetProperty("slug", out var sgEl))
                        storeLink = $"https://www.gog.com/en/game/{sgEl.GetString()}";
                    string price = "";
                    bool isFree = false;
                    if (p.TryGetProperty("price", out var prEl) && prEl.ValueKind == JsonValueKind.Object)
                    {
                        price = prEl.TryGetProperty("final", out var fnEl) ? (fnEl.GetString() ?? "") : "";
                        if (price == "$0.00" || price == "0.00" || price.Equals("free", StringComparison.OrdinalIgnoreCase))
                        {
                            price = "Free";
                            isFree = true;
                        }
                    }
                    string release = p.TryGetProperty("releaseDate", out var rdEl) ? (rdEl.GetString() ?? "") : "";
                    gogItems.Add(new
                    {
                        id,
                        name = pTitle,
                        price,
                        isFree,
                        releaseDate = release,
                        storeUrl = storeLink
                    });
                    if (gogItems.Count >= 18) break;
                }
            }
            catch { }
        });

        await Task.WhenAll(steamTask, gogTask);
        steamPayload = await steamTask;

        var payload = new
        {
            ok = true,
            title = cleanTitle,
            steamAppId = resolvedSteamId,
            steam = steamPayload,
            gog = new
            {
                totalCount = gogItems.Count,
                items = gogItems
            },
            storeLinks = new
            {
                steamUrl = !string.IsNullOrEmpty(resolvedSteamId)
                    ? $"https://store.steampowered.com/dlc/{resolvedSteamId}/"
                    : $"https://store.steampowered.com/search/?term={encTitle}",
                gogUrl = $"https://www.gog.com/en/games?query={encTitle}&productType=dlc",
                epicUrl = $"https://store.epicgames.com/en-US/browse?q={encTitle}&category=AddOn",
                xboxUrl = $"https://www.xbox.com/en-US/search?q={encTitle}",
                pcgwUrl = $"https://www.pcgamingwiki.com/w/index.php?search={encTitle}"
            }
        };
        MultiStoreDlcCache[cacheKey] = (DateTime.UtcNow.AddHours(6), payload);
        return payload;
    }

    // --- 5. HYDRA DESKTOP LOCAL CONFIG & LEVELDB COMMUNITY SOURCE SYNC ---
    public object ImportCustomSourcesFromInstalledHydraDesktop()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] candidateRoots =
        {
            Path.Combine(appData, "hydralauncher"),
            Path.Combine(appData, "hydralauncher-native")
        };

        var builtInById = ActiveHydraSources.ToDictionary(s => s.Id, s => s.Name, StringComparer.OrdinalIgnoreCase);
        var builtInByNormName = ActiveHydraSources.ToDictionary(
            s => Regex.Replace(s.Name.ToLowerInvariant(), @"[^a-z0-9]+", ""),
            s => s,
            StringComparer.OrdinalIgnoreCase);

        var scannedRoots = new List<string>();
        var discoveredByUrl = new Dictionary<string, (string Url, string Name, string SourceId, string OriginFile)>(StringComparer.OrdinalIgnoreCase);

        static bool IsExcludedNonSourceJsonUrl(string url)
        {
            string low = url.ToLowerInvariant();
            if (low.Contains("schema.org") || low.Contains("npmjs.") || low.Contains("sentry.io")) return true;
            string file = "";
            try { file = Path.GetFileName(new Uri(url).AbsolutePath).ToLowerInvariant(); } catch { }
            return file is "package.json" or "tsconfig.json" or "manifest.json" or "latest.json" or "electron-cleanup.json" or "gofile-guest-token.json" or "overlay-sessions.json";
        }

        static string DeriveFriendlySourceName(string url, string? rawName)
        {
            string clean = (rawName ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(clean) && clean.All(ch => ch >= 0x20))
                return clean;
            try
            {
                var uri = new Uri(url);
                string stem = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(uri.AbsolutePath)).Trim();
                if (!string.IsNullOrWhiteSpace(stem) && !stem.Equals("source", StringComparison.OrdinalIgnoreCase))
                    return stem;
                var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length >= 2) return $"{uri.Host} ({segs[0]})";
                return uri.Host;
            }
            catch
            {
                return "Hydra Community Source";
            }
        }

        void RecordSourceCandidate(string url, string? name, string? sourceId, string originFile)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            url = url.Trim();
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !url.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return;
            if (!Uri.TryCreate(url, UriKind.Absolute, out _)) return;
            if (IsExcludedNonSourceJsonUrl(url)) return;

            string resolvedName = DeriveFriendlySourceName(url, name);
            string cleanId = (sourceId ?? "").Trim();
            if (discoveredByUrl.TryGetValue(url, out var prev))
            {
                bool betterName = string.IsNullOrWhiteSpace(prev.Name)
                    || (prev.Name.Contains('.') && !resolvedName.Contains('.'));
                discoveredByUrl[url] = (
                    url,
                    betterName ? resolvedName : prev.Name,
                    !string.IsNullOrWhiteSpace(cleanId) ? cleanId : prev.SourceId,
                    prev.OriginFile);
            }
            else
            {
                discoveredByUrl[url] = (url, resolvedName, cleanId, originFile);
            }
        }

        void ScanJsonNodeForSources(JsonNode? node, string originFile)
        {
            if (node is JsonObject obj)
            {
                string? maybeUrl = obj["url"]?.GetValue<string>() ?? obj["sourceUrl"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(maybeUrl) && maybeUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && maybeUrl.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    string? nm = obj["name"]?.GetValue<string>() ?? obj["title"]?.GetValue<string>();
                    string? sid = obj["id"]?.GetValue<string>() ?? obj["downloadSourceId"]?.GetValue<string>();
                    RecordSourceCandidate(maybeUrl, nm, sid, originFile);
                }
                foreach (var kv in obj)
                    ScanJsonNodeForSources(kv.Value, originFile);
            }
            else if (node is JsonArray arr)
            {
                foreach (var el in arr)
                    ScanJsonNodeForSources(el, originFile);
            }
            else if (node is JsonValue val && val.TryGetValue<string>(out var strVal) && !string.IsNullOrWhiteSpace(strVal))
            {
                if (strVal.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && strVal.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    RecordSourceCandidate(strVal, null, null, originFile);
            }
        }

        var urlRx = new Regex(@"https://[A-Za-z0-9\.\-_/~:%+@]+\.json", RegexOptions.IgnoreCase);
        var nearNameRx = new Regex(@"""name""\s*:\s*""([^""\x00-\x1f]{1,80})""", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
        var nearKeyIdRx = new Regex(@"!downloadSources!([A-Za-z0-9_\-]{6,16})", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
        var nearJsonIdRx = new Regex(@"""id""\s*:\s*""([A-Za-z0-9_\-]{6,16})""", RegexOptions.IgnoreCase);

        foreach (var root in candidateRoots)
        {
            if (!Directory.Exists(root)) continue;
            scannedRoots.Add(root);

            string cfgPath = Path.Combine(root, "config.json");
            if (File.Exists(cfgPath))
            {
                try
                {
                    using var fs = new FileStream(cfgPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    ScanJsonNodeForSources(JsonNode.Parse(fs), cfgPath);
                }
                catch { }
            }

            string dbDir = Path.Combine(root, "hydra-db");
            if (!Directory.Exists(dbDir)) continue;

            IEnumerable<string> dbFiles;
            try
            {
                dbFiles = Directory.EnumerateFiles(dbDir)
                    .Where(f =>
                    {
                        string ext = Path.GetExtension(f);
                        return ext.Equals(".log", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".ldb", StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch { continue; }

            foreach (var dbFile in dbFiles)
            {
                try
                {
                    byte[] raw;
                    using (var fs = new FileStream(dbFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (fs.Length <= 0 || fs.Length > 64L * 1024 * 1024) continue;
                        raw = new byte[fs.Length];
                        int read = 0;
                        while (read < raw.Length)
                        {
                            int n = fs.Read(raw, read, raw.Length - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        if (read < raw.Length) Array.Resize(ref raw, read);
                    }

                    string latin = Encoding.Latin1.GetString(raw);
                    foreach (Match m in urlRx.Matches(latin))
                    {
                        string url = m.Value;
                        int lookStart = Math.Max(0, m.Index - 220);
                        string before = latin.Substring(lookStart, m.Index - lookStart);
                        int lookAfterLen = Math.Min(220, latin.Length - (m.Index + m.Length));
                        string after = lookAfterLen > 0 ? latin.Substring(m.Index + m.Length, lookAfterLen) : "";

                        string? parsedName = null;
                        var nmMatch = nearNameRx.Match(before);
                        if (nmMatch.Success) parsedName = nmMatch.Groups[1].Value;

                        string? parsedId = null;
                        var keyMatch = nearKeyIdRx.Match(before);
                        if (keyMatch.Success)
                        {
                            parsedId = keyMatch.Groups[1].Value;
                        }
                        else
                        {
                            var idMatch = nearJsonIdRx.Match(after);
                            if (idMatch.Success) parsedId = idMatch.Groups[1].Value;
                        }

                        RecordSourceCandidate(url, parsedName, parsedId, Path.GetFileName(dbFile));
                    }
                }
                catch { }
            }
        }

        var communityToImport = new List<(string Url, string Name)>();
        var discoveredRows = new List<object>();

        foreach (var item in discoveredByUrl.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            string normName = Regex.Replace(item.Name.ToLowerInvariant(), @"[^a-z0-9]+", "");
            bool matchesBuiltInId = !string.IsNullOrEmpty(item.SourceId) && builtInById.ContainsKey(item.SourceId);
            bool matchesBuiltInName = !matchesBuiltInId && !string.IsNullOrEmpty(normName) && builtInByNormName.ContainsKey(normName);
            bool isBuiltIn = matchesBuiltInId || matchesBuiltInName;

            if (!isBuiltIn)
            {
                communityToImport.Add((item.Url, item.Name));
                if (!string.IsNullOrWhiteSpace(item.SourceId) && item.SourceId.Length is >= 6 and <= 12)
                    _extraDesktopSourceIds[item.SourceId] = item.Name;
            }

            discoveredRows.Add(new
            {
                name = item.Name,
                url = item.Url,
                sourceId = item.SourceId,
                origin = item.OriginFile,
                isBuiltIn,
                isCommunityCustom = !isBuiltIn
            });
        }

        int newlyAddedCustom = _hydraParity?.RegisterDiscoveredCustomSourceUrls(communityToImport) ?? 0;

        var mergedSources = new List<object>();
        foreach (var b in ActiveHydraSources)
        {
            var matchedUrl = discoveredByUrl.Values.FirstOrDefault(d =>
                (!string.IsNullOrEmpty(d.SourceId) && d.SourceId.Equals(b.Id, StringComparison.OrdinalIgnoreCase))
                || Regex.Replace(d.Name.ToLowerInvariant(), @"[^a-z0-9]+", "") == Regex.Replace(b.Name.ToLowerInvariant(), @"[^a-z0-9]+", ""));
            mergedSources.Add(new
            {
                id = b.Id,
                name = b.Name,
                url = matchedUrl.Url ?? "",
                kind = "builtin",
                presentInHydraDesktop = !string.IsNullOrEmpty(matchedUrl.Url)
            });
        }
        foreach (var c in communityToImport)
        {
            var d = discoveredByUrl[c.Url];
            mergedSources.Add(new
            {
                id = !string.IsNullOrEmpty(d.SourceId) ? d.SourceId : "custom",
                name = c.Name,
                url = c.Url,
                kind = "hydra-desktop-custom",
                presentInHydraDesktop = true
            });
        }

        string msg = scannedRoots.Count == 0
            ? $"Hydra Desktop AppData folder not found — keeping UCC's {ActiveHydraSources.Length} built-in sources active."
            : $"Scanned Hydra Desktop ({discoveredRows.Count} source URL(s) decoded) — merged {communityToImport.Count} community source(s) ({newlyAddedCustom} newly registered) with UCC's {ActiveHydraSources.Length} built-in sources!";
        _runner.Log("Hydra Desktop Sync", msg);

        return new
        {
            ok = true,
            hydraDesktopInstalled = scannedRoots.Count > 0,
            scannedPaths = scannedRoots,
            builtInSourcesCount = ActiveHydraSources.Length,
            discoveredSourcesCount = discoveredRows.Count,
            communitySourcesCount = communityToImport.Count,
            newlyRegisteredCount = newlyAddedCustom,
            totalMergedSourcesCount = mergedSources.Count,
            discoveredSources = discoveredRows,
            mergedSources,
            message = msg
        };
    }
}
