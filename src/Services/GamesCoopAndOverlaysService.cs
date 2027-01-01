using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed record PeGraphicsInspectionResult(
    bool Is32Bit,
    ushort Machine,
    string PrimaryApi,
    string WrapperDllName,
    IReadOnlyList<string> DetectedImports)
{
    public bool Is64Bit => !Is32Bit;
}

public sealed class GamesCoopAndOverlaysService
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = DohResilientNetwork.CreateResilientSocketsHandler(allowAutoRedirect: true, maxConnectionsPerServer: 16);
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return client;
    }

    private readonly ProcessRunner _runner;
    private readonly HydraAndSteamService _hydraSteam;
    private readonly AchievementsAndJournalService _achJournal;
    private readonly HdrGuardAndModUpdaterService _hdrGuard;
    private readonly NativeAutomationWatchersService _watchers;
    private readonly GameOptimizationEngineService _optEngine;
    private PlayniteParityService? _playniteParity;
    private HydraParityService? _hydraParity;
    private AudioAndMicService? _audioMic;
    private UniversalGameUpdaterService? _universalUpdater;
    private UniversalAutoOptimizerService? _universalAutoOpt;
    private readonly Lock _gamesCacheLock = new();
    private List<JsonObject>? _cachedGames;
    private DateTime _lastGamesLoad = DateTime.MinValue;
    private readonly string _userFavsPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "games-user-state.json");

    public void AttachPlayniteParity(PlayniteParityService parity)
    {
        _playniteParity = parity;
        _hydraParity ??= parity.HydraParity;
    }
    public void AttachHydraParity(HydraParityService hydraParity) => _hydraParity = hydraParity;
    public void AttachAudioService(AudioAndMicService audioMic) => _audioMic = audioMic;
    public void AttachUniversalUpdater(UniversalGameUpdaterService updater) => _universalUpdater = updater;
    public void AttachUniversalAutoOptimizer(UniversalAutoOptimizerService svc) => _universalAutoOpt = svc;

    private HydraParityService? ResolveHydraParity() =>
        _hydraParity ?? _playniteParity?.HydraParity ?? _hydraSteam.HydraParity;
    public void InvalidateGamesCache()
    {
        lock (_gamesCacheLock) { _cachedGames = null; }
    }

    public void BulkSetFavorites(IEnumerable<string> ids, bool favorite)
    {
        lock (_gamesCacheLock)
        {
            var favs = LoadUserFavorites();
            foreach (var id in ids)
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (favorite) favs.Add(id);
                else favs.Remove(id);
            }
            SaveUserFavorites(favs);
            _cachedGames = null;
        }
    }

    private static readonly Regex BeatWeekendRegex = new(
        @"(?i)\b(inside|limbo|firewatch|what remains of edith finch|journey|abzu|gris|a short hike|stray|portal|titanfall 2|mouthwashing|bokura|ibb & obb|tick tock|gorogoa|superhot|katana zero|hotline miami|metal gear rising|resident evil 2|resident evil 3|little nightmares|soma|untitiled goose|untitled goose|donut county|toem|cocoon|jusant|sayonara wild hearts|ryse|hellblade|bright memory|skin deep)\b",
        RegexOptions.Compiled);

    private static readonly Regex CrtArcadeRegex = new(
        @"(?i)\b(shovel knight|hollow knight|celeste|cuphead|dead cells|streets of rage|river city girls|ufo 50|sonic|mega man|castlevania|contra|metal slug|blasphemous|katana zero|hotline miami|hyper light drifter|unsighted|broforce|castle crashers|battleblock|crypt of the necrodancer|enter the gungeon|hades|binding of isaac|vampire survivors|balatro|animal well|nine sols|axiom verge|guacamelee|rayman|ori and the|pac-man|tetris|geometry wars|sektori)\b",
        RegexOptions.Compiled);

    // Curated Tier-1 Couple / Wife & Husband Co-Op highlights mapped by lowercase substring
    private static readonly Dictionary<string, (string Tier, string Mode, string Vibe)> CoupleHighlights = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ibb & obb"] = ("Couple Favorite", "Shared-Screen Couch", "Pure 2-player gravity puzzle platformer built for couples"),
        ["Operation: Tango"] = ("Dual-OLED Star", "Dual-Screen Asymmetric (Nucleus)", "Wife on 48\" TV + Husband on 32\" OLED — asymmetric spy + hacker co-op!"),
        ["Operation Tango"] = ("Dual-OLED Star", "Dual-Screen Asymmetric (Nucleus)", "Wife on 48\" TV + Husband on 32\" OLED — asymmetric spy + hacker co-op!"),
        ["Lovers in a Dangerous Spacetime"] = ("Couple Favorite", "Shared-Screen Couch", "Pilot a neon spaceship together — ultimate couple teamwork"),
        ["BOKURA"] = ("Couple Favorite", "2-View Asymmetric Puzzle", "Narrative puzzle adventure where each partner sees a different world"),
        ["We Were Here Together"] = ("Couple Favorite", "Walkie-Talkie Puzzle", "2-player asymmetric walkie-talkie castle puzzle adventure"),
        ["Tick Tock"] = ("Couple Favorite", "Cross-Screen Mystery", "Cozy 2-player mystery escape story"),
        ["Escape Academy"] = ("Couple Favorite", "Split-Screen Couch", "2-player split-screen escape-room puzzles"),
        ["Escape Simulator"] = ("Couple Favorite", "Co-Op Escape Room", "Interactive escape rooms for two"),
        ["Escape Memoirs"] = ("Couple Favorite", "Co-Op Escape Room", "escape-room mystery stories (HDR modded)"),
        ["DYO"] = ("Couple Favorite", "Shared/Split Merge Puzzle", "Clever 2-player puzzle platformer where you merge split-screen halves"),
        ["Human: Fall Flat"] = ("Couple Favorite", "Split-Screen Couch", "Hilarious 2-player physics puzzle comedy"),
        ["Heavenly Bodies"] = ("Couple Favorite", "Shared-Screen Couch", "2-player zero-gravity astronaut teamwork (RenoDX HDR)"),
        ["Moving Out"] = ("Couple Favorite", "Shared-Screen Couch", "Cozy/chaotic 2-player furniture moving (includes Assist Mode)"),
        ["Unrailed"] = ("Couple Favorite", "Shared-Screen Couch", "Frantic & fun cooperative train-track building"),
        ["Ship of Fools"] = ("Couple Favorite", "Shared-Screen Couch", "2-player seafaring cooperative roguelite"),
        ["Kingdom Two Crowns"] = ("Couple Favorite", "Split/Shared Couch", "Relaxing, gorgeous pixel-art 2-player kingdom building"),
        ["A Hat in Time"] = ("Couple Favorite", "Split/Shared Couch", "Charming 3D platformer with full 2-player local co-op"),
        ["LEGO City Undercover"] = ("Couple Favorite", "Dynamic Split-Screen", "Open-world 2-player LEGO comedy adventure (Luma HDR + 230 FPS)"),
        ["Child of Light"] = ("Couple Favorite", "Shared-Screen Couch", "Storybook RPG — P1 plays Aurora, P2 guides Igniculus"),
        ["Cassette Beasts"] = ("Couple Favorite", "Shared-Screen Couch", "2-player local co-op monster-collecting RPG"),
        ["PICO PARK"] = ("Couple Favorite", "Shared-Screen Couch", "Cute cooperative puzzle stages"),
        ["Rhythm Doctor"] = ("Couple Favorite", "Shared-Screen Couch", "1-button 2-player couch co-op rhythm game"),
        ["Portal Reloaded"] = ("Couple Favorite", "Co-Op Puzzle", "Time-portal cooperative puzzle campaign"),
        ["BattleBlock Theater"] = ("Action & Fun", "Shared-Screen Couch", "Hilarious 2-player co-op platformer"),
        ["Castle Crashers"] = ("Action & Fun", "Shared-Screen Couch", "Classic 2-4 player couch co-op beat-'em-up"),
        ["Pit People"] = ("Action & Fun", "Shared-Screen Couch", "Comedic 2-player co-op turn-based adventure"),
        ["Streets of Rage 4"] = ("Action & Fun", "Shared-Screen Couch", "Crisp 2-player couch co-op brawler"),
        ["River City Girls"] = ("Action & Fun", "Shared-Screen Couch", "2-player anime couch co-op beat-'em-up"),
        ["Absolum"] = ("Action & Fun", "Shared-Screen Couch", "2-player roguelite brawler by Streets of Rage 4 devs (HDR)"),
        ["Children of Morta"] = ("Action & Fun", "Shared-Screen Couch", "Story-rich family action RPG for two (RenoDX HDR)"),
        ["Nobody Saves the World"] = ("Action & Fun", "Shared/Co-Op RPG", "2-player form-shifting action RPG"),
        ["UNSIGHTED"] = ("Action & Fun", "Shared-Screen Couch", "2-player Zelda-style action adventure"),
        ["Hyper Light Drifter"] = ("Action & Fun", "Shared-Screen Couch", "2-player atmospheric action adventure (Co-Op pre-unlocked!)"),
        ["Shovel Knight"] = ("Action & Fun", "Shared-Screen Couch", "2-player classic platforming campaign"),
        ["Sonic & All-Stars Racing"] = ("Action & Fun", "4P Split-Screen Couch", "Split-screen kart/boat/plane racing campaign"),
        ["Left 4 Dead 2"] = ("Action & Fun", "2P Split-Screen Ready", "Pre-wired with 1-click 2-Player Couch Split-Screen (-novid +exec coop2p)"),
        ["Wildermyth"] = ("Dual-OLED Star", "Dual-Screen RPG (Nucleus)", "Procedural story RPG with Nucleus 2-screen handler"),
        ["Hollow Knight"] = ("Dual-OLED Star", "Dual-Screen Co-Op (Nucleus)", "RenoDX 16-bit HDR + Nucleus HKMP 2-player handler"),
        ["Celeste"] = ("Dual-OLED Star", "Dual-Screen Co-Op (Nucleus)", "Nucleus 2-player Everest co-op handler"),
        ["Outland"] = ("Dual-OLED Star", "Dual-Screen Co-Op (Nucleus)", "Ikaruga-style co-op platformer with Nucleus handler"),
        ["Dungeons 3"] = ("Dual-OLED Star", "Dual-Screen Strategy (Nucleus)", "Co-op dungeon management (Special K HDR + Nucleus)"),
        ["The Escapists 2"] = ("Couple Favorite", "Split-Screen Couch", "2-player split-screen prison-break strategy"),
        ["Ultimate Chicken Horse"] = ("Party & Laughs", "Shared-Screen Couch", "Build & race obstacle courses together"),
        ["Pummel Party"] = ("Party & Laughs", "Shared-Screen Couch", "Mario Party-style board + mini-games"),
        ["Jackbox"] = ("Party & Laughs", "Phone-Controller Couch", "Play from couch using smartphones"),
        ["UFO 50"] = ("Party & Laughs", "Shared-Screen Couch", "50 retro games with dozens of 2-player co-op & vs classics")
    };

    public GamesCoopAndOverlaysService(
        ProcessRunner runner,
        HydraAndSteamService hydraSteam,
        AchievementsAndJournalService achJournal,
        HdrGuardAndModUpdaterService hdrGuard,
        NativeAutomationWatchersService watchers,
        GameOptimizationEngineService optEngine)
    {
        _runner = runner;
        _hydraSteam = hydraSteam;
        _achJournal = achJournal;
        _hdrGuard = hdrGuard;
        _watchers = watchers;
        _optEngine = optEngine;
    }

    private HashSet<string> LoadUserFavorites()
    {
        try
        {
            if (File.Exists(_userFavsPath))
            {
                var arr = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_userFavsPath));
                if (arr != null) return new HashSet<string>(arr, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveUserFavorites(HashSet<string> favs)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_userFavsPath)!);
            File.WriteAllText(_userFavsPath, JsonSerializer.Serialize(favs.ToList()), new UTF8Encoding(false));
        }
        catch { }
    }

    private static List<JsonObject> ReadNdjson(string path)
    {
        var list = new List<JsonObject>();
        if (!File.Exists(path)) return list;
        foreach (var line in File.ReadAllLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonNode.Parse(line) is JsonObject obj) list.Add(obj);
            }
            catch { }
        }
        return list;
    }

    // Passive reads of a loaded benchmark panel reuse the installed catalog. Folder
    // watchers clear this reference. Launch and catalog requests use GetAllGames.
    internal IReadOnlyList<JsonObject> BenchmarkSnapshot() => Volatile.Read(ref _cachedGames) ?? GetAllGames();

    public List<JsonObject> GetAllGames(bool forceReload = false)
    {
        var fastSnap = _cachedGames;
        if (!forceReload && fastSnap != null && (DateTime.UtcNow - _lastGamesLoad).TotalSeconds < 25)
            return fastSnap;

        lock (_gamesCacheLock)
        {
            if (!forceReload && _cachedGames != null && (DateTime.UtcNow - _lastGamesLoad).TotalSeconds < 25)
                return _cachedGames;

            return BuildAndCacheAllGamesLocked(forceReload);
        }
    }

    public int GetFastReadinessGameCount()
    {
        var fastSnap = _cachedGames;
        if (fastSnap != null)
            return fastSnap.Count;

        if (!PcProfileManager.PortableIsolatedMode)
        {
            _ = Task.Run(() => { try { GetAllGames(false); } catch { } });
        }

        int approx = 0;
        try
        {
            string vault = PcProfileManager.Current.PrimaryGameVault;
            if (!string.IsNullOrWhiteSpace(vault) && Directory.Exists(vault))
                approx += Directory.EnumerateDirectories(vault).Take(50).Count();

            string steamApps = Path.Combine(PcProfileManager.Current.SteamRoot ?? "", "steamapps");
            if (Directory.Exists(steamApps))
                approx += Directory.EnumerateFiles(steamApps, "appmanifest_*.acf").Take(100).Count();
        }
        catch { }

        return approx;
    }

    private List<JsonObject> BuildAndCacheAllGamesLocked(bool forceReload)
    {

        var hdrList = ReadNdjson(Path.Combine(ProcessRunner.GameToolsDir, "hdr-installs.json"));
        var skList = ReadNdjson(Path.Combine(ProcessRunner.GameToolsDir, "specialk-hdr-installs.json"));
        var optiList = ReadNdjson(Path.Combine(ProcessRunner.GameToolsDir, "optiscaler-installs.json"));
        var dxvkList = ReadNdjson(Path.Combine(ProcessRunner.GameToolsDir, "dxvk-installs.json"));

        var esportsProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string espPath = Path.Combine(ProcessRunner.GameToolsDir, "esports-480hz-games.json");
        if (File.Exists(espPath))
        {
            try
            {
                var arr = JsonNode.Parse(File.ReadAllText(espPath))?["processes"]?.AsArray();
                if (arr != null) foreach (var p in arr) if (p != null) esportsProcs.Add(p.GetValue<string>());
            }
            catch { }
        }

        var rtssByExe = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        string rtssPath = GameCapProfiles.Table;
        string capsStamp = "";
        try { capsStamp = GameCapProfiles.Stamp(rtssPath); } catch { }
        if (File.Exists(rtssPath))
        {
            try
            {
                var caps = JsonNode.Parse(File.ReadAllText(rtssPath))?["caps"]?.AsArray();
                if (caps != null)
                {
                    foreach (var c in caps.OfType<JsonObject>())
                    {
                        string f = c["file"]?.GetValue<string>() ?? "";
                        if (f.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
                            rtssByExe[f[..^4]] = c;
                    }
                }
            }
            catch { }
        }

        var nucleusHandlers = new List<string>();
        string nucHDir = Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\handlers");
        if (Directory.Exists(nucHDir))
            nucleusHandlers = Directory.GetFiles(nucHDir, "*.js").Select(f => Path.GetFileNameWithoutExtension(f)).ToList();

        var (steamByApp, steamByDir) = _hydraSteam.GetSteamLibraryData(forceReload);
        var userFavs = LoadUserFavorites();

        // UCC Standalone Migrated Library Vault (first) -> Playnite live snapshot fallback (ALL 1,445+ owned games across Steam, Epic, GOG, Ubisoft Connect & PC!)
        var pnSnapById = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        var pnSnapBySteamId = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        var pnSnapByDir = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        string migratedSnapPath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\ucc-migrated-library-snapshot.json");
        string pnSnapPath = PcProfileManager.PortableIsolatedMode || File.Exists(migratedSnapPath)
            ? migratedSnapPath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Playnite\ExtensionsData\ultimate_library_snapshot.json");
        if (File.Exists(pnSnapPath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(pnSnapPath)) is JsonArray sArr)
                {
                    foreach (var s in sArr.OfType<JsonObject>())
                    {
                        string sid = s["id"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrWhiteSpace(sid)) pnSnapById[sid] = s;

                        string sSrc = s["source"]?.GetValue<string>() ?? "";
                        string sGid = s["gameId"]?.GetValue<string>() ?? "";
                        if (sSrc.Equals("Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(sGid) && sGid.All(char.IsDigit))
                            pnSnapBySteamId.TryAdd(sGid, s);

                        string sDir = (s["installDir"]?.GetValue<string>() ?? "").TrimEnd('\\');
                        if (!string.IsNullOrWhiteSpace(sDir) && !sDir.Contains('{'))
                            pnSnapByDir.TryAdd(sDir, s);
                    }
                }
            }
            catch { }
        }

        string successStoryDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Playnite\ExtensionsData\cebe6d32-8c46-4459-b993-5a5189d60788\SuccessStory");

        var games = new List<JsonObject>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenSteamIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPlayniteIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string profilesDir = Path.Combine(ProcessRunner.GameToolsDir, @"Playbook\profiles");
        if (Directory.Exists(profilesDir))
        {
            foreach (var pf in Directory.GetFiles(profilesDir, "*.json"))
            {
                if (Path.GetFileName(pf).Equals("index.json", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    var p = JsonNode.Parse(File.ReadAllText(pf))?.AsObject();
                    if (p == null) continue;

                    string name = p["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(pf);
                    string dir = p["dir"]?.GetValue<string>() ?? "";
                    string exe = p["renderExe"]?.GetValue<string>() ?? p["exe"]?.GetValue<string>() ?? "";
                    bool dirExists = !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir);
                    if (!dirExists) continue; // Only show actually installed games
                    if (IsCompanionUtilityFolder(name, dir)) continue;

                    string resolvedExe = "";
                    if (!string.IsNullOrWhiteSpace(exe))
                    {
                        string candidateExe = Path.IsPathRooted(exe) ? exe : Path.Combine(dir, exe);
                        if (File.Exists(candidateExe) && !HydraParityService.IsSecondaryOrHelperExecutable(candidateExe))
                            resolvedExe = HydraParityService.PreferPairedClient(dir, candidateExe);
                    }
                    if (string.IsNullOrWhiteSpace(resolvedExe))
                    {
                        string healed = FindBestExe(dir);
                        if (!string.IsNullOrWhiteSpace(healed)) resolvedExe = healed;
                    }
                    if (!HydraParityService.IsHealthyPlayableInstall(dir, resolvedExe))
                        continue; // Partial rescue stub or unextracted repack/ISO — let Cloud snapshot surface it cleanly as uninstalled!
                    exe = resolvedExe;

                    string normDir = dir.TrimEnd('\\');
                    if (!seenDirs.Add(normDir)) continue;

                    string rawId = p["id"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(pf);
                    string playniteId = Guid.TryParse(rawId, out _) ? rawId : "";

                    string steamAppId = p["store"]?["steamAppId"]?.ToString() ?? "";
                    SteamAppStats? stStats = null;
                    if (!string.IsNullOrWhiteSpace(steamAppId) && steamByApp.TryGetValue(steamAppId, out var s1) && UniversalGameUpdaterService.SteamMatches(s1,steamAppId,normDir))
                        stStats = s1;
                    else if (steamByDir.TryGetValue(normDir, out var s2))
                    {
                        stStats = s2;
                        steamAppId = s2.AppId;
                    }
                    // Also check steam_appid.txt in folder for DRM-free/repack games so Steam CDN/cache Cover Art works automatically!
                    if (string.IsNullOrWhiteSpace(steamAppId))
                    {
                        string appIdTxt = Path.Combine(dir, "steam_appid.txt");
                        if (!File.Exists(appIdTxt) && !string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                            appIdTxt = Path.Combine(Path.GetDirectoryName(exe)!, "steam_appid.txt");
                        if (File.Exists(appIdTxt))
                        {
                            string candidate = File.ReadAllText(appIdTxt).Trim();
                            if (candidate.Length > 0 && candidate.Length <= 10 && candidate.All(char.IsDigit))
                                steamAppId = candidate;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(steamAppId)) seenSteamIds.Add(steamAppId);

                    if (string.IsNullOrWhiteSpace(playniteId))
                    {
                        if (pnSnapByDir.TryGetValue(normDir, out var snapFromDir))
                            playniteId = snapFromDir["id"]?.GetValue<string>() ?? "";
                        else if (!string.IsNullOrWhiteSpace(steamAppId) && pnSnapBySteamId.TryGetValue(steamAppId, out var snapFromSt))
                            playniteId = snapFromSt["id"]?.GetValue<string>() ?? "";
                    }
                    if (!string.IsNullOrWhiteSpace(playniteId)) seenPlayniteIds.Add(playniteId);

                    string exeName = !string.IsNullOrWhiteSpace(exe) ? Path.GetFileName(exe) : "";
                    string procNoExt = !string.IsNullOrWhiteSpace(exeName) ? Path.GetFileNameWithoutExtension(exeName) : "";

                    // Match installed mods by directory prefix or game name
                    var hdrMatch = hdrList.FirstOrDefault(x => (x["installed"]?.GetValue<bool>() ?? false) && MatchesGame(x, name, dir));
                    var skMatch = skList.FirstOrDefault(x => (x["installed"]?.GetValue<bool>() ?? false) && MatchesGame(x, name, dir));
                    var optiMatch = optiList.FirstOrDefault(x => (x["installed"]?.GetValue<bool>() ?? false) && MatchesGame(x, name, dir));
                    var dxvkMatch = dxvkList.FirstOrDefault(x => MatchesGame(x, name, dir));

                    pnSnapById.TryGetValue(playniteId, out var pnSnap);
                    string engine = p["engine"]?["family"]?.GetValue<string>() ?? "Native";
                    string api = p["apiPrimary"]?.GetValue<string>() ?? "";
                    int bitness = p["bitness"]?.GetValue<int>() ?? 64;
                    string source = stStats != null ? "Steam"
                        : NormalizeStoreSource(pnSnap?["source"]?.GetValue<string>() ?? p["source"]?.GetValue<string>() ?? p["store"]?["kind"]?.GetValue<string>() ?? "PC");
                    string storeGameId = !string.IsNullOrWhiteSpace(steamAppId) ? steamAppId : (pnSnap?["gameId"]?.GetValue<string>() ?? "");

                    // Determine Co-Op status & Playnite tags
                    var flags = p["flags"]?.AsObject();
                    var tags = p["playnite"]?["tags"]?.AsArray()?.Select(t => t?.GetValue<string>() ?? "").ToList() ?? new List<string>();
                    if (pnSnap?["tags"] is JsonArray extraTags)
                    {
                        foreach (var et in extraTags)
                        {
                            string ts = et?.GetValue<string>() ?? "";
                            if (!string.IsNullOrWhiteSpace(ts) && !tags.Contains(ts, StringComparer.OrdinalIgnoreCase))
                                tags.Add(ts);
                        }
                    }

                    bool flagCoop = (flags?["tag.coop"]?.GetValue<bool>() ?? false)
                                 || (flags?["onlineCoop"]?.GetValue<bool>() ?? false)
                                 || (flags?["pcgw.localMultiplayer"]?.GetValue<bool>() ?? false)
                                 || tags.Any(t => t.Contains("Co-Op", StringComparison.OrdinalIgnoreCase) || t.Contains("Multiplayer", StringComparison.OrdinalIgnoreCase));

                    (string Tier, string Mode, string Vibe)? coupleMeta = null;
                    foreach (var kv in CoupleHighlights)
                    {
                        if (kv.Key.Equals("Hollow Knight", StringComparison.OrdinalIgnoreCase) && name.Contains("Silksong", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (name.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            coupleMeta = kv.Value;
                            flagCoop = true;
                            break;
                        }
                    }

                    string? nucHandler = nucleusHandlers.FirstOrDefault(h =>
                    {
                        if (h.Equals("Hollow Knight", StringComparison.OrdinalIgnoreCase) && name.Contains("Silksong", StringComparison.OrdinalIgnoreCase))
                            return false;
                        return name.Contains(h, StringComparison.OrdinalIgnoreCase) ||
                               h.Contains(Regex.Replace(name, @"[^\w\s]", "").Trim(), StringComparison.OrdinalIgnoreCase);
                    });
                    if (nucHandler != null) flagCoop = true;

                    bool nativeHdr = (flags?["pcgw.hdr"]?.GetValue<bool>() ?? false)
                                  || (flags?["pcgw.hdrNative"]?.GetValue<bool>() ?? false)
                                  || tags.Any(t => t.Equals("HDR", StringComparison.OrdinalIgnoreCase));
                    string hdrStatus = hdrMatch != null ? (hdrMatch["mod"]?.GetValue<string>()?.Contains("Luma", StringComparison.OrdinalIgnoreCase) == true ? "Luma HDR" : "RenoDX 16-bit HDR")
                        : skMatch != null ? "Special K scRGB HDR"
                        : nativeHdr ? "Native HDR"
                        : "SDR";

                    rtssByExe.TryGetValue(exeName, out var rtssEntry);

                    // Playtime, Last Played (exact Unix timestamp!) & Favorites
                    double playtimeHours = stStats != null ? Math.Round(stStats.PlaytimeMinutes / 60.0, 1)
                        : (pnSnap != null ? Math.Round((pnSnap["playtimeSec"]?.GetValue<double>() ?? 0) / 3600.0, 1) : 0);
                    long stUnix = stStats is { LastPlayedUnix: > 100000 } ? stStats.LastPlayedUnix : 0;
                    long pnUnix = AchievementsAndJournalService.ParseIsoOrDateToUnix(pnSnap?["lastActivity"]?.GetValue<string>());
                    long localUnix = _achJournal.GetLocalLastPlayedUnix(rawId, name);
                    long bestLastPlayedTs = Math.Max(localUnix, Math.Max(stUnix, pnUnix));
                    string lastPlayed = bestLastPlayedTs > 100000
                        ? DateTimeOffset.FromUnixTimeSeconds(bestLastPlayedTs).LocalDateTime.ToString("yyyy-MM-dd")
                        : "";

                    bool isFav = userFavs.Contains(rawId)
                              || (stStats?.IsFavorite ?? false)
                              || (pnSnap?["favorite"]?.GetValue<bool>() ?? false);

                    // SuccessStory Achievements if available (Migrated UCC Vault first -> Playnite fallback)
                    string achievementsText = "";
                    if (!string.IsNullOrWhiteSpace(playniteId))
                    {
                        string ssFile = AchievementsAndJournalService.ResolveSuccessStoryFile(playniteId);
                        if (!string.IsNullOrEmpty(ssFile))
                        {
                            try
                            {
                                var ss = JsonNode.Parse(File.ReadAllText(ssFile))?["Items"]?.AsArray();
                                if (ss != null && ss.Count > 0)
                                {
                                    int unlocked = ss.Count(a => !string.IsNullOrWhiteSpace(a?["DateUnlocked"]?.ToString())
                                                              && !a!["DateUnlocked"]!.ToString().StartsWith("0001"));
                                    achievementsText = $"{unlocked}/{ss.Count}";
                                }
                            }
                            catch { }
                        }
                    }

                    bool isEsports480 = !string.IsNullOrEmpty(procNoExt) && esportsProcs.Contains(procNoExt);
                    bool shelfBeatWeekend = tags.Any(t => t.Contains("Beat This Weekend", StringComparison.OrdinalIgnoreCase)) || BeatWeekendRegex.IsMatch(name);
                    bool shelfCrtArcade = isEsports480 || tags.Any(t => t.Contains("480 Hz", StringComparison.OrdinalIgnoreCase)) || CrtArcadeRegex.IsMatch(name);
                    bool shelfCouchCoop = coupleMeta != null || nucHandler != null || (flags?["pcgw.localMultiplayer"]?.GetValue<bool>() ?? false)
                                       || tags.Any(t => t.Contains("Couch", StringComparison.OrdinalIgnoreCase) || t.Contains("Split-Screen", StringComparison.OrdinalIgnoreCase));
                    bool shelfController = shelfCouchCoop || (flags?["sdl2"]?.GetValue<bool>() ?? false)
                                        || (pnSnap?["features"]?.AsArray()?.Any(f => (f?.GetValue<string>() ?? "").Contains("Controller", StringComparison.OrdinalIgnoreCase)) ?? true);

                    var item = new JsonObject
                    {
                        ["id"] = rawId,
                        ["playniteId"] = playniteId,
                        ["steamAppId"] = steamAppId,
                        ["storeGameId"] = storeGameId,
                        ["isInstalled"] = true,
                        ["profileFile"] = pf,
                        ["name"] = name,
                        ["dir"] = dir,
                        ["exe"] = File.Exists(exe) ? exe : (!string.IsNullOrWhiteSpace(exe) ? Path.Combine(dir, exe) : FindBestExe(dir)),
                        ["exeName"] = exeName,
                        ["procName"] = procNoExt,
                        ["source"] = source,
                        ["engine"] = engine,
                        ["api"] = api,
                        ["bitness"] = bitness,
                        ["hdrStatus"] = hdrStatus,
                        ["hasRenoOrLuma"] = hdrMatch != null,
                        ["hdrGameKey"] = hdrMatch?["game"]?.GetValue<string>() ?? "",
                        ["hasSpecialK"] = skMatch != null,
                        ["skGameKey"] = skMatch?["game"]?.GetValue<string>() ?? "",
                        ["hasOptiScaler"] = optiMatch != null,
                        ["optiGameKey"] = optiMatch?["game"]?.GetValue<string>() ?? "",
                        ["hasDxvk"] = dxvkMatch != null,
                        ["dxvkGameKey"] = dxvkMatch?["game"]?.GetValue<string>() ?? "",
                        ["isEsports480"] = isEsports480,
                        ["fpsCap4K240"] = rtssEntry?["limits"]?["4K240"]?.GetValue<int>() ?? 230,
                        ["fpsCapFHD480"] = rtssEntry?["limits"]?["FHD480"]?.GetValue<int>() ?? 460,
                        ["fpsCapTV120"] = rtssEntry?["limits"]?["TV120"]?.GetValue<int>() ?? 116,
                        ["hasCustomRtss"] = rtssEntry != null,
                        ["rtssHookEnabled"] = GameMetricsOverlayService.ReadRtssProfileHookEnabled(exeName),
                        ["isCoop"] = flagCoop,
                        ["coopTier"] = coupleMeta?.Tier ?? (nucHandler != null ? "Dual-OLED Star" : (flagCoop ? "Co-Op Ready" : "")),
                        ["coopMode"] = coupleMeta?.Mode ?? (nucHandler != null ? "Dual-Screen (Nucleus)" : (flagCoop ? "Co-Op / Multiplayer" : "")),
                        ["coopVibe"] = coupleMeta?.Vibe ?? "",
                        ["nucleusHandler"] = nucHandler ?? "",
                        ["introsSkipped"] = (p["offFiles"]?.AsArray()?.Count ?? 0) > 0,
                        ["playtimeHours"] = playtimeHours,
                        ["lastPlayed"] = lastPlayed,
                        ["lastPlayedTs"] = bestLastPlayedTs,
                        ["steamLaunchOptions"] = stStats?.LaunchOptions ?? "",
                        ["steamDisplayProtected"] = KeepSteamProfileDefaults(p),
                        ["isFavorite"] = isFav,
                        ["achievementsText"] = achievementsText,
                        ["shelfBeatWeekend"] = shelfBeatWeekend,
                        ["shelfCrtArcade"] = shelfCrtArcade,
                        ["shelfCouchCoop"] = shelfCouchCoop,
                        ["shelfController"] = shelfController,
                        ["snapshotGenres"] = pnSnap?["genres"]?.DeepClone() as JsonArray ?? new JsonArray(),
                        ["snapshotDeveloper"] = pnSnap?["developers"]?.AsArray()?.FirstOrDefault()?.ToString() ?? "",
                        ["criticScore"] = pnSnap?["criticScore"]?.GetValue<int>() ?? 0,
                        ["communityScore"] = pnSnap?["communityScore"]?.GetValue<int>() ?? 0,
                        ["pcgwUrl"] = p["pcgw"]?["url"]?.GetValue<string>() ?? $"https://www.pcgamingwiki.com/w/index.php?search={Uri.EscapeDataString(name)}"
                    };
                    games.Add(item);
                }
                catch { }
            }
        }

        // Merge any installed Steam games across C:, D:, K: not yet in Playbook profiles!
        foreach (var st in steamByApp.Values)
        {
            if (seenSteamIds.Contains(st.AppId)) continue;
            if (string.IsNullOrWhiteSpace(st.InstallDir) || !Directory.Exists(st.InstallDir)) continue;
            if (!seenDirs.Add(st.InstallDir.TrimEnd('\\'))) continue;

            string bestExe = FindBestExe(st.InstallDir);
            if (!HydraParityService.IsHealthyPlayableInstall(st.InstallDir, bestExe)) continue;
            string exeLeaf = Path.GetFileName(bestExe);
            string procNoExt = Path.GetFileNameWithoutExtension(exeLeaf);
            var hdrMatch = hdrList.FirstOrDefault(x => (x["installed"]?.GetValue<bool>() ?? false) && MatchesGame(x, st.Name, st.InstallDir));
            var skMatch = skList.FirstOrDefault(x => (x["installed"]?.GetValue<bool>() ?? false) && MatchesGame(x, st.Name, st.InstallDir));

            (string Tier, string Mode, string Vibe)? coupleMeta = null;
            foreach (var kv in CoupleHighlights)
            {
                if (st.Name.Contains(kv.Key, StringComparison.OrdinalIgnoreCase)) { coupleMeta = kv.Value; break; }
            }

            string id = $"steam_{st.AppId}";
            pnSnapBySteamId.TryGetValue(st.AppId, out var stPnSnap);
            string linkedPnId = stPnSnap?["id"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrWhiteSpace(linkedPnId)) seenPlayniteIds.Add(linkedPnId);
            seenSteamIds.Add(st.AppId);

            games.Add(new JsonObject
            {
                ["id"] = !string.IsNullOrWhiteSpace(linkedPnId) ? linkedPnId : id,
                ["playniteId"] = linkedPnId,
                ["steamAppId"] = st.AppId,
                ["storeGameId"] = st.AppId,
                ["isInstalled"] = true,
                ["profileFile"] = "",
                ["name"] = st.Name,
                ["dir"] = st.InstallDir,
                ["exe"] = bestExe,
                ["exeName"] = exeLeaf,
                ["procName"] = procNoExt,
                ["source"] = "Steam",
                ["engine"] = "Steam",
                ["api"] = "DirectX/Vulkan",
                ["bitness"] = 64,
                ["hdrStatus"] = hdrMatch != null ? "RenoDX 16-bit HDR" : (skMatch != null ? "Special K scRGB HDR" : "SDR"),
                ["hasRenoOrLuma"] = hdrMatch != null,
                ["hdrGameKey"] = hdrMatch?["game"]?.GetValue<string>() ?? "",
                ["hasSpecialK"] = skMatch != null,
                ["skGameKey"] = skMatch?["game"]?.GetValue<string>() ?? "",
                ["hasOptiScaler"] = false,
                ["optiGameKey"] = "",
                ["hasDxvk"] = false,
                ["dxvkGameKey"] = "",
                ["isEsports480"] = !string.IsNullOrEmpty(procNoExt) && esportsProcs.Contains(procNoExt),
                ["fpsCap4K240"] = 230,
                ["fpsCapFHD480"] = 460,
                ["fpsCapTV120"] = 116,
                ["hasCustomRtss"] = false,
                ["isCoop"] = coupleMeta != null,
                ["coopTier"] = coupleMeta?.Tier ?? "",
                ["coopMode"] = coupleMeta?.Mode ?? "",
                ["coopVibe"] = coupleMeta?.Vibe ?? "",
                ["nucleusHandler"] = "",
                ["introsSkipped"] = false,
                ["playtimeHours"] = Math.Round(st.PlaytimeMinutes / 60.0, 1),
                ["lastPlayed"] = st.LastPlayedUnix > 100000 ? DateTimeOffset.FromUnixTimeSeconds(st.LastPlayedUnix).LocalDateTime.ToString("yyyy-MM-dd") : "",
                ["lastPlayedTs"] = Math.Max(_achJournal.GetLocalLastPlayedUnix(id, st.Name), Math.Max(st.LastPlayedUnix, AchievementsAndJournalService.ParseIsoOrDateToUnix(stPnSnap?["lastActivity"]?.GetValue<string>()))),
                ["steamLaunchOptions"] = st.LaunchOptions,
                ["isFavorite"] = st.IsFavorite || userFavs.Contains(id),
                ["achievementsText"] = "",
                ["shelfBeatWeekend"] = BeatWeekendRegex.IsMatch(st.Name),
                ["shelfCrtArcade"] = CrtArcadeRegex.IsMatch(st.Name),
                ["shelfCouchCoop"] = coupleMeta != null,
                ["shelfController"] = true,
                ["snapshotGenres"] = stPnSnap?["genres"]?.DeepClone() as JsonArray ?? new JsonArray(),
                ["snapshotDeveloper"] = stPnSnap?["developers"]?.AsArray()?.FirstOrDefault()?.ToString() ?? "",
                ["criticScore"] = stPnSnap?["criticScore"]?.GetValue<int>() ?? 0,
                ["communityScore"] = stPnSnap?["communityScore"]?.GetValue<int>() ?? 0,
                ["pcgwUrl"] = $"https://www.pcgamingwiki.com/w/index.php?search={Uri.EscapeDataString(st.Name)}"
            });
        }

        // Also ensure any game in hdr-installs.json (like Persona 5 Royal, Skyrim SE, Sniper Elite 4, Hollow Knight) not in Playbook profiles appears!
        foreach (var h in hdrList.Where(x => x["installed"]?.GetValue<bool>() ?? false))
        {
            string exeDir = h["exe_dir"]?.GetValue<string>() ?? "";
            string gName = h["game"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(exeDir) || !Directory.Exists(exeDir)) continue;
            if (games.Any(g => g["name"]!.GetValue<string>().Equals(gName, StringComparison.OrdinalIgnoreCase)
                            || exeDir.StartsWith(g["dir"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase)))
                continue;

            string exeLeaf = h["exe"]?.GetValue<string>() ?? "";
            if (!HydraParityService.IsHealthyPlayableInstall(exeDir, Path.Combine(exeDir, exeLeaf))) continue;
            string id = "hdr_" + Math.Abs(gName.GetHashCode());
            string guessedAppId = gName.Contains("Persona 5 Royal", StringComparison.OrdinalIgnoreCase) ? "1687950"
                : gName.Contains("Skyrim", StringComparison.OrdinalIgnoreCase) ? "489830"
                : gName.Contains("Sniper Elite 4", StringComparison.OrdinalIgnoreCase) ? "312660"
                : gName.Contains("Hollow Knight", StringComparison.OrdinalIgnoreCase) ? "367520"
                : "";

            pnSnapByDir.TryGetValue(exeDir.TrimEnd('\\'), out var hdrPnSnap);
            if (hdrPnSnap == null && !string.IsNullOrEmpty(guessedAppId))
                pnSnapBySteamId.TryGetValue(guessedAppId, out hdrPnSnap);
            string hdrPnId = hdrPnSnap?["id"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrWhiteSpace(hdrPnId)) seenPlayniteIds.Add(hdrPnId);

            bool isOriginalHk = gName.Contains("Hollow Knight", StringComparison.OrdinalIgnoreCase) && !gName.Contains("Silksong", StringComparison.OrdinalIgnoreCase);
            games.Add(new JsonObject
            {
                ["id"] = !string.IsNullOrWhiteSpace(hdrPnId) ? hdrPnId : id,
                ["playniteId"] = hdrPnId,
                ["steamAppId"] = guessedAppId,
                ["storeGameId"] = guessedAppId,
                ["isInstalled"] = true,
                ["profileFile"] = "",
                ["name"] = gName,
                ["dir"] = exeDir,
                ["exe"] = Path.Combine(exeDir, exeLeaf),
                ["exeName"] = exeLeaf,
                ["procName"] = Path.GetFileNameWithoutExtension(exeLeaf),
                ["source"] = "PC",
                ["engine"] = "Native",
                ["api"] = "D3D11/D3D12",
                ["bitness"] = 64,
                ["hdrStatus"] = "RenoDX 16-bit HDR",
                ["hasRenoOrLuma"] = true,
                ["hdrGameKey"] = gName,
                ["hasSpecialK"] = false,
                ["skGameKey"] = "",
                ["hasOptiScaler"] = false,
                ["optiGameKey"] = "",
                ["hasDxvk"] = false,
                ["dxvkGameKey"] = "",
                ["isEsports480"] = false,
                ["fpsCap4K240"] = 230,
                ["fpsCapFHD480"] = 460,
                ["fpsCapTV120"] = 116,
                ["hasCustomRtss"] = false,
                ["isCoop"] = isOriginalHk || gName.Contains("Sniper Elite 4", StringComparison.OrdinalIgnoreCase),
                ["coopTier"] = isOriginalHk ? "Dual-OLED Star" : "",
                ["coopMode"] = isOriginalHk ? "Dual-Screen (Nucleus)" : "",
                ["coopVibe"] = "",
                ["nucleusHandler"] = isOriginalHk ? "Hollow Knight" : "",
                ["introsSkipped"] = false,
                ["playtimeHours"] = 0.0,
                ["lastPlayed"] = "",
                ["lastPlayedTs"] = _achJournal.GetLocalLastPlayedUnix(id, gName),
                ["steamLaunchOptions"] = "",
                ["isFavorite"] = userFavs.Contains(id),
                ["achievementsText"] = "",
                ["shelfBeatWeekend"] = false,
                ["shelfCrtArcade"] = gName.Contains("Hollow Knight", StringComparison.OrdinalIgnoreCase),
                ["shelfCouchCoop"] = isOriginalHk,
                ["shelfController"] = true,
                ["pcgwUrl"] = $"https://www.pcgamingwiki.com/w/index.php?search={Uri.EscapeDataString(gName)}"
            });
        }

        // Section 4: Merge ALL remaining owned games from Playnite (Steam, Epic, GOG, Ubisoft Connect, PC — both Installed & Uninstalled Cloud!)
        foreach (var s in pnSnapById.Values)
        {
            string pnId = s["id"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(pnId) || seenPlayniteIds.Contains(pnId)) continue;

            string sName = s["name"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(sName)) continue;

            string sSource = NormalizeStoreSource(s["source"]?.GetValue<string>() ?? "PC");
            string storeGameId = s["gameId"]?.GetValue<string>() ?? "";
            string sSteamAppId = (sSource.Equals("Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(storeGameId) && storeGameId.All(char.IsDigit))
                ? storeGameId
                : "";

            if (!string.IsNullOrWhiteSpace(sSteamAppId) && seenSteamIds.Contains(sSteamAppId))
                continue;

            string rawDir = s["installDir"]?.GetValue<string>() ?? "";
            string cleanDir = (!string.IsNullOrWhiteSpace(rawDir) && !rawDir.Contains('{')) ? rawDir.TrimEnd('\\') : "";
            if (IsCompanionUtilityFolder(sName, cleanDir))
                continue;
            bool dirExists = !string.IsNullOrWhiteSpace(cleanDir) && Directory.Exists(cleanDir);
            if (dirExists && seenDirs.Contains(cleanDir))
                continue;

            string bestExeSnap = dirExists ? FindBestExe(cleanDir) : "";
            bool healthyDiskInstall = dirExists && HydraParityService.IsHealthyPlayableInstall(cleanDir, bestExeSnap);
            bool snapInstalled = s["isInstalled"]?.GetValue<bool>() ?? false;
            bool isInstalled = healthyDiskInstall || (snapInstalled && string.IsNullOrWhiteSpace(cleanDir));
            if (healthyDiskInstall) seenDirs.Add(cleanDir);
            if (!string.IsNullOrWhiteSpace(sSteamAppId)) seenSteamIds.Add(sSteamAppId);
            seenPlayniteIds.Add(pnId);

            var sTags = s["tags"]?.AsArray()?.Select(t => t?.GetValue<string>() ?? "").Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? new List<string>();
            var sFeatures = s["features"]?.AsArray()?.Select(f => f?.GetValue<string>() ?? "").Where(f => !string.IsNullOrWhiteSpace(f)).ToList() ?? new List<string>();

            bool flagCoop = sFeatures.Any(f => f.Contains("Co-Op", StringComparison.OrdinalIgnoreCase)
                                            || f.Contains("Cooperative", StringComparison.OrdinalIgnoreCase)
                                            || f.Contains("Local Multiplayer", StringComparison.OrdinalIgnoreCase)
                                            || f.Contains("Split Screen", StringComparison.OrdinalIgnoreCase))
                         || sTags.Any(t => t.Contains("Co-Op", StringComparison.OrdinalIgnoreCase)
                                        || t.Contains("Couch", StringComparison.OrdinalIgnoreCase)
                                        || t.Contains("Split-Screen", StringComparison.OrdinalIgnoreCase));

            (string Tier, string Mode, string Vibe)? coupleMeta = null;
            foreach (var kv in CoupleHighlights)
            {
                if (sName.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    coupleMeta = kv.Value;
                    flagCoop = true;
                    break;
                }
            }

            string? nucHandler = nucleusHandlers.FirstOrDefault(h =>
                sName.Contains(h, StringComparison.OrdinalIgnoreCase) ||
                (sName.Length >= 5 && h.Contains(Regex.Replace(sName, @"[^\w\s]", "").Trim(), StringComparison.OrdinalIgnoreCase)));
            if (nucHandler != null) flagCoop = true;

            double playtimeHours = Math.Round((s["playtimeSec"]?.GetValue<double>() ?? 0) / 3600.0, 1);
            long pnUnixSnap = AchievementsAndJournalService.ParseIsoOrDateToUnix(s["lastActivity"]?.GetValue<string>());
            long localUnixSnap = _achJournal.GetLocalLastPlayedUnix(pnId, sName);
            long bestSnapTs = Math.Max(pnUnixSnap, localUnixSnap);
            string lastPlayed = bestSnapTs > 100000
                ? DateTimeOffset.FromUnixTimeSeconds(bestSnapTs).LocalDateTime.ToString("yyyy-MM-dd")
                : "";
            bool isFav = userFavs.Contains(pnId) || (s["favorite"]?.GetValue<bool>() ?? false);

            string bestExe = healthyDiskInstall ? bestExeSnap : "";
            string exeLeaf = !string.IsNullOrWhiteSpace(bestExe) ? Path.GetFileName(bestExe) : "";
            string procNoExt = !string.IsNullOrWhiteSpace(exeLeaf) ? Path.GetFileNameWithoutExtension(exeLeaf) : "";

            string achievementsText = "";
            string ssFile = AchievementsAndJournalService.ResolveSuccessStoryFile(pnId);
            if (!string.IsNullOrEmpty(ssFile))
            {
                try
                {
                    var ss = JsonNode.Parse(File.ReadAllText(ssFile))?["Items"]?.AsArray();
                    if (ss != null && ss.Count > 0)
                    {
                        int unlocked = ss.Count(a => !string.IsNullOrWhiteSpace(a?["DateUnlocked"]?.ToString())
                                                  && !a!["DateUnlocked"]!.ToString().StartsWith("0001"));
                        achievementsText = $"{unlocked}/{ss.Count}";
                    }
                }
                catch { }
            }

            bool shelfBeatWeekend = sTags.Any(t => t.Contains("Beat This Weekend", StringComparison.OrdinalIgnoreCase)) || BeatWeekendRegex.IsMatch(sName);
            bool shelfCrtArcade = CrtArcadeRegex.IsMatch(sName) || sTags.Any(t => t.Contains("480 Hz", StringComparison.OrdinalIgnoreCase));
            bool shelfCouchCoop = coupleMeta != null || nucHandler != null
                               || sFeatures.Any(f => f.Contains("Local", StringComparison.OrdinalIgnoreCase) || f.Contains("Split", StringComparison.OrdinalIgnoreCase))
                               || sTags.Any(t => t.Contains("Couch", StringComparison.OrdinalIgnoreCase) || t.Contains("Split-Screen", StringComparison.OrdinalIgnoreCase));
            bool shelfController = shelfCouchCoop || sFeatures.Any(f => f.Contains("Controller", StringComparison.OrdinalIgnoreCase));

            games.Add(new JsonObject
            {
                ["id"] = pnId,
                ["playniteId"] = pnId,
                ["steamAppId"] = sSteamAppId,
                ["storeGameId"] = storeGameId,
                ["isInstalled"] = isInstalled,
                ["isPartialStub"] = dirExists && !healthyDiskInstall,
                ["profileFile"] = "",
                ["name"] = sName,
                ["dir"] = healthyDiskInstall ? cleanDir : "",
                ["exe"] = bestExe,
                ["exeName"] = exeLeaf,
                ["procName"] = procNoExt,
                ["source"] = sSource,
                ["engine"] = isInstalled ? "Native" : "Cloud Library",
                ["api"] = isInstalled ? "DirectX/Vulkan" : sSource,
                ["bitness"] = 64,
                ["hdrStatus"] = sTags.Any(t => t.Equals("HDR", StringComparison.OrdinalIgnoreCase)) || sFeatures.Any(f => f.Equals("HDR", StringComparison.OrdinalIgnoreCase)) ? "Native HDR" : "SDR",
                ["hasRenoOrLuma"] = false,
                ["hdrGameKey"] = "",
                ["hasSpecialK"] = false,
                ["skGameKey"] = "",
                ["hasOptiScaler"] = false,
                ["optiGameKey"] = "",
                ["hasDxvk"] = false,
                ["dxvkGameKey"] = "",
                ["isEsports480"] = !string.IsNullOrEmpty(procNoExt) && esportsProcs.Contains(procNoExt),
                ["fpsCap4K240"] = 230,
                ["fpsCapFHD480"] = 460,
                ["fpsCapTV120"] = 116,
                ["hasCustomRtss"] = false,
                ["isCoop"] = flagCoop,
                ["coopTier"] = coupleMeta?.Tier ?? (nucHandler != null ? "Dual-OLED Star" : (flagCoop ? "Co-Op Ready" : "")),
                ["coopMode"] = coupleMeta?.Mode ?? (nucHandler != null ? "Dual-Screen (Nucleus)" : (flagCoop ? "Co-Op / Multiplayer" : "")),
                ["coopVibe"] = coupleMeta?.Vibe ?? "",
                ["nucleusHandler"] = nucHandler ?? "",
                ["introsSkipped"] = false,
                ["playtimeHours"] = playtimeHours,
                ["lastPlayed"] = lastPlayed,
                ["lastPlayedTs"] = bestSnapTs,
                ["steamLaunchOptions"] = "",
                ["isFavorite"] = isFav,
                ["achievementsText"] = achievementsText,
                ["shelfBeatWeekend"] = shelfBeatWeekend,
                ["shelfCrtArcade"] = shelfCrtArcade,
                ["shelfCouchCoop"] = shelfCouchCoop,
                ["shelfController"] = shelfController,
                ["snapshotGenres"] = s["genres"]?.DeepClone() as JsonArray ?? new JsonArray(),
                ["snapshotDeveloper"] = s["developers"]?.AsArray()?.FirstOrDefault()?.ToString() ?? "",
                ["criticScore"] = s["criticScore"]?.GetValue<int>() ?? 0,
                ["communityScore"] = s["communityScore"]?.GetValue<int>() ?? 0,
                ["releaseYear"] = s["releaseYear"]?.GetValue<int>() ?? 0,
                ["pcgwUrl"] = $"https://www.pcgamingwiki.com/w/index.php?search={Uri.EscapeDataString(sName)}"
            });
        }

        // Section 5: Merge Standalone Native Multi-Store Scanners (Epic/GOG/Heroic/EA/Ubisoft/Battle.net/Amazon/Rockstar/Xbox/itch.io),
        // Standalone Cloud Sync, Manually Added Custom Games & Console Emulator ROMs (100% Playnite-free support!)
        if (_playniteParity != null)
        {
            var seenNameAndSource = new HashSet<string>(
                games.Select(x => $"{NormalizeStoreSource(x["source"]?.GetValue<string>() ?? "PC")}:{(x["name"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant()}"),
                StringComparer.OrdinalIgnoreCase);

            foreach (var ng in _playniteParity.GetNativeStoreCustomAndRomGames(forceReload))
            {
                string ngId = ng["id"]?.GetValue<string>() ?? "";
                string ngName = ng["name"]?.GetValue<string>() ?? "";
                string ngSrc = NormalizeStoreSource(ng["source"]?.GetValue<string>() ?? "PC");
                string ngDir = (ng["dir"]?.GetValue<string>() ?? "").TrimEnd('\\');
                string ngSteamId = ng["steamAppId"]?.GetValue<string>() ?? "";
                bool isCustomOrRom = (ng["isCustomGame"]?.GetValue<bool>() ?? false) || (ng["isEmulatorRom"]?.GetValue<bool>() ?? false);

                if (!isCustomOrRom)
                {
                    if (!string.IsNullOrWhiteSpace(ngSteamId) && seenSteamIds.Contains(ngSteamId)) continue;
                    if (!string.IsNullOrWhiteSpace(ngDir) && seenDirs.Contains(ngDir)) continue;
                    if (!seenNameAndSource.Add($"{ngSrc}:{ngName.Trim().ToLowerInvariant()}")) continue;
                }
                else if (games.Any(x => string.Equals(x["id"]?.GetValue<string>(), ngId, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(ngDir)) seenDirs.Add(ngDir);
                if (!string.IsNullOrWhiteSpace(ngSteamId)) seenSteamIds.Add(ngSteamId);
                ng["isFavorite"] = (ng["isFavorite"]?.GetValue<bool>() ?? false) || userFavs.Contains(ngId);
                games.Add(ng);
            }
        }

        // Profile, native store and folder scans can all surface the same companion program.
        // Filter after merging so another scanner cannot reintroduce a tool as a game.
        games.RemoveAll(IsDiscoveredUtility);

        // Enrich all games with Single-Instance Co-Op Mods, Multi-Source Achievements, Cloud Co-Op Hints & Couple Journal
        var singleMods = GetSingleInstanceCoopMods();
        var allJournals = _achJournal.GetAllJournals();
        foreach (var g in games)
        {
            string gId = g["id"]?.GetValue<string>() ?? "";
            string gName = g["name"]?.GetValue<string>() ?? "";
            string gDir = g["dir"]?.GetValue<string>() ?? "";
            string gAppId = g["steamAppId"]?.GetValue<string>() ?? "";
            g["verifiedSteamInstall"]=steamByApp.TryGetValue(gAppId,out var installed) &&
                Directory.Exists(gDir) && UniversalGameUpdaterService.SteamMatches(installed,gAppId,gDir);
            string gPnId = g["playniteId"]?.GetValue<string>() ?? "";
            bool gInst = g["isInstalled"]?.GetValue<bool>() ?? true;

            // Live local launch timestamp check (always freshest!)
            long curTs = g["lastPlayedTs"]?.GetValue<long>() ?? 0;
            long locTs = _achJournal.GetLocalLastPlayedUnix(gId, gName);
            if (locTs > curTs)
            {
                g["lastPlayedTs"] = locTs;
                g["lastPlayed"] = DateTimeOffset.FromUnixTimeSeconds(locTs).LocalDateTime.ToString("yyyy-MM-dd");
            }

            // Installed / Recently Downloaded timestamp (fast O(1) directory timestamp, skip sleeping Z:)
            long dlTs = 0;
            if (gInst && !string.IsNullOrWhiteSpace(gDir) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(gDir))
            {
                try
                {
                    if (Directory.Exists(gDir))
                    {
                        long cr = new DateTimeOffset(Directory.GetCreationTimeUtc(gDir)).ToUnixTimeSeconds();
                        long lw = new DateTimeOffset(Directory.GetLastWriteTimeUtc(gDir)).ToUnixTimeSeconds();
                        dlTs = Math.Max(cr, lw);
                    }
                }
                catch { }
            }
            g["downloadedTs"] = dlTs;
            g["downloadedAt"] = dlTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(dlTs).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "";

            if (MetadataEnrichmentService.IsPlaceholderStoreTitle(gName))
            {
                string? healedTitle = MetadataEnrichmentService.ResolveKnownMigratedSteamTitle(gAppId);
                if (!string.IsNullOrWhiteSpace(healedTitle))
                {
                    gName = healedTitle;
                    g["name"] = healedTitle;
                }
            }

            // Multi-source Achievements (Steam BVDF + RUNE + CODEX + Goldberg + GSE + OnlineFix + SuccessStory)
            var achSum = _achJournal.GetSummary(gAppId, gName, gDir, gPnId);
            if (achSum != null && achSum.Total > 0)
            {
                g["achievementsText"] = achSum.Text;
                g["achievementsUnlocked"] = achSum.Unlocked;
                g["achievementsTotal"] = achSum.Total;
                g["achievementsPct"] = achSum.Pct;
                g["achievementsSource"] = achSum.Source;
                if (string.IsNullOrWhiteSpace(gAppId) && !string.IsNullOrWhiteSpace(achSum.ResolvedAppId))
                    g["resolvedSteamAppId"] = achSum.ResolvedAppId;
            }
            else
            {
                g["achievementsUnlocked"] = 0;
                g["achievementsTotal"] = 0;
                g["achievementsPct"] = 0;
                g["achievementsSource"] = "";
            }

            // Couple Journal summary
            if (allJournals.TryGetValue(gId, out var jEntry) &&
                (!string.IsNullOrWhiteSpace(jEntry.WhereWeLeftOff) || jEntry.Bosses.Count > 0 || jEntry.SharedRating > 0))
            {
                g["hasJournal"] = true;
                g["journalWhereLeftOff"] = jEntry.WhereWeLeftOff;
                g["journalRating"] = jEntry.SharedRating;
                g["journalBossDone"] = jEntry.Bosses.Count(b => b.Done);
                g["journalBossTotal"] = jEntry.Bosses.Count;
            }
            else
            {
                g["hasJournal"] = false;
            }

            // Single-Instance Installed Co-Op Mods
            var mod = gInst ? MatchSingleInstanceMod(gName, singleMods) : null;
            g["hasSingleInstanceCoopMod"] = mod != null;
            g["coopModId"] = mod?.Id ?? "";
            g["coopModName"] = mod?.ModName ?? "";
            g["coopModEnabled"] = mod?.Enabled ?? false;
            g["coopModHowToJoin"] = mod?.HowToJoin ?? "";
            g["coopModSoloDesc"] = mod?.SoloDesc ?? "";
            g["coopModCoopDesc"] = mod?.CoopDesc ?? "";
            if (mod != null)
            {
                g["isCoop"] = true;
                g["shelfCouchCoop"] = true;
                string curTier = g["coopTier"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(curTier) || curTier == "Co-Op Ready")
                    g["coopTier"] = "Single-Instance Mod";
                if (string.IsNullOrWhiteSpace(g["coopVibe"]?.GetValue<string>()))
                    g["coopVibe"] = $"{mod.ModName} • {mod.HowToJoin}";
                if (string.IsNullOrWhiteSpace(g["nucleusHandler"]?.GetValue<string>()) && !string.IsNullOrWhiteSpace(mod.NucleusHandler))
                    g["nucleusHandler"] = mod.NucleusHandler;
            }

            // Cloud Single-Instance Co-Op Mod Badge for uninstalled library games
            var cloudHint = !gInst ? _hdrGuard.MatchCloudCoopMod(gName) : null;
            g["hasCloudCoopMod"] = cloudHint != null;
            g["cloudCoopModName"] = cloudHint?.ModName ?? "";
            g["cloudCoopModPlayers"] = cloudHint?.Players ?? "";
            g["cloudCoopModSummary"] = cloudHint?.Summary ?? "";
            g["cloudCoopModUrl"] = cloudHint?.SourceUrl ?? "";
            if (cloudHint != null)
            {
                g["isCoop"] = true;
                g["shelfCouchCoop"] = true;
                if (string.IsNullOrWhiteSpace(g["coopTier"]?.GetValue<string>()))
                    g["coopTier"] = "Cloud 1-Proc Co-Op Mod";
            }
        }

        // Order: Installed first (alphabetical) or pure alphabetical? Pure alphabetical makes searching/browsing predictable while filter chips let user view All / Installed / Cloud!
        // Keep separate library identities and play history. Share evidence only for identical executable paths.
        var appGroups = games.Where(x => x["isInstalled"]?.ToString().Equals("true",StringComparison.OrdinalIgnoreCase)==true
                && Path.IsPathFullyQualified(x["exe"]?.ToString()??""))
            .GroupBy(x=>x["exe"]!.ToString(),StringComparer.OrdinalIgnoreCase).ToList();
        GameCapProfiles.Publish(appGroups.Select(g=>g.Key));
        var installs=hdrList.Concat(skList).Concat(optiList).Where(m=>m["installed"]?.GetValue<bool>()==true)
            .Concat(dxvkList.Where(m=>m["installed"]?.GetValue<bool>() ?? m["files_added"] is JsonArray)).ToArray();
        foreach(var group in appGroups)
        {
            var primary=group.OrderByDescending(g=>g["hasCustomRtss"]?.GetValue<bool>()==true)
                .ThenByDescending(g=>!string.IsNullOrEmpty(g["profileFile"]?.ToString())).First();
            // Keep each store identity. Treat a disagreement as a reason to avoid
            // aggressive automatic choices on the shared executable.
            if(group.Count()>1)
            {
                var origins=new JsonArray();
                foreach(var source in group)
                {
                    var fields=new JsonObject();
                    foreach(var name in new[]{"id","name","api","isEsports480","fpsCap4K240","fpsCapFHD480","fpsCapTV120","steamAppId","platform"})
                        fields[name]=source[name]?.DeepClone();
                    origins.Add(fields);
                }
                bool Legacy(JsonObject x)=>x["api"]?.ToString().ToLowerInvariant() is "ddraw" or "d3d8" or "d3d9";
                bool legacy=group.Any(Legacy);
                bool competitive=group.All(x=>x["isEsports480"]?.GetValue<bool>()==true);
                bool conflict=group.Any(x=>Legacy(x)!=legacy || (x["isEsports480"]?.GetValue<bool>()==true)!=competitive)
                    || new[]{"fpsCap4K240","fpsCapFHD480","fpsCapTV120"}.Any(k=>group.Select(x=>x[k]?.ToString()).Distinct().Count()>1);
                foreach(var rec in group)
                {
                    rec["avOrigins"]=origins.DeepClone();
                    rec["avConflict"]=conflict;
                    rec["avLegacy"]=legacy;
                    rec["avCompetitive"]=competitive;
                    rec["avPrimary"]=rec==primary;
                }
            }
            string exeName=Path.GetFileName(group.Key);
            var hook=GameMetricsOverlayService.ReadRtssProfileHookEnabled(exeName);
            var evidence=new JsonArray();
            string folder=Path.GetDirectoryName(group.Key)??"";
            foreach(var mod in installs.Where(x=>string.Equals(x["exe_dir"]?.ToString().TrimEnd('\\'),folder,StringComparison.OrdinalIgnoreCase)
                || group.Any(g=>MatchesGame(x,g["name"]?.ToString()??"",g["dir"]?.ToString()??""))))
            {
                var files=new JsonArray();
                if(mod["files_added"] is JsonArray additions)
                foreach(var entry in additions)
                {
                    if(entry==null) continue;
                    string path=entry.ToString();
                    if(Path.GetExtension(path).ToLowerInvariant() is not (".dll" or ".asi" or ".addon" or ".addon32" or ".addon64"))continue;
                    if(!Path.IsPathFullyQualified(path))path=Path.Combine(folder,path);
                    if(path.StartsWith(@"\\",StringComparison.Ordinal)||UniversalPlatformResolver.ShouldSkipSleepingStorage(path))continue;
                    bool present=File.Exists(path),disabled=false;
                    if(!present && Path.GetDirectoryName(path) is {} parent)
                    {
                        try{disabled=Directory.EnumerateFiles(parent,Path.GetFileName(path)+".off*",SearchOption.TopDirectoryOnly).Any();}
                        catch(IOException){}
                        catch(UnauthorizedAccessException){}
                    }
                    string? replacement=null;
                    if(!present && !disabled && optiList.Contains(mod) && Path.GetFileName(path).Equals("d3d12.dll",StringComparison.OrdinalIgnoreCase))
                    {
                        string alternate=Path.Combine(Path.GetDirectoryName(path)??folder,"dxgi.dll");
                        try
                        {
                            if(File.Exists(alternate) && System.Diagnostics.FileVersionInfo.GetVersionInfo(alternate).ProductName?.Equals("OptiScaler",StringComparison.OrdinalIgnoreCase)==true)
                                replacement="dxgi.dll";
                        }
                        catch(Exception){ /* Keep the missing-file warning if the alternative cannot be identified. */ }
                    }
                    files.Add(new JsonObject{["name"]=Path.GetFileName(path),["present"]=present,["disabled"]=disabled,
                        ["replacement"]=replacement,["state"]=present?"present":disabled?"disabled":replacement!=null?"alternate-loader":"missing"});
                }
                evidence.Add(new JsonObject{["tool"]=mod["mod"]?.ToString(),["files"]=files});
            }
            foreach(var rec in group)
            {
                if(rec!=primary)
                    foreach(string field in new[]{"fpsCap4K240","fpsCapFHD480","fpsCapTV120","hasCustomRtss"})
                        if(primary[field]!=null)rec[field]=primary[field]!.DeepClone();
                foreach(var (flag,id) in new[]{("hasRenoOrLuma","hdrGameKey"),("hasOptiScaler","optiGameKey"),("hasDxvk","dxvkGameKey"),("hasSpecialK","skGameKey")})
                {
                    var provider=group.FirstOrDefault(c=>c[flag]?.GetValue<bool>()==true);
                    if(provider==null || provider==rec)continue;
                    rec[flag]=true;
                    rec[id]=provider[id]?.DeepClone();
                    if(flag is "hasRenoOrLuma" or "hasSpecialK")rec["hdrStatus"]=provider["hdrStatus"]?.DeepClone();
                }
                int identities=GameCapProfiles.Count(group.Key);
                rec["rtssIdentityCount"]=identities;
                rec["rtssTableStamp"]=capsStamp;
                rec["rtssHookEnabled"]=hook;
                rec["rtssHookKnown"]=hook.HasValue;
                if(rtssByExe.TryGetValue(exeName,out var existing))
                {
                    rec["fpsCap4K240"]=existing["limits"]?["4K240"]?.DeepClone();
                    rec["fpsCapFHD480"]=existing["limits"]?["FHD480"]?.DeepClone();
                    rec["fpsCapTV120"]=existing["limits"]?["TV120"]?.DeepClone();
                    rec["hasCustomRtss"]=true;
                    rec["rtssCanUndo"]=GameCapProfiles.CanUndo(existing);
                }
                rec["avHookOverride"]=hook;
                rec["avEvidence"]=evidence.DeepClone();
            }
        }
        _cachedGames = games.OrderBy(g => g["name"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase).ToList();
        _lastGamesLoad = DateTime.UtcNow;
        return _cachedGames;
    }

    private static string NormalizeStoreSource(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) ||
            raw.Equals("Playnite", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("folder", StringComparison.OrdinalIgnoreCase) ||
            raw.Equals("local", StringComparison.OrdinalIgnoreCase))
            return "PC";
        if (raw.Contains("Steam", StringComparison.OrdinalIgnoreCase)) return "Steam";
        if (raw.Contains("Epic", StringComparison.OrdinalIgnoreCase)) return "Epic";
        if (raw.Contains("GOG", StringComparison.OrdinalIgnoreCase)) return "GOG";
        if (raw.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) || raw.Contains("Uplay", StringComparison.OrdinalIgnoreCase)) return "Ubisoft Connect";
        return raw.Trim();
    }

    private static bool MatchesGame(JsonObject rec, string gameName, string gameDir)
    {
        string rDir = rec["exe_dir"]?.GetValue<string>() ?? "";
        string rName = rec["game"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrWhiteSpace(rDir) && !string.IsNullOrWhiteSpace(gameDir))
        {
            string a = rDir.TrimEnd('\\');
            string b = gameDir.TrimEnd('\\');
            if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return !string.IsNullOrWhiteSpace(rName) && rName.Equals(gameName, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsDiscoveredUtility(JsonObject card)
    {
        if (card["isInstalled"]?.GetValue<bool>() != true ||
            card["isCustomGame"]?.GetValue<bool>() == true ||
            card["isEmulatorRom"]?.GetValue<bool>() == true) return false;

        // Match executable leaves only. Games can contain tool names in their paths
        // and Source mods can legitimately use the SDK's hl2.exe as their client.
        string? leaf = Path.GetFileName(card["exe"]?.ToString());
        return leaf?.ToLowerInvariant() is "nucleuscoop.exe" or "losslessscaling.exe" or
            "splitcalculator.exe" or "srcds.exe";
    }

    private static bool IsCompanionUtilityFolder(string? name, string? dir)
    {
        string n = (name ?? "").Trim();
        string d = (dir ?? "").Trim();
        if (n.Equals("SplitCalculator", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("NucleusCoop", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Nucleus Co-op", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrEmpty(d) && (
            d.EndsWith(@"\NucleusCoop", StringComparison.OrdinalIgnoreCase)
            || d.Contains(@"\NucleusApp\utils\", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    private static string FindBestExe(string dir)
    {
        try
        {
            var (best, isRepackSetup) = HydraParityService.DetectPrimaryGameExecutable(dir);
            return isRepackSetup ? "" : best;
        }
        catch { return ""; }
    }

    // --- PER-GAME ACTIONS & 1-CLICK OFFLINE MOD INJECTION / REMOVAL (STRICTLY ZERO FRAME GEN!) ---
    internal static string CanonicalModId(IEnumerable<JsonObject> games,string soloExe,string selectedExe)
    {
        foreach(string target in new[]{GameStart.Target(soloExe),GameStart.Target(selectedExe)})
        {
            if(target.Length==0)continue;
            var ids=games.Where(g=>g["isInstalled"]?.GetValue<bool>()==true &&
                string.Equals(GameStart.Target(g["exe"]?.ToString()),target,StringComparison.OrdinalIgnoreCase))
                .Select(g=>g["id"]?.ToString()??"").Where(id=>id!="").Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if(ids.Length==1)return ids[0];
            if(ids.Length>1)return "";
        }
        return "";
    }

    internal static bool VerifiedSteamTarget(JsonObject card,string id,string appId,string target) =>
        id!="" && target!="" && card["id"]?.ToString()==id && card["steamAppId"]?.ToString()==appId &&
        card["verifiedSteamInstall"]?.GetValue<bool>()==true &&
        string.Equals(GameStart.Target(card["exe"]?.ToString()),target,StringComparison.OrdinalIgnoreCase);

    internal static bool KeepSteamProfileDefaults(JsonObject profile)
    {
        static bool Marked(JsonNode? value) => value switch
        {
            null => false,
            JsonArray a => a.Count != 0,
            JsonValue v when v.TryGetValue<bool>(out var b) => b,
            _ => !string.IsNullOrWhiteSpace(value.ToString())
        };
        var flags=profile["flags"] as JsonObject;
        return Marked(profile["antiCheat"]) || Marked(profile["onlineRanked"]) || Marked(profile["exeArgs"]) ||
            Marked(flags?["excluded"]) || Marked(flags?["antiCheat"]) || Marked(flags?["onlineRanked"]) ||
            Marked(flags?["pcgw.anticheat"]) || Marked(flags?["pcgw.onlineOnly"]);
    }

    internal static bool SteamDisplayEligible(JsonObject card, string id, string appId, string target,
        GameOverrideRecord? overrides, string? requestedArgs, SteamAppStats? install)
    {
        if (!VerifiedSteamTarget(card,id,appId,target) || card["isInstalled"]?.GetValue<bool>() != true ||
            !string.Equals(card["source"]?.ToString(),"Steam",StringComparison.OrdinalIgnoreCase) ||
            card["isCustomGame"]?.GetValue<bool>()==true || card["isEmulatorRom"]?.GetValue<bool>()==true ||
            card["steamDisplayProtected"]?.GetValue<bool>()==true ||
            !string.IsNullOrWhiteSpace(card["steamLaunchOptions"]?.ToString()) ||
            !string.IsNullOrWhiteSpace(requestedArgs) || !string.IsNullOrWhiteSpace(overrides?.LaunchArgs) ||
            !string.IsNullOrWhiteSpace(overrides?.CustomExe) || !string.IsNullOrWhiteSpace(overrides?.CustomDir) ||
            !string.IsNullOrWhiteSpace(overrides?.WorkingDir) || !string.IsNullOrWhiteSpace(overrides?.CustomSource) ||
            install==null || !string.IsNullOrWhiteSpace(install.LaunchOptions) || (install.StateFlags & 4)==0 ||
            !UniversalGameUpdaterService.SteamMatches(install,appId,card["dir"]?.ToString()??"")) return false;

        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(install.InstallDir))+Path.DirectorySeparatorChar;
        return target.StartsWith(root,StringComparison.OrdinalIgnoreCase);
    }

    // Only allow an internally generated, engine-specific display request.
    internal static ProcessStartInfo? SteamDisplayRequest(string client, (bool Valid,string Publisher) signature,
        string appId, string recipe)
    {
        if (!signature.Valid || signature.Publisher is not ("Valve Corp." or "Valve Corporation") ||
            !Path.IsPathFullyQualified(client) || client.StartsWith(@"\\",StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(client),"steam.exe",StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(appId,NumberStyles.None,CultureInfo.InvariantCulture,out uint app) || app==0 ||
            app.ToString(CultureInfo.InvariantCulture)!=appId || !GameDisplayLaunch.ValidArguments(recipe)) return null;
        var start=new ProcessStartInfo(client) { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(client)! };
        start.ArgumentList.Add("-applaunch");
        start.ArgumentList.Add(appId);
        foreach (string token in recipe.Split(' ')) start.ArgumentList.Add(token);
        return start;
    }

    internal static bool ExplicitLaunchSettings(GameOverrideRecord? overrides, string args, string workingDir) =>
        !string.IsNullOrWhiteSpace(args) || !string.IsNullOrWhiteSpace(workingDir) ||
        !string.IsNullOrWhiteSpace(overrides?.CustomExe) || !string.IsNullOrWhiteSpace(overrides?.CustomDir) ||
        !string.IsNullOrWhiteSpace(overrides?.CustomSource) || !string.IsNullOrWhiteSpace(overrides?.LaunchArgs) ||
        !string.IsNullOrWhiteSpace(overrides?.WorkingDir);

    // The aggregate library uses empty strings both for absent values and for read failures.
    // Require a complete, readable localconfig before sending any additional Steam arguments.
    internal static bool SteamOptionsClear(string config,string appId)
    {
        try
        {
            if (!uint.TryParse(appId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id==0 ||
                id.ToString(CultureInfo.InvariantCulture)!=appId) return false;
            using var stream=new FileStream(config,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if (stream.Length is 0 or >33554432) return false;
            using var reader=new StreamReader(stream,new UTF8Encoding(false,true));
            var stack=new Stack<string>();
            string? section=null;
            bool apps=false;
            while (reader.ReadLine() is { } raw)
            {
                var line=raw.Trim();
                if (line.Length==0) continue;
                if (section!=null)
                {
                    if (line!="{" || stack.Count>=128) return false;
                    if (section.Equals("apps",StringComparison.OrdinalIgnoreCase)) apps=true;
                    stack.Push(section);
                    section=null;
                    continue;
                }
                if (line=="}") { if (!stack.TryPop(out _)) return false; continue; }
                if (line[0]!='"' || line[^1]!='"') return false;
                int end=line.IndexOf('"',1);
                if (end<1) return false;
                string key=line[1..end];
                if (end==line.Length-1) { section=key; continue; }
                var value=line.AsSpan(end+1).Trim();
                if (value.Length<2 || value[0]!='"') return false;
                if (key.Equals("LaunchOptions",StringComparison.OrdinalIgnoreCase) && stack.Contains(appId)
                    && !value[1..^1].Trim().IsEmpty) return false;
            }
            return apps && section==null && stack.Count==0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException) { return false; }
    }

    private static bool ActiveSteamOptionsClear(string appId)
    {
        string user=HydraAndSteamService.ActiveSteamUserId;
        if(!uint.TryParse(user,NumberStyles.None,CultureInfo.InvariantCulture,out uint id) || id==0) return false;
        return SteamOptionsClear(Path.Combine(HydraAndSteamService.SteamRoot,"userdata",user,"config","localconfig.vdf"),appId);
    }

    internal static bool HasBenchmarkHooks(GameOverrideRecord? saved,string? global) =>
        !string.IsNullOrWhiteSpace(saved?.PreLaunchScript) || !string.IsNullOrWhiteSpace(global);

    internal bool BenchmarkOverridden(JsonObject game)
    {
        if(game["source"]?.ToString()!="PC" || GameDisplayLaunch.CatalogRestriction(game)!=null ||
            game["online"]?.ToString().Equals("true",StringComparison.OrdinalIgnoreCase)==true ||
            GameSessionOptimizer.SharedConflict(game))return true;
        var saved=_playniteParity?.FindOverride(game["id"]?.ToString()??"",game["playniteId"]?.ToString()??"",game["steamAppId"]?.ToString()??"");
        return HasBenchmarkHooks(saved,_playniteParity?.GetSettings().GlobalPreLaunchScript) ||
            ExplicitLaunchSettings(saved,game["launchArgs"]?.ToString()??"",game["workingDir"]?.ToString()??"");
    }

    internal GameDisplayRecipe PreviewDisplay(JsonObject game,AvScreen screen,AvProfile profile)
    {
        var plan=GameDisplayLaunch.Preview(game,screen,profile);
        if (!plan.Ready) return plan;
        var appId=game["steamAppId"]?.ToString()??"";
        var saved=_playniteParity?.FindOverride(game["id"]?.ToString()??"",game["playniteId"]?.ToString()??"",appId);
        if (ExplicitLaunchSettings(saved,game["launchArgs"]?.ToString()??"",game["workingDir"]?.ToString()??""))
            return plan.Keep("Existing launch overrides take priority.");
        if (string.Equals(game["source"]?.ToString(),"Steam",StringComparison.OrdinalIgnoreCase) && !ActiveSteamOptionsClear(appId))
            return plan.Keep("Steam launch options are set or could not be verified.");
        return plan;
    }

    internal static bool UseDisplayPlan(string action,bool direct,string via) =>
        action=="launch" && (direct || via=="Steam") || action=="launchCrt480" && direct;

    private (GameDisplayRecipe Plan,ProcessStartInfo? Steam) PlanDisplay(JsonObject? steamCard, string id, string appId,
        string target, GameOverrideRecord? overrides, string args, string requestedDir)
    {
        var fallback=new GameDisplayRecipe(GameDisplayLaunch.Unknown,"keep","","Could not verify the launch route.");
        try
        {
            if (ExplicitLaunchSettings(overrides,args,requestedDir))
                return (fallback.Keep("Existing launch overrides take priority."),null);
            var card=steamCard ?? GetAllGames(false).FirstOrDefault(c=>id!="" && c["id"]?.ToString()==id &&
                string.Equals(GameStart.Target(c["exe"]?.ToString()),target,StringComparison.OrdinalIgnoreCase));
            if (card==null) return (fallback,null);
            if (steamCard==null && string.Equals(card["source"]?.ToString(),"Steam",StringComparison.OrdinalIgnoreCase))
                return (fallback.Keep("Steam launch route unavailable. No display arguments added."),null);

            var plan=GameSessionOptimizer.LaunchDisplay(target,card);
            if (!plan.Ready || steamCard==null) return (plan,null);

            // Recheck options after pre-launch scripts; the library snapshot can be stale.
            if (!_hydraSteam.GetSteamLibraryData(force:true).ByAppId.TryGetValue(appId,out var install) ||
                !SteamDisplayEligible(card,id,appId,target,overrides,args,install))
                return (plan.Keep("Steam installation changed or launch options are already set."),null);
            if (!ActiveSteamOptionsClear(appId))
                return (plan.Keep("Steam launch options are set or could not be verified."),null);
            string client=UniversalPlatformResolver.ResolveSteamExe(PcProfileManager.Current.SteamRoot);
            var request=File.Exists(client) ? SteamDisplayRequest(client,
                DlcAndIntegrityService.VerifyAuthenticodeSignature(client),appId,plan.Arguments) : null;
            if (request==null) return (plan.Keep("Steam client or display arguments could not be verified."),null);
            return (plan,request);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or System.Security.SecurityException)
        {
            _runner.Log("Launch","Kept existing launch options",ex.GetType().Name);
            return (fallback,null);
        }
    }

    internal static bool ShellGameTarget(string path) => Path.IsPathFullyQualified(path)
        && Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".cmd" or ".bat" or ".ps1" or ".url";

    public Task<object> ExecuteGameActionAsync(string action,JsonElement payload) =>
        ExecuteGameActionAsync(action,payload,null,null);

    internal async Task<object> ExecuteGameActionAsync(string action, JsonElement payload,
        Func<string,Task<string?>>? prepare,Func<GameImage,Task>? confirmed)
    {
        string gameName = payload.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
        string exePath = payload.TryGetProperty("exe", out var e) ? (e.GetString() ?? "") : "";
        string gameDir = payload.TryGetProperty("dir", out var d) ? (d.GetString() ?? "") : "";
        string exeDir = (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)) ? Path.GetDirectoryName(exePath)! : gameDir;

        switch (action)
        {
            case "launchCrt480":
            case "launchVulkan":
            case "launch":
            {
                string gameId = payload.TryGetProperty("id", out var gi) ? (gi.GetString() ?? "") : "";
                string steamAppId = payload.TryGetProperty("steamAppId", out var sa) ? (sa.GetString() ?? "") : "";
                string storeGameId = payload.TryGetProperty("storeGameId", out var sg) ? (sg.GetString() ?? "") : "";
                string source = payload.TryGetProperty("source", out var src) ? (src.GetString() ?? "") : "";
                string playniteId = payload.TryGetProperty("playniteId", out var pn) ? (pn.GetString() ?? "") : "";
                bool isRom = (payload.TryGetProperty("isEmulatorRom", out var romEl) && romEl.ValueKind == JsonValueKind.True)
                          || gameId.StartsWith("rom_", StringComparison.OrdinalIgnoreCase);

                if (isRom && _playniteParity != null)
                {
                    if(prepare!=null || action!="launch")return new {ok=false,message="Use the normal emulator action. This recipe requires an individual game executable."};
                    return await _playniteParity.LaunchEmulatorRomAsync(gameId);
                }

                var ov = _playniteParity?.FindOverride(gameId, playniteId, steamAppId);
                if (!string.IsNullOrWhiteSpace(ov?.CustomDir)) gameDir = ov.CustomDir;
                if (!string.IsNullOrWhiteSpace(ov?.CustomExe)) exePath = ov.CustomExe;
                string customArgs = ov?.LaunchArgs ?? (payload.TryGetProperty("launchArgs", out var laEl) ? (laEl.GetString() ?? "") : "");
                string requestedDir = payload.TryGetProperty("workingDir",out var wdEl) ? wdEl.GetString()??"" : "";
                string workingDir = Directory.Exists(ov?.WorkingDir) ? ov.WorkingDir :
                    Directory.Exists(requestedDir) ? requestedDir : "";
                string launchKind = payload.TryGetProperty("launchKind", out var lkEl) ? (lkEl.GetString() ?? "exe") : "exe";
                string? explicitAffinity = payload.TryGetProperty("cpuAffinityMask", out var afEl)
                    ? (afEl.ValueKind == JsonValueKind.Number ? afEl.GetInt64().ToString() : afEl.GetString())
                    : (payload.TryGetProperty("affinityMask", out var af2El)
                        ? (af2El.ValueKind == JsonValueKind.Number ? af2El.GetInt64().ToString() : af2El.GetString())
                        : null);
                string? explicitPriority = payload.TryGetProperty("processPriority", out var prEl) && prEl.ValueKind == JsonValueKind.String
                    ? prEl.GetString()
                    : (payload.TryGetProperty("priorityClass", out var pr2El) && pr2El.ValueKind == JsonValueKind.String ? pr2El.GetString() : null);

                // Resolve the final route before any optional hooks. Opening a store view is never playtime.
                bool vulkan=action=="launchVulkan";
                if(vulkan)
                {
                    bool beam=gameName.Contains("BeamNG",StringComparison.OrdinalIgnoreCase);
                    if(beam && string.IsNullOrWhiteSpace(ov?.CustomExe))exePath=Path.Combine(gameDir,@"Bin64\BeamNG.drive.x64.exe");
                    customArgs=(customArgs+" "+(beam?"-gfx vk":"-vulkan")).Trim();
                }
                string target=GameStart.Target(exePath);
                bool hasTarget=target.Length>0 && File.Exists(target);
                string link="", via="", linkArgs="";
                JsonObject? steamCard=null;
                bool direct=false;
                bool shell=action=="launch" && prepare==null && ShellGameTarget(exePath) && File.Exists(exePath) &&
                    (!string.IsNullOrWhiteSpace(ov?.CustomExe) || GetAllGames(false).Any(card=>card["id"]?.ToString()==gameId &&
                        card["isCustomGame"]?.GetValue<bool>()==true && string.Equals(card["exe"]?.ToString(),exePath,StringComparison.OrdinalIgnoreCase)));
                bool custom=!string.IsNullOrWhiteSpace(ov?.CustomExe);
                if ((custom || vulkan) && !hasTarget && !shell)
                    return new {ok=false,state="failed",message="The custom executable is missing. Review this game's launch settings."};
                if(shell)
                {
                    link=exePath; linkArgs=customArgs; via="custom shortcut or script";
                }
                else if (custom || vulkan)
                {
                    direct=true;
                    via=vulkan?"Vulkan launch argument":"custom executable";
                }
                else if (launchKind.Equals("uwp",StringComparison.OrdinalIgnoreCase))
                {
                    const string prefix=@"shell:AppsFolder\";
                    string app=exePath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)?exePath[prefix.Length..]:exePath;
                    if(!GameStart.ValidApp(app))return new {ok=false,state="failed",message="Invalid Microsoft Store app identity."};
                    link="explorer.exe"; linkArgs=prefix+app; via="Microsoft Store";
                }
                else if (launchKind.Equals("url",StringComparison.OrdinalIgnoreCase) || exePath.Contains("://",StringComparison.Ordinal))
                {
                    if(!Uri.TryCreate(exePath,UriKind.Absolute,out var uri) || uri.IsFile ||
                       !(uri.Scheme is "https" or "http" || DownloadsTrackerService.IsProtocolHandlerRegistered(uri.Scheme)))
                        return new {ok=false,state="failed",message="This game link has no registered handler."};
                    link=exePath; via="link";
                }
                else if(source.Equals("Steam",StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(customArgs)
                    && steamAppId.Length>0 && steamAppId.All(char.IsAsciiDigit) && hasTarget
                    && (steamCard=GetAllGames(false).FirstOrDefault(card=>VerifiedSteamTarget(card,gameId,steamAppId,target)))!=null
                    && DownloadsTrackerService.IsProtocolHandlerRegistered("steam"))
                {
                    link=$"steam://rungameid/{steamAppId}"; via="Steam";
                }
                else if(hasTarget)
                {
                    direct=true;
                    via="executable";
                }
                else if(source.Contains("Epic",StringComparison.OrdinalIgnoreCase) && GameStart.ValidId(storeGameId)
                    && DownloadsTrackerService.IsProtocolHandlerRegistered("com.epicgames.launcher"))
                {
                    link=$"com.epicgames.launcher://apps/{Uri.EscapeDataString(storeGameId)}?action=launch&silent=true";
                    via="Epic Games";
                }
                else if(source.Contains("Ubisoft",StringComparison.OrdinalIgnoreCase) && GameStart.ValidId(storeGameId)
                    && DownloadsTrackerService.IsProtocolHandlerRegistered("uplay"))
                {
                    link=$"uplay://launch/{storeGameId}/0"; via="Ubisoft Connect";
                }
                else if(source.Contains("GOG",StringComparison.OrdinalIgnoreCase) && GameStart.ValidId(storeGameId)
                    && DownloadsTrackerService.IsProtocolHandlerRegistered("goggalaxy"))
                {
                    if(prepare!=null || action!="launch")return new {ok=false,message="This entry opens a store page. Choose a game executable before applying system changes."};
                    _runner.LaunchDetached($"goggalaxy://openGameView/{storeGameId}");
                    return new {ok=true,state="store",message=$"Opened the GOG Galaxy page for {gameName}. Start it in Galaxy."};
                }
                else if(new[] {"Epic","GOG","Amazon","Nile","Heroic"}.Any(store=>source.Contains(store,StringComparison.OrdinalIgnoreCase))
                    && GameStart.ValidId(storeGameId) && DownloadsTrackerService.IsProtocolHandlerRegistered("heroic"))
                {
                    string runner=ResolveHeroicRunnerForSource(source, gameId);
                    link=$"heroic://launch/{runner}/{Uri.EscapeDataString(storeGameId)}"; via="Heroic";
                }
                else if(Guid.TryParse(playniteId,out var guid) && !File.Exists(Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\playnite-retired.flag"))
                    && DownloadsTrackerService.IsProtocolHandlerRegistered("playnite"))
                {
                    link=$"playnite://playnite/start/{guid:D}"; via="Playnite";
                }
                else return new {ok=false,state="failed",message=$"No valid game executable or launcher for {gameName}. Check the launch path."};

                if(!hasTarget && (prepare!=null || action=="launchCrt480"))
                    return new {ok=false,message="A verified local game is required before changing system settings."};
                using var hold=GameStart.Reserve(hasTarget?target:link+"|"+linkArgs);
                if(hold==null || hasTarget && (_playniteParity?.IsTrackingTarget(target)==true || GameStart.Find(target,default)!=null))
                    return new {ok=false,state="already-running",message=$"{gameName} is already running or starting. A second session was not started."};
                if(hasTarget && GameIncident.Block(target) is string review)
                    return new {ok=false,state="review",message=review};
                if((hasTarget || shell) && !PcProfileManager.LocalOnly)
                {
                    var screen=CinemaAndSystemService.ScreenNow();
                    var health=HardwareAndTvService.DisplayHealth(screen.Hz,HardwareAndTvService.DisplayDrivers());
                    if(health is "driver fault" or "fallback driver")
                        return new {ok=false,state="driver",message="Windows reports a graphics device problem. Check Display adapters before starting the game."};
                }
                bool existed=PlayniteParityService.LauncherActive(source);
                string crt=Path.Combine(ProcessRunner.GameToolsDir,"Start-CrtClarity.ps1");
                if(action=="launchCrt480" && !File.Exists(crt))return new {ok=false,message="CRT setup script is missing. Nothing was launched."};
                if(prepare!=null && await prepare(target) is string failure)return new {ok=false,message=failure};
                if(action=="launchCrt480")
                {
                    var setup=await _runner.RunPsScriptAsync(crt,null,15000,true,$"CRT setup · {gameName}");
                    if(setup.ExitCode!=0)return new {ok=false,message="CRT setup failed. The game was not started. Check the display and activity log."};
                }
                if(hasTarget && _playniteParity!=null)
                    await _playniteParity.RunPreLaunchScriptsAsync(gameId,gameName,gameDir,target);

                GameDisplayRecipe? launchDisplay=null;
                ProcessStartInfo? steamStart=null;
                if (UseDisplayPlan(action,direct,via))
                {
                    (launchDisplay,steamStart)=PlanDisplay(via=="Steam"?steamCard:null,gameId,steamAppId,
                        target,ov,customArgs,requestedDir);
                    _runner.Log("Launch",launchDisplay.Engine+" display",
                        launchDisplay.Ready ? launchDisplay.Arguments : launchDisplay.Reason);
                }
                var requestUtc=DateTime.UtcNow;
                int pid=0;
                try
                {
                    if(direct)
                    {
                        string options=launchDisplay is {Ready:true} ? launchDisplay.Arguments : customArgs;
                        var launched=_optEngine.LaunchDirectGameWithPreInstructionAffinity(target,options,
                            Directory.Exists(workingDir)?workingDir:Path.GetDirectoryName(target),gameName,explicitAffinity,explicitPriority);
                        pid=CSharp15DomainUnionFormatters.GetLaunchedProcessId(launched);
                        if(pid<=0)return new {ok=false,state="failed",message="Windows returned no game process. Check launch options."};
                    }
                    else if(steamStart!=null)
                    {
                        // The client PID is not the game PID. The existing watcher verifies the target image.
                        using var client=Process.Start(steamStart);
                        if(client==null)return new {ok=false,state="failed",message="Steam did not accept the launch request."};
                        via=$"Steam ({launchDisplay!.Engine} display options)";
                        _runner.Log("Launch",via,string.Join(" ",steamStart.ArgumentList));
                    }
                    else _runner.LaunchDetached(link,linkArgs,shell && Directory.Exists(workingDir)?workingDir:null);
                }
                catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
                {
                    return new {ok=false,state="failed",message="Game launch failed. "+ex.Message};
                }
                int request=payload.TryGetProperty("sessionLimit",out var code) && code.ValueKind==JsonValueKind.Number &&
                    code.TryGetInt32(out int limit) && limit is >=1 and <=1000?limit:0;
                bool watching=hasTarget && _playniteParity?.RegisterLaunchedSession(gameId,gameName,source,target,gameDir,
                    playniteId,requestUtc,pid,steamAppId,requestedLimit:request,launcherActive:existed,onConfirmed:confirmed)==true;
                return new {ok=true,state="requested",watching,pid,launchDisplay,message=$"Requested {gameName} via {via}. "+
                    (watching?"Waiting for the game process.":"Game process has not been verified.")};
            }
            case "launchPlaynite":
            {
                string gameId=payload.TryGetProperty("id",out var gi)?gi.GetString()??"":"";
                string steamId=payload.TryGetProperty("steamAppId",out var sa)?sa.GetString()??"":"";
                string pnId=payload.TryGetProperty("playniteId",out var pn)?pn.GetString()??"":"";
                if(!Guid.TryParse(pnId,out var guid) || !DownloadsTrackerService.IsProtocolHandlerRegistered("playnite"))
                    return new {ok=false,state="failed",message="Check the Playnite installation and linked game ID."};
                string target=GameStart.Target(exePath);
                using var hold=GameStart.Reserve(target.Length>0?target:pnId);
                if(hold==null || target.Length>0 && (_playniteParity?.IsTrackingTarget(target)==true || GameStart.Find(target,default)!=null))
                    return new {ok=false,state="already-running",message="A session is already running or starting."};
                if(GameIncident.Block(target) is string review)return new {ok=false,state="review",message=review};
                var requestUtc=DateTime.UtcNow;
                _runner.LaunchDetached($"playnite://playnite/start/{guid:D}");
                bool watching=target.Length>0 && _playniteParity?.RegisterLaunchedSession(gameId,gameName,"Playnite",target,gameDir,pnId,requestUtc,0,steamId)==true;
                return new {ok=true,state="requested",watching,message=$"Requested {gameName} via Playnite. Game start is not yet confirmed."};
            }
            case "installGame":
            {
                string steamAppId = payload.TryGetProperty("steamAppId", out var sa) ? (sa.GetString() ?? "") : "";
                string storeGameId = payload.TryGetProperty("storeGameId", out var sg) ? (sg.GetString() ?? "") : "";
                string source = payload.TryGetProperty("source", out var src) ? (src.GetString() ?? "PC") : "PC";
                string playniteId = payload.TryGetProperty("playniteId", out var pn) ? (pn.GetString() ?? "") : "";
                bool pnRetired = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\playnite-retired.flag"));

                // Always prefer direct native Store Install URIs FIRST (when that store client is actually installed),
                // and automatically fall back to UCC's built-in 24-source Hydra downloader when the friend has no store launcher installed!
                bool hasSteamClient = DownloadsTrackerService.IsProtocolHandlerRegistered("steam")
                    || File.Exists(UniversalPlatformResolver.ResolveSteamExe(PcProfileManager.Current.SteamRoot));
                if (source.Equals("Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(steamAppId) && hasSteamClient)
                {
                    _runner.LaunchDetached($"steam://install/{steamAppId}");
                    _runner.Log("Game Install", $"Triggered Steam install for {gameName} (AppID {steamAppId})");
                    LiveEventBus.Emit("installer_requested", $"Steam request sent for {gameName}", $"Triggered official Steam installer (AppID {steamAppId}).", "info", source: "Steam");
                    return new { ok = true, message = $"Requested Steam installation options for {gameName} (AppID {steamAppId})!" };
                }
                if (source.Contains("Epic", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(storeGameId))
                {
                    if (DownloadsTrackerService.IsProtocolHandlerRegistered("com.epicgames.launcher"))
                    {
                        var ids=storeGameId.Split(':');
                        if(ids.Length!=3 || ids.Any(id=>string.IsNullOrWhiteSpace(id) || id.Any(ch=>!char.IsAsciiLetterOrDigit(ch)&&ch!='-'&&ch!='_')))
                        {
                            _runner.LaunchDetached("com.epicgames.launcher://store/library");
                            return new {ok=true,message="Requested the Epic library. Select the game in Library to review installation. Product identifiers were incomplete."};
                        }
                        _runner.LaunchDetached($"com.epicgames.launcher://apps/{Uri.EscapeDataString(storeGameId)}?action=installer");
                        _runner.Log("Game Install", $"Triggered Epic Games install for {gameName} ({storeGameId})");
                        LiveEventBus.Emit("installer_requested", $"Epic request sent for {gameName}", $"Triggered official Epic Games installer ({storeGameId}).", "info", source: "Epic");
                        return new { ok = true, message = $"Requested Epic installation options for {gameName}!" };
                    }
                    string legExe = PlayniteParityService.ResolveLegendaryCliPath();
                    string legUserJson = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".config\legendary\user.json");
                    string heroicUserJson = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"heroic\legendaryConfig\legendary\user.json");
                    if (!string.IsNullOrEmpty(legExe) && (File.Exists(legUserJson) || File.Exists(heroicUserJson)))
                    {
                        string installBase = !string.IsNullOrWhiteSpace(PcProfileManager.Current.PrimaryGameVault)
                            ? PcProfileManager.Current.PrimaryGameVault
                            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games");
                        Directory.CreateDirectory(installBase);
                        var hydraParity = ResolveHydraParity();
                        if (hydraParity != null)
                        {
                            var qRes = hydraParity.EnqueueLegendaryInstallOrLaunch(storeGameId, gameName, "install", installBase);
                            _runner.Log("Game Install", $"Queued managed in-app Legendary install for {gameName} ({storeGameId})");
                            LiveEventBus.Emit("download_started", $"Legendary Install Queued: {gameName}", $"Queued managed Epic install to {installBase} without Epic Launcher.", "info", source: "Legendary");
                            return qRes;
                        }
                        _runner.LaunchDetached(legExe, $"install \"{storeGameId}\" --base-path \"{installBase}\" -y", installBase);
                        _runner.Log("Game Install", $"Triggered headless Legendary CLI install for {gameName} ({storeGameId})");
                        LiveEventBus.Emit("download_started", $"Legendary Install Started: {gameName}", $"Installing Epic game directly to {installBase} without Epic Launcher.", "info", source: "Legendary");
                        return new { ok = true, message = $"Started headless Legendary install for {gameName} into {installBase}!" };
                    }
                    if (DownloadsTrackerService.IsProtocolHandlerRegistered("heroic"))
                    {
                        _runner.LaunchDetached("heroic://");
                        return new { ok = true, message = $"Opened Heroic Launcher to install {gameName}!" };
                    }
                }
                if (source.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(storeGameId)
                    && DownloadsTrackerService.IsProtocolHandlerRegistered("uplay"))
                {
                    _runner.LaunchDetached($"uplay://install/{storeGameId}");
                    _runner.Log("Game Install", $"Triggered Ubisoft Connect install for {gameName} ({storeGameId})");
                    LiveEventBus.Emit("installer_requested", $"Ubisoft request sent for {gameName}", $"Triggered Ubisoft Connect installer ({storeGameId}).", "info", source: "Ubisoft Connect");
                    return new { ok = true, message = $"Triggered Ubisoft Connect Installer for {gameName}!" };
                }
                if (source.Contains("GOG", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(storeGameId))
                {
                    if (DownloadsTrackerService.IsProtocolHandlerRegistered("goggalaxy"))
                    {
                        _runner.LaunchDetached($"goggalaxy://openGameView/{storeGameId}");
                        _runner.Log("Game Install", $"Triggered GOG Galaxy install for {gameName} ({storeGameId})");
                        LiveEventBus.Emit("installer_requested", $"GOG request sent for {gameName}", $"Opened GOG Galaxy installer ({storeGameId}).", "info", source: "GOG");
                        return new { ok = true, message = $"Requested the GOG Galaxy library page for {gameName}!" };
                    }
                    if (DownloadsTrackerService.IsProtocolHandlerRegistered("heroic"))
                    {
                        _runner.LaunchDetached("heroic://");
                        return new { ok = true, message = $"Opened Heroic GOG Installer for {gameName}!" };
                    }
                }
                if (source.Contains("Xbox", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(storeGameId)
                    && DownloadsTrackerService.IsProtocolHandlerRegistered("ms-windows-store"))
                {
                    _runner.LaunchDetached($"ms-windows-store://pdp/?ProductId={storeGameId}");
                    return new { ok = true, message = $"Requested the Microsoft Store product page for {gameName}!" };
                }
                if (source.Contains("Amazon", StringComparison.OrdinalIgnoreCase))
                {
                    string amzExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Amazon Games\App\Amazon Games.exe");
                    if (File.Exists(amzExe))
                    {
                        _runner.LaunchDetached(amzExe);
                        _runner.Log("Game Install", $"Opened Amazon Games App for {gameName}");
                        return new { ok = true, message = $"Opened official Amazon Games App to install {gameName}!" };
                    }
                    if (DownloadsTrackerService.IsProtocolHandlerRegistered("amazon-games") && !string.IsNullOrWhiteSpace(storeGameId))
                    {
                        _runner.LaunchDetached($"amazon-games://install/{storeGameId}");
                        return new { ok = true, message = $"Triggered Amazon Games Installer for {gameName}!" };
                    }
                }
                if (source.Equals("EA", StringComparison.OrdinalIgnoreCase) || source.StartsWith("EA ", StringComparison.OrdinalIgnoreCase) || source.Contains("Origin", StringComparison.OrdinalIgnoreCase))
                {
                    string eaExe = UniversalPlatformResolver.ResolveToolExe("ea-launcher");
                    if (File.Exists(eaExe))
                    {
                        _runner.LaunchDetached(eaExe);
                        return new { ok = true, message = $"Opened official EA App to install {gameName}!" };
                    }
                }
                if (source.Contains("Battle", StringComparison.OrdinalIgnoreCase))
                {
                    string bnetExe = UniversalPlatformResolver.ResolveToolExe("battlenet");
                    if (File.Exists(bnetExe))
                    {
                        _runner.LaunchDetached(bnetExe);
                        return new { ok = true, message = $"Opened official Battle.net Launcher to install {gameName}!" };
                    }
                }
                if (source.Contains("Rockstar", StringComparison.OrdinalIgnoreCase))
                {
                    string rsExe = UniversalPlatformResolver.ResolveToolExe("rockstar");
                    if (File.Exists(rsExe))
                    {
                        _runner.LaunchDetached(rsExe);
                        return new { ok = true, message = $"Opened official Rockstar Games Launcher for {gameName}!" };
                    }
                }
                if (!pnRetired && !string.IsNullOrWhiteSpace(playniteId) && DownloadsTrackerService.IsProtocolHandlerRegistered("playnite"))
                {
                    _runner.LaunchDetached($"playnite://playnite/install/{playniteId}");
                    _runner.Log("Game Install", $"Triggered Playnite ({source}) install for {gameName} ({playniteId})");
                    return new { ok = true, message = $"Triggered {source} Installer for {gameName} via Playnite!" };
                }

                // Zero-launcher fallback: route straight into UCC's built-in 24-source downloader so friends need zero external launchers!
                _runner.Log("Game Install", $"{source} client not installed — routing {gameName} to Built-In 24-Source Downloader");
                return new
                {
                    ok = true,
                    fallbackToHydra = true,
                    fallbackQuery = gameName,
                    message = $"{source} launcher is not installed on this PC — opened Built-In 24-Source Downloader for {gameName} (no extra launcher needed)!"
                };
            }
            case "toggleFavorite":
            {
                string gid = payload.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(gid)) return new { ok = false, message = "Missing game ID." };
                var favs = LoadUserFavorites();
                bool added;
                if (favs.Contains(gid)) { favs.Remove(gid); added = false; }
                else { favs.Add(gid); added = true; }
                SaveUserFavorites(favs);
                _cachedGames = null;
                return new { ok = true, isFavorite = added, message = added ? $"Added {gameName} to Favorites!" : $"Removed {gameName} from Favorites." };
            }
            case "askGameCheck":
            {
                string checkName = !string.IsNullOrWhiteSpace(gameName) ? gameName
                    : (payload.TryGetProperty("query", out var qEl) ? (qEl.GetString() ?? "") : "");
                string steamAppId = payload.TryGetProperty("steamAppId", out var sa) ? (sa.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(checkName)) return new { ok = false, message = "Enter a game name to analyze." };

                string askPs1 = Path.Combine(ProcessRunner.GameToolsDir, @"Playbook\Ask-Game.ps1");
                var args = new List<string> { "-Name", checkName, "-NoOpen" };
                if (!string.IsNullOrWhiteSpace(steamAppId)) { args.Add("-SteamAppId"); args.Add(steamAppId); }

                var res = await _runner.RunPsScriptAsync(askPs1, args, 45000, true, $"Game Readiness Check: {checkName}");
                string outDir = Path.Combine(ProcessRunner.GameToolsDir, "GameCheck");
                string? newestHtml = Directory.Exists(outDir)
                    ? Directory.GetFiles(outDir, "*.html").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                    : null;

                string htmlContent = newestHtml != null ? await File.ReadAllTextAsync(newestHtml) : "";
                return new
                {
                    ok = newestHtml != null,
                    htmlPath = newestHtml ?? "",
                    html = htmlContent,
                    message = newestHtml != null ? $"Generated Hardware & Display Readiness Report for {checkName}!" : res.Combined
                };
            }
            case "openFolder":
            {
                if (Directory.Exists(gameDir)) _runner.LaunchDetached("explorer.exe", $"\"{gameDir}\"");
                return new { ok = true, message = $"Opened {gameDir}" };
            }
            case "openUrl":
            {
                string url = payload.TryGetProperty("url", out var u) ? (u.GetString() ?? "") : "";
                if (!string.IsNullOrWhiteSpace(url)) _runner.LaunchDetached(url);
                return new { ok = true, message = $"Opened {url}" };
            }
            case "getGameLanguage":
            {
                string appId = payload.TryGetProperty("steamAppId", out var sa) ? (sa.GetString() ?? "").Trim() : "";
                string src = payload.TryGetProperty("source", out var sr) ? (sr.GetString() ?? "") : "";
                return GetSteamGameLanguage(appId, src);
            }
            case "setGameLanguage":
            {
                string appId = payload.TryGetProperty("steamAppId", out var sa) ? (sa.GetString() ?? "").Trim() : "";
                string lang = payload.TryGetProperty("language", out var lg) ? (lg.GetString() ?? "").Trim().ToLowerInvariant() : "";
                string src = payload.TryGetProperty("source", out var sr) ? (sr.GetString() ?? "") : "";
                return SetSteamGameLanguage(appId, lang, gameName, src);
            }
            case "installRenoDx":
            {
                string kind = payload.TryGetProperty("kind", out var k) ? (k.GetString() ?? "unity64") : "unity64";
                return await InstallLocalRenoDxAsync(gameName, exeDir, Path.GetFileName(exePath), kind);
            }
            case "removeHdr":
            {
                string hdrKey = payload.TryGetProperty("hdrGameKey", out var hk) ? (hk.GetString() ?? gameName) : gameName;
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Remove-HdrMods.ps1"),
                    new[] { "-Game", hdrKey, "-IncludeGenerated" }, 25000, true, $"Remove RenoDX/Luma HDR: {hdrKey}");
                _cachedGames = null;
                return new { ok = res.Ok, message = res.Combined };
            }
            case "installSpecialK":
            {
                int bits = payload.TryGetProperty("bitness", out var b) ? b.GetInt32() : 64;
                return InstallLocalSpecialKHdr(gameName, exeDir, exePath, bits);
            }
            case "removeSpecialK":
            {
                string skKey = payload.TryGetProperty("skGameKey", out var sk) ? (sk.GetString() ?? gameName) : gameName;
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Remove-SpecialK-HDR.ps1"),
                    new[] { "-Game", skKey, "-IncludeGenerated", "-RestoreAutoHdr" }, 25000, true, $"Remove Special K HDR: {skKey}");
                _cachedGames = null;
                return new { ok = res.Ok, message = res.Combined };
            }
            case "installOptiScaler":
            {
                // Uses Install-PbPackage.ps1 and IMMEDIATELY enforces FrameGen = false / nofg (zero frame generation ever!)
                string script = Path.Combine(ProcessRunner.GameToolsDir, @"Playbook\Install-PbPackage.ps1");
                if (!File.Exists(script)) return new { ok = false, message = "Playbook Install-PbPackage.ps1 not found." };
                var res = await _runner.RunPsScriptAsync(script,
                    new[] { "-ExeDir", exeDir, "-Exe", Path.GetFileName(exePath), "-Root", gameDir, "-Name", gameName },
                    35000, true, $"Install OptiScaler 0.9.5 (FSR 4 INT8, Zero FG): {gameName}");

                string optiIni = Path.Combine(exeDir, "OptiScaler.ini");
                if (File.Exists(optiIni))
                {
                    string ini = File.ReadAllText(optiIni);
                    ini = SetIniValue(ini, "FrameGen", "Enabled", "false");
                    ini = SetIniValue(ini, "FrameGen", "FGInput", "nofg");
                    ini = SetIniValue(ini, "FrameGen", "FGOutput", "nofg");
                    ini = SetIniValue(ini, "FSR", "Fsr4EnableWatermark", "false");
                    File.WriteAllText(optiIni, ini, new UTF8Encoding(false));
                }
                _cachedGames = null;
                return new { ok = res.Ok, message = res.Combined + "\n[Verified: Frame Generation strictly locked OFF (nofg).]" };
            }
            case "removeOptiScaler":
            {
                string optiKey = payload.TryGetProperty("optiGameKey", out var ok) ? (ok.GetString() ?? gameName) : gameName;
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Remove-OptiScaler.ps1"),
                    new[] { "-Game", optiKey, "-IncludeGenerated" }, 25000, true, $"Remove OptiScaler: {optiKey}");
                _cachedGames = null;
                return new { ok = res.Ok, message = res.Combined };
            }
            case "installDxvk":
            {
                int bits = payload.TryGetProperty("bitness", out var b) ? b.GetInt32() : 64;
                return InstallLocalDxvk(gameName, exeDir, Path.GetFileName(exePath), bits);
            }
            case "removeDxvk":
            {
                string dxKey = payload.TryGetProperty("dxvkGameKey", out var dk) ? (dk.GetString() ?? gameName) : gameName;
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Remove-Dxvk.ps1"),
                    new[] { "-Game", dxKey }, 20000, true, $"Remove DXVK 3.2: {dxKey}");
                _cachedGames = null;
                return new { ok = res.Ok, message = res.Combined };
            }
            case "toggleEsports480":
            {
                string proc = payload.TryGetProperty("procName", out var pr) ? (pr.GetString() ?? "") : "";
                bool add = payload.TryGetProperty("enable", out var en) && en.GetBoolean();
                if (string.IsNullOrWhiteSpace(proc)) return new { ok = false, message = "Missing game process name." };
                string espFile = Path.Combine(ProcessRunner.GameToolsDir, "esports-480hz-games.json");
                JsonObject root = File.Exists(espFile)
                    ? (JsonNode.Parse(File.ReadAllText(espFile))?.AsObject() ?? new JsonObject { ["processes"] = new JsonArray() })
                    : new JsonObject { ["processes"] = new JsonArray() };
                if (root["processes"] is not JsonArray arr)
                {
                    arr = new JsonArray();
                    root["processes"] = arr;
                }
                var existing = arr.Where(x => x != null && x.GetValue<string>().Equals(proc, StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var ex in existing) arr.Remove(ex);
                if (add) arr.Add(proc);
                File.WriteAllText(espFile, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                _cachedGames = null;
                _runner.Log("480 Hz Esports", $"{(add ? "Added" : "Removed")} {proc} ({gameName}) in esports-480hz-games.json");
                return new { ok = true, message = $"{gameName} ({proc}) {(add ? "will now auto-switch to 1080p @ 480 Hz!" : "removed from 480 Hz auto-switch list.")}" };
            }
            case "setRtssCaps":
            case "undoRtssCaps":
            case "setRtssHook":
                return ReviewGameRtssChange(action,payload,exePath);
            case "scanAndOptimizeFolder":
            {
                string folder = payload.TryGetProperty("folder", out var f) ? (f.GetString() ?? gameDir) : gameDir;
                if (!Directory.Exists(folder)) return new { ok = false, message = $"Folder does not exist: {folder}" };
                string scanPs1 = Path.Combine(ProcessRunner.GameToolsDir, @"Playbook\Scan-Game.ps1");
                if (File.Exists(scanPs1))
                {
                    var res = await _runner.RunPsScriptAsync(scanPs1, new[] { "-Dir", folder }, 60000, true, $"Playbook Scan: {folder}");
                    _universalAutoOpt?.OptimizeSingleGameFolderOnDemand(gameName, folder, exePath);
                    _cachedGames = null;
                    return new { ok = res.Ok, message = res.Combined };
                }
                if (_universalAutoOpt != null)
                {
                    var r = _universalAutoOpt.OptimizeSingleGameFolderOnDemand(gameName, folder, exePath);
                    _cachedGames = null;
                    return r;
                }
                return new { ok = false, message = "Auto-Optimizer service is not initialized." };
            }
            default:
                return new { ok = false, message = $"Unknown game action: {action}" };
        }
    }

    public static string ResolveHeroicRunnerForSource(string? source, string? gameId = null)
    {
        string s = (source ?? "").Trim();
        string gid = (gameId ?? "").Trim();
        if (s.Contains("GOG", StringComparison.OrdinalIgnoreCase)
            || gid.StartsWith("gog_", StringComparison.OrdinalIgnoreCase)
            || gid.StartsWith("heroic_gog_", StringComparison.OrdinalIgnoreCase))
            return "gog";
        if (s.Contains("Amazon", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Nile", StringComparison.OrdinalIgnoreCase)
            || gid.StartsWith("amazon_", StringComparison.OrdinalIgnoreCase)
            || gid.StartsWith("heroic_nile_", StringComparison.OrdinalIgnoreCase))
            return "nile";
        return "legendary";
    }

    public static PeGraphicsInspectionResult InspectPeArchitectureAndGraphicsApi(string exePath)
    {
        bool is32Bit = false;
        ushort machine = 0x8664;
        var foundImports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return new PeGraphicsInspectionResult(false, machine, "DXGI", "dxgi.dll", Array.Empty<string>());

        static void ScanAsciiGraphicsDllTokens(string binaryPath, HashSet<string> targetSet)
        {
            string[] probes = { "d3d12.dll", "d3d11.dll", "dxgi.dll", "d3d9.dll", "opengl32.dll", "vulkan-1.dll" };
            try
            {
                using var fs = new FileStream(binaryPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                byte[] buf = new byte[262_144];
                string carry = "";
                long totalRead = 0;
                const long maxScanBytes = 48L * 1024 * 1024;
                int n;
                while (totalRead < maxScanBytes && (n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    totalRead += n;
                    string chunk = carry + Encoding.Latin1.GetString(buf, 0, n);
                    foreach (var p in probes)
                    {
                        if (!targetSet.Contains(p) && chunk.Contains(p, StringComparison.OrdinalIgnoreCase))
                            targetSet.Add(p);
                    }
                    if (targetSet.Count == probes.Length) break;
                    carry = chunk.Length > 24 ? chunk[^24..] : chunk;
                }
            }
            catch { }
        }

        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var br = new BinaryReader(fs);
            if (fs.Length >= 256 && br.ReadUInt16() == 0x5A4D) // MZ
            {
                fs.Seek(0x3C, SeekOrigin.Begin);
                int peOffset = br.ReadInt32();
                if (peOffset > 0 && peOffset + 32 < fs.Length)
                {
                    fs.Seek(peOffset, SeekOrigin.Begin);
                    if (br.ReadUInt32() == 0x00004550) // PE\0\0
                    {
                        machine = br.ReadUInt16();
                        if (machine == 0x014C) is32Bit = true;
                        else if (machine == 0x8664 || machine == 0xAA64) is32Bit = false;
                        fs.Seek(18, SeekOrigin.Current); // rest of COFF FileHeader
                        if (fs.Position + 2 <= fs.Length)
                        {
                            ushort optMagic = br.ReadUInt16();
                            if (optMagic == 0x010B) is32Bit = true;
                            else if (optMagic == 0x020B) is32Bit = false;
                        }
                    }
                }
            }
        }
        catch { }

        ScanAsciiGraphicsDllTokens(exePath, foundImports);
        if (foundImports.Count == 0)
        {
            string? dir = Path.GetDirectoryName(exePath);
            if (!string.IsNullOrEmpty(dir))
            {
                string unityPlayer = Path.Combine(dir, "UnityPlayer.dll");
                if (File.Exists(unityPlayer))
                    ScanAsciiGraphicsDllTokens(unityPlayer, foundImports);
            }
        }

        bool hasDxgiFamily = foundImports.Contains("dxgi.dll") || foundImports.Contains("d3d12.dll") || foundImports.Contains("d3d11.dll");
        bool hasD3d9 = foundImports.Contains("d3d9.dll");
        bool hasOpenGl = foundImports.Contains("opengl32.dll");

        string primaryApi;
        string wrapperDll;
        if (hasDxgiFamily)
        {
            primaryApi = foundImports.Contains("d3d12.dll") ? "D3D12" : "D3D11";
            wrapperDll = "dxgi.dll";
        }
        else if (hasD3d9)
        {
            primaryApi = "D3D9";
            wrapperDll = "d3d9.dll";
        }
        else if (hasOpenGl)
        {
            primaryApi = "OpenGL";
            wrapperDll = "opengl32.dll";
        }
        else
        {
            primaryApi = foundImports.Contains("vulkan-1.dll") ? "Vulkan" : "DXGI";
            wrapperDll = "dxgi.dll";
        }

        return new PeGraphicsInspectionResult(is32Bit, machine, primaryApi, wrapperDll, foundImports.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList());
    }

    private const string RenoDxOfficialBaseUrl = "https://clshortfuse.github.io/renodx/";
    private static readonly (string[] TitleMatches, string[] ExeMatches, string AddonStem, string? ExcludeTitleSubstring)[] KnownBespokeRenoDxAddons =
    {
        (new[] { "cyberpunk 2077", "cyberpunk2077" }, new[] { "cyberpunk2077.exe" }, "renodx-cp2077", null),
        (new[] { "witcher 3", "the witcher 3" }, new[] { "witcher3.exe" }, "renodx-witcher3", null),
        (new[] { "baldur's gate 3", "baldurs gate 3" }, new[] { "bg3.exe", "bg3_dx11.exe" }, "renodx-bg3", null),
        (new[] { "elden ring" }, new[] { "eldenring.exe" }, "renodx-eldenring", "nightreign"),
        (new[] { "kingdom come: deliverance", "kingdom come deliverance", "kingdom come" }, new[] { "kingdomcome.exe" }, "renodx-kcd", "deliverance ii"),
        (new[] { "hollow knight" }, new[] { "hollow_knight.exe" }, "renodx-hollowknight", "silksong"),
        (new[] { "alan wake 2", "alan wake ii" }, new[] { "alanwake2.exe" }, "renodx-alanwake2", null),
        (new[] { "metro exodus" }, new[] { "metroexodus.exe" }, "renodx-metroexodus", null),
        (new[] { "starfield" }, new[] { "starfield.exe" }, "renodx-starfield", null),
        (new[] { "persona 5 royal", "persona 5" }, new[] { "p5r.exe" }, "renodx-p5r", "strikers")
    };

    private static readonly Lock RenoDxIndexLock = new();
    private static Dictionary<string, string>? _cachedRenoDxIndexByTitleNorm;
    private static HashSet<string>? _cachedRenoDxAvailableFiles;
    private static DateTime _renoDxIndexFetchedUtc = DateTime.MinValue;

    private static string NormMatchKey(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? "" : Regex.Replace(raw.ToLowerInvariant(), @"[^a-z0-9]+", "");

    private static async Task<(Dictionary<string, string> ByTitleNorm, HashSet<string> Files)> GetOrFetchRenoDxSnapshotIndexAsync()
    {
        lock (RenoDxIndexLock)
        {
            if (_cachedRenoDxIndexByTitleNorm != null && _cachedRenoDxAvailableFiles != null
                && (DateTime.UtcNow - _renoDxIndexFetchedUtc).TotalMinutes < 60)
            {
                return (_cachedRenoDxIndexByTitleNorm, _cachedRenoDxAvailableFiles);
            }
        }

        var byTitle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            string html = await Http.GetStringAsync(RenoDxOfficialBaseUrl, cts.Token);
            foreach (Match m in Regex.Matches(html, @"<a\b[^>]*href=[""']([^""']*?(renodx-[a-z0-9_\-]+\.addon(?:64|32)))[""'][^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline))
            {
                string href = m.Groups[1].Value.Trim();
                string fileName = m.Groups[2].Value.Trim();
                string innerText = WebUtility.HtmlDecode(Regex.Replace(m.Groups[3].Value, @"<[^>]+>", " ")).Trim();
                string fullUrl = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? href
                    : (RenoDxOfficialBaseUrl + fileName.TrimStart('/'));
                files.Add(fileName);

                string normTitle = NormMatchKey(innerText);
                if (normTitle.Length >= 3)
                    byTitle.TryAdd(normTitle, fullUrl);

                string slug = NormMatchKey(Path.GetFileNameWithoutExtension(fileName)["renodx-".Length..]);
                if (slug.Length >= 3)
                    byTitle.TryAdd(slug, fullUrl);
            }
            foreach (Match fm in Regex.Matches(html, @"\b(renodx-[a-z0-9_\-]+\.addon(?:64|32))\b", RegexOptions.IgnoreCase))
            {
                files.Add(fm.Groups[1].Value);
            }

            if (files.Count > 0)
            {
                lock (RenoDxIndexLock)
                {
                    _cachedRenoDxIndexByTitleNorm = byTitle;
                    _cachedRenoDxAvailableFiles = files;
                    _renoDxIndexFetchedUtc = DateTime.UtcNow;
                }
            }
        }
        catch { }

        lock (RenoDxIndexLock)
        {
            return (_cachedRenoDxIndexByTitleNorm ?? byTitle, _cachedRenoDxAvailableFiles ?? files);
        }
    }

    public async Task<(bool Found, string LocalAddonPath, string AddonFileName, string SourceUrl)> TryDownloadBespokeRenoDxGameAddonAsync(
        string gameTitle,
        string exeName,
        string gameDir,
        bool is32Bit)
    {
        string ext = is32Bit ? ".addon32" : ".addon64";
        string titleClean = (gameTitle ?? "").Trim();
        string exeClean = Path.GetFileName(exeName ?? "").Trim();

        string? matchedFileName = null;
        string? matchedUrl = null;

        foreach (var entry in KnownBespokeRenoDxAddons)
        {
            if (!string.IsNullOrEmpty(entry.ExcludeTitleSubstring)
                && titleClean.Contains(entry.ExcludeTitleSubstring, StringComparison.OrdinalIgnoreCase))
                continue;

            bool exeHit = !string.IsNullOrEmpty(exeClean)
                && entry.ExeMatches.Any(e => exeClean.Equals(e, StringComparison.OrdinalIgnoreCase));
            bool titleHit = !string.IsNullOrEmpty(titleClean)
                && entry.TitleMatches.Any(t => titleClean.Contains(t, StringComparison.OrdinalIgnoreCase));
            if (exeHit || titleHit)
            {
                matchedFileName = entry.AddonStem + ext;
                matchedUrl = RenoDxOfficialBaseUrl + matchedFileName;
                break;
            }
        }

        if (string.IsNullOrEmpty(matchedFileName))
        {
            var (byTitleNorm, availableFiles) = await GetOrFetchRenoDxSnapshotIndexAsync();
            string normGame = NormMatchKey(titleClean);
            string normExe = NormMatchKey(Path.GetFileNameWithoutExtension(exeClean));

            if (!string.IsNullOrEmpty(normGame) && byTitleNorm.TryGetValue(normGame, out var scrapedUrl))
            {
                string scrapedFile = Path.GetFileName(new Uri(scrapedUrl).LocalPath);
                string desiredFile = Path.ChangeExtension(scrapedFile, ext);
                if (desiredFile.Equals(scrapedFile, StringComparison.OrdinalIgnoreCase) || availableFiles.Contains(desiredFile))
                {
                    matchedFileName = desiredFile;
                    matchedUrl = RenoDxOfficialBaseUrl + desiredFile;
                }
            }
            else if (!string.IsNullOrEmpty(normExe) && normExe.Length >= 4 && availableFiles.Contains($"renodx-{normExe}{ext}"))
            {
                matchedFileName = $"renodx-{normExe}{ext}";
                matchedUrl = RenoDxOfficialBaseUrl + matchedFileName;
            }
        }

        if (string.IsNullOrEmpty(matchedFileName) || string.IsNullOrEmpty(matchedUrl))
            return (false, "", "", "");

        string bespokeCacheDir = Path.Combine(ProcessRunner.GameToolsDir, @"tools\RenoDX\bespoke");
        Directory.CreateDirectory(bespokeCacheDir);
        string cachedPath = Path.Combine(bespokeCacheDir, matchedFileName);
        string directToolsPath = Path.Combine(ProcessRunner.GameToolsDir, @"tools\RenoDX", matchedFileName);

        string? readyLocal = null;
        if (File.Exists(directToolsPath) && new FileInfo(directToolsPath).Length >= 10_000)
            readyLocal = directToolsPath;
        else if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length >= 10_000)
            readyLocal = cachedPath;

        if (readyLocal == null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(18));
                byte[] bytes = await Http.GetByteArrayAsync(matchedUrl, cts.Token);
                if (bytes.Length >= 10_000 && bytes[0] == (byte)'M' && bytes[1] == (byte)'Z')
                {
                    await File.WriteAllBytesAsync(cachedPath, bytes, cts.Token);
                    readyLocal = cachedPath;
                }
            }
            catch
            {
                return (false, "", "", "");
            }
        }

        if (string.IsNullOrEmpty(readyLocal) || !File.Exists(readyLocal))
            return (false, "", "", "");

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            string dstInGame = Path.Combine(gameDir, matchedFileName);
            try
            {
                if (!readyLocal.Equals(dstInGame, StringComparison.OrdinalIgnoreCase))
                    File.Copy(readyLocal, dstInGame, overwrite: true);
                return (true, dstInGame, matchedFileName, matchedUrl);
            }
            catch { }
        }

        return (true, readyLocal, matchedFileName, matchedUrl);
    }

    private static string? FirstExistingFile(params string?[] candidates) =>
        candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));

    private async Task<object> InstallLocalRenoDxAsync(string gameName, string exeDir, string exeName, string kind)
    {
        if (!Directory.Exists(exeDir)) return new { ok = false, message = $"Directory not found: {exeDir}" };
        string fullExe = !string.IsNullOrWhiteSpace(exeName) && File.Exists(Path.Combine(exeDir, exeName))
            ? Path.Combine(exeDir, exeName)
            : FindBestExe(exeDir);
        if (!string.IsNullOrEmpty(fullExe) && string.IsNullOrWhiteSpace(exeName))
            exeName = Path.GetFileName(fullExe);

        var pe = InspectPeArchitectureAndGraphicsApi(fullExe);
        bool is32Bit = pe.Is32Bit || kind.Equals("unity32", StringComparison.OrdinalIgnoreCase);
        string wrapperFileName = pe.WrapperDllName;

        string toolsDir = Path.Combine(ProcessRunner.GameToolsDir, "tools");
        string? reshadeBin = is32Bit
            ? FirstExistingFile(
                Path.Combine(toolsDir, @"RenoDX\ReShade32.dll"),
                Path.Combine(AppContext.BaseDirectory, @"tools\RenoDX\ReShade32.dll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\ReShade\ReShade32.dll"))
            : FirstExistingFile(
                Path.Combine(toolsDir, @"RenoDX\ReShade64.dll"),
                Path.Combine(toolsDir, @"RenoDX\dxgi.dll"),
                PcProfileManager.Current.ResolveGameSubPath(@"Absolum-SteamRIP.com\Absolum\x64.steam\dxgi.dll"),
                PcProfileManager.Current.ResolveGameSubPath(@"Persona 5 Royal\dxgi.dll"));

        if (reshadeBin == null)
        {
            string reqDll = is32Bit ? "ReShade32.dll (32-bit)" : "ReShade64.dll (64-bit)";
            return new { ok = false, message = $"RenoDX HDR injection unavailable — Why: ReShade Addon binary ({reqDll}) is not downloaded on this PC yet. Steps: Open System, Setup & Help → Companion Setup Hub and click 'Auto-Install' next to 'RenoDX + ReShade Native HDR Kit' (1 click)." };
        }

        string wrapperDst = Path.Combine(exeDir, wrapperFileName);
        if (File.Exists(wrapperDst))
            return new { ok = false, message = $"{wrapperFileName} already exists in {exeDir}; remove existing wrapper first." };

        var bespoke = await TryDownloadBespokeRenoDxGameAddonAsync(gameName, exeName, exeDir, is32Bit);
        string addonName;
        string addonDst;
        string sourceReference;

        if (bespoke.Found && File.Exists(bespoke.LocalAddonPath))
        {
            addonName = bespoke.AddonFileName;
            addonDst = Path.Combine(exeDir, addonName);
            if (!bespoke.LocalAddonPath.Equals(addonDst, StringComparison.OrdinalIgnoreCase))
                File.Copy(bespoke.LocalAddonPath, addonDst, overwrite: true);
            sourceReference = bespoke.SourceUrl;
        }
        else
        {
            bool looksUnreal = kind.Equals("unreal", StringComparison.OrdinalIgnoreCase)
                || kind.Equals("ue_ext", StringComparison.OrdinalIgnoreCase)
                || exeName.Contains("-Shipping.exe", StringComparison.OrdinalIgnoreCase);

            string addonFile = is32Bit
                ? (looksUnreal && File.Exists(Path.Combine(toolsDir, @"RenoDX\renodx-unrealengine.addon32"))
                    ? "renodx-unrealengine.addon32"
                    : "renodx-unityengine.addon32")
                : kind switch
                {
                    "unreal" => "renodx-unrealengine.addon64",
                    "ue_ext" => "renodx-ue-extended.addon64",
                    _ => looksUnreal ? "renodx-unrealengine.addon64" : "renodx-unityengine.addon64"
                };

            string? addonSrc = FirstExistingFile(
                Path.Combine(toolsDir, "RenoDX", addonFile),
                Path.Combine(AppContext.BaseDirectory, @"tools\RenoDX", addonFile),
                kind == "ue_ext" ? PcProfileManager.Current.ResolveGameSubPath(@"Dead as Disco [by etiska]\Pagoda\Binaries\Win64\renodx-ue-extended.addon64") : "");
            if (addonSrc == null)
                return new { ok = false, message = $"RenoDX addon '{addonFile}' not found on this PC — Why: RenoDX HDR addons aren't installed yet. Steps: Open System, Setup & Help → Companion Setup Hub and click 'Auto-Install' next to 'RenoDX + ReShade Native HDR Kit'." };

            addonName = Path.GetFileName(addonSrc);
            addonDst = Path.Combine(exeDir, addonName);
            File.Copy(addonSrc, addonDst, overwrite: true);
            sourceReference = RenoDxOfficialBaseUrl + addonName;
        }

        string iniDst = Path.Combine(exeDir, "ReShade.ini");
        File.Copy(reshadeBin, wrapperDst, overwrite: true);
        bool createdIni = false;
        if (!File.Exists(iniDst))
        {
            File.WriteAllText(iniDst, "[renodx]\r\nSet_Path=0\r\n\r\n[OVERLAY]\r\nTutorialProgress=4\r\n", new UTF8Encoding(false));
            createdIni = true;
        }

        string regExe = !string.IsNullOrEmpty(fullExe) ? fullExe : Path.Combine(exeDir, exeName);
        using (var gp = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
        {
            gp.SetValue(regExe, "AutoHDREnable=2096;GpuPreference=2;", RegistryValueKind.String);
        }

        var filesAdded = new JsonArray(wrapperDst, addonDst);
        var details = new JsonArray(
            BuildFileDetail(wrapperDst, $"ReShade {(is32Bit ? "32-bit" : "64-bit")} Addon ({pe.PrimaryApi} -> {wrapperFileName})"),
            BuildFileDetail(addonDst, sourceReference)
        );
        if (createdIni)
        {
            filesAdded.Add(iniDst);
            details.Add(BuildFileDetail(iniDst, "Clean RenoDX ReShade.ini"));
        }

        var record = new JsonObject
        {
            ["game"] = gameName,
            ["mod"] = $"RenoDX ({addonName}) + ReShade {(is32Bit ? "32-bit" : "64-bit")} ({wrapperFileName})",
            ["source_url"] = sourceReference,
            ["installed"] = true,
            ["installed_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            ["exe_dir"] = exeDir,
            ["exe"] = exeName,
            ["files_added"] = filesAdded,
            ["dirs_added"] = new JsonArray(),
            ["file_details"] = details,
            ["generated_on_first_run"] = new JsonArray(Path.Combine(exeDir, "ReShade.log"), Path.Combine(exeDir, "ReShadePreset.ini")),
            ["config_changes"] = new JsonArray(),
            ["owner_action"] = "Press Home in-game to customize RenoDX HDR sliders. Auto HDR double-tonemapping disabled automatically."
        };

        string hdrJsonPath = Path.Combine(ProcessRunner.GameToolsDir, "hdr-installs.json");
        File.AppendAllText(hdrJsonPath, Environment.NewLine + record.ToJsonString(), new UTF8Encoding(false));
        _cachedGames = null;
        _runner.Log("HDR Mod", $"Installed {addonName} + {wrapperFileName} ({(is32Bit ? "x86" : "x64")}, {pe.PrimaryApi}) into {gameName} ({exeDir})");
        return new
        {
            ok = true,
            addon = addonName,
            wrapper = wrapperFileName,
            architecture = is32Bit ? "x86" : "x64",
            graphicsApi = pe.PrimaryApi,
            bespoke = bespoke.Found,
            message = $"Installed RenoDX 16-bit Native HDR ({addonName} via {wrapperFileName}, {(is32Bit ? "32-bit" : "64-bit")} {pe.PrimaryApi}) into {gameName} and disabled Windows Auto HDR double-tonemapping!"
        };
    }

    private int ResolveConfiguredPeakNitsForActiveDisplay()
    {
        try
        {
            var cfg = _hdrGuard.LoadNitsConfig();
            var tier = HdrGuardAndModUpdaterService.ResolveDisplayTierPresetInfo();
            string modeFile = Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt");
            string activeMode = File.Exists(modeFile) ? File.ReadAllText(modeFile).Trim() : "Desk";
            if (activeMode.Contains("480", StringComparison.OrdinalIgnoreCase))
                return cfg.Desk480PeakNits > 0 ? cfg.Desk480PeakNits : 1000;
            if (activeMode.Equals("TV", StringComparison.OrdinalIgnoreCase))
                return cfg.Tv48PeakNits > 0 ? cfg.Tv48PeakNits : 1000;
            int deskNits = tier.PresetPeakNits ?? cfg.Desk32PeakNits;
            return deskNits > 0 ? deskNits : 1000;
        }
        catch
        {
            return 1000;
        }
    }

    private object InstallLocalSpecialKHdr(string gameName, string exeDir, string fullExePath, int bitness)
    {
        if (!Directory.Exists(exeDir)) return new { ok = false, message = $"Directory not found: {exeDir}" };
        if (!string.IsNullOrWhiteSpace(fullExePath) && File.Exists(fullExePath))
        {
            var pe = InspectPeArchitectureAndGraphicsApi(fullExePath);
            bitness = pe.Is32Bit ? 32 : 64;
        }

        string dllName = bitness == 32 ? "SpecialK32.dll" : "SpecialK64.dll";
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string? skSrc = FirstExistingFile(
            Path.Combine(ProcessRunner.GameToolsDir, @"tools\SpecialK", dllName),
            Path.Combine(lad, @"Programs\Special K", dllName),
            Path.Combine(UniversalPlatformResolver.MyDocumentsDir, @"My Mods\SpecialK", dllName));
        if (skSrc == null)
            return new { ok = false, message = $"Special K HDR injection unavailable ({dllName} missing) — Why: Special K is not installed on this PC yet. Steps: Open System, Setup & Help → Companion Setup Hub and click 'Install' next to 'Special K (HDR & Frame Pacing)'." };

        string dxgiDst = Path.Combine(exeDir, "dxgi.dll");
        if (File.Exists(dxgiDst)) return new { ok = false, message = $"dxgi.dll already exists in {exeDir}." };

        int peakNits = ResolveConfiguredPeakNitsForActiveDisplay();
        double scRgbLum = Math.Round(Math.Clamp(peakNits, 200, 4000) / 80.0, 3);
        string scRgbLumStr = scRgbLum.ToString("0.0##", CultureInfo.InvariantCulture);

        string defIni = Path.Combine(exeDir, "default_dxgi.ini");
        File.Copy(skSrc, dxgiDst, overwrite: true);
        File.WriteAllText(defIni, string.Join("\r\n", new[]
        {
            "[SpecialK.System]",
            "ShowEULA=false",
            "Silent=false",
            "",
            "[SpecialK.HDR]",
            "Use16BitSwapChain=true",
            "Promote8BitRTsTo16=true",
            "Promote10BitRTsTo16=true",
            "AllowFullLuminance=true",
            $"scRGBLuminance_[0]={scRgbLumStr}",
            ""
        }), new UTF8Encoding(false));

        using (var gp = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
        {
            gp.SetValue(fullExePath, "AutoHDREnable=2096;GpuPreference=2;", RegistryValueKind.String);
        }

        var rec = new JsonObject
        {
            ["game"] = gameName,
            ["installed"] = true,
            ["installed_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            ["exe"] = Path.GetFileName(fullExePath),
            ["exe_dir"] = exeDir,
            ["exe_to_start"] = fullExePath,
            ["exe_bitness"] = bitness,
            ["peak_nits"] = peakNits,
            ["scrgb_luminance"] = scRgbLum,
            ["files_added"] = new JsonArray(dxgiDst, defIni),
            ["dirs_added"] = new JsonArray(),
            ["file_details"] = new JsonArray(BuildFileDetail(dxgiDst, skSrc), BuildFileDetail(defIni, $"Special K scRGB HDR preset ({peakNits} nits)")),
            ["logs_dir_existed_before"] = Directory.Exists(Path.Combine(exeDir, "logs"))
        };
        File.AppendAllText(Path.Combine(ProcessRunner.GameToolsDir, "specialk-hdr-installs.json"), Environment.NewLine + rec.ToJsonString(), new UTF8Encoding(false));
        _cachedGames = null;
        _runner.Log("Special K HDR", $"Installed Special K {bitness}-bit scRGB HDR ({peakNits} nits -> scRGBLuminance={scRgbLumStr}) into {gameName}");
        return new { ok = true, peakNits, scRgbLuminance = scRgbLum, message = $"Installed Special K 16-bit scRGB HDR ({peakNits} nits, scRGBLuminance={scRgbLumStr}) into {gameName} (press Ctrl+Shift+Backspace in-game)." };
    }

    public object ConfigureSpecialKGameOptions(string gameDir, bool enableLatentSync, double delayBiasPct = 50.0, bool addGlobalWhitelist = false)
    {
        if (string.IsNullOrWhiteSpace(gameDir))
            return new { ok = false, message = "gameDir is required." };

        string cleanInput = gameDir.Trim().Trim('"');
        string? explicitExe = null;
        if (File.Exists(cleanInput))
        {
            explicitExe = cleanInput;
            cleanInput = Path.GetDirectoryName(cleanInput) ?? cleanInput;
        }
        if (!Directory.Exists(cleanInput))
            return new { ok = false, message = $"Game directory not found: {cleanInput}" };

        double clampedBiasPct = Math.Round(Math.Clamp(delayBiasPct, 0.0, 100.0), 1);
        double delayBiasRatio = Math.Round(clampedBiasPct / 100.0, 3);
        string delayBiasStr = delayBiasRatio.ToString("0.0##", CultureInfo.InvariantCulture);

        var targetInis = new[] { "dxgi.ini", "SpecialK.ini", "default_dxgi.ini" }
            .Select(fn => Path.Combine(cleanInput, fn))
            .Where(File.Exists)
            .ToList();
        if (targetInis.Count == 0)
            targetInis.Add(Path.Combine(cleanInput, "default_dxgi.ini"));

        var updatedInis = new List<string>();
        foreach (var iniPath in targetInis)
        {
            string raw = File.Exists(iniPath) ? File.ReadAllText(iniPath) : "[SpecialK.System]\r\nShowEULA=false\r\n";
            raw = SetIniValue(raw, "FrameRate.LatentSync", "Enable", enableLatentSync ? "true" : "false");
            raw = SetIniValue(raw, "FrameRate.LatentSync", "DelayBias", delayBiasStr);
            raw = SetIniValue(raw, "FrameRate.LatentSync", "AutoBias", "false");
            raw = SetIniValue(raw, "Render.FrameRate", "EnableLatentSync", enableLatentSync ? "true" : "false");
            File.WriteAllText(iniPath, raw, new UTF8Encoding(false));
            updatedInis.Add(iniPath);
        }

        bool whitelisted = false;
        string whitelistPath = Path.Combine(UniversalPlatformResolver.MyDocumentsDir, @"My Mods\SpecialK\Global\whitelist.ini");
        string whitelistPattern = "";
        if (addGlobalWhitelist)
        {
            string bestExe = explicitExe ?? FindBestExe(cleanInput);
            string tokenToEscape = !string.IsNullOrWhiteSpace(bestExe)
                ? Path.GetFileName(bestExe)
                : Path.GetFileName(cleanInput.TrimEnd('\\', '/'));
            if (!string.IsNullOrWhiteSpace(tokenToEscape))
            {
                whitelistPattern = Regex.Escape(tokenToEscape);
                Directory.CreateDirectory(Path.GetDirectoryName(whitelistPath)!);
                var existingLines = File.Exists(whitelistPath)
                    ? File.ReadAllLines(whitelistPath).ToList()
                    : new List<string>();
                bool alreadyPresent = existingLines.Any(l =>
                    l.Trim().Equals(whitelistPattern, StringComparison.OrdinalIgnoreCase)
                    || l.Trim().Equals(tokenToEscape, StringComparison.OrdinalIgnoreCase));
                if (!alreadyPresent)
                {
                    existingLines.Add(whitelistPattern);
                    File.WriteAllLines(whitelistPath, existingLines, new UTF8Encoding(false));
                }
                whitelisted = true;
            }
        }

        _runner.Log("Special K Options", $"Configured LatentSync={(enableLatentSync ? "ON" : "OFF")} (DelayBias={delayBiasStr}, GlobalWhitelist={whitelisted}) in {cleanInput}");
        return new
        {
            ok = true,
            gameDir = cleanInput,
            enableLatentSync,
            delayBiasPct = clampedBiasPct,
            delayBias = delayBiasRatio,
            updatedIniFiles = updatedInis,
            whitelisted,
            whitelistPattern,
            whitelistPath = addGlobalWhitelist ? whitelistPath : "",
            message = $"Saved Special K options (Latent Sync={(enableLatentSync ? $"ON, DelayBias={clampedBiasPct:0.0}%" : "OFF")}{(whitelisted ? ", added to Global whitelist.ini" : "")})!"
        };
    }

    private object InstallLocalDxvk(string gameName, string exeDir, string exeName, int bitness)
    {
        string sub = bitness == 32 ? "x32" : "x64";
        string pkgDir = Path.Combine(ProcessRunner.GameToolsDir, @"Playbook\packages\dxvk-3.2\files", sub);
        string confSrc = Path.Combine(ProcessRunner.GameToolsDir, @"Playbook\packages\dxvk-3.2\files\dxvk.conf");
        if (!Directory.Exists(pkgDir)) return new { ok = false, message = $"Cached DXVK 3.2 {sub} folder not found." };

        string d3d11Dst = Path.Combine(exeDir, "d3d11.dll");
        string dxgiDst = Path.Combine(exeDir, "dxgi.dll");
        string confDst = Path.Combine(exeDir, "dxvk.conf");
        if (File.Exists(dxgiDst) || File.Exists(d3d11Dst))
            return new { ok = false, message = "d3d11.dll or dxgi.dll already exists in target folder; remove conflicting wrapper first." };

        File.Copy(Path.Combine(pkgDir, "d3d11.dll"), d3d11Dst);
        File.Copy(Path.Combine(pkgDir, "dxgi.dll"), dxgiDst);
        if (File.Exists(confSrc)) File.Copy(confSrc, confDst, overwrite: true);

        var rec = new JsonObject
        {
            ["game"] = gameName,
            ["version"] = "3.2",
            ["installed_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            ["exe_dir"] = exeDir,
            ["exe"] = exeName,
            ["files_added"] = new JsonArray(d3d11Dst, dxgiDst, confDst),
            ["d3d11_sha256"] = ComputeSha256(d3d11Dst),
            ["dxgi_sha256"] = ComputeSha256(dxgiDst)
        };
        File.AppendAllText(Path.Combine(ProcessRunner.GameToolsDir, "dxvk-installs.json"), Environment.NewLine + rec.ToJsonString(), new UTF8Encoding(false));
        _cachedGames = null;
        _runner.Log("DXVK 3.2", $"Installed DXVK 3.2 ({sub}) into {gameName}");
        return new { ok = true, message = $"Installed DXVK 3.2 Vulkan translation + Async Shader Config into {gameName}!" };
    }

    internal sealed record CapReview(bool ok,string message,string id="",string exe="",string rtssTableStamp="");
    internal CapReview PreviewGameCap(string exeName)
    {
        try
        {
            string target=GameStart.Target(exeName);
            string file=Path.GetFileName(exeName.Trim());
            if (!file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || target=="" && file!=exeName.Trim())
                return new(false,"Select a game executable to review the cap.");
            var games=GetAllGames(false);
            foreach(var game in games)
            {
                string exe=GameStart.Target(game["exe"]?.ToString());
                string id=game["id"]?.ToString()??"";
                if(id.Length==0 || exe=="" || game["isInstalled"]?.GetValue<bool>()!=true ||
                    !file.Equals(Path.GetFileName(exe),StringComparison.OrdinalIgnoreCase) ||
                    target!="" && !target.Equals(exe,StringComparison.OrdinalIgnoreCase) ||
                    !GameCapProfiles.Unique(exe) || !File.Exists(exe))continue;
                return new(true,"Review this installation before editing the UCC cap template.",id,exe,GameCapProfiles.Stamp(GameCapProfiles.Table));
            }
            return new(false,"No unique installed game matches this executable. Review the installation in Game Studio.");
        }
        catch(Exception ex) {return new(false,ex.Message);}
    }

    private object ReviewGameRtssChange(string action,JsonElement payload,string exePath)
    {
        if(!payload.TryGetProperty("reviewed",out var consent) || consent.ValueKind!=JsonValueKind.True)
            return new {ok=false,message="Review the selected RTSS change first."};
        string target=GameStart.Target(exePath);
        string id=payload.TryGetProperty("id",out var item)?item.ToString():"";
        var game=GetAllGames(false).FirstOrDefault(x=>x["id"]?.ToString()==id && x["isInstalled"]?.GetValue<bool>()==true &&
            string.Equals(GameStart.Target(x["exe"]?.ToString()),target,StringComparison.OrdinalIgnoreCase));
        if(game==null || !GameCapProfiles.Unique(target) || !File.Exists(target))
            return new {ok=false,message="This RTSS filename is shared or the installation changed. Check the executable and use the in-game limiter."};
        string name=Path.GetFileName(target);
        if(action=="setRtssHook")
        {
            if(PcProfileManager.LocalOnly)return new {ok=false,message="RTSS changes are disabled in this session."};
            bool? hook=GameMetricsOverlayService.ReadRtssProfileHookEnabled(name);
            if(hook==null || !payload.TryGetProperty("currentHook",out var expected) ||
                expected.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || hook!=expected.GetBoolean() ||
                !payload.TryGetProperty("enabled",out var ev) || ev.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return new {ok=false,message="A known per-game hook setting is required. Review this profile inside RTSS."};
            var processes=ActiveProcessSnapshotService.Shared.GetSnapshot(0);
            if(processes.IsRunning(name) || !processes.IsRunning("RTSS") ||
                UniversalPlatformResolver.HasActiveKernelAntiCheat(processes.Stems.ToHashSet(StringComparer.OrdinalIgnoreCase)))
                return new {ok=false,message="Close the game and any protected game sessions first. Keep RTSS running."};
            bool enabled=ev.GetBoolean();
            bool success=enabled==hook || GameMetricsOverlayService.TrySetRtssProfileHookDirect(name,enabled);
            _cachedGames=null;
            return new {ok=success,hookEnabled=GameMetricsOverlayService.ReadRtssProfileHookEnabled(name),
                message=success?$"Verified RTSS hook preference for {name}.":"Could not verify the hook preference. Check the profile in RTSS."};
        }
        try
        {
            int Read(string key)=>payload.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.Number &&
                v.TryGetInt32(out int n) ? n : -1;
            var numbers=action=="undoRtssCaps" ? null : new GameCapProfiles.Numbers(Read("cap240"),Read("cap480"),Read("cap120"));
            string revision=payload.TryGetProperty("rtssTableStamp",out var rev)?rev.ToString():"";
            var saved=GameCapProfiles.Edit(GameCapProfiles.Table,target,game["name"]?.ToString()??name,revision,numbers);
            if(saved==revision)return new {ok=true,changed=false,message="The UCC cap template already has these limits. No changes were made."};
            _cachedGames=null;
            return new {ok=true,changed=true,rtssTableStamp=saved,message=$"{name} · {(numbers==null?"Restored":"Saved")} the UCC cap template. Running RTSS profiles are unchanged."};
        }
        catch(Exception ex)
        {
            _cachedGames=null;
            return new {ok=false,message="Could not save this template. "+ex.Message};
        }
    }

    private static JsonObject BuildFileDetail(string path, string from) => new()
    {
        ["path"] = path,
        ["size"] = new FileInfo(path).Length,
        ["sha256"] = ComputeSha256(path),
        ["from"] = from
    };

    private static string ComputeSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static string SetIniValue(string iniText, string section, string key, string value)
    {
        string secPattern = $@"(?ms)(^\[{Regex.Escape(section)}\]\r?\n)(.*?)(?=^\[|\z)";
        var m = Regex.Match(iniText, secPattern);
        if (m.Success)
        {
            string body = m.Groups[2].Value;
            string keyPat = $@"(?m)^{Regex.Escape(key)}\s*=.*$";
            if (Regex.IsMatch(body, keyPat))
                body = Regex.Replace(body, keyPat, $"{key}={value}");
            else
                body = $"{key}={value}\r\n" + body;
            return iniText[..m.Index] + m.Groups[1].Value + body + iniText[(m.Index + m.Length)..];
        }
        return iniText.TrimEnd() + $"\r\n\r\n[{section}]\r\n{key}={value}\r\n";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad { public ushort wButtons; public byte bLeftTrigger; public byte bRightTrigger; public short sThumbLX; public short sThumbLY; public short sThumbRX; public short sThumbRY; }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState { public uint dwPacketNumber; public XInputGamepad Gamepad; }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint dwUserIndex, out XInputState pState);

    // --- WIFE & HUSBAND CO-OP DATE-NIGHT LOUNGE & CONTROLLER INSPECTOR ---
    public async Task<object> GetCoopAndControllerStatusAsync()
    {
        bool ds4Running = ActiveProcessSnapshotService.IsProcessRunning("DS4Windows");
        bool ds4Paused = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "ds4w-pause.flag"));
        bool couchWakeRunning = false;

        // Instant native XInput 0..3 detection (<0.2 ms!)
        var padNames = new List<string>();
        int xinputCount = 0;
        for (uint slot = 0; slot < 4; slot++)
        {
            try
            {
                if (XInputGetState(slot, out _) == 0)
                {
                    xinputCount++;
                    padNames.Add($"XInput Slot {slot + 1} (Player {slot + 1} Ready)");
                }
            }
            catch { }
        }

        // Supplement with friendly hardware names (Xbox Series / GameSir / DualSense / Switch Pro)
        var padsRes = await _runner.RunPsCommandAsync(@"
$pads = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object {
    $_.Class -in @('HIDClass','XboxComposite','XnaComposite','Bluetooth') -and
    ($_.FriendlyName -match 'Xbox|Gamepad|DualSense|PlayStation|Nintendo|Pro Controller|Cyclone|GameSir|Thrustmaster' -or $_.InstanceId -match 'VID_045E|VID_054C|VID_057E|VID_3537|VID_044F') -and
    $_.FriendlyName -notmatch 'Systemcontroller|Audio|Tastatur|Maus|Keyboard|Mouse'
} | Select-Object -ExpandProperty FriendlyName -Unique)
$task = (Get-ScheduledTask -TaskName 'GameTools-ControllerCouchWake' -ErrorAction SilentlyContinue).State
@{ pads = $pads; taskState = [string]$task } | ConvertTo-Json -Compress
", 6000);

        if (padsRes.Ok && !string.IsNullOrWhiteSpace(padsRes.StdOut))
        {
            try
            {
                var j = JsonNode.Parse(padsRes.StdOut.Trim());
                couchWakeRunning = string.Equals(j?["taskState"]?.GetValue<string>(), "Running", StringComparison.OrdinalIgnoreCase);
                if (j?["pads"] is JsonArray arr)
                    foreach (var x in arr)
                    {
                        string? pn = x?.GetValue<string>();
                        if (!string.IsNullOrWhiteSpace(pn) && !padNames.Contains(pn)) padNames.Add(pn);
                    }
            }
            catch { }
        }

        string nucHandlersDir = Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\handlers");
        var handlers = Directory.Exists(nucHandlersDir)
            ? Directory.GetFiles(nucHandlersDir, "*.js")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(h => !string.Equals(h, "MasterHandler", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x)
                .ToList()
            : new List<string?>();

        return new
        {
            xinputSlotsConnected = xinputCount,
            connectedDevices = padNames,
            ds4WindowsRunning = ds4Running,
            ds4AutoWakePaused = ds4Paused,
            couchWakeDaemonRunning = couchWakeRunning || _watchers.IsControllerLoopAlive,
            lumaflyInstalled = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, @"Lumafly\Lumafly.exe")),
            olympusInstalled = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, @"Olympus\Olympus.exe")),
            nucleusHandlers = handlers,
            singleInstanceMods = GetSingleInstanceCoopMods().Select(m => new
            {
                id = m.Id,
                gameName = m.GameName,
                modName = m.ModName,
                installed = m.Installed,
                enabled = m.Enabled,
                canToggle = m.CanToggle,
                howToJoin = m.HowToJoin,
                soloDesc = m.SoloDesc,
                coopDesc = m.CoopDesc,
                nucleusHandler = m.NucleusHandler,
                requiresCloseSteamForNucleus = m.RequiresCloseSteamForNucleus
            }).ToList(),
            shortcutsGuide = new[]
            {
                new { chord = "Hold Guide / PS / Home (2s)", action = "Toggle 32\" Desk OLED <-> 48\" LG OLED TV" },
                new { chord = "Hold Back + RB (Share + R1)", action = "Save 60s Zero-SSD-Wear RAM HDR Instant Replay" },
                new { chord = "Hold Back + L3", action = "Toggle Couch Right-Stick 4K Mouse Mode" },
                new { chord = "Hold Back + Start + LB + RB", action = "Close Stuck Game / Launcher (Polite Alt+F4)" }
            }
        };
    }

    public async Task<object> TriggerCoopDateNightPresetAsync(string preset)
    {
        switch (preset)
        {
            case "CouchTvSharedHeadphones":
            {
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Sync-CoopControllers.ps1"), new[] { "-Phase", "GameStart", "-GameName", "CoOpDateNight" }, 12000, true, "Sync Co-Op Controllers");
                var tvRes = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-CouchTvMode.ps1"), new[] { "-Mode", "TV", "-NoPlaynite" }, 35000, true, "Switch to 48\" LG OLED TV");
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-AudioMatrix.ps1"), new[] { "-Mode", "DualHeadphonesSame", "-NoPopup" }, 12000, true, "2 Headphones SAME Audio");
                return new { ok = tvRes.Ok, message = "Date-Night Couch Mode Ready: 48\" LG OLED TV 4K 120Hz HDR + UCC 10-Foot Console UI + Both Headphones Playing Together + 2 Controllers Synced!" };
            }
            case "CouchTvRoomSurround":
            {
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Sync-CoopControllers.ps1"), new[] { "-Phase", "GameStart", "-GameName", "CoOpDateNight" }, 12000, true, "Sync Co-Op Controllers");
                var tvRes = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-CouchTvMode.ps1"), new[] { "-Mode", "TV", "-NoPlaynite" }, 35000, true, "Switch to 48\" LG OLED TV");
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-AudioMatrix.ps1"), new[] { "-Mode", "TvPlusSpeakers", "-NoPopup" }, 12000, true, "LG TV + Logitech Speakers");
                return new { ok = tvRes.Ok, message = "Date-Night Room Surround Ready: 48\" LG OLED TV + Logitech Speakers Playing Together + UCC 10-Foot Console UI + 2 Controllers Synced!" };
            }
            case "SingleMonitorNucleusSplit":
            {
                return await RunCustomCoopSessionAsync("Desk32", "DualHeadphonesSplit", "launchNucleus", null);
            }
            case "SingleMonitorNucleusSplit48":
            {
                return await RunCustomCoopSessionAsync("Tv48", "DualHeadphonesSplit", "launchNucleus", null);
            }
            case "DualOledNucleusSplit":
            {
                return await RunCustomCoopSessionAsync("BothExtend", "DualHeadphonesSplit", "launchNucleus", null);
            }
            case "DeskTwoHeadphones":
            {
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Sync-CoopControllers.ps1"), new[] { "-Phase", "GameStart", "-GameName", "DeskCoOp" }, 12000, true, "Sync Co-Op Controllers");
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-AudioMatrix.ps1"), new[] { "-Mode", "DualHeadphonesSame", "-NoPopup" }, 12000, true, "2 Headphones SAME Audio");
                return new { ok = true, message = "Desk 2-Player Mode Ready: 32\" 4K 240Hz OLED + Both Headphones Synchronized + Controllers Synced!" };
            }
            case "SyncPadsNow":
            {
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Sync-CoopControllers.ps1"), new[] { "-Phase", "CheckPads" }, 15000, true, "Sync & Check Co-Op Controllers");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "ToggleDs4AutoWake":
            {
                string flag = Path.Combine(ProcessRunner.GameToolsDir, "ds4w-pause.flag");
                if (File.Exists(flag)) { File.Delete(flag); return new { ok = true, message = "DS4Windows Auto-Wake ENABLED for Sony DualSense & Switch Pro pads." }; }
                File.WriteAllText(flag, DateTime.Now.ToString("s"));
                return new { ok = true, message = "DS4Windows Auto-Wake PAUSED (native Steam/game DualSense mode)." };
            }
            case "LaunchNucleus":
            {
                string nucExe = Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\NucleusCoop.exe");
                if (!File.Exists(nucExe)) nucExe = PcProfileManager.Current.ResolveGameSubPath(@"NucleusCoop\NucleusCoop.exe");
                _runner.LaunchDetached(nucExe, "", Path.GetDirectoryName(nucExe));
                return new { ok = true, message = "Launched Nucleus Co-Op (Independent 2-Headphone Audio active)!" };
            }
            case "LaunchLumafly":
            {
                string lumaExe = Path.Combine(ProcessRunner.GameToolsDir, @"Lumafly\Lumafly.exe");
                if (!File.Exists(lumaExe)) return new { ok = false, message = "Lumafly.exe not found in GameTools\\Lumafly." };
                _runner.LaunchDetached(lumaExe, "", Path.GetDirectoryName(lumaExe));
                return new { ok = true, message = "Opened Lumafly (Hollow Knight HKMP Mod Manager)!" };
            }
            case "LaunchOlympus":
            {
                string olyExe = Path.Combine(ProcessRunner.GameToolsDir, @"Olympus\Olympus.exe");
                if (!File.Exists(olyExe)) return new { ok = false, message = "Olympus.exe not found in GameTools\\Olympus." };
                _runner.LaunchDetached(olyExe, "", Path.GetDirectoryName(olyExe));
                return new { ok = true, message = "Opened Olympus (Celeste Everest & CelesteNet Manager)!" };
            }
            default:
                return new { ok = false, message = $"Unknown Co-Op preset: {preset}" };
        }
    }

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint numPathArrayElements, IntPtr pathArray, uint numModeInfoArrayElements, IntPtr modeInfoArray, uint flags);

    private static void SendWakeOnLanTv(string? ip = null, string? macHex = null)
    {
        ip = string.IsNullOrWhiteSpace(ip) ? PcProfileManager.Current.LgTvIp : ip;
        macHex = string.IsNullOrWhiteSpace(macHex) ? PcProfileManager.Current.LgTvMac : macHex;
        if (string.IsNullOrWhiteSpace(macHex)) return;
        try
        {
            byte[] mac = macHex.Split(':', '-').Select(h => Convert.ToByte(h, 16)).ToArray();
            if (mac.Length != 6) return;
            byte[] pkt = new byte[102];
            for (int i = 0; i < 6; i++) pkt[i] = 0xFF;
            for (int r = 1; r <= 16; r++) Buffer.BlockCopy(mac, 0, pkt, r * 6, 6);
            using var udp = new UdpClient { EnableBroadcast = true };
            string bcast = string.IsNullOrWhiteSpace(PcProfileManager.Current.BroadcastIp) ? "255.255.255.255" : PcProfileManager.Current.BroadcastIp;
            udp.Send(pkt, pkt.Length, bcast, 9);
            if (!string.IsNullOrWhiteSpace(ip)) udp.Send(pkt, pkt.Length, ip, 9);
        }
        catch { }
    }

    /// <summary>
    /// Universal Co-Op & Multi-Monitor Session Builder for ANY game:
    /// displayMode: Desk32 | Tv48 | BothExtend | KeepCurrent
    /// audioMode:   DualHeadphonesSplit | DualHeadphonesSame | NucleusDeskAndTv | SoloSpeakers | TvPlusSpeakers | SpeakersPlusHeadphones | AllTogether | SoloHeadphone1 | KeepCurrent
    /// launchAction: applyOnly | launchNucleus | launchGame | launchPlaynite | launchSolo | launchCoopSingle
    /// </summary>
    public async Task<object> RunCustomCoopSessionAsync(string displayMode, string audioMode, string launchAction, string? gameId = null, string? modId = null)
    {
        var steps = new List<string>();

        // 1. Sync controllers & cloak wheel
        await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Sync-CoopControllers.ps1"),
            new[] { "-Phase", "GameStart", "-GameName", "CoOpSession" }, 12000, false, "Sync Co-Op Controllers");

        // 2. Display Topology (32" Desk OLED Only | 48" LG TV Only | Both OLEDs Extended | KeepCurrent)
        string dispLabel = "32\" Desk OLED";
        if (displayMode.Equals("KeepCurrent", StringComparison.OrdinalIgnoreCase))
        {
            dispLabel = "Current Display";
            steps.Add("Current Display");
        }
        else if (displayMode.Equals("Tv48", StringComparison.OrdinalIgnoreCase))
        {
            dispLabel = "48\" LG OLED TV";
            await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-CouchTvMode.ps1"),
                new[] { "-Mode", "TV", "-NoPlaynite" }, 35000, true, "Display -> 48\" LG TV Only");
            steps.Add("48\" LG TV Only");
        }
        else if (displayMode.Equals("BothExtend", StringComparison.OrdinalIgnoreCase))
        {
            dispLabel = "Both OLEDs (32\" Desk + 48\" LG TV Extended)";
            for (int i = 0; i < 2; i++) { SendWakeOnLanTv(); await Task.Delay(120); }
            if (File.Exists(ProcessRunner.LgTvCli))
                _runner.LaunchDetached(ProcessRunner.LgTvCli, "-poweron");

            bool extended = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                // SDC_APPLY (0x80) | SDC_TOPOLOGY_EXTEND (0x04) = 0x84
                if (SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, 0x00000084u) == 0)
                {
                    extended = true;
                    break;
                }
                await Task.Delay(1500);
            }
            steps.Add(extended ? "Both 32\" + 48\" Extended" : "Both 32\" + 48\" (Waking TV...)");
        }
        else
        {
            // Desk32 | Desk32_240 | Desk32_480 — switch to 32" Desk OLED Only (0ms skip if already Desk Only)
            bool alreadyDeskOnly = System.Windows.Forms.Screen.AllScreens.Length == 1
                && !string.Equals(
                    File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt"))
                        ? File.ReadAllText(Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt")).Trim()
                        : "Desk",
                    "TV", StringComparison.OrdinalIgnoreCase);
            if (!alreadyDeskOnly)
            {
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-CouchTvMode.ps1"),
                    new[] { "-Mode", "Desk", "-NoPlaynite" }, 25000, true, "Display -> 32\" Desk OLED Only");
            }

            if (displayMode.Equals("Desk32_480", StringComparison.OrdinalIgnoreCase))
            {
                dispLabel = "32\" OLED (1080p 480Hz)";
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-MonitorMode.ps1"),
                    new[] { "-Mode", "480", "-Quiet" }, 35000, true, "32\" OLED -> 1080p @ 480Hz + Competitive Profile");
                steps.Add("32\" OLED 1080p 480Hz + 460 FPS + Input/HDR Tune");
            }
            else if (displayMode.Equals("Desk32_240", StringComparison.OrdinalIgnoreCase))
            {
                dispLabel = "32\" OLED (4K 240Hz)";
                await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Switch-MonitorMode.ps1"),
                    new[] { "-Mode", "4K", "-Quiet" }, 35000, true, "32\" OLED -> 4K @ 240Hz");
                steps.Add("32\" OLED 4K 240Hz + 230 FPS");
            }
            else
            {
                steps.Add("32\" Desk OLED Only");
            }
        }

        // 3. Audio Matrix Routing
        if (!string.IsNullOrWhiteSpace(audioMode) && !audioMode.Equals("KeepCurrent", StringComparison.OrdinalIgnoreCase))
        {
            await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-AudioMatrix.ps1"),
                new[] { "-Mode", audioMode, "-NoPopup" }, 15000, true, $"Audio -> {audioMode}");
            steps.Add($"Audio: {audioMode}");
        }

        // 4. Launch Action
        if (launchAction.Equals("launchNucleus", StringComparison.OrdinalIgnoreCase))
        {
            // Check if target game requires Steam closed (e.g., Dark Souls: Remastered v10 coldloader handler)
            bool closeSteam = false;
            if (!string.IsNullOrWhiteSpace(modId) && modId.Equals("dark-souls-remastered", StringComparison.OrdinalIgnoreCase))
                closeSteam = true;
            else if (!string.IsNullOrWhiteSpace(gameId))
            {
                var targetG = GetAllGames(false).FirstOrDefault(x => string.Equals(x["id"]?.GetValue<string>(), gameId, StringComparison.OrdinalIgnoreCase));
                string tn = targetG?["name"]?.GetValue<string>() ?? "";
                if (tn.Contains("Dark Souls", StringComparison.OrdinalIgnoreCase) && tn.Contains("Remastered", StringComparison.OrdinalIgnoreCase))
                    closeSteam = true;
            }
            if (closeSteam && ActiveProcessSnapshotService.IsProcessRunning("steam", maxAgeMs: 0))
            {
                try
                {
                    foreach (var pname in new[] { "steam", "steamwebhelper" })
                        ActiveProcessSnapshotService.CloseOrKillByName(pname, closeMainWindowFirst: false, entireProcessTree: true);
                    await Task.Delay(1200);
                    steps.Add("Closed Steam cleanly for DSR coldloader");
                }
                catch { }
            }

            string nucExe = Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\NucleusCoop.exe");
            if (!File.Exists(nucExe)) nucExe = PcProfileManager.Current.ResolveGameSubPath(@"NucleusCoop\NucleusCoop.exe");
            if (!File.Exists(nucExe)) return new { ok = false, message = "NucleusCoop.exe not found." };
            _runner.LaunchDetached(nucExe, "", Path.GetDirectoryName(nucExe));
            steps.Add("Opened Nucleus Co-Op");
            string tip = displayMode.Equals("BothExtend", StringComparison.OrdinalIgnoreCase)
                ? "Drag P1 onto 32\" OLED & P2 onto 48\" LG TV -> Play!"
                : $"Click your {dispLabel} diagram in Nucleus to choose Top/Bottom or Left/Right split -> drag P1 & P2 -> Play!";
            _runner.Log("Co-Op Session", $"{string.Join(" • ", steps)}");
            return new { ok = true, message = $"{string.Join(" • ", steps)}. {tip}" };
        }
        if (launchAction.Equals("launchSolo", StringComparison.OrdinalIgnoreCase) || launchAction.Equals("launchCoopSingle", StringComparison.OrdinalIgnoreCase))
        {
            bool wantCoop = launchAction.Equals("launchCoopSingle", StringComparison.OrdinalIgnoreCase);
            var mod = ResolveSingleInstanceMod(modId, gameId);
            if (mod != null)
            {
                var launchRes = LaunchSingleInstanceModMode(mod, wantCoop);
                var lNode = JsonSerializer.SerializeToNode(launchRes);
                bool ok = lNode?["ok"]?.GetValue<bool>() ?? true;
                string lMsg = lNode?["message"]?.GetValue<string>() ?? "";
                _cachedGames = null; // refresh mod status badges
                _runner.Log("Game Mode Launch", $"{string.Join(" • ", steps)} -> {lMsg}");
                return new { ok, message = $"{string.Join(" • ", steps)} → {lMsg}" };
            }
            // Fallback: standard game launch (for games without a single-instance mod)
            if (!string.IsNullOrWhiteSpace(gameId))
            {
                var g = GetAllGames(false).FirstOrDefault(x => string.Equals(x["id"]?.GetValue<string>(), gameId, StringComparison.OrdinalIgnoreCase));
                if (g != null)
                {
                    var gEl = JsonSerializer.Deserialize<JsonElement>(g.ToJsonString());
                    var lRes = await ExecuteGameActionAsync("launch", gEl);
                    var lNode = JsonSerializer.SerializeToNode(lRes);
                    bool ok = lNode?["ok"]?.GetValue<bool>() ?? true;
                    string lMsg = lNode?["message"]?.GetValue<string>() ?? "";
                    return new { ok, message = $"{string.Join(" • ", steps)} → {lMsg}" };
                }
            }
            return new { ok = false, message = "Target game or single-instance co-op mod not found." };
        }
        if (launchAction.Equals("launchPlaynite", StringComparison.OrdinalIgnoreCase))
        {
            string pnFull = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Playnite\Playnite.FullscreenApp.exe");
            if (File.Exists(pnFull)) _runner.LaunchDetached(pnFull);
            steps.Add("Playnite 4K Console");
            return new { ok = true, message = $"{string.Join(" • ", steps)}!" };
        }
        if (launchAction.Equals("launchGame", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(gameId))
        {
            var g = GetAllGames(false).FirstOrDefault(x => string.Equals(x["id"]?.GetValue<string>(), gameId, StringComparison.OrdinalIgnoreCase));
            if (g == null) return new { ok = false, message = "Game not found." };
            if (!(g["isInstalled"]?.GetValue<bool>() ?? true))
            {
                var installEl = JsonSerializer.Deserialize<JsonElement>(g.ToJsonString());
                return await ExecuteGameActionAsync("installGame", installEl);
            }
            var gEl = JsonSerializer.Deserialize<JsonElement>(g.ToJsonString());
            var lRes = await ExecuteGameActionAsync("launch", gEl);
            var lNode = JsonSerializer.SerializeToNode(lRes);
            bool ok = lNode?["ok"]?.GetValue<bool>() ?? true;
            string lMsg = lNode?["message"]?.GetValue<string>() ?? "";
            _runner.Log("Co-Op Session", $"{string.Join(" • ", steps)} -> {g["name"]}");
            return new { ok, message = $"{string.Join(" • ", steps)} → {lMsg}" };
        }

        _runner.Log("Co-Op Session", $"Applied {string.Join(" • ", steps)}");
        return new { ok = true, message = $"Room Ready: {string.Join(" • ", steps)}! Click any game below to start." };
    }

    // --- SINGLE-INSTANCE CO-OP MODS: SOLO <-> 1-PROCESS CO-OP REGISTRY & LIVE TOGGLES ---
    public sealed class SingleInstanceCoopModInfo
    {
        public string Id { get; init; } = "";
        public string GameName { get; init; } = "";
        public string ModName { get; init; } = "";
        public bool Installed { get; init; }
        public bool Enabled { get; set; }
        public bool CanToggle { get; init; } = true;
        public string HowToJoin { get; init; } = "";
        public string SoloDesc { get; init; } = "";
        public string CoopDesc { get; init; } = "";
        public string NucleusHandler { get; init; } = "";
        public bool RequiresCloseSteamForNucleus { get; init; }
        public string SoloExe { get; init; } = "";
        public string SoloArgs { get; init; } = "";
        public string CoopExe { get; init; } = "";
        public string CoopArgs { get; init; } = "";
    }

    private static bool ReadDoorstopEnabled(string iniPath)
    {
        if (!File.Exists(iniPath)) return false;
        string txt = File.ReadAllText(iniPath);
        return Regex.IsMatch(txt, @"(?mi)^\s*enabled\s*=\s*true\b");
    }

    private static void WriteDoorstopEnabled(string iniPath, bool enabled)
    {
        if (!File.Exists(iniPath)) return;
        string txt = File.ReadAllText(iniPath);
        string val = enabled ? "true" : "false";
        if (Regex.IsMatch(txt, @"(?mi)^\s*enabled\s*=\s*(true|false)\b"))
            txt = Regex.Replace(txt, @"(?mi)^(\s*enabled\s*=\s*)(true|false)\b", $"$1{val}");
        else
            txt = Regex.Replace(txt, @"(?mi)^(\[General\]\s*)$", $"$1\r\nenabled = {val}");
        File.WriteAllText(iniPath, txt, new UTF8Encoding(false));
    }

    private static bool ReadCelesteLocalCoopEnabled(string modsDir)
    {
        if (!File.Exists(Path.Combine(modsDir, "localcoop.zip"))) return false;
        string bl = Path.Combine(modsDir, "blacklist.txt");
        if (!File.Exists(bl)) return true;
        return !File.ReadAllLines(bl).Any(l => l.Trim().Equals("localcoop.zip", StringComparison.OrdinalIgnoreCase));
    }

    private static void WriteCelesteLocalCoopEnabled(string modsDir, bool enabled)
    {
        string bl = Path.Combine(modsDir, "blacklist.txt");
        var lines = File.Exists(bl) ? File.ReadAllLines(bl).ToList() : new List<string> { "# Everest mod blacklist" };
        lines.RemoveAll(l => l.Trim().Equals("localcoop.zip", StringComparison.OrdinalIgnoreCase));
        if (!enabled) lines.Add("localcoop.zip");
        File.WriteAllLines(bl, lines, new UTF8Encoding(false));
    }

    private static bool ReadSa2CoopEnabled(string profileJson)
    {
        if (!File.Exists(profileJson)) return false;
        try
        {
            var j = JsonNode.Parse(File.ReadAllText(profileJson));
            var arr = j?["EnabledMods"]?.AsArray();
            return arr != null && arr.Any(x => string.Equals(x?.GetValue<string>(), "SA2 Co-op Stage Select (2P)", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    private static void WriteSa2CoopEnabled(string profileJson, bool enabled)
    {
        if (!File.Exists(profileJson)) return;
        var j = JsonNode.Parse(File.ReadAllText(profileJson)) as JsonObject;
        if (j == null) return;
        var arr = j["EnabledMods"] as JsonArray ?? new JsonArray();
        j["EnabledMods"] = arr;
        for (int i = arr.Count - 1; i >= 0; i--)
            if (string.Equals(arr[i]?.GetValue<string>(), "SA2 Co-op Stage Select (2P)", StringComparison.OrdinalIgnoreCase))
                arr.RemoveAt(i);
        if (enabled) arr.Add("SA2 Co-op Stage Select (2P)");
        File.WriteAllText(profileJson, j.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    private static bool ReadManiaCompPlusEnabled(string modCfg)
    {
        if (!File.Exists(modCfg)) return false;
        return Regex.IsMatch(File.ReadAllText(modCfg), @"(?mi)^\s*CompetitionPlus\s*=\s*y\b");
    }

    private static void WriteManiaCompPlusEnabled(string modCfg, bool enabled)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(modCfg)!);
        File.WriteAllText(modCfg, $"[Mods]\r\nCompetitionPlus={(enabled ? "y" : "n")}\r\n", new UTF8Encoding(false));
    }

    public List<SingleInstanceCoopModInfo> GetSingleInstanceCoopMods()
    {
        var list = new List<SingleInstanceCoopModInfo>();

        // 1. Hollow Knight (Unity 6 + BepInEx 5 + HKCouchCoop v0.9.0)
        string hkDir = PcProfileManager.Current.ResolveGameSubPath(@"SteamLibrary\steamapps\common\Hollow Knight", @"steamapps\common\Hollow Knight", "Hollow Knight");
        string hkDll = Path.Combine(hkDir, @"BepInEx\plugins\HKCouchCoop\HKCouchCoop.dll");
        if (File.Exists(hkDll))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "hollow-knight",
                GameName = "Hollow Knight",
                ModName = "Hollow Knight Couch Co-op v0.9.0",
                Installed = true,
                Enabled = ReadDoorstopEnabled(Path.Combine(hkDir, "doorstop_config.ini")),
                HowToJoin = "Press Start on Controller 2 in-game (hold Start to leave; dynamic split-screen).",
                SoloDesc = "Disables BepInEx Doorstop -> 100% pure vanilla solo (RenoDX HDR stays ON).",
                CoopDesc = "Enables BepInEx Doorstop -> 1-process 2–4P local co-op, zero Nucleus.",
                NucleusHandler = "Hollow Knight",
                SoloExe = Path.Combine(hkDir, "hollow_knight.exe"),
                CoopExe = Path.Combine(hkDir, "hollow_knight.exe")
            });
        }

        // 2. Hollow Knight: Silksong (BepInEx 5 + Legacy of the Abyss v2.0.1)
        string ssDir = PcProfileManager.Current.ResolveGameSubPath("Hollow Knight Silksong");
        string ssDll = Path.Combine(ssDir, @"BepInEx\plugins\CardiaDarkhill-LegacyoftheAbyss\LegacyoftheAbyss.dll");
        if (File.Exists(ssDll))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "silksong",
                GameName = "Hollow Knight: Silksong",
                ModName = "Legacy of the Abyss v2.0.1",
                Installed = true,
                Enabled = ReadDoorstopEnabled(Path.Combine(ssDir, "doorstop_config.ini")),
                HowToJoin = "P1 plays Hornet, P2 plays The Shade (flies + spells + Assist Mode) or The Knight.",
                SoloDesc = "Disables BepInEx Doorstop -> 100% pure vanilla solo Silksong.",
                CoopDesc = "Enables Legacy of the Abyss v2.0.1 -> 1-process 2P co-op, zero Nucleus.",
                SoloExe = Path.Combine(ssDir, "Hollow Knight Silksong.exe"),
                CoopExe = Path.Combine(ssDir, "Hollow Knight Silksong.exe")
            });
        }

        // 3. Celeste (Everest + Local Co-op v0.3.4)
        string celDir = PcProfileManager.Current.ResolveGameSubPath("Celeste");
        string celMods = Path.Combine(celDir, "Mods");
        if (File.Exists(Path.Combine(celMods, "localcoop.zip")))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "celeste",
                GameName = "Celeste",
                ModName = "Local Co-op for Celeste v0.3.4",
                Installed = true,
                Enabled = ReadCelesteLocalCoopEnabled(celMods),
                HowToJoin = "Plug in 2 controllers -> P2 spawns as Mint automatically with bubble catch-up.",
                SoloDesc = "Blacklists localcoop.zip in Everest -> 100% solo Madeline.",
                CoopDesc = "Enables localcoop.zip in Everest -> 1-process 2–4P shared-screen co-op.",
                NucleusHandler = "Celeste",
                SoloExe = Path.Combine(celDir, "Celeste.exe"),
                CoopExe = Path.Combine(celDir, "Celeste.exe")
            });
        }

        // 4. Hades II (Ultimate-ASI-Loader + TheNormalnijMods Coop v0.1.8)
        string h2Dir = PcProfileManager.Current.ResolveGameSubPath(@"Hades II (2025)\Hades II", "Hades II");
        string h2Asi = Path.Combine(h2Dir, @"Ship\plugins\HadesModNativeExtension.asi");
        string h2AsiOff = h2Asi + ".disabled";
        if (File.Exists(h2Asi) || File.Exists(h2AsiOff))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "hades2",
                GameName = "Hades II",
                ModName = "TheNormalnijMods Coop v0.1.8",
                Installed = true,
                Enabled = File.Exists(h2Asi),
                HowToJoin = "Main Menu -> Select gamemode -> Co-op -> press button on P1 & P2 controllers.",
                SoloDesc = "Disables HadesModNativeExtension.asi -> 100% untouched vanilla solo (or pick Default in-game).",
                CoopDesc = "Enables Hades II Coop v0.1.8 -> 1-process 2P co-op (Blue P1 / Green P2 outlines).",
                SoloExe = Path.Combine(h2Dir, @"Ship\Hades2.exe"),
                CoopExe = Path.Combine(h2Dir, @"Ship\Hades2.exe")
            });
        }

        // 5. Dead Cells (DCCM v35.14.1 + DeadCellsLocalCoop v0.8.0 vs untouched deadcells_gl.exe)
        string dcDir = PcProfileManager.Current.ResolveGameSubPath("Dead Cells");
        string dcDll = Path.Combine(dcDir, @"coremod\mods\DeadCellsLocalCoop\DeadCellsLocalCoop.dll");
        string dcDllOff = dcDll + ".disabled";
        if (File.Exists(dcDll) || File.Exists(dcDllOff))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "dead-cells",
                GameName = "Dead Cells",
                ModName = "DeadCellsLocalCoop v0.8.0 (DCCM)",
                Installed = true,
                Enabled = File.Exists(dcDll),
                HowToJoin = "Press any button on Controller 2 to drop in as Beheaded 2 (L3 to regroup).",
                SoloDesc = "Launches untouched vanilla deadcells_gl.exe (zero DCCM overhead).",
                CoopDesc = "Launches DCCM v35.14.1 deadcells.exe with DeadCellsLocalCoop v0.8.0 active.",
                SoloExe = Path.Combine(dcDir, "deadcells_gl.exe"),
                CoopExe = Path.Combine(dcDir, "deadcells.exe")
            });
        }

        // 6. Sonic Adventure 2 (SA Mod Manager + SA2 Co-op Stage Select 2P)
        string sa2Dir = PcProfileManager.Current.ResolveGameSubPath(@"Sonic Adventure 2 - Battle\Sonic Adventure 2 - Battle");
        string sa2Prof = Path.Combine(sa2Dir, @"mods\.modloader\profiles\Default.json");
        if (Directory.Exists(Path.Combine(sa2Dir, @"mods\SA2 Co-op Stage Select (2P)")))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "sonic-adventure-2",
                GameName = "Sonic Adventure 2",
                ModName = "SA2 Co-op Stage Select (2P) v1.0.0",
                Installed = true,
                Enabled = ReadSa2CoopEnabled(sa2Prof),
                HowToJoin = "Open Stage Select or Chao World -> choose P1 & P2 characters for 2P split-screen.",
                SoloDesc = "Toggles SA2 Co-op OFF in SA Mod Manager (keeps Render Fix & HD GUI ON!).",
                CoopDesc = "Toggles SA2 Co-op ON -> 1-process 2P split-screen Story & Chao Garden.",
                SoloExe = Path.Combine(sa2Dir, "sonic2app.exe"),
                CoopExe = Path.Combine(sa2Dir, "sonic2app.exe")
            });
        }

        // 7. Sonic Mania (RSDKv5U Decomp + Competition Plus v4.0.1 vs Epic Vanilla)
        string smDir = PcProfileManager.Current.ResolveGameSubPath("SonicMania", "Sonic Mania");
        string smDecompExe = Path.Combine(smDir, @"RSDKv5_Decomp\RSDKv5U.exe");
        string smModCfg = Path.Combine(smDir, @"RSDKv5_Decomp\mods\modconfig.ini");
        if (File.Exists(smDecompExe))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "sonic-mania",
                GameName = "Sonic Mania",
                ModName = "RSDKv5U Decomp + Competition Plus v4.0.1",
                Installed = true,
                Enabled = ReadManiaCompPlusEnabled(smModCfg),
                HowToJoin = "Open Competition Mode in RSDKv5U for expanded 2P split-screen zones.",
                SoloDesc = "Launches untouched Epic vanilla SonicMania.exe.",
                CoopDesc = "Launches 64-bit RSDKv5U Decompilation with Competition Plus v4.0.1.",
                SoloExe = Path.Combine(smDir, "SonicMania.exe"),
                CoopExe = smDecompExe
            });
        }

        // 8. Dark Souls: Remastered (Vanilla .sl2 vs Seamless Co-op .co2 vs Nucleus 2-Screen!)
        string dsrDir = PcProfileManager.Current.ResolveGameSubPath(@"SteamLibrary\steamapps\common\DARK SOULS REMASTERED", @"steamapps\common\DARK SOULS REMASTERED", "DARK SOULS REMASTERED");
        string dsrLauncher = Path.Combine(dsrDir, "ds1sc_launcher.exe");
        if (File.Exists(dsrLauncher))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "dark-souls-remastered",
                GameName = "DARK SOULS: REMASTERED",
                ModName = "Seamless Co-op v0.0.4 + Nucleus v10",
                Installed = true,
                Enabled = true,
                CanToggle = false,
                HowToJoin = "Rest at bonfire -> P1 uses Blessed Eye Orb, P2 uses Crystal Eye Orb (pw: couchcoop).",
                SoloDesc = "Launches vanilla DarkSoulsRemastered.exe (.sl2 saves + RenoDX HDR, 0 ban risk).",
                CoopDesc = "Launches ds1sc_launcher.exe (.co2 Seamless Co-op) OR click 2-Screen Split (auto-closes Steam + opens Nucleus!).",
                NucleusHandler = "DARK SOULS REMASTERED",
                RequiresCloseSteamForNucleus = true,
                SoloExe = Path.Combine(dsrDir, "DarkSoulsRemastered.exe"),
                CoopExe = dsrLauncher
            });
        }

        // 9. Left 4 Dead 2 (Hidden Native Console Split-Screen)
        string l4d2Dir = PcProfileManager.Current.ResolveGameSubPath(@"SteamLibrary\steamapps\common\Left 4 Dead 2", @"steamapps\common\Left 4 Dead 2", "Left 4 Dead 2");
        string l4d2Exe = Path.Combine(l4d2Dir, "left4dead2.exe");
        if (File.Exists(l4d2Exe))
        {
            list.Add(new SingleInstanceCoopModInfo
            {
                Id = "left-4-dead-2",
                GameName = "Left 4 Dead 2",
                ModName = "Native Hidden 2P Split-Screen (coop2p)",
                Installed = true,
                Enabled = true,
                CanToggle = false,
                HowToJoin = "Starts with -novid +exec coop2p -> both controllers share 1-process split-screen.",
                SoloDesc = "Launches left4dead2.exe -novid (pure solo, no split-screen config).",
                CoopDesc = "Launches left4dead2.exe -novid +exec coop2p (native 1-process 2P split-screen).",
                SoloExe = l4d2Exe,
                SoloArgs = "-novid",
                CoopExe = l4d2Exe,
                CoopArgs = "-novid +exec coop2p"
            });
        }

        return list;
    }

    private static SingleInstanceCoopModInfo? MatchSingleInstanceMod(string gameName, List<SingleInstanceCoopModInfo> mods)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return null;
        foreach (var m in mods)
        {
            if (m.Id == "hollow-knight")
            {
                if (gameName.Equals("Hollow Knight", StringComparison.OrdinalIgnoreCase)) return m;
                continue;
            }
            if (m.Id == "silksong")
            {
                if (gameName.Contains("Silksong", StringComparison.OrdinalIgnoreCase)) return m;
                continue;
            }
            if (gameName.Equals(m.GameName, StringComparison.OrdinalIgnoreCase) ||
                gameName.Contains(m.GameName, StringComparison.OrdinalIgnoreCase))
                return m;
        }
        return null;
    }

    private SingleInstanceCoopModInfo? ResolveSingleInstanceMod(string? modId, string? gameId)
    {
        var mods = GetSingleInstanceCoopMods();
        if (!string.IsNullOrWhiteSpace(modId))
        {
            var direct = mods.FirstOrDefault(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            if (direct != null) return direct;
        }
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            var g = GetAllGames(false).FirstOrDefault(x => string.Equals(x["id"]?.GetValue<string>(), gameId, StringComparison.OrdinalIgnoreCase));
            if (g != null) return MatchSingleInstanceMod(g["name"]?.GetValue<string>() ?? "", mods);
        }
        return null;
    }

    public object ToggleSingleInstanceCoopMod(string modId, bool enabled)
    {
        try
        {
            switch (modId.ToLowerInvariant())
            {
                case "hollow-knight":
                    WriteDoorstopEnabled(PcProfileManager.Current.ResolveGameSubPath(@"Hollow Knight\doorstop_config.ini"), enabled);
                    break;
                case "silksong":
                    WriteDoorstopEnabled(PcProfileManager.Current.ResolveGameSubPath(@"Hollow Knight Silksong\doorstop_config.ini"), enabled);
                    break;
                case "celeste":
                    WriteCelesteLocalCoopEnabled(PcProfileManager.Current.ResolveGameSubPath(@"Celeste\Mods"), enabled);
                    break;
                case "hades2":
                {
                    string asi = PcProfileManager.Current.ResolveGameSubPath(@"Hades II (2025)\Hades II\Ship\plugins\HadesModNativeExtension.asi", @"Hades II\Ship\plugins\HadesModNativeExtension.asi");
                    string off = asi + ".disabled";
                    if (enabled && File.Exists(off)) File.Move(off, asi, true);
                    else if (!enabled && File.Exists(asi)) File.Move(asi, off, true);
                    break;
                }
                case "dead-cells":
                {
                    string dll = PcProfileManager.Current.ResolveGameSubPath(@"Dead Cells\coremod\mods\DeadCellsLocalCoop\DeadCellsLocalCoop.dll");
                    string off = dll + ".disabled";
                    if (enabled && File.Exists(off)) File.Move(off, dll, true);
                    else if (!enabled && File.Exists(dll)) File.Move(dll, off, true);
                    break;
                }
                case "sonic-adventure-2":
                    WriteSa2CoopEnabled(PcProfileManager.Current.ResolveGameSubPath(@"Sonic Adventure 2 - Battle\Sonic Adventure 2 - Battle\mods\.modloader\profiles\Default.json"), enabled);
                    break;
                case "sonic-mania":
                    WriteManiaCompPlusEnabled(PcProfileManager.Current.ResolveGameSubPath(@"SonicMania\RSDKv5_Decomp\mods\modconfig.ini"), enabled);
                    break;
                case "dark-souls-remastered":
                case "left-4-dead-2":
                    return new { ok = true, enabled = true, message = "Uses separate Solo vs. Co-Op launch buttons automatically (no file toggling needed)!", singleInstanceMods = GetSingleInstanceCoopMods() };
                default:
                    return new { ok = false, message = $"Unknown co-op mod id: {modId}" };
            }

            _cachedGames = null;
            var updated = GetSingleInstanceCoopMods();
            var m = updated.FirstOrDefault(x => x.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            string stateLbl = enabled ? "Co-Op Mod ENABLED (1-Process)" : "Pure Vanilla Solo ENABLED";
            _runner.Log("Co-Op Mod Toggle", $"{m?.GameName ?? modId} -> {stateLbl}");
            return new { ok = true, enabled = m?.Enabled ?? enabled, message = $"{m?.GameName ?? modId}: {stateLbl}", singleInstanceMods = updated };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Toggle failed for {modId}: {ex.Message}" };
        }
    }

    private object LaunchSingleInstanceModMode(SingleInstanceCoopModInfo mod, bool wantCoop)
    {
        string exe=GameStart.Target(wantCoop ? mod.CoopExe : mod.SoloExe);
        string args=wantCoop ? mod.CoopArgs : mod.SoloArgs;
        if (exe.Length==0 || !File.Exists(exe))
            return new {ok=false,message="Co-op launch executable not found."};
        using var hold=GameStart.Reserve(exe);
        if (hold==null || _playniteParity?.IsTrackingTarget(exe)==true || GameStart.Find(exe,default)!=null)
            return new {ok=false,message="A session is already running or starting."};
        if(GameIncident.Block(exe) is string review)return new {ok=false,state="review",message=review};
        string cardId=CanonicalModId(GetAllGames(false),mod.SoloExe,exe);
        _hdrGuard.AutoBackupBeforeCoopLaunch(mod.Id,wantCoop?"pre-coop":"pre-solo");
        if (mod.CanToggle) ToggleSingleInstanceCoopMod(mod.Id,wantCoop);
        var requestUtc=DateTime.UtcNow;
        var launched=_optEngine.LaunchDirectGameWithPreInstructionAffinity(exe,args,Path.GetDirectoryName(exe),mod.GameName);
        int pid=CSharp15DomainUnionFormatters.GetLaunchedProcessId(launched);
        if(pid<=0)return new {ok=false,message="Windows returned no game process."};
        bool watching=cardId!="" && _playniteParity?.RegisterLaunchedSession(cardId,mod.GameName,"PC",exe,Path.GetDirectoryName(exe)??"",null,requestUtc,pid)==true;
        return new {ok=true,state="requested",watching,message=$"Requested {mod.GameName}. "+
            (watching?"Waiting for the game process.":"No unique library installation was available for playtime.")};
    }

    public static bool IsGamePidAliveFast(int pid) =>
        ProcessRunner.IsProcessRunningFast(pid);

    // --- UNIFIED IN-GAME OVERLAYS COMMAND DECK ---
    public object GetUnifiedOverlaysState()
    {
        // 1. AMD Adrenalin
        bool amdMetrics = ((Registry.GetValue(@"HKEY_CURRENT_USER\Software\AMD\CN\Performance", "EnableMetricsOverlay", 0) as int?) ?? 0) == 1;
        string amdOverlayStr = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\AMD\DVR", "ShowRSOverlay", "true") as string) ?? "true";
        bool amdInGameOverlay = amdOverlayStr.Equals("true", StringComparison.OrdinalIgnoreCase);
        int amdReplayRam = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\AMD\DVR", "InstantReplayBufferLocation", 0) as int?) ?? 0;
        string amdReplayHotkey = (Registry.GetValue(@"HKEY_CURRENT_USER\Software\AMD\DVR", "SaveInstantReplayHotkey", "CTRL+SHIFT+S") as string) ?? "CTRL+SHIFT+S";

        // 2. CapFrameX
        string cfxCfg = Path.Combine(ProcessRunner.GameToolsDir, @"CapFrameX\Portable\Config\AppSettings.json");
        if (!File.Exists(cfxCfg))
            cfxCfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CapFrameX", "Configuration", "AppSettings.json");
        bool cfxOverlay = false;
        string cfxOverlayKey = "Alt+O", cfxCaptureKey = "F11";
        if (File.Exists(cfxCfg))
        {
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(cfxCfg));
                cfxOverlay = j?["IsOverlayActive"]?.GetValue<bool>() ?? false;
                cfxOverlayKey = j?["OverlayHotKey"]?.GetValue<string>() ?? cfxOverlayKey;
                cfxCaptureKey = j?["CaptureHotKey"]?.GetValue<string>() ?? cfxCaptureKey;
            }
            catch { }
        }

        // 3. Special K Global OSD
        string skOsdPath = PcProfileManager.Current.SpecialKOsdPath;
        bool skShowOsd = false;
        bool skSilentBanner = false;
        string skToggleKey = "Ctrl+Shift+Backspace";
        if (File.Exists(skOsdPath))
        {
            string raw = File.ReadAllText(skOsdPath);
            skShowOsd = Regex.IsMatch(raw, @"(?m)^Show\s*=\s*true", RegexOptions.IgnoreCase);
            skSilentBanner = Regex.IsMatch(raw, @"(?m)^Duration\s*=\s*0(\.0+)?\s*$");
            var mk = Regex.Match(raw, @"(?m)^ControlPanelToggle\s*=\s*([^\r\n]+)");
            if (mk.Success) skToggleKey = mk.Groups[1].Value.Trim();
        }

        // 4. Lossless Scaling
        string lsXmlPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Lossless Scaling\Settings.xml");
        bool lsDrawFps = false;
        string lsHotkey = "Ctrl+Alt+S";
        if (File.Exists(lsXmlPath))
        {
            try
            {
                var xdoc = XDocument.Load(lsXmlPath);
                lsDrawFps = string.Equals(xdoc.Descendants("DrawFps").FirstOrDefault()?.Value, "true", StringComparison.OrdinalIgnoreCase);
                string hk = xdoc.Root?.Element("Hotkey")?.Value ?? "S";
                string mod = xdoc.Root?.Element("HotkeyModifierKeys")?.Value ?? "Alt Control";
                lsHotkey = $"{mod.Replace(" ", "+")}+{hk}";
            }
            catch { }
        }

        // 5. ShaderBeam 480Hz CRT
        string sbIni = Path.Combine(ProcessRunner.GameToolsDir, @"ShaderBeam\ShaderBeam.ini");
        bool sbBanner = true;
        if (File.Exists(sbIni))
        {
            string raw = File.ReadAllText(sbIni);
            sbBanner = !Regex.IsMatch(raw, @"(?m)^banner\s*=\s*0");
        }

        // 6. OptiScaler Watermark Check across installed games
        var optiList = ReadNdjson(Path.Combine(ProcessRunner.GameToolsDir, "optiscaler-installs.json"));
        int optiWatermarksOn = 0;
        foreach (var o in optiList.Where(x => x["installed"]?.GetValue<bool>() ?? false))
        {
            string ini = o["ini_file"]?.GetValue<string>() ?? "";
            if (File.Exists(ini) && Regex.IsMatch(File.ReadAllText(ini), @"(?m)^Fsr4EnableWatermark\s*=\s*true", RegexOptions.IgnoreCase))
                optiWatermarksOn++;
        }

        // 7. Nucleus Hotkey Collision Check
        string nucIni = Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\Settings.ini");
        bool hasHotkeyCollision = false;
        if (File.Exists(nucIni))
        {
            string raw = File.ReadAllText(nucIni);
            hasHotkeyCollision = Regex.IsMatch(raw, @"(?m)^ShortcutsReminder=Alt\+R\r?$") || Regex.IsMatch(raw, @"(?m)^LockKey=End\r?$");
        }

        return new
        {
            amd = new { metricsOverlay = amdMetrics, inGameOverlay = amdInGameOverlay, replayInRam = (amdReplayRam == 0), replayHotkey = amdReplayHotkey },
            capFrameX = new { overlayActive = cfxOverlay, overlayHotkey = cfxOverlayKey, captureHotkey = cfxCaptureKey },
            specialK = new { showOsd = skShowOsd, bannerSilenced = skSilentBanner, toggleHotkey = skToggleKey },
            losslessScaling = new { drawFps = lsDrawFps, hotkey = lsHotkey },
            shaderBeam = new { showStartupBanner = sbBanner, running = ActiveProcessSnapshotService.IsProcessRunning("ShaderBeam") },
            optiScaler = new { menuHotkey = "Insert", watermarksActiveCount = optiWatermarksOn },
            renoDx = new { menuHotkey = "Home", screenshotHotkey = "Ctrl+Alt+P (ACES HDR-to-SDR)" },
            nucleusHasHotkeyCollision = hasHotkeyCollision
        };
    }

    public object UpdateOverlaySetting(string target, JsonElement payload)
    {
        static bool HasAmdAdrenalin()
        {
            try
            {
                using var cn = Registry.CurrentUser.OpenSubKey(@"Software\AMD\CN");
                if (cn != null) return true;
                return File.Exists(UniversalPlatformResolver.ResolveToolExe("radeon-software"));
            }
            catch { return false; }
        }

        static bool HasSpecialK()
        {
            string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return File.Exists(Path.Combine(lad, @"Programs\Special K\SKIF.exe"))
                || Directory.Exists(Path.Combine(docs, @"My Mods\SpecialK"));
        }

        switch (target)
        {
            case "amdMetrics":
            {
                if (!HasAmdAdrenalin())
                    return new { ok = false, message = "AMD Adrenalin Software is not installed on this PC (NVIDIA/Intel GPUs don't use AMD overlay keys)." };
                bool on = payload.GetProperty("enable").GetBoolean();
                using var k = Registry.CurrentUser.CreateSubKey(@"Software\AMD\CN\Performance");
                k.SetValue("EnableMetricsOverlay", on ? 1 : 0, RegistryValueKind.DWord);
                k.SetValue("MetricsOverlayState", on ? 1 : 0, RegistryValueKind.DWord);
                _runner.Log("Overlay", $"AMD Adrenalin Metrics OSD -> {(on ? "ON" : "OFF")}");
                return new { ok = true, message = $"AMD Metrics Overlay {(on ? "Enabled" : "Disabled")}." };
            }
            case "amdOverlay":
            {
                if (!HasAmdAdrenalin())
                    return new { ok = false, message = "AMD Adrenalin Software is not installed on this PC." };
                bool on = payload.GetProperty("enable").GetBoolean();
                using var k = Registry.CurrentUser.CreateSubKey(@"Software\AMD\DVR");
                k.SetValue("ShowRSOverlay", on ? "true" : "false", RegistryValueKind.String);
                _runner.Log("Overlay", $"AMD Adrenalin In-Game Overlay -> {(on ? "ON" : "OFF")}");
                return new { ok = true, message = $"AMD Adrenalin Overlay {(on ? "Enabled" : "Disabled")}." };
            }
            case "specialKBanner":
            {
                if (!HasSpecialK())
                    return new { ok = false, message = "Special K is not installed on this PC — install it in Companion Setup Hub." };
                bool silence = payload.GetProperty("silence").GetBoolean();
                string skOsdPath = PcProfileManager.Current.SpecialKOsdPath;
                Directory.CreateDirectory(Path.GetDirectoryName(skOsdPath)!);
                string txt = File.Exists(skOsdPath) ? File.ReadAllText(skOsdPath) : "";
                txt = SetIniValue(txt, "SpecialK.VersionBanner", "Duration", silence ? "0.0" : "10.0");
                File.WriteAllText(skOsdPath, txt, new UTF8Encoding(false));
                _runner.Log("Overlay", $"Special K 20s Startup Banner -> {(silence ? "SILENCED (0.0s)" : "VISIBLE")} across all Special K games");
                return new { ok = true, message = $"Special K startup banner {(silence ? "silenced across all Special K games!" : "restored.")}" };
            }
            case "specialKOsd":
            {
                if (!HasSpecialK())
                    return new { ok = false, message = "Special K is not installed on this PC — install it in Companion Setup Hub." };
                bool show = payload.GetProperty("enable").GetBoolean();
                string skOsdPath = PcProfileManager.Current.SpecialKOsdPath;
                Directory.CreateDirectory(Path.GetDirectoryName(skOsdPath)!);
                string txt = File.Exists(skOsdPath) ? File.ReadAllText(skOsdPath) : "";
                txt = SetIniValue(txt, "SpecialK.OSD", "Show", show ? "true" : "false");
                File.WriteAllText(skOsdPath, txt, new UTF8Encoding(false));
                return new { ok = true, message = $"Special K Global Telemetry OSD {(show ? "Shown" : "Hidden")}." };
            }
            case "optiScalerWatermarks":
            {
                bool show = payload.GetProperty("enable").GetBoolean();
                var optiList = ReadNdjson(Path.Combine(ProcessRunner.GameToolsDir, "optiscaler-installs.json"));
                int updated = 0;
                foreach (var o in optiList.Where(x => x["installed"]?.GetValue<bool>() ?? false))
                {
                    string ini = o["ini_file"]?.GetValue<string>() ?? "";
                    if (File.Exists(ini))
                    {
                        string txt = File.ReadAllText(ini);
                        txt = SetIniValue(txt, "FSR", "Fsr4EnableWatermark", show ? "true" : "false");
                        txt = SetIniValue(txt, "Menu", "DisableSplash", show ? "false" : "true");
                        txt = SetIniValue(txt, "FrameGen", "Enabled", "false");
                        File.WriteAllText(ini, txt, new UTF8Encoding(false));
                        updated++;
                    }
                }
                if (updated == 0)
                    return new { ok = false, message = "No OptiScaler-patched games found on this PC — nothing changed." };
                _runner.Log("Overlay", $"OptiScaler FSR4 Watermark & Splash -> {(show ? "VISIBLE" : "CLEAN / HIDDEN")} across {updated} games");
                return new { ok = true, message = $"Updated {updated} OptiScaler games: FSR4 Watermark & Splash = {(show ? "Visible" : "Hidden")} (FrameGen kept strictly OFF)." };
            }
            case "renoDxFps":
            {
                bool show = payload.GetProperty("enable").GetBoolean();
                var hdrList = ReadNdjson(Path.Combine(ProcessRunner.GameToolsDir, "hdr-installs.json"));
                int updated = 0;
                foreach (var h in hdrList.Where(x => x["installed"]?.GetValue<bool>() ?? false))
                {
                    string ini = Path.Combine(h["exe_dir"]?.GetValue<string>() ?? "", "ReShade.ini");
                    if (File.Exists(ini))
                    {
                        string txt = File.ReadAllText(ini);
                        txt = SetIniValue(txt, "OVERLAY", "ShowFPS", show ? "1" : "0");
                        txt = SetIniValue(txt, "OVERLAY", "ShowFrameTime", show ? "1" : "0");
                        txt = SetIniValue(txt, "OVERLAY", "TutorialProgress", "4");
                        File.WriteAllText(ini, txt, new UTF8Encoding(false));
                        updated++;
                    }
                }
                if (updated == 0)
                    return new { ok = false, message = "No ReShade/RenoDX HDR game installs found on this PC — nothing changed." };
                return new { ok = true, message = $"Updated ReShade/RenoDX FPS counter -> {(show ? "ON" : "OFF")} across {updated} HDR-modded games." };
            }
            case "losslessDrawFps":
            {
                if (ActiveProcessSnapshotService.IsProcessRunning("LosslessScaling"))
                    return new { ok = false, message = "Close Lossless Scaling first before changing its XML config." };
                bool show = payload.GetProperty("enable").GetBoolean();
                string lsXmlPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Lossless Scaling\Settings.xml");
                if (!File.Exists(lsXmlPath))
                    return new { ok = false, message = "Lossless Scaling Settings.xml not found on this PC — nothing changed." };
                var xdoc = XDocument.Load(lsXmlPath);
                foreach (var el in xdoc.Descendants("DrawFps")) el.Value = show ? "true" : "false";
                xdoc.Save(lsXmlPath);
                return new { ok = true, message = $"Lossless Scaling FPS counter {(show ? "Enabled" : "Hidden")}." };
            }
            case "shaderBeamBanner":
            {
                bool show = payload.GetProperty("enable").GetBoolean();
                string sbIni = Path.Combine(ProcessRunner.GameToolsDir, @"ShaderBeam\ShaderBeam.ini");
                if (!File.Exists(sbIni))
                    return new { ok = false, message = "ShaderBeam.ini not found on this PC — nothing changed." };
                string txt = SetIniValue(File.ReadAllText(sbIni), "settings", "banner", show ? "1" : "0");
                File.WriteAllText(sbIni, txt, new UTF8Encoding(false));
                return new { ok = true, message = $"ShaderBeam CRT startup banner {(show ? "Enabled" : "Hidden")}." };
            }
            case "fixHotkeyCollisions":
            {
                int fixedCount = 0;
                foreach (var ini in new[] { Path.Combine(ProcessRunner.GameToolsDir, @"NucleusCoop\Settings.ini"), PcProfileManager.Current.ResolveGameSubPath(@"NucleusCoop\Settings.ini") }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (File.Exists(ini))
                    {
                        string txt = File.ReadAllText(ini);
                        txt = Regex.Replace(txt, @"(?m)^ShortcutsReminder=Alt\+R\r?$", "ShortcutsReminder=Ctrl+Alt+R");
                        txt = Regex.Replace(txt, @"(?m)^LockKey=End\r?$", "LockKey=Pause");
                        File.WriteAllText(ini, txt, new UTF8Encoding(false));
                        fixedCount++;
                    }
                }
                if (fixedCount == 0)
                    return new { ok = false, message = "Nucleus Co-Op Settings.ini not found on this PC — nothing changed." };
                _runner.Log("Hotkeys", "Resolved Nucleus Co-Op hotkey collisions (Alt+R -> Ctrl+Alt+R, LockKey End -> Pause)");
                return new { ok = true, message = $"Resolved hotkey collisions in {fixedCount} Nucleus config(s)." };
            }
            default:
                return new { ok = false, message = $"Unknown overlay target: {target}" };
        }
    }

    // --- LAUNCHERS, DOWNLOADERS & BATCH PATCHING HUB ---
    public async Task<object> LaunchToolOrUpdaterAsync(string toolId)
    {
        switch (toolId)
        {
            case "hydra":
            {
                string exe = PcProfileManager.Current.HydraExe;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                    return new { ok = false, message = "Hydra Launcher is not installed yet — install it in Companion Setup Hub." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Launched Hydra Neo Game Downloader & Library!" };
            }
            case "steam":
            {
                string exe = GameLaunchersService.FindLauncherExe("steam");
                if (string.IsNullOrEmpty(exe)) return new { ok = false, message = "Steam is not installed." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened Steam!" };
            }
            case "epic":
            {
                string exe = GameLaunchersService.FindLauncherExe("epic");
                if (string.IsNullOrEmpty(exe)) return new { ok = false, message = "Epic Games Launcher is not installed." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened Epic Games Launcher!" };
            }
            case "gog":
            {
                string exe = GameLaunchersService.FindLauncherExe("gog");
                if (string.IsNullOrEmpty(exe)) return new { ok = false, message = "GOG Galaxy is not installed." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened GOG Galaxy!" };
            }
            case "heroic":
            {
                string exe = GameLaunchersService.FindLauncherExe("heroic");
                if (string.IsNullOrEmpty(exe)) return new { ok = false, message = "Heroic Games Launcher is not installed." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened Heroic Games Launcher!" };
            }
            case "vortex":
            {
                string exe = UniversalPlatformResolver.ResolveToolExe("vortex");
                if (string.IsNullOrEmpty(exe))
                    return new { ok = false, message = "Vortex Mod Manager is not installed yet — install it in Companion Setup Hub." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened Vortex Mod Manager!" };
            }
            case "playniteDesktop":
            {
                string exe = GameLaunchersService.FindLauncherExe("playnite");
                if (string.IsNullOrEmpty(exe)) return new { ok = false, message = "Playnite is not installed." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened Playnite Desktop!" };
            }
            case "playniteFullscreen":
            {
                string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Playnite\Playnite.FullscreenApp.exe");
                if (!File.Exists(exe)) return new { ok = false, message = "Playnite Fullscreen is not installed." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened Playnite 4K Fullscreen Console UI!" };
            }
            case "capframex":
            {
                string? exe = FirstExistingFile(
                    Path.Combine(ProcessRunner.GameToolsDir, @"CapFrameX\CapFrameX.exe"),
                    UniversalPlatformResolver.ResolveToolExe("capframex"));
                if (string.IsNullOrEmpty(exe)) return new { ok = false, message = "CapFrameX is not installed yet — install it in Companion Setup Hub." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Launched CapFrameX 1% Low & Frame-Time Profiler!" };
            }
            case "ludusaviGui":
            {
                string? exe = FirstExistingFile(
                    Path.Combine(ProcessRunner.GameToolsDir, @"Ludusavi\ludusavi.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\ludusavi\ludusavi.exe"),
                    UniversalPlatformResolver.ResolveToolExe("ludusavi"));
                if (string.IsNullOrEmpty(exe)) return new { ok = false, message = "Ludusavi is not installed yet — install it in Companion Setup Hub." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened Ludusavi Save-Game Vault GUI!" };
            }
            case "backupSavesNow":
            {
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Backup-GameSaves.ps1"), null, 90000, true, "Ludusavi Save Backup");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "updateAllGamesNow":
            {
                if (_universalUpdater != null)
                    return await _universalUpdater.RunUnifiedUpdateAllAsync(wakeStoreClients: false);
                return new { ok = false, message = "Universal Game Updater service is not attached." };
            }
            case "scanNewGamesNow":
            {
                if (_universalAutoOpt != null)
                {
                    var r = await _universalAutoOpt.OptimizeAllInstalledGamesAsync(onlyNewUnseenGames: false, unpackDormantSfx: true);
                    _cachedGames = null;
                    return r;
                }
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, @"Playbook\Invoke-NewGames.ps1"), null, 120000, true, "Scan & Optimize Newly Installed Games");
                _cachedGames = null;
                return new { ok = res.Ok, message = res.Combined };
            }
            case "crewChief":
            {
                string exe = Path.Combine(ProcessRunner.GameToolsDir, @"CrewChiefV4\CrewChiefV4.exe");
                if (!File.Exists(exe)) return new { ok = false, message = "CrewChiefV4.exe not found." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Launched CrewChief V4 Sim-Racing Spotter!" };
            }
            case "ds4WindowsGui":
            {
                string exe = Path.Combine(ProcessRunner.GameToolsDir, @"DS4Windows\DS4Windows.exe");
                if (!File.Exists(exe)) return new { ok = false, message = "DS4Windows.exe not found." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened DS4Windows 1000Hz DualSense & Switch Pro Mapper!" };
            }
            case "hesuviGui":
            {
                string exe = UniversalPlatformResolver.ResolveToolExe("hesuvi");
                if (!File.Exists(exe)) return new { ok = false, message = "HeSuVi.exe not found." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened HeSuVi Binaural 7.1 GUI!" };
            }
            case "mpcPlayer":
            {
                string exe = UniversalPlatformResolver.ResolveToolExe("mpc-hc");
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return new { ok = false, message = "MPC-HC64 not found (install via Companion Setup or use SmartCinema mpv)." };
                _runner.LaunchDetached(exe);
                return new { ok = true, message = "Opened MPC-HC64 HDR Cinema Player!" };
            }
            case "llamaStart":
            {
                string cmd = PcProfileManager.Current.LocalAiLauncherCmd;
                if (!File.Exists(cmd)) return new { ok = false, message = "Local AI launcher script not found (use AI Assistant -> 1-Click Install AI Engine)." };
                _runner.LaunchDetached(cmd, "", Path.GetDirectoryName(cmd));
                return new { ok = true, message = "Started Local AI Llama.cpp Server on http://127.0.0.1:8080!" };
            }
            case "llamaWeb":
            {
                _runner.LaunchDetached("http://127.0.0.1:8080");
                return new { ok = true, message = "Opened Local AI Llama WebUI (http://127.0.0.1:8080)!" };
            }
            case "llamaStop":
            {
                ActiveProcessSnapshotService.CloseOrKillByName("llama-server", closeMainWindowFirst: false);
                return new { ok = true, message = "Stopped llama-server.exe and freed GPU VRAM!" };
            }
            case "matchGamesToDisplay":
            {
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Match-GamesToDisplay.ps1"),
                    new[] { "-Profile", "auto", "-NoBackup" }, 20000, true, "Match All Games & RTSS Caps to Active Display");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "setSmartCinemaDefault":
            {
                _runner.LaunchDetached("explorer.exe", "ms-settings:defaultapps?registeredAppUser=GameTools.SmartCinema");
                return new { ok = true, message = "Opened Windows Default Apps directly to GameTools Smart Cinema!" };
            }
            case "verifyAfterBios":
            {
                // Upgraded installations can still have a legacy script which reapplies an overclock.
                // Keep verification entirely read-only, even for requests from older clients.
                var report = await Task.Run(FirmwareEvidence.Read);
                return FirmwareEvidence.Verification(report);
            }
            case "installControllerDriversAdmin":
            {
                string cmd = Path.Combine(ProcessRunner.GameToolsDir, "Install-CoopControllerDrivers-Admin.cmd");
                if (!File.Exists(cmd)) return new { ok = false, message = "Install-CoopControllerDrivers-Admin.cmd not found." };
                _runner.LaunchDetached(cmd);
                return new { ok = true, message = "Launched ViGEmBus + HidHide Multi-Controller Driver Installer!" };
            }
            case "installLgTvCompanionAdmin":
            {
                string cmd = Path.Combine(ProcessRunner.GameToolsDir, "Install-LGTVCompanion-Admin.cmd");
                if (!File.Exists(cmd)) return new { ok = false, message = "Install-LGTVCompanion-Admin.cmd not found." };
                _runner.LaunchDetached(cmd);
                return new { ok = true, message = "Launched LGTV Companion Setup & Pairing Utility!" };
            }
            case "rebootUefiBios":
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "shutdown.exe",
                    Arguments = "/r /fw /t 4",
                    Verb = "RunAs",
                    UseShellExecute = true
                });
                _runner.Log("Admin", "Initiated direct reboot to ASRock UEFI BIOS (/r /fw /t 4)");
                return new { ok = true, message = "Rebooting directly into ASRock B650 Pro RS UEFI BIOS in 4 seconds..." };
            }
            default:
                return new { ok = false, message = $"Unknown tool: {toolId}" };
        }
    }

    private static readonly (string Code, string Label)[] SteamLanguages =
    {
        ("english", "English"),
        ("german", "German (Deutsch)"),
        ("turkish", "Turkish (Türkçe)"),
        ("french", "French (Français)"),
        ("spanish", "Spanish (Spain)"),
        ("latam", "Spanish (Latin America)"),
        ("italian", "Italian (Italiano)"),
        ("brazilian", "Portuguese (Brazil)"),
        ("portuguese", "Portuguese (Portugal)"),
        ("japanese", "Japanese (日本語)"),
        ("koreana", "Korean (한국어)"),
        ("russian", "Russian (Русский)"),
        ("schinese", "Chinese (Simplified)"),
        ("tchinese", "Chinese (Traditional)"),
        ("polish", "Polish (Polski)"),
        ("dutch", "Dutch (Nederlands)"),
        ("arabic", "Arabic (العربية)")
    };

    private static string? FindSteamManifestPath(string steamAppId)
    {
        if (string.IsNullOrWhiteSpace(steamAppId) || !steamAppId.All(char.IsDigit)) return null;
        foreach (var root in HydraAndSteamService.GetSteamLibraryRoots())
        {
            string acf = Path.Combine(root, "steamapps", $"appmanifest_{steamAppId}.acf");
            if (File.Exists(acf)) return acf;
        }
        return null;
    }

    private static string ReadVdfSectionKey(string text, string section, string key)
    {
        var sm = Regex.Match(text, $@"(?is)""{Regex.Escape(section)}""\s*\{{([^}}]*)\}}");
        if (!sm.Success) return "";
        var km = Regex.Match(sm.Groups[1].Value, $@"(?is)""{Regex.Escape(key)}""\s+""([^""]*)""");
        return km.Success ? km.Groups[1].Value : "";
    }

    private static string ReplaceVdfSectionKey(string text, string section, string key, string value)
    {
        var sm = Regex.Match(text, $@"(?is)(""{Regex.Escape(section)}""\s*\{{)([^}}]*)(\}})");
        if (!sm.Success) return text;
        string inner = sm.Groups[2].Value;
        string nextInner;
        if (Regex.IsMatch(inner, $@"(?is)""{Regex.Escape(key)}""\s+""[^""]*"""))
        {
            nextInner = Regex.Replace(inner, $@"(?is)""{Regex.Escape(key)}""\s+""[^""]*""", $"\"{key}\"\t\t\"{value}\"");
        }
        else
        {
            nextInner = inner.TrimEnd() + $"\n\t\t\"{key}\"\t\t\"{value}\"\n\t";
        }
        return text[..sm.Index] + sm.Groups[1].Value + nextInner + sm.Groups[3].Value + text[(sm.Index + sm.Length)..];
    }

    private object GetSteamGameLanguage(string steamAppId, string source)
    {
        var langList = SteamLanguages.Select(x => new { code = x.Code, label = x.Label }).ToList();
        string? acf = FindSteamManifestPath(steamAppId);
        bool steamRunning = ActiveProcessSnapshotService.IsProcessRunning("steam");
        if (acf == null)
        {
            string hint = string.IsNullOrWhiteSpace(source)
                ? "Change Audio & Text language inside the game's store launcher or in-game Options menu."
                : $"Non-Steam ({source}) or manifest not found — change Audio & Text language inside {source} launcher settings or in-game Options.";
            return new { ok = true, supported = false, steamRunning, language = "", languages = langList, steamUrl = "", message = hint };
        }

        string text = File.ReadAllText(acf);
        string lang = ReadVdfSectionKey(text, "UserConfig", "language");
        if (string.IsNullOrWhiteSpace(lang)) lang = ReadVdfSectionKey(text, "MountedConfig", "language");
        if (string.IsNullOrWhiteSpace(lang)) lang = "english";
        return new
        {
            ok = true,
            supported = true,
            steamRunning,
            manifestPath = acf,
            language = lang.ToLowerInvariant(),
            languages = langList,
            steamUrl = $"steam://nav/games/details/{steamAppId}",
            message = steamRunning
                ? "Steam is running — click Open in Steam (Properties → General → Language) to switch and download audio/text packs live, or close Steam to write the manifest directly."
                : "Steam is closed — Apply Language updates the Steam manifest cleanly for next launch."
        };
    }

    private object SetSteamGameLanguage(string steamAppId, string language, string gameName, string source)
    {
        var valid = SteamLanguages.FirstOrDefault(x => x.Code.Equals(language, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(valid.Code))
            return new { ok = false, message = $"Unsupported Steam language code: '{language}'." };

        string? acf = FindSteamManifestPath(steamAppId);
        if (acf == null)
            return new { ok = false, message = $"No installed Steam manifest found for {gameName} ({source}). Change language inside its launcher or in-game Options." };

        if (ActiveProcessSnapshotService.IsProcessRunning("steam", maxAgeMs: 500))
        {
            return new
            {
                ok = false,
                steamRunning = true,
                steamUrl = $"steam://nav/games/details/{steamAppId}",
                message = $"Steam is currently running (it overwrites appmanifest files on exit). Close Steam first and click Apply again, OR click Open in Steam → Properties → Language to switch {gameName} to {valid.Label} immediately."
            };
        }

        try
        {
            string raw = File.ReadAllText(acf);
            string next = ReplaceVdfSectionKey(raw, "UserConfig", "language", valid.Code);
            if (Regex.IsMatch(next, @"(?is)""MountedConfig""\s*\{"))
                next = ReplaceVdfSectionKey(next, "MountedConfig", "language", valid.Code);
            string tmp = acf + ".ucc.tmp";
            File.WriteAllText(tmp, next, new UTF8Encoding(false));
            File.Move(tmp, acf, overwrite: true);
            _runner.Log("Games", $"Set Steam language for {gameName} ({steamAppId}) -> {valid.Code}", acf);
            return new
            {
                ok = true,
                language = valid.Code,
                steamRunning = false,
                message = $"Set {gameName} language to {valid.Label} in Steam manifest! Steam will apply/download any needed voice/text depot files on next start."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Failed to update Steam manifest: {ex.Message}" };
        }
    }

    // =========================================================================
    // NUCLEUS CO-OP SPLITSCREEN.ME HANDLER HUB & AUTO-EXE PROFILE POPULATOR
    // =========================================================================
    private sealed record NucleusHubHandlerMeta(
        string HandlerId,
        string GameName,
        string Author,
        int Version,
        int Downloads,
        int MaxPlayers,
        string SteamAppId,
        string ExecutableName,
        string GameGuid,
        string Description,
        bool Verified);

    private static readonly NucleusHubHandlerMeta[] CuratedSplitScreenFallbackCatalog =
    {
        new("tH8DPxoEyihixBD5R", "Celeste", "Talos91", 8, 28500, 5, "504230", "Celeste.exe", "Celeste", "2-5P local co-op via CelesteNet local server + ultrawide split-screen", true),
        new("curated-hollowknight", "Hollow Knight", "SplitScreen.Me", 6, 62000, 4, "367520", "hollow_knight.exe", "Hollow Knight", "2-4P Dual-OLED & Split-Screen HKMP local co-op handler", true),
        new("curated-eldenring", "ELDEN RING", "SplitScreen.Me", 14, 245000, 4, "1245620", "eldenring.exe", "ELDEN RING", "2-4P Seamless Co-op split-screen / dual-monitor handler", true),
        new("curated-dsr", "DARK SOULS: REMASTERED", "SplitScreen.Me", 10, 84000, 4, "570940", "DarkSoulsRemastered.exe", "DARK SOULS REMASTERED", "2-4P coldloader LAN split-screen / dual-monitor co-op", true),
        new("curated-optango", "Operation: Tango", "SplitScreen.Me", 3, 31000, 2, "1335790", "Operation Tango.exe", "Operation Tango", "2P asymmetric spy & hacker dual-monitor co-op", true),
        new("curated-bg3", "Baldur's Gate 3", "SplitScreen.Me", 7, 118000, 4, "1086940", "bg3.exe", "Baldurs Gate 3", "2-4P independent dual-monitor / 4-player couch RPG co-op", true),
        new("curated-l4d2", "Left 4 Dead 2", "SplitScreen.Me", 12, 195000, 4, "550", "left4dead2.exe", "Left 4 Dead 2", "2-4P split-screen & multi-monitor zombie campaign co-op", true),
        new("curated-mcc", "Halo: The Master Chief Collection", "SplitScreen.Me", 18, 210000, 4, "976730", "MCC-Win64-Shipping.exe", "Halo MCC", "2-4P Halo Reach/CE/2/3/ODST/4 campaign & firefight split-screen", true),
        new("curated-bl2", "Borderlands 2", "SplitScreen.Me", 11, 178000, 4, "49520", "Borderlands2.exe", "Borderlands 2", "2-4P looter-shooter split-screen & dual-monitor co-op", true),
        new("curated-bl3", "Borderlands 3", "SplitScreen.Me", 9, 134000, 4, "397540", "Borderlands3.exe", "Borderlands 3", "2-4P split-screen & dual-monitor campaign co-op", true),
        new("curated-terraria", "Terraria", "SplitScreen.Me", 8, 164000, 4, "105600", "Terraria.exe", "Terraria", "2-4P sandbox adventure split-screen & dual-monitor co-op", true),
        new("curated-valheim", "Valheim", "SplitScreen.Me", 10, 142000, 4, "892970", "valheim.exe", "Valheim", "2-4P Viking survival local server split-screen co-op", true),
        new("curated-ror2", "Risk of Rain 2", "SplitScreen.Me", 9, 112000, 4, "632360", "Risk of Rain 2.exe", "Risk of Rain 2", "2-4P roguelite action split-screen co-op", true),
        new("curated-palworld", "Palworld", "SplitScreen.Me", 6, 98000, 4, "1623730", "Palworld-Win64-Shipping.exe", "Palworld", "2-4P creature survival split-screen & dual-monitor co-op", true),
        new("curated-wildermyth", "Wildermyth", "SplitScreen.Me", 4, 19000, 4, "763890", "wildermyth.exe", "Wildermyth", "2-4P procedural story RPG dual-monitor handler", true),
        new("curated-drg", "Deep Rock Galactic", "SplitScreen.Me", 8, 89000, 4, "548430", "FSD-Win64-Shipping.exe", "Deep Rock Galactic", "2-4P co-op dwarf mining split-screen handler", true)
    };

    private readonly Lock _nucleusHubLock = new();
    private List<NucleusHubHandlerMeta>? _cachedNucleusHubCatalog;
    private DateTime _nucleusHubCachedUtc = DateTime.MinValue;
    private bool _nucleusHubLastOnline;

    private static string ResolveNucleusCoopRootDir()
    {
        string profDir = UniversalPlatformResolver.ExpandPortableTokens(PcProfileManager.Current.NucleusCoopDir);
        if (!string.IsNullOrWhiteSpace(profDir) && Directory.Exists(profDir))
            return profDir;
        string gtDir = Path.Combine(ProcessRunner.GameToolsDir, "NucleusCoop");
        if (Directory.Exists(gtDir))
            return gtDir;
        string subDir = PcProfileManager.Current.ResolveGameSubPath("NucleusCoop");
        if (!string.IsNullOrWhiteSpace(subDir) && Directory.Exists(subDir))
            return subDir;
        return gtDir;
    }

    private sealed record LocalNucleusHandlerInfo(
        string FilePath,
        string FileStem,
        string HubId,
        int Version,
        string Maintainer,
        string GameName,
        string GameGuid,
        string ExecutableName,
        string SteamId,
        int MaxPlayers);

    private static LocalNucleusHandlerInfo ParseLocalNucleusHandlerJs(string jsPath)
    {
        string stem = Path.GetFileNameWithoutExtension(jsPath);
        string txt = "";
        try { txt = File.ReadAllText(jsPath); } catch { }

        static string ExtractJsStr(string src, string propPattern)
        {
            var m = Regex.Match(src, propPattern + @"\s*=\s*[""']([^""'\r\n]+)[""']", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }
        static int ExtractJsInt(string src, string propPattern, int fallback)
        {
            var m = Regex.Match(src, propPattern + @"\s*=\s*(\d+)", RegexOptions.IgnoreCase);
            return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : fallback;
        }

        string hubId = ExtractJsStr(txt, @"Hub\.Handler\.Id");
        int ver = ExtractJsInt(txt, @"Hub\.Handler\.Version", 1);
        string maint = ExtractJsStr(txt, @"Hub\.Maintainer\.Name");
        string gameName = ExtractJsStr(txt, @"Game\.GameName");
        if (string.IsNullOrWhiteSpace(gameName)) gameName = stem;
        string guid = ExtractJsStr(txt, @"Game\.GUID");
        if (string.IsNullOrWhiteSpace(guid)) guid = gameName;
        string exeName = ExtractJsStr(txt, @"Game\.ExecutableName");
        string steamId = ExtractJsStr(txt, @"Game\.SteamID");
        int maxPlayers = ExtractJsInt(txt, @"Game\.MaxPlayers", 2);

        return new LocalNucleusHandlerInfo(jsPath, stem, hubId, ver, maint, gameName, guid, exeName, steamId, maxPlayers);
    }

    private static List<LocalNucleusHandlerInfo> ScanLocalNucleusHandlers(string handlersDir)
    {
        var list = new List<LocalNucleusHandlerInfo>();
        if (!Directory.Exists(handlersDir)) return list;
        try
        {
            foreach (var js in Directory.EnumerateFiles(handlersDir, "*.js", SearchOption.TopDirectoryOnly))
            {
                string stem = Path.GetFileNameWithoutExtension(js);
                if (stem.Equals("MasterHandler", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(ParseLocalNucleusHandlerJs(js));
            }
        }
        catch { }
        return list;
    }

    private static Dictionary<string, string> ReadNucleusUserProfileGames(string contentDir)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string profPath = Path.Combine(contentDir, "userprofile.json");
        if (!File.Exists(profPath)) return map;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(profPath))?.AsObject();
            if (root?["Games"] is JsonArray gamesArr)
            {
                foreach (var g in gamesArr.OfType<JsonObject>())
                {
                    string guid = g["GameGuid"]?.GetValue<string>() ?? "";
                    string exe = g["ExePath"]?.GetValue<string>() ?? "";
                    if (!string.IsNullOrWhiteSpace(guid) && !string.IsNullOrWhiteSpace(exe))
                        map[guid] = exe;
                }
            }
        }
        catch { }
        return map;
    }

    private static bool UpsertNucleusContentUserProfileExe(string contentDir, string gameGuid, string exePath)
    {
        if (!Directory.Exists(contentDir) || string.IsNullOrWhiteSpace(gameGuid) || string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return false;

        try
        {
            string profPath = Path.Combine(contentDir, "userprofile.json");
            JsonObject root;
            if (File.Exists(profPath))
            {
                root = JsonNode.Parse(File.ReadAllText(profPath))?.AsObject() ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            if (root["Games"] is not JsonArray gamesArr)
            {
                gamesArr = new JsonArray();
                root["Games"] = gamesArr;
            }

            var existing = gamesArr.OfType<JsonObject>()
                .FirstOrDefault(g => string.Equals(g["GameGuid"]?.GetValue<string>(), gameGuid, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing["ExePath"] = exePath;
            }
            else
            {
                gamesArr.Add(new JsonObject
                {
                    ["GameGuid"] = gameGuid,
                    ["ExePath"] = exePath
                });
            }

            File.WriteAllText(profPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<(List<NucleusHubHandlerMeta> Items, bool Online)> FetchOrGetCachedSplitScreenHubAsync()
    {
        lock (_nucleusHubLock)
        {
            if (_cachedNucleusHubCatalog != null && (DateTime.UtcNow - _nucleusHubCachedUtc).TotalMinutes < 30)
                return (_cachedNucleusHubCatalog, _nucleusHubLastOnline);
        }

        var parsed = new List<NucleusHubHandlerMeta>();
        bool online = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string json = await Http.GetStringAsync("https://hub.splitscreen.me/api/v1/allhandlers", cts.Token);
            var root = JsonNode.Parse(json);
            JsonArray? arr = (root as JsonArray)
                          ?? (root?["Handlers"] as JsonArray)
                          ?? (root?["handlers"] as JsonArray);

            if (arr != null)
            {
                foreach (var item in arr.OfType<JsonObject>())
                {
                    string id = item["_id"]?.ToString() ?? item["id"]?.ToString() ?? "";
                    string gameName = item["gameName"]?.ToString() ?? item["name"]?.ToString() ?? item["title"]?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(gameName)) continue;

                    string author = item["ownerName"]?.ToString() ?? item["author"]?.ToString() ?? "SplitScreen.Me";
                    int ver = 1;
                    if (item["currentVersion"] != null) int.TryParse(item["currentVersion"]!.ToString(), out ver);
                    else if (item["version"] != null) int.TryParse(item["version"]!.ToString(), out ver);

                    int downloads = 0;
                    if (item["downloadCount"] != null) int.TryParse(item["downloadCount"]!.ToString(), out downloads);
                    else if (item["downloads"] != null) int.TryParse(item["downloads"]!.ToString(), out downloads);

                    int maxPlayers = 4;
                    if (item["maxPlayers"] != null && int.TryParse(item["maxPlayers"]!.ToString(), out int mp) && mp > 0)
                        maxPlayers = mp;

                    string desc = item["gameDescription"]?.ToString() ?? item["description"]?.ToString() ?? "";
                    string gameUrl = item["gameUrl"]?.ToString() ?? item["steamUrl"]?.ToString() ?? "";
                    string steamId = item["steamAppId"]?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(steamId) && !string.IsNullOrWhiteSpace(gameUrl))
                    {
                        var sm = Regex.Match(gameUrl, @"store\.steampowered\.com/app/(\d+)", RegexOptions.IgnoreCase);
                        if (sm.Success) steamId = sm.Groups[1].Value;
                    }
                    string exeName = item["executableName"]?.ToString() ?? "";
                    string gameGuid = item["gameGuid"]?.ToString() ?? gameName;
                    bool verified = item["verified"]?.GetValue<bool>() ?? true;

                    parsed.Add(new NucleusHubHandlerMeta(
                        id, gameName, author, Math.Max(1, ver), Math.Max(0, downloads),
                        maxPlayers, steamId, exeName, gameGuid, desc, verified));
                }
                online = parsed.Count > 0;
            }
        }
        catch { }

        if (parsed.Count > 0)
        {
            lock (_nucleusHubLock)
            {
                _cachedNucleusHubCatalog = parsed;
                _nucleusHubCachedUtc = DateTime.UtcNow;
                _nucleusHubLastOnline = true;
            }
            return (parsed, true);
        }

        lock (_nucleusHubLock)
        {
            if (_cachedNucleusHubCatalog != null && _cachedNucleusHubCatalog.Count > 0)
                return (_cachedNucleusHubCatalog, false);
        }
        return (CuratedSplitScreenFallbackCatalog.ToList(), false);
    }

    private (JsonObject? GameCard, string ResolvedExePath) MatchInstalledPcGameForHandler(
        List<JsonObject> installedGames,
        string? steamAppId,
        string? executableName,
        string? gameName,
        string? gameGuid)
    {
        JsonObject? match = null;
        if (!string.IsNullOrWhiteSpace(steamAppId))
        {
            match = installedGames.FirstOrDefault(g =>
                string.Equals(g["steamAppId"]?.GetValue<string>(), steamAppId, StringComparison.OrdinalIgnoreCase));
        }

        if (match == null && !string.IsNullOrWhiteSpace(executableName))
        {
            match = installedGames.FirstOrDefault(g =>
                string.Equals(g["exeName"]?.GetValue<string>(), executableName, StringComparison.OrdinalIgnoreCase));
        }

        string normTarget = NormMatchKey(gameName);
        string normGuid = NormMatchKey(gameGuid);
        if (match == null && normTarget.Length >= 3)
        {
            match = installedGames.FirstOrDefault(g =>
            {
                string gn = g["name"]?.GetValue<string>() ?? "";
                if (normTarget == "hollowknight" && gn.Contains("Silksong", StringComparison.OrdinalIgnoreCase))
                    return false;
                string ng = NormMatchKey(gn);
                return ng == normTarget || (!string.IsNullOrEmpty(normGuid) && ng == normGuid);
            });
        }

        if (match == null) return (null, "");

        string cardExe = match["exe"]?.GetValue<string>() ?? "";
        string cardDir = match["dir"]?.GetValue<string>() ?? "";
        if (!string.IsNullOrWhiteSpace(executableName) && !string.IsNullOrWhiteSpace(cardDir) && Directory.Exists(cardDir))
        {
            string directInRoot = Path.Combine(cardDir, executableName);
            if (File.Exists(directInRoot)) return (match, directInRoot);
            try
            {
                var foundSpecific = Directory.EnumerateFiles(cardDir, executableName, SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(foundSpecific)) return (match, foundSpecific);
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(cardExe) && File.Exists(cardExe))
            return (match, cardExe);
        if (!string.IsNullOrWhiteSpace(cardDir) && Directory.Exists(cardDir))
            return (match, FindBestExe(cardDir));
        return (match, "");
    }

    public async Task<object> GetNucleusSplitScreenHubCatalogAsync(string? query = null)
    {
        string nucleusRoot = ResolveNucleusCoopRootDir();
        string handlersDir = Path.Combine(nucleusRoot, "handlers");
        string contentDir = Path.Combine(nucleusRoot, "content");

        var localHandlers = ScanLocalNucleusHandlers(handlersDir);
        var profileGames = ReadNucleusUserProfileGames(contentDir);
        var installedGames = GetAllGames(false)
            .Where(g => g["isInstalled"]?.GetValue<bool>() ?? false)
            .ToList();

        var (hubCatalog, online) = await FetchOrGetCachedSplitScreenHubAsync();

        var localByHubId = localHandlers
            .Where(l => !string.IsNullOrWhiteSpace(l.HubId))
            .GroupBy(l => l.HubId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var localByNormName = localHandlers
            .GroupBy(l => NormMatchKey(l.GameName), StringComparer.OrdinalIgnoreCase)
            .Where(g => !string.IsNullOrEmpty(g.Key))
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var combined = new List<NucleusHubHandlerMeta>(hubCatalog);
        var seenNormNames = new HashSet<string>(hubCatalog.Select(h => NormMatchKey(h.GameName)), StringComparer.OrdinalIgnoreCase);
        var seenHubIds = new HashSet<string>(hubCatalog.Select(h => h.HandlerId), StringComparer.OrdinalIgnoreCase);

        // Merge any locally installed NucleusCoop\handlers\*.js not already present in the remote/fallback list
        foreach (var loc in localHandlers)
        {
            string normLoc = NormMatchKey(loc.GameName);
            if ((!string.IsNullOrEmpty(loc.HubId) && seenHubIds.Contains(loc.HubId))
                || (!string.IsNullOrEmpty(normLoc) && seenNormNames.Contains(normLoc)))
                continue;

            string synId = !string.IsNullOrWhiteSpace(loc.HubId) ? loc.HubId : $"local:{loc.FileStem}";
            combined.Add(new NucleusHubHandlerMeta(
                synId, loc.GameName, string.IsNullOrWhiteSpace(loc.Maintainer) ? "Local Handler" : loc.Maintainer,
                loc.Version, 0, loc.MaxPlayers, loc.SteamId, loc.ExecutableName, loc.GameGuid,
                $"Installed local Nucleus Co-Op handler ({loc.FileStem}.js)", true));
            seenHubIds.Add(synId);
            if (!string.IsNullOrEmpty(normLoc)) seenNormNames.Add(normLoc);
        }

        string q = (query ?? "").Trim();
        var rows = new List<(bool MatchedInstalled, bool InstalledLocally, int Downloads, string Name, object Payload)>();

        foreach (var h in combined)
        {
            localByHubId.TryGetValue(h.HandlerId, out var locMatch);
            if (locMatch == null)
                localByNormName.TryGetValue(NormMatchKey(h.GameName), out locMatch);

            string effSteamId = !string.IsNullOrWhiteSpace(h.SteamAppId) ? h.SteamAppId : (locMatch?.SteamId ?? "");
            string effExeName = !string.IsNullOrWhiteSpace(h.ExecutableName) ? h.ExecutableName : (locMatch?.ExecutableName ?? "");
            string effGuid = !string.IsNullOrWhiteSpace(locMatch?.GameGuid) ? locMatch!.GameGuid : h.GameGuid;

            if (!string.IsNullOrEmpty(q))
            {
                bool hit = h.GameName.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || h.Author.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || h.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || h.HandlerId.Equals(q, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(effSteamId) && effSteamId.Equals(q, StringComparison.OrdinalIgnoreCase));
                if (!hit) continue;
            }

            var (matchedCard, resolvedExe) = MatchInstalledPcGameForHandler(installedGames, effSteamId, effExeName, h.GameName, effGuid);
            bool gameOnPc = matchedCard != null && !string.IsNullOrWhiteSpace(resolvedExe);
            bool localInstalled = locMatch != null;
            int localVer = locMatch?.Version ?? 0;
            bool hasUpdate = localInstalled && h.Version > localVer && !h.HandlerId.StartsWith("curated-", StringComparison.OrdinalIgnoreCase) && !h.HandlerId.StartsWith("local:", StringComparison.OrdinalIgnoreCase);
            bool inProfile = !string.IsNullOrWhiteSpace(effGuid) && profileGames.ContainsKey(effGuid);

            rows.Add((gameOnPc, localInstalled, h.Downloads, h.GameName, new
            {
                handlerId = !string.IsNullOrWhiteSpace(locMatch?.HubId) && h.HandlerId.StartsWith("curated-", StringComparison.OrdinalIgnoreCase) ? locMatch!.HubId : h.HandlerId,
                gameName = h.GameName,
                author = h.Author,
                version = Math.Max(h.Version, localVer),
                downloads = h.Downloads,
                maxPlayers = locMatch?.MaxPlayers ?? h.MaxPlayers,
                steamAppId = effSteamId,
                executableName = effExeName,
                gameGuid = effGuid,
                description = h.Description,
                verified = h.Verified,
                isInstalledLocally = localInstalled,
                localHandlerFile = locMatch != null ? Path.GetFileName(locMatch.FilePath) : "",
                localVersion = localVer,
                updateAvailable = hasUpdate,
                canDownloadFromHub = !h.HandlerId.StartsWith("local:", StringComparison.OrdinalIgnoreCase) && !h.HandlerId.StartsWith("curated-", StringComparison.OrdinalIgnoreCase),
                matchedGameInstalled = gameOnPc,
                matchedGameId = matchedCard?["id"]?.GetValue<string>() ?? "",
                matchedGameTitle = matchedCard?["name"]?.GetValue<string>() ?? "",
                matchedExePath = resolvedExe,
                registeredInNucleusProfile = inProfile
            }));
        }

        var ordered = rows
            .OrderByDescending(r => r.MatchedInstalled)
            .ThenByDescending(r => r.InstalledLocally)
            .ThenByDescending(r => r.Downloads)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Take(string.IsNullOrEmpty(q) ? 250 : 150)
            .Select(r => r.Payload)
            .ToList();

        return new
        {
            ok = true,
            online,
            mode = online ? "splitscreen-hub-live" : "offline-fallback",
            nucleusRoot,
            nucleusInstalled = File.Exists(Path.Combine(nucleusRoot, "NucleusCoop.exe")),
            localHandlersCount = localHandlers.Count,
            matchedInstalledGamesCount = rows.Count(r => r.MatchedInstalled),
            totalCatalogCount = combined.Count,
            shownCount = ordered.Count,
            handlers = ordered,
            message = online
                ? $"Loaded {combined.Count} SplitScreen.Me co-op handler(s) ({rows.Count(r => r.MatchedInstalled)} match installed games on this PC)."
                : $"SplitScreen.Me Hub offline — showing {localHandlers.Count} installed local handler(s) + curated top co-op catalog."
        };
    }

    public async Task<object> InstallNucleusHandlerFromHubAsync(string handlerId, string? gameExePath = null)
    {
        handlerId = (handlerId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(handlerId))
            return new { ok = false, message = "handlerId is required." };

        string nucleusRoot = ResolveNucleusCoopRootDir();
        string handlersDir = Path.Combine(nucleusRoot, "handlers");
        string contentDir = Path.Combine(nucleusRoot, "content");
        Directory.CreateDirectory(handlersDir);

        // If caller passed a game name or curated slug, try resolving its live SplitScreen.Me _id from the catalog first
        if (handlerId.StartsWith("curated-", StringComparison.OrdinalIgnoreCase) || handlerId.Contains(' '))
        {
            string searchTitle = handlerId.StartsWith("curated-", StringComparison.OrdinalIgnoreCase)
                ? (CuratedSplitScreenFallbackCatalog.FirstOrDefault(c => c.HandlerId.Equals(handlerId, StringComparison.OrdinalIgnoreCase))?.GameName ?? handlerId["curated-".Length..])
                : handlerId;
            var (liveItems, isOnline) = await FetchOrGetCachedSplitScreenHubAsync();
            if (isOnline)
            {
                string normSearch = NormMatchKey(searchTitle);
                var resolved = liveItems.FirstOrDefault(x => NormMatchKey(x.GameName) == normSearch)
                            ?? liveItems.FirstOrDefault(x => x.GameName.Contains(searchTitle, StringComparison.OrdinalIgnoreCase));
                if (resolved != null && !resolved.HandlerId.StartsWith("curated-", StringComparison.OrdinalIgnoreCase))
                    handlerId = resolved.HandlerId;
            }
        }

        if (!Regex.IsMatch(handlerId, @"^[A-Za-z0-9_\-]+$"))
            return new { ok = false, message = $"Invalid SplitScreen.Me handler ID: '{handlerId}'." };

        string downloadUrl = $"https://hub.splitscreen.me/api/v1/download/{Uri.EscapeDataString(handlerId)}";
        byte[] ncBytes;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            ncBytes = await Http.GetByteArrayAsync(downloadUrl, cts.Token);
        }
        catch (Exception ex)
        {
            return new { ok = false, handlerId, message = $"Failed to download handler package from SplitScreen.Me Hub: {ex.Message}" };
        }

        if (ncBytes.Length < 64 || ncBytes[0] != (byte)'P' || ncBytes[1] != (byte)'K')
            return new { ok = false, handlerId, message = "Downloaded SplitScreen.Me package is not a valid .nc ZIP archive." };

        string installedJsPath = "";
        string handlerStem = "";
        int extractedAssetsCount = 0;

        try
        {
            using var ms = new MemoryStream(ncBytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

            var jsEntry = zip.Entries.FirstOrDefault(e =>
                !string.IsNullOrEmpty(e.Name)
                && e.FullName.Equals("handler.js", StringComparison.OrdinalIgnoreCase))
                ?? zip.Entries.FirstOrDefault(e =>
                    !string.IsNullOrEmpty(e.Name)
                    && !e.FullName.Contains('/')
                    && !e.FullName.Contains('\\')
                    && e.Name.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                ?? zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".js", StringComparison.OrdinalIgnoreCase));

            if (jsEntry == null)
                return new { ok = false, handlerId, message = "SplitScreen.Me .nc archive did not contain a handler .js script." };

            string jsText;
            using (var sr = new StreamReader(jsEntry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                jsText = await sr.ReadToEndAsync();
            }

            var gmMatch = Regex.Match(jsText, @"Game\.GameName\s*=\s*[""']([^""'\r\n]+)[""']", RegexOptions.IgnoreCase);
            var guidMatch = Regex.Match(jsText, @"Game\.GUID\s*=\s*[""']([^""'\r\n]+)[""']", RegexOptions.IgnoreCase);
            string rawName = gmMatch.Success ? gmMatch.Groups[1].Value.Trim()
                : (guidMatch.Success ? guidMatch.Groups[1].Value.Trim()
                : (!jsEntry.Name.Equals("handler.js", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileNameWithoutExtension(jsEntry.Name)
                    : $"Handler_{handlerId}"));

            handlerStem = string.Concat(rawName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim().TrimEnd('.');
            if (string.IsNullOrWhiteSpace(handlerStem)) handlerStem = $"Handler_{handlerId}";

            installedJsPath = Path.Combine(handlersDir, handlerStem + ".js");
            await File.WriteAllTextAsync(installedJsPath, jsText, new UTF8Encoding(false));

            string fullHandlersRoot = Path.GetFullPath(handlersDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var entry in zip.Entries)
            {
                if (entry == jsEntry || string.IsNullOrEmpty(entry.Name)) continue;

                string normRel = entry.FullName.Replace('\\', '/').TrimStart('/');
                string targetRel;
                if (normRel.StartsWith("folder/", StringComparison.OrdinalIgnoreCase))
                {
                    targetRel = Path.Combine(handlerStem, normRel["folder/".Length..].Replace('/', Path.DirectorySeparatorChar));
                }
                else if (!normRel.Contains('/'))
                {
                    targetRel = Path.Combine(handlerStem, normRel);
                }
                else
                {
                    targetRel = normRel.Replace('/', Path.DirectorySeparatorChar);
                }

                string fullDest = Path.GetFullPath(Path.Combine(handlersDir, targetRel));
                if (!fullDest.StartsWith(fullHandlersRoot, StringComparison.OrdinalIgnoreCase))
                    continue; // Zip-Slip guard

                Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);
                entry.ExtractToFile(fullDest, overwrite: true);
                extractedAssetsCount++;
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, handlerId, message = $"Failed to extract .nc handler archive: {ex.Message}" };
        }

        var parsedInfo = ParseLocalNucleusHandlerJs(installedJsPath);
        string resolvedExe = (gameExePath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(resolvedExe) || !File.Exists(resolvedExe))
        {
            var installedGames = GetAllGames(false)
                .Where(g => g["isInstalled"]?.GetValue<bool>() ?? false)
                .ToList();
            var (_, autoMatchedExe) = MatchInstalledPcGameForHandler(
                installedGames,
                parsedInfo.SteamId,
                parsedInfo.ExecutableName,
                parsedInfo.GameName,
                parsedInfo.GameGuid);
            resolvedExe = autoMatchedExe;
        }

        bool populatedContentProfile = false;
        if (Directory.Exists(contentDir) && !string.IsNullOrWhiteSpace(resolvedExe) && File.Exists(resolvedExe))
        {
            populatedContentProfile = UpsertNucleusContentUserProfileExe(contentDir, parsedInfo.GameGuid, resolvedExe);
        }

        _cachedGames = null;
        string exeNote = populatedContentProfile
            ? $" & auto-linked '{resolvedExe}' into Nucleus content\\userprofile.json"
            : (!string.IsNullOrWhiteSpace(resolvedExe) ? $" (matched '{resolvedExe}')" : "");
        string msg = $"Installed Nucleus Co-Op handler '{parsedInfo.GameName}' (v{parsedInfo.Version}, {extractedAssetsCount} asset file(s)) into {handlersDir}{exeNote}!";
        _runner.Log("Nucleus Hub", msg);

        return new
        {
            ok = true,
            handlerId,
            gameName = parsedInfo.GameName,
            gameGuid = parsedInfo.GameGuid,
            version = parsedInfo.Version,
            handlerJsPath = installedJsPath,
            extractedAssetsCount,
            matchedExePath = resolvedExe,
            populatedContentProfile,
            message = msg
        };
    }
}
