using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace UltimateControlCenter.Services;

public sealed class LocalGogDlcItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string InfoFile { get; set; } = "";
}

public sealed class CachedSteamDlcMeta
{
    public string AppId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsFree { get; set; }
    public string PriceFormatted { get; set; } = "";
    public string InitialPriceFormatted { get; set; } = "";
    public int DiscountPercent { get; set; }
    public string ReleaseDate { get; set; } = "";
    public string HeaderImage { get; set; } = "";
    public long CachedAtUnix { get; set; }
}

public sealed class DlcAndIntegrityService
{
    private readonly ProcessRunner _runner;
    private HydraAndSteamService? _hydraSteam;
    private TasteDiscoveryAndSpaceService? _tasteSpace;

    private readonly string _ccDir;
    private readonly string _dlcMetaCachePath;
    private readonly Lock _lock = new();
    private Dictionary<string, CachedSteamDlcMeta> _dlcMetaCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 16
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(14) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return c;
    }

    public DlcAndIntegrityService(ProcessRunner runner)
    {
        _runner = runner;
        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(_ccDir);
        _dlcMetaCachePath = Path.Combine(_ccDir, "dlc-metadata-cache.json");
        LoadDlcMetaCache();
    }

    public void AttachServices(HydraAndSteamService hydraSteam, TasteDiscoveryAndSpaceService tasteSpace)
    {
        _hydraSteam = hydraSteam;
        _tasteSpace = tasteSpace;
    }

    private void LoadDlcMetaCache()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_dlcMetaCachePath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, CachedSteamDlcMeta>>(raw, JsonOpts);
                if (d != null) _dlcMetaCache = new Dictionary<string, CachedSteamDlcMeta>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void SaveDlcMetaCache()
    {
        Dictionary<string, CachedSteamDlcMeta> snap;
        lock (_lock)
        {
            snap = new Dictionary<string, CachedSteamDlcMeta>(_dlcMetaCache, StringComparer.OrdinalIgnoreCase);
        }
        try
        {
            AtomicJsonStore.WriteJson(_dlcMetaCachePath, snap, JsonOpts);
        }
        catch { }
    }

    // =========================================================================
    // 1. UNCAPPED MULTI-STORE OFFICIAL DLC & EXPANSION MANAGER (STEAM + GOG + EPIC)
    // =========================================================================
    public async Task<object> GetComprehensiveGameDlcsAsync(string title, string? steamAppId = null, string? gameDir = null, bool forceRefresh = false)
    {
        string rawTitle = (title ?? "").Trim();
        string cleanTitle = CleanTitleForStoreLookup(rawTitle, gameDir);
        string cleanSteamId = (steamAppId ?? "").Trim();
        if (string.IsNullOrEmpty(cleanTitle) && !Regex.IsMatch(cleanSteamId, @"^\d+$"))
            return new { ok = false, message = "Provide a game title or Steam AppID." };

        // Resolve Steam AppID by store search if non-Steam
        if (!Regex.IsMatch(cleanSteamId, @"^\d+$") && !string.IsNullOrEmpty(cleanTitle))
            cleanSteamId = await ResolveSteamAppIdByTitleAsync(cleanTitle);

        // Parse local Steam appmanifest InstalledDepots (with exact byte sizes!)
        var (acfPath, installedDepots, sharedDepots) = ReadSteamAppManifestDepots(cleanSteamId);
        var mountedOrShared = new HashSet<string>(sharedDepots, StringComparer.OrdinalIgnoreCase);

        // Fetch UNCAPPED official Steam Store DLC list
        var steamDlcs = new List<object>();
        int totalSteamDlcCount = 0;
        if (!string.IsNullOrEmpty(cleanSteamId))
        {
            var allDlcIds = await FetchAllSteamDlcIdsForAppAsync(cleanSteamId);
            totalSteamDlcCount = allDlcIds.Count;
            var metas = await HydrateSteamDlcMetadataBatchAsync(allDlcIds, forceRefresh);

            foreach (var did in allDlcIds)
            {
                metas.TryGetValue(did, out var m);
                // Check exact AppID depot, +1 depot convention, shared/mounted depots, AND Steam local DLC folder/manifest hints!
                bool hasOwnDepot = installedDepots.TryGetValue(did, out var depInfo);
                if (!hasOwnDepot && long.TryParse(did, out long didNum) && installedDepots.TryGetValue((didNum + 1).ToString(), out var depPlus1))
                {
                    hasOwnDepot = true;
                    depInfo = depPlus1;
                }
                bool depotInstalled = hasOwnDepot || mountedOrShared.Contains(did);
                long depotSizeBytes = hasOwnDepot ? depInfo.SizeBytes : 0;
                bool isFree = m?.IsFree ?? false;
                string status = depotInstalled ? "Installed"
                    : isFree ? "Official Free DLC"
                    : "Store Available";

                steamDlcs.Add(new
                {
                    appId = did,
                    name = m?.Name ?? $"Steam DLC #{did}",
                    price = isFree ? "Free" : (m?.PriceFormatted ?? ""),
                    initialPrice = m?.InitialPriceFormatted ?? "",
                    discountPct = m?.DiscountPercent ?? 0,
                    isFree,
                    releaseDate = m?.ReleaseDate ?? "",
                    headerImage = m?.HeaderImage ?? $"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/{did}/header.jpg",
                    depotDetected = depotInstalled,
                    depotSizeBytes,
                    depotSizeMb = depotSizeBytes > 0 ? Math.Round(depotSizeBytes / (1024.0 * 1024.0), 1) : 0,
                    status,
                    storeUrl = $"https://store.steampowered.com/app/{did}/",
                    steamInstallUri = isFree || depotInstalled ? $"steam://install/{did}" : $"steam://store/{did}",
                    steamDbUrl = $"https://steamdb.info/app/{did}/"
                });
            }
        }

        // Local GOG goggame-*.info DLC manifests + Public GOG Store DLC catalog
        var localGogDlcs = ScanLocalGogDlcManifests(gameDir);
        var storeGogDlcs = await FetchGogCatalogDlcsAsync(cleanTitle, localGogDlcs.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));

        // Local Epic (.item + .egstore + Headless Legendary/Heroic installed & metadata catalog)
        var (localEpicAddons, legendaryCatalogAddons) = ScanLocalEpicAndLegendaryAddons(gameDir, cleanTitle);

        // Local EA App / Frostbite xpack*, Ubisoft Connect, and Engine/Paradox (.dlc) local expansion packs
        var localEngineAndStorePacks = ScanLocalEaUbisoftAndEngineDlcs(gameDir);

        string encTitle = Uri.EscapeDataString(cleanTitle);
        return new
        {
            ok = true,
            title = cleanTitle,
            steamAppId = cleanSteamId,
            acfPath,
            summary = new
            {
                totalSteamDlcs = totalSteamDlcCount,
                installedSteamDlcs = installedDepots.Keys.Intersect(steamDlcs.Select(x => ((dynamic)x).appId as string ?? ""), StringComparer.OrdinalIgnoreCase).Count(),
                freeClaimableSteamDlcs = steamDlcs.Count(x => ((dynamic)x).isFree && !((dynamic)x).depotDetected),
                localGogDlcsInstalled = localGogDlcs.Count,
                gogCatalogDlcs = storeGogDlcs.Count,
                localEpicAddonsInstalled = localEpicAddons.Count,
                epicCatalogAddons = legendaryCatalogAddons.Count,
                localEnginePacksInstalled = localEngineAndStorePacks.Count
            },
            steam = new
            {
                appId = cleanSteamId,
                totalDlcCount = totalSteamDlcCount,
                shownCount = steamDlcs.Count,
                items = steamDlcs,
                allDlcStoreUrl = !string.IsNullOrEmpty(cleanSteamId) ? $"https://store.steampowered.com/dlc/{cleanSteamId}/" : ""
            },
            gog = new
            {
                installedLocal = localGogDlcs,
                totalCount = storeGogDlcs.Count,
                items = storeGogDlcs
            },
            epic = new
            {
                installedAddons = localEpicAddons,
                catalogAddons = legendaryCatalogAddons
            },
            localPacks = localEngineAndStorePacks,
            storeLinks = new
            {
                steamUrl = !string.IsNullOrEmpty(cleanSteamId) ? $"https://store.steampowered.com/dlc/{cleanSteamId}/" : $"https://store.steampowered.com/search/?term={encTitle}",
                steamDbAppUrl = !string.IsNullOrEmpty(cleanSteamId) ? $"https://steamdb.info/app/{cleanSteamId}/dlc/" : $"https://steamdb.info/search/?a=app&q={encTitle}",
                steamDbDepotsUrl = !string.IsNullOrEmpty(cleanSteamId) ? $"https://steamdb.info/app/{cleanSteamId}/depots/" : "",
                gogUrl = $"https://www.gog.com/en/games?query={encTitle}&productType=dlc",
                epicUrl = $"https://store.epicgames.com/en-US/browse?q={encTitle}&category=AddOn",
                xboxUrl = $"https://www.xbox.com/en-US/search?q={encTitle}",
                pcgwUrl = $"https://www.pcgamingwiki.com/w/index.php?search={encTitle}"
            }
        };
    }

    private async Task<string> ResolveSteamAppIdByTitleAsync(string cleanTitle)
    {
        try
        {
            string enc = Uri.EscapeDataString(cleanTitle);
            string srJson = await Http.GetStringAsync($"https://store.steampowered.com/api/storesearch/?term={enc}&cc=us&l=english");
            using var srDoc = JsonDocument.Parse(srJson);
            if (srDoc.RootElement.TryGetProperty("items", out var arr) && arr.GetArrayLength() > 0)
            {
                string normTarget = NormalizeKey(cleanTitle);
                bool queryIsDlcSubItem = Regex.IsMatch(cleanTitle, @"(?i)\b(upgrade|soundtrack|ost|artbook|season\s+pass)\b");
                string? fallbackBaseId = null;

                foreach (var it in arr.EnumerateArray())
                {
                    string nm = it.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    if (!it.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out long sid)) continue;
                    bool isSubItem = !queryIsDlcSubItem && Regex.IsMatch(nm, @"(?i)\b(deluxe\s+upgrade|edition\s+upgrade|upgrade\s+pack|soundtrack|\bost\b|artbook|bonus\s+content|season\s+pass|demo|playtest)\b");
                    string normNm = NormalizeKey(CleanTitleForStoreLookup(nm));
                    if (!isSubItem && normNm == normTarget)
                        return sid.ToString();
                    if (!isSubItem && fallbackBaseId == null && (normNm.StartsWith(normTarget, StringComparison.Ordinal) || normTarget.StartsWith(normNm, StringComparison.Ordinal)))
                        fallbackBaseId = sid.ToString();
                }
                if (!string.IsNullOrEmpty(fallbackBaseId))
                    return fallbackBaseId;
                if (arr[0].TryGetProperty("id", out var fId) && fId.TryGetInt64(out long firstSid))
                    return firstSid.ToString();
            }
        }
        catch { }
        return "";
    }

    private async Task<List<string>> FetchAllSteamDlcIdsForAppAsync(string appId)
    {
        var ids = new List<string>();
        try
        {
            string json = await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&l=english");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(appId, out var appObj) &&
                appObj.TryGetProperty("success", out var okEl) && okEl.GetBoolean() &&
                appObj.TryGetProperty("data", out var data) &&
                data.TryGetProperty("dlc", out var dlcArr) && dlcArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in dlcArr.EnumerateArray())
                    if (el.TryGetInt64(out long did)) ids.Add(did.ToString());
            }
        }
        catch { }
        return ids;
    }

    private async Task<Dictionary<string, CachedSteamDlcMeta>> HydrateSteamDlcMetadataBatchAsync(List<string> dlcIds, bool forceRefresh)
    {
        var result = new Dictionary<string, CachedSteamDlcMeta>(StringComparer.OrdinalIgnoreCase);
        if (dlcIds.Count == 0) return result;

        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var toFetch = new List<string>();

        lock (_lock)
        {
            foreach (var id in dlcIds)
            {
                if (!forceRefresh && _dlcMetaCache.TryGetValue(id, out var hit) && (nowUnix - hit.CachedAtUnix) < 86400 * 3)
                    result[id] = hit;
                else
                    toFetch.Add(id);
            }
        }

        if (toFetch.Count > 0)
        {
            // Hydrate up to 120 uncached DLCs per call in polite parallel workers (6 concurrent)
            using var sem = new SemaphoreSlim(6, 6);
            var tasks = toFetch.Take(120).Select(async did =>
            {
                await sem.WaitAsync();
                try
                {
                    string j = await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={did}&l=english&filters=basic,price_overview,release_date");
                    using var doc = JsonDocument.Parse(j);
                    if (doc.RootElement.TryGetProperty(did, out var dObj) &&
                        dObj.TryGetProperty("success", out var ds) && ds.GetBoolean() &&
                        dObj.TryGetProperty("data", out var dd))
                    {
                        bool isFree = dd.TryGetProperty("is_free", out var fEl) && fEl.GetBoolean();
                        string finalFmt = isFree ? "Free" : "";
                        string initFmt = "";
                        int disc = 0;
                        if (dd.TryGetProperty("price_overview", out var po) && po.ValueKind == JsonValueKind.Object)
                        {
                            if (po.TryGetProperty("final_formatted", out var ff)) finalFmt = ff.GetString() ?? finalFmt;
                            if (po.TryGetProperty("initial_formatted", out var inf)) initFmt = inf.GetString() ?? "";
                            if (po.TryGetProperty("discount_percent", out var dp) && dp.TryGetInt32(out int dVal)) disc = dVal;
                        }
                        var meta = new CachedSteamDlcMeta
                        {
                            AppId = did,
                            Name = dd.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? $"Steam DLC #{did}") : $"Steam DLC #{did}",
                            IsFree = isFree,
                            PriceFormatted = finalFmt,
                            InitialPriceFormatted = initFmt,
                            DiscountPercent = disc,
                            ReleaseDate = dd.TryGetProperty("release_date", out var rd) && rd.TryGetProperty("date", out var dt) ? (dt.GetString() ?? "") : "",
                            HeaderImage = dd.TryGetProperty("header_image", out var hi) ? (hi.GetString() ?? "") : "",
                            CachedAtUnix = nowUnix
                        };
                        lock (_lock)
                        {
                            _dlcMetaCache[did] = meta;
                            result[did] = meta;
                        }
                    }
                }
                catch { }
                finally { sem.Release(); }
            });
            await Task.WhenAll(tasks);
            SaveDlcMetaCache();
        }

        return result;
    }

    private static string CleanTitleForStoreLookup(string rawTitle, string? gameDir = null)
    {
        // Prefer canonical root goggame-*.info title when available on disk
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            try
            {
                foreach (var infoPath in Directory.EnumerateFiles(gameDir, "goggame-*.info", SearchOption.TopDirectoryOnly))
                {
                    var j = JsonNode.Parse(File.ReadAllText(infoPath));
                    string gid = j?["gameId"]?.ToString() ?? "";
                    string rootId = j?["rootGameId"]?.ToString() ?? gid;
                    string nm = (j?["name"]?.ToString() ?? "").Trim();
                    if (!string.IsNullOrEmpty(gid) && gid.Equals(rootId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(nm))
                        return nm;
                }
            }
            catch { }
        }

        string s = (rawTitle ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return "";
        // Convert dotted scene/folder names when no spaces exist
        if (!s.Contains(' ') && s.Count(c => c == '.') >= 2)
            s = s.Replace('.', ' ');
        s = Regex.Replace(s, @"\s*\([^)]*\)", " ");
        s = Regex.Replace(s, @"\s*\[[^\]]*\]", " ");
        s = Regex.Replace(s, @"(?i)[-_.\s]+(InsaneRamZes|SteamRIP\.com|SteamGG\.NET|Gamdie\.com|ElAmigos|FitGirl|DODI|GOG|RUNE|TENOKE).*$", "");
        s = Regex.Replace(s, @"(?i)\s+\bv?\d+(?:\.\d+)+[a-z]?\b.*$", "");
        s = Regex.Replace(s, @"(?i)\b(digital\s+deluxe\s+edition|deluxe\s+edition|ultimate\s+edition|gold\s+edition|complete\s+edition|definitive\s+edition|game\s+of\s+the\s+year(\s+edition)?|goty(\s+edition)?|director'?s\s+cut|incl\.?\s+all\s+dlcs?|all\s+dlcs?)\b", " ");
        return Regex.Replace(s, @"\s{2,}", " ").Trim(' ', '-', '_', ':');
    }

    private static List<LocalGogDlcItem> ScanLocalGogDlcManifests(string? gameDir)
    {
        var list = new List<LocalGogDlcItem>();
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return list;
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string rootGameId = "";

        try
        {
            // Scan top-level and up to depth 2 subfolders (skipping .ucc-* and _backup) for goggame-*.info
            var infoFiles = new List<string>();
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((gameDir, 0));
            while (stack.Count > 0)
            {
                var (cur, d) = stack.Pop();
                try { infoFiles.AddRange(Directory.EnumerateFiles(cur, "goggame-*.info", SearchOption.TopDirectoryOnly)); } catch { }
                if (d >= 2) continue;
                IEnumerable<string> subs = Array.Empty<string>();
                try { subs = Directory.EnumerateDirectories(cur, "*", SearchOption.TopDirectoryOnly); } catch { }
                foreach (var sub in subs)
                {
                    string leaf = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(leaf) || leaf.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith("_", StringComparison.Ordinal))
                        continue;
                    stack.Push((sub, d + 1));
                }
            }

            foreach (var infoPath in infoFiles)
            {
                try
                {
                    var j = JsonNode.Parse(File.ReadAllText(infoPath));
                    string gid = j?["gameId"]?.ToString() ?? "";
                    string rid = j?["rootGameId"]?.ToString() ?? gid;
                    if (!string.IsNullOrEmpty(gid) && gid.Equals(rid, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(rootGameId))
                        rootGameId = rid;
                }
                catch { }
            }

            foreach (var infoPath in infoFiles)
            {
                try
                {
                    var j = JsonNode.Parse(File.ReadAllText(infoPath));
                    string gid = j?["gameId"]?.ToString() ?? "";
                    string rid = j?["rootGameId"]?.ToString() ?? rootGameId;
                    string name = j?["name"]?.ToString() ?? Path.GetFileNameWithoutExtension(infoPath);
                    if (!string.IsNullOrEmpty(gid) && !gid.Equals(rid, StringComparison.OrdinalIgnoreCase) && seenIds.Add(gid))
                    {
                        list.Add(new LocalGogDlcItem
                        {
                            Id = gid,
                            Name = name,
                            InfoFile = Path.GetRelativePath(gameDir, infoPath)
                        });
                    }
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    private static (List<object> InstalledAddons, List<object> CatalogAddons) ScanLocalEpicAndLegendaryAddons(string? gameDir, string cleanTitle)
    {
        var list = new List<object>();
        var catalog = new List<object>();
        string? normDir = (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
            ? Path.GetFullPath(gameDir).TrimEnd('\\', '/')
            : null;
        string? baseAppName = null;
        var seenAddonApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Official Epic Games Launcher ProgramData\Epic\EpicGamesLauncher\Data\Manifests\*.item
        string epicManifestsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (normDir != null && Directory.Exists(epicManifestsDir))
        {
            try
            {
                foreach (var itemFile in Directory.EnumerateFiles(epicManifestsDir, "*.item", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var j = JsonNode.Parse(File.ReadAllText(itemFile));
                        string instLoc = (j?["InstallLocation"]?.ToString() ?? "").Trim();
                        if (string.IsNullOrEmpty(instLoc)) continue;
                        if (!Path.GetFullPath(instLoc).TrimEnd('\\', '/').Equals(normDir, StringComparison.OrdinalIgnoreCase))
                            continue;

                        string appName = j?["AppName"]?.ToString() ?? "";
                        string mainApp = j?["MainGameAppName"]?.ToString() ?? appName;
                        string dispName = j?["DisplayName"]?.ToString() ?? appName;
                        string catId = j?["CatalogItemId"]?.ToString() ?? "";
                        string ver = j?["AppVersionString"]?.ToString() ?? "";

                        if (!string.IsNullOrEmpty(appName) && appName.Equals(mainApp, StringComparison.OrdinalIgnoreCase))
                        {
                            baseAppName = appName;
                        }
                        else if (!string.IsNullOrEmpty(appName) && seenAddonApps.Add(appName))
                        {
                            list.Add(new
                            {
                                name = dispName,
                                appName,
                                catalogItemId = catId,
                                version = ver,
                                manifestFile = Path.GetFileName(itemFile),
                                source = "Epic Games Launcher"
                            });
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        // 2. Headless Epic / Heroic / Legendary (~/.config/legendary OR %APPDATA%/heroic/legendaryConfig/legendary)
        string homeLegDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".config\legendary");
        string heroicLegDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"heroic\legendaryConfig\legendary");
        string legDir = File.Exists(Path.Combine(homeLegDir, "installed.json")) || Directory.Exists(Path.Combine(homeLegDir, "metadata"))
            ? homeLegDir
            : (Directory.Exists(heroicLegDir) ? heroicLegDir : homeLegDir);
        string legInstPath = Path.Combine(legDir, "installed.json");
        if (File.Exists(legInstPath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(legInstPath)) is JsonObject instObj)
                {
                    foreach (var kv in instObj)
                    {
                        if (kv.Value is not JsonObject entry) continue;
                        string iPath = (entry["install_path"]?.ToString() ?? "").Trim();
                        bool sameDir = normDir != null && !string.IsNullOrEmpty(iPath)
                            && Path.GetFullPath(iPath).TrimEnd('\\', '/').Equals(normDir, StringComparison.OrdinalIgnoreCase);
                        bool isDlc = entry["is_dlc"]?.GetValue<bool>() == true;
                        if (sameDir && !isDlc && string.IsNullOrEmpty(baseAppName))
                            baseAppName = kv.Key;
                        else if (sameDir && isDlc && seenAddonApps.Add(kv.Key))
                        {
                            list.Add(new
                            {
                                name = entry["title"]?.ToString() ?? kv.Key,
                                appName = kv.Key,
                                catalogItemId = "",
                                version = entry["version"]?.ToString() ?? "",
                                manifestFile = "legendary/installed.json",
                                source = "Legendary / Heroic"
                            });
                        }
                    }
                }
            }
            catch { }
        }

        // 3. Fallback: .egstore\*.mancpn secondary distinct AppNames
        if (normDir != null)
        {
            string egStore = Path.Combine(normDir, ".egstore");
            if (Directory.Exists(egStore))
            {
                try
                {
                    var mancpnEntries = new List<(string AppName, string CatId, string FileName, DateTime WriteUtc)>();
                    foreach (var mancpn in Directory.EnumerateFiles(egStore, "*.mancpn", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            var j = JsonNode.Parse(File.ReadAllText(mancpn));
                            string appName = j?["AppName"]?.ToString() ?? "";
                            string catId = j?["CatalogItemId"]?.ToString() ?? "";
                            if (!string.IsNullOrEmpty(appName))
                                mancpnEntries.Add((appName, catId, Path.GetFileName(mancpn), File.GetLastWriteTimeUtc(mancpn)));
                        }
                        catch { }
                    }

                    var distinctApps = mancpnEntries
                        .GroupBy(x => x.AppName, StringComparer.OrdinalIgnoreCase)
                        .OrderByDescending(g => g.Count())
                        .ThenBy(g => g.Min(x => x.WriteUtc))
                        .ToList();

                    if (string.IsNullOrEmpty(baseAppName) && distinctApps.Count > 0)
                        baseAppName = distinctApps[0].Key;

                    foreach (var grp in distinctApps)
                    {
                        if (grp.Key.Equals(baseAppName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!seenAddonApps.Add(grp.Key)) continue;
                        var sample = grp.First();
                        list.Add(new
                        {
                            name = $"Epic Add-On ({sample.AppName})",
                            appName = sample.AppName,
                            catalogItemId = sample.CatId,
                            version = "",
                            manifestFile = sample.FileName,
                            source = "Epic .egstore"
                        });
                    }
                }
                catch { }
            }
        }

        // 4. Legendary cached metadata dlcItemList (surfaces official Epic catalog DLCs for any Epic game!)
        string legMetaDir = Path.Combine(legDir, "metadata");
        if (Directory.Exists(legMetaDir))
        {
            try
            {
                string? metaFile = !string.IsNullOrEmpty(baseAppName)
                    ? Path.Combine(legMetaDir, $"{baseAppName}.json")
                    : null;
                if (string.IsNullOrEmpty(metaFile) || !File.Exists(metaFile))
                {
                    string wantNorm = NormalizeKey(cleanTitle);
                    if (!string.IsNullOrEmpty(wantNorm))
                    {
                        foreach (var mf in Directory.EnumerateFiles(legMetaDir, "*.json", SearchOption.TopDirectoryOnly))
                        {
                            try
                            {
                                var mj = JsonNode.Parse(File.ReadAllText(mf));
                                string mt = mj?["app_title"]?.ToString() ?? mj?["metadata"]?["title"]?.ToString() ?? "";
                                if (NormalizeKey(CleanTitleForStoreLookup(mt)) == wantNorm) { metaFile = mf; break; }
                            }
                            catch { }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(metaFile) && File.Exists(metaFile))
                {
                    var mj = JsonNode.Parse(File.ReadAllText(metaFile));
                    if (mj?["metadata"]?["dlcItemList"] is JsonArray dlcArr)
                    {
                        foreach (var d in dlcArr.OfType<JsonObject>())
                        {
                            string dTitle = d["title"]?.ToString() ?? "";
                            string dId = d["id"]?.ToString() ?? "";
                            string dApp = d["releaseInfo"]?[0]?["appId"]?.ToString() ?? dId;
                            if (string.IsNullOrEmpty(dTitle)) continue;
                            bool inst = seenAddonApps.Contains(dApp);
                            catalog.Add(new
                            {
                                id = dId,
                                appName = dApp,
                                name = dTitle,
                                installed = inst
                            });
                        }
                    }
                }
            }
            catch { }
        }

        return (list, catalog);
    }

    private static List<object> ScanLocalEaUbisoftAndEngineDlcs(string? gameDir)
    {
        var packs = new List<object>();
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return packs;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddPack(string ecosystem, string id, string name, string relPath)
        {
            if (seen.Add($"{ecosystem}:{id}:{name}"))
                packs.Add(new { ecosystem, id, name, relativePath = relPath, installed = true });
        }

        try
        {
            // 1. Paradox Clausewitz .dlc descriptors (dlc\*.dlc, game\dlc\*.dlc, builtin_dlc\*.dlc, game\builtin_dlc\*.dlc)
            foreach (string sub in new[] { "dlc", @"game\dlc", "builtin_dlc", @"game\builtin_dlc" })
            {
                string dRoot = Path.Combine(gameDir, sub);
                if (!Directory.Exists(dRoot)) continue;
                bool isBuiltin = sub.Contains("builtin", StringComparison.OrdinalIgnoreCase);
                foreach (var df in Directory.EnumerateFiles(dRoot, "*.dlc", SearchOption.AllDirectories))
                {
                    string friendly = Path.GetFileNameWithoutExtension(df);
                    try
                    {
                        var m = Regex.Match(File.ReadAllText(df), @"name\s*=\s*""([^""]+)""");
                        if (m.Success) friendly = m.Groups[1].Value;
                    }
                    catch { }
                    AddPack(isBuiltin ? "Paradox Built-In DLC" : "Paradox Clausewitz DLC",
                        Path.GetFileNameWithoutExtension(df),
                        friendly,
                        Path.GetRelativePath(gameDir, df).Replace('\\', '/'));
                }
            }

            // Classic Clausewitz 1 (Victoria II expansions without .dlc descriptors)
            if (File.Exists(Path.Combine(gameDir, "v2game.exe")))
            {
                if (Directory.Exists(Path.Combine(gameDir, "battleplans")))
                    AddPack("Paradox Clausewitz Expansion", "hod", "Victoria II: Heart of Darkness", "battleplans");
                if (File.Exists(Path.Combine(gameDir, @"history\bookmarks.txt")) || Directory.Exists(Path.Combine(gameDir, "news")))
                    AddPack("Paradox Clausewitz Expansion", "ahd", "Victoria II: A House Divided", "news");
            }

            // 2. EA App / Origin (__Installer\DLC\*\__Installer\installerdata.xml & Frostbite Data\Win32\xpack* & Sims EP/GP/SP)
            string eaDlcInstallerRoot = Path.Combine(gameDir, @"__Installer\DLC");
            if (Directory.Exists(eaDlcInstallerRoot))
            {
                foreach (var dlcDir in Directory.EnumerateDirectories(eaDlcInstallerRoot))
                {
                    string leaf = Path.GetFileName(dlcDir);
                    string xmlPath = Path.Combine(dlcDir, @"__Installer\installerdata.xml");
                    string title = leaf;
                    if (File.Exists(xmlPath))
                    {
                        try
                        {
                            string xml = File.ReadAllText(xmlPath);
                            var m = Regex.Match(xml, @"<gameTitle\s+locale=""en_US"">([^<]+)</gameTitle>", RegexOptions.IgnoreCase);
                            if (m.Success) title = WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
                        }
                        catch { }
                    }
                    AddPack("EA App / Origin DLC", leaf, title, Path.GetRelativePath(gameDir, dlcDir));
                }
            }

            string frostbiteWin32 = Path.Combine(gameDir, @"Data\Win32");
            if (Directory.Exists(frostbiteWin32))
            {
                var bf1Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["xpack0"] = "Giant's Shadow Expansion (xpack0)",
                    ["xpack1"] = "They Shall Not Pass Expansion (xpack1)",
                    ["xpack2"] = "In the Name of the Tsar Expansion (xpack2)",
                    ["xpack3"] = "Turning Tides Expansion (xpack3)",
                    ["xpack4"] = "Apocalypse Expansion (xpack4)"
                };
                bool isBf1 = File.Exists(Path.Combine(gameDir, "bf1.exe"));
                foreach (var xpDir in Directory.EnumerateDirectories(frostbiteWin32, "xpack*", SearchOption.TopDirectoryOnly))
                {
                    string leaf = Path.GetFileName(xpDir);
                    if (leaf.Contains('-')) continue; // skip shared xpack1-3 bundle helper folder
                    string label = (isBf1 && bf1Map.TryGetValue(leaf, out var mapped)) ? mapped : $"Frostbite Expansion Pack ({leaf})";
                    AddPack("EA / Frostbite Expansion", leaf, label, Path.GetRelativePath(gameDir, xpDir));
                }
            }

            // 3. Ubisoft Connect (dlc_* / sounddata\dlc_* when uplay_install.manifest or upc/uplay loader DLL exists)
            bool isUbi = File.Exists(Path.Combine(gameDir, "uplay_install.manifest"))
                      || Directory.EnumerateFiles(gameDir, "*uplay_r*_loader*.dll", SearchOption.TopDirectoryOnly).Any()
                      || Directory.EnumerateFiles(gameDir, "*upc_r*_loader*.dll", SearchOption.TopDirectoryOnly).Any();
            if (isUbi)
            {
                foreach (var d in Directory.EnumerateDirectories(gameDir, "dlc*", SearchOption.TopDirectoryOnly))
                {
                    string leaf = Path.GetFileName(d);
                    AddPack("Ubisoft Connect Add-On", leaf, $"Ubisoft Installed Pack ({leaf})", leaf);
                }
            }
        }
        catch { }

        return packs;
    }

    public object ClaimOrInstallOfficialFreeDlc(string dlcAppId, string store = "Steam", string? storeUrl = null)
    {
        string cleanId = (dlcAppId ?? "").Trim();
        if (store.Equals("GOG", StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrWhiteSpace(storeUrl) && cleanId.StartsWith("gog-", StringComparison.OrdinalIgnoreCase)))
        {
            string url = !string.IsNullOrWhiteSpace(storeUrl) ? storeUrl! : "https://www.gog.com/en/games?priceRange=0,0&productType=dlc";
            _runner.LaunchDetached(url);
            return new { ok = true, store = "GOG", message = "Opened official GOG Free DLC page in your browser!" };
        }

        if (!Regex.IsMatch(cleanId, @"^\d+$"))
            return new { ok = false, message = "Valid numeric Steam DLC AppID is required." };

        // Desktop Steam client ignores +app_install (a steamcmd-only flag); always trigger the official steam://install/<id> protocol URI!
        _runner.LaunchDetached($"steam://install/{cleanId}");
        _runner.Log("Free DLC Claimer", $"Triggered official Steam install URI (steam://install/{cleanId})");
        LiveEventBus.Emit(
            category: "download_started",
            title: $"Official Free DLC Claimed (#{cleanId})",
            summary: $"Triggered official Steam install for free add-on #{cleanId}.",
            severity: "info",
            refreshTargets: new[] { "games", "downloads" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-games", SubTab = "updates", Label = "Updates & DLCs" },
            source: "Official DLC Claimer");
        return new { ok = true, store = "Steam", dlcAppId = cleanId, silent = false, message = $"Triggered official Steam claim & download for free DLC #{cleanId}!" };
    }

    private async Task<List<object>> FetchGogCatalogDlcsAsync(string cleanTitle, HashSet<string> installedIds)
    {
        var gogItems = new List<object>();
        if (string.IsNullOrWhiteSpace(cleanTitle)) return gogItems;
        try
        {
            string encTitle = Uri.EscapeDataString(cleanTitle);
            string gogJson = await Http.GetStringAsync($"https://catalog.gog.com/v1/catalog?productType=in:dlc&query=like:{encTitle}&limit=48");
            using var doc = JsonDocument.Parse(gogJson);
            if (!doc.RootElement.TryGetProperty("products", out var prods) || prods.ValueKind != JsonValueKind.Array) return gogItems;

            string normTarget = NormalizeKey(cleanTitle);
            var tokens = normTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.Length >= 2 && t != "the" && t != "and" && t != "of").ToList();

            foreach (var p in prods.EnumerateArray())
            {
                string pTitle = p.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
                string normP = NormalizeKey(pTitle);
                bool matches = !string.IsNullOrEmpty(normTarget) &&
                               (normP.Contains(normTarget, StringComparison.Ordinal) ||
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
                    if (price is "$0.00" or "0.00" or "€0.00" || price.Equals("free", StringComparison.OrdinalIgnoreCase))
                    {
                        price = "Free";
                        isFree = true;
                    }
                }
                string release = p.TryGetProperty("releaseDate", out var rdEl) ? (rdEl.GetString() ?? "") : "";
                bool inst = installedIds.Contains(id);
                gogItems.Add(new
                {
                    id,
                    name = pTitle,
                    price,
                    isFree,
                    installed = inst,
                    releaseDate = release,
                    storeUrl = storeLink
                });
            }
        }
        catch { }
        return gogItems;
    }

    // =========================================================================
    // 2. LIBRARY-WIDE "1-CLICK OFFICIAL FREE DLC & ADD-ON CLAIMER" (STEAM + GOG)
    // =========================================================================
    public async Task<object> ScanLibraryFreeDlcsAsync(int maxGames = 60)
    {
        int cap = Math.Clamp(maxGames, 5, 500);
        var allGames = _tasteSpace?.GetEnrichedGames(false) ?? new List<JsonObject>();
        var installedAll = allGames
            .Where(g => g["isInstalled"]?.GetValue<bool>() ?? false)
            .OrderByDescending(g => g["playtimeHours"]?.GetValue<double>() ?? 0)
            .ToList();

        var steamInstalled = installedAll
            .Where(g => !string.IsNullOrWhiteSpace(g["steamAppId"]?.ToString()) && g["steamAppId"]!.ToString().All(char.IsDigit))
            .Take(cap)
            .ToList();

        var gogInstalled = installedAll
            .Where(g =>
            {
                string src = g["source"]?.ToString() ?? "";
                string dir = g["dir"]?.ToString() ?? "";
                if (src.Contains("GOG", StringComparison.OrdinalIgnoreCase)) return true;
                return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) && Directory.EnumerateFiles(dir, "goggame-*.info", SearchOption.TopDirectoryOnly).Any();
            })
            .Take(Math.Min(cap, 100))
            .ToList();

        var claimable = new ConcurrentBag<object>();
        int totalFreeFound = 0;

        using var sem = new SemaphoreSlim(6, 6);
        var steamTasks = steamInstalled.Select(async g =>
        {
            await sem.WaitAsync();
            try
            {
                string gid = g["id"]?.ToString() ?? "";
                string gName = g["name"]?.ToString() ?? "";
                string appId = g["steamAppId"]!.ToString();

                var (_, installedDepots, sharedDepots) = ReadSteamAppManifestDepots(appId);
                var dlcIds = await FetchAllSteamDlcIdsForAppAsync(appId);
                if (dlcIds.Count == 0) return;

                var metas = await HydrateSteamDlcMetadataBatchAsync(dlcIds.Take(40).ToList(), false);
                foreach (var kv in metas)
                {
                    if (!kv.Value.IsFree) continue;
                    Interlocked.Increment(ref totalFreeFound);
                    bool already = installedDepots.ContainsKey(kv.Key) || sharedDepots.Contains(kv.Key, StringComparer.OrdinalIgnoreCase);
                    claimable.Add(new
                    {
                        store = "Steam",
                        parentGameId = gid,
                        parentGameName = gName,
                        parentSteamAppId = appId,
                        dlcAppId = kv.Key,
                        dlcName = kv.Value.Name,
                        releaseDate = kv.Value.ReleaseDate,
                        alreadyInstalled = already,
                        installUri = $"steam://install/{kv.Key}",
                        storeUrl = $"https://store.steampowered.com/app/{kv.Key}/"
                    });
                }
            }
            catch { }
            finally { sem.Release(); }
        });

        var gogTasks = gogInstalled.Select(async g =>
        {
            await sem.WaitAsync();
            try
            {
                string gid = g["id"]?.ToString() ?? "";
                string gName = g["name"]?.ToString() ?? "";
                string gDir = g["dir"]?.ToString() ?? "";
                var localDlcs = ScanLocalGogDlcManifests(gDir);
                var localIds = localDlcs.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                string lookupTitle = CleanTitleForStoreLookup(gName, gDir);
                var catalogDlcs = await FetchGogCatalogDlcsAsync(lookupTitle, localIds);
                foreach (dynamic item in catalogDlcs)
                {
                    if (!(bool)item.isFree) continue;
                    Interlocked.Increment(ref totalFreeFound);
                    bool already = (bool)item.installed;
                    string sUrl = (string)item.storeUrl;
                    claimable.Add(new
                    {
                        store = "GOG",
                        parentGameId = gid,
                        parentGameName = lookupTitle,
                        parentSteamAppId = "",
                        dlcAppId = $"gog-{(string)item.id}",
                        dlcName = (string)item.name,
                        releaseDate = (string)item.releaseDate,
                        alreadyInstalled = already,
                        installUri = sUrl,
                        storeUrl = sUrl
                    });
                }
            }
            catch { }
            finally { sem.Release(); }
        });

        await Task.WhenAll(steamTasks.Concat(gogTasks));

        var ordered = claimable
            .OrderBy(x => ((dynamic)x).alreadyInstalled ? 1 : 0)
            .ThenBy(x => ((dynamic)x).store as string)
            .ThenBy(x => ((dynamic)x).parentGameName as string)
            .ToList();

        int unclaimedCount = ordered.Count(x => !((dynamic)x).alreadyInstalled);
        int totalScanned = steamInstalled.Count + gogInstalled.Count;
        return new
        {
            ok = true,
            scannedGamesCount = totalScanned,
            scannedSteamCount = steamInstalled.Count,
            scannedGogCount = gogInstalled.Count,
            totalFreeDlcsFound = totalFreeFound,
            unclaimedFreeDlcsCount = unclaimedCount,
            items = ordered,
            message = $"Scanned {steamInstalled.Count} Steam + {gogInstalled.Count} GOG installed games — found {totalFreeFound} official Free DLCs ({unclaimedCount} ready to claim/install in 1 click)!"
        };
    }

    // =========================================================================
    // 3. PER-DEPOT & OPTIONAL DLC DISK-SPACE ANALYZER (SPOT 4K PACK / OST BLOAT)
    // =========================================================================
    public object AnalyzeGameDepotsAndDiskBloat(string? steamAppId, string? gameDir, string? gameName = null)
    {
        var (acfPath, installedDepots, sharedDepots) = ReadSteamAppManifestDepots(steamAppId ?? "");

        Dictionary<string, CachedSteamDlcMeta> metaSnap;
        lock (_lock) metaSnap = new Dictionary<string, CachedSteamDlcMeta>(_dlcMetaCache, StringComparer.OrdinalIgnoreCase);

        var depotsList = installedDepots
            .OrderByDescending(kv => kv.Value.SizeBytes)
            .Select(kv =>
            {
                metaSnap.TryGetValue(kv.Key, out var m);
                return new
                {
                    depotId = kv.Key,
                    label = m?.Name ?? (kv.Key == steamAppId ? "Base Game Core" : $"Steam Depot #{kv.Key}"),
                    manifestId = kv.Value.ManifestId,
                    sizeBytes = kv.Value.SizeBytes,
                    sizeGb = Math.Round(kv.Value.SizeBytes / (1024.0 * 1024 * 1024), 2),
                    sizeMb = Math.Round(kv.Value.SizeBytes / (1024.0 * 1024), 1),
                    steamDbDepotUrl = $"https://steamdb.info/depot/{kv.Key}/"
                };
            }).ToList();

        var optionalFolders = new List<object>();
        long optionalBytesTotal = 0;

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            var bloatRx = new Regex(@"(?i)(soundtrack|\bost\b|artbook|digital[ _-]?extras|bonus|wallpaper|highres|4k[ _-]?textures|hd[ _-]?textures|\bdlc\b|voice|french|german|spanish|italian|russian|japanese|chinese|polish|brazilian)");
            try
            {
                // Scan top 2 levels of subfolders & large optional files (>75 MB)
                foreach (var dir in Directory.EnumerateDirectories(gameDir, "*", SearchOption.TopDirectoryOnly))
                {
                    string dn = Path.GetFileName(dir);
                    if (bloatRx.IsMatch(dn))
                    {
                        long sz = ComputeDirectorySizeSafe(dir, maxFiles: 6000);
                        if (sz >= 10L * 1024 * 1024)
                        {
                            optionalBytesTotal += sz;
                            optionalFolders.Add(new
                            {
                                kind = "folder",
                                name = dn,
                                fullPath = dir,
                                sizeBytes = sz,
                                sizeGb = Math.Round(sz / (1024.0 * 1024 * 1024), 2),
                                sizeMb = Math.Round(sz / (1024.0 * 1024), 1)
                            });
                        }
                    }
                }

                foreach (var file in Directory.EnumerateFiles(gameDir, "*.*", SearchOption.AllDirectories).Take(8000))
                {
                    string fn = Path.GetFileName(file);
                    if (!bloatRx.IsMatch(fn)) continue;
                    var fi = new FileInfo(file);
                    if (fi.Length >= 75L * 1024 * 1024)
                    {
                        // Avoid double counting if already inside an optional top-level folder
                        if (optionalFolders.Any(o => file.StartsWith(((dynamic)o).fullPath + "\\", StringComparison.OrdinalIgnoreCase)))
                            continue;
                        optionalBytesTotal += fi.Length;
                        optionalFolders.Add(new
                        {
                            kind = "file",
                            name = Path.GetRelativePath(gameDir, file),
                            fullPath = file,
                            sizeBytes = fi.Length,
                            sizeGb = Math.Round(fi.Length / (1024.0 * 1024 * 1024), 2),
                            sizeMb = Math.Round(fi.Length / (1024.0 * 1024), 1)
                        });
                    }
                }
            }
            catch { }
        }

        long totalDepotBytes = installedDepots.Values.Sum(x => x.SizeBytes);
        return new
        {
            ok = true,
            gameName = gameName ?? "",
            steamAppId = steamAppId ?? "",
            acfPath,
            totalDepotsCount = depotsList.Count,
            totalDepotsGb = Math.Round(totalDepotBytes / (1024.0 * 1024 * 1024), 2),
            sharedDepotsCount = sharedDepots.Count,
            depots = depotsList,
            optionalPacksCount = optionalFolders.Count,
            optionalPacksGb = Math.Round(optionalBytesTotal / (1024.0 * 1024 * 1024), 2),
            optionalPacks = optionalFolders.OrderByDescending(x => (long)((dynamic)x).sizeBytes).ToList(),
            steamPropertiesUri = !string.IsNullOrWhiteSpace(steamAppId) ? $"steam://nav/games/details/{steamAppId}" : ""
        };
    }

    private static (string AcfPath, Dictionary<string, (string ManifestId, long SizeBytes)> InstalledDepots, List<string> SharedDepots) ReadSteamAppManifestDepots(string appId)
    {
        var installed = new Dictionary<string, (string ManifestId, long SizeBytes)>(StringComparer.OrdinalIgnoreCase);
        var shared = new List<string>();
        if (string.IsNullOrWhiteSpace(appId) || !appId.All(char.IsDigit))
            return ("", installed, shared);

        foreach (var root in GetSteamLibraryRootsStatic())
        {
            string acf = Path.Combine(root, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(acf)) continue;
            try
            {
                string txt = File.ReadAllText(acf);
                var instBlock = ExtractVdfBlock(txt, "InstalledDepots");
                if (!string.IsNullOrEmpty(instBlock))
                {
                    foreach (Match m in Regex.Matches(instBlock, @"""(\d+)""\s*\{([^}]*)\}", RegexOptions.Singleline))
                    {
                        string did = m.Groups[1].Value;
                        string inner = m.Groups[2].Value;
                        string man = Regex.Match(inner, @"""manifest""\s+""(\d+)""").Groups[1].Value;
                        long.TryParse(Regex.Match(inner, @"""size""\s+""(\d+)""").Groups[1].Value, out long sz);
                        installed[did] = (man, sz);
                    }
                }
                var shBlock = ExtractVdfBlock(txt, "SharedDepots");
                if (!string.IsNullOrEmpty(shBlock))
                {
                    foreach (Match m in Regex.Matches(shBlock, @"""(\d+)""\s+""(\d+)"""))
                        shared.Add(m.Groups[1].Value);
                }
                return (acf, installed, shared);
            }
            catch { }
        }
        return ("", installed, shared);
    }

    private static string ExtractVdfBlock(string vdf, string key)
    {
        int idx = vdf.IndexOf($"\"{key}\"", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return "";
        int open = vdf.IndexOf('{', idx);
        if (open < 0) return "";
        int depth = 0;
        for (int i = open; i < vdf.Length; i++)
        {
            if (vdf[i] == '{') depth++;
            else if (vdf[i] == '}')
            {
                depth--;
                if (depth == 0) return vdf.Substring(open + 1, i - open - 1);
            }
        }
        return "";
    }

    private static List<string> GetSteamLibraryRootsStatic()
    {
        var roots = new List<string>();
        string baseRoot = PcProfileManager.Current.SteamRoot;
        if (!string.IsNullOrWhiteSpace(baseRoot) && Directory.Exists(baseRoot))
        {
            roots.Add(baseRoot);
            string vdf = Path.Combine(baseRoot, @"steamapps\libraryfolders.vdf");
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
        }
        return roots;
    }

    private static long ComputeDirectorySizeSafe(string dir, int maxFiles = 5000)
    {
        long sum = 0;
        int count = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                if (++count > maxFiles) break;
                try { sum += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }
        return sum;
    }

    // =========================================================================
    // 4. DEEP AUTHENTICODE DLL SIGNATURE & ANTI-CHEAT SAFETY SCANNER
    // =========================================================================
    private static readonly HashSet<string> StorefrontSdkDllNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam_api.dll", "steam_api64.dll", "steamclient.dll", "steamclient64.dll",
        "eossdk-win64-shipping.dll", "eossdk-win32-shipping.dll",
        "upc_r1_loader.dll", "upc_r1_loader64.dll", "uplay_r1_loader.dll", "uplay_r1_loader64.dll", "uplay_r2_loader.dll", "uplay_r2_loader64.dll"
    };

    private static readonly HashSet<string> ProxyLoaderDllNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "version.dll", "winmm.dll", "winhttp.dll", "hid.dll", "dinput8.dll", "ddraw.dll",
        "dxgi.dll", "d3d11.dll", "d3d12.dll", "d3d9.dll", "xinput1_3.dll", "xinput1_4.dll", "dwmapi.dll"
    };

    private static IEnumerable<string> EnumerateLiveGameFilesSkipBackups(string gameDir, string searchPattern)
    {
        var stack = new Stack<string>();
        stack.Push(gameDir);
        while (stack.Count > 0)
        {
            string cur = stack.Pop();
            IEnumerable<string> files = Array.Empty<string>();
            try { files = Directory.EnumerateFiles(cur, searchPattern, SearchOption.TopDirectoryOnly); } catch { }
            foreach (var f in files) yield return f;

            IEnumerable<string> subs = Array.Empty<string>();
            try { subs = Directory.EnumerateDirectories(cur, "*", SearchOption.TopDirectoryOnly); } catch { }
            foreach (var s in subs)
            {
                string leaf = Path.GetFileName(s);
                if (string.IsNullOrEmpty(leaf)
                    || leaf.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase)
                    || leaf.StartsWith("_", StringComparison.Ordinal))
                    continue;
                stack.Push(s);
            }
        }
    }

    private static bool IsGenuineMicrosoftSignedRuntimeDll(bool signatureValid, string? signerSubject)
        => signatureValid && !string.IsNullOrWhiteSpace(signerSubject)
           && signerSubject.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

    public object AuditGameDllIntegrityAndAntiCheat(string? gameDir, string? gameName = null, string? steamAppId = null)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = $"Game directory does not exist: {gameDir}" };

        var antiCheats = DetectAntiCheatsInDirectory(gameDir);
        var sdkFindings = new List<object>();
        var proxyFindings = new List<object>();
        var quarantinedFiles = new List<string>();

        int unsignedSdkCount = 0;
        int activeProxyCount = 0;

        try
        {
            foreach (var qf in EnumerateLiveGameFilesSkipBackups(gameDir, "*.ucc_ac_quarantine"))
                quarantinedFiles.Add(Path.GetRelativePath(gameDir, qf));

            foreach (var file in EnumerateLiveGameFilesSkipBackups(gameDir, "*.dll"))
            {
                string fn = Path.GetFileName(file);
                bool isSdk = StorefrontSdkDllNames.Contains(fn);
                bool isProxy = ProxyLoaderDllNames.Contains(fn);
                if (!isSdk && !isProxy) continue;

                var sig = VerifyAuthenticodeSignature(file);
                var fi = new FileInfo(file);
                string prodDesc = "";
                try { prodDesc = FileVersionInfo.GetVersionInfo(file).FileDescription ?? ""; } catch { }

                if (isSdk)
                {
                    if (!sig.IsValidSignature) unsignedSdkCount++;
                    sdkFindings.Add(new
                    {
                        fileName = fn,
                        relativePath = Path.GetRelativePath(gameDir, file),
                        fullPath = file,
                        sizeKb = Math.Round(fi.Length / 1024.0, 1),
                        signatureValid = sig.IsValidSignature,
                        signer = sig.SignerSubject,
                        description = prodDesc,
                        status = sig.IsValidSignature ? "Official Signed SDK" : "Unsigned / Standalone SDK DLL"
                    });
                }
                else if (isProxy)
                {
                    // Genuine Microsoft-signed DirectX/XInput redistributables (e.g. Valve's bin\xinput1_3.dll) are official runtimes, never proxy mods
                    if (IsGenuineMicrosoftSignedRuntimeDll(sig.IsValidSignature, sig.SignerSubject))
                        continue;

                    activeProxyCount++;
                    string knownModRole = ClassifyProxyModRole(gameDir, file, prodDesc, sig.SignerSubject);
                    proxyFindings.Add(new
                    {
                        fileName = fn,
                        relativePath = Path.GetRelativePath(gameDir, file),
                        fullPath = file,
                        sizeKb = Math.Round(fi.Length / 1024.0, 1),
                        signatureValid = sig.IsValidSignature,
                        signer = sig.SignerSubject,
                        modRole = knownModRole,
                        canQuarantine = true
                    });
                }
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Integrity scan error: {ex.Message}" };
        }

        bool hasAntiCheat = antiCheats.Count > 0;
        bool isOfficialStoreInstall = gameDir.Contains("steamapps", StringComparison.OrdinalIgnoreCase)
                                   || Directory.Exists(Path.Combine(gameDir, ".egstore"))
                                   || Directory.EnumerateFiles(gameDir, "goggame-*.info", SearchOption.TopDirectoryOnly).Any()
                                   || Directory.Exists(Path.Combine(gameDir, "__Installer"));

        string verdictLevel = (unsignedSdkCount > 0 && (hasAntiCheat || isOfficialStoreInstall)) ? "danger"
            : (hasAntiCheat && activeProxyCount > 0) ? "warning"
            : activeProxyCount > 0 ? "modded"
            : unsignedSdkCount > 0 ? "standalone"
            : "clean";

        string verdictText = verdictLevel switch
        {
            "danger" => hasAntiCheat
                ? $"CRITICAL ANTI-CHEAT WARNING: {unsignedSdkCount} unsigned/modified storefront SDK DLL(s) detected alongside {string.Join(", ", antiCheats)}! Run Official Store Verify before online play."
                : $"WARNING: {unsignedSdkCount} storefront SDK DLL(s) inside official store folder failed Authenticode signature verification! Run Official Store Verify before online play.",
            "warning" => $"CAUTION: Anti-Cheat ({string.Join(", ", antiCheats)}) detected alongside {activeProxyCount} proxy DLL(s) — quarantine proxy mods before online multiplayer!",
            "modded" => unsignedSdkCount > 0
                ? $"MODDED STANDALONE (Offline Safe • 0 Anti-Cheat): {activeProxyCount} graphics/HDR/co-op proxy DLL(s) active in standalone folder."
                : $"MODDED (Offline Safe): {activeProxyCount} graphics/HDR/co-op proxy DLL(s) active; all {sdkFindings.Count} storefront SDK DLLs carry valid official signatures.",
            "standalone" => $"STANDALONE / DRM-FREE (Offline Safe • 0 Anti-Cheat): Standalone offline folder ({unsignedSdkCount} unsigned SDK wrapper, 0 anti-cheat drivers).",
            _ => $"100% CLEAN & VERIFIED: All {sdkFindings.Count} storefront SDK DLL(s) carry valid official Authenticode signatures and 0 proxy wrappers."
        };

        return new
        {
            ok = true,
            gameName = gameName ?? Path.GetFileName(gameDir.TrimEnd('\\')),
            gameDir,
            steamAppId = steamAppId ?? "",
            verdictLevel,
            verdictText,
            antiCheats,
            hasAntiCheat,
            unsignedSdkCount,
            activeProxyCount,
            sdkDlls = sdkFindings,
            proxyDlls = proxyFindings,
            quarantinedProxyFiles = quarantinedFiles,
            steamValidateUri = !string.IsNullOrWhiteSpace(steamAppId) ? $"steam://validate/{steamAppId}" : ""
        };
    }

    public object QuarantineOrRestoreProxyDlls(string gameDir, string mode)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = "Game directory not found." };

        int changed = 0;
        if (mode.Equals("quarantine", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var file in EnumerateLiveGameFilesSkipBackups(gameDir, "*.dll").ToList())
            {
                if (!ProxyLoaderDllNames.Contains(Path.GetFileName(file))) continue;
                var sig = VerifyAuthenticodeSignature(file);
                if (IsGenuineMicrosoftSignedRuntimeDll(sig.IsValidSignature, sig.SignerSubject))
                    continue;
                string dst = file + ".ucc_ac_quarantine";
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(file, dst);
                changed++;
            }
            _runner.Log("Anti-Cheat Guard", $"Quarantined {changed} proxy DLL(s) in {gameDir} for safe online play.");
            return new { ok = true, changed, audit = AuditGameDllIntegrityAndAntiCheat(gameDir), message = $"Quarantined {changed} proxy DLL(s) — safe for online Anti-Cheat multiplayer!" };
        }
        else
        {
            foreach (var qf in EnumerateLiveGameFilesSkipBackups(gameDir, "*.ucc_ac_quarantine").ToList())
            {
                string orig = qf[..^".ucc_ac_quarantine".Length];
                if (File.Exists(orig)) File.Delete(orig);
                File.Move(qf, orig);
                changed++;
            }
            _runner.Log("Anti-Cheat Guard", $"Restored {changed} offline mod proxy DLL(s) in {gameDir}.");
            return new { ok = true, changed, audit = AuditGameDllIntegrityAndAntiCheat(gameDir), message = $"Restored {changed} mod proxy DLL(s)!" };
        }
    }

    private static List<string> DetectAntiCheatsInDirectory(string gameDir)
    {
        var list = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(Path.Combine(gameDir, "EasyAntiCheat")) ||
                Directory.EnumerateFiles(gameDir, "*EasyAntiCheat*", SearchOption.AllDirectories).Take(3).Any())
                list.Add("Easy Anti-Cheat (EAC)");

            if (Directory.Exists(Path.Combine(gameDir, "BattlEye")) ||
                Directory.EnumerateFiles(gameDir, "*BEService*", SearchOption.AllDirectories).Take(3).Any())
                list.Add("BattlEye");

            if (Directory.EnumerateFiles(gameDir, "*EAAntiCheat*", SearchOption.AllDirectories).Take(3).Any())
                list.Add("EA Javelin Anti-Cheat");

            if (Directory.Exists(Path.Combine(gameDir, "pbsvc")) || File.Exists(Path.Combine(gameDir, "pbsvc.exe")))
                list.Add("PunkBuster");
        }
        catch { }
        return list.ToList();
    }

    private static string ClassifyProxyModRole(string gameDir, string dllPath, string desc, string signer)
    {
        string dir = Path.GetDirectoryName(dllPath) ?? gameDir;
        string fn = Path.GetFileName(dllPath).ToLowerInvariant();

        // 1. Per-DLL specific loader roles first (so winhttp.dll / dinput8.dll / ddraw.dll aren't mislabeled as dxgi.dll HDR mods!)
        if (fn == "winhttp.dll")
        {
            if (File.Exists(Path.Combine(dir, "doorstop_config.ini")) || Directory.Exists(Path.Combine(dir, "BepInEx")) || Directory.Exists(Path.Combine(gameDir, "BepInEx")))
                return "BepInEx / Unity Doorstop Mod Loader";
        }
        if (fn == "ddraw.dll")
        {
            if (File.Exists(Path.Combine(dir, "ddraw.ini")) || desc.Contains("cnc-ddraw", StringComparison.OrdinalIgnoreCase))
                return "cnc-ddraw Classic DirectDraw Wrapper";
            return "DirectDraw Compatibility Wrapper";
        }
        if (fn == "dinput8.dll")
        {
            if (Directory.Exists(Path.Combine(dir, "reframework")) || File.Exists(Path.Combine(dir, "re2_fw_config.txt")))
                return "REFramework Mod & VR Loader";
            if (desc.Contains("Ultimate ASI Loader", StringComparison.OrdinalIgnoreCase) || Directory.EnumerateFiles(dir, "*.asi", SearchOption.TopDirectoryOnly).Any())
                return "Ultimate ASI Mod Loader";
            return "DirectInput8 Hook / Mod Loader";
        }
        if (fn is "winmm.dll" or "version.dll" or "dwmapi.dll" or "hid.dll")
        {
            if (desc.Contains("Ultimate ASI Loader", StringComparison.OrdinalIgnoreCase)
                || (Directory.Exists(Path.Combine(dir, "plugins")) && Directory.EnumerateFiles(Path.Combine(dir, "plugins"), "*.asi*", SearchOption.TopDirectoryOnly).Any())
                || Directory.EnumerateFiles(dir, "*.asi", SearchOption.TopDirectoryOnly).Any())
                return "Ultimate ASI / Native Plugin Loader";
            if (File.Exists(Path.Combine(dir, "doorstop_config.ini")) || Directory.Exists(Path.Combine(dir, "BepInEx")))
                return "BepInEx / Unity Doorstop Mod Loader";
            return !string.IsNullOrWhiteSpace(desc) && Regex.IsMatch(desc, @"^[A-Za-z0-9]") ? desc : $"Native Sideload Proxy ({fn})";
        }

        // 2. Graphics API Wrappers (dxgi.dll, d3d11.dll, d3d12.dll, d3d9.dll)
        bool hasAddon = Directory.EnumerateFiles(dir, "*.addon64", SearchOption.TopDirectoryOnly).Any()
                     || Directory.EnumerateFiles(dir, "*.addon32", SearchOption.TopDirectoryOnly).Any();
        bool hasOpti = File.Exists(Path.Combine(dir, "OptiScaler.ini")) || desc.Contains("OptiScaler", StringComparison.OrdinalIgnoreCase);
        bool hasSk = File.Exists(Path.Combine(dir, "SpecialK.ini")) || File.Exists(Path.Combine(dir, "default_dxgi.ini")) || desc.Contains("Special K", StringComparison.OrdinalIgnoreCase);
        bool hasDxvk = File.Exists(Path.Combine(dir, "dxvk.conf")) || desc.Contains("DXVK", StringComparison.OrdinalIgnoreCase);

        if (hasDxvk && (fn is "d3d9.dll" or "d3d11.dll" or "dxgi.dll"))
            return "DXVK Vulkan Translation";
        if (hasAddon && hasOpti && fn == "dxgi.dll")
            return "RenoDX 16-Bit HDR + OptiScaler FSR 4/XeSS Chain";
        if (hasOpti)
            return "OptiScaler FSR 4 / XeSS Upscaler";
        if (hasAddon || File.Exists(Path.Combine(dir, "ReShade.ini")))
            return "RenoDX / ReShade 16-Bit HDR";
        if (hasSk)
            return "Special K HDR / Frame Pacing";
        if (Directory.Exists(Path.Combine(dir, "BepInEx")) || Directory.Exists(Path.Combine(gameDir, "BepInEx")))
            return "BepInEx Unity Mod Loader";
        return string.IsNullOrWhiteSpace(desc) ? "Custom Proxy Wrapper DLL" : desc;
    }

    // Native WinVerifyTrust Authenticode Signature Verification
    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

    private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    public static (bool IsValidSignature, string SignerSubject) VerifyAuthenticodeSignature(string filePath)
    {
        bool valid = false;
        IntPtr filePathPtr = Marshal.StringToCoTaskMemUni(filePath);
        IntPtr fileInfoPtr = IntPtr.Zero;
        try
        {
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePathPtr,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };
            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

            var wvtData = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE (offline fast check)
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = fileInfoPtr,
                dwStateAction = 0,
                dwProvFlags = 0x00000010 // WTD_CACHE_ONLY_URL_RETRIEVAL
            };

            uint result = WinVerifyTrust(new IntPtr(-1), WINTRUST_ACTION_GENERIC_VERIFY_V2, ref wvtData);
            valid = result == 0;
        }
        catch { valid = false; }
        finally
        {
            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
            if (filePathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePathPtr);
        }

        string subject = "Unsigned";
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = X509Certificate.CreateFromSignedFile(filePath);
            using var cert2 = new X509Certificate2(cert);
#pragma warning restore SYSLIB0057
            subject = cert2.GetNameInfo(X509NameType.SimpleName, false) ?? cert.Subject;
        }
        catch { }

        return (valid, subject);
    }

    // =========================================================================
    // 5. OFFICIAL PARADOX INTERACTIVE PLAYSET, OWNED-DLC TOGGLE & LAUNCHER REPAIR
    // =========================================================================
    private static string NormalizeParadoxMatchKey(string s)
    {
        string t = CleanTitleForStoreLookup(s).Replace("GamePass", "", StringComparison.OrdinalIgnoreCase);
        t = Regex.Replace(t, @"\bIV\b", "4", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\bIII\b", "3", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\bII\b", "2", RegexOptions.IgnoreCase);
        return NormalizeKey(t);
    }

    private static bool ParadoxKeysMatch(string docsKey, string libGameKey)
    {
        if (string.IsNullOrEmpty(docsKey) || string.IsNullOrEmpty(libGameKey)) return false;
        if (docsKey == libGameKey) return true;
        // e.g. Paradox Documents folder "Imperator" <-> Game Title "Imperator: Rome" ("imperator" vs "imperator rome")
        if (docsKey == "imperator" && libGameKey.StartsWith("imperator ", StringComparison.Ordinal)) return true;
        if (libGameKey == "imperator" && docsKey.StartsWith("imperator ", StringComparison.Ordinal)) return true;
        return false;
    }

    public object GetParadoxGamesState()
    {
        string docsPdx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Paradox Interactive");
        string localLauncherDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Paradox Interactive");
        string roamingLauncherDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Paradox Interactive\launcher-v2");

        var installedLib = (_tasteSpace?.GetEnrichedGames(false) ?? new List<JsonObject>())
            .Where(g => g["isInstalled"]?.GetValue<bool>() ?? false)
            .ToList();
        var matchedInstallDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gamesList = new List<object>();

        if (Directory.Exists(docsPdx))
        {
            foreach (var dir in Directory.EnumerateDirectories(docsPdx))
            {
                string folderName = Path.GetFileName(dir);
                string dlcLoadPath = Path.Combine(dir, "dlc_load.json");
                string sqlitePath = Path.Combine(dir, "launcher-v2.sqlite");

                // Match ALL installed folders for this Paradox title (e.g. Steam + Standalone) and pick the richest .dlc install while merging all discovered .dlc packs!
                string cleanKey = NormalizeParadoxMatchKey(folderName);
                var matchingGames = installedLib
                    .Where(g => ParadoxKeysMatch(cleanKey, NormalizeParadoxMatchKey(g["name"]?.ToString() ?? "")))
                    .Select(g => g["dir"]?.ToString() ?? "")
                    .Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(d => (Dir: d, Dlcs: DiscoverParadoxOwnedDlcFiles(d, new List<string>())))
                    .OrderByDescending(x => x.Dlcs.Count)
                    .ToList();
                foreach (var mg in matchingGames) matchedInstallDirs.Add(mg.Dir);
                string installDir = matchingGames.FirstOrDefault().Dir ?? "";

                // Parse dlc_load.json
                var disabledDlcs = new List<string>();
                var enabledMods = new List<string>();
                if (File.Exists(dlcLoadPath))
                {
                    try
                    {
                        var j = JsonNode.Parse(File.ReadAllText(dlcLoadPath));
                        if (j?["disabled_dlcs"] is JsonArray da)
                            disabledDlcs.AddRange(da.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0));
                        if (j?["enabled_mods"] is JsonArray ma)
                            enabledMods.AddRange(ma.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0));
                    }
                    catch { }
                }

                // Scan owned/installed .dlc files in installDir\dlc or installDir\game\dlc + merge any paths referenced in dlc_load.json
                var ownedDlcs = DiscoverParadoxOwnedDlcFiles(installDir, disabledDlcs);

                // Read launcher-v2.sqlite playsets, mods & knex migration lock status
                bool migrationLocked = false;
                string activePlaysetName = "";
                var sqliteMods = new List<object>();
                if (File.Exists(sqlitePath))
                {
                    try
                    {
                        using var conn = new SqliteConnection($"Data Source={sqlitePath};Mode=ReadOnly");
                        conn.Open();
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "SELECT is_locked FROM knex_migrations_lock LIMIT 1";
                            var val = cmd.ExecuteScalar();
                            if (val != null && Convert.ToInt32(val) != 0) migrationLocked = true;
                        }
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "SELECT name FROM playsets WHERE isActive = 1 LIMIT 1";
                            activePlaysetName = cmd.ExecuteScalar()?.ToString() ?? "";
                        }
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = "SELECT id, COALESCE(displayName, name, id), COALESCE(version,''), COALESCE(source,'local'), COALESCE(gameRegistryId,'') FROM mods LIMIT 100";
                            using var rdr = cmd.ExecuteReader();
                            while (rdr.Read())
                            {
                                string regId = rdr.GetString(4);
                                sqliteMods.Add(new
                                {
                                    id = rdr.GetString(0),
                                    name = rdr.GetString(1),
                                    version = rdr.GetString(2),
                                    source = rdr.GetString(3),
                                    registryPath = regId,
                                    enabledInDlcLoad = !string.IsNullOrEmpty(regId) && enabledMods.Contains(regId, StringComparer.OrdinalIgnoreCase)
                                });
                            }
                        }
                    }
                    catch { }
                }

                gamesList.Add(new
                {
                    folderName,
                    docsDir = dir,
                    installDir,
                    isInstalledOnDisk = !string.IsNullOrEmpty(installDir) && Directory.Exists(installDir),
                    hasDlcLoadJson = File.Exists(dlcLoadPath),
                    hasLauncherSqlite = File.Exists(sqlitePath),
                    migrationLocked,
                    activePlaysetName,
                    disabledDlcCount = disabledDlcs.Count,
                    enabledModCount = enabledMods.Count,
                    ownedDlcs,
                    mods = sqliteMods
                });
            }
        }

        // Also discover any installed Clausewitz game on disk (with dlc\*.dlc or game\dlc\*.dlc) even before its first launch creates Documents\Paradox Interactive\<Game>!
        foreach (var g in installedLib)
        {
            string gDir = g["dir"]?.ToString() ?? "";
            if (string.IsNullOrEmpty(gDir) || matchedInstallDirs.Contains(gDir) || !Directory.Exists(gDir)) continue;
            bool hasClausewitzDlc = (Directory.Exists(Path.Combine(gDir, "dlc")) && Directory.EnumerateFiles(Path.Combine(gDir, "dlc"), "*.dlc", SearchOption.AllDirectories).Any())
                                 || (Directory.Exists(Path.Combine(gDir, @"game\dlc")) && Directory.EnumerateFiles(Path.Combine(gDir, @"game\dlc"), "*.dlc", SearchOption.AllDirectories).Any());
            if (!hasClausewitzDlc) continue;

            string rawName = CleanTitleForStoreLookup(g["name"]?.ToString() ?? Path.GetFileName(gDir));
            string defaultDocsLeaf = rawName.Equals("Imperator: Rome", StringComparison.OrdinalIgnoreCase) || rawName.Equals("Imperator Rome", StringComparison.OrdinalIgnoreCase)
                ? "Imperator"
                : rawName;
            string targetDocsDir = Path.Combine(docsPdx, defaultDocsLeaf);
            var ownedDlcs = DiscoverParadoxOwnedDlcFiles(gDir, new List<string>());
            gamesList.Add(new
            {
                folderName = defaultDocsLeaf,
                docsDir = targetDocsDir,
                installDir = gDir,
                isInstalledOnDisk = true,
                hasDlcLoadJson = File.Exists(Path.Combine(targetDocsDir, "dlc_load.json")),
                hasLauncherSqlite = File.Exists(Path.Combine(targetDocsDir, "launcher-v2.sqlite")),
                migrationLocked = false,
                activePlaysetName = "",
                disabledDlcCount = 0,
                enabledModCount = 0,
                ownedDlcs,
                mods = new List<object>()
            });
        }

        return new
        {
            ok = true,
            paradoxDocsFound = Directory.Exists(docsPdx) || gamesList.Count > 0,
            launcherV2Installed = Directory.Exists(localLauncherDir) || Directory.Exists(roamingLauncherDir),
            localLauncherDir,
            gamesCount = gamesList.Count,
            games = gamesList
        };
    }

    private static List<object> DiscoverParadoxOwnedDlcFiles(string installDir, List<string> disabledRelPaths)
    {
        var map = new Dictionary<string, (string Name, string RelPath, bool Enabled)>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
        {
            string[] roots = { Path.Combine(installDir, "dlc"), Path.Combine(installDir, @"game\dlc"), Path.Combine(installDir, "builtin_dlc"), Path.Combine(installDir, @"game\builtin_dlc") };
            foreach (var r in roots.Where(Directory.Exists))
            {
                string baseForRel = Directory.GetParent(r)?.FullName ?? installDir;
                try
                {
                    foreach (var dlcFile in Directory.EnumerateFiles(r, "*.dlc", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(baseForRel, dlcFile).Replace('\\', '/');
                        string friendly = Path.GetFileNameWithoutExtension(dlcFile);
                        try
                        {
                            string txt = File.ReadAllText(dlcFile);
                            var m = Regex.Match(txt, @"name\s*=\s*""([^""]+)""");
                            if (m.Success) friendly = m.Groups[1].Value;
                        }
                        catch { }
                        bool isDisabled = disabledRelPaths.Contains(rel, StringComparer.OrdinalIgnoreCase);
                        map[rel] = (friendly, rel, !isDisabled);
                    }
                }
                catch { }
            }

            // Classic Clausewitz 1 (Victoria II integrated expansions without .dlc files)
            if (map.Count == 0 && File.Exists(Path.Combine(installDir, "v2game.exe")))
            {
                if (Directory.Exists(Path.Combine(installDir, "battleplans")))
                    map["expansion/heart_of_darkness"] = ("Victoria II: Heart of Darkness (Integrated)", "expansion/heart_of_darkness", true);
                if (Directory.Exists(Path.Combine(installDir, "news")))
                    map["expansion/a_house_divided"] = ("Victoria II: A House Divided (Integrated)", "expansion/a_house_divided", true);
            }
        }

        // Also surface any entries already in disabled_dlcs (even if the game is currently uninstalled!)
        foreach (var dis in disabledRelPaths)
        {
            if (!map.ContainsKey(dis))
            {
                string raw = Path.GetFileName(Path.GetDirectoryName(dis.Replace('/', '\\')) ?? dis);
                raw = Regex.Replace(raw, @"^dlc\d+_", "", RegexOptions.IgnoreCase).Replace('_', ' ');
                map[dis] = (System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(raw), dis, false);
            }
        }

        return map.Values
            .OrderBy(x => x.Name)
            .Select(x => (object)new { name = x.Name, relativePath = x.RelPath, enabled = x.Enabled })
            .ToList();
    }

    public object ToggleParadoxOwnedDlcOrMod(string folderName, string kind, string relativePath, bool enabled)
    {
        string safeLeaf = Path.GetFileName(folderName ?? "").Trim();
        if (string.IsNullOrEmpty(safeLeaf))
            return new { ok = false, message = "Paradox folder name is required." };
        string docsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Paradox Interactive", safeLeaf);
        Directory.CreateDirectory(docsDir);

        string dlcLoadPath = Path.Combine(docsDir, "dlc_load.json");
        var disabledDlcs = new List<string>();
        var enabledMods = new List<string>();

        if (File.Exists(dlcLoadPath))
        {
            try
            {
                File.Copy(dlcLoadPath, dlcLoadPath + ".ucc.bak", overwrite: true);
                var j = JsonNode.Parse(File.ReadAllText(dlcLoadPath));
                if (j?["disabled_dlcs"] is JsonArray da)
                    disabledDlcs.AddRange(da.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0));
                if (j?["enabled_mods"] is JsonArray ma)
                    enabledMods.AddRange(ma.Select(x => x?.ToString() ?? "").Where(s => s.Length > 0));
            }
            catch { }
        }

        if (kind.Equals("mod", StringComparison.OrdinalIgnoreCase))
        {
            enabledMods.RemoveAll(x => x.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
            if (enabled) enabledMods.Add(relativePath);
        }
        else
        {
            disabledDlcs.RemoveAll(x => x.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
            if (!enabled) disabledDlcs.Add(relativePath);
        }

        var updated = new { enabled_mods = enabledMods, disabled_dlcs = disabledDlcs };
        AtomicJsonStore.WriteJson(dlcLoadPath, updated);
        _runner.Log("Paradox Studio", $"Updated {folderName} dlc_load.json ({kind} '{relativePath}' -> enabled={enabled}).");
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Paradox {(enabled ? "Enabled" : "Disabled")}: {Path.GetFileNameWithoutExtension(relativePath)}",
            summary: $"Updated {folderName} dlc_load.json ({kind} -> {(enabled ? "ON" : "OFF")}).",
            severity: "success",
            beforeValue: enabled ? "Disabled" : "Enabled",
            afterValue: enabled ? "Enabled" : "Disabled",
            refreshTargets: new[] { "games" },
            source: "Paradox Studio");

        return new
        {
            ok = true,
            state = GetParadoxGamesState(),
            message = $"{(enabled ? "Enabled" : "Disabled")} {kind} in {folderName}!"
        };
    }

    public object ToggleAllParadoxDlcsOrMods(string folderName, string kind, bool enabled)
    {
        string safeLeaf = Path.GetFileName(folderName ?? "").Trim();
        if (string.IsNullOrEmpty(safeLeaf))
            return new { ok = false, message = "Paradox folder name is required." };
        string docsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Paradox Interactive", safeLeaf);
        Directory.CreateDirectory(docsDir);

        var stNode = JsonSerializer.SerializeToNode(GetParadoxGamesState());
        var gameNode = stNode?["games"]?.AsArray().FirstOrDefault(g => string.Equals(g?["folderName"]?.GetValue<string>(), safeLeaf, StringComparison.OrdinalIgnoreCase));
        var list = (kind.Equals("mod", StringComparison.OrdinalIgnoreCase) ? gameNode?["mods"] : gameNode?["dlcs"])?.AsArray();
        if (list == null || list.Count == 0)
            return new { ok = false, message = $"No {kind} entries found for '{safeLeaf}'." };

        int changed = 0;
        foreach (var item in list)
        {
            string rel = item?["relativePath"]?.GetValue<string>() ?? "";
            if (string.IsNullOrEmpty(rel)) continue;
            ToggleParadoxOwnedDlcOrMod(safeLeaf, kind, rel, enabled);
            changed++;
        }
        return new { ok = true, changed, state = GetParadoxGamesState(), message = $"{(enabled ? "Enabled" : "Disabled")} all {changed} {kind}(s) in {safeLeaf}!" };
    }

    public object ClaimAllFreeSteamDlcs(List<string> dlcAppIds)
    {
        var ids = (dlcAppIds ?? new()).Select(x => x.Trim()).Where(x => Regex.IsMatch(x, @"^\d+$")).Distinct().Take(20).ToList();
        if (ids.Count == 0) return new { ok = false, message = "No numeric Steam free DLC AppIDs provided." };
        int triggered = 0;
        foreach (var aid in ids)
        {
            _runner.LaunchDetached($"steam://install/{aid}");
            triggered++;
        }
        _runner.Log("Free DLC Claimer", $"Batch-triggered official Steam install URI for {triggered} free DLC(s).");
        LiveEventBus.Emit(
            category: "download_started",
            title: $"Claimed {triggered} Official Free DLC(s)",
            summary: $"Triggered Steam downloads for {triggered} selected official free add-on(s).",
            severity: "success",
            details: ids.Select(id => $"steam://install/{id}").ToList(),
            refreshTargets: new[] { "games", "downloads" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-games", SubTab = "updates", Label = "Updates & DLCs" },
            source: "Official DLC Claimer");
        return new { ok = true, triggered, message = $"Triggered official Steam free DLC install for {triggered} add-on(s)!" };
    }

    public object RepairParadoxLauncher(string? specificFolderName = null)
    {
        string docsPdx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Paradox Interactive");
        var actions = new List<string>();

        if (Directory.Exists(docsPdx))
        {
            var targets = string.IsNullOrWhiteSpace(specificFolderName)
                ? Directory.GetDirectories(docsPdx)
                : new[] { Path.Combine(docsPdx, Path.GetFileName(specificFolderName)) }.Where(Directory.Exists).ToArray();

            foreach (var dir in targets)
            {
                string gName = Path.GetFileName(dir);

                // 1. Validate / repair corrupted dlc_load.json
                string dlcLoad = Path.Combine(dir, "dlc_load.json");
                if (File.Exists(dlcLoad))
                {
                    try { JsonNode.Parse(File.ReadAllText(dlcLoad)); }
                    catch
                    {
                        File.Copy(dlcLoad, dlcLoad + ".corrupt.bak", overwrite: true);
                        AtomicJsonStore.WriteText(dlcLoad, "{\"enabled_mods\":[],\"disabled_dlcs\":[]}");
                        actions.Add($"Reset corrupted dlc_load.json in {gName} (backup saved)");
                    }
                }

                // 2. Clear stuck knex_migrations_lock in launcher-v2.sqlite (backed up first!)
                string sqlitePath = Path.Combine(dir, "launcher-v2.sqlite");
                if (File.Exists(sqlitePath))
                {
                    try
                    {
                        File.Copy(sqlitePath, sqlitePath + ".ucc_repair.bak", overwrite: true);
                        using var conn = new SqliteConnection($"Data Source={sqlitePath}");
                        conn.Open();
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "UPDATE knex_migrations_lock SET is_locked = 0 WHERE is_locked != 0";
                        int unlocked = cmd.ExecuteNonQuery();
                        if (unlocked > 0) actions.Add($"Cleared stuck SQLite migration lock in {gName}");
                    }
                    catch { }
                }
            }
        }

        // 3. Clear stale CEF/update lock files in %APPDATA%\Paradox Interactive\launcher-v2
        string roamingLauncher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Paradox Interactive\launcher-v2");
        if (Directory.Exists(roamingLauncher))
        {
            foreach (var lf in Directory.EnumerateFiles(roamingLauncher, "*.lock", SearchOption.AllDirectories).ToList())
            {
                try { File.Delete(lf); actions.Add($"Removed stale lock {Path.GetFileName(lf)}"); } catch { }
            }
        }

        string msg = actions.Count > 0
            ? $"Paradox Launcher Repair completed ({actions.Count} fix(es)): {string.Join(" • ", actions)}"
            : "Verified all Paradox Launcher v2 SQLite databases & dlc_load.json files — 0 corrupted locks found!";
        _runner.Log("Paradox Repair", msg);

        return new
        {
            ok = true,
            fixesApplied = actions.Count,
            actions,
            state = GetParadoxGamesState(),
            message = msg
        };
    }

    // =========================================================================
    // 6. LIVE SALE & HISTORICAL-LOW PRICE TRACKER (CHEAPSHARK) + STEAMDB LINKS
    // =========================================================================
    public async Task<object> LookupDealsAndHistoricalLowAsync(string title, string? steamAppId = null)
    {
        string cleanTitle = (title ?? "").Trim();
        string cleanAppId = (steamAppId ?? "").Trim();

        try
        {
            string lookupUrl = (!string.IsNullOrEmpty(cleanAppId) && cleanAppId.All(char.IsDigit))
                ? $"https://www.cheapshark.com/api/1.0/games?steamAppID={cleanAppId}&limit=10"
                : $"https://www.cheapshark.com/api/1.0/games?title={Uri.EscapeDataString(cleanTitle)}&limit=12";

            var arr = JsonNode.Parse(await Http.GetStringAsync(lookupUrl)) as JsonArray;
            if ((arr == null || arr.Count == 0) && !string.IsNullOrEmpty(cleanTitle) && !string.IsNullOrEmpty(cleanAppId))
            {
                arr = JsonNode.Parse(await Http.GetStringAsync($"https://www.cheapshark.com/api/1.0/games?title={Uri.EscapeDataString(cleanTitle)}&limit=12")) as JsonArray;
            }

            var deals = new List<object>();
            object? historicalLow = null;

            if (arr != null && arr.Count > 0)
            {
                string firstGameId = arr[0]?["gameID"]?.ToString() ?? "";
                if (!string.IsNullOrEmpty(firstGameId))
                {
                    try
                    {
                        var detail = JsonNode.Parse(await Http.GetStringAsync($"https://www.cheapshark.com/api/1.0/games?id={firstGameId}"));
                        var cheapestEver = detail?["cheapestPriceEver"];
                        if (cheapestEver != null)
                        {
                            long ts = cheapestEver["date"]?.GetValue<long>() ?? 0;
                            historicalLow = new
                            {
                                priceUsd = cheapestEver["price"]?.ToString() ?? "",
                                dateIso = ts > 0 ? DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy-MM-dd") : ""
                            };
                        }
                    }
                    catch { }
                }

                foreach (var item in arr.OfType<JsonObject>())
                {
                    string dealId = item["cheapestDealID"]?.ToString() ?? "";
                    deals.Add(new
                    {
                        gameId = item["gameID"]?.ToString() ?? "",
                        title = item["external"]?.ToString() ?? "",
                        cheapestUsd = item["cheapest"]?.ToString() ?? "",
                        steamAppId = item["steamAppID"]?.ToString() ?? "",
                        thumb = item["thumb"]?.ToString() ?? "",
                        dealUrl = !string.IsNullOrEmpty(dealId) ? $"https://www.cheapshark.com/redirect?dealID={Uri.EscapeDataString(dealId)}" : ""
                    });
                }
            }

            return new
            {
                ok = true,
                title = cleanTitle,
                steamAppId = cleanAppId,
                historicalLow,
                dealsCount = deals.Count,
                deals
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Deal lookup error: {ex.Message}", deals = Array.Empty<object>() };
        }
    }

    // =========================================================================
    // 7. LEGITIMATE INSTALLED LOCAL / DRM-FREE / PARADOX / MOD ADDON FILE TOGGLE
    //    (ZERO DRM CIRCUMVENTION — STRICTLY REFUSES STORE API / EXECUTABLE / DRM BINARIES)
    // =========================================================================
    private static readonly HashSet<string> AllowedLocalDlcToggleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dlc", ".esp", ".esm", ".esl", ".pak", ".ba2", ".bsa", ".vpk", ".pck", ".wad", ".mod", ".archive"
    };

    private static readonly string[] ForbiddenDrmOrSystemNameTokens =
    {
        "steam_api", "steamclient", "steam_appid", "eossdk", "galaxy64", "galaxy.",
        "uplay_r", "upc_r", "emp.", "cream", "smokeapi", "koaloader", "goldberg",
        "easyanticheat", "battleye", "beservice", "vgk", "denuvo"
    };

    private static readonly string[] ProtectedCoreBasePackPrefixes =
    {
        "pakchunk0-", "pakchunk0_", "pakchunk0.", "engine.", "global.",
        "skyrim.esm", "fallout4.esm", "starfield.esm", "oblivion.esm", "morrowind.esm"
    };

    private (string GameName, string GameDir) ResolveInstalledGameDirectory(string gameId, string? gameDirOverride)
    {
        if (!string.IsNullOrWhiteSpace(gameDirOverride) && Directory.Exists(gameDirOverride))
            return (Path.GetFileName(gameDirOverride.TrimEnd('\\', '/')), Path.GetFullPath(gameDirOverride));

        string cleanId = (gameId ?? "").Trim();
        if (!string.IsNullOrEmpty(cleanId) && Directory.Exists(cleanId))
            return (Path.GetFileName(cleanId.TrimEnd('\\', '/')), Path.GetFullPath(cleanId));

        string wantNorm = NormalizeKey(cleanId);
        var lib = _tasteSpace?.GetEnrichedGames(false) ?? new List<JsonObject>();
        foreach (var g in lib)
        {
            string gid = g["id"]?.ToString() ?? "";
            string gName = g["name"]?.ToString() ?? "";
            string gDir = g["dir"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(gDir) || !Directory.Exists(gDir)) continue;
            if (gid.Equals(cleanId, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(wantNorm) && NormalizeKey(gName) == wantNorm))
            {
                return (gName, Path.GetFullPath(gDir));
            }
        }

        foreach (var root in PcProfileManager.Current.AllGameVaults())
        {
            if (string.IsNullOrWhiteSpace(root) || root.Trim().Length <= 3 || UniversalPlatformResolver.ShouldSkipSleepingStorage(root))
                continue;
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly))
                {
                    string leaf = Path.GetFileName(sub);
                    if (leaf.Equals(cleanId, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(wantNorm) && NormalizeKey(leaf) == wantNorm))
                        return (leaf, Path.GetFullPath(sub));
                }
            }
            catch { }
        }

        return (cleanId, "");
    }

    public object ToggleInstalledLocalDlcFile(string gameId, string dlcIdOrPath, bool enabled)
        => ToggleInstalledLocalDlcFile(gameId, dlcIdOrPath, enabled, null);

    public object ToggleInstalledLocalDlcFile(string gameId, string dlcIdOrPath, bool enabled, string? gameDirOverride)
    {
        const string DisabledSuffix = ".ucc_disabled";
        string rawTarget = (dlcIdOrPath ?? "").Trim();
        if (string.IsNullOrWhiteSpace(rawTarget))
            return new { ok = false, message = "dlcIdOrPath is required." };

        // Immediate DRM & binary safety gate before touching disk
        string probeLeaf = Path.GetFileName(rawTarget.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
            ? rawTarget[..^DisabledSuffix.Length]
            : rawTarget);
        string probeExt = Path.GetExtension(probeLeaf);

        if (probeExt.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            || probeExt.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || probeExt.Equals(".sys", StringComparison.OrdinalIgnoreCase)
            || probeExt.Equals(".asi", StringComparison.OrdinalIgnoreCase)
            || probeExt.Equals(".acf", StringComparison.OrdinalIgnoreCase)
            || probeExt.Equals(".item", StringComparison.OrdinalIgnoreCase)
            || probeExt.Equals(".mancpn", StringComparison.OrdinalIgnoreCase)
            || ForbiddenDrmOrSystemNameTokens.Any(tok => probeLeaf.Contains(tok, StringComparison.OrdinalIgnoreCase)))
        {
            return new
            {
                ok = false,
                blockedBySafetyPolicy = true,
                message = $"Refused: '{probeLeaf}' is a store/DRM binary or executable. Local DLC toggle only operates on legitimate owned/DRM-free addon files (.dlc, .esp, .esm, .esl, .pak, .ba2, .bsa)."
            };
        }

        var (gameName, gameDir) = ResolveInstalledGameDirectory(gameId, gameDirOverride);
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = $"Installed game folder not found for '{gameId}'." };

        var (acProtected, acReason) = Wave4SemanticMediaAndHardwareService.DetectAntiCheatProtection(gameName, gameDir);
        if (acProtected)
            return new { ok = false, antiCheatBlocked = true, message = acReason };

        string normRoot = Path.GetFullPath(gameDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

        // Locate target addon file inside gameDir (either active or .ucc_disabled)
        string? matchedFile = null;
        string candidateRelOrFull = rawTarget.Replace('/', Path.DirectorySeparatorChar);
        string directPath = Path.IsPathRooted(candidateRelOrFull)
            ? Path.GetFullPath(candidateRelOrFull)
            : Path.GetFullPath(Path.Combine(gameDir, candidateRelOrFull));

        string baseCandidate = directPath.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
            ? directPath[..^DisabledSuffix.Length]
            : directPath;

        if (baseCandidate.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(baseCandidate)) matchedFile = baseCandidate;
            else if (File.Exists(baseCandidate + DisabledSuffix)) matchedFile = baseCandidate + DisabledSuffix;
        }

        if (matchedFile == null)
        {
            // Search inside gameDir by filename or DLC stem
            string searchStem = Path.GetFileNameWithoutExtension(probeLeaf);
            try
            {
                foreach (var fp in Directory.EnumerateFiles(gameDir, "*", SearchOption.AllDirectories))
                {
                    string activeName = fp.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
                        ? fp[..^DisabledSuffix.Length]
                        : fp;
                    string ext = Path.GetExtension(activeName);
                    if (!AllowedLocalDlcToggleExtensions.Contains(ext)) continue;

                    string leaf = Path.GetFileName(activeName);
                    string stem = Path.GetFileNameWithoutExtension(activeName);
                    if (leaf.Equals(probeLeaf, StringComparison.OrdinalIgnoreCase)
                        || stem.Equals(rawTarget, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(searchStem) && stem.Equals(searchStem, StringComparison.OrdinalIgnoreCase)))
                    {
                        matchedFile = fp;
                        break;
                    }
                }
            }
            catch { }
        }

        if (matchedFile == null)
            return new { ok = false, message = $"Could not find installed local DLC/addon file matching '{dlcIdOrPath}' inside '{gameName}'." };

        string fullMatched = Path.GetFullPath(matchedFile);
        if (!fullMatched.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
            return new { ok = false, blockedBySafetyPolicy = true, message = "Refused path outside the installed game directory." };

        string activePath = fullMatched.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
            ? fullMatched[..^DisabledSuffix.Length]
            : fullMatched;
        string disabledPath = activePath + DisabledSuffix;
        string activeLeaf = Path.GetFileName(activePath);
        string activeExt = Path.GetExtension(activePath);

        if (!AllowedLocalDlcToggleExtensions.Contains(activeExt)
            || ForbiddenDrmOrSystemNameTokens.Any(tok => activeLeaf.Contains(tok, StringComparison.OrdinalIgnoreCase)))
        {
            return new
            {
                ok = false,
                blockedBySafetyPolicy = true,
                message = $"Refused: '{activeLeaf}' ({activeExt}) is not an allowed local optional DLC/addon format."
            };
        }

        if (ProtectedCoreBasePackPrefixes.Any(pref => activeLeaf.StartsWith(pref, StringComparison.OrdinalIgnoreCase)))
        {
            return new
            {
                ok = false,
                blockedBySafetyPolicy = true,
                message = $"Refused: '{activeLeaf}' is a core base-game archive required to boot '{gameName}'."
            };
        }

        // Case A: Paradox Clausewitz .dlc descriptor -> prefer official Documents\Paradox Interactive\<Game>\dlc_load.json when applicable!
        if (activeExt.Equals(".dlc", StringComparison.OrdinalIgnoreCase) && !PcProfileManager.PortableIsolatedMode)
        {
            string docsPdx = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Paradox Interactive");
            if (Directory.Exists(docsPdx))
            {
                string wantPdxKey = NormalizeParadoxMatchKey(gameName);
                string? matchingDocsSub = Directory.EnumerateDirectories(docsPdx)
                    .FirstOrDefault(d => ParadoxKeysMatch(NormalizeParadoxMatchKey(Path.GetFileName(d)), wantPdxKey));
                if (!string.IsNullOrEmpty(matchingDocsSub))
                {
                    string pdxFolder = Path.GetFileName(matchingDocsSub);
                    // Compute Clausewitz relative path (e.g. "dlc/dlc001/dlc001.dlc")
                    string relFromGameSub = Directory.Exists(Path.Combine(gameDir, @"game\dlc")) && activePath.StartsWith(Path.Combine(gameDir, "game") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                        ? Path.GetRelativePath(Path.Combine(gameDir, "game"), activePath).Replace('\\', '/')
                        : Path.GetRelativePath(gameDir, activePath).Replace('\\', '/');
                    // Ensure file itself isn't left renamed if previously toggled via suffix
                    if (enabled && File.Exists(disabledPath) && !File.Exists(activePath))
                        File.Move(disabledPath, activePath);

                    return ToggleParadoxOwnedDlcOrMod(pdxFolder, "dlc", relFromGameSub, enabled);
                }
            }
        }

        // Case B: Local optional addon / plugin / pack file suffix toggle (.ucc_disabled) + UE IoStore (.utoc/.ucas) sibling sync
        var toggledFiles = new List<string>();
        void ToggleSinglePath(string actP, string disP)
        {
            if (enabled)
            {
                if (File.Exists(disP) && !File.Exists(actP))
                {
                    File.Move(disP, actP);
                    toggledFiles.Add(Path.GetRelativePath(gameDir, actP));
                }
            }
            else
            {
                if (File.Exists(actP) && !File.Exists(disP))
                {
                    File.Move(actP, disP);
                    toggledFiles.Add(Path.GetRelativePath(gameDir, disP));
                }
            }
        }

        ToggleSinglePath(activePath, disabledPath);

        if (activeExt.Equals(".pak", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var sibExt in new[] { ".utoc", ".ucas" })
            {
                string sibActive = Path.ChangeExtension(activePath, sibExt);
                string sibDisabled = sibActive + DisabledSuffix;
                if (File.Exists(sibActive) || File.Exists(sibDisabled))
                    ToggleSinglePath(sibActive, sibDisabled);
            }
        }

        bool isNowEnabled = File.Exists(activePath) && !File.Exists(disabledPath);
        string relActive = Path.GetRelativePath(gameDir, activePath);
        _runner.Log("Local DLC Toggle", $"{(enabled ? "Enabled" : "Disabled")} local addon '{relActive}' in '{gameName}' ({toggledFiles.Count} file(s)).");

        if (toggledFiles.Count > 0)
        {
            LiveEventBus.Emit(
                category: "action_applied",
                title: $"Local Add-On {(enabled ? "Enabled" : "Disabled")}: {activeLeaf}",
                summary: $"{(enabled ? "Restored" : "Disabled (.ucc_disabled)")} {relActive} in {gameName}",
                severity: "success",
                beforeValue: enabled ? "Disabled (.ucc_disabled)" : "Enabled",
                afterValue: enabled ? "Enabled" : "Disabled (.ucc_disabled)",
                details: toggledFiles,
                refreshTargets: new[] { "games" },
                source: "Local DLC Manager");
        }

        return new
        {
            ok = true,
            gameId,
            gameName,
            dlcFile = relActive,
            enabled = isNowEnabled,
            changedCount = toggledFiles.Count,
            toggledFiles,
            message = toggledFiles.Count > 0
                ? $"{(enabled ? "Enabled" : "Disabled")} local addon '{activeLeaf}' for {gameName}!"
                : $"'{activeLeaf}' is already {(isNowEnabled ? "enabled" : "disabled")}."
        };
    }

    private static string NormalizeKey(string s)
    {
        string stripped = Regex.Replace(s ?? "", @"['’`™®]", "");
        return Regex.Replace(stripped.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
    }
}
