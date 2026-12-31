using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace UltimateControlCenter.Services;

public sealed record AchievementSummary(
    int Unlocked,
    int Total,
    int Pct,
    string Text,
    string Source,
    string ResolvedAppId
);

public sealed record AchievementItem(
    string ApiName,
    string Title,
    string Description,
    bool Unlocked,
    long UnlockTimeUnix,
    string UnlockDate,
    string IconUrl,
    bool Hidden,
    string Source
);

public sealed record PublicSchemaItem(
    string ApiName,
    string Name,
    string Description,
    bool Hidden,
    string IconAchieved,
    string IconUnachieved
);

public sealed class CoupleJournalBoss
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public bool Done { get; set; }
}

public sealed class CoupleJournalEntry
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string WhereWeLeftOff { get; set; } = "";
    public int HisRating { get; set; } = 0;
    public int HerRating { get; set; } = 0;
    public int SharedRating { get; set; } = 0;
    public List<CoupleJournalBoss> Bosses { get; set; } = new();
    public string UpdatedAt { get; set; } = "";
}

public sealed class AchievementsAndJournalService
{
    private readonly ProcessRunner _runner;
    private static readonly HttpClient Http = CreateHttp();

    public static string SteamStatsDir => Path.Combine(
        UniversalPlatformResolver.ResolveSteamRoot(PcProfileManager.Current.SteamRoot),
        @"appcache\stats");
    private static readonly string MigratedSuccessStoryDir = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\success-story-vault");
    private static readonly string PlayniteSuccessStoryDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Playnite\ExtensionsData\cebe6d32-8c46-4459-b993-5a5189d60788\SuccessStory");

    public static string ResolveSuccessStoryFile(string playniteId)
    {
        if (string.IsNullOrWhiteSpace(playniteId)) return "";
        string migrated = Path.Combine(MigratedSuccessStoryDir, $"{playniteId}.json");
        if (File.Exists(migrated)) return migrated;
        string legacy = Path.Combine(PlayniteSuccessStoryDir, $"{playniteId}.json");
        return File.Exists(legacy) ? legacy : "";
    }

    private static readonly string LocalLastPlayedPath = Path.Combine(ProcessRunner.GameToolsDir, "ucc-last-played.json");
    private static readonly string CoupleJournalPath = Path.Combine(ProcessRunner.GameToolsDir, "couple-journal.json");
    private static readonly string PublicSchemaCacheDir = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\ach-schemas");
    private static readonly string EmuAppIdCachePath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\emu-appid-cache.json");
    private static readonly string TitleAppIdCachePath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\title-appid-cache.json");
    private static readonly string GogToSteamMapPath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\gog-appid-map.json");
    private static readonly string SteamCommunityAchCachePath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\steam-community-ach-cache.json");

    public sealed class CommunityAchCacheEntry
    {
        public int Unlocked { get; set; }
        public int Total { get; set; }
        public Dictionary<string, long> UnlockedApiTimes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string SourceAccount { get; set; } = "";
        public string UpdatedUtc { get; set; } = "";
    }

    public static string CelesteSaveRoot => PcProfileManager.Current.ResolveGameSubPath(@"Celeste\Saves");
    public static string Sor4SaveRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Streets of Rage 4 Save and Config");
    public static readonly string FltRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FLT");
    public static readonly string SmartSteamEmuRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SmartSteamEmu");
    public static readonly string NemirtingasGalaxyEmuRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NemirtingasGalaxyEmu");
    public static readonly string NemirtingasEpicEmuRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NemirtingasEpicEmu");
    public static readonly string SkidrowDocsRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SKIDROW");
    public static readonly string GogGalaxyDbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"GOG.com\Galaxy\storage\galaxy-2.0.db");

    private static readonly ConcurrentDictionary<string, string> KnownGameDirToAppId = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock LocalFolderScanLock = new();
    private static DateTime _localGameFolderScanUtc = DateTime.MinValue;
    private static List<(string FilePath, string Kind, string AppId)> _cachedLocalAchFiles = new();

    private static readonly Lock GogMapLock = new();
    private static Dictionary<string, string> _gogToSteamMap = LoadGogToSteamMapStatic();

    private readonly Lock _cacheLock = new();
    private DateTime _indexBuiltUtc = DateTime.MinValue;
    private Dictionary<string, AchievementSummary> _summaryByAppId = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _appIdByNormalizedName = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _emuAppIdByDir = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _titleAppIdCache = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, CommunityAchCacheEntry> _communityAchCache = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, long> _localLastPlayed = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, CoupleJournalEntry> _journals = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<AchievementItem>> _detailCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<PublicSchemaItem>> _publicSchemaMem = new(StringComparer.OrdinalIgnoreCase);

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Mozilla", "5.0"));
        return c;
    }

    public AchievementsAndJournalService(ProcessRunner runner)
    {
        _runner = runner;
        Directory.CreateDirectory(PublicSchemaCacheDir);
        LoadLocalLastPlayed();
        LoadJournals();
        LoadEmuAppIdCache();
        LoadTitleAppIdCache();
        LoadCommunityAchCache();
    }

    private void LoadCommunityAchCache()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(SteamCommunityAchCachePath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, CommunityAchCacheEntry>>(raw);
                if (d != null)
                {
                    var clean = new Dictionary<string, CommunityAchCacheEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in d)
                    {
                        kv.Value.UnlockedApiTimes = new Dictionary<string, long>(
                            kv.Value.UnlockedApiTimes ?? new Dictionary<string, long>(),
                            StringComparer.OrdinalIgnoreCase);
                        clean[kv.Key] = kv.Value;
                    }
                    _communityAchCache = clean;
                }
            }
        }
        catch { }
    }

    private void SaveCommunityAchCacheLocked()
    {
        try
        {
            AtomicJsonStore.WriteJson(SteamCommunityAchCachePath, _communityAchCache, UccJson.Indented);
        }
        catch { }
    }

    public static List<string> ReadLocalSteamAccountIds64()
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string steamRoot = UniversalPlatformResolver.ResolveSteamRoot(PcProfileManager.Current.SteamRoot);
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot)) return ids;

        string loginVdf = Path.Combine(steamRoot, @"config\loginusers.vdf");
        if (File.Exists(loginVdf))
        {
            try
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(loginVdf), @"""(7656119\d{10})"""))
                {
                    if (seen.Add(m.Groups[1].Value))
                        ids.Add(m.Groups[1].Value);
                }
            }
            catch { }
        }

        string udDir = Path.Combine(steamRoot, "userdata");
        if (Directory.Exists(udDir))
        {
            try
            {
                foreach (var d in Directory.EnumerateDirectories(udDir))
                {
                    string leaf = Path.GetFileName(d);
                    if (long.TryParse(leaf, out long steam3) && steam3 > 0)
                    {
                        string sid64 = (76561197960265728L + steam3).ToString();
                        if (seen.Add(sid64)) ids.Add(sid64);
                    }
                }
            }
            catch { }
        }
        return ids;
    }

    private static Dictionary<string, (int Unlocked, int Total, Dictionary<string, long> HighlightApiTimes)> ScanSteamLibraryCacheAchievements()
    {
        var map = new Dictionary<string, (int Unlocked, int Total, Dictionary<string, long> HighlightApiTimes)>(StringComparer.OrdinalIgnoreCase);
        string steamRoot = UniversalPlatformResolver.ResolveSteamRoot(PcProfileManager.Current.SteamRoot);
        if (string.IsNullOrWhiteSpace(steamRoot)) return map;
        string udDir = Path.Combine(steamRoot, "userdata");
        if (!Directory.Exists(udDir)) return map;

        try
        {
            foreach (var userDir in Directory.EnumerateDirectories(udDir))
            {
                if (Path.GetFileName(userDir) == "0") continue;
                string lcDir = Path.Combine(userDir, @"config\librarycache");
                if (!Directory.Exists(lcDir)) continue;

                foreach (var jf in Directory.EnumerateFiles(lcDir, "*.json"))
                {
                    string aid = Path.GetFileNameWithoutExtension(jf);
                    if (!aid.All(char.IsDigit)) continue;
                    try
                    {
                        string raw = File.ReadAllText(jf);
                        if (!raw.Contains("\"achievements\"", StringComparison.Ordinal)) continue;
                        var arr = JsonNode.Parse(raw)?.AsArray();
                        if (arr == null) continue;
                        foreach (var pair in arr)
                        {
                            if (pair is not JsonArray pa || pa.Count < 2) continue;
                            if (!string.Equals(pa[0]?.GetValue<string>(), "achievements", StringComparison.OrdinalIgnoreCase)) continue;
                            var data = pa[1]?["data"]?.AsObject();
                            if (data == null) continue;

                            int nAch = data["nAchieved"]?.GetValue<int>() ?? 0;
                            int nTot = data["nTotal"]?.GetValue<int>() ?? 0;
                            var hl = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                            if (data["vecHighlight"] is JsonArray vh)
                            {
                                foreach (var item in vh.OfType<JsonObject>())
                                {
                                    if (item["bAchieved"]?.GetValue<bool>() == true)
                                    {
                                        string api = item["strID"]?.GetValue<string>() ?? "";
                                        long ts = item["rtUnlocked"]?.GetValue<long>() ?? 0;
                                        if (!string.IsNullOrWhiteSpace(api)) hl[api] = ts;
                                    }
                                }
                            }
                            if (nTot <= 0 && hl.Count == 0) continue;
                            if (!map.TryGetValue(aid, out var prev))
                            {
                                map[aid] = (Math.Max(nAch, hl.Count), Math.Max(nTot, hl.Count), hl);
                            }
                            else
                            {
                                foreach (var kv in hl)
                                {
                                    if (!prev.HighlightApiTimes.TryGetValue(kv.Key, out long oldTs) || kv.Value > oldTs)
                                        prev.HighlightApiTimes[kv.Key] = kv.Value;
                                }
                                map[aid] = (
                                    Math.Max(prev.Unlocked, Math.Max(nAch, prev.HighlightApiTimes.Count)),
                                    Math.Max(prev.Total, nTot),
                                    prev.HighlightApiTimes);
                            }
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return map;
    }

    public static bool ParseSteamCommunityAchievementPayload(
        string? rawBody,
        out int unlocked,
        out int total,
        out Dictionary<string, long> unlockedApiTimes)
    {
        unlocked = 0;
        total = 0;
        unlockedApiTimes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rawBody)) return false;

        // Format A: Classic Steam Community XML (<achievement closed="1"> ... <apiname>...</apiname> <unlockTimestamp>...</unlockTimestamp>)
        if (rawBody.Contains("<achievement", StringComparison.OrdinalIgnoreCase))
        {
            var matches = Regex.Matches(
                rawBody,
                @"<achievement\s+closed=""([01])""[^>]*>([\s\S]*?)</achievement>",
                RegexOptions.IgnoreCase);
            if (matches.Count > 0)
            {
                int uCnt = 0;
                foreach (Match m in matches)
                {
                    bool isClosed = m.Groups[1].Value == "1";
                    string inner = m.Groups[2].Value;
                    string api = Regex.Match(inner, @"<apiname>\s*(?:<!\[CDATA\[)?([^<\]]+?)(?:\]\]>)?\s*</apiname>", RegexOptions.IgnoreCase).Groups[1].Value.Trim();
                    long ts = 0;
                    var tsM = Regex.Match(inner, @"<unlockTimestamp>\s*(\d+)\s*</unlockTimestamp>", RegexOptions.IgnoreCase);
                    if (tsM.Success) long.TryParse(tsM.Groups[1].Value, out ts);
                    if (isClosed)
                    {
                        uCnt++;
                        if (!string.IsNullOrEmpty(api))
                            unlockedApiTimes[api] = ts;
                    }
                }
                total = matches.Count;
                unlocked = Math.Max(uCnt, unlockedApiTimes.Count);
                return total > 0;
            }
        }

        // Format B: Modern Steam Community SSR HTML (React-Query two-part payload:
        //   1) schema objects: {"internal_key":257,"api_name":"ACH_1","name":"..."}
        //   2) player unlock objects: {"internal_key":257,"unlocked":true,"unlock_time":1491057545})
        string unescaped = WebUtility.HtmlDecode(rawBody).Replace("\\\"", "\"").Replace("\\\\", "\\");
        if (unescaped.Contains("\"api_name\"", StringComparison.Ordinal))
        {
            var seenApis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var apiByInternalKey = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (Match objM in Regex.Matches(unescaped, @"\{[^{}]*""api_name""\s*:\s*""([^""]+)""[^{}]*\}"))
            {
                string api = objM.Groups[1].Value.Trim();
                if (string.IsNullOrEmpty(api)) continue;
                seenApis.Add(api);
                string block = objM.Value;
                var ikM = Regex.Match(block, @"""internal_key""\s*:\s*(\d+)");
                if (ikM.Success) apiByInternalKey[ikM.Groups[1].Value] = api;

                long ts = 0;
                var tsM = Regex.Match(block, @"""unlock_time""\s*:\s*(\d+)");
                if (tsM.Success) long.TryParse(tsM.Groups[1].Value, out ts);
                bool flagTrue = Regex.IsMatch(block, @"""(?:achieved|bAchieved|unlocked)""\s*:\s*true", RegexOptions.IgnoreCase);
                if (ts > 0 || flagTrue)
                    unlockedApiTimes[api] = ts;
            }

            foreach (Match stateM in Regex.Matches(unescaped, @"\{[^{}]*""internal_key""\s*:\s*(\d+)[^{}]*\}"))
            {
                string block = stateM.Value;
                if (block.Contains("\"api_name\"", StringComparison.Ordinal)) continue;
                string ik = stateM.Groups[1].Value;
                long ts = 0;
                var tsM = Regex.Match(block, @"""unlock_time""\s*:\s*(\d+)");
                if (tsM.Success) long.TryParse(tsM.Groups[1].Value, out ts);
                bool flagTrue = Regex.IsMatch(block, @"""(?:achieved|bAchieved|unlocked)""\s*:\s*true", RegexOptions.IgnoreCase);
                if (ts > 0 || flagTrue)
                {
                    string api = apiByInternalKey.TryGetValue(ik, out var mapped) ? mapped : $"KEY_{ik}";
                    if (!unlockedApiTimes.TryGetValue(api, out long prevTs) || ts > prevTs)
                        unlockedApiTimes[api] = ts;
                }
            }

            if (seenApis.Count > 0)
            {
                total = seenApis.Count;
                unlocked = Math.Min(total, unlockedApiTimes.Count);
                return true;
            }
        }

        return false;
    }

    private async Task<(int Unlocked, int Total, Dictionary<string, long> UnlockedApiTimes)> FetchSteamCommunityAppAchievementsAsync(
        string steamId64,
        string appId,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://steamcommunity.com/profiles/{steamId64}/stats/{appId}/?xml=1");
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return (0, 0, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (ParseSteamCommunityAchievementPayload(body, out int unl, out int tot, out var apiTimes) && tot > 0)
                return (unl, tot, apiTimes);

            // Valve Source / legacy vanity redirect (e.g. /profiles/<id>/stats/550/?xml=1 -> /id/<vanity>/stats/L4D2 without ?xml=1)
            string finalUri = resp.RequestMessage?.RequestUri?.ToString() ?? "";
            if (!string.IsNullOrEmpty(finalUri)
                && finalUri.Contains("/stats/", StringComparison.OrdinalIgnoreCase)
                && !finalUri.Contains("xml=1", StringComparison.OrdinalIgnoreCase))
            {
                string xmlRetryUrl = finalUri.TrimEnd('/') + "/?xml=1";
                string xmlBody = await Http.GetStringAsync(xmlRetryUrl, ct);
                if (ParseSteamCommunityAchievementPayload(xmlBody, out int unl2, out int tot2, out var apiTimes2) && tot2 > 0)
                    return (unl2, tot2, apiTimes2);
            }
        }
        catch { }
        return (0, 0, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));
    }

    public async Task<int> SyncSteamCommunityAchievementsAsync(
        IEnumerable<(string AppId, double PlaytimeHours)> candidateApps,
        int maxApps = 40,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        if (PcProfileManager.PortableIsolatedMode) return 0;
        var accounts = ReadLocalSteamAccountIds64().Take(4).ToList();
        if (accounts.Count == 0) return 0;

        EnsureSummaryIndex(false);
        List<string> targets;
        lock (_cacheLock)
        {
            targets = candidateApps
                .Where(x => !string.IsNullOrWhiteSpace(x.AppId) && x.AppId.Trim().All(char.IsDigit))
                .OrderByDescending(x => x.PlaytimeHours)
                .Select(x => x.AppId.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(aid =>
                {
                    if (forceRefresh) return true;
                    if (!_communityAchCache.TryGetValue(aid, out var ex)) return true;
                    return ex.Total <= 0 || ex.Unlocked <= 0;
                })
                .Take(Math.Clamp(maxApps, 1, 120))
                .ToList();
        }
        if (targets.Count == 0) return 0;

        int improved = 0;
        var fetched = new ConcurrentDictionary<string, CommunityAchCacheEntry>(StringComparer.OrdinalIgnoreCase);
        using (var sem = new SemaphoreSlim(4))
        {
            await Task.WhenAll(targets.Select(async aid =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    int bestUnlocked = 0;
                    int bestTotal = 0;
                    string bestAcc = "";
                    var unionApis = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

                    foreach (var sid64 in accounts)
                    {
                        var (u, t, apis) = await FetchSteamCommunityAppAchievementsAsync(sid64, aid, ct);
                        if (t > bestTotal) bestTotal = t;
                        if (u > bestUnlocked) { bestUnlocked = u; bestAcc = sid64; }
                        foreach (var kv in apis)
                        {
                            if (!unionApis.TryGetValue(kv.Key, out long prevTs) || kv.Value > prevTs)
                                unionApis[kv.Key] = kv.Value;
                        }
                    }

                    int finalUnlocked = Math.Max(bestUnlocked, unionApis.Count);
                    if (bestTotal > 0)
                    {
                        fetched[aid] = new CommunityAchCacheEntry
                        {
                            Unlocked = Math.Min(bestTotal, finalUnlocked),
                            Total = bestTotal,
                            UnlockedApiTimes = unionApis,
                            SourceAccount = bestAcc,
                            UpdatedUtc = DateTime.UtcNow.ToString("o")
                        };
                    }
                }
                catch { }
                finally { sem.Release(); }
            }));
        }

        if (!fetched.IsEmpty)
        {
            lock (_cacheLock)
            {
                foreach (var kv in fetched)
                {
                    int prevLocal = _summaryByAppId.TryGetValue(kv.Key, out var curSum) ? curSum.Unlocked : 0;
                    if (kv.Value.Unlocked > prevLocal || (curSum == null && kv.Value.Total > 0))
                        improved++;
                    _communityAchCache[kv.Key] = kv.Value;
                }
                SaveCommunityAchCacheLocked();
            }
            InvalidateCaches();
        }
        return improved;
    }

    private void LoadTitleAppIdCache()
    {
        try
        {
            if (File.Exists(TitleAppIdCachePath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(TitleAppIdCachePath));
                if (d != null) _titleAppIdCache = new Dictionary<string, string>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void SaveTitleAppIdCacheLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TitleAppIdCachePath)!);
            File.WriteAllText(TitleAppIdCachePath, JsonSerializer.Serialize(_titleAppIdCache), new UTF8Encoding(false));
        }
        catch { }
    }

    public async Task<string> ResolveOrLookupSteamAppIdByTitleAsync(string? gameName)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return "";
        string cleanName = Regex.Replace(gameName, @"\s*\([^)]*\)\s*$", "").Trim();
        string norm = NormalizeName(cleanName);
        if (norm.Length < 2) return "";

        lock (_cacheLock)
        {
            if (_titleAppIdCache.TryGetValue(norm, out var cached)) return cached;
            if (_appIdByNormalizedName.TryGetValue(norm, out var known)) return known;
        }

        string found = "";
        try
        {
            string url = $"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(cleanName)}&l=english&cc=US";
            string raw = await Http.GetStringAsync(url);
            var items = JsonNode.Parse(raw)?["items"]?.AsArray();
            if (items != null)
            {
                foreach (var it in items)
                {
                    string itName = it?["name"]?.GetValue<string>() ?? "";
                    int itId = it?["id"]?.GetValue<int>() ?? 0;
                    if (itId <= 0) continue;
                    if (NormalizeName(itName) == norm)
                    {
                        found = itId.ToString();
                        break;
                    }
                }
            }
        }
        catch { return ""; }

        lock (_cacheLock)
        {
            _titleAppIdCache[norm] = found;
            SaveTitleAppIdCacheLocked();
        }
        return found;
    }

    public async Task<object> SyncNonSteamSchemasAsync(IEnumerable<(string Name, string Dir, string AppId)> games, int maxLookups = 45)
    {
        int resolved = 0, cached = 0;
        var seenApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Always include emulator AppIDs (RUNE/CODEX/Goldberg/GSE/FLT/SSE/NemirtingasGalaxyEmu) + core DRM-free saves
        foreach (var seed in new[] { "1627720", "504230", "985890", "813230", "519860", "447150", "1895880", "1533420", "1343240", "230270", "236450", "360740", "493490" })
            seenApps.Add(seed);

        int lookups = 0;
        foreach (var (name, dir, existingAid) in games)
        {
            string aid = ResolveAppId(existingAid, name, dir);
            if (string.IsNullOrEmpty(aid) && lookups < maxLookups)
            {
                lookups++;
                aid = await ResolveOrLookupSteamAppIdByTitleAsync(name);
                if (!string.IsNullOrEmpty(aid)) resolved++;
                await Task.Delay(120);
            }
            if (!string.IsNullOrEmpty(aid)) seenApps.Add(aid);
        }

        foreach (var aid in seenApps)
        {
            if (File.Exists(Path.Combine(SteamStatsDir, $"UserGameStatsSchema_{aid}.bin"))) continue;
            if (File.Exists(Path.Combine(PublicSchemaCacheDir, $"{aid}.json"))) continue;
            var list = await EnsurePublicSchemaAsync(aid, false);
            if (list.Count > 0) cached++;
            await Task.Delay(100);
        }

        InvalidateCaches();
        _runner.Log("Achievements Sync", $"Synced non-Steam schemas: {resolved} title(s) linked to Steam AppIDs, {cached} new achievement schema(s) cached.");
        return new { ok = true, titlesLinked = resolved, schemasCached = cached, message = $"Linked {resolved} DRM-free title(s) and cached {cached} new achievement schema(s)!" };
    }

    // =========================================================================
    // 1. LOCAL LAUNCH TIMESTAMP TRACKER (LIVE "RECENTLY PLAYED" FOR ALL GAMES)
    // =========================================================================
    private void LoadLocalLastPlayed()
    {
        try
        {
            if (File.Exists(LocalLastPlayedPath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(LocalLastPlayedPath));
                if (d != null) _localLastPlayed = new Dictionary<string, long>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void LoadEmuAppIdCache()
    {
        try
        {
            if (File.Exists(EmuAppIdCachePath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(EmuAppIdCachePath));
                if (d != null) _emuAppIdByDir = new Dictionary<string, string>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void SaveEmuAppIdCache()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(EmuAppIdCachePath)!);
            File.WriteAllText(EmuAppIdCachePath, JsonSerializer.Serialize(_emuAppIdByDir), new UTF8Encoding(false));
        }
        catch { }
    }

    public event Action<string, string, string>? GameLaunchedForAchievementWatch;

    public void RecordGameLaunched(string? gameId, string? gameName, string? gameDir = null, string? steamAppId = null)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_cacheLock)
        {
            if (!string.IsNullOrWhiteSpace(gameId)) _localLastPlayed[gameId.Trim()] = now;
            else if (!string.IsNullOrWhiteSpace(gameName)) _localLastPlayed["name:" + NormalizeName(gameName)] = now;
            try
            {
                Directory.CreateDirectory(ProcessRunner.GameToolsDir);
                File.WriteAllText(LocalLastPlayedPath, JsonSerializer.Serialize(_localLastPlayed), new UTF8Encoding(false));
            }
            catch { }
        }
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            string resolvedAid = ResolveAppId(steamAppId, gameName, gameDir);
            RegisterKnownGameDir(gameDir, resolvedAid);
            var (gogId, _) = ReadGogInfoFromDir(gameDir);
            if (!string.IsNullOrEmpty(gogId) && !string.IsNullOrEmpty(resolvedAid))
                RegisterGogToSteamMapping(gogId, resolvedAid);
            try { GameLaunchedForAchievementWatch?.Invoke(gameName ?? "", gameDir, resolvedAid); } catch { }
        }
        else if (!string.IsNullOrWhiteSpace(gameName) || !string.IsNullOrWhiteSpace(steamAppId))
        {
            string resolvedAid = ResolveAppId(steamAppId, gameName, null);
            try { GameLaunchedForAchievementWatch?.Invoke(gameName ?? "", "", resolvedAid); } catch { }
        }
    }

    public long GetLocalLastPlayedUnix(string? gameId, string? gameName)
    {
        lock (_cacheLock)
        {
            long best = 0;
            if (!string.IsNullOrWhiteSpace(gameId) && _localLastPlayed.TryGetValue(gameId.Trim(), out var v1))
                best = Math.Max(best, v1);
            if (string.IsNullOrWhiteSpace(gameId) && !string.IsNullOrWhiteSpace(gameName) && _localLastPlayed.TryGetValue("name:" + NormalizeName(gameName), out var v2))
                best = Math.Max(best, v2);
            return best;
        }
    }

    public static long ParseIsoOrDateToUnix(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        if (DateTimeOffset.TryParse(raw, out var dto))
            return dto.ToUnixTimeSeconds();
        return 0;
    }

    // =========================================================================
    // 2. PUBLIC STEAM SSR ACHIEVEMENT SCHEMA LOADER & DISK CACHE (ZERO API KEY!)
    // =========================================================================
    private List<PublicSchemaItem>? LoadCachedPublicSchema(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return null;
        if (_publicSchemaMem.TryGetValue(appId, out var mem)) return mem;
        string path = Path.Combine(PublicSchemaCacheDir, $"{appId}.json");
        if (!File.Exists(path)) return null;
        try
        {
            var list = JsonSerializer.Deserialize<List<PublicSchemaItem>>(File.ReadAllText(path));
            if (list != null)
            {
                _publicSchemaMem[appId] = list;
                return list;
            }
        }
        catch { }
        return null;
    }

    public async Task<List<PublicSchemaItem>> EnsurePublicSchemaAsync(string appId, bool forceRefresh = false)
    {
        if (string.IsNullOrWhiteSpace(appId) || !Regex.IsMatch(appId, @"^\d+$"))
            return new List<PublicSchemaItem>();

        if (!forceRefresh)
        {
            var cached = LoadCachedPublicSchema(appId);
            if (cached != null) return cached;
        }

        var parsed = new List<PublicSchemaItem>();
        try
        {
            string url = $"https://steamcommunity.com/stats/{appId}/achievements?l=english";
            string html = await Http.GetStringAsync(url);

            // Steam modern SSR embeds escaped JSON objects with api_name, name, description, hidden, icon_achieved, icon_unachieved
            string unescaped = html.Replace("\\\"", "\"").Replace("\\\\", "\\");
            var rx = new Regex(
                @"""api_name""\s*:\s*""([^""]+)""\s*,\s*""name""\s*:\s*""((?:\\.|[^""])*)""\s*,\s*""description""\s*:\s*""((?:\\.|[^""])*)""\s*,\s*""hidden""\s*:\s*(true|false)[^}]*?""icon_achieved""\s*:\s*""([^""]*)""\s*,\s*""icon_unachieved""\s*:\s*""([^""]*)""",
                RegexOptions.Compiled);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in rx.Matches(unescaped))
            {
                string apiName = m.Groups[1].Value;
                if (!seen.Add(apiName)) continue;
                string title = DecodeJsonString(m.Groups[2].Value);
                string desc = DecodeJsonString(m.Groups[3].Value);
                bool hidden = m.Groups[4].Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                string iconA = m.Groups[5].Value;
                string iconU = m.Groups[6].Value;
                parsed.Add(new PublicSchemaItem(apiName, title, desc, hidden, iconA, iconU));
            }

            Directory.CreateDirectory(PublicSchemaCacheDir);
            string cachePath = Path.Combine(PublicSchemaCacheDir, $"{appId}.json");
            File.WriteAllText(cachePath, JsonSerializer.Serialize(parsed), new UTF8Encoding(false));
            _publicSchemaMem[appId] = parsed;
            if (parsed.Count > 0)
            {
                _runner.Log("Achievements", $"Cached {parsed.Count} public Steam achievements for AppID {appId}.");
                lock (_cacheLock) _indexBuiltUtc = DateTime.MinValue;
            }
        }
        catch { }
        return parsed;
    }

    private static string DecodeJsonString(string raw)
    {
        try
        {
            return JsonSerializer.Deserialize<string>($"\"{raw}\"") ?? WebUtility.HtmlDecode(raw);
        }
        catch { return WebUtility.HtmlDecode(raw); }
    }

    public async Task<AchievementItem?> LookupSingleAchievementMetaAsync(string appId, string apiName, string source, long unlockUnix = 0)
    {
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(apiName)) return null;

        // 1) Try local Steam Binary VDF schema first
        string sf = Path.Combine(SteamStatsDir, $"UserGameStatsSchema_{appId}.bin");
        if (File.Exists(sf))
        {
            try
            {
                var schema = ParseSchemaFile(sf, appId);
                var def = schema.Achievements.FirstOrDefault(a => a.ApiName.Equals(apiName, StringComparison.OrdinalIgnoreCase));
                if (def != null)
                {
                    string iconUrl = !string.IsNullOrEmpty(def.Icon)
                        ? $"https://cdn.fastly.steamstatic.com/steamcommunity/public/images/apps/{appId}/{def.Icon}"
                        : "";
                    string uDate = unlockUnix > 100000 ? DateTimeOffset.FromUnixTimeSeconds(unlockUnix).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    return new AchievementItem(def.ApiName, string.IsNullOrWhiteSpace(def.DisplayName) ? def.ApiName : def.DisplayName, def.Description, true, unlockUnix, uDate, iconUrl, def.Hidden, source);
                }
            }
            catch { }
        }

        // 2) Try cached or live public Steam SSR schema
        var pub = await EnsurePublicSchemaAsync(appId, false);
        var pDef = pub.FirstOrDefault(a => a.ApiName.Equals(apiName, StringComparison.OrdinalIgnoreCase));
        if (pDef != null)
        {
            string iconUrl = !string.IsNullOrEmpty(pDef.IconAchieved)
                ? $"https://cdn.fastly.steamstatic.com/steamcommunity/public/images/apps/{appId}/{pDef.IconAchieved}"
                : "";
            string uDate = unlockUnix > 100000 ? DateTimeOffset.FromUnixTimeSeconds(unlockUnix).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            return new AchievementItem(pDef.ApiName, string.IsNullOrWhiteSpace(pDef.Name) ? pDef.ApiName : pDef.Name, pDef.Description, true, unlockUnix, uDate, iconUrl, pDef.Hidden, source);
        }

        return new AchievementItem(apiName, PrettifyApiName(apiName), $"Unlocked via {source}", true, unlockUnix, DateTime.Now.ToString("yyyy-MM-dd HH:mm"), "", false, source);
    }

    public async Task PrewarmNonSteamSchemasAsync(IEnumerable<string> appIds)
    {
        var targets = appIds.Where(a => !string.IsNullOrWhiteSpace(a) && Regex.IsMatch(a, @"^\d+$"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(a => !File.Exists(Path.Combine(SteamStatsDir, $"UserGameStatsSchema_{a}.bin"))
                     && !File.Exists(Path.Combine(PublicSchemaCacheDir, $"{a}.json")))
            .Take(25)
            .ToList();
        foreach (var aid in targets)
        {
            await EnsurePublicSchemaAsync(aid, false);
            await Task.Delay(150);
        }
    }

    // =========================================================================
    // 3. MULTI-SOURCE ACHIEVEMENTS ENGINE (STEAM BVDF + PUBLIC SSR + RUNE/CODEX/GOLDBERG/GSE/ONLINEFIX)
    // =========================================================================
    public AchievementSummary? GetSummary(string? steamAppId, string? gameName, string? gameDir, string? playniteId)
    {
        EnsureSummaryIndex();

        string appId = ResolveAppId(steamAppId, gameName, gameDir);
        if (!string.IsNullOrEmpty(appId) && _summaryByAppId.TryGetValue(appId, out var sum))
            return sum;

        if (!string.IsNullOrWhiteSpace(playniteId))
        {
            string ssFile = ResolveSuccessStoryFile(playniteId);
            if (!string.IsNullOrEmpty(ssFile))
            {
                try
                {
                    var items = JsonNode.Parse(File.ReadAllText(ssFile))?["Items"]?.AsArray();
                    if (items != null && items.Count > 0)
                    {
                        int unlocked = items.Count(a =>
                            !string.IsNullOrWhiteSpace(a?["DateUnlocked"]?.ToString())
                            && !a!["DateUnlocked"]!.ToString().StartsWith("0001"));
                        int pct = (int)Math.Round(100.0 * unlocked / items.Count);
                        return new AchievementSummary(unlocked, items.Count, pct, $"{unlocked}/{items.Count}", "Playnite SuccessStory", appId);
                    }
                }
                catch { }
            }
        }
        return null;
    }

    public async Task<object> GetGameAchievementsAsync(string? steamAppId, string? gameName, string? gameDir, string? playniteId, bool forceRefresh = false)
    {
        EnsureSummaryIndex(forceRefresh);
        string appId = ResolveAppId(steamAppId, gameName, gameDir);
        if (string.IsNullOrEmpty(appId) && !string.IsNullOrWhiteSpace(gameName))
        {
            appId = await ResolveOrLookupSteamAppIdByTitleAsync(gameName);
        }
        string cacheKey = $"{appId}|{NormalizeName(gameName)}|{playniteId}";
        var gogOffline = InspectGogOfflineStatus(gameDir, gameName, appId);
        if (!forceRefresh && _detailCache.TryGetValue(cacheKey, out var cached) && cached.Count > 0)
            return BuildAchievementsResponse(appId, cached, gogOffline);

        // If we have an AppID and no local Steam BVDF schema, fetch & cache the public Steam SSR schema live!
        if (!string.IsNullOrEmpty(appId) && !File.Exists(Path.Combine(SteamStatsDir, $"UserGameStatsSchema_{appId}.bin")))
        {
            await EnsurePublicSchemaAsync(appId, forceRefresh);
        }

        // Auto-register GOG productId -> Steam AppID mapping whenever a GOG game is inspected!
        if (!string.IsNullOrEmpty(appId) && !string.IsNullOrEmpty(gogOffline.GogProductId))
            RegisterGogToSteamMapping(gogOffline.GogProductId, appId);

        var items = LoadDetailedAchievements(appId, playniteId);
        if (items.Count > 0) _detailCache[cacheKey] = items;
        return BuildAchievementsResponse(appId, items, gogOffline);
    }

    private static object BuildAchievementsResponse(string appId, List<AchievementItem> items, GogOfflineStatusDto? gogOffline = null)
    {
        int total = items.Count;
        int unlocked = items.Count(a => a.Unlocked);
        int pct = total > 0 ? (int)Math.Round(100.0 * unlocked / total) : 0;
        var ordered = items
            .OrderByDescending(a => a.Unlocked)
            .ThenByDescending(a => a.UnlockTimeUnix)
            .ThenBy(a => a.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new
        {
            ok = true,
            appId,
            unlocked,
            total,
            pct,
            source = items.FirstOrDefault()?.Source ?? (total == 0 ? "None" : "Steam"),
            gogOffline = gogOffline == null ? null : new
            {
                isGogGame = gogOffline.IsGogGame,
                hasGalaxyDll = gogOffline.HasGalaxyDll,
                gogProductId = gogOffline.GogProductId,
                dllArch = gogOffline.DllArch,
                enabled = gogOffline.Enabled,
                emuAvailable = gogOffline.EmuAvailable,
                compatible = gogOffline.Compatible,
                message = gogOffline.Message
            },
            items = ordered
        };
    }

    private void EnsureSummaryIndex(bool force = false)
    {
        lock (_cacheLock)
        {
            if (!force && _summaryByAppId.Count > 0 && (DateTime.UtcNow - _indexBuiltUtc).TotalMinutes < 10)
                return;

            var byApp = new Dictionary<string, AchievementSummary>(StringComparer.OrdinalIgnoreCase);
            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var userStatsByApp = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(SteamStatsDir))
            {
                foreach (var f in Directory.EnumerateFiles(SteamStatsDir, "UserGameStats_*_*.bin"))
                {
                    string fn = Path.GetFileNameWithoutExtension(f);
                    var parts = fn.Split('_');
                    if (parts.Length >= 3)
                    {
                        string aid = parts[^1];
                        if (!userStatsByApp.TryGetValue(aid, out var list))
                        {
                            list = new List<string>();
                            userStatsByApp[aid] = list;
                        }
                        list.Add(f);
                    }
                }
            }

            var emuUnlocksByApp = ScanAllEmuUnlocks();
            var libCacheByApp = ScanSteamLibraryCacheAchievements();

            // A) Steam Binary VDF schemas
            if (Directory.Exists(SteamStatsDir))
            {
                foreach (var sf in Directory.EnumerateFiles(SteamStatsDir, "UserGameStatsSchema_*.bin"))
                {
                    string fn = Path.GetFileNameWithoutExtension(sf);
                    string aid = fn["UserGameStatsSchema_".Length..];
                    try
                    {
                        var schema = ParseSchemaFile(sf, aid);
                        if (schema.GameName.Length > 0)
                            byName[NormalizeName(schema.GameName)] = aid;
                        if (schema.Achievements.Count == 0) continue;

                        int bestUnlocked = 0;
                        string src = "Steam";

                        if (userStatsByApp.TryGetValue(aid, out var uFiles))
                        {
                            foreach (var uf in uFiles)
                            {
                                var uMap = ParseUserStatsFile(uf);
                                int uCnt = CountUnlockedFromSteamBitmaps(schema.Achievements, uMap);
                                if (uCnt > bestUnlocked) bestUnlocked = uCnt;
                            }
                        }

                        if (libCacheByApp.TryGetValue(aid, out var lcData) && lcData.Unlocked > bestUnlocked)
                        {
                            bestUnlocked = Math.Min(schema.Achievements.Count, lcData.Unlocked);
                            src = "Steam";
                        }

                        if (_communityAchCache.TryGetValue(aid, out var commData) && commData.Unlocked > bestUnlocked)
                        {
                            bestUnlocked = Math.Min(schema.Achievements.Count, commData.Unlocked);
                            src = "Steam Community";
                        }

                        if (emuUnlocksByApp.TryGetValue(aid, out var emuData))
                        {
                            int emuCnt = emuData.Unlocked.Count;
                            if (emuCnt > bestUnlocked || (bestUnlocked == 0 && emuData.TotalSeen > 0))
                            {
                                bestUnlocked = Math.Min(schema.Achievements.Count, Math.Max(bestUnlocked, emuCnt));
                                src = emuData.Source;
                            }
                        }

                        int total = schema.Achievements.Count;
                        int pct = total > 0 ? (int)Math.Round(100.0 * bestUnlocked / total) : 0;
                        byApp[aid] = new AchievementSummary(bestUnlocked, total, pct, $"{bestUnlocked}/{total}", src, aid);
                    }
                    catch { }
                }
            }

            // B) Disk-cached Public Steam SSR Schemas (for RUNE/CODEX/Goldberg/GSE non-Steam titles & migrated cloud titles!)
            if (Directory.Exists(PublicSchemaCacheDir))
            {
                foreach (var cf in Directory.EnumerateFiles(PublicSchemaCacheDir, "*.json"))
                {
                    string aid = Path.GetFileNameWithoutExtension(cf);
                    if (byApp.ContainsKey(aid)) continue;
                    var pub = LoadCachedPublicSchema(aid);
                    if (pub == null || pub.Count == 0) continue;
                    int unlocked = 0;
                    string src = "Steam Schema";
                    if (libCacheByApp.TryGetValue(aid, out var lcData) && lcData.Unlocked > unlocked)
                    {
                        unlocked = lcData.Unlocked;
                        src = "Steam";
                    }
                    if (_communityAchCache.TryGetValue(aid, out var commData) && commData.Unlocked > unlocked)
                    {
                        unlocked = commData.Unlocked;
                        src = "Steam Community";
                    }
                    if (emuUnlocksByApp.TryGetValue(aid, out var emuData) && emuData.Unlocked.Count > unlocked)
                    {
                        unlocked = emuData.Unlocked.Count;
                        src = emuData.Source;
                    }
                    int pct = (int)Math.Round(100.0 * Math.Min(pub.Count, unlocked) / pub.Count);
                    byApp[aid] = new AchievementSummary(Math.Min(pub.Count, unlocked), pub.Count, pct, $"{Math.Min(pub.Count, unlocked)}/{pub.Count}", src, aid);
                }
            }

            // B2) Steam librarycache & synced Steam Community summaries for uninstalled/migrated AppIDs without local .bin schema (e.g. Conqueror's Blade 905370!)
            foreach (var kv in _communityAchCache)
            {
                if (byApp.ContainsKey(kv.Key) || kv.Value.Total <= 0) continue;
                int u = Math.Clamp(kv.Value.Unlocked, 0, kv.Value.Total);
                int pct = (int)Math.Round(100.0 * u / kv.Value.Total);
                byApp[kv.Key] = new AchievementSummary(u, kv.Value.Total, pct, $"{u}/{kv.Value.Total}", "Steam Community", kv.Key);
            }
            foreach (var kv in libCacheByApp)
            {
                if (byApp.ContainsKey(kv.Key) || kv.Value.Total <= 0) continue;
                int u = Math.Clamp(kv.Value.Unlocked, 0, kv.Value.Total);
                int pct = (int)Math.Round(100.0 * u / kv.Value.Total);
                byApp[kv.Key] = new AchievementSummary(u, kv.Value.Total, pct, $"{u}/{kv.Value.Total}", "Steam", kv.Key);
            }

            // C) Emu-only AppIDs without schema yet
            foreach (var kv in emuUnlocksByApp)
            {
                if (byApp.ContainsKey(kv.Key)) continue;
                int total = Math.Max(kv.Value.TotalSeen, kv.Value.Unlocked.Count);
                if (total <= 0) continue;
                int u = kv.Value.Unlocked.Count;
                int pct = (int)Math.Round(100.0 * u / total);
                byApp[kv.Key] = new AchievementSummary(u, total, pct, $"{u}/{total}", kv.Value.Source, kv.Key);
            }

            _summaryByAppId = byApp;
            _appIdByNormalizedName = byName;
            _indexBuiltUtc = DateTime.UtcNow;
            _detailCache.Clear();
        }
    }

    public string ResolveAppId(string? steamAppId, string? gameName, string? gameDir)
    {
        if (!string.IsNullOrWhiteSpace(steamAppId) && Regex.IsMatch(steamAppId.Trim(), @"^\d+$"))
            return steamAppId.Trim();

        // Deep search (cached per directory!) for steam_appid.txt / steam_emu.ini / rune.ini / codex.ini / OnlineFix.ini (handles UE nested Steamworks\Steamv151\Win64\steam_emu.ini like Lies of P!)
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            string normDir = gameDir.TrimEnd('\\');
            lock (_cacheLock)
            {
                if (_emuAppIdByDir.TryGetValue(normDir, out var cachedId))
                {
                    if (!string.IsNullOrEmpty(cachedId)) return cachedId;
                }
                else
                {
                    string found = ScanDirForSteamAppId(normDir);
                    _emuAppIdByDir[normDir] = found;
                    SaveEmuAppIdCache();
                    if (!string.IsNullOrEmpty(found)) return found;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(gameName))
        {
            string norm = NormalizeName(gameName);
            string cleanNorm = NormalizeName(Regex.Replace(gameName, @"\s*\([^)]*\)\s*$", "").Trim());
            if (_appIdByNormalizedName.TryGetValue(norm, out var mapped)) return mapped;
            if (_titleAppIdCache.TryGetValue(norm, out var tCached) && !string.IsNullOrEmpty(tCached)) return tCached;
            if (cleanNorm != norm && _titleAppIdCache.TryGetValue(cleanNorm, out var tClean) && !string.IsNullOrEmpty(tClean)) return tClean;
        }
        return "";
    }

    private static string ScanDirForSteamAppId(string rootDir)
    {
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true };
            // 1) steam_appid.txt anywhere up to depth 6
            foreach (var f in Directory.EnumerateFiles(rootDir, "steam_appid.txt", opts).Take(4))
            {
                string v = File.ReadAllText(f).Trim();
                if (Regex.IsMatch(v, @"^\d{3,}$")) return v;
            }
            // 2) steam_emu.ini / rune.ini / codex.ini / OnlineFix.ini / tenoke.ini / steam_api.ini / doge.ini
            foreach (var pat in new[] { "steam_emu.ini", "rune.ini", "codex.ini", "OnlineFix.ini", "tenoke.ini", "flt.ini", "configs.app.ini", "steam_api.ini", "doge.ini" })
            {
                foreach (var f in Directory.EnumerateFiles(rootDir, pat, opts).Take(4))
                {
                    string txt = File.ReadAllText(f);
                    var m = Regex.Match(txt, @"(?mi)^(?:AppId|RealAppId|id)\s*=\s*(\d{3,})");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
        }
        catch { }
        return "";
    }

    private List<AchievementItem> LoadDetailedAchievements(string appId, string? playniteId)
    {
        var result = new List<AchievementItem>();
        var emuUnlocks = ScanAllEmuUnlocks();

        if (!string.IsNullOrEmpty(appId))
        {
            // 1) Local Steam Binary VDF schema
            string sf = Path.Combine(SteamStatsDir, $"UserGameStatsSchema_{appId}.bin");
            if (File.Exists(sf))
            {
                try
                {
                    var schema = ParseSchemaFile(sf, appId);
                    var unlockedBits = new Dictionary<(string statId, int bit), long>();
                    if (Directory.Exists(SteamStatsDir))
                    {
                        foreach (var uf in Directory.EnumerateFiles(SteamStatsDir, $"UserGameStats_*_{appId}.bin"))
                        {
                            var uMap = ParseUserStatsFile(uf);
                            foreach (var statKv in uMap)
                            {
                                for (int b = 0; b < 32; b++)
                                {
                                    if (((statKv.Value.Bitmask >> b) & 1) != 0)
                                    {
                                        long ts = statKv.Value.Times.TryGetValue(b, out var t) ? t : 0;
                                        var key = (statKv.Key, b);
                                        if (!unlockedBits.TryGetValue(key, out var oldTs) || ts > oldTs)
                                            unlockedBits[key] = ts;
                                    }
                                }
                            }
                        }
                    }

                    emuUnlocks.TryGetValue(appId, out var emuForApp);
                    CommunityAchCacheEntry? commForApp;
                    lock (_cacheLock) _communityAchCache.TryGetValue(appId, out commForApp);
                    var libCacheMap = ScanSteamLibraryCacheAchievements();
                    libCacheMap.TryGetValue(appId, out var lcForApp);

                    string src = "Steam";
                    bool anySteamUnlock = unlockedBits.Count > 0;
                    if (!anySteamUnlock && commForApp != null && commForApp.UnlockedApiTimes.Count > 0)
                        src = "Steam Community";
                    else if (!anySteamUnlock && emuForApp != null && emuForApp.Unlocked.Count > 0)
                        src = emuForApp.Source;

                    foreach (var def in schema.Achievements)
                    {
                        bool isUnlocked = unlockedBits.TryGetValue((def.StatId, def.Bit), out long ts);
                        string itemSrc = isUnlocked ? "Steam" : src;
                        if (lcForApp.HighlightApiTimes != null && lcForApp.HighlightApiTimes.TryGetValue(def.ApiName, out long lcTs))
                        {
                            isUnlocked = true;
                            if (lcTs > ts) ts = lcTs;
                            itemSrc = "Steam";
                        }
                        if (commForApp != null && commForApp.UnlockedApiTimes.TryGetValue(def.ApiName, out long commTs))
                        {
                            isUnlocked = true;
                            if (commTs > ts) ts = commTs;
                            if (!anySteamUnlock) itemSrc = "Steam Community";
                        }
                        if (emuForApp != null && emuForApp.Unlocked.TryGetValue(def.ApiName, out long emuTs))
                        {
                            isUnlocked = true;
                            if (emuTs > ts) ts = emuTs;
                            if (!anySteamUnlock && (commForApp == null || commForApp.UnlockedApiTimes.Count == 0)) itemSrc = emuForApp.Source;
                        }

                        string iconFile = isUnlocked ? def.Icon : (string.IsNullOrEmpty(def.IconGray) ? def.Icon : def.IconGray);
                        string iconUrl = !string.IsNullOrEmpty(iconFile)
                            ? $"https://cdn.fastly.steamstatic.com/steamcommunity/public/images/apps/{appId}/{iconFile}"
                            : "";
                        string unlockDate = ts > 100000
                            ? DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                            : "";

                        result.Add(new AchievementItem(
                            def.ApiName,
                            string.IsNullOrWhiteSpace(def.DisplayName) ? def.ApiName : def.DisplayName,
                            def.Description,
                            isUnlocked,
                            ts,
                            unlockDate,
                            iconUrl,
                            def.Hidden,
                            itemSrc));
                    }
                    if (result.Count > 0) return result;
                }
                catch { }
            }

            // 2) Cached Public Steam SSR Schema (Full English names, descriptions & icons for RUNE/CODEX/Goldberg/GSE & uninstalled cloud games!)
            var pubSchema = LoadCachedPublicSchema(appId);
            if (pubSchema != null && pubSchema.Count > 0)
            {
                emuUnlocks.TryGetValue(appId, out var emuForApp);
                CommunityAchCacheEntry? commForApp2;
                lock (_cacheLock) _communityAchCache.TryGetValue(appId, out commForApp2);
                string src = commForApp2 is { Unlocked: > 0 } ? "Steam Community" : (emuForApp?.Source ?? "Steam Schema");
                foreach (var p in pubSchema)
                {
                    long ts = 0;
                    bool isUnlocked = emuForApp != null && emuForApp.Unlocked.TryGetValue(p.ApiName, out ts);
                    if (commForApp2 != null && commForApp2.UnlockedApiTimes.TryGetValue(p.ApiName, out long commTs))
                    {
                        isUnlocked = true;
                        if (commTs > ts) ts = commTs;
                    }
                    string iconFile = isUnlocked ? p.IconAchieved : (string.IsNullOrEmpty(p.IconUnachieved) ? p.IconAchieved : p.IconUnachieved);
                    string iconUrl = !string.IsNullOrEmpty(iconFile)
                        ? $"https://cdn.fastly.steamstatic.com/steamcommunity/public/images/apps/{appId}/{iconFile}"
                        : "";
                    string unlockDate = ts > 100000
                        ? DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                        : "";
                    string desc = p.Description ?? "";
                    if (!isUnlocked && emuForApp != null && emuForApp.Progress.TryGetValue(p.ApiName, out var progTxt))
                        desc = string.IsNullOrWhiteSpace(desc) ? $"Progress: {progTxt}" : $"{desc}  [Progress: {progTxt}]";
                    result.Add(new AchievementItem(
                        p.ApiName,
                        string.IsNullOrWhiteSpace(p.Name) ? p.ApiName : p.Name,
                        desc,
                        isUnlocked,
                        ts,
                        unlockDate,
                        iconUrl,
                        p.Hidden,
                        src));
                }
                return result;
            }

            // 3) Fallback: Emu-only achievements without schema
            if (emuUnlocks.TryGetValue(appId, out var emuOnly))
            {
                foreach (var api in emuOnly.AllKeys.OrderBy(k => k))
                {
                    bool u = emuOnly.Unlocked.TryGetValue(api, out long ts);
                    string unlockDate = ts > 100000
                        ? DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                        : "";
                    result.Add(new AchievementItem(api, PrettifyApiName(api), "", u, ts, unlockDate, "", false, emuOnly.Source));
                }
                if (result.Count > 0) return result;
            }
        }

        // 4) Fallback: Playnite SuccessStory JSON
        if (!string.IsNullOrWhiteSpace(playniteId))
        {
            string ssFile = ResolveSuccessStoryFile(playniteId);
            if (!string.IsNullOrEmpty(ssFile))
            {
                try
                {
                    var items = JsonNode.Parse(File.ReadAllText(ssFile))?["Items"]?.AsArray();
                    if (items != null)
                    {
                        foreach (var a in items)
                        {
                            string dtStr = a?["DateUnlocked"]?.ToString() ?? "";
                            bool u = !string.IsNullOrWhiteSpace(dtStr) && !dtStr.StartsWith("0001");
                            long ts = u ? ParseIsoOrDateToUnix(dtStr) : 0;
                            result.Add(new AchievementItem(
                                a?["ApiName"]?.ToString() ?? "",
                                a?["Name"]?.ToString() ?? "Achievement",
                                a?["Description"]?.ToString() ?? "",
                                u,
                                ts,
                                ts > 100000 ? DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "",
                                a?["UrlUnlocked"]?.ToString() ?? "",
                                a?["IsHidden"]?.GetValue<bool>() ?? false,
                                "Playnite SuccessStory"));
                        }
                    }
                }
                catch { }
            }
        }

        return result;
    }

    private sealed record SchemaAchDef(string StatId, int Bit, string ApiName, string DisplayName, string Description, string Icon, string IconGray, bool Hidden);
    private sealed record ParsedSchema(string GameName, List<SchemaAchDef> Achievements);
    private sealed record ParsedUserStat(int Bitmask, Dictionary<int, long> Times);
    public sealed class EmuAchBucket
    {
        public string Source { get; set; } = "Emulator";
        public HashSet<string> AllKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, long> Unlocked { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Progress { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int TotalSeen => AllKeys.Count;
    }

    public static string LiesOfPSaveRoot => PcProfileManager.Current.ResolveGameSubPath(@"Lies Of P (2023)\Lies of P\LiesofP\Saved\SaveGames");

    private static readonly Dictionary<string, string> LiesOfPCodeToSteamApi = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BRO_FATALATTACK"] = "LOP_122",
        ["BRO_STARGAZER"] = "LOP_119",
        ["BRO_WEAPON_COMBINATION"] = "LOP_120",
        ["BRO_WEAPON_BREAK"] = "LOP_121",
        ["BRO_LIE"] = "LOP_118",
        ["BRO_STALKER"] = "LOP_123",
        ["BRO_BUTTERFLY"] = "LOP_137",
        ["BRO_FRUITS"] = "LOP_136",
        ["BRO_BOSS_1"] = "LOP_124",
        ["BRO_BOSS_2"] = "LOP_125",
        ["BRO_BOSS_3"] = "LOP_126",
        ["BRO_BOSS_4"] = "LOP_127",
        ["BRO_BOSS_5"] = "LOP_128",
        ["BRO_BOSS_6"] = "LOP_129",
        ["BRO_BOSS_7"] = "LOP_130",
        ["BRO_BOSS_8"] = "LOP_131",
        ["BRO_BOSS_9"] = "LOP_132",
        ["BRO_BOSS_10"] = "LOP_133",
        ["BRO_BOSS_11"] = "LOP_134",
        ["BRO_BOSS_12"] = "LOP_135",
        ["BRO_BOSS_13"] = "LOP_105",
        ["SIL_NORMAL_REINFORCE"] = "LOP_106",
        ["SIL_HERO_REINFORCE"] = "LOP_107",
        ["SIL_ARMS_REINFORCE"] = "LOP_108",
        ["SIL_CORE_G5"] = "LOP_109",
        ["SIL_PIANO"] = "LOP_110",
        ["SIL_ARMS_COLLECTION"] = "LOP_111",
        ["SIL_HERO_COLLECTION"] = "LOP_112",
        ["SIL_NORMAL_COLLECTION"] = "LOP_113",
        ["SIL_RECORD"] = "LOP_114",
        ["SIL_GESTURE"] = "LOP_115",
        ["SIL_SECRET"] = "LOP_116",
        ["SIL_RIDDLE"] = "LOP_117",
        ["DLC_BRO_BOSS_1"] = "LOP_151",
        ["DLC_BRO_BOSS_4"] = "LOP_152",
        ["DLC_BRO_BOSS_5"] = "LOP_153",
        ["DLC_BRO_STALKERS"] = "LOP_154",
        ["DLC_BRO_CORE_EXPAND"] = "LOP_147",
        ["DLC_BRO_GESTURE"] = "LOP_149",
        ["DLC_BRO_RECORD"] = "LOP_148",
        ["DLC_BRO_COMBAT_GEAR_COLLECTION"] = "LOP_146",
        ["DLC_BRO_CIPHER"] = "LOP_150",
        ["DLC_SIL_CIPHER"] = "LOP_150",
        ["DLC_BRO_ENDING"] = "LOP_144",
        ["DLC_BRO_LAST_RECORD"] = "LOP_145"
    };

    private static string ReadUeFString(byte[] buf, ref int pos)
    {
        if (pos + 4 > buf.Length) return "";
        int len = BitConverter.ToInt32(buf, pos);
        pos += 4;
        if (len == 0) return "";
        if (len < 0)
        {
            int chars = -len;
            int bytes = chars * 2;
            if (pos + bytes > buf.Length) return "";
            string s = Encoding.Unicode.GetString(buf, pos, bytes).TrimEnd('\0');
            pos += bytes;
            return s;
        }
        if (pos + len > buf.Length) return "";
        string utf8 = Encoding.UTF8.GetString(buf, pos, len).TrimEnd('\0');
        pos += len;
        return utf8;
    }

    private static int FindBytes(byte[] haystack, byte[] needle, int startIndex)
    {
        if (startIndex < 0 || startIndex >= haystack.Length) return -1;
        for (int i = startIndex; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return i;
        }
        return -1;
    }

    public static void MergeLiesOfPSaveAchievements(Dictionary<string, EmuAchBucket> map, string? singleFilePath = null)
    {
        if (!Directory.Exists(LiesOfPSaveRoot)) return;
        try
        {
            var files = !string.IsNullOrWhiteSpace(singleFilePath) && File.Exists(singleFilePath)
                ? new[] { singleFilePath }
                : Directory.EnumerateFiles(LiesOfPSaveRoot, "Account_*.sav", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .Take(4)
                    .ToArray();

            byte[] saveDataMarker = Encoding.ASCII.GetBytes("AchievementSaveData");
            byte[] codeMarker = Encoding.ASCII.GetBytes("AchievementCodeName\0");

            foreach (var fp in files)
            {
                byte[] data;
                try
                {
                    using var fs = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    data = new byte[fs.Length];
                    fs.ReadExactly(data);
                }
                catch { continue; }

                int start = FindBytes(data, saveDataMarker, 0);
                if (start < 0) continue;

                long fileTs = new DateTimeOffset(File.GetLastWriteTimeUtc(fp)).ToUnixTimeSeconds();
                if (!map.TryGetValue("1627720", out var bucket))
                {
                    bucket = new EmuAchBucket { Source = "Lies of P Save" };
                    map["1627720"] = bucket;
                }
                else if (bucket.Unlocked.Count == 0)
                {
                    bucket.Source = "Lies of P Save";
                }

                int idx = start;
                while (true)
                {
                    int m = FindBytes(data, codeMarker, idx);
                    if (m < 0) break;
                    int p = m + codeMarker.Length;
                    idx = p;
                    try
                    {
                        _ = ReadUeFString(data, ref p); // NameProperty
                        p += 8 + 1; // size(8) + tag(1)
                        string code = ReadUeFString(data, ref p);
                        _ = ReadUeFString(data, ref p); // AllComplete
                        _ = ReadUeFString(data, ref p); // BoolProperty
                        p += 8; // size(8)
                        bool allComplete = p < data.Length && data[p] != 0;
                        p += 2; // val + tag
                        _ = ReadUeFString(data, ref p); // StatusList
                        _ = ReadUeFString(data, ref p); // ArrayProperty
                        p += 8; // size(8)
                        _ = ReadUeFString(data, ref p); // BoolProperty
                        p += 1; // tag(1)
                        int cnt = p + 4 <= data.Length ? BitConverter.ToInt32(data, p) : 0;
                        p += 4;
                        int done = 0;
                        if (cnt > 0 && cnt < 200 && p + cnt <= data.Length)
                        {
                            for (int k = 0; k < cnt; k++)
                                if (data[p + k] != 0) done++;
                        }

                        if (!LiesOfPCodeToSteamApi.TryGetValue(code, out var steamApi)) continue;
                        bucket.AllKeys.Add(steamApi);
                        if (allComplete || (cnt > 0 && done == cnt))
                        {
                            if (!bucket.Unlocked.ContainsKey(steamApi))
                                bucket.Unlocked[steamApi] = fileTs;
                            bucket.Source = "Lies of P Save";
                        }
                        else if (cnt > 1 && done > 0)
                        {
                            if (!bucket.Progress.TryGetValue(steamApi, out var prev) || done >= ParseDone(prev))
                                bucket.Progress[steamApi] = $"{done}/{cnt}";
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        static int ParseDone(string prog)
        {
            int sl = prog.IndexOf('/');
            return sl > 0 && int.TryParse(prog[..sl], out int d) ? d : 0;
        }
    }

    public static (string Dir, string Label)[] GetEmuWatchRoots()
    {
        string pubDocs = UniversalPlatformResolver.PublicDocumentsDir;
        string appData = UniversalPlatformResolver.RoamingAppDataDir;
        string progData = UniversalPlatformResolver.ProgramDataDir;
        return new (string Dir, string Label)[]
        {
            (Path.Combine(pubDocs, @"Steam\RUNE"), "RUNE"),
            (Path.Combine(pubDocs, @"Steam\CODEX"), "CODEX"),
            (Path.Combine(appData, @"Steam\CODEX"), "CODEX"),
            (Path.Combine(pubDocs, "OnlineFix"), "OnlineFix"),
            (Path.Combine(pubDocs, "EMPRESS"), "EMPRESS"),
            (Path.Combine(appData, "EMPRESS"), "EMPRESS"),
            (Path.Combine(progData, "Steam"), "SteamEmu"),
            (Path.Combine(appData, "Goldberg SteamEmu Saves"), "Goldberg"),
            (Path.Combine(appData, "GSE Saves"), "GSE Saves"),
            (NemirtingasEpicEmuRoot, "Epic Offline Emu")
        };
    }

    public static string TryExtractAppIdFromPath(string fullPath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(fullPath);
            for (int depth = 0; depth < 4 && !string.IsNullOrEmpty(dir); depth++)
            {
                string leaf = Path.GetFileName(dir);
                if (Regex.IsMatch(leaf, @"^\d+$")) return leaf;
                dir = Path.GetDirectoryName(dir);
            }
        }
        catch { }
        return "";
    }

    public static Dictionary<string, (string Title, string Description, string IconUrl, long UnlockTs)> ReadSteamNativeUnlockedMap(string appId, string? specificUserStatsPath = null)
    {
        var unlocked = new Dictionary<string, (string Title, string Description, string IconUrl, long UnlockTs)>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(appId) || !Directory.Exists(SteamStatsDir)) return unlocked;
        string sf = Path.Combine(SteamStatsDir, $"UserGameStatsSchema_{appId}.bin");
        if (!File.Exists(sf)) return unlocked;
        try
        {
            var schema = ParseSchemaFile(sf, appId);
            var files = !string.IsNullOrWhiteSpace(specificUserStatsPath) && File.Exists(specificUserStatsPath)
                ? new[] { specificUserStatsPath }
                : Directory.EnumerateFiles(SteamStatsDir, $"UserGameStats_*_{appId}.bin").ToArray();

            var unlockedBits = new Dictionary<(string statId, int bit), long>();
            foreach (var uf in files)
            {
                var uMap = ParseUserStatsFile(uf);
                foreach (var statKv in uMap)
                {
                    for (int b = 0; b < 32; b++)
                    {
                        if (((statKv.Value.Bitmask >> b) & 1) != 0)
                        {
                            long ts = statKv.Value.Times.TryGetValue(b, out var t) ? t : 0;
                            var key = (statKv.Key, b);
                            if (!unlockedBits.TryGetValue(key, out var oldTs) || ts > oldTs)
                                unlockedBits[key] = ts;
                        }
                    }
                }
            }

            foreach (var def in schema.Achievements)
            {
                if (!unlockedBits.TryGetValue((def.StatId, def.Bit), out long ts)) continue;
                string iconUrl = !string.IsNullOrEmpty(def.Icon)
                    ? $"https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/{appId}/{def.Icon}"
                    : "";
                unlocked[def.ApiName] = (string.IsNullOrWhiteSpace(def.DisplayName) ? def.ApiName : def.DisplayName, def.Description ?? "", iconUrl, ts);
            }
        }
        catch { }
        return unlocked;
    }

    public static Dictionary<string, EmuAchBucket> ScanAllEmuUnlocks()
    {
        var map = new Dictionary<string, EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, label) in GetEmuWatchRoots())
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var fp in Directory.EnumerateFiles(root, "achievements.*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    MaxRecursionDepth = 4
                }))
                {
                    string fn = Path.GetFileName(fp);
                    bool isIni = fn.Equals("achievements.ini", StringComparison.OrdinalIgnoreCase);
                    bool isJson = fn.Equals("achievements.json", StringComparison.OrdinalIgnoreCase);
                    if (!isIni && !isJson) continue;
                    string aid = TryExtractAppIdFromPath(fp);
                    if (string.IsNullOrEmpty(aid)) continue;

                    if (isIni) ParseIniAchievements(fp, aid, label, map);
                    else ParseJsonAchievements(fp, aid, label, map);
                }
            }
            catch { }
        }
        MergeLiesOfPSaveAchievements(map);
        MergeCelesteSaveAchievements(map);
        MergeStreetsOfRage4SaveAchievements(map);
        MergeSmartSteamEmuStats(map);
        MergeFltStats(map);
        MergeSkidrowAchievements(map);
        MergeLocalGameFolderAchievements(map);
        MergeGogGalaxyDbAchievements(map);
        MergeNemirtingasGalaxyEmuAchievements(map);
        return map;
    }

    // --- CELESTE IN-GAME XML SAVE READER (100% READ-ONLY -> OFFICIAL 504230 ACHIEVEMENTS!) ---
    public static void MergeCelesteSaveAchievements(Dictionary<string, EmuAchBucket> map)
    {
        if (!Directory.Exists(CelesteSaveRoot)) return;
        try
        {
            var files = Directory.EnumerateFiles(CelesteSaveRoot, "*.celeste", SearchOption.TopDirectoryOnly)
                .Where(f => Regex.IsMatch(Path.GetFileNameWithoutExtension(f), @"^\d+$"))
                .ToList();
            if (files.Count == 0) return;

            var unlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int maxBerries = 0;
            int maxCassettes = 0;
            int maxCSides = 0;
            long latestTs = 0;

            foreach (var fp in files)
            {
                try
                {
                    long fTs = new DateTimeOffset(File.GetLastWriteTimeUtc(fp)).ToUnixTimeSeconds();
                    if (fTs > latestTs) latestTs = fTs;
                    var xdoc = XDocument.Load(fp);
                    var sd = xdoc.Root;
                    if (sd == null) continue;

                    int berries = int.TryParse(sd.Element("TotalStrawberries")?.Value, out int b) ? b : 0;
                    if (berries > maxBerries) maxBerries = berries;
                    if (berries >= 30) unlocked.Add("STRB1");
                    if (berries >= 90) unlocked.Add("STRB2");
                    if (berries >= 175) unlocked.Add("STRB3");

                    int cassettes = 0;
                    int csides = 0;
                    var areas = sd.Element("Areas")?.Elements("AreaStats");
                    if (areas != null)
                    {
                        foreach (var a in areas)
                        {
                            int id = int.TryParse(a.Attribute("ID")?.Value, out int aid) ? aid : -1;
                            bool hasCass = string.Equals(a.Attribute("Cassette")?.Value, "true", StringComparison.OrdinalIgnoreCase);
                            if (hasCass) cassettes++;

                            var modes = a.Element("Modes")?.Elements("AreaModeStats").ToList() ?? new();
                            bool aDone = modes.Count > 0 && string.Equals(modes[0].Attribute("Completed")?.Value, "true", StringComparison.OrdinalIgnoreCase);
                            bool aHeart = modes.Count > 0 && string.Equals(modes[0].Attribute("HeartGem")?.Value, "true", StringComparison.OrdinalIgnoreCase);
                            bool bDone = modes.Count > 1 && string.Equals(modes[1].Attribute("Completed")?.Value, "true", StringComparison.OrdinalIgnoreCase);
                            bool cDone = modes.Count > 2 && string.Equals(modes[2].Attribute("Completed")?.Value, "true", StringComparison.OrdinalIgnoreCase);
                            if (cDone) csides++;

                            if (id >= 1 && id <= 7)
                            {
                                if (aDone) unlocked.Add($"CH{id}");
                                if (aHeart) unlocked.Add($"HEART{id}");
                                if (bDone) unlocked.Add($"BSIDE{id}");
                            }
                            else if (id == 9) // Core = Chapter 8
                            {
                                if (aHeart) unlocked.Add("HEART8");
                                if (bDone) unlocked.Add("BSIDE8");
                            }
                            else if (id == 10 && aDone)
                            {
                                unlocked.Add("FAREWELL");
                            }
                        }
                    }
                    if (cassettes > maxCassettes) maxCassettes = cassettes;
                    if (cassettes >= 1) unlocked.Add("CASS");
                    if (csides > maxCSides) maxCSides = csides;
                    if (csides >= 8) unlocked.Add("CSIDES");
                }
                catch { }
            }

            if (unlocked.Count == 0 && maxBerries == 0) return;
            if (!map.TryGetValue("504230", out var bucket))
            {
                bucket = new EmuAchBucket { Source = "Celeste Save" };
                map["504230"] = bucket;
            }
            bucket.Source = "Celeste Save";
            foreach (var api in unlocked)
            {
                bucket.AllKeys.Add(api);
                bucket.Unlocked.TryAdd(api, latestTs);
            }
            if (maxBerries > 0 && maxBerries < 175) bucket.Progress["STRB3"] = $"{maxBerries}/175";
            if (maxCSides > 0 && maxCSides < 8) bucket.Progress["CSIDES"] = $"{maxCSides}/8";
        }
        catch { }
    }

    // --- STREETS OF RAGE 4 PROTOBUF Save.bin READER (100% READ-ONLY -> OFFICIAL 985890 ACHIEVEMENTS!) ---
    public static void MergeStreetsOfRage4SaveAchievements(Dictionary<string, EmuAchBucket> map, string? singleFilePath = null)
    {
        string saveFile = !string.IsNullOrWhiteSpace(singleFilePath) && File.Exists(singleFilePath)
            ? singleFilePath
            : Path.Combine(Sor4SaveRoot, "Save.bin");
        if (!File.Exists(saveFile)) return;
        try
        {
            byte[] raw;
            using (var fs = new FileStream(saveFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                raw = new byte[fs.Length];
                fs.ReadExactly(raw);
            }
            if (raw.Length < 16) return;

            long fileTs = new DateTimeOffset(File.GetLastWriteTimeUtc(saveFile)).ToUnixTimeSeconds();
            long lifetimeScore = 0;
            long adamFlag = 0;
            int maxStoryStage = 0;
            int maxArcadeHardStage = 0;
            bool clearedMania = false;
            var stageRx = new Regex(@"^challenge_t(\d+)_s(\d+)_d(\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

            int pos = 0;
            while (pos < raw.Length)
            {
                if (!TryReadProtoVarint(raw, ref pos, out ulong key)) break;
                int fieldNum = (int)(key >> 3);
                int wireType = (int)(key & 7);
                if (wireType == 0)
                {
                    if (!TryReadProtoVarint(raw, ref pos, out ulong val)) break;
                    if (fieldNum == 7) lifetimeScore = unchecked((long)val);
                    else if (fieldNum == 10) adamFlag = unchecked((long)val);
                }
                else if (wireType == 2)
                {
                    if (!TryReadProtoVarint(raw, ref pos, out ulong lenU)) break;
                    int len = (int)Math.Min(lenU, (ulong)(raw.Length - pos));
                    int subStart = pos;
                    pos += len;
                    if (fieldNum == 8 && len > 4)
                    {
                        string challengeId = "";
                        bool hasCompletion = false;
                        int sp = subStart;
                        int subEnd = subStart + len;
                        while (sp < subEnd)
                        {
                            if (!TryReadProtoVarint(raw, ref sp, out ulong skey)) break;
                            int sfn = (int)(skey >> 3);
                            int swt = (int)(skey & 7);
                            if (swt == 0) { if (!TryReadProtoVarint(raw, ref sp, out _)) break; }
                            else if (swt == 2)
                            {
                                if (!TryReadProtoVarint(raw, ref sp, out ulong slenU)) break;
                                int slen = (int)Math.Min(slenU, (ulong)(subEnd - sp));
                                if (sfn == 1 && slen > 0)
                                    challengeId = Encoding.ASCII.GetString(raw, sp, slen);
                                else if (sfn == 2 && slen > 2)
                                    hasCompletion = true;
                                sp += slen;
                            }
                            else if (swt == 5) sp += 4;
                            else if (swt == 1) sp += 8;
                            else break;
                        }
                        if (hasCompletion && !string.IsNullOrEmpty(challengeId))
                        {
                            var m = stageRx.Match(challengeId);
                            if (m.Success)
                            {
                                int mode = int.Parse(m.Groups[1].Value);
                                int stage = int.Parse(m.Groups[2].Value);
                                int diff = int.Parse(m.Groups[3].Value);
                                if (mode == 0 && stage > maxStoryStage) maxStoryStage = stage;
                                if (mode == 1 && diff >= 2 && stage > maxArcadeHardStage) maxArcadeHardStage = stage;
                                if (diff >= 4) clearedMania = true;
                            }
                        }
                    }
                }
                else if (wireType == 5) pos += 4;
                else if (wireType == 1) pos += 8;
                else break;
            }

            var unlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (adamFlag >= 1 || maxStoryStage >= 4) unlocked.Add("10"); // Miss Me? (Meet Adam)
            if (maxStoryStage >= 6) unlocked.Add("11");                   // Dojo Master (Beat Shiva)
            if (maxStoryStage >= 9) unlocked.Add("12");                   // Snap Out of It (Beat possessed Max)
            if (maxStoryStage >= 12) unlocked.Add("13");                  // Old-Schooled (Beat Mr. and Ms. Y)
            if (clearedMania) unlocked.Add("17");                         // All Too Easy (Mania stage)
            if (maxArcadeHardStage >= 12) unlocked.Add("21");             // 100 Yen (Arcade Hard+)
            if (lifetimeScore >= 5_000_000) unlocked.Add("22");           // Bleeding Knuckles

            if (unlocked.Count == 0 && lifetimeScore <= 0 && maxStoryStage <= 0) return;

            if (!map.TryGetValue("985890", out var bucket))
            {
                bucket = new EmuAchBucket { Source = "SOR4 Save" };
                map["985890"] = bucket;
            }
            else if (bucket.Source.Equals("Emulator", StringComparison.OrdinalIgnoreCase))
            {
                bucket.Source = "SOR4 Save";
            }

            foreach (var api in unlocked)
            {
                bucket.AllKeys.Add(api);
                bucket.Unlocked.TryAdd(api, fileTs);
            }
            if (maxStoryStage is >= 1 and < 12)
                bucket.Progress["13"] = $"Story Stage {maxStoryStage}/12 cleared";
            if (lifetimeScore is > 0 and < 5_000_000)
                bucket.Progress["22"] = $"{lifetimeScore.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}/5,000,000";
        }
        catch { }
    }

    private static bool TryReadProtoVarint(byte[] buf, ref int pos, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < buf.Length && shift < 64)
        {
            byte b = buf[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    // --- GOG PRODUCT ID <-> STEAM APPID PERSISTENT MAP ---
    private static Dictionary<string, string> LoadGogToSteamMapStatic()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["1600715263"] = "985890" // Streets of Rage 4 (GOG -> Steam)
        };
        try
        {
            if (File.Exists(GogToSteamMapPath))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(GogToSteamMapPath));
                if (loaded != null)
                {
                    foreach (var kv in loaded)
                        if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                            d[kv.Key.Trim()] = kv.Value.Trim();
                }
            }
        }
        catch { }
        return d;
    }

    public static void RegisterGogToSteamMapping(string gogProductId, string steamAppId)
    {
        if (string.IsNullOrWhiteSpace(gogProductId) || string.IsNullOrWhiteSpace(steamAppId)) return;
        lock (GogMapLock)
        {
            if (_gogToSteamMap.TryGetValue(gogProductId, out var existing) && existing == steamAppId) return;
            _gogToSteamMap[gogProductId.Trim()] = steamAppId.Trim();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(GogToSteamMapPath)!);
                File.WriteAllText(GogToSteamMapPath, JsonSerializer.Serialize(_gogToSteamMap, UccJson.Indented), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    public static string ResolveSteamAppIdForGogId(string gogProductId)
    {
        if (string.IsNullOrWhiteSpace(gogProductId)) return "";
        string clean = gogProductId.Trim().Replace("gog_", "", StringComparison.OrdinalIgnoreCase);
        lock (GogMapLock)
        {
            if (_gogToSteamMap.TryGetValue(clean, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
                return mapped;
        }
        return "";
    }

    // --- GOG GALAXY NATIVE SQLITE DB READER (C:\ProgramData\GOG.com\Galaxy\storage\galaxy-2.0.db) ---
    public static void MergeGogGalaxyDbAchievements(Dictionary<string, EmuAchBucket> map)
    {
        if (!File.Exists(GogGalaxyDbPath)) return;
        try
        {
            using var con = new SqliteConnection($"Data Source={GogGalaxyDbPath};Mode=ReadOnly;Cache=Shared");
            con.Open();
            using var pragma = con.CreateCommand();
            pragma.CommandText = "PRAGMA busy_timeout = 400;";
            pragma.ExecuteNonQuery();

            using var cmd = con.CreateCommand();
            cmd.CommandText = @"
                SELECT ua.gameReleaseKey, ua.apikey, ua.unlockTime,
                       COALESCE(la.name, '') AS achName
                FROM UserAchievements ua
                LEFT JOIN LocalizedAchievements la
                  ON la.gameReleaseKey = ua.gameReleaseKey AND la.apikey = ua.apikey
                WHERE ua.isUnlocked = 1 AND ua.gameReleaseKey LIKE 'gog_%'
                GROUP BY ua.gameReleaseKey, ua.apikey;";

            using var rdr = cmd.ExecuteReader();
            while (rdr.Read())
            {
                string relKey = rdr.IsDBNull(0) ? "" : rdr.GetString(0);
                string apiKey = rdr.IsDBNull(1) ? "" : rdr.GetString(1);
                string unlockRaw = rdr.IsDBNull(2) ? "" : rdr.GetValue(2)?.ToString() ?? "";
                string achName = rdr.IsDBNull(3) ? "" : rdr.GetString(3);
                if (string.IsNullOrWhiteSpace(relKey) || string.IsNullOrWhiteSpace(apiKey)) continue;

                string gogId = relKey.StartsWith("gog_", StringComparison.OrdinalIgnoreCase) ? relKey[4..] : relKey;
                string steamAppId = ResolveSteamAppIdForGogId(gogId);
                string targetAppId = !string.IsNullOrEmpty(steamAppId) ? steamAppId : gogId;
                long ts = 0;
                if (!long.TryParse(unlockRaw, out ts))
                    ts = ParseIsoOrDateToUnix(unlockRaw);

                string matchedKey = ReconcileExternalAchievementKey(targetAppId, apiKey, achName);
                if (!map.TryGetValue(targetAppId, out var bucket))
                {
                    bucket = new EmuAchBucket { Source = "GOG Galaxy" };
                    map[targetAppId] = bucket;
                }
                bucket.Source = "GOG Galaxy";
                bucket.AllKeys.Add(matchedKey);
                if (!bucket.Unlocked.TryGetValue(matchedKey, out var oldTs) || ts > oldTs)
                    bucket.Unlocked[matchedKey] = ts;
            }
        }
        catch { }
    }

    // --- NEMIRTINGAS GALAXY EMU READER (%APPDATA%\NemirtingasGalaxyEmu\**\db_achievements.json & achievements.json) ---
    public static void MergeNemirtingasGalaxyEmuAchievements(Dictionary<string, EmuAchBucket> map, string? singleFilePath = null)
    {
        var files = new List<string>();
        if (!string.IsNullOrWhiteSpace(singleFilePath) && File.Exists(singleFilePath))
        {
            files.Add(singleFilePath);
        }
        else if (Directory.Exists(NemirtingasGalaxyEmuRoot))
        {
            try
            {
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 5 };
                foreach (var fp in Directory.EnumerateFiles(NemirtingasGalaxyEmuRoot, "*achievements.json", opts))
                    files.Add(fp);
            }
            catch { }
        }
        if (files.Count == 0) return;

        foreach (var fp in files)
        {
            try
            {
                string gogId = TryExtractGogProductIdFromPath(fp);
                if (string.IsNullOrEmpty(gogId)) continue;
                string steamAppId = ResolveSteamAppIdForGogId(gogId);
                string targetAppId = !string.IsNullOrEmpty(steamAppId) ? steamAppId : gogId;

                string rawJson;
                using (var fs = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                    rawJson = sr.ReadToEnd();
                if (string.IsNullOrWhiteSpace(rawJson)) continue;

                var node = JsonNode.Parse(rawJson);
                if (node == null) continue;

                long fallbackTs = new DateTimeOffset(File.GetLastWriteTimeUtc(fp)).ToUnixTimeSeconds();
                var parsed = ExtractNgeEntries(node);
                if (parsed.Count == 0) continue;

                if (!map.TryGetValue(targetAppId, out var bucket))
                {
                    bucket = new EmuAchBucket { Source = "GOG Offline Emu" };
                    map[targetAppId] = bucket;
                }

                bool anyUnlocked = false;
                foreach (var (rawKey, displayName, unlocked, ts) in parsed)
                {
                    string matchedKey = ReconcileExternalAchievementKey(targetAppId, rawKey, displayName);
                    bucket.AllKeys.Add(matchedKey);
                    if (unlocked)
                    {
                        anyUnlocked = true;
                        long finalTs = ts > 100000 ? ts : fallbackTs;
                        if (!bucket.Unlocked.TryGetValue(matchedKey, out var oldTs) || finalTs > oldTs)
                            bucket.Unlocked[matchedKey] = finalTs;
                    }
                }
                if (anyUnlocked)
                    bucket.Source = "GOG Offline Emu";
            }
            catch { }
        }
    }

    private static List<(string Key, string DisplayName, bool Unlocked, long UnlockTs)> ExtractNgeEntries(JsonNode node)
    {
        var list = new List<(string, string, bool, long)>();
        if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is not JsonObject o) continue;
                string k = o["api_key"]?.GetValue<string>()
                    ?? o["api_name"]?.GetValue<string>()
                    ?? o["key"]?.GetValue<string>()
                    ?? o["id"]?.GetValue<string>()
                    ?? o["name"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(k)) continue;
                string dn = o["display_name"]?.GetValue<string>() ?? o["title"]?.GetValue<string>() ?? "";
                bool u = ReadJsonBool(o["unlocked"]) || ReadJsonBool(o["earned"]) || ReadJsonBool(o["achieved"]);
                long ts = ReadJsonLong(o["unlock_time"]) is > 0 and var t1 ? t1
                        : ReadJsonLong(o["earned_time"]) is > 0 and var t2 ? t2
                        : ReadJsonLong(o["timestamp"]);
                list.Add((k, dn, u, ts));
            }
            return list;
        }
        if (node is JsonObject obj)
        {
            if (obj["achievements"] is JsonNode inner)
                return ExtractNgeEntries(inner);

            foreach (var kv in obj)
            {
                if (kv.Value is not JsonObject o) continue;
                string k = kv.Key;
                string dn = o["display_name"]?.GetValue<string>() ?? o["name"]?.GetValue<string>() ?? "";
                bool u = ReadJsonBool(o["unlocked"]) || ReadJsonBool(o["earned"]) || ReadJsonBool(o["achieved"]);
                long ts = ReadJsonLong(o["unlock_time"]) is > 0 and var t1 ? t1
                        : ReadJsonLong(o["earned_time"]) is > 0 and var t2 ? t2
                        : ReadJsonLong(o["timestamp"]);
                list.Add((k, dn, u, ts));
            }
        }
        return list;
    }

    private static bool ReadJsonBool(JsonNode? n)
    {
        if (n == null) return false;
        try { if (n.GetValueKind() == JsonValueKind.True) return true; } catch { }
        try { if (n.GetValueKind() == JsonValueKind.Number && n.GetValue<long>() != 0) return true; } catch { }
        try { string s = n.ToString().Trim(); return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase); } catch { return false; }
    }

    private static long ReadJsonLong(JsonNode? n)
    {
        if (n == null) return 0;
        try { if (n.GetValueKind() == JsonValueKind.Number) return n.GetValue<long>(); } catch { }
        return long.TryParse(n.ToString().Trim(), out long v) ? v : 0;
    }

    public static string TryExtractGogProductIdFromPath(string fullPath)
    {
        try
        {
            // NemirtingasGalaxyEmu saves under <root>\<galaxyId>\<productId>\db_achievements.json (or <root>\<productId>\...)
            // ProductId is the innermost numeric directory (usually 9-11 digits, whereas galaxyId is ~17 digits).
            string? dir = Path.GetDirectoryName(fullPath);
            string fallback = "";
            for (int depth = 0; depth < 5 && !string.IsNullOrEmpty(dir); depth++)
            {
                string leaf = Path.GetFileName(dir);
                if (Regex.IsMatch(leaf, @"^\d{6,13}$")) return leaf;
                if (string.IsNullOrEmpty(fallback) && Regex.IsMatch(leaf, @"^\d+$")) fallback = leaf;
                dir = Path.GetDirectoryName(dir);
            }
            return fallback;
        }
        catch { return ""; }
    }

    private static string ReconcileExternalAchievementKey(string steamAppId, string rawKey, string displayName)
    {
        if (string.IsNullOrWhiteSpace(steamAppId)) return rawKey;
        try
        {
            string pubPath = Path.Combine(PublicSchemaCacheDir, $"{steamAppId}.json");
            if (File.Exists(pubPath))
            {
                var items = JsonSerializer.Deserialize<List<PublicSchemaItem>>(File.ReadAllText(pubPath));
                if (items != null && items.Count > 0)
                {
                    var exact = items.FirstOrDefault(x => x.ApiName.Equals(rawKey, StringComparison.OrdinalIgnoreCase));
                    if (exact != null) return exact.ApiName;

                    // Handle numeric GOG keys like "ach_010" or "ACH_10" matching Steam "10"
                    var mNum = Regex.Match(rawKey, @"^(?:ach_?|trophy_?)0*(\d+)$", RegexOptions.IgnoreCase);
                    if (mNum.Success)
                    {
                        var byNum = items.FirstOrDefault(x => x.ApiName.Equals(mNum.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
                        if (byNum != null) return byNum.ApiName;
                    }

                    // Match by normalized display name
                    if (!string.IsNullOrWhiteSpace(displayName))
                    {
                        string normDn = NormalizeName(displayName);
                        var byTitle = items.FirstOrDefault(x => NormalizeName(x.Name) == normDn);
                        if (byTitle != null) return byTitle.ApiName;
                    }
                    string normRaw = NormalizeName(rawKey);
                    var byKeyTitle = items.FirstOrDefault(x => NormalizeName(x.Name) == normRaw);
                    if (byKeyTitle != null) return byKeyTitle.ApiName;
                }
            }
        }
        catch { }
        return rawKey;
    }

    // =========================================================================
    // 3b. 1-CLICK REVERSIBLE OFFLINE GOG ACHIEVEMENTS ENABLER (NemirtingasGalaxyEmu)
    // =========================================================================
    public sealed record GogOfflineStatusDto(
        bool IsGogGame,
        bool HasGalaxyDll,
        string GogProductId,
        string GalaxyDllPath,
        string DllArch,
        bool Enabled,
        bool EmuAvailable,
        bool Compatible,
        string Message
    );

    public static string? FindNemirtingasGalaxyEmuDll(bool is64Bit)
    {
        string rel = is64Bit ? @"x64\Galaxy64.dll" : @"x86\Galaxy.dll";
        string[] candidates =
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\utils\NemirtingasGalaxyEmu", rel),
            Path.Combine(AppContext.BaseDirectory, @"tools\NemirtingasGalaxyEmu", rel),
            Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tools\NemirtingasGalaxyEmu", rel),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"UCC\NemirtingasGalaxyEmu", rel)
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public static (string ProductId, string GameName) ReadGogInfoFromDir(string gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return ("", "");
        try
        {
            var infos = Directory.EnumerateFiles(gameDir, "goggame-*.info", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).ToList();
            string bestId = "", bestName = "";
            foreach (var fp in infos)
            {
                try
                {
                    var node = JsonNode.Parse(File.ReadAllText(fp));
                    string gid = node?["gameId"]?.ToString()?.Trim() ?? "";
                    string rootGid = node?["rootGameId"]?.ToString()?.Trim() ?? "";
                    string name = node?["name"]?.ToString()?.Trim() ?? "";
                    if (!Regex.IsMatch(gid, @"^\d+$")) continue;
                    // Prefer the root base-game goggame-*.info over DLC .info files!
                    if (string.IsNullOrEmpty(bestId) || string.Equals(gid, rootGid, StringComparison.OrdinalIgnoreCase))
                    {
                        bestId = gid;
                        bestName = name;
                        if (string.Equals(gid, rootGid, StringComparison.OrdinalIgnoreCase)) break;
                    }
                }
                catch { }
            }
            return (bestId, bestName);
        }
        catch { return ("", ""); }
    }

    public static GogOfflineStatusDto InspectGogOfflineStatus(string? gameDir, string? gameName = null, string? steamAppId = null)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new GogOfflineStatusDto(false, false, "", "", "", false, false, false, "");

        // Strictly require a genuine standalone GOG build (goggame-*.info present AND NOT inside a Steam library!)
        string normDir = Path.GetFullPath(gameDir);
        if (normDir.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase))
            return new GogOfflineStatusDto(false, false, "", "", "", false, false, false, "");

        var (gogId, _) = ReadGogInfoFromDir(gameDir);
        if (string.IsNullOrEmpty(gogId))
            return new GogOfflineStatusDto(false, false, "", "", "", false, false, false, "");

        string? dllPath = null;
        bool is64 = true;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
            // If this install actually uses Steamworks (steam_api64.dll/steam_api.dll), skip GOG DLL swap
            if (Directory.EnumerateFiles(gameDir, "steam_api*.dll", opts).Any())
                return new GogOfflineStatusDto(false, false, "", "", "", false, false, false, "");

            dllPath = Directory.EnumerateFiles(gameDir, "Galaxy64.dll", opts).FirstOrDefault();
            if (string.IsNullOrEmpty(dllPath))
            {
                dllPath = Directory.EnumerateFiles(gameDir, "Galaxy.dll", opts).FirstOrDefault();
                if (!string.IsNullOrEmpty(dllPath)) is64 = false;
            }
        }
        catch { }

        bool isGog = !string.IsNullOrEmpty(gogId);
        if (!isGog)
            return new GogOfflineStatusDto(false, false, "", "", "", false, false, false, "");

        if (string.IsNullOrEmpty(dllPath))
            return new GogOfflineStatusDto(true, false, gogId, "", "", false, false, false, "Standalone GOG game (no Galaxy64.dll/Galaxy.dll — game does not use GOG Galaxy achievement SDK).");

        string dllDir = Path.GetDirectoryName(dllPath)!;
        string backupPath = dllPath + ".ucc_orig";
        string cfgPath = Path.Combine(dllDir, "ngalaxye_settings", "NemirtingasGalaxyEmu.json");
        bool enabled = File.Exists(backupPath) && File.Exists(cfgPath);

        string? emuDll = FindNemirtingasGalaxyEmuDll(is64);
        bool emuAvailable = !string.IsNullOrEmpty(emuDll);
        bool compatible = enabled || (emuAvailable && VerifyGogEmuPeCompatibility(dllDir, Path.GetFileName(dllPath), emuDll!));

        string msg = enabled
            ? $"Offline GOG Achievements ACTIVE (NemirtingasGalaxyEmu • Product {gogId}) — saves locally & triggers live UCC trophy popups."
            : !emuAvailable
                ? "Standalone GOG build detected, but NemirtingasGalaxyEmu DLL was not found (install Nucleus Co-Op or place Galaxy64.dll under tools\\NemirtingasGalaxyEmu)."
                : !compatible
                    ? "Standalone GOG build detected, but this game imports newer Galaxy64.dll exports not present in the local NemirtingasGalaxyEmu build (skipped for safety)."
                    : $"Standalone offline GOG build detected (Product {gogId}) — official Galaxy64.dll discards offline achievements. Click Enable to track all achievements locally & pop live trophies (1-click reversible).";

        return new GogOfflineStatusDto(true, true, gogId, dllPath, is64 ? "x64" : "x86", enabled, emuAvailable, compatible, msg);
    }

    public async Task<object> EnableOfflineGogAchievementsAsync(string gameDir, string? gameName = null, string? steamAppId = null, string? username = null)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = "Game directory not found." };

        var st = InspectGogOfflineStatus(gameDir, gameName, steamAppId);
        if (!st.HasGalaxyDll || string.IsNullOrEmpty(st.GalaxyDllPath))
            return new { ok = false, message = "No Galaxy64.dll or Galaxy.dll found in this game folder." };
        if (!st.EmuAvailable)
            return new { ok = false, message = st.Message };
        if (!st.Compatible)
            return new { ok = false, message = st.Message };

        if (IsAnyProcessRunningInDir(gameDir, out string runningExe))
            return new { ok = false, message = $"Close '{runningExe}' first before switching Galaxy64.dll." };

        bool is64 = st.DllArch == "x64";
        string emuDll = FindNemirtingasGalaxyEmuDll(is64)!;
        string targetDll = st.GalaxyDllPath;
        string backupDll = targetDll + ".ucc_orig";
        string dllDir = Path.GetDirectoryName(targetDll)!;

        // Read original Galaxy64.dll version BEFORE replacing (or from .ucc_orig if re-applying)
        string versionSource = File.Exists(backupDll) ? backupDll : targetDll;
        string apiVersion = "1.144.1.0";
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(versionSource);
            if (!string.IsNullOrWhiteSpace(fvi.FileVersion))
                apiVersion = fvi.FileVersion.Replace(',', '.').Replace(" ", "").Trim();
        }
        catch { }

        // Resolve GOG productId (must be a positive 64-bit integer for NemirtingasGalaxyEmu)
        long productIdNum = 0;
        if (!string.IsNullOrWhiteSpace(st.GogProductId))
            long.TryParse(st.GogProductId, out productIdNum);
        if (productIdNum <= 0)
            productIdNum = Math.Abs((long)(gameName ?? Path.GetFileName(gameDir)).GetHashCode()) + 1000000000L;

        // Backup original DLL cleanly (NEVER overwrite an existing .ucc_orig!)
        if (!File.Exists(backupDll))
            File.Copy(targetDll, backupDll, overwrite: false);

        File.Copy(emuDll, targetDll, overwrite: true);

        // Write ngalaxye_settings\NemirtingasGalaxyEmu.json next to Galaxy64.dll
        string settingsDir = Path.Combine(dllDir, "ngalaxye_settings");
        Directory.CreateDirectory(settingsDir);
        string safeUser = string.IsNullOrWhiteSpace(username) ? "Player" : username.Trim();
        var cfgObj = new Dictionary<string, object>
        {
            ["api_version"] = apiVersion,
            ["enable_lan"] = true,
            ["enable_overlay"] = false,
            ["galaxyid"] = 14549624462898294L,
            ["language"] = "english",
            ["log_level"] = "OFF",
            ["productid"] = productIdNum,
            ["savepath"] = "appdata",
            ["unlock_dlcs"] = true,
            ["username"] = safeUser
        };
        File.WriteAllText(
            Path.Combine(settingsDir, "NemirtingasGalaxyEmu.json"),
            JsonSerializer.Serialize(cfgObj, UccJson.Indented),
            new UTF8Encoding(false));

        // Ensure %APPDATA%\NemirtingasGalaxyEmu root exists so FileSystemWatcher can attach immediately
        Directory.CreateDirectory(NemirtingasGalaxyEmuRoot);

        // Link GOG productId -> Steam AppID and prewarm schema so trophy popups have full titles & icons!
        string resolvedSteam = ResolveAppId(steamAppId, gameName, gameDir);
        if (string.IsNullOrEmpty(resolvedSteam) && !string.IsNullOrWhiteSpace(gameName))
            resolvedSteam = await ResolveOrLookupSteamAppIdByTitleAsync(gameName);
        if (!string.IsNullOrEmpty(resolvedSteam))
        {
            RegisterGogToSteamMapping(productIdNum.ToString(), resolvedSteam);
            await EnsurePublicSchemaAsync(resolvedSteam, false);
        }

        InvalidateCaches();
        _runner.Log("GOG Achievements", $"Enabled offline GOG achievements (NemirtingasGalaxyEmu v{apiVersion}, Product {productIdNum}) for {gameName ?? Path.GetFileName(gameDir)} (backup: {Path.GetFileName(backupDll)}).");
        return new
        {
            ok = true,
            gogProductId = productIdNum.ToString(),
            steamAppId = resolvedSteam,
            apiVersion,
            backupPath = backupDll,
            status = InspectGogOfflineStatus(gameDir, gameName, resolvedSteam),
            message = $"Enabled Offline GOG Achievements for {gameName ?? Path.GetFileName(gameDir)} (Product {productIdNum}, API {apiVersion})! Original {Path.GetFileName(targetDll)} backed up to .ucc_orig."
        };
    }

    public object DisableOfflineGogAchievements(string gameDir, string? gameName = null)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = "Game directory not found." };

        var st = InspectGogOfflineStatus(gameDir, gameName);
        if (string.IsNullOrEmpty(st.GalaxyDllPath))
            return new { ok = false, message = "No Galaxy DLL found in this game folder." };

        if (IsAnyProcessRunningInDir(gameDir, out string runningExe))
            return new { ok = false, message = $"Close '{runningExe}' first before restoring original Galaxy DLL." };

        string targetDll = st.GalaxyDllPath;
        string backupDll = targetDll + ".ucc_orig";
        if (!File.Exists(backupDll))
            return new { ok = false, message = "Original Galaxy DLL backup (.ucc_orig) not found." };

        File.Copy(backupDll, targetDll, overwrite: true);
        File.Delete(backupDll);
        string cfgPath = Path.Combine(Path.GetDirectoryName(targetDll)!, "ngalaxye_settings", "NemirtingasGalaxyEmu.json");
        if (File.Exists(cfgPath)) try { File.Delete(cfgPath); } catch { }

        InvalidateCaches();
        _runner.Log("GOG Achievements", $"Restored original {Path.GetFileName(targetDll)} for {gameName ?? Path.GetFileName(gameDir)}.");
        return new
        {
            ok = true,
            status = InspectGogOfflineStatus(gameDir, gameName),
            message = $"Restored original {Path.GetFileName(targetDll)} for {gameName ?? Path.GetFileName(gameDir)} (previously earned achievements remain safe in AppData)."
        };
    }

    public async Task<object> EnableOfflineGogAchievementsBatchAsync(IEnumerable<(string Name, string Dir, string AppId)> games, string? username = null)
    {
        int enabledCount = 0, alreadyCount = 0, skippedCount = 0;
        var details = new List<object>();

        foreach (var (name, dir, aid) in games)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            var st = InspectGogOfflineStatus(dir, name, aid);
            if (!st.HasGalaxyDll) continue;
            if (st.Enabled)
            {
                alreadyCount++;
                details.Add(new { name, status = "already_enabled", gogProductId = st.GogProductId });
                continue;
            }
            if (!st.Compatible)
            {
                skippedCount++;
                details.Add(new { name, status = "skipped_incompatible", reason = st.Message });
                continue;
            }
            var res = await EnableOfflineGogAchievementsAsync(dir, name, aid, username);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(res));
            bool ok = doc.RootElement.TryGetProperty("ok", out var o) && o.GetBoolean();
            string msg = doc.RootElement.TryGetProperty("message", out var m) ? (m.GetString() ?? "") : "";
            if (ok) enabledCount++; else skippedCount++;
            details.Add(new { name, status = ok ? "enabled" : "skipped", message = msg, gogProductId = st.GogProductId });
        }

        return new
        {
            ok = true,
            enabledCount,
            alreadyCount,
            skippedCount,
            details,
            message = $"Offline GOG Achievements batch complete: {enabledCount} newly enabled, {alreadyCount} already active, {skippedCount} skipped."
        };
    }

    public object DisableOfflineGogAchievementsBatch(IEnumerable<(string Name, string Dir)> games)
    {
        int restoredCount = 0, skippedCount = 0;
        foreach (var (name, dir) in games)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            var res = DisableOfflineGogAchievements(dir, name);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(res));
            if (doc.RootElement.TryGetProperty("ok", out var o) && o.GetBoolean()) restoredCount++;
            else skippedCount++;
        }
        return new { ok = true, restoredCount, skippedCount, message = $"Restored original GOG Galaxy DLLs on {restoredCount} game(s) ({skippedCount} untouched)." };
    }

    private static bool IsAnyProcessRunningInDir(string dir, out string exeName)
    {
        exeName = "";
        string prefix = Path.GetFullPath(dir).TrimEnd('\\', '/') + "\\";
        var allProcs = Process.GetProcesses();
        try
        {
            foreach (var p in allProcs)
            {
                try
                {
                    string? fn = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(fn) && fn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        exeName = Path.GetFileName(fn);
                        return true;
                    }
                }
                catch { }
            }
        }
        finally
        {
            foreach (var p in allProcs) { try { p.Dispose(); } catch { } }
        }
        return false;
    }

    // Native C# PE Import/Export Verifier: ensures 100% of a game's imports from Galaxy64.dll/Galaxy.dll exist in NemirtingasGalaxyEmu!
    private static bool VerifyGogEmuPeCompatibility(string dllDir, string galaxyDllName, string emuDllPath)
    {
        try
        {
            var emuExports = ReadPeExportNames(emuDllPath);
            if (emuExports.Count == 0) return false;
            var needed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pe in Directory.EnumerateFiles(dllDir, "*.*", SearchOption.TopDirectoryOnly)
                .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            {
                if (Path.GetFileName(pe).Equals(galaxyDllName, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var sym in ReadPeImportsForDll(pe, galaxyDllName))
                    needed.Add(sym);
            }
            if (needed.Count == 0) return true; // Dynamically loaded via LoadLibrary/GetProcAddress
            return needed.All(emuExports.Contains);
        }
        catch { return false; }
    }

    private static HashSet<string> ReadPeExportNames(string pePath)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        byte[] b = File.ReadAllBytes(pePath);
        if (b.Length < 0x100 || b[0] != 'M' || b[1] != 'Z') return names;
        int peOff = BitConverter.ToInt32(b, 0x3C);
        if (peOff <= 0 || peOff + 26 > b.Length) return names;
        ushort magic = BitConverter.ToUInt16(b, peOff + 24);
        bool is64 = magic == 0x20B;
        int optOff = peOff + 24;
        int numSec = BitConverter.ToUInt16(b, peOff + 6);
        int optSize = BitConverter.ToUInt16(b, peOff + 20);
        var secs = ParsePeSections(b, optOff + optSize, numSec);
        int ddOff = optOff + (is64 ? 112 : 96);
        uint expRva = BitConverter.ToUInt32(b, ddOff);
        if (expRva == 0) return names;
        int eo = RvaToOff(secs, expRva);
        if (eo < 0 || eo + 36 > b.Length) return names;
        uint numNames = BitConverter.ToUInt32(b, eo + 24);
        uint namesRva = BitConverter.ToUInt32(b, eo + 32);
        int no = RvaToOff(secs, namesRva);
        if (no < 0) return names;
        for (uint i = 0; i < numNames && no + (int)(i * 4) + 4 <= b.Length; i++)
        {
            uint nrva = BitConverter.ToUInt32(b, no + (int)(i * 4));
            int noff = RvaToOff(secs, nrva);
            if (noff < 0) continue;
            int end = Array.IndexOf(b, (byte)0, noff);
            if (end > noff) names.Add(Encoding.ASCII.GetString(b, noff, end - noff));
        }
        return names;
    }

    private static List<string> ReadPeImportsForDll(string pePath, string targetDll)
    {
        var res = new List<string>();
        try
        {
            byte[] b = File.ReadAllBytes(pePath);
            if (b.Length < 0x100 || b[0] != 'M' || b[1] != 'Z') return res;
            int peOff = BitConverter.ToInt32(b, 0x3C);
            if (peOff <= 0 || peOff + 26 > b.Length) return res;
            ushort magic = BitConverter.ToUInt16(b, peOff + 24);
            bool is64 = magic == 0x20B;
            int optOff = peOff + 24;
            int numSec = BitConverter.ToUInt16(b, peOff + 6);
            int optSize = BitConverter.ToUInt16(b, peOff + 20);
            var secs = ParsePeSections(b, optOff + optSize, numSec);
            int ddOff = optOff + (is64 ? 112 : 96);
            uint impRva = BitConverter.ToUInt32(b, ddOff + 8);
            if (impRva == 0) return res;
            int io = RvaToOff(secs, impRva);
            if (io < 0) return res;
            while (io + 20 <= b.Length)
            {
                uint origThunk = BitConverter.ToUInt32(b, io);
                uint nameRva = BitConverter.ToUInt32(b, io + 12);
                uint firstThunk = BitConverter.ToUInt32(b, io + 16);
                io += 20;
                if (nameRva == 0) break;
                int no = RvaToOff(secs, nameRva);
                if (no < 0) continue;
                int end = Array.IndexOf(b, (byte)0, no);
                if (end <= no) continue;
                string dllName = Encoding.ASCII.GetString(b, no, end - no);
                if (!dllName.Equals(targetDll, StringComparison.OrdinalIgnoreCase)) continue;
                uint thunkRva = origThunk != 0 ? origThunk : firstThunk;
                int to = RvaToOff(secs, thunkRva);
                if (to < 0) continue;
                while (to + (is64 ? 8 : 4) <= b.Length)
                {
                    ulong val = is64 ? BitConverter.ToUInt64(b, to) : BitConverter.ToUInt32(b, to);
                    to += is64 ? 8 : 4;
                    if (val == 0) break;
                    if (is64 ? (val & (1UL << 63)) != 0 : (val & (1UL << 31)) != 0) continue;
                    int ho = RvaToOff(secs, (uint)(val & 0x7FFFFFFF));
                    if (ho < 0 || ho + 3 >= b.Length) continue;
                    int fnEnd = Array.IndexOf(b, (byte)0, ho + 2);
                    if (fnEnd > ho + 2) res.Add(Encoding.ASCII.GetString(b, ho + 2, fnEnd - (ho + 2)));
                }
            }
        }
        catch { }
        return res;
    }

    private static List<(uint VAddr, uint Size, uint RawPtr)> ParsePeSections(byte[] b, int secOff, int numSec)
    {
        var secs = new List<(uint, uint, uint)>(numSec);
        for (int i = 0; i < numSec && secOff + i * 40 + 24 <= b.Length; i++)
        {
            int so = secOff + i * 40;
            uint vsize = BitConverter.ToUInt32(b, so + 8);
            uint vaddr = BitConverter.ToUInt32(b, so + 12);
            uint rsize = BitConverter.ToUInt32(b, so + 16);
            uint rptr = BitConverter.ToUInt32(b, so + 20);
            secs.Add((vaddr, Math.Max(vsize, rsize), rptr));
        }
        return secs;
    }

    private static int RvaToOff(List<(uint VAddr, uint Size, uint RawPtr)> secs, uint rva)
    {
        foreach (var (va, sz, rp) in secs)
            if (rva >= va && rva < va + sz) return (int)(rp + (rva - va));
        return -1;
    }

    // --- SMARTSTEAMEMU stats.bin CRC32 PARSER (24-byte entries: crc32, val, unixTs, pad, flags, achieved) ---
    public static void MergeSmartSteamEmuStats(Dictionary<string, EmuAchBucket> map)
    {
        if (!Directory.Exists(SmartSteamEmuRoot)) return;
        try
        {
            foreach (var appDir in Directory.EnumerateDirectories(SmartSteamEmuRoot))
            {
                string aid = Path.GetFileName(appDir);
                if (!Regex.IsMatch(aid, @"^\d+$")) continue;
                string binPath = Path.Combine(appDir, "stats.bin");
                if (!File.Exists(binPath)) continue;

                byte[] raw;
                try
                {
                    using var fs = new FileStream(binPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    raw = new byte[fs.Length];
                    fs.ReadExactly(raw);
                }
                catch { continue; }
                if (raw.Length < 28) continue;

                uint count = BitConverter.ToUInt32(raw, 0);
                if (count == 0 || count > 2000) continue;

                var byCrc = new Dictionary<uint, long>();
                for (int i = 0; i < count; i++)
                {
                    int off = 4 + i * 24;
                    if (off + 24 > raw.Length) break;
                    uint crc = BitConverter.ToUInt32(raw, off);
                    uint ts = BitConverter.ToUInt32(raw, off + 8);
                    uint achieved = BitConverter.ToUInt32(raw, off + 20);
                    if (achieved == 1) byCrc[crc] = ts;
                }
                if (byCrc.Count == 0) continue;

                // Resolve CRC32 against cached Public Steam SSR schema or local Steam BVDF schema
                var apiNames = LoadAllApiNamesForApp(aid);
                if (apiNames.Count == 0) continue;

                if (!map.TryGetValue(aid, out var bucket))
                {
                    bucket = new EmuAchBucket { Source = "SmartSteamEmu" };
                    map[aid] = bucket;
                }
                foreach (var api in apiNames)
                {
                    uint c1 = ComputeCrc32(Encoding.ASCII.GetBytes(api));
                    uint c2 = ComputeCrc32(Encoding.ASCII.GetBytes(api.ToLowerInvariant()));
                    long ts = 0;
                    if (byCrc.TryGetValue(c1, out ts) || byCrc.TryGetValue(c2, out ts))
                    {
                        bucket.AllKeys.Add(api);
                        bucket.Unlocked[api] = ts;
                        bucket.Source = "SmartSteamEmu";
                    }
                }
            }
        }
        catch { }
    }

    // --- FLT (%APPDATA%\FLT\<appId>\stats\<statName>) 4-BYTE INT32 STAT READER ---
    public static void MergeFltStats(Dictionary<string, EmuAchBucket> map)
    {
        if (!Directory.Exists(FltRoot)) return;
        try
        {
            foreach (var appDir in Directory.EnumerateDirectories(FltRoot))
            {
                string aid = Path.GetFileName(appDir);
                if (!Regex.IsMatch(aid, @"^\d+$")) continue;
                string statsDir = Path.Combine(appDir, "stats");
                if (!Directory.Exists(statsDir)) continue;

                var statVals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var sf in Directory.EnumerateFiles(statsDir))
                {
                    try
                    {
                        byte[] b = File.ReadAllBytes(sf);
                        if (b.Length == 4)
                        {
                            int val = BitConverter.ToInt32(b, 0);
                            if (val > 0) statVals[Path.GetFileName(sf)] = val;
                        }
                    }
                    catch { }
                }
                if (statVals.Count == 0) continue;

                if (!map.TryGetValue(aid, out var bucket))
                {
                    bucket = new EmuAchBucket { Source = "FLT Stats" };
                    map[aid] = bucket;
                }
                else if (bucket.Unlocked.Count == 0) bucket.Source = "FLT Stats";

                var apiNames = LoadAllApiNamesForApp(aid);
                foreach (var kv in statVals)
                {
                    string stem = Regex.Replace(kv.Key, @"_stat$", "", RegexOptions.IgnoreCase);
                    string? matchedApi = apiNames.FirstOrDefault(a =>
                        a.Equals(kv.Key, StringComparison.OrdinalIgnoreCase) ||
                        a.Equals(stem, StringComparison.OrdinalIgnoreCase) ||
                        NormalizeName(a) == NormalizeName(stem));
                    if (matchedApi != null)
                        bucket.Progress[matchedApi] = $"{kv.Value} (stat)";
                }
            }
        }
        catch { }
    }

    // --- SKIDROW (Documents\SKIDROW\<appId>\achieve.dat & achiev.ini) ---
    public static void MergeSkidrowAchievements(Dictionary<string, EmuAchBucket> map, string? singleFilePath = null)
    {
        var files = new List<string>();
        if (!string.IsNullOrWhiteSpace(singleFilePath) && File.Exists(singleFilePath))
        {
            files.Add(singleFilePath);
        }
        else if (Directory.Exists(SkidrowDocsRoot))
        {
            try
            {
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
                foreach (var f in Directory.EnumerateFiles(SkidrowDocsRoot, "achieve.dat", opts)) files.Add(f);
                foreach (var f in Directory.EnumerateFiles(SkidrowDocsRoot, "achiev.ini", opts)) files.Add(f);
            }
            catch { }
        }
        foreach (var fp in files)
        {
            string aid = TryExtractAppIdFromPath(fp);
            if (string.IsNullOrEmpty(aid)) continue;
            if (Path.GetFileName(fp).Equals("achiev.ini", StringComparison.OrdinalIgnoreCase))
            {
                ParseIniAchievements(fp, aid, "SKIDROW", map);
                continue;
            }
            try
            {
                string raw;
                using (var fs = new FileStream(fp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                    raw = sr.ReadToEnd();
                if (string.IsNullOrWhiteSpace(raw)) continue;

                long fallbackTs = new DateTimeOffset(File.GetLastWriteTimeUtc(fp)).ToUnixTimeSeconds();
                if (!map.TryGetValue(aid, out var bucket))
                {
                    bucket = new EmuAchBucket { Source = "SKIDROW" };
                    map[aid] = bucket;
                }
                bool inData = false;
                foreach (var lineRaw in raw.Split('\n'))
                {
                    string line = lineRaw.Trim();
                    if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
                    if (line.StartsWith('[') && line.EndsWith(']'))
                    {
                        inData = line.Equals("[ACHIEVE_DATA]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    if (!inData) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line[..eq].Trim();
                    string v = line[(eq + 1)..].Trim();
                    if (string.IsNullOrWhiteSpace(k)) continue;
                    bucket.AllKeys.Add(k);
                    if (long.TryParse(v, out long num) && num > 0)
                    {
                        long ts = num > 100000000 ? num : fallbackTs;
                        if (!bucket.Unlocked.TryGetValue(k, out var old) || ts > old)
                            bucket.Unlocked[k] = ts;
                        bucket.Source = "SKIDROW";
                    }
                    else if (v.Equals("true", StringComparison.OrdinalIgnoreCase))
                    {
                        bucket.Unlocked.TryAdd(k, fallbackTs);
                        bucket.Source = "SKIDROW";
                    }
                }
            }
            catch { }
        }
    }

    // --- TENOKE (<GameDir>\SteamData\user_stats.ini) & ALI213/DOGE (<GameDir>\Profile\*\Achievements.ini) ---
    public static void RegisterKnownGameDir(string? gameDir, string? appId)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return;
        string norm = gameDir.TrimEnd('\\', '/');
        if (!string.IsNullOrWhiteSpace(appId) && Regex.IsMatch(appId.Trim(), @"^\d+$"))
            KnownGameDirToAppId[norm] = appId.Trim();
        else
            KnownGameDirToAppId.TryAdd(norm, "");
    }

    public static List<string> GetConfiguredGameVaultRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prof = PcProfileManager.Current;
        if (!string.IsNullOrWhiteSpace(prof.PrimaryGameVault) && Directory.Exists(prof.PrimaryGameVault))
            roots.Add(prof.PrimaryGameVault.TrimEnd('\\'));
        if (prof.ExtraGameVaults != null)
        {
            foreach (var v in prof.ExtraGameVaults)
                if (!string.IsNullOrWhiteSpace(v) && Directory.Exists(v))
                    roots.Add(v.TrimEnd('\\'));
        }
        try
        {
            foreach (var drv in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string r = drv.RootDirectory.FullName;
                foreach (var sub in new[] { "Games", "Spiele", "GOG Games" })
                {
                    string cand = Path.Combine(r, sub);
                    if (Directory.Exists(cand)) roots.Add(cand.TrimEnd('\\'));
                }
            }
        }
        catch { }
        return roots.ToList();
    }

    public static string TryResolveAppIdForLocalStatsFile(string statsFilePath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(statsFilePath);
            // Walk up to 4 levels to find tenoke.ini / steam_appid.txt / steam_api.ini / doge.ini
            for (int depth = 0; depth < 5 && !string.IsNullOrEmpty(dir); depth++)
            {
                string norm = dir.TrimEnd('\\', '/');
                if (KnownGameDirToAppId.TryGetValue(norm, out var knownId) && !string.IsNullOrEmpty(knownId))
                    return knownId;

                string found = ScanDirForSteamAppId(norm);
                if (!string.IsNullOrEmpty(found))
                {
                    KnownGameDirToAppId[norm] = found;
                    return found;
                }
                dir = Path.GetDirectoryName(dir);
            }
        }
        catch { }
        return "";
    }

    public static List<(string FilePath, string Kind, string AppId)> GetLocalGameAchievementFiles(bool forceRescan = false)
    {
        lock (LocalFolderScanLock)
        {
            if (!forceRescan && _cachedLocalAchFiles.Count > 0 && (DateTime.UtcNow - _localGameFolderScanUtc).TotalMinutes < 5)
                return _cachedLocalAchFiles.ToList();

            var found = new List<(string FilePath, string Kind, string AppId)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void ScanGameRoot(string gameFolder, string knownAppId)
            {
                try
                {
                    // Check direct & nested SteamData\user_stats.ini (TENOKE) up to depth 3 inside each game folder
                    var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 };
                    foreach (var sd in Directory.EnumerateDirectories(gameFolder, "SteamData", opts))
                    {
                        string us = Path.Combine(sd, "user_stats.ini");
                        if (File.Exists(us) && seen.Add(us))
                        {
                            string aid = !string.IsNullOrEmpty(knownAppId) ? knownAppId : TryResolveAppIdForLocalStatsFile(us);
                            if (!string.IsNullOrEmpty(aid)) found.Add((us, "tenoke", aid));
                        }
                    }
                    // Check ALI213 / DOGE / SteamUnlocked local Profile\*\Achievements.ini
                    foreach (var pd in Directory.EnumerateDirectories(gameFolder, "Profile", opts))
                    {
                        foreach (var ai in Directory.EnumerateFiles(pd, "Achievements.ini", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 2 }))
                        {
                            if (seen.Add(ai))
                            {
                                string aid = !string.IsNullOrEmpty(knownAppId) ? knownAppId : TryResolveAppIdForLocalStatsFile(ai);
                                if (!string.IsNullOrEmpty(aid)) found.Add((ai, "ali213", aid));
                            }
                        }
                    }
                }
                catch { }
            }

            foreach (var kv in KnownGameDirToAppId)
                if (Directory.Exists(kv.Key)) ScanGameRoot(kv.Key, kv.Value);

            foreach (var vault in GetConfiguredGameVaultRoots())
            {
                try
                {
                    foreach (var gameSub in Directory.EnumerateDirectories(vault))
                        ScanGameRoot(gameSub, "");
                }
                catch { }
            }

            _cachedLocalAchFiles = found;
            _localGameFolderScanUtc = DateTime.UtcNow;
            return found.ToList();
        }
    }

    public static void MergeLocalGameFolderAchievements(Dictionary<string, EmuAchBucket> map, string? singleFilePath = null, string? knownAppId = null)
    {
        if (!string.IsNullOrWhiteSpace(singleFilePath) && File.Exists(singleFilePath))
        {
            string aid = !string.IsNullOrWhiteSpace(knownAppId) ? knownAppId : TryResolveAppIdForLocalStatsFile(singleFilePath);
            if (string.IsNullOrEmpty(aid)) return;
            string fn = Path.GetFileName(singleFilePath);
            if (fn.Equals("user_stats.ini", StringComparison.OrdinalIgnoreCase))
                ParseTenokeUserStatsIni(singleFilePath, aid, map);
            else
                ParseIniAchievements(singleFilePath, aid, "Local SteamEmu", map);
            return;
        }

        foreach (var (fp, kind, aid) in GetLocalGameAchievementFiles(false))
        {
            if (kind == "tenoke") ParseTenokeUserStatsIni(fp, aid, map);
            else ParseIniAchievements(fp, aid, "Local SteamEmu", map);
        }
    }

    public static void ParseTenokeUserStatsIni(string path, string appId, Dictionary<string, EmuAchBucket> map)
    {
        try
        {
            string raw;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
                raw = sr.ReadToEnd();
            if (string.IsNullOrWhiteSpace(raw)) return;

            long fallbackTs = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeSeconds();
            var rxAch = new Regex("^\"([^\"]+)\"\\s*=\\s*\\{([^}]*)\\}", RegexOptions.Compiled);
            var rxUnl = new Regex(@"unlocked\s*=\s*(true|1)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
            var rxTime = new Regex(@"time\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

            string section = "";
            var unlockedList = new List<(string Key, long Ts)>();
            var allKeys = new List<string>();
            foreach (var rawLine in raw.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    section = line[1..^1].Trim();
                    continue;
                }
                if (!section.Equals("ACHIEVEMENTS", StringComparison.OrdinalIgnoreCase)) continue;
                var m = rxAch.Match(line);
                if (!m.Success) continue;
                string apiKey = m.Groups[1].Value.Trim();
                string body = m.Groups[2].Value;
                if (string.IsNullOrEmpty(apiKey)) continue;
                allKeys.Add(apiKey);
                if (rxUnl.IsMatch(body))
                {
                    var tm = rxTime.Match(body);
                    long ts = tm.Success && long.TryParse(tm.Groups[1].Value, out long parsedTs) && parsedTs > 100000 ? parsedTs : fallbackTs;
                    unlockedList.Add((apiKey, ts));
                }
            }
            if (allKeys.Count == 0 && unlockedList.Count == 0) return;

            if (!map.TryGetValue(appId, out var bucket))
            {
                bucket = new EmuAchBucket { Source = "TENOKE" };
                map[appId] = bucket;
            }
            foreach (var k in allKeys)
                bucket.AllKeys.Add(ReconcileExternalAchievementKey(appId, k, ""));
            foreach (var (k, ts) in unlockedList)
            {
                string matched = ReconcileExternalAchievementKey(appId, k, "");
                bucket.AllKeys.Add(matched);
                if (!bucket.Unlocked.TryGetValue(matched, out var old) || ts > old)
                    bucket.Unlocked[matched] = ts;
                bucket.Source = "TENOKE";
            }
        }
        catch { }
    }

    // --- 1-CLICK NEMIRTINGAS GALAXY EMU INSTALLER / UPDATER (FOR FRIENDS' PCs WITHOUT NUCLEUS CO-OP!) ---
    public async Task<object> InstallNemirtingasGalaxyEmuAsync()
    {
        string targetRoot = Path.Combine(AppContext.BaseDirectory, @"tools\NemirtingasGalaxyEmu");
        try { Directory.CreateDirectory(targetRoot); }
        catch
        {
            targetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"UCC\NemirtingasGalaxyEmu");
            Directory.CreateDirectory(targetRoot);
        }
        string target64 = Path.Combine(targetRoot, @"x64\Galaxy64.dll");
        string target86 = Path.Combine(targetRoot, @"x86\Galaxy.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(target64)!);
        Directory.CreateDirectory(Path.GetDirectoryName(target86)!);

        // Fast Path A: Copy directly from local NucleusCoop if already installed on this PC
        string nuc64 = Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\utils\NemirtingasGalaxyEmu\x64\Galaxy64.dll");
        string nuc86 = Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\utils\NemirtingasGalaxyEmu\x86\Galaxy.dll");
        if (File.Exists(nuc64))
        {
            File.Copy(nuc64, target64, overwrite: true);
            if (File.Exists(nuc86)) File.Copy(nuc86, target86, overwrite: true);
            _runner.Log("GOG Achievements", $"Installed NemirtingasGalaxyEmu (x64 + x86) into {targetRoot} from local NucleusCoop.");
            return new { ok = true, installedDir = targetRoot, source = "local_nucleus", message = "Installed NemirtingasGalaxyEmu (x64 + x86) from local Nucleus Co-Op — Offline GOG Achievements ready!" };
        }

        // Fast Path B: Fetch latest official SplitScreen-Me/splitscreenme-nucleus GitHub release & extract ONLY NemirtingasGalaxyEmu DLLs!
        string tmpZip = Path.Combine(Path.GetTempPath(), $"ucc_nge_install_{Guid.NewGuid():N}.zip");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            string? rawRel = await GitHubReleasesClient.GetJsonWithEtagAsync("https://api.github.com/repos/SplitScreen-Me/splitscreenme-nucleus/releases/latest", ct: cts.Token);
            if (string.IsNullOrWhiteSpace(rawRel))
                return new { ok = false, message = "Could not query Nucleus Co-Op GitHub release." };

            using var relDoc = JsonDocument.Parse(rawRel);
            string? zipUrl = null;
            if (relDoc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string an = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string dl = a.TryGetProperty("browser_download_url", out var uEl) ? (uEl.GetString() ?? "") : "";
                    if (an.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dl))
                    {
                        zipUrl = dl;
                        break;
                    }
                }
            }
            if (string.IsNullOrEmpty(zipUrl))
                return new { ok = false, message = "No ZIP asset found in latest upstream Nucleus Co-Op release." };

            using (var dlResp = await Http.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                dlResp.EnsureSuccessStatusCode();
                using var srcStream = await dlResp.Content.ReadAsStreamAsync(cts.Token);
                using var dstStream = File.Create(tmpZip);
                await srcStream.CopyToAsync(dstStream, cts.Token);
            }

            bool got64 = false, got86 = false;
            using (var zf = ZipFile.OpenRead(tmpZip))
            {
                foreach (var entry in zf.Entries)
                {
                    string fn = entry.FullName.Replace('\\', '/');
                    if (fn.Contains("NemirtingasGalaxyEmu", StringComparison.OrdinalIgnoreCase) && fn.EndsWith("/x64/Galaxy64.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.ExtractToFile(target64, overwrite: true);
                        got64 = true;
                    }
                    else if (fn.Contains("NemirtingasGalaxyEmu", StringComparison.OrdinalIgnoreCase) && fn.EndsWith("/x86/Galaxy.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.ExtractToFile(target86, overwrite: true);
                        got86 = true;
                    }
                }
            }

            if (!got64 && !got86)
                return new { ok = false, message = "Downloaded release did not contain NemirtingasGalaxyEmu DLLs." };

            _runner.Log("GOG Achievements", $"Downloaded & installed NemirtingasGalaxyEmu (x64={got64}, x86={got86}) into {targetRoot}.");
            return new { ok = true, installedDir = targetRoot, x64 = got64, x86 = got86, source = "github_release", message = $"Installed NemirtingasGalaxyEmu (x64={(got64 ? "OK" : "missing")}, x86={(got86 ? "OK" : "missing")})! Offline GOG Achievements are now ready on this PC." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Auto-install failed: {ex.Message}" };
        }
        finally
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private static List<string> LoadAllApiNamesForApp(string appId)
    {
        var list = new List<string>();
        try
        {
            string pubPath = Path.Combine(PublicSchemaCacheDir, $"{appId}.json");
            if (File.Exists(pubPath))
            {
                var items = JsonSerializer.Deserialize<List<PublicSchemaItem>>(File.ReadAllText(pubPath));
                if (items != null) list.AddRange(items.Select(x => x.ApiName));
                if (list.Count > 0) return list;
            }
            string sf = Path.Combine(SteamStatsDir, $"UserGameStatsSchema_{appId}.bin");
            if (File.Exists(sf))
            {
                var schema = ParseSchemaFile(sf, appId);
                list.AddRange(schema.Achievements.Select(a => a.ApiName));
            }
        }
        catch { }
        return list;
    }

    private static uint ComputeCrc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
        }
        return ~crc;
    }

    public static void ParseIniAchievements(string path, string appId, string label, Dictionary<string, EmuAchBucket> map)
    {
        try
        {
            string fullText;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
                fullText = sr.ReadToEnd();
            if (string.IsNullOrWhiteSpace(fullText)) return;

            if (!map.TryGetValue(appId, out var bucket))
            {
                bucket = new EmuAchBucket { Source = label };
                map[appId] = bucket;
            }
            string curSection = "";
            bool achieved = false;
            long unlockTime = 0;
            long curProgress = 0;
            long maxProgress = 0;
            var steam64Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var steam64Granted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Flush()
            {
                if (!string.IsNullOrEmpty(curSection) &&
                    !curSection.Equals("SteamAchievements", StringComparison.OrdinalIgnoreCase) &&
                    !curSection.Equals("Steam", StringComparison.OrdinalIgnoreCase) &&
                    !curSection.Equals("Steam64", StringComparison.OrdinalIgnoreCase))
                {
                    bucket.AllKeys.Add(curSection);
                    if (achieved)
                    {
                        if (!bucket.Unlocked.TryGetValue(curSection, out var old) || unlockTime > old)
                            bucket.Unlocked[curSection] = unlockTime;
                    }
                    else if (curProgress > 0 && maxProgress > 0)
                    {
                        bucket.Progress[curSection] = $"{curProgress}/{maxProgress}";
                    }
                }
                achieved = false;
                unlockTime = 0;
                curProgress = 0;
                maxProgress = 0;
            }

            foreach (var raw in fullText.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    Flush();
                    curSection = line[1..^1].Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line[..eq].Trim();
                string v = line[(eq + 1)..].Trim();
                if (curSection.Equals("SteamAchievements", StringComparison.OrdinalIgnoreCase))
                {
                    if (Regex.IsMatch(k, @"^\d+$") && !string.IsNullOrWhiteSpace(v))
                    {
                        bucket.AllKeys.Add(v);
                        bucket.Unlocked.TryAdd(v, 0);
                    }
                }
                else if (curSection.Equals("Steam", StringComparison.OrdinalIgnoreCase) ||
                         curSection.Equals("Steam64", StringComparison.OrdinalIgnoreCase))
                {
                    var mName = Regex.Match(k, @"^ACH(\d+)$", RegexOptions.IgnoreCase);
                    if (mName.Success && !string.IsNullOrWhiteSpace(v))
                    {
                        steam64Names[mName.Groups[1].Value] = v;
                        continue;
                    }
                    var mGrant = Regex.Match(k, @"^ACHG(\d+)$", RegexOptions.IgnoreCase);
                    if (mGrant.Success && (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || (long.TryParse(v, out long gt) && gt > 0)))
                        steam64Granted.Add(mGrant.Groups[1].Value);
                }
                else
                {
                    if (k.Equals("Achieved", StringComparison.OrdinalIgnoreCase) || k.Equals("Unlocked", StringComparison.OrdinalIgnoreCase))
                        achieved = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                    else if (k.Equals("UnlockTime", StringComparison.OrdinalIgnoreCase) || k.Equals("timestamp", StringComparison.OrdinalIgnoreCase) || k.Equals("Time", StringComparison.OrdinalIgnoreCase))
                        long.TryParse(v, out unlockTime);
                    else if (k.Equals("CurProgress", StringComparison.OrdinalIgnoreCase))
                        long.TryParse(v, out curProgress);
                    else if (k.Equals("MaxProgress", StringComparison.OrdinalIgnoreCase))
                        long.TryParse(v, out maxProgress);
                }
            }
            Flush();
            foreach (var kv in steam64Names)
            {
                bucket.AllKeys.Add(kv.Value);
                if (steam64Granted.Contains(kv.Key))
                    bucket.Unlocked.TryAdd(kv.Value, 0);
            }
        }
        catch { }
    }

    public static void ParseJsonAchievements(string path, string appId, string label, Dictionary<string, EmuAchBucket> map)
    {
        try
        {
            string raw;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
                raw = sr.ReadToEnd();
            if (string.IsNullOrWhiteSpace(raw)) return;
            var node = JsonNode.Parse(raw);
            if (node == null) return;
            if (!map.TryGetValue(appId, out var bucket))
            {
                bucket = new EmuAchBucket { Source = label };
                map[appId] = bucket;
            }
            foreach (var (rawKey, displayName, earned, ts) in ExtractNgeEntries(node))
            {
                string key = ReconcileExternalAchievementKey(appId, rawKey, displayName);
                bucket.AllKeys.Add(key);
                if (earned)
                {
                    if (!bucket.Unlocked.TryGetValue(key, out var old) || ts > old)
                        bucket.Unlocked[key] = ts;
                }
            }
        }
        catch { }
    }

    public void InvalidateCaches()
    {
        lock (_cacheLock) _indexBuiltUtc = DateTime.MinValue;
        _detailCache.Clear();
    }

    private static int CountUnlockedFromSteamBitmaps(List<SchemaAchDef> defs, Dictionary<string, ParsedUserStat> userMap)
    {
        int cnt = 0;
        foreach (var d in defs)
        {
            if (userMap.TryGetValue(d.StatId, out var u) && (((u.Bitmask >> d.Bit) & 1) != 0))
                cnt++;
        }
        return cnt;
    }

    private static ParsedSchema ParseSchemaFile(string filePath, string appId)
    {
        byte[] data = File.ReadAllBytes(filePath);
        int pos = 0;
        var root = ParseBvdf(data, ref pos);
        if (!root.TryGetValue(appId, out var appObj) || appObj is not Dictionary<string, object> appDict)
            appDict = root.Values.OfType<Dictionary<string, object>>().FirstOrDefault() ?? new();

        string gameName = appDict.TryGetValue("gamename", out var gn) ? gn?.ToString() ?? "" : "";
        var list = new List<SchemaAchDef>();

        if (appDict.TryGetValue("stats", out var statsObj) && statsObj is Dictionary<string, object> statsDict)
        {
            foreach (var skv in statsDict)
            {
                if (skv.Value is not Dictionary<string, object> statDef) continue;
                if (!statDef.TryGetValue("bits", out var bitsObj) || bitsObj is not Dictionary<string, object> bitsDict) continue;

                foreach (var bkv in bitsDict)
                {
                    if (!int.TryParse(bkv.Key, out int bitIdx)) continue;
                    if (bkv.Value is not Dictionary<string, object> bitDef) continue;
                    string apiName = bitDef.TryGetValue("name", out var n) ? n?.ToString() ?? "" : "";
                    string dispName = "";
                    string dispDesc = "";
                    string icon = "";
                    string iconGray = "";
                    bool hidden = false;

                    if (bitDef.TryGetValue("display", out var dObj) && dObj is Dictionary<string, object> dDict)
                    {
                        dispName = ReadLocalizedBvdfString(dDict, "name");
                        dispDesc = ReadLocalizedBvdfString(dDict, "desc");
                        icon = dDict.TryGetValue("icon", out var ic) ? ic?.ToString() ?? "" : "";
                        iconGray = dDict.TryGetValue("icon_gray", out var icg) ? icg?.ToString() ?? "" : "";
                        if (dDict.TryGetValue("hidden", out var hid))
                            hidden = hid?.ToString() == "1";
                    }
                    list.Add(new SchemaAchDef(skv.Key, bitIdx, apiName, dispName, dispDesc, icon, iconGray, hidden));
                }
            }
        }
        return new ParsedSchema(gameName, list);
    }

    private static Dictionary<string, ParsedUserStat> ParseUserStatsFile(string filePath)
    {
        var map = new Dictionary<string, ParsedUserStat>(StringComparer.OrdinalIgnoreCase);
        try
        {
            byte[] data = File.ReadAllBytes(filePath);
            int pos = 0;
            var root = ParseBvdf(data, ref pos);
            if (!root.TryGetValue("cache", out var cObj) || cObj is not Dictionary<string, object> cache)
                return map;

            foreach (var kv in cache)
            {
                if (kv.Value is not Dictionary<string, object> statNode) continue;
                if (!statNode.TryGetValue("data", out var dVal)) continue;
                int bitmask = dVal is int iv ? iv : 0;
                var times = new Dictionary<int, long>();
                if (statNode.TryGetValue("AchievementTimes", out var atObj) && atObj is Dictionary<string, object> atDict)
                {
                    foreach (var tkv in atDict)
                    {
                        if (int.TryParse(tkv.Key, out int b) && tkv.Value is int tsInt)
                            times[b] = (uint)tsInt;
                    }
                }
                map[kv.Key] = new ParsedUserStat(bitmask, times);
            }
        }
        catch { }
        return map;
    }

    private static string ReadLocalizedBvdfString(Dictionary<string, object> parent, string key)
    {
        if (!parent.TryGetValue(key, out var val) || val == null) return "";
        if (val is string s) return s;
        if (val is Dictionary<string, object> loc)
        {
            if (loc.TryGetValue("english", out var en) && en is string ens && !string.IsNullOrWhiteSpace(ens)) return ens;
            if (loc.TryGetValue("german", out var de) && de is string des && !string.IsNullOrWhiteSpace(des)) return des;
            foreach (var kv in loc)
            {
                if (!kv.Key.Equals("token", StringComparison.OrdinalIgnoreCase) && kv.Value is string any && !string.IsNullOrWhiteSpace(any))
                    return any;
            }
        }
        return "";
    }

    private static Dictionary<string, object> ParseBvdf(byte[] data, ref int pos)
    {
        var res = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (pos < data.Length)
        {
            byte t = data[pos++];
            if (t == 8) return res;
            int end = Array.IndexOf(data, (byte)0, pos);
            if (end < 0) return res;
            string key = Encoding.UTF8.GetString(data, pos, end - pos);
            pos = end + 1;

            switch (t)
            {
                case 0:
                    res[key] = ParseBvdf(data, ref pos);
                    break;
                case 1:
                    int sEnd = Array.IndexOf(data, (byte)0, pos);
                    if (sEnd < 0) return res;
                    res[key] = Encoding.UTF8.GetString(data, pos, sEnd - pos);
                    pos = sEnd + 1;
                    break;
                case 2:
                    if (pos + 4 > data.Length) return res;
                    res[key] = BitConverter.ToInt32(data, pos);
                    pos += 4;
                    break;
                case 3:
                    if (pos + 4 > data.Length) return res;
                    res[key] = BitConverter.ToSingle(data, pos);
                    pos += 4;
                    break;
                case 7:
                    if (pos + 8 > data.Length) return res;
                    res[key] = BitConverter.ToUInt64(data, pos);
                    pos += 8;
                    break;
                default:
                    return res;
            }
        }
        return res;
    }

    private static string NormalizeName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "" : Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9]", "");

    private static string PrettifyApiName(string api) =>
        Regex.Replace(api.Replace('_', ' '), @"\s+", " ").Trim();

    // =========================================================================
    // 4. COUPLE CO-OP JOURNAL ("WHERE WE LEFT OFF", BOSS CHECKLIST, SHARED RATING)
    // =========================================================================
    private void LoadJournals()
    {
        try
        {
            if (File.Exists(CoupleJournalPath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, CoupleJournalEntry>>(File.ReadAllText(CoupleJournalPath));
                if (d != null) _journals = new Dictionary<string, CoupleJournalEntry>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
    }

    private void SaveJournalsLocked()
    {
        Directory.CreateDirectory(ProcessRunner.GameToolsDir);
        File.WriteAllText(CoupleJournalPath, JsonSerializer.Serialize(_journals, UccJson.Indented), new UTF8Encoding(false));
    }

    public CoupleJournalEntry GetJournal(string gameId, string gameName = "")
    {
        lock (_cacheLock)
        {
            if (!string.IsNullOrWhiteSpace(gameId) && _journals.TryGetValue(gameId, out var entry))
                return entry;
            return new CoupleJournalEntry { GameId = gameId, GameName = gameName };
        }
    }

    public object SaveJournal(CoupleJournalEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.GameId))
            return new { ok = false, message = "Missing gameId." };

        entry.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        entry.HisRating = Math.Clamp(entry.HisRating, 0, 10);
        entry.HerRating = Math.Clamp(entry.HerRating, 0, 10);
        if (entry.HisRating > 0 && entry.HerRating > 0)
            entry.SharedRating = (int)Math.Round((entry.HisRating + entry.HerRating) / 2.0);
        else
            entry.SharedRating = Math.Clamp(entry.SharedRating, 0, 10);

        lock (_cacheLock)
        {
            _journals[entry.GameId] = entry;
            SaveJournalsLocked();
        }
        _runner.Log("Journal", $"Saved Couple Journal for {entry.GameName} ({entry.Bosses.Count(b => b.Done)}/{entry.Bosses.Count} bosses).");
        return new { ok = true, entry, message = $"Saved Couple Journal for {entry.GameName}." };
    }

    public Dictionary<string, CoupleJournalEntry> GetAllJournals()
    {
        lock (_cacheLock)
        {
            return new Dictionary<string, CoupleJournalEntry>(_journals, StringComparer.OrdinalIgnoreCase);
        }
    }
}
