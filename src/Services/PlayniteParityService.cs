using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class CustomGameAction
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "exe"; // exe | url | folder | script
    public string Path { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string WorkingDir { get; set; } = "";
}

public sealed class GameOverrideRecord
{
    public string GameId { get; set; } = "";
    public string? CustomTitle { get; set; }
    public string? SortTitle { get; set; }
    public string? CustomSource { get; set; }
    public string? CustomDir { get; set; }
    public string? CustomExe { get; set; }
    public string? LaunchArgs { get; set; }
    public string? WorkingDir { get; set; }
    public bool? Hidden { get; set; }
    public double? ManualPlaytimeHours { get; set; }
    public int? ReleaseYear { get; set; }
    public string? Developer { get; set; }
    public string? Publisher { get; set; }
    public string? Series { get; set; }
    public string? Esrb { get; set; }
    public string? Pegi { get; set; }
    public string? Usk { get; set; }
    public int? MetacriticScore { get; set; }
    public double? EstHours { get; set; }
    public string? Summary { get; set; }
    public List<string>? Genres { get; set; }
    public List<string>? Tags { get; set; }
    public string? CoverArt { get; set; }
    public string? HeroArt { get; set; }
    public string? IconArt { get; set; }
    public string? LogoArt { get; set; }
    public string? TrailerUrl { get; set; }
    public string? PreLaunchScript { get; set; }
    public string? PostLaunchScript { get; set; }
    public string? PostExitScript { get; set; }
    public string AutoCloseLauncher { get; set; } = "default"; // default | always | never
    public List<CustomGameAction> AdditionalActions { get; set; } = new();
    public string UpdatedAt { get; set; } = "";
}

public sealed class ManualCustomGame
{
    public string Id { get; set; } = "custom_" + Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    public string LaunchKind { get; set; } = "exe"; // exe | url | uwp | script
    public string TargetPath { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string WorkingDir { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string Source { get; set; } = "PC";
    public string Platform { get; set; } = "PC (Windows)";
    public bool IsInstalled { get; set; } = true;
    public string Developer { get; set; } = "";
    public int ReleaseYear { get; set; }
    public List<string> Genres { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public string CoverArt { get; set; } = "";
    public string HeroArt { get; set; } = "";
    public string Summary { get; set; } = "";
    public string AddedAt { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
}

public sealed class EmulatorProfileDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string PlatformsLabel { get; set; } = "";
    public string[] SupportedPlatforms { get; set; } = Array.Empty<string>();
    public string ExePath { get; set; } = "";
    public bool Installed { get; set; }
    public string DefaultArgs { get; set; } = "\"{ImagePath}\"";
    public string[] DefaultExtensions { get; set; } = Array.Empty<string>();
    public string OfficialUrl { get; set; } = "";
    public bool IsCustom { get; set; }
}

public sealed class RomScanFolderConfig
{
    public string Id { get; set; } = "romdir_" + Guid.NewGuid().ToString("N")[..8];
    public string FolderPath { get; set; } = "";
    public string Platform { get; set; } = "PlayStation 2";
    public string EmulatorId { get; set; } = "pcsx2";
    public string RetroArchCore { get; set; } = "";
    public string ExtensionsCsv { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int LastCount { get; set; }
    public string LastScannedAt { get; set; } = "";
}

public sealed class ScannedRomEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string CleanTitle { get; set; } = "";
    public string RomPath { get; set; } = "";
    public string RomDir { get; set; } = "";
    public string Platform { get; set; } = "";
    public string EmulatorId { get; set; } = "";
    public string EmulatorName { get; set; } = "";
    public string RetroArchCore { get; set; } = "";
    public double SizeGb { get; set; }
    public long AddedTs { get; set; }
}

public sealed class EmulatorsPersistenceState
{
    public Dictionary<string, string> CustomExePaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> CustomArgs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<EmulatorProfileDef> CustomEmulators { get; set; } = new();
    public List<RomScanFolderConfig> RomFolders { get; set; } = new();
}

public sealed class GamePlaySession
{
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string Source { get; set; } = "PC";
    public long StartTs { get; set; }
    public long EndTs { get; set; }
    public string StartIso { get; set; } = "";
    public string EndIso { get; set; } = "";
    public int DurationSec { get; set; }
    public double AvgFps { get; set; }
    public double OnePctLow { get; set; }
    public double MaxGpuTempC { get; set; }
}

public sealed class LocalPlaytimeAggregate
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public long TrackedSeconds { get; set; }
    public int PlayCount { get; set; }
    public long LastPlayedTs { get; set; }
}

public sealed class PlaytimeDatabase
{
    public Dictionary<string, LocalPlaytimeAggregate> Totals { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<GamePlaySession> Sessions { get; set; } = new();
}

public sealed class PlayniteGlobalSettings
{
    public string GlobalPreLaunchScript { get; set; } = "";
    public string GlobalPostLaunchScript { get; set; } = "";
    public string GlobalPostExitScript { get; set; } = "";
    public bool AutoCloseStoreClients { get; set; } = false;
    public bool CloseEpic { get; set; } = true;
    public bool CloseEa { get; set; } = true;
    public bool CloseUbisoft { get; set; } = true;
    public bool CloseGog { get; set; } = true;
    public bool CloseBattleNet { get; set; } = false;
    public bool CloseAmazon { get; set; } = true;
    public int AutoCloseGraceSec { get; set; } = 12;
    public bool MergeDuplicatesByDefault { get; set; } = true;
    public bool PassiveSessionTrackingEnabled { get; set; } = true;
    public bool PlayniteRetired { get; set; }
    public string PlayniteMigratedAt { get; set; } = "";
    public string SteamId64 { get; set; } = "";
    public string SteamWebApiKey { get; set; } = "";
    public string LastSteamCloudSyncAt { get; set; } = "";
    public int LastSteamCloudCount { get; set; }
}

public sealed class StandaloneCloudGameEntry
{
    public string Id { get; set; } = "";
    public string StoreGameId { get; set; } = "";
    public string SteamAppId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "Steam";
    public double PlaytimeHours { get; set; }
    public long LastPlayedTs { get; set; }
    public string CoverUrl { get; set; } = "";
}

public sealed class PlayniteParityService : IDisposable
{
    private readonly ProcessRunner _runner;
    private readonly AchievementsAndJournalService _achJournal;
    private GamesCoopAndOverlaysService? _gamesSvc;
    private TasteDiscoveryAndSpaceService? _tasteSvc;
    private CollectionsAndMusicDlService? _collectionsSvc;
    private GameMetricsOverlayService? _metricsOverlay;
    private HydraParityService? _hydraParity;

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly string _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
    private readonly string _overridesPath;
    private readonly string _customGamesPath;
    private readonly string _emulatorsConfigPath;
    private readonly string _romLibraryPath;
    private readonly string _playtimePath;
    private readonly string _settingsPath;
    private readonly string _cloudGamesPath;
    private readonly string _trailersCachePath;
    private readonly string _customArtDir;

    [DllImport("kernel32.dll", EntryPoint = "OpenProcess", SetLastError = true)]
    private static extern IntPtr OpenProcessLimited(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    internal static string TryQueryProcessImagePathFast(int pid)
    {
        if (pid <= 4) return "";
        IntPtr h = OpenProcessLimited(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(520);
            int sz = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref sz) ? sb.ToString() : "";
        }
        catch { return ""; }
        finally { CloseHandle(h); }
    }
    private readonly Lock _lock = new();
    private Dictionary<string, GameOverrideRecord>? _overrides;
    private List<ManualCustomGame>? _customGames;
    private EmulatorsPersistenceState? _emuState;
    private List<ScannedRomEntry>? _scannedRoms;
    private PlaytimeDatabase? _playtimeDb;
    private PlayniteGlobalSettings? _settings;
    private List<StandaloneCloudGameEntry>? _cloudGames;
    private Dictionary<string, JsonObject>? _trailersCache;

    private List<JsonObject>? _cachedNativeStoreGames;
    private DateTime _lastNativeStoreScanUtc = DateTime.MinValue;
    private List<EmulatorProfileDef>? _cachedEmulatorDefs;
    private DateTime _lastEmuScanUtc = DateTime.MinValue;
    private readonly ConcurrentDictionary<string, (string CoverUrl, string HeroUrl)> _discoveredCloudArt = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<uint, OfflineSteamAppInfo>? _cachedOfflineSteamApps;
    private string _cachedOfflineSteamSig = "";

    // Live Process-Tree Playtime & Session Monitor
    private sealed class ActiveTrackedSession
    {
        public string GameId { get; init; } = "";
        public string GameName { get; init; } = "";
        public string Source { get; init; } = "PC";
        public string ExePath { get; set; } = "";
        public string ProcName { get; set; } = "";
        public string GameDir { get; init; } = "";
        public string PostLaunchScript { get; init; } = "";
        public string PostExitScript { get; init; } = "";
        public string AutoCloseMode { get; init; } = "default";
        public bool LauncherWasRunningBefore { get; init; }
        public string? SteamAppId { get; init; }
        public int RequestedLimit { get; init; }
        public Func<GameImage,Task>? OnConfirmed {get;init;}
        public DateTime RequestedUtc { get; init; }
        public int Pid { get; set; }
        public DateTime ImageStartedUtc { get; set; }
        public long LastFrameAt { get; set; }
        public DateTime StartUtc { get; set; }
        public DateTime LastSeenAliveUtc { get; set; } = DateTime.UtcNow;
        public bool SawProcessAlive { get; set; }
        public bool PostLaunchRan { get; set; }
        public List<double> FpsSamples { get; } = new();
        public List<double> OnePctSamples { get; } = new();
        public double MaxGpuTempC { get; set; }
    }

    private readonly ConcurrentDictionary<string, ActiveTrackedSession> _activeSessions = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _monitorCts;
    private DateTime _lastPassiveExeScanUtc = DateTime.MinValue;

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(14) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.BrowserUserAgent);
        return c;
    }

    public PlayniteParityService(ProcessRunner runner, AchievementsAndJournalService achJournal)
    {
        _runner = runner;
        _achJournal = achJournal;
        Directory.CreateDirectory(_ccDir);
        _overridesPath = Path.Combine(_ccDir, "game-overrides.json");
        _customGamesPath = Path.Combine(_ccDir, "custom-games.json");
        _emulatorsConfigPath = Path.Combine(_ccDir, "emulators-config.json");
        _romLibraryPath = Path.Combine(_ccDir, "rom-library.json");
        _playtimePath = Path.Combine(_ccDir, "playtime-sessions.json");
        _settingsPath = Path.Combine(_ccDir, "playnite-settings.json");
        _cloudGamesPath = Path.Combine(_ccDir, "standalone-cloud-games.json");
        _trailersCachePath = Path.Combine(_ccDir, "game-trailers-cache.json");
        _customArtDir = Path.Combine(_ccDir, "custom-game-art");
        Directory.CreateDirectory(_customArtDir);
        try { _passiveSessionTrackingEnabled = GetSettings().PassiveSessionTrackingEnabled; } catch { }
    }

    public void AttachServices(
        GamesCoopAndOverlaysService gamesSvc,
        TasteDiscoveryAndSpaceService tasteSvc,
        CollectionsAndMusicDlService collectionsSvc,
        GameMetricsOverlayService metricsOverlay)
    {
        _gamesSvc = gamesSvc;
        _tasteSvc = tasteSvc;
        _collectionsSvc = collectionsSvc;
        _metricsOverlay = metricsOverlay;
        if (_hydraParity != null)
            gamesSvc.AttachHydraParity(_hydraParity);
    }

    internal HydraParityService? HydraParity => _hydraParity;

    public void StartSessionMonitor(bool isolatedTest = false)
    {
        if (isolatedTest || _monitorCts != null) return;
        _monitorCts = new CancellationTokenSource();
        var ct = _monitorCts.Token;
        _ = Task.Run(() => SessionMonitorLoopAsync(ct), ct);
    }

    public void Dispose()
    {
        try
        {
            _monitorCts?.Cancel();
            _monitorCts?.Dispose();
        }
        catch { }
    }

    public void InvalidateAllGameCaches()
    {
        _gamesSvc?.InvalidateGamesCache();
        _tasteSvc?.InvalidateEnrichedCaches();
    }

    // =========================================================================
    // 1. PERSISTENT JSON STATE LOADERS & SAVERS
    // =========================================================================
    public Dictionary<string, GameOverrideRecord> GetOverrides()
    {
        lock (_lock)
        {
            if (_overrides != null) return _overrides;
            _overrides = new Dictionary<string, GameOverrideRecord>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(_overridesPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, GameOverrideRecord>>(File.ReadAllText(_overridesPath));
                    if (loaded != null)
                        _overrides = new Dictionary<string, GameOverrideRecord>(loaded, StringComparer.OrdinalIgnoreCase);
                }
                catch { }
            }
            return _overrides;
        }
    }

    private void SaveOverridesLocked()
    {
        if (_overrides == null) return;
        File.WriteAllText(_overridesPath, JsonSerializer.Serialize(_overrides, UccJson.Indented), new UTF8Encoding(false));
    }

    public GameOverrideRecord? FindOverride(string? gameId, string? playniteId = null, string? steamAppId = null)
    {
        var map = GetOverrides();
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(gameId) && map.TryGetValue(gameId, out var r1)) return r1;
            if (!string.IsNullOrWhiteSpace(playniteId) && map.TryGetValue(playniteId, out var r2)) return r2;
            if (!string.IsNullOrWhiteSpace(steamAppId) && map.TryGetValue("steam_" + steamAppId, out var r3)) return r3;
            return null;
        }
    }

    public List<ManualCustomGame> GetCustomGames()
    {
        lock (_lock)
        {
            if (_customGames != null) return _customGames;
            _customGames = new List<ManualCustomGame>();
            if (File.Exists(_customGamesPath))
            {
                try
                {
                    var list = JsonSerializer.Deserialize<List<ManualCustomGame>>(File.ReadAllText(_customGamesPath));
                    if (list != null) _customGames = list;
                }
                catch { }
            }
            return _customGames;
        }
    }

    private void SaveCustomGamesLocked()
    {
        if (_customGames == null) return;
        File.WriteAllText(_customGamesPath, JsonSerializer.Serialize(_customGames, UccJson.Indented), new UTF8Encoding(false));
    }

    public EmulatorsPersistenceState GetEmulatorsConfig()
    {
        lock (_lock)
        {
            if (_emuState != null) return _emuState;
            _emuState = new EmulatorsPersistenceState();
            if (File.Exists(_emulatorsConfigPath))
            {
                try
                {
                    var s = JsonSerializer.Deserialize<EmulatorsPersistenceState>(File.ReadAllText(_emulatorsConfigPath));
                    if (s != null)
                    {
                        s.CustomExePaths = new Dictionary<string, string>(s.CustomExePaths ?? new(), StringComparer.OrdinalIgnoreCase);
                        s.CustomArgs = new Dictionary<string, string>(s.CustomArgs ?? new(), StringComparer.OrdinalIgnoreCase);
                        s.CustomEmulators ??= new();
                        s.RomFolders ??= new();
                        _emuState = s;
                    }
                }
                catch { }
            }
            return _emuState;
        }
    }

    private void SaveEmulatorsConfigLocked()
    {
        if (_emuState == null) return;
        File.WriteAllText(_emulatorsConfigPath, JsonSerializer.Serialize(_emuState, UccJson.Indented), new UTF8Encoding(false));
    }

    public List<ScannedRomEntry> GetScannedRoms()
    {
        lock (_lock)
        {
            if (_scannedRoms != null) return _scannedRoms;
            _scannedRoms = new List<ScannedRomEntry>();
            if (File.Exists(_romLibraryPath))
            {
                try
                {
                    var list = JsonSerializer.Deserialize<List<ScannedRomEntry>>(File.ReadAllText(_romLibraryPath));
                    if (list != null) _scannedRoms = list;
                }
                catch { }
            }
            return _scannedRoms;
        }
    }

    private void SaveScannedRomsLocked()
    {
        if (_scannedRoms == null) return;
        File.WriteAllText(_romLibraryPath, JsonSerializer.Serialize(_scannedRoms, UccJson.Indented), new UTF8Encoding(false));
    }

    public PlaytimeDatabase GetPlaytimeDb()
    {
        lock (_lock)
        {
            if (_playtimeDb != null) return _playtimeDb;
            _playtimeDb = new PlaytimeDatabase();
            if (File.Exists(_playtimePath))
            {
                try
                {
                    var db = JsonSerializer.Deserialize<PlaytimeDatabase>(File.ReadAllText(_playtimePath));
                    if (db != null)
                    {
                        db.Totals = new Dictionary<string, LocalPlaytimeAggregate>(db.Totals ?? new(), StringComparer.OrdinalIgnoreCase);
                        db.Sessions ??= new();
                        _playtimeDb = db;
                    }
                }
                catch { }
            }
            return _playtimeDb;
        }
    }

    private void SavePlaytimeDbLocked()
    {
        if (_playtimeDb == null) return;
        if (_playtimeDb.Sessions.Count > 2500)
            _playtimeDb.Sessions = _playtimeDb.Sessions.OrderByDescending(s => s.EndTs).Take(2500).ToList();
        File.WriteAllText(_playtimePath, JsonSerializer.Serialize(_playtimeDb, UccJson.Indented), new UTF8Encoding(false));
    }

    public PlayniteGlobalSettings GetSettings()
    {
        lock (_lock)
        {
            if (_settings != null) return _settings;
            _settings = new PlayniteGlobalSettings();
            if (File.Exists(_settingsPath))
            {
                try
                {
                    var s = JsonSerializer.Deserialize<PlayniteGlobalSettings>(File.ReadAllText(_settingsPath));
                    if (s != null) _settings = s;
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(_settings.SteamId64))
                _settings.SteamId64 = DetectLocalSteamId64();
            _settings.PlayniteRetired = File.Exists(Path.Combine(_ccDir, "playnite-retired.flag"));
            return _settings;
        }
    }

    public object SaveSettings(PlayniteGlobalSettings incoming)
    {
        lock (_lock)
        {
            incoming.AutoCloseGraceSec = Math.Clamp(incoming.AutoCloseGraceSec <= 0 ? 12 : incoming.AutoCloseGraceSec, 3, 120);
            if (string.IsNullOrWhiteSpace(incoming.SteamId64))
                incoming.SteamId64 = DetectLocalSteamId64();
            _settings = incoming;
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings, UccJson.Indented), new UTF8Encoding(false));
        }
        return new { ok = true, settings = _settings, message = "Saved Playnite Studio global scripts, duplicate-merge & auto-close launcher settings!" };
    }

    public List<StandaloneCloudGameEntry> GetStandaloneCloudGames()
    {
        lock (_lock)
        {
            if (_cloudGames != null) return _cloudGames;
            _cloudGames = new List<StandaloneCloudGameEntry>();
            if (File.Exists(_cloudGamesPath))
            {
                try
                {
                    var list = JsonSerializer.Deserialize<List<StandaloneCloudGameEntry>>(File.ReadAllText(_cloudGamesPath));
                    if (list != null) _cloudGames = list;
                }
                catch { }
            }
            return _cloudGames;
        }
    }

    private void SaveStandaloneCloudGamesLocked()
    {
        if (_cloudGames == null) return;
        File.WriteAllText(_cloudGamesPath, JsonSerializer.Serialize(_cloudGames, UccJson.Indented), new UTF8Encoding(false));
    }

    // =========================================================================
    // 2. STANDALONE NATIVE MULTI-STORE & CLOUD SCANNERS (NO PLAYNITE NEEDED!)
    // =========================================================================
    public List<JsonObject> GetNativeStoreCustomAndRomGames(bool forceReload = false)
    {
        var list = new List<JsonObject>();

        // A. Direct Native Storefront Scanners (Epic, GOG, Heroic, EA, Ubisoft, Battle.net, Amazon, Rockstar, Xbox, itch.io)
        if (!forceReload && _cachedNativeStoreGames != null && (DateTime.UtcNow - _lastNativeStoreScanUtc).TotalSeconds < 30)
        {
            foreach (var g in _cachedNativeStoreGames)
                list.Add(g.DeepClone().AsObject());
        }
        else
        {
            var scanned = PcProfileManager.PortableIsolatedMode ? new List<JsonObject>() : ScanAllNonSteamStoresNatively();
            _cachedNativeStoreGames = scanned;
            _lastNativeStoreScanUtc = DateTime.UtcNow;
            foreach (var g in scanned)
                list.Add(g.DeepClone().AsObject());
        }

        // B. Zero-Click Offline Steam Owned Cloud Discovery (packageinfo.vdf + 256-shard appinfo_*.vdf + localconfig.vdf — works with Private profiles & zero Playnite!)
        // Merged cleanly with any Standalone Web/XML Synced Cloud Games so neither duplicates the other.
        var mergedSteamCloud = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var offlineSteamCard in ScanSteamOwnedCloudOffline(forceReload))
        {
            string appId = offlineSteamCard["steamAppId"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrWhiteSpace(appId))
                mergedSteamCloud[appId] = offlineSteamCard;
        }

        foreach (var cg in GetStandaloneCloudGames().ToList())
        {
            if (string.IsNullOrWhiteSpace(cg.Name)) continue;
            if (!string.IsNullOrWhiteSpace(cg.CoverUrl) && !string.IsNullOrWhiteSpace(cg.Id))
                _discoveredCloudArt[cg.Id] = (cg.CoverUrl, "");

            if (cg.Source.Equals("Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(cg.SteamAppId))
            {
                if (mergedSteamCloud.TryGetValue(cg.SteamAppId, out var existing))
                {
                    double curHrs = existing["playtimeHours"]?.GetValue<double>() ?? 0;
                    if (cg.PlaytimeHours > curHrs) existing["playtimeHours"] = cg.PlaytimeHours;
                    long curTs = existing["lastPlayedTs"]?.GetValue<long>() ?? 0;
                    if (cg.LastPlayedTs > curTs)
                    {
                        existing["lastPlayedTs"] = cg.LastPlayedTs;
                        existing["lastPlayed"] = cg.LastPlayedTs > 100000
                            ? DateTimeOffset.FromUnixTimeSeconds(cg.LastPlayedTs).LocalDateTime.ToString("yyyy-MM-dd")
                            : "";
                    }
                    continue;
                }
            }

            list.Add(BuildStandardGameCard(
                id: !string.IsNullOrWhiteSpace(cg.Id) ? cg.Id : $"cloud_{cg.Source.ToLowerInvariant()}_{cg.StoreGameId}",
                name: cg.Name,
                source: cg.Source,
                isInstalled: false,
                dir: "",
                exe: "",
                storeGameId: cg.StoreGameId,
                steamAppId: cg.SteamAppId,
                playtimeHours: cg.PlaytimeHours,
                lastPlayedTs: cg.LastPlayedTs));
        }

        foreach (var steamCard in mergedSteamCloud.Values)
            list.Add(steamCard);

        // C. Manually Added Custom Games (.exe / .lnk / URL / UWP / Script)
        foreach (var mg in GetCustomGames().ToList())
        {
            if (string.IsNullOrWhiteSpace(mg.Name)) continue;
            string dir = !string.IsNullOrWhiteSpace(mg.InstallDir) ? mg.InstallDir
                : (!string.IsNullOrWhiteSpace(mg.TargetPath) && File.Exists(mg.TargetPath) ? (Path.GetDirectoryName(mg.TargetPath) ?? "") : "");
            bool inst = mg.LaunchKind is "url" or "uwp"
                ? mg.IsInstalled
                : (!string.IsNullOrWhiteSpace(mg.TargetPath) && File.Exists(mg.TargetPath)) || (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir));
            var obj = BuildStandardGameCard(
                id: mg.Id,
                name: mg.Name,
                source: string.IsNullOrWhiteSpace(mg.Source) ? "PC" : mg.Source,
                isInstalled: inst,
                dir: dir,
                exe: mg.TargetPath,
                storeGameId: "",
                steamAppId: "",
                playtimeHours: 0,
                lastPlayedTs: 0);
            obj["isCustomGame"] = true;
            obj["launchKind"] = mg.LaunchKind;
            obj["launchArgs"] = mg.Arguments;
            obj["workingDir"] = mg.WorkingDir;
            obj["platform"] = mg.Platform;
            if (!string.IsNullOrWhiteSpace(mg.Developer)) obj["snapshotDeveloper"] = mg.Developer;
            if (mg.ReleaseYear > 1970) obj["releaseYear"] = mg.ReleaseYear;
            if (mg.Genres.Count > 0) obj["snapshotGenres"] = new JsonArray(mg.Genres.Select(x => (JsonNode)x).ToArray());
            if (!string.IsNullOrWhiteSpace(mg.Summary)) obj["summary"] = mg.Summary;
            list.Add(obj);
        }

        // D. Console Emulator Scanned ROMs
        var emuDefs = GetEmulatorProfiles(false).ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var rom in GetScannedRoms().ToList())
        {
            if (string.IsNullOrWhiteSpace(rom.RomPath) || !File.Exists(rom.RomPath)) continue;
            emuDefs.TryGetValue(rom.EmulatorId, out var emu);
            string emuExe = emu?.ExePath ?? "";
            string srcLabel = $"{rom.Platform} ({(emu?.Name ?? rom.EmulatorName)})";
            var obj = BuildStandardGameCard(
                id: rom.Id,
                name: !string.IsNullOrWhiteSpace(rom.CleanTitle) ? rom.CleanTitle : rom.Name,
                source: srcLabel,
                isInstalled: true,
                dir: rom.RomDir,
                exe: emuExe,
                storeGameId: rom.Id,
                steamAppId: "",
                playtimeHours: 0,
                lastPlayedTs: 0);
            obj["isEmulatorRom"] = true;
            obj["platform"] = rom.Platform;
            obj["emulatorId"] = rom.EmulatorId;
            obj["emulatorName"] = emu?.Name ?? rom.EmulatorName;
            obj["romPath"] = rom.RomPath;
            obj["retroArchCore"] = rom.RetroArchCore;
            obj["engine"] = emu?.Name ?? "Emulator";
            obj["api"] = rom.Platform;
            obj["sizeGb"] = rom.SizeGb;
            obj["shelfCrtArcade"] = true;
            obj["shelfController"] = true;
            list.Add(obj);
        }

        return list;
    }

    private List<JsonObject> ScanAllNonSteamStoresNatively()
    {
        var results = new List<JsonObject>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenStoreKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCard(JsonObject card)
        {
            string dir = (card["dir"]?.GetValue<string>() ?? "").TrimEnd('\\');
            string src = card["source"]?.GetValue<string>() ?? "PC";
            string sid = card["storeGameId"]?.GetValue<string>() ?? "";
            string nm = card["name"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrWhiteSpace(dir) && !seenDirs.Add(dir)) return;
            string sk = $"{src}:{(!string.IsNullOrWhiteSpace(sid) ? sid : nm)}";
            if (!seenStoreKeys.Add(sk)) return;
            results.Add(card);
        }

        // 1. Epic Games Launcher (*.item installed manifests + zero-click catcache.bin & Legendary metadata owned cloud library)
        var installedEpicAppNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string epicManifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (Directory.Exists(epicManifests))
            {
                foreach (var itemFile in Directory.EnumerateFiles(epicManifests, "*.item"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(itemFile));
                        var r = doc.RootElement;
                        string name = GetStr(r, "DisplayName");
                        string dir = GetStr(r, "InstallLocation");
                        string appName = GetStr(r, "AppName");
                        string launchExe = GetStr(r, "LaunchExecutable");
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                        if (IsNonGameStoreUtilityTitle(name)) continue;
                        if (!string.IsNullOrWhiteSpace(appName)) installedEpicAppNames.Add(appName);
                        string fullExe = !string.IsNullOrWhiteSpace(launchExe) ? Path.Combine(dir, launchExe) : "";
                        var card = BuildStandardGameCard($"epic_{appName}", name, "Epic", true, dir, fullExe, appName, "", 0, 0);
                        if (r.TryGetProperty("InstallSize", out var szEl) && szEl.TryGetInt64(out long sz) && sz > 0)
                            card["sizeGb"] = Math.Round(sz / (1024.0 * 1024 * 1024), 2);
                        AddCard(card);
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 1b. Epic Games Launcher Offline Catalog Cache (%LOCALAPPDATA%\EpicGamesLauncher\Saved\Data\*\catcache.bin)
        try
        {
            string epicSavedData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"EpicGamesLauncher\Saved\Data");
            if (Directory.Exists(epicSavedData))
            {
                foreach (var catBin in Directory.EnumerateFiles(epicSavedData, "catcache.bin", SearchOption.AllDirectories))
                {
                    foreach (var eg in ParseEpicCatCacheBin(catBin))
                    {
                        if (installedEpicAppNames.Contains(eg.AppName)) continue;
                        string cardId = $"epic_{NormId(eg.AppName)}";
                        if (!string.IsNullOrWhiteSpace(eg.CoverUrl) || !string.IsNullOrWhiteSpace(eg.HeroUrl))
                            _discoveredCloudArt[cardId] = (eg.CoverUrl, eg.HeroUrl);
                        var card = BuildStandardGameCard(cardId, eg.Title, "Epic", false, "", "", eg.AppName, "", 0, 0);
                        if (!string.IsNullOrWhiteSpace(eg.Developer)) card["snapshotDeveloper"] = eg.Developer;
                        AddCard(card);
                    }
                }
            }
        }
        catch { }

        // 1c. Standalone Legendary CLI Offline Metadata Cache (~/.config/legendary/metadata/*.json)
        try
        {
            string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string legRoot = Path.Combine(userHome, @".config\legendary");
            string legInstalled = Path.Combine(legRoot, "installed.json");
            if (File.Exists(legInstalled))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(legInstalled));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        var v = prop.Value;
                        string title = GetStr(v, "title");
                        string dir = GetStr(v, "install_path");
                        string exe = GetStr(v, "executable");
                        if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            installedEpicAppNames.Add(prop.Name);
                            AddCard(BuildStandardGameCard($"epic_{NormId(prop.Name)}", title, "Epic", true, dir, !string.IsNullOrWhiteSpace(exe) ? Path.Combine(dir, exe) : "", prop.Name, "", 0, 0));
                        }
                    }
                }
            }
            foreach (var lg in ParseLegendaryMetadataDir(Path.Combine(legRoot, "metadata")))
            {
                if (installedEpicAppNames.Contains(lg.AppName)) continue;
                string cardId = $"epic_{NormId(lg.AppName)}";
                if (!string.IsNullOrWhiteSpace(lg.CoverUrl) || !string.IsNullOrWhiteSpace(lg.HeroUrl))
                    _discoveredCloudArt[cardId] = (lg.CoverUrl, lg.HeroUrl);
                var card = BuildStandardGameCard(cardId, lg.Title, "Epic", false, "", "", lg.AppName, "", 0, 0);
                if (!string.IsNullOrWhiteSpace(lg.Developer)) card["snapshotDeveloper"] = lg.Developer;
                AddCard(card);
            }
        }
        catch { }

        // 2. GOG Galaxy (galaxy-2.0.db installed + owned cloud, plus WOW6432Node\GOG.com\Games registry)
        try
        {
            var installedGogIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var gogReg = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
            {
                if (gogReg != null)
                {
                    foreach (string sub in gogReg.GetSubKeyNames())
                    {
                        try
                        {
                            using var gk = gogReg.OpenSubKey(sub);
                            if (gk == null) continue;
                            string gid = (gk.GetValue("gameID") as string ?? sub).Trim();
                            string name = (gk.GetValue("gameName") as string ?? "").Trim();
                            string dir = (gk.GetValue("path") as string ?? "").Trim();
                            string exe = (gk.GetValue("exe") as string ?? "").Trim();
                            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                            installedGogIds.Add(gid);
                            AddCard(BuildStandardGameCard($"gog_{gid}", name, "GOG", true, dir, exe, gid, "", 0, 0));
                        }
                        catch { }
                    }
                }
            }

            string gogDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"GOG.com\Galaxy\storage\galaxy-2.0.db");
            if (File.Exists(gogDb))
            {
                using var conn = new SqliteConnection($"Data Source={gogDb};Mode=ReadOnly");
                conn.Open();

                var gogTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT releaseKey, value FROM GamePieces WHERE releaseKey LIKE 'gog_%' AND (value LIKE '%\"title\"%' OR value LIKE '%\"verticalCover\"%') LIMIT 10000";
                    using var rd = cmd.ExecuteReader();
                    while (rd.Read())
                    {
                        string rk = rd.IsDBNull(0) ? "" : rd.GetString(0);
                        string val = rd.IsDBNull(1) ? "" : rd.GetString(1);
                        if (string.IsNullOrEmpty(rk)) continue;
                        try
                        {
                            using var jd = JsonDocument.Parse(val);
                            if (!gogTitles.ContainsKey(rk) && jd.RootElement.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String)
                            {
                                string t = tEl.GetString() ?? "";
                                if (!string.IsNullOrWhiteSpace(t)) gogTitles[rk] = t;
                            }
                            if (jd.RootElement.TryGetProperty("verticalCover", out var vcEl) && vcEl.ValueKind == JsonValueKind.String)
                            {
                                string cover = vcEl.GetString() ?? "";
                                string bg = jd.RootElement.TryGetProperty("background", out var bgEl) && bgEl.ValueKind == JsonValueKind.String ? (bgEl.GetString() ?? "") : "";
                                if (!string.IsNullOrWhiteSpace(cover))
                                    _discoveredCloudArt[rk] = (cover, bg);
                            }
                        }
                        catch { }
                    }
                }

                var gogPlayMin = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using var pCmd = conn.CreateCommand();
                    pCmd.CommandText = "SELECT releaseKey, minutesInGame FROM GameTimes WHERE minutesInGame > 0";
                    using var pr = pCmd.ExecuteReader();
                    while (pr.Read())
                    {
                        if (!pr.IsDBNull(0) && !pr.IsDBNull(1))
                            gogPlayMin[pr.GetString(0)] = pr.GetInt32(1);
                    }
                }
                catch { }

                try
                {
                    using var iCmd = conn.CreateCommand();
                    iCmd.CommandText = "SELECT productId, installationPath FROM InstalledBaseProducts";
                    using var ir = iCmd.ExecuteReader();
                    while (ir.Read())
                    {
                        string pid = ir.IsDBNull(0) ? "" : ir.GetValue(0).ToString() ?? "";
                        string dir = ir.IsDBNull(1) ? "" : ir.GetString(1);
                        if (string.IsNullOrWhiteSpace(pid)) continue;
                        string rk = "gog_" + pid;
                        gogTitles.TryGetValue(rk, out var title);
                        if (string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(dir))
                            title = Path.GetFileName(dir.TrimEnd('\\'));
                        if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            installedGogIds.Add(pid);
                            gogPlayMin.TryGetValue(rk, out int mins);
                            AddCard(BuildStandardGameCard(rk, title, "GOG", true, dir, "", pid, "", Math.Round(mins / 60.0, 1), 0));
                        }
                    }
                }
                catch { }

                // Owned uninstalled GOG cloud games directly from PurchasedProducts
                try
                {
                    using var oCmd = conn.CreateCommand();
                    oCmd.CommandText = "SELECT productId FROM PurchasedProducts LIMIT 5000";
                    using var or = oCmd.ExecuteReader();
                    while (or.Read())
                    {
                        string pid = or.IsDBNull(0) ? "" : or.GetValue(0).ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(pid) || installedGogIds.Contains(pid)) continue;
                        string rk = "gog_" + pid;
                        if (!gogTitles.TryGetValue(rk, out var title) || string.IsNullOrWhiteSpace(title)) continue;
                        if (IsNonGameStoreUtilityTitle(title)) continue;
                        gogPlayMin.TryGetValue(rk, out int mins);
                        AddCard(BuildStandardGameCard(rk, title, "GOG", false, "", "", pid, "", Math.Round(mins / 60.0, 1), 0));
                    }
                }
                catch { }
            }
        }
        catch { }

        // 3. Heroic Games Launcher (Installed + Playtimes + Full Owned Cloud Store Caches for Epic Legendary, GOG & Amazon Nile)
        try
        {
            string heroicDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "heroic");
            if (Directory.Exists(heroicDir))
            {
                var heroicTimestamps = ParseHeroicTimestamps(Path.Combine(heroicDir, @"store\timestamp.json"));
                var heroicGogInstalled = ParseHeroicInstalledMap(Path.Combine(heroicDir, @"gog_store\installed.json"));
                var heroicNileInstalled = ParseHeroicInstalledMap(Path.Combine(heroicDir, @"nile_config\nile\installed.json"));
                if (heroicNileInstalled.Count == 0)
                    heroicNileInstalled = ParseHeroicInstalledMap(Path.Combine(heroicDir, @"nile_store\installed.json"));

                (double Hours, long LastTs) GetHeroicStats(string appKey) =>
                    !string.IsNullOrWhiteSpace(appKey) && heroicTimestamps.TryGetValue(appKey, out var ts) ? ts : (0, 0);

                var addedHeroicGog = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var addedHeroicNile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                string legendaryInstalled = Path.Combine(heroicDir, @"legendaryConfig\legendary\installed.json");
                if (File.Exists(legendaryInstalled))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(legendaryInstalled));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            var v = prop.Value;
                            string title = GetStr(v, "title");
                            string dir = GetStr(v, "install_path");
                            string exe = GetStr(v, "executable");
                            if (!string.IsNullOrWhiteSpace(title) && Directory.Exists(dir))
                            {
                                installedEpicAppNames.Add(prop.Name);
                                var hStats = GetHeroicStats(prop.Name);
                                AddCard(BuildStandardGameCard($"heroic_epic_{prop.Name}", title, "Epic", true, dir, !string.IsNullOrWhiteSpace(exe) ? Path.Combine(dir, exe) : "", prop.Name, "", hStats.Hours, hStats.LastTs));
                            }
                        }
                    }
                }

                // Heroic Legendary per-game metadata cache
                foreach (var lg in ParseLegendaryMetadataDir(Path.Combine(heroicDir, @"legendaryConfig\legendary\metadata")))
                {
                    if (installedEpicAppNames.Contains(lg.AppName)) continue;
                    string cardId = $"heroic_epic_{NormId(lg.AppName)}";
                    if (!string.IsNullOrWhiteSpace(lg.CoverUrl) || !string.IsNullOrWhiteSpace(lg.HeroUrl))
                        _discoveredCloudArt[cardId] = (lg.CoverUrl, lg.HeroUrl);
                    var hStats = GetHeroicStats(lg.AppName);
                    var card = BuildStandardGameCard(cardId, lg.Title, "Epic", false, "", "", lg.AppName, "", hStats.Hours, hStats.LastTs);
                    if (!string.IsNullOrWhiteSpace(lg.Developer)) card["snapshotDeveloper"] = lg.Developer;
                    AddCard(card);
                }

                // Heroic store_cache JSON libraries (Epic / GOG / Amazon Nile) merged with gog_store\installed.json & nile_config\nile\installed.json
                string storeCacheDir = Path.Combine(heroicDir, "store_cache");
                if (Directory.Exists(storeCacheDir))
                {
                    var cacheSpecs = new (string FileName, string Source, string IdPrefix)[]
                    {
                        ("legendary_library.json", "Epic", "heroic_epic_"),
                        ("gog_library.json", "GOG", "gog_"),
                        ("nile_library.json", "Amazon Games", "amazon_")
                    };
                    foreach (var spec in cacheSpecs)
                    {
                        foreach (var hg in ParseHeroicStoreCacheLibrary(Path.Combine(storeCacheDir, spec.FileName), spec.Source))
                        {
                            if (spec.Source == "Epic" && installedEpicAppNames.Contains(hg.AppName)) continue;
                            string cardId = $"{spec.IdPrefix}{NormId(hg.AppName)}";
                            if (!string.IsNullOrWhiteSpace(hg.CoverUrl) || !string.IsNullOrWhiteSpace(hg.HeroUrl))
                                _discoveredCloudArt[cardId] = (hg.CoverUrl, hg.HeroUrl);

                            string instDir = hg.InstallDir;
                            string instExe = hg.ExePath;
                            bool isInst = hg.IsInstalled && !string.IsNullOrWhiteSpace(instDir) && Directory.Exists(instDir);
                            if (spec.Source == "GOG" && heroicGogInstalled.TryGetValue(hg.AppName, out var gogInst) && Directory.Exists(gogInst.InstallDir))
                            {
                                isInst = true;
                                instDir = gogInst.InstallDir;
                                if (!string.IsNullOrWhiteSpace(gogInst.ExePath)) instExe = gogInst.ExePath;
                            }
                            else if (spec.Source == "Amazon Games" && heroicNileInstalled.TryGetValue(hg.AppName, out var nileInst) && Directory.Exists(nileInst.InstallDir))
                            {
                                isInst = true;
                                instDir = nileInst.InstallDir;
                                if (!string.IsNullOrWhiteSpace(nileInst.ExePath)) instExe = nileInst.ExePath;
                            }

                            if (spec.Source == "GOG") addedHeroicGog.Add(hg.AppName);
                            else if (spec.Source == "Amazon Games") addedHeroicNile.Add(hg.AppName);

                            var hStats = GetHeroicStats(hg.AppName);
                            var card = BuildStandardGameCard(cardId, hg.Title, spec.Source, isInst, isInst ? instDir : "", isInst ? instExe : "", hg.AppName, "", hStats.Hours, hStats.LastTs);
                            if (!string.IsNullOrWhiteSpace(hg.Developer)) card["snapshotDeveloper"] = hg.Developer;
                            AddCard(card);
                        }
                    }
                }

                // Emit any installed Heroic GOG / Amazon Nile games not already covered by store_cache
                foreach (var kv in heroicGogInstalled)
                {
                    if (addedHeroicGog.Contains(kv.Key) || !Directory.Exists(kv.Value.InstallDir)) continue;
                    string title = !string.IsNullOrWhiteSpace(kv.Value.Title) ? kv.Value.Title : Path.GetFileName(kv.Value.InstallDir.TrimEnd('\\', '/'));
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    var hStats = GetHeroicStats(kv.Key);
                    AddCard(BuildStandardGameCard($"gog_{NormId(kv.Key)}", title, "GOG", true, kv.Value.InstallDir, kv.Value.ExePath, kv.Key, "", hStats.Hours, hStats.LastTs));
                }
                foreach (var kv in heroicNileInstalled)
                {
                    if (addedHeroicNile.Contains(kv.Key) || !Directory.Exists(kv.Value.InstallDir)) continue;
                    string title = !string.IsNullOrWhiteSpace(kv.Value.Title) ? kv.Value.Title : Path.GetFileName(kv.Value.InstallDir.TrimEnd('\\', '/'));
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    var hStats = GetHeroicStats(kv.Key);
                    AddCard(BuildStandardGameCard($"amazon_{NormId(kv.Key)}", title, "Amazon Games", true, kv.Value.InstallDir, kv.Value.ExePath, kv.Key, "", hStats.Hours, hStats.LastTs));
                }
            }
        }
        catch { }

        // 4. EA App / Origin (Installed Registry + Offline Entitled Cloud Cache in ProgramData\EA Desktop\InstallData & Origin\LocalContent)
        var installedEaTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var regPath in new[] { @"SOFTWARE\EA Games", @"SOFTWARE\WOW6432Node\EA Games" })
        {
            try
            {
                using var rk = Registry.LocalMachine.OpenSubKey(regPath);
                if (rk == null) continue;
                foreach (string sub in rk.GetSubKeyNames())
                {
                    try
                    {
                        using var sk = rk.OpenSubKey(sub);
                        if (sk == null) continue;
                        string dir = (sk.GetValue("Install Dir") as string ?? "").Trim();
                        string name = (sk.GetValue("DisplayName") as string ?? sub).Trim();
                        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        {
                            installedEaTitles.Add(NormId(name));
                            installedEaTitles.Add(NormId(sub));
                            AddCard(BuildStandardGameCard($"ea_{NormId(sub)}", name, "EA App", true, dir, "", sub, "", 0, 0));
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        try
        {
            string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            foreach (var eaCloud in ParseEaOfflineEntitlements(progData))
            {
                if (installedEaTitles.Contains(NormId(eaCloud.Title))) continue;
                AddCard(BuildStandardGameCard($"ea_{NormId(eaCloud.Title)}", eaCloud.Title, "EA App", false, "", "", eaCloud.OfferId, "", 0, 0));
            }
        }
        catch { }

        // 5. Ubisoft Connect (Installed Registry + Legacy Offline Configurations Cache)
        var installedUplayIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
            if (rk != null)
            {
                foreach (string uplayId in rk.GetSubKeyNames())
                {
                    try
                    {
                        using var sk = rk.OpenSubKey(uplayId);
                        string dir = (sk?.GetValue("InstallDir") as string ?? "").Replace('/', '\\').TrimEnd('\\');
                        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                        installedUplayIds.Add(uplayId);
                        string name = Path.GetFileName(dir);
                        AddCard(BuildStandardGameCard($"uplay_{uplayId}", name, "Ubisoft Connect", true, dir, "", uplayId, "", 0, 0));
                    }
                    catch { }
                }
            }

            string ubiLegacyCfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Ubisoft Game Launcher\cache\configuration\configurations");
            if (File.Exists(ubiLegacyCfg))
            {
                foreach (var ug in ParseUbisoftLegacyConfigurations(ubiLegacyCfg))
                {
                    if (installedUplayIds.Contains(ug.UplayId)) continue;
                    AddCard(BuildStandardGameCard($"uplay_{ug.UplayId}", ug.Title, "Ubisoft Connect", false, "", "", ug.UplayId, "", 0, 0));
                }
            }
        }
        catch { }

        // 6. Amazon Games (GameInstallInfo.sqlite + ProductDetails.sqlite)
        try
        {
            string amzDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Amazon Games\Data\Games\Sql");
            string detailsSql = Path.Combine(amzDir, "ProductDetails.sqlite");
            var amzExtra = new Dictionary<string, (string Title, string Developer, string CoverUrl)>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(detailsSql))
            {
                try
                {
                    using var dConn = new SqliteConnection($"Data Source={detailsSql};Mode=ReadOnly");
                    dConn.Open();
                    using var dCmd = dConn.CreateCommand();
                    dCmd.CommandText = "SELECT id, value FROM game_product_info LIMIT 5000";
                    using var dr = dCmd.ExecuteReader();
                    while (dr.Read())
                    {
                        string pid = dr.IsDBNull(0) ? "" : dr.GetString(0);
                        string json = dr.IsDBNull(1) ? "" : dr.GetString(1);
                        if (string.IsNullOrWhiteSpace(pid) || string.IsNullOrWhiteSpace(json)) continue;
                        try
                        {
                            using var jd = JsonDocument.Parse(json);
                            string t = GetStr(jd.RootElement, "ProductTitle");
                            string dev = GetStr(jd.RootElement, "ProductDeveloper");
                            string cov = GetStr(jd.RootElement, "ProductIconUrl");
                            if (!string.IsNullOrWhiteSpace(t))
                                amzExtra[pid] = (t, dev, cov);
                        }
                        catch { }
                    }
                }
                catch { }
            }

            string installSql = Path.Combine(amzDir, "GameInstallInfo.sqlite");
            var seenAmzIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(installSql))
            {
                using var conn = new SqliteConnection($"Data Source={installSql};Mode=ReadOnly");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Id, ProductTitle, InstallDirectory, Installed FROM DbSet";
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    string id = rd.IsDBNull(0) ? "" : rd.GetString(0);
                    string title = rd.IsDBNull(1) ? "" : rd.GetString(1);
                    string dir = rd.IsDBNull(2) ? "" : rd.GetString(2);
                    bool inst = !rd.IsDBNull(3) && rd.GetInt32(3) == 1 && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir);
                    if (string.IsNullOrWhiteSpace(title) && amzExtra.TryGetValue(id, out var fb))
                        title = fb.Title;
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    seenAmzIds.Add(id);
                    string cardId = $"amazon_{id}";
                    var card = BuildStandardGameCard(cardId, title, "Amazon Games", inst, inst ? dir : "", "", id, "", 0, 0);
                    if (amzExtra.TryGetValue(id, out var ex))
                    {
                        if (!string.IsNullOrWhiteSpace(ex.Developer)) card["snapshotDeveloper"] = ex.Developer;
                        if (!string.IsNullOrWhiteSpace(ex.CoverUrl)) _discoveredCloudArt[cardId] = (ex.CoverUrl, "");
                    }
                    AddCard(card);
                }
            }

            foreach (var kv in amzExtra)
            {
                if (seenAmzIds.Contains(kv.Key) || string.IsNullOrWhiteSpace(kv.Value.Title)) continue;
                string cardId = $"amazon_{kv.Key}";
                if (!string.IsNullOrWhiteSpace(kv.Value.CoverUrl)) _discoveredCloudArt[cardId] = (kv.Value.CoverUrl, "");
                var card = BuildStandardGameCard(cardId, kv.Value.Title, "Amazon Games", false, "", "", kv.Key, "", 0, 0);
                if (!string.IsNullOrWhiteSpace(kv.Value.Developer)) card["snapshotDeveloper"] = kv.Value.Developer;
                AddCard(card);
            }
        }
        catch { }

        // 7. Battle.net (Uninstall registry entries issued by Battle.net)
        try
        {
            using var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall");
            if (rk != null)
            {
                foreach (string sub in rk.GetSubKeyNames())
                {
                    try
                    {
                        using var sk = rk.OpenSubKey(sub);
                        if (sk == null) continue;
                        string uninst = (sk.GetValue("UninstallString") as string ?? "");
                        if (!uninst.Contains("Battle.net", StringComparison.OrdinalIgnoreCase)) continue;
                        string name = (sk.GetValue("DisplayName") as string ?? "").Trim();
                        string dir = (sk.GetValue("InstallLocation") as string ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(name) || name.Equals("Battle.net", StringComparison.OrdinalIgnoreCase)) continue;
                        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                        AddCard(BuildStandardGameCard($"bnet_{NormId(sub)}", name, "Battle.net", true, dir, "", sub, "", 0, 0));
                    }
                    catch { }
                }
            }
        }
        catch { }

        // 8. Rockstar Games
        try
        {
            using var rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Rockstar Games");
            if (rk != null)
            {
                var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Launcher", "Rockstar Games Social Club", "Steam" };
                foreach (string sub in rk.GetSubKeyNames())
                {
                    if (skip.Contains(sub)) continue;
                    using var sk = rk.OpenSubKey(sub);
                    string dir = (sk?.GetValue("InstallFolder") as string ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        AddCard(BuildStandardGameCard($"rockstar_{NormId(sub)}", sub, "Rockstar", true, dir, "", sub, "", 0, 0));
                }
            }
        }
        catch { }

        // 9. Xbox / PC Game Pass (*\XboxGames\*\Content\MicrosoftGame.Config)
        try
        {
            foreach (var drv in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                if (UniversalPlatformResolver.ShouldSkipSleepingStorage(drv.Name)) continue;
                string xRoot = Path.Combine(drv.RootDirectory.FullName, "XboxGames");
                if (!Directory.Exists(xRoot)) continue;
                foreach (var gameFolder in Directory.EnumerateDirectories(xRoot))
                {
                    string leaf = Path.GetFileName(gameFolder);
                    if (leaf.Equals("GameSave", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith('.')) continue;
                    string contentDir = Directory.Exists(Path.Combine(gameFolder, "Content")) ? Path.Combine(gameFolder, "Content") : gameFolder;
                    string cfgFile = Path.Combine(contentDir, "MicrosoftGame.Config");
                    string displayName = leaf;
                    string exePath = "";
                    string storeId = leaf;
                    if (File.Exists(cfgFile))
                    {
                        try
                        {
                            var xdoc = XDocument.Load(cfgFile);
                            displayName = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "ShellVisuals")?.Attribute("DefaultDisplayName")?.Value ?? leaf;
                            string? exeRel = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Executable")?.Attribute("Name")?.Value;
                            if (!string.IsNullOrWhiteSpace(exeRel)) exePath = Path.Combine(contentDir, exeRel);
                            storeId = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "StoreId")?.Value ?? leaf;
                        }
                        catch { }
                    }
                    AddCard(BuildStandardGameCard($"xbox_{NormId(storeId)}", displayName, "Xbox / Game Pass", true, contentDir, exePath, storeId, "", 0, 0));
                }
            }
        }
        catch { }

        // 10. itch.io (%APPDATA%\itch\db\butler.db)
        try
        {
            string itchDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"itch\db\butler.db");
            if (File.Exists(itchDb))
            {
                using var conn = new SqliteConnection($"Data Source={itchDb};Mode=ReadOnly");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT g.id, g.title, c.install_folder FROM caves c JOIN games g ON c.game_id = g.id";
                using var rd = cmd.ExecuteReader();
                while (rd.Read())
                {
                    string gid = rd.IsDBNull(0) ? "" : rd.GetValue(0).ToString() ?? "";
                    string title = rd.IsDBNull(1) ? "" : rd.GetString(1);
                    string dir = rd.IsDBNull(2) ? "" : rd.GetString(2);
                    if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        AddCard(BuildStandardGameCard($"itch_{gid}", title, "itch.io", true, dir, "", gid, "", 0, 0));
                }
            }
        }
        catch { }

        // 11. Standalone DRM-Free & Portable Game Vaults (PrimaryGameVault + <Drive>:\Games / Spiele / GOG Games / <User>\Games)
        // Ensures a friend's pre-existing standalone DRM-free / repack games appear out-of-the-box on first boot without Playnite or manual folder entry!
        try
        {
            var vaultRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string primaryVault = PcProfileManager.Current.PrimaryGameVault;
            if (!string.IsNullOrWhiteSpace(primaryVault) && Directory.Exists(primaryVault))
                vaultRoots.Add(primaryVault.TrimEnd('\\'));

            foreach (var ev in PcProfileManager.Current.ExtraGameVaults)
            {
                if (string.IsNullOrWhiteSpace(ev) || !Directory.Exists(ev)) continue;
                string trimmed = ev.TrimEnd('\\');
                string? root = Path.GetPathRoot(ev)?.TrimEnd('\\');
                if (string.Equals(trimmed, root, StringComparison.OrdinalIgnoreCase)) continue; // Never scan bare drive root D:\
                string leaf = Path.GetFileName(trimmed);
                if (leaf.Equals("common", StringComparison.OrdinalIgnoreCase)) continue; // SteamLibrary\steamapps\common handled by Steam scanner
                if (UniversalPlatformResolver.ShouldSkipSleepingStorage(ev)) continue;
                vaultRoots.Add(trimmed);
            }

            if (!PcProfileManager.PortableIsolatedMode)
            {
                string userGames = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games");
                if (Directory.Exists(userGames)) vaultRoots.Add(userGames.TrimEnd('\\'));
                foreach (var drv in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                {
                    if (UniversalPlatformResolver.ShouldSkipSleepingStorage(drv.Name)) continue;
                    foreach (var folderName in new[] { "GOG Games", "DRM-Free Games" })
                    {
                        string cand = Path.Combine(drv.RootDirectory.FullName, folderName);
                        if (Directory.Exists(cand)) vaultRoots.Add(cand.TrimEnd('\\'));
                    }
                }
            }

            var skipVaultFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "_staging", "_unpack", "_temp", "temp", "downloads", "steamapps", "common",
                "nucleuscoop", "vortex", "ludusavi", "reshade", "specialk", "mods", "saves", "backups"
            };

            foreach (var vRoot in vaultRoots)
            {
                IEnumerable<string> subDirs;
                try { subDirs = Directory.EnumerateDirectories(vRoot); }
                catch { continue; }

                foreach (var subDir in subDirs)
                {
                    try
                    {
                        string normSub = subDir.TrimEnd('\\');
                        if (seenDirs.Contains(normSub)) continue;
                        string folderLeaf = Path.GetFileName(normSub);
                        if (string.IsNullOrWhiteSpace(folderLeaf) || folderLeaf.StartsWith('.') || folderLeaf.StartsWith('_') || skipVaultFolders.Contains(folderLeaf))
                            continue;

                        string bestExe = FindBestExeFast(normSub);
                        if (string.IsNullOrWhiteSpace(bestExe) || !HydraParityService.IsHealthyPlayableInstall(normSub, bestExe))
                            continue;

                        string detectedSteamAppId = "";
                        string appIdTxt = Path.Combine(normSub, "steam_appid.txt");
                        if (!File.Exists(appIdTxt))
                        {
                            string? exeParent = Path.GetDirectoryName(bestExe);
                            if (!string.IsNullOrEmpty(exeParent))
                                appIdTxt = Path.Combine(exeParent, "steam_appid.txt");
                        }
                        if (File.Exists(appIdTxt))
                        {
                            string candId = File.ReadAllText(appIdTxt).Trim();
                            if (candId.Length is > 0 and <= 10 && candId.All(char.IsDigit))
                                detectedSteamAppId = candId;
                        }

                        AddCard(BuildStandardGameCard($"drmfree_{NormId(folderLeaf)}", folderLeaf, "PC", true, normSub, bestExe, "", detectedSteamAppId, 0, 0));
                    }
                    catch { }
                }
            }
        }
        catch { }

        return results;
    }

    private static JsonObject BuildStandardGameCard(
        string id, string name, string source, bool isInstalled, string dir, string exe,
        string storeGameId, string steamAppId, double playtimeHours, long lastPlayedTs)
    {
        string bestExe = !string.IsNullOrWhiteSpace(exe) && File.Exists(exe) && !HydraParityService.IsSecondaryOrHelperExecutable(exe) ? exe
            : (isInstalled && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) ? FindBestExeFast(dir) : exe);
        if (isInstalled && !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && !HydraParityService.IsHealthyPlayableInstall(dir, bestExe))
        {
            isInstalled = false;
            dir = "";
            bestExe = "";
        }
        string exeName = !string.IsNullOrWhiteSpace(bestExe) ? Path.GetFileName(bestExe) : "";
        string procName = !string.IsNullOrWhiteSpace(exeName) ? Path.GetFileNameWithoutExtension(exeName) : "";
        return new JsonObject
        {
            ["id"] = id,
            ["playniteId"] = "",
            ["steamAppId"] = steamAppId,
            ["storeGameId"] = storeGameId,
            ["isInstalled"] = isInstalled,
            ["profileFile"] = "",
            ["name"] = name,
            ["dir"] = dir,
            ["exe"] = bestExe,
            ["exeName"] = exeName,
            ["procName"] = procName,
            ["source"] = source,
            ["engine"] = isInstalled ? "Native" : "Cloud Library",
            ["api"] = isInstalled ? "DirectX/Vulkan" : source,
            ["bitness"] = 64,
            ["hdrStatus"] = "SDR",
            ["hasRenoOrLuma"] = false,
            ["hdrGameKey"] = "",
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
            ["isCoop"] = false,
            ["coopTier"] = "",
            ["coopMode"] = "",
            ["coopVibe"] = "",
            ["nucleusHandler"] = "",
            ["introsSkipped"] = false,
            ["playtimeHours"] = playtimeHours,
            ["lastPlayed"] = lastPlayedTs > 100000 ? DateTimeOffset.FromUnixTimeSeconds(lastPlayedTs).LocalDateTime.ToString("yyyy-MM-dd") : "",
            ["lastPlayedTs"] = lastPlayedTs,
            ["steamLaunchOptions"] = "",
            ["isFavorite"] = false,
            ["achievementsText"] = "",
            ["shelfBeatWeekend"] = false,
            ["shelfCrtArcade"] = false,
            ["shelfCouchCoop"] = false,
            ["shelfController"] = true,
            ["pcgwUrl"] = $"https://www.pcgamingwiki.com/w/index.php?search={Uri.EscapeDataString(name)}"
        };
    }

    private static string FindBestExeFast(string dir)
    {
        try
        {
            var (best, isRepackSetup) = HydraParityService.DetectPrimaryGameExecutable(dir);
            return isRepackSetup ? "" : best;
        }
        catch { return ""; }
    }

    // Standalone Steam Owned Uninstalled Cloud Sync (works without Playnite!)
    public static string DetectLocalSteamId64()
    {
        try
        {
            string[] vdfCandidates =
            {
                Path.Combine(PcProfileManager.Current.SteamRoot, @"config\loginusers.vdf"),
                Path.Combine(UniversalPlatformResolver.ResolveSteamRoot(), @"config\loginusers.vdf")
            };
            foreach (var vdf in vdfCandidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(vdf)) continue;
                string txt = File.ReadAllText(vdf);
                var matches = Regex.Matches(txt, @"""(7656119\d{10})""\s*\{([^}]*)\}");
                string first = "";
                foreach (Match m in matches)
                {
                    string id64 = m.Groups[1].Value;
                    if (string.IsNullOrEmpty(first)) first = id64;
                    if (Regex.IsMatch(m.Groups[2].Value, @"(?i)""MostRecent""\s+""1"""))
                        return id64;
                }
                if (!string.IsNullOrEmpty(first)) return first;
            }
            using var ap = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
            if (ap?.GetValue("ActiveUser") is int au && au > 0)
                return (76561197960265728L + (uint)au).ToString(CultureInfo.InvariantCulture);
            if (long.TryParse(PcProfileManager.Current.ActiveSteamUserId, out long accountId) && accountId > 0)
            {
                if (accountId >= 76561197960265728L)
                    return accountId.ToString(CultureInfo.InvariantCulture);
                return (76561197960265728L + accountId).ToString(CultureInfo.InvariantCulture);
            }
        }
        catch { }
        return "";
    }

    public async Task<object> SyncStandaloneCloudLibrariesAsync(string? steamId64Override = null, string? steamApiKeyOverride = null)
    {
        var settings = GetSettings();
        if (!string.IsNullOrWhiteSpace(steamId64Override)) settings.SteamId64 = steamId64Override.Trim();
        if (steamApiKeyOverride != null) settings.SteamWebApiKey = steamApiKeyOverride.Trim();
        if (string.IsNullOrWhiteSpace(settings.SteamId64))
            settings.SteamId64 = DetectLocalSteamId64();

        var synced = new List<StandaloneCloudGameEntry>();
        string note = "";

        if (!string.IsNullOrWhiteSpace(settings.SteamId64))
        {
            // Method 1: Official Steam IPlayerService API if API key provided
            if (!string.IsNullOrWhiteSpace(settings.SteamWebApiKey))
            {
                try
                {
                    string url = $"https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?key={Uri.EscapeDataString(settings.SteamWebApiKey)}&steamid={Uri.EscapeDataString(settings.SteamId64)}&include_appinfo=1&include_played_free_games=1";
                    string json = await Http.GetStringAsync(url);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("response", out var resp) && resp.TryGetProperty("games", out var gamesArr) && gamesArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var g in gamesArr.EnumerateArray())
                        {
                            string appId = g.TryGetProperty("appid", out var a) ? a.GetRawText() : "";
                            string name = GetStr(g, "name");
                            int mins = g.TryGetProperty("playtime_forever", out var pt) && pt.TryGetInt32(out int m) ? m : 0;
                            long lastTs = g.TryGetProperty("rtime_last_played", out var rt) && rt.TryGetInt64(out long ts) ? ts : 0;
                            if (!string.IsNullOrWhiteSpace(appId) && !string.IsNullOrWhiteSpace(name))
                            {
                                synced.Add(new StandaloneCloudGameEntry
                                {
                                    Id = $"steam_{appId}",
                                    StoreGameId = appId,
                                    SteamAppId = appId,
                                    Name = name,
                                    Source = "Steam",
                                    PlaytimeHours = Math.Round(mins / 60.0, 1),
                                    LastPlayedTs = lastTs
                                });
                            }
                        }
                        note = $"Synced {synced.Count} owned Steam games via Steam Web API!";
                    }
                }
                catch (Exception ex)
                {
                    note = $"Steam Web API error ({ex.Message}); trying public XML profile...";
                }
            }

            // Method 2: Keyless Steam Community XML / RgGames JSON profile fallback
            if (synced.Count == 0)
            {
                try
                {
                    string xmlUrl = $"https://steamcommunity.com/profiles/{Uri.EscapeDataString(settings.SteamId64)}/games?tab=all&xml=1";
                    string xml = await Http.GetStringAsync(xmlUrl);
                    var xdoc = XDocument.Parse(xml);
                    if (xdoc.Descendants("error").FirstOrDefault() is { } errEl)
                    {
                        note = $"Steam profile game details are private ({errEl.Value.Trim()}). Set Steam Privacy -> Game Details to Public or paste a Steam Web API key.";
                    }
                    else
                    {
                        foreach (var gEl in xdoc.Descendants("game"))
                        {
                            string appId = gEl.Element("appID")?.Value?.Trim() ?? "";
                            string name = gEl.Element("name")?.Value?.Trim() ?? "";
                            string hrsStr = gEl.Element("hoursOnRecord")?.Value?.Trim() ?? "0";
                            double.TryParse(hrsStr.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double hrs);
                            if (!string.IsNullOrWhiteSpace(appId) && !string.IsNullOrWhiteSpace(name))
                            {
                                synced.Add(new StandaloneCloudGameEntry
                                {
                                    Id = $"steam_{appId}",
                                    StoreGameId = appId,
                                    SteamAppId = appId,
                                    Name = name,
                                    Source = "Steam",
                                    PlaytimeHours = hrs
                                });
                            }
                        }
                        if (synced.Count > 0)
                            note = $"Synced {synced.Count} owned Steam Cloud games directly from SteamID64 {settings.SteamId64} (zero Playnite needed)!";
                        else
                            note = "Steam profile returned 0 public games (if your Steam Game Details are set to Friends/Private, paste a free Steam Web API Key from steamcommunity.com/dev/apikey).";
                    }
                }
                catch (Exception ex)
                {
                    note = $"Could not reach Steam Community ({ex.Message}).";
                }
            }
        }
        else
        {
            note = "No local Steam login detected — enter your 17-digit SteamID64 to sync uninstalled Steam Cloud games.";
        }

        // Method 3: Zero-Click 100% Offline Local Steam Binary VDF Fallback & Enrichment (works even when Steam profile is Private or PC is offline!)
        try
        {
            var offlineCards = ScanSteamOwnedCloudOffline(forceReload: true);
            if (synced.Count == 0 && offlineCards.Count > 0)
            {
                foreach (var oc in offlineCards)
                {
                    string appId = oc["steamAppId"]?.GetValue<string>() ?? "";
                    string nm = oc["name"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(nm)) continue;
                    synced.Add(new StandaloneCloudGameEntry
                    {
                        Id = $"steam_{appId}",
                        StoreGameId = appId,
                        SteamAppId = appId,
                        Name = nm,
                        Source = "Steam",
                        PlaytimeHours = oc["playtimeHours"]?.GetValue<double>() ?? 0,
                        LastPlayedTs = oc["lastPlayedTs"]?.GetValue<long>() ?? 0
                    });
                }
                note = $"Discovered {synced.Count} owned Steam games 100% offline from local Steam license & appinfo caches (works with Private profiles & zero Playnite)!";
            }
            else if (synced.Count > 0 && offlineCards.Count > 0)
            {
                var byApp = synced.ToDictionary(x => x.SteamAppId, StringComparer.OrdinalIgnoreCase);
                int addedOffline = 0;
                foreach (var oc in offlineCards)
                {
                    string appId = oc["steamAppId"]?.GetValue<string>() ?? "";
                    string nm = oc["name"]?.GetValue<string>() ?? "";
                    if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(nm)) continue;
                    double offHrs = oc["playtimeHours"]?.GetValue<double>() ?? 0;
                    long offTs = oc["lastPlayedTs"]?.GetValue<long>() ?? 0;
                    if (byApp.TryGetValue(appId, out var ex))
                    {
                        if (offHrs > ex.PlaytimeHours) ex.PlaytimeHours = offHrs;
                        if (offTs > ex.LastPlayedTs) ex.LastPlayedTs = offTs;
                    }
                    else
                    {
                        var entry = new StandaloneCloudGameEntry
                        {
                            Id = $"steam_{appId}",
                            StoreGameId = appId,
                            SteamAppId = appId,
                            Name = nm,
                            Source = "Steam",
                            PlaytimeHours = offHrs,
                            LastPlayedTs = offTs
                        };
                        synced.Add(entry);
                        byApp[appId] = entry;
                        addedOffline++;
                    }
                }
                if (addedOffline > 0)
                    note += $" (+{addedOffline} extra owned local/family Steam games merged offline)";
            }
        }
        catch { }

        lock (_lock)
        {
            if (synced.Count > 0)
            {
                _cloudGames = synced;
                SaveStandaloneCloudGamesLocked();
                settings.LastSteamCloudSyncAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                settings.LastSteamCloudCount = synced.Count;
            }
            _settings = settings;
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings, UccJson.Indented), new UTF8Encoding(false));
        }

        _cachedNativeStoreGames = null;
        InvalidateAllGameCaches();
        return new
        {
            ok = synced.Count > 0,
            syncedCount = synced.Count,
            cachedCloudCount = GetStandaloneCloudGames().Count,
            steamId64 = settings.SteamId64,
            message = note
        };
    }

    public async Task EnsureFirstBootBackgroundCloudSyncAsync()
    {
        try
        {
            // Quietly populate Legendary CLI metadata if Legendary is logged in on a fresh PC with an empty metadata folder
            string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] legBases =
            {
                Path.Combine(userHome, @".config\legendary"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"heroic\legendaryConfig\legendary")
            };
            foreach (var lb in legBases)
            {
                if (!File.Exists(Path.Combine(lb, "user.json"))) continue;
                string metaDir = Path.Combine(lb, "metadata");
                bool hasMeta = Directory.Exists(metaDir) && Directory.EnumerateFiles(metaDir, "*.json").Any();
                if (!hasMeta)
                {
                    string legExe = ResolveLegendaryCliPath();
                    if (!string.IsNullOrEmpty(legExe))
                    {
                        try
                        {
                            using var p = Process.Start(new ProcessStartInfo
                            {
                                FileName = legExe,
                                Arguments = "list --json",
                                UseShellExecute = false,
                                CreateNoWindow = true,
                                RedirectStandardOutput = true,
                                RedirectStandardError = true
                            });
                            if (p != null)
                            {
                                _ = p.StandardOutput.ReadToEndAsync();
                                _ = p.StandardError.ReadToEndAsync();
                                await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
                                _cachedNativeStoreGames = null;
                                InvalidateAllGameCaches();
                            }
                        }
                        catch { }
                    }
                    break;
                }
            }

            // Quiet first-boot Steam sync so even mobile-purchased games not yet seen by Steam Desktop appear automatically
            if (GetStandaloneCloudGames().Count == 0 && !string.IsNullOrWhiteSpace(DetectLocalSteamId64()))
            {
                await SyncStandaloneCloudLibrariesAsync();
            }
        }
        catch { }
    }

    public static string ResolveHeroicBundledCli(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return "";
        try
        {
            string leaf = Path.GetFileName(toolName.Trim());
            string exeName = leaf.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? leaf : leaf + ".exe";

            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string? uninstRoot = UniversalPlatformResolver.FindViaUninstallRegistry("Heroic");

            var heroicRoots = new[]
            {
                Path.Combine(localApp, @"Programs\heroic"),
                Path.Combine(localApp, "Heroic"),
                Path.Combine(progFiles, "Heroic"),
                Path.Combine(progFilesX86, "Heroic"),
                uninstRoot ?? ""
            };

            foreach (var root in heroicRoots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string win32 = Path.Combine(root, @"resources\app.asar.unpacked\build\bin\win32", exeName);
                if (File.Exists(win32)) return win32;
                string x64Win32 = Path.Combine(root, @"resources\app.asar.unpacked\build\bin\x64\win32", exeName);
                if (File.Exists(x64Win32)) return x64Win32;
            }

            string[] portableAndPath =
            {
                Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tools", exeName),
                Path.Combine(ProcessRunner.GameToolsDir, "tools", exeName),
                Path.Combine(ProcessRunner.GameToolsDir, Path.GetFileNameWithoutExtension(exeName), exeName),
                UniversalPlatformResolver.FindViaPackageManagersAndPath(exeName) ?? ""
            };
            foreach (var cand in portableAndPath)
            {
                if (!string.IsNullOrWhiteSpace(cand) && File.Exists(cand))
                    return cand;
            }
        }
        catch { }
        return "";
    }

    public static string ResolveLegendaryCliPath()
    {
        try
        {
            string[] candidates =
            {
                Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\tools\legendary.exe"),
                Path.Combine(ProcessRunner.GameToolsDir, @"legendary\legendary.exe"),
                Path.Combine(ProcessRunner.GameToolsDir, @"Tools\legendary.exe"),
                ResolveHeroicBundledCli("legendary"),
                UniversalPlatformResolver.ResolveToolExe("heroic-legendary")
            };
            foreach (var c in candidates)
                if (!string.IsNullOrWhiteSpace(c) && File.Exists(c)) return c;
        }
        catch { }
        return "";
    }

    // =========================================================================
    // 2B. ZERO-CLICK OFFLINE CLOUD PARSERS (STEAM BINARY VDF, EPIC, HEROIC, EA)
    // =========================================================================
    public sealed record OfflineSteamAppInfo(
        uint AppId,
        string Name,
        string Type,
        string Developer = "",
        int ReleaseYear = 0,
        int MetacriticScore = 0);

    public sealed record OfflineStoreCloudGame(
        string AppName,
        string Title,
        string Source,
        bool IsInstalled = false,
        string InstallDir = "",
        string ExePath = "",
        string Developer = "",
        string CoverUrl = "",
        string HeroUrl = "");

    private sealed class OfflineSteamCacheEnvelope
    {
        public string Signature { get; set; } = "";
        public List<OfflineSteamAppInfo> Apps { get; set; } = new();
    }

    private static bool IsNonGameStoreUtilityTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return true;
        string t = title.Trim();
        return t.Contains("Unreal Engine", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Steamworks Common Redistributables", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("Proton ", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)
            || t.EndsWith(" Dedicated Server", StringComparison.OrdinalIgnoreCase)
            || t.EndsWith(" Authoring Tools", StringComparison.OrdinalIgnoreCase)
            || t.EndsWith(" SDK", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsRealPlayableSteamApp(OfflineSteamAppInfo info)
    {
        if (info.AppId is 0 or 228980 or 250820) return false;
        if (!info.Type.Equals("game", StringComparison.OrdinalIgnoreCase)) return false;
        return !IsNonGameStoreUtilityTitle(info.Name);
    }

    public List<JsonObject> ScanSteamOwnedCloudOffline(bool forceReload = false, string? steamRootOverride = null)
    {
        var results = new List<JsonObject>();
        try
        {
            string steamRoot = !string.IsNullOrWhiteSpace(steamRootOverride)
                ? steamRootOverride
                : PcProfileManager.PortableIsolatedMode ? PcProfileManager.Current.SteamRoot
                : UniversalPlatformResolver.ResolveSteamRoot(PcProfileManager.Current.SteamRoot);
            if (!Directory.Exists(steamRoot)) return results;

            // Collect installed Steam AppIDs from steamapps/libraryfolders.vdf + appmanifest_*.acf so we only emit uninstalled Cloud titles here
            var installedAppIds = CollectInstalledSteamAppIdsFast(steamRoot);
            var userStats = ParseSteamOfflineUserStats(steamRoot);
            var resolvedApps = LoadOrParseOfflineSteamApps(steamRoot, userStats.Keys, forceReload, useDiskCache: string.IsNullOrWhiteSpace(steamRootOverride));

            foreach (var kv in resolvedApps)
            {
                var info = kv.Value;
                if (!IsRealPlayableSteamApp(info)) continue;
                string appIdStr = info.AppId.ToString(CultureInfo.InvariantCulture);
                if (installedAppIds.Contains(appIdStr)) continue;

                userStats.TryGetValue(info.AppId, out var st);
                double hrs = st.PlaytimeMinutes > 0 ? Math.Round(st.PlaytimeMinutes / 60.0, 1) : 0;
                var card = BuildStandardGameCard(
                    id: $"steam_{appIdStr}",
                    name: info.Name,
                    source: "Steam",
                    isInstalled: false,
                    dir: "",
                    exe: "",
                    storeGameId: appIdStr,
                    steamAppId: appIdStr,
                    playtimeHours: hrs,
                    lastPlayedTs: st.LastPlayedUnix);
                if (!string.IsNullOrWhiteSpace(info.Developer)) card["snapshotDeveloper"] = info.Developer;
                if (info.ReleaseYear > 1970) card["releaseYear"] = info.ReleaseYear;
                if (info.MetacriticScore > 0) card["criticScore"] = info.MetacriticScore;
                if (st.IsFavorite) card["isFavorite"] = true;
                if (st.IsHidden) card["isHidden"] = true;
                results.Add(card);
            }
        }
        catch { }
        return results;
    }

    private static HashSet<string> CollectInstalledSteamAppIdsFast(string steamRoot)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var steamAppsDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string rootApps = Path.Combine(steamRoot, "steamapps");
        if (Directory.Exists(rootApps)) steamAppsDirs.Add(rootApps);

        string libVdf = Path.Combine(rootApps, "libraryfolders.vdf");
        if (File.Exists(libVdf))
        {
            try
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(libVdf), @"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase))
                {
                    string p = Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps");
                    if (Directory.Exists(p)) steamAppsDirs.Add(p);
                }
            }
            catch { }
        }

        foreach (var dir in steamAppsDirs)
        {
            try
            {
                foreach (var acf in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
                {
                    string leaf = Path.GetFileNameWithoutExtension(acf);
                    int idx = leaf.IndexOf('_');
                    if (idx > 0 && idx + 1 < leaf.Length)
                    {
                        string appId = leaf[(idx + 1)..];
                        if (appId.All(char.IsDigit)) set.Add(appId);
                    }
                }
            }
            catch { }
        }
        return set;
    }

    private Dictionary<uint, OfflineSteamAppInfo> LoadOrParseOfflineSteamApps(
        string steamRoot,
        IEnumerable<uint> extraUserAppIds,
        bool forceReload,
        bool useDiskCache)
    {
        string pkgPath = Path.Combine(steamRoot, @"appcache\packageinfo.vdf");
        string shardDir = Path.Combine(steamRoot, @"appcache\appinfo");
        string monoPath = Path.Combine(steamRoot, @"appcache\appinfo.vdf");

        var pkgFi = new FileInfo(pkgPath);
        var monoFi = new FileInfo(monoPath);
        int shardCount = Directory.Exists(shardDir) ? Directory.GetFiles(shardDir, "appinfo_*.vdf").Length : 0;
        string sig = $"{(pkgFi.Exists ? $"{pkgFi.Length}:{pkgFi.LastWriteTimeUtc.Ticks}" : "nopkg")}|shards:{shardCount}|{(monoFi.Exists ? $"{monoFi.Length}:{monoFi.LastWriteTimeUtc.Ticks}" : "nomono")}";

        if (!forceReload && _cachedOfflineSteamApps != null && _cachedOfflineSteamSig == sig)
            return _cachedOfflineSteamApps;

        string diskCachePath = Path.Combine(_ccDir, "steam-offline-appinfo-cache.json");
        if (!forceReload && useDiskCache && File.Exists(diskCachePath))
        {
            try
            {
                var env = JsonSerializer.Deserialize<OfflineSteamCacheEnvelope>(File.ReadAllText(diskCachePath));
                if (env != null && env.Signature == sig && env.Apps.Count > 0)
                {
                    var loaded = env.Apps.ToDictionary(x => x.AppId);
                    _cachedOfflineSteamApps = loaded;
                    _cachedOfflineSteamSig = sig;
                    return loaded;
                }
            }
            catch { }
        }

        var targetIds = new HashSet<uint>(extraUserAppIds);
        if (pkgFi.Exists)
        {
            try
            {
                foreach (uint id in ParseSteamPackageInfoBinaryVdf(File.ReadAllBytes(pkgPath)))
                    targetIds.Add(id);
            }
            catch { }
        }

        var resolved = new Dictionary<uint, OfflineSteamAppInfo>();
        if (targetIds.Count > 0)
        {
            if (Directory.Exists(shardDir))
            {
                foreach (var shardFile in Directory.EnumerateFiles(shardDir, "appinfo_*.vdf"))
                {
                    try
                    {
                        foreach (var kv in ParseSteamAppInfoBinaryVdf(File.ReadAllBytes(shardFile), targetIds))
                            resolved[kv.Key] = kv.Value;
                    }
                    catch { }
                }
            }
            if (monoFi.Exists)
            {
                try
                {
                    foreach (var kv in ParseSteamAppInfoBinaryVdf(File.ReadAllBytes(monoPath), targetIds))
                        resolved.TryAdd(kv.Key, kv.Value);
                }
                catch { }
            }
        }

        _cachedOfflineSteamApps = resolved;
        _cachedOfflineSteamSig = sig;
        if (useDiskCache && resolved.Count > 0)
        {
            try
            {
                var env = new OfflineSteamCacheEnvelope { Signature = sig, Apps = resolved.Values.ToList() };
                File.WriteAllText(diskCachePath, JsonSerializer.Serialize(env), new UTF8Encoding(false));
            }
            catch { }
        }
        return resolved;
    }

    public static Dictionary<uint, (int PlaytimeMinutes, long LastPlayedUnix, bool IsHidden, bool IsFavorite)> ParseSteamOfflineUserStats(string steamRoot)
    {
        var stats = new Dictionary<uint, (int PlaytimeMinutes, long LastPlayedUnix, bool IsHidden, bool IsFavorite)>();
        string udRoot = Path.Combine(steamRoot, "userdata");
        if (!Directory.Exists(udRoot)) return stats;

        foreach (var userDir in Directory.EnumerateDirectories(udRoot))
        {
            string leaf = Path.GetFileName(userDir);
            if (leaf == "0") continue;

            string lcPath = Path.Combine(userDir, @"config\localconfig.vdf");
            if (File.Exists(lcPath))
            {
                try
                {
                    string[] lines = File.ReadAllLines(lcPath);
                    bool inApps = false;
                    int appsDepth = 0, depth = 0, appDepth = 0, playMin = 0;
                    long lastPlayed = 0;
                    uint curApp = 0;
                    foreach (var raw in lines)
                    {
                        string line = raw.Trim();
                        if (line.Length == 0) continue;
                        if (line == "{") { depth++; continue; }
                        if (line == "}")
                        {
                            if (curApp != 0 && depth == appDepth)
                            {
                                stats.TryGetValue(curApp, out var prev);
                                stats[curApp] = (Math.Max(prev.PlaytimeMinutes, playMin), Math.Max(prev.LastPlayedUnix, lastPlayed), prev.IsHidden, prev.IsFavorite);
                                curApp = 0;
                            }
                            if (inApps && depth == appsDepth) inApps = false;
                            depth--;
                            continue;
                        }
                        if (!inApps && line.Equals("\"apps\"", StringComparison.OrdinalIgnoreCase))
                        {
                            inApps = true;
                            appsDepth = depth + 1;
                            continue;
                        }
                        if (!inApps) continue;
                        if (depth == appsDepth && line.Length > 2 && line[0] == '"' && line[^1] == '"')
                        {
                            if (uint.TryParse(line.AsSpan(1, line.Length - 2), out uint parsedApp) && parsedApp > 0)
                            {
                                curApp = parsedApp;
                                appDepth = depth + 1;
                                playMin = 0;
                                lastPlayed = 0;
                            }
                            continue;
                        }
                        if (curApp != 0 && depth == appDepth)
                        {
                            if (line.StartsWith("\"Playtime\"", StringComparison.OrdinalIgnoreCase))
                            {
                                int q2 = line.LastIndexOf('"');
                                int q1 = q2 > 10 ? line.LastIndexOf('"', q2 - 1) : -1;
                                if (q1 > 0) int.TryParse(line.AsSpan(q1 + 1, q2 - q1 - 1), out playMin);
                            }
                            else if (line.StartsWith("\"LastPlayed\"", StringComparison.OrdinalIgnoreCase))
                            {
                                int q2 = line.LastIndexOf('"');
                                int q1 = q2 > 12 ? line.LastIndexOf('"', q2 - 1) : -1;
                                if (q1 > 0) long.TryParse(line.AsSpan(q1 + 1, q2 - q1 - 1), out lastPlayed);
                            }
                        }
                    }
                }
                catch { }
            }

            string scPath = Path.Combine(userDir, @"7\remote\sharedconfig.vdf");
            if (File.Exists(scPath))
            {
                try
                {
                    string[] lines = File.ReadAllLines(scPath);
                    bool inApps = false;
                    int appsDepth = 0, depth = 0, appDepth = 0;
                    uint curApp = 0;
                    bool isHidden = false, isFav = false;
                    foreach (var raw in lines)
                    {
                        string line = raw.Trim();
                        if (line.Length == 0) continue;
                        if (line == "{") { depth++; continue; }
                        if (line == "}")
                        {
                            if (curApp != 0 && depth == appDepth)
                            {
                                if (isHidden || isFav)
                                {
                                    stats.TryGetValue(curApp, out var prev);
                                    stats[curApp] = (prev.PlaytimeMinutes, prev.LastPlayedUnix, prev.IsHidden || isHidden, prev.IsFavorite || isFav);
                                }
                                curApp = 0;
                            }
                            if (inApps && depth == appsDepth) inApps = false;
                            depth--;
                            continue;
                        }
                        if (!inApps && line.Equals("\"apps\"", StringComparison.OrdinalIgnoreCase))
                        {
                            inApps = true;
                            appsDepth = depth + 1;
                            continue;
                        }
                        if (!inApps) continue;
                        if (depth == appsDepth && line.Length > 2 && line[0] == '"' && line[^1] == '"')
                        {
                            if (uint.TryParse(line.AsSpan(1, line.Length - 2), out uint parsedApp) && parsedApp > 0)
                            {
                                curApp = parsedApp;
                                appDepth = depth + 1;
                                isHidden = false;
                                isFav = false;
                            }
                            continue;
                        }
                        if (curApp != 0 && depth >= appDepth)
                        {
                            if (line.Contains("\"Hidden\"", StringComparison.OrdinalIgnoreCase) && line.EndsWith("\"1\"", StringComparison.Ordinal))
                                isHidden = true;
                            else if (line.EndsWith("\"favorite\"", StringComparison.OrdinalIgnoreCase))
                                isFav = true;
                        }
                    }
                }
                catch { }
            }
        }
        return stats;
    }

    public static HashSet<uint> ParseSteamPackageInfoBinaryVdf(ReadOnlySpan<byte> buf)
    {
        var ownedAppIds = new HashSet<uint>();
        if (buf.Length < 12) return ownedAppIds;

        uint magic = BitConverter.ToUInt32(buf);
        // 0x06565528 = v28 (20B SHA1 + 4B changeNumber + 8B picsToken = 32B header)
        // 0x06565527 = v27 (20B SHA1 + 4B changeNumber = 24B header)
        int entryMetaBytes = magic switch
        {
            0x06565528u => 32,
            0x06565527u => 24,
            _ => -1
        };
        if (entryMetaBytes < 0) return ownedAppIds;

        int pos = 8; // magic (4) + universe (4)
        while (pos + 4 <= buf.Length)
        {
            uint pkgId = BitConverter.ToUInt32(buf.Slice(pos, 4));
            pos += 4;
            if (pkgId == 0xFFFFFFFFu) break;
            if (pos + entryMetaBytes > buf.Length) break;
            pos += entryMetaBytes;

            var pkgApps = new List<uint>();
            int pkgStatus = 0;
            if (!WalkPackageBinaryVdf(buf, ref pos, buf.Length, depth: 0, inAppIds: false, pkgApps, ref pkgStatus))
                break;

            // pkgId == 0 is anonymous base package; status > 0 means revoked/expired temporary package
            if (pkgId != 0 && pkgStatus <= 0)
            {
                foreach (uint appId in pkgApps)
                    if (appId > 0) ownedAppIds.Add(appId);
            }
        }
        return ownedAppIds;
    }

    private static bool WalkPackageBinaryVdf(
        ReadOnlySpan<byte> buf,
        ref int pos,
        int end,
        int depth,
        bool inAppIds,
        List<uint> appIds,
        ref int pkgStatus)
    {
        if (depth > 32) return false;
        while (pos < end)
        {
            byte t = buf[pos++];
            if (t is 0x08 or 0x0B) return true;
            string key = ReadNullTermUtf8(buf, ref pos, end);
            switch (t)
            {
                case 0x00:
                    bool childInApps = inAppIds || key.Equals("appids", StringComparison.OrdinalIgnoreCase);
                    if (!WalkPackageBinaryVdf(buf, ref pos, end, depth + 1, childInApps, appIds, ref pkgStatus))
                        return false;
                    break;
                case 0x01:
                    _ = ReadNullTermUtf8(buf, ref pos, end);
                    break;
                case 0x02:
                    if (pos + 4 > end) return false;
                    int iv = BitConverter.ToInt32(buf.Slice(pos, 4));
                    pos += 4;
                    if (inAppIds && iv > 0) appIds.Add((uint)iv);
                    else if (depth <= 1 && key.Equals("status", StringComparison.OrdinalIgnoreCase)) pkgStatus = iv;
                    break;
                case 0x03:
                case 0x04:
                case 0x06:
                    if (pos + 4 > end) return false;
                    pos += 4;
                    break;
                case 0x05:
                    SkipNullTermUtf16(buf, ref pos, end);
                    break;
                case 0x07:
                case 0x0A:
                    if (pos + 8 > end) return false;
                    pos += 8;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    public static Dictionary<uint, OfflineSteamAppInfo> ParseSteamAppInfoBinaryVdf(
        ReadOnlySpan<byte> buf,
        IReadOnlySet<uint>? filterAppIds = null)
    {
        var map = new Dictionary<uint, OfflineSteamAppInfo>();
        if (buf.Length < 16) return map;

        uint magic = BitConverter.ToUInt32(buf);

        // Case 1: Modern Steam 2025/2026 Sharded appinfo_00.vdf..appinfo_ff.vdf (0x0756442A)
        if (magic == 0x0756442Au)
        {
            if (buf.Length < 44) return map;
            uint entryCount = BitConverter.ToUInt32(buf.Slice(16, 4));
            uint dirBytes = BitConverter.ToUInt32(buf.Slice(20, 4));
            uint strCount = BitConverter.ToUInt32(buf.Slice(24, 4));
            uint strBytes = BitConverter.ToUInt32(buf.Slice(28, 4));
            if (entryCount == 0 || dirBytes < entryCount * 12) return map;

            int stride = (int)(dirBytes / entryCount);
            long strStartL = 44L + dirBytes;
            long payStartL = strStartL + strBytes;
            if (payStartL > buf.Length) return map;
            int strStart = (int)strStartL;
            int payStart = (int)payStartL;

            string[]? strings = null;
            for (int i = 0; i < entryCount; i++)
            {
                int dOff = 44 + (i * stride);
                if (dOff + 12 > strStart) break;
                uint appId = BitConverter.ToUInt32(buf.Slice(dOff, 4));
                if (appId == 0 || (filterAppIds != null && !filterAppIds.Contains(appId)))
                    continue;

                uint relOff = BitConverter.ToUInt32(buf.Slice(dOff + 4, 4));
                uint dataLen = BitConverter.ToUInt32(buf.Slice(dOff + 8, 4));
                long entryStartL = payStartL + relOff + 20L; // skip 20-byte SHA1 prefix
                long entryEndL = payStartL + relOff + dataLen;
                if (dataLen <= 20 || entryStartL >= buf.Length || entryEndL > buf.Length)
                    continue;

                strings ??= DecodeStringTable(buf, strStart, strStart + (int)strBytes, (int)strCount);
                int vp = (int)entryStartL;
                var parsed = ParseSingleAppCommonTree(buf, ref vp, (int)entryEndL, appId, strings);
                if (parsed != null && !string.IsNullOrWhiteSpace(parsed.Name))
                    map[appId] = parsed;
            }
            return map;
        }

        // Case 2: Legacy Monolithic appinfo.vdf (v29 = 0x07564429 with int64 stringTableOffset at off=8; v28/v27 = 0x07564428 / 0x07564427 inline keys)
        if (magic is 0x07564429u or 0x07564428u or 0x07564427u)
        {
            string[]? strings = null;
            int pos = 8;
            if (magic == 0x07564429u)
            {
                long stOff = BitConverter.ToInt64(buf.Slice(8, 8));
                pos = 16;
                if (stOff <= 16 || stOff + 4 > buf.Length) return map;
                int stPos = (int)stOff;
                uint stCount = BitConverter.ToUInt32(buf.Slice(stPos, 4));
                strings = DecodeStringTable(buf, stPos + 4, buf.Length, (int)Math.Min(stCount, 2_000_000u));
            }

            // Monolithic entry header after size: infoState(4) + lastUpdated(4) + picsToken(8) + sha1(20) + changeNum(4) [+ binSha1(20) in v28/v29]
            int postSizeSkip = magic == 0x07564427u ? 40 : 60;
            while (pos + 8 <= buf.Length)
            {
                uint appId = BitConverter.ToUInt32(buf.Slice(pos, 4));
                pos += 4;
                if (appId == 0) break;
                uint size = BitConverter.ToUInt32(buf.Slice(pos, 4));
                pos += 4;
                long nextEntryL = (long)pos + size;
                if (size < postSizeSkip || nextEntryL > buf.Length) break;

                if (filterAppIds == null || filterAppIds.Contains(appId))
                {
                    int vp = pos + postSizeSkip;
                    var parsed = ParseSingleAppCommonTree(buf, ref vp, (int)nextEntryL, appId, strings);
                    if (parsed != null && !string.IsNullOrWhiteSpace(parsed.Name))
                        map[appId] = parsed;
                }
                pos = (int)nextEntryL;
            }
        }

        return map;
    }

    private static string[] DecodeStringTable(ReadOnlySpan<byte> buf, int start, int end, int count)
    {
        if (count <= 0 || start >= end) return Array.Empty<string>();
        var arr = new string[count];
        int p = start;
        for (int i = 0; i < count && p < end; i++)
            arr[i] = ReadNullTermUtf8(buf, ref p, end);
        return arr;
    }

    private sealed class MutableAppCommonFields
    {
        public string Name = "";
        public string Type = "";
        public string Developer = "";
        public int ReleaseYear;
        public int MetacriticScore;
        public bool CommonFinished;
    }

    private static OfflineSteamAppInfo? ParseSingleAppCommonTree(
        ReadOnlySpan<byte> buf,
        ref int pos,
        int end,
        uint appId,
        string[]? strings)
    {
        var acc = new MutableAppCommonFields();
        WalkAppCommonNode(buf, ref pos, end, depth: 0, isDirectCommon: false, inAssocEntry: false, strings, acc);
        if (string.IsNullOrWhiteSpace(acc.Name)) return null;
        return new OfflineSteamAppInfo(appId, acc.Name, acc.Type, acc.Developer, acc.ReleaseYear, acc.MetacriticScore);
    }

    private static bool WalkAppCommonNode(
        ReadOnlySpan<byte> buf,
        ref int pos,
        int end,
        int depth,
        bool isDirectCommon,
        bool inAssocEntry,
        string[]? strings,
        MutableAppCommonFields acc)
    {
        if (depth > 32) return false;
        string assocType = "";
        string assocName = "";

        while (pos < end && !acc.CommonFinished)
        {
            byte t = buf[pos++];
            if (t is 0x08 or 0x0B)
            {
                if (inAssocEntry && string.IsNullOrEmpty(acc.Developer) &&
                    assocType.Equals("developer", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(assocName))
                {
                    acc.Developer = assocName;
                }
                if (isDirectCommon)
                    acc.CommonFinished = true;
                return true;
            }

            string key;
            if (strings != null)
            {
                if (pos + 4 > end) return false;
                int ki = BitConverter.ToInt32(buf.Slice(pos, 4));
                pos += 4;
                key = (uint)ki < (uint)strings.Length ? (strings[ki] ?? "") : "";
            }
            else
            {
                key = ReadNullTermUtf8(buf, ref pos, end);
            }

            switch (t)
            {
                case 0x00:
                {
                    bool childDirectCommon = !isDirectCommon && depth <= 1 && key.Equals("common", StringComparison.OrdinalIgnoreCase);
                    bool childAssocContainer = isDirectCommon && key.Equals("associations", StringComparison.OrdinalIgnoreCase);
                    if (childAssocContainer)
                    {
                        if (!WalkAssociationsMap(buf, ref pos, end, depth + 1, strings, acc))
                            return false;
                    }
                    else
                    {
                        if (!WalkAppCommonNode(buf, ref pos, end, depth + 1, childDirectCommon, false, strings, acc))
                            return false;
                    }
                    break;
                }
                case 0x01:
                {
                    string sv = ReadNullTermUtf8(buf, ref pos, end);
                    if (isDirectCommon)
                    {
                        if (key.Equals("name", StringComparison.OrdinalIgnoreCase))
                            acc.Name = sv;
                        else if (key.Equals("type", StringComparison.OrdinalIgnoreCase))
                            acc.Type = sv;
                        else if (acc.MetacriticScore == 0 && key.Equals("metacritic_score", StringComparison.OrdinalIgnoreCase) && int.TryParse(sv, out int mc) && mc is > 0 and <= 100)
                            acc.MetacriticScore = mc;
                        else if (acc.ReleaseYear == 0 && (key.Equals("steam_release_date", StringComparison.OrdinalIgnoreCase) || key.Equals("original_release_date", StringComparison.OrdinalIgnoreCase))
                                 && long.TryParse(sv, out long relUnix) && relUnix > 60_000_000)
                        {
                            try { acc.ReleaseYear = DateTimeOffset.FromUnixTimeSeconds(relUnix).UtcDateTime.Year; } catch { }
                        }
                    }
                    else if (inAssocEntry)
                    {
                        if (key.Equals("type", StringComparison.OrdinalIgnoreCase)) assocType = sv;
                        else if (key.Equals("name", StringComparison.OrdinalIgnoreCase)) assocName = sv;
                    }
                    break;
                }
                case 0x02:
                {
                    if (pos + 4 > end) return false;
                    int iv = BitConverter.ToInt32(buf.Slice(pos, 4));
                    pos += 4;
                    if (isDirectCommon)
                    {
                        if (key.Equals("metacritic_score", StringComparison.OrdinalIgnoreCase) && iv is > 0 and <= 100)
                            acc.MetacriticScore = iv;
                        else if (acc.ReleaseYear == 0 && (key.Equals("steam_release_date", StringComparison.OrdinalIgnoreCase) || key.Equals("original_release_date", StringComparison.OrdinalIgnoreCase)) && iv > 60_000_000)
                        {
                            try { acc.ReleaseYear = DateTimeOffset.FromUnixTimeSeconds(iv).UtcDateTime.Year; } catch { }
                        }
                    }
                    break;
                }
                case 0x03:
                case 0x04:
                case 0x06:
                    if (pos + 4 > end) return false;
                    pos += 4;
                    break;
                case 0x05:
                    SkipNullTermUtf16(buf, ref pos, end);
                    break;
                case 0x07:
                case 0x0A:
                    if (pos + 8 > end) return false;
                    pos += 8;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    private static bool WalkAssociationsMap(
        ReadOnlySpan<byte> buf,
        ref int pos,
        int end,
        int depth,
        string[]? strings,
        MutableAppCommonFields acc)
    {
        if (depth > 32) return false;
        while (pos < end)
        {
            byte t = buf[pos++];
            if (t is 0x08 or 0x0B) return true;
            if (strings != null)
            {
                if (pos + 4 > end) return false;
                pos += 4;
            }
            else
            {
                _ = ReadNullTermUtf8(buf, ref pos, end);
            }

            if (t == 0x00)
            {
                if (!WalkAppCommonNode(buf, ref pos, end, depth + 1, isDirectCommon: false, inAssocEntry: true, strings, acc))
                    return false;
            }
            else
            {
                if (!SkipSingleBinaryVdfValue(t, buf, ref pos, end))
                    return false;
            }
        }
        return true;
    }

    private static bool SkipSingleBinaryVdfValue(byte t, ReadOnlySpan<byte> buf, ref int pos, int end)
    {
        switch (t)
        {
            case 0x01: _ = ReadNullTermUtf8(buf, ref pos, end); return true;
            case 0x02:
            case 0x03:
            case 0x04:
            case 0x06:
                if (pos + 4 > end) return false;
                pos += 4;
                return true;
            case 0x05: SkipNullTermUtf16(buf, ref pos, end); return true;
            case 0x07:
            case 0x0A:
                if (pos + 8 > end) return false;
                pos += 8;
                return true;
            default:
                return false;
        }
    }

    private static string ReadNullTermUtf8(ReadOnlySpan<byte> buf, ref int pos, int end)
    {
        int start = pos;
        while (pos < end && buf[pos] != 0) pos++;
        string s = pos > start ? Encoding.UTF8.GetString(buf.Slice(start, pos - start)) : "";
        if (pos < end) pos++;
        return s;
    }

    private static void SkipNullTermUtf16(ReadOnlySpan<byte> buf, ref int pos, int end)
    {
        while (pos + 1 < end)
        {
            bool zero = buf[pos] == 0 && buf[pos + 1] == 0;
            pos += 2;
            if (zero) return;
        }
        pos = end;
    }

    public static List<OfflineStoreCloudGame> ParseEpicCatCacheBin(string filePath)
    {
        var list = new List<OfflineStoreCloudGame>();
        if (!File.Exists(filePath)) return list;
        try
        {
            string rawText = File.ReadAllText(filePath).Trim().TrimEnd('\0');
            if (string.IsNullOrWhiteSpace(rawText)) return list;
            byte[] jsonBytes = rawText.StartsWith('[')
                ? Encoding.UTF8.GetBytes(rawText)
                : Convert.FromBase64String(rawText);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var parsed = TryExtractEpicCatalogElement(item, fallbackAppName: "");
                if (parsed != null && seen.Add(parsed.AppName))
                    list.Add(parsed);
            }
        }
        catch { }
        return list;
    }

    public static List<OfflineStoreCloudGame> ParseLegendaryMetadataDir(string metadataDir)
    {
        var list = new List<OfflineStoreCloudGame>();
        if (!Directory.Exists(metadataDir)) return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var jf in Directory.EnumerateFiles(metadataDir, "*.json"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(jf));
                    var root = doc.RootElement;
                    string appName = GetStr(root, "app_name");
                    string topTitle = GetStr(root, "app_title");
                    JsonElement meta = root.TryGetProperty("metadata", out var mEl) && mEl.ValueKind == JsonValueKind.Object ? mEl : root;
                    var parsed = TryExtractEpicCatalogElement(meta, appName, topTitle);
                    if (parsed != null && seen.Add(parsed.AppName))
                        list.Add(parsed);
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    private static OfflineStoreCloudGame? TryExtractEpicCatalogElement(JsonElement el, string fallbackAppName, string fallbackTitle = "")
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        // Skip DLCs that point to a parent mainGameItem
        if (el.TryGetProperty("mainGameItem", out var mgi) && mgi.ValueKind == JsonValueKind.Object)
            return null;

        bool hasGamesCat = false;
        if (el.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in cats.EnumerateArray())
            {
                string p = GetStr(c, "path");
                if (p.Equals("engines", StringComparison.OrdinalIgnoreCase)
                    || p.Equals("plugins", StringComparison.OrdinalIgnoreCase)
                    || p.Equals("mods", StringComparison.OrdinalIgnoreCase)
                    || p.Equals("addons", StringComparison.OrdinalIgnoreCase)
                    || p.Equals("digitalextras", StringComparison.OrdinalIgnoreCase)
                    || p.StartsWith("assets", StringComparison.OrdinalIgnoreCase))
                    return null;
                if (p.Equals("games", StringComparison.OrdinalIgnoreCase) || p.StartsWith("games/", StringComparison.OrdinalIgnoreCase))
                    hasGamesCat = true;
            }
            if (!hasGamesCat) return null;
        }

        string title = !string.IsNullOrWhiteSpace(fallbackTitle) ? fallbackTitle : GetStr(el, "title");
        if (string.IsNullOrWhiteSpace(title)) title = GetStr(el, "displayName");
        if (string.IsNullOrWhiteSpace(title) || IsNonGameStoreUtilityTitle(title)) return null;

        string appName = fallbackAppName;
        if (string.IsNullOrWhiteSpace(appName) && el.TryGetProperty("releaseInfo", out var relArr) && relArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var ri in relArr.EnumerateArray())
            {
                string aid = GetStr(ri, "appId");
                if (!string.IsNullOrWhiteSpace(aid)) { appName = aid; break; }
            }
        }
        if (string.IsNullOrWhiteSpace(appName)) appName = GetStr(el, "id");
        if (string.IsNullOrWhiteSpace(appName)) return null;

        string dev = GetStr(el, "developer");
        string cover = "", hero = "";
        if (el.TryGetProperty("keyImages", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
        {
            foreach (var img in imgs.EnumerateArray())
            {
                string kt = GetStr(img, "type");
                string url = GetStr(img, "url");
                if (string.IsNullOrWhiteSpace(url)) continue;
                if (kt.Equals("DieselGameBoxTall", StringComparison.OrdinalIgnoreCase) || kt.Equals("OfferImageTall", StringComparison.OrdinalIgnoreCase))
                    cover = url;
                else if (kt.Equals("DieselGameBox", StringComparison.OrdinalIgnoreCase) || kt.Equals("OfferImageWide", StringComparison.OrdinalIgnoreCase))
                    hero = url;
                else if (string.IsNullOrEmpty(cover))
                    cover = url;
            }
        }
        if (string.IsNullOrEmpty(cover)) cover = hero;
        return new OfflineStoreCloudGame(appName, title, "Epic", false, "", "", dev, cover, hero);
    }

    public static Dictionary<string, (double PlaytimeHours, long LastPlayedTs)> ParseHeroicTimestamps(string jsonPath)
    {
        var map = new Dictionary<string, (double PlaytimeHours, long LastPlayedTs)>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(jsonPath)) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                var obj = prop.Value;
                double mins = 0;
                if (obj.TryGetProperty("totalPlayed", out var tp))
                {
                    if (tp.ValueKind == JsonValueKind.Number && tp.TryGetDouble(out double d))
                        mins = d;
                    else if (tp.ValueKind == JsonValueKind.String && double.TryParse(tp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ds))
                        mins = ds;
                }

                long lastTs = 0;
                if (obj.TryGetProperty("lastPlayed", out var lp))
                {
                    if (lp.ValueKind == JsonValueKind.String)
                    {
                        string s = lp.GetString() ?? "";
                        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                            lastTs = dto.ToUnixTimeSeconds();
                        else
                            lastTs = AchievementsAndJournalService.ParseIsoOrDateToUnix(s);
                    }
                    else if (lp.ValueKind == JsonValueKind.Number && lp.TryGetInt64(out long rawTs))
                    {
                        lastTs = rawTs > 10_000_000_000L ? rawTs / 1000L : rawTs;
                    }
                }

                if (mins > 0 || lastTs > 0)
                    map[prop.Name] = (Math.Round(mins / 60.0, 1), lastTs);
            }
        }
        catch { }
        return map;
    }

    public static Dictionary<string, (string InstallDir, string ExePath, string Title)> ParseHeroicInstalledMap(string jsonPath)
    {
        var map = new Dictionary<string, (string InstallDir, string ExePath, string Title)>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(jsonPath)) return map;

        static void ReadInstalledItem(JsonElement item, string? keyFallback, Dictionary<string, (string InstallDir, string ExePath, string Title)> target)
        {
            if (item.ValueKind != JsonValueKind.Object) return;
            if (item.TryGetProperty("is_dlc", out var dlc) && dlc.ValueKind == JsonValueKind.True) return;

            string appId = GetStr(item, "appName");
            if (string.IsNullOrWhiteSpace(appId)) appId = GetStr(item, "app_name");
            if (string.IsNullOrWhiteSpace(appId)) appId = GetStr(item, "id");
            if (string.IsNullOrWhiteSpace(appId)) appId = keyFallback ?? "";
            if (string.IsNullOrWhiteSpace(appId)) return;

            string dir = GetStr(item, "install_path");
            if (string.IsNullOrWhiteSpace(dir)) dir = GetStr(item, "installPath");
            if (string.IsNullOrWhiteSpace(dir)) dir = GetStr(item, "path");
            if (string.IsNullOrWhiteSpace(dir)) return;

            string relExe = GetStr(item, "executable");
            string fullExe = !string.IsNullOrWhiteSpace(relExe)
                ? (Path.IsPathRooted(relExe) ? relExe : Path.Combine(dir, relExe))
                : "";
            string title = GetStr(item, "title");
            if (string.IsNullOrWhiteSpace(title)) title = GetStr(item, "appName") != appId ? GetStr(item, "appName") : "";
            target[appId] = (dir, fullExe, title);
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in root.EnumerateArray())
                    ReadInstalledItem(el, null, map);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("installed", out var instEl) && instEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in instEl.EnumerateArray())
                        ReadInstalledItem(el, null, map);
                }
                else
                {
                    foreach (var prop in root.EnumerateObject())
                        ReadInstalledItem(prop.Value, prop.Name, map);
                }
            }
        }
        catch { }
        return map;
    }

    public static List<OfflineStoreCloudGame> ParseHeroicStoreCacheLibrary(string jsonPath, string defaultSource)
    {
        var list = new List<OfflineStoreCloudGame>();
        if (!File.Exists(jsonPath)) return list;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            JsonElement arr = doc.RootElement;
            if (arr.ValueKind == JsonValueKind.Object)
            {
                if (arr.TryGetProperty("library", out var libEl) && libEl.ValueKind == JsonValueKind.Array)
                    arr = libEl;
                else
                    return list;
            }
            if (arr.ValueKind != JsonValueKind.Array) return list;

            foreach (var item in arr.EnumerateArray())
            {
                if (item.TryGetProperty("is_dlc", out var dlcEl) && dlcEl.ValueKind == JsonValueKind.True)
                    continue;
                string appName = GetStr(item, "app_name");
                string title = GetStr(item, "title");
                if (string.IsNullOrWhiteSpace(appName) || string.IsNullOrWhiteSpace(title) || IsNonGameStoreUtilityTitle(title))
                    continue;

                bool isInst = item.TryGetProperty("is_installed", out var instEl) && instEl.ValueKind == JsonValueKind.True;
                string instDir = "", exe = "";
                if (item.TryGetProperty("install", out var insObj) && insObj.ValueKind == JsonValueKind.Object)
                {
                    instDir = GetStr(insObj, "install_path");
                    string relExe = GetStr(insObj, "executable");
                    if (!string.IsNullOrWhiteSpace(instDir) && !string.IsNullOrWhiteSpace(relExe))
                        exe = Path.IsPathRooted(relExe) ? relExe : Path.Combine(instDir, relExe);
                }

                string cover = GetStr(item, "art_square");
                string hero = GetStr(item, "art_cover");
                if (string.IsNullOrEmpty(cover)) cover = hero;
                string dev = GetStr(item, "developer");
                list.Add(new OfflineStoreCloudGame(appName, title, defaultSource, isInst, instDir, exe, dev, cover, hero));
            }
        }
        catch { }
        return list;
    }

    public static List<(string Title, string OfferId)> ParseEaOfflineEntitlements(string commonAppDataDir)
    {
        var list = new List<(string Title, string OfferId)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static string ExpandEaFolderTitle(string raw) => raw.Trim() switch
        {
            "BFH" => "Battlefield Hardline",
            "BF4" => "Battlefield 4",
            "BF3" => "Battlefield 3",
            "BFV" => "Battlefield V",
            _ => raw.Trim()
        };

        string eaInstallData = Path.Combine(commonAppDataDir, @"EA Desktop\InstallData");
        if (Directory.Exists(eaInstallData))
        {
            try
            {
                foreach (var gameDir in Directory.EnumerateDirectories(eaInstallData))
                {
                    string folderName = Path.GetFileName(gameDir);
                    if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith('.')) continue;
                    string offerId = folderName;
                    foreach (var sub in Directory.EnumerateDirectories(gameDir, "base-*"))
                    {
                        string leaf = Path.GetFileName(sub);
                        if (leaf.Length > 5) { offerId = leaf[5..]; break; }
                    }
                    string title = ExpandEaFolderTitle(folderName);
                    if (seen.Add(title))
                        list.Add((title, offerId));
                }
            }
            catch { }
        }

        string originLocal = Path.Combine(commonAppDataDir, @"Origin\LocalContent");
        if (Directory.Exists(originLocal))
        {
            try
            {
                foreach (var gameDir in Directory.EnumerateDirectories(originLocal))
                {
                    string folderName = Path.GetFileName(gameDir);
                    if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith('.')) continue;
                    string offerId = folderName;
                    string? mfst = Directory.EnumerateFiles(gameDir, "*.mfst").FirstOrDefault();
                    if (mfst != null)
                        offerId = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(mfst));
                    string title = ExpandEaFolderTitle(folderName);
                    if (seen.Add(title))
                        list.Add((title, offerId));
                }
            }
            catch { }
        }
        return list;
    }

    private static List<(string UplayId, string Title)> ParseUbisoftLegacyConfigurations(string filePath)
    {
        var list = new List<(string UplayId, string Title)>();
        if (!File.Exists(filePath)) return list;
        try
        {
            string txt = Encoding.UTF8.GetString(File.ReadAllBytes(filePath));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(txt, @"root:\s*\r?\n(?:[^\r\n]*\r?\n){1,35}?\s*name:\s*""?([^""\r\n]+)""?(?:[^\r\n]*\r?\n){1,60}?\s*uplay_id:\s*(\d+)", RegexOptions.IgnoreCase))
            {
                string title = m.Groups[1].Value.Trim();
                string uid = m.Groups[2].Value.Trim();
                if (string.IsNullOrWhiteSpace(title) || title.StartsWith("l1", StringComparison.OrdinalIgnoreCase) || title.Contains("DLC", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (seen.Add(uid))
                    list.Add((uid, title));
            }
        }
        catch { }
        return list;
    }

    // =========================================================================
    // 3. BUILT-IN CONSOLE EMULATORS (22 PROFILES / 40+ PLATFORMS) & ROM SCANNER
    // =========================================================================
    private sealed record BuiltInEmuSpec(
        string Id, string Name, string PlatformsLabel, string[] Platforms,
        string[] ExeNames, string[] RelativeSearchHints, string DefaultArgs, string[] Extensions, string OfficialUrl);

    private static readonly BuiltInEmuSpec[] BuiltInEmulatorSpecs =
    {
        new("retroarch", "RetroArch", "Multi-System (NES, SNES, N64, GBA, Genesis, PS1, Saturn, Arcade, Dreamcast)",
            new[] { "NES", "SNES", "Nintendo 64", "Game Boy Advance", "Game Boy / GBC", "Sega Genesis", "PlayStation 1", "Sega Saturn", "Dreamcast", "Arcade", "PC Engine", "Nintendo DS" },
            new[] { "retroarch.exe" }, new[] { @"RetroArch-Win64\retroarch.exe", @"RetroArch\retroarch.exe" },
            "-f \"{ImagePath}\"", new[] { ".sfc", ".smc", ".nes", ".gba", ".gbc", ".gb", ".z64", ".n64", ".md", ".gen", ".cue", ".chd", ".iso", ".nds", ".zip" }, "https://www.retroarch.com/"),
        new("pcsx2", "PCSX2", "PlayStation 2", new[] { "PlayStation 2" },
            new[] { "pcsx2-qt.exe", "pcsx2.exe" }, new[] { @"PCSX2\pcsx2-qt.exe" },
            "-batch -fullscreen \"{ImagePath}\"", new[] { ".iso", ".chd", ".cso", ".gz", ".bin" }, "https://pcsx2.net/"),
        new("rpcs3", "RPCS3", "PlayStation 3", new[] { "PlayStation 3" },
            new[] { "rpcs3.exe" }, new[] { @"RPCS3\rpcs3.exe" },
            "--no-gui \"{ImagePath}\"", new[] { ".iso", ".bin" }, "https://rpcs3.net/"),
        new("shadps4", "shadPS4", "PlayStation 4", new[] { "PlayStation 4" },
            new[] { "shadPS4.exe" }, new[] { @"shadPS4\shadPS4.exe" },
            "\"{ImagePath}\"", new[] { ".pkg", ".bin" }, "https://shadps4.net/"),
        new("duckstation", "DuckStation", "PlayStation 1", new[] { "PlayStation 1" },
            new[] { "duckstation-qt-x64-ReleaseLTCG.exe", "duckstation.exe" }, new[] { @"DuckStation\duckstation-qt-x64-ReleaseLTCG.exe" },
            "-batch -fullscreen \"{ImagePath}\"", new[] { ".chd", ".cue", ".iso", ".pbp", ".m3u" }, "https://www.duckstation.org/"),
        new("ppsspp", "PPSSPP", "PlayStation Portable (PSP)", new[] { "PSP" },
            new[] { "PPSSPPWindows64.exe", "PPSSPPWindows.exe" }, new[] { @"PPSSPP\PPSSPPWindows64.exe" },
            "--fullscreen \"{ImagePath}\"", new[] { ".iso", ".cso", ".pbp", ".chd" }, "https://www.ppsspp.org/"),
        new("vita3k", "Vita3K", "PlayStation Vita", new[] { "PS Vita" },
            new[] { "Vita3K.exe" }, new[] { @"Vita3K\Vita3K.exe" },
            "-f -r \"{ImagePath}\"", new[] { ".vpk", ".zip" }, "https://vita3k.org/"),
        new("dolphin", "Dolphin", "GameCube & Wii", new[] { "GameCube", "Nintendo Wii" },
            new[] { "Dolphin.exe" }, new[] { @"Dolphin-x64\Dolphin.exe", @"Dolphin\Dolphin.exe" },
            "-b -e \"{ImagePath}\"", new[] { ".rvz", ".iso", ".wbfs", ".gcm", ".ciso" }, "https://dolphin-emu.org/"),
        new("cemu", "Cemu", "Nintendo Wii U", new[] { "Nintendo Wii U" },
            new[] { "Cemu.exe" }, new[] { @"Cemu\Cemu.exe" },
            "-f -g \"{ImagePath}\"", new[] { ".wua", ".wud", ".wux", ".rpx" }, "https://cemu.info/"),
        new("ryujinx", "Ryujinx", "Nintendo Switch", new[] { "Nintendo Switch" },
            new[] { "Ryujinx.exe" }, new[] { @"Ryujinx\Ryujinx.exe" },
            "-f \"{ImagePath}\"", new[] { ".nsp", ".xci", ".nro" }, "https://ryujinx.app/"),
        new("eden", "Eden / Sudachi / Yuzu", "Nintendo Switch", new[] { "Nintendo Switch" },
            new[] { "eden.exe", "sudachi.exe", "yuzu.exe" }, new[] { @"Eden\eden.exe", @"Sudachi\sudachi.exe", @"yuzu\yuzu-windows-msvc\yuzu.exe" },
            "-f -g \"{ImagePath}\"", new[] { ".nsp", ".xci", ".nro" }, "https://github.com/"),
        new("azahar", "Azahar / Citra", "Nintendo 3DS", new[] { "Nintendo 3DS" },
            new[] { "azahar.exe", "citra-qt.exe" }, new[] { @"Azahar\azahar.exe", @"Citra\nightly-mingw\citra-qt.exe" },
            "-f \"{ImagePath}\"", new[] { ".3ds", ".cci", ".cxi", ".cia" }, "https://azahar-emu.org/"),
        new("melonds", "melonDS", "Nintendo DS", new[] { "Nintendo DS" },
            new[] { "melonDS.exe" }, new[] { @"melonDS\melonDS.exe" },
            "-f \"{ImagePath}\"", new[] { ".nds", ".dsi" }, "https://melonds.kuribo64.net/"),
        new("mgba", "mGBA", "Game Boy / GBC / GBA", new[] { "Game Boy Advance", "Game Boy / GBC" },
            new[] { "mGBA.exe" }, new[] { @"mGBA\mGBA.exe" },
            "-f \"{ImagePath}\"", new[] { ".gba", ".gbc", ".gb" }, "https://mgba.io/"),
        new("project64", "RMG / Project64", "Nintendo 64", new[] { "Nintendo 64" },
            new[] { "RMG.exe", "Project64.exe" }, new[] { @"RMG\RMG.exe", @"Project64 3.0\Project64.exe" },
            "--fullscreen \"{ImagePath}\"", new[] { ".z64", ".n64", ".v64" }, "https://github.com/Rosalie241/RMG"),
        new("xenia", "Xenia Canary", "Xbox 360", new[] { "Xbox 360" },
            new[] { "xenia_canary.exe", "xenia.exe" }, new[] { @"Xenia\xenia_canary.exe", @"Xenia\xenia.exe" },
            "--fullscreen=true \"{ImagePath}\"", new[] { ".iso", ".xex" }, "https://github.com/xenia-canary/xenia-canary"),
        new("xemu", "xemu", "Original Xbox", new[] { "Original Xbox" },
            new[] { "xemu.exe" }, new[] { @"xemu\xemu.exe" },
            "-full-screen -dvd_path \"{ImagePath}\"", new[] { ".iso", ".xiso" }, "https://xemu.app/"),
        new("flycast", "Flycast", "Sega Dreamcast / Naomi", new[] { "Dreamcast", "Arcade" },
            new[] { "flycast.exe" }, new[] { @"Flycast\flycast.exe" },
            "\"{ImagePath}\"", new[] { ".chd", ".gdi", ".cdi", ".cue" }, "https://github.com/flyinghead/flycast"),
        new("mame", "MAME", "Arcade Machines", new[] { "Arcade" },
            new[] { "mame.exe", "mame64.exe" }, new[] { @"MAME\mame.exe" },
            "\"{ImageNameNoExt}\"", new[] { ".zip", ".7z" }, "https://www.mamedev.org/"),
        new("scummvm", "ScummVM", "Classic Point & Click Adventures", new[] { "ScummVM / Classic PC" },
            new[] { "scummvm.exe" }, new[] { @"ScummVM\scummvm.exe" },
            "--fullscreen -p \"{ImageDir}\" --auto-detect", new[] { ".scummvm" }, "https://www.scummvm.org/"),
        new("dosbox", "DOSBox Staging", "MS-DOS Classics", new[] { "MS-DOS" },
            new[] { "dosbox.exe" }, new[] { @"DOSBox Staging\dosbox.exe", @"DOSBox\DOSBox.exe" },
            "-fullscreen \"{ImagePath}\" -exit", new[] { ".exe", ".bat", ".com", ".conf" }, "https://www.dosbox-staging.org/")
    };

    public List<EmulatorProfileDef> GetEmulatorProfiles(bool rescanExes = false)
    {
        var cfg = GetEmulatorsConfig();
        if (!rescanExes && _cachedEmulatorDefs != null && (DateTime.UtcNow - _lastEmuScanUtc).TotalSeconds < 60)
            return _cachedEmulatorDefs;

        var searchRoots = new List<string>
        {
            ProcessRunner.GameToolsDir,
            Path.Combine(ProcessRunner.GameToolsDir, "Emulators"),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };
        foreach (var emuRoot in PcProfileManager.Current.EmulatorRoots)
        {
            string exp = UniversalPlatformResolver.ExpandPortableTokens(emuRoot);
            if (!string.IsNullOrWhiteSpace(exp)) searchRoots.Add(exp);
        }
        searchRoots = searchRoots.Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var list = new List<EmulatorProfileDef>(BuiltInEmulatorSpecs.Length + cfg.CustomEmulators.Count);
        foreach (var spec in BuiltInEmulatorSpecs)
        {
            string exe = "";
            if (cfg.CustomExePaths.TryGetValue(spec.Id, out var customExe) && !string.IsNullOrWhiteSpace(customExe) && File.Exists(customExe))
            {
                exe = customExe;
            }
            else
            {
                foreach (var root in searchRoots)
                {
                    foreach (var rel in spec.RelativeSearchHints)
                    {
                        string cand = Path.Combine(root, rel);
                        if (File.Exists(cand)) { exe = cand; break; }
                    }
                    if (!string.IsNullOrEmpty(exe)) break;
                }
                if (string.IsNullOrEmpty(exe))
                {
                    foreach (var en in spec.ExeNames)
                    {
                        string? onPath = PcProfileManager.FindOnLivePath(en);
                        if (!string.IsNullOrEmpty(onPath) && File.Exists(onPath)) { exe = onPath; break; }
                    }
                }
            }

            string args = cfg.CustomArgs.TryGetValue(spec.Id, out var ca) && !string.IsNullOrWhiteSpace(ca)
                ? ca : spec.DefaultArgs;

            list.Add(new EmulatorProfileDef
            {
                Id = spec.Id,
                Name = spec.Name,
                PlatformsLabel = spec.PlatformsLabel,
                SupportedPlatforms = spec.Platforms,
                ExePath = exe,
                Installed = !string.IsNullOrEmpty(exe) && File.Exists(exe),
                DefaultArgs = args,
                DefaultExtensions = spec.Extensions,
                OfficialUrl = spec.OfficialUrl,
                IsCustom = false
            });
        }

        foreach (var ce in cfg.CustomEmulators)
        {
            ce.IsCustom = true;
            ce.Installed = !string.IsNullOrWhiteSpace(ce.ExePath) && File.Exists(ce.ExePath);
            list.Add(ce);
        }

        _cachedEmulatorDefs = list;
        _lastEmuScanUtc = DateTime.UtcNow;
        return list;
    }

    public object UpdateEmulatorProfile(JsonElement body)
    {
        string id = GetStr(body, "id");
        string exePath = GetStr(body, "exePath").Trim('"');
        string args = GetStr(body, "defaultArgs");
        bool isCustom = body.TryGetProperty("isCustom", out var ic) && ic.ValueKind == JsonValueKind.True;

        var cfg = GetEmulatorsConfig();
        lock (_lock)
        {
            if (isCustom || (string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(GetStr(body, "name"))))
            {
                if (string.IsNullOrWhiteSpace(id)) id = "emu_" + Guid.NewGuid().ToString("N")[..8];
                var existing = cfg.CustomEmulators.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                {
                    existing = new EmulatorProfileDef { Id = id, IsCustom = true };
                    cfg.CustomEmulators.Add(existing);
                }
                existing.Name = GetStr(body, "name", existing.Name);
                existing.PlatformsLabel = GetStr(body, "platformsLabel", "Custom Console");
                existing.SupportedPlatforms = existing.PlatformsLabel.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                existing.ExePath = exePath;
                existing.DefaultArgs = string.IsNullOrWhiteSpace(args) ? "\"{ImagePath}\"" : args;
                existing.DefaultExtensions = GetStr(body, "extensionsCsv", ".iso,.chd,.rom,.zip")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(exePath)) cfg.CustomExePaths.Remove(id);
                else cfg.CustomExePaths[id] = exePath;
                if (string.IsNullOrWhiteSpace(args)) cfg.CustomArgs.Remove(id);
                else cfg.CustomArgs[id] = args;
            }
            SaveEmulatorsConfigLocked();
        }
        _cachedEmulatorDefs = null;
        InvalidateAllGameCaches();
        return new { ok = true, emulators = GetEmulatorProfiles(true), message = "Saved emulator configuration!" };
    }

    public object SaveRomFolderAndScan(JsonElement body)
    {
        string action = GetStr(body, "action", "save");
        var cfg = GetEmulatorsConfig();
        lock (_lock)
        {
            if (action == "delete")
            {
                string id = GetStr(body, "id");
                cfg.RomFolders.RemoveAll(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                SaveEmulatorsConfigLocked();
            }
            else if (action == "save")
            {
                string folder = GetStr(body, "folderPath").Trim('"');
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                    return new { ok = false, message = $"ROM folder does not exist: {folder}" };
                string id = GetStr(body, "id");
                var entry = !string.IsNullOrWhiteSpace(id)
                    ? cfg.RomFolders.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (entry == null)
                {
                    entry = new RomScanFolderConfig();
                    cfg.RomFolders.Add(entry);
                }
                entry.FolderPath = folder;
                entry.Platform = GetStr(body, "platform", "PlayStation 2");
                entry.EmulatorId = GetStr(body, "emulatorId", "pcsx2");
                entry.RetroArchCore = GetStr(body, "retroArchCore", "");
                entry.ExtensionsCsv = GetStr(body, "extensionsCsv", "");
                entry.Enabled = !body.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
                SaveEmulatorsConfigLocked();
            }
        }
        return ScanAllRomFolders();
    }

    public object ScanAllRomFolders()
    {
        var cfg = GetEmulatorsConfig();
        var emus = GetEmulatorProfiles(false).ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
        var roms = new List<ScannedRomEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rf in cfg.RomFolders.Where(f => f.Enabled && Directory.Exists(f.FolderPath)))
        {
            emus.TryGetValue(rf.EmulatorId, out var emu);
            var exts = !string.IsNullOrWhiteSpace(rf.ExtensionsCsv)
                ? rf.ExtensionsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(e => e.StartsWith('.') ? e : "." + e).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : (emu?.DefaultExtensions ?? new[] { ".iso", ".chd", ".rvz", ".nsp", ".xci", ".sfc", ".gba", ".nds", ".z64" })
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            int folderCount = 0;
            try
            {
                var allFiles = Directory.EnumerateFiles(rf.FolderPath, "*.*", SearchOption.AllDirectories).ToList();
                var cueDirs = allFiles
                    .Where(f => f.EndsWith(".cue", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".gdi", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetDirectoryName(f) ?? "")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                foreach (var file in allFiles)
                {
                    string fileName = Path.GetFileName(file);
                    string ext = Path.GetExtension(file);

                    // RPCS3 unpacked PS3_GAME\USRDIR\EBOOT.BIN support
                    bool isPs3Eboot = rf.EmulatorId.Equals("rpcs3", StringComparison.OrdinalIgnoreCase) &&
                                      fileName.Equals("EBOOT.BIN", StringComparison.OrdinalIgnoreCase);
                    if (!isPs3Eboot && !exts.Contains(ext)) continue;

                    // Skip .bin tracks when a .cue / .gdi / .m3u descriptor exists in the same folder
                    string fDir = Path.GetDirectoryName(file) ?? "";
                    if (!isPs3Eboot && ext.Equals(".bin", StringComparison.OrdinalIgnoreCase) && cueDirs.Contains(fDir))
                        continue;

                    if (!seenPaths.Add(file)) continue;

                    string rawName = isPs3Eboot
                        ? (Directory.GetParent(fDir)?.Parent?.Parent?.Name ?? Path.GetFileNameWithoutExtension(file))
                        : Path.GetFileNameWithoutExtension(file);
                    string cleanTitle = CleanRomTitle(rawName);
                    long len = 0;
                    long ts = 0;
                    try
                    {
                        var fi = new FileInfo(file);
                        len = fi.Length;
                        ts = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeSeconds();
                    }
                    catch { }

                    string romId = $"rom_{rf.EmulatorId}_{Math.Abs(file.ToLowerInvariant().GetHashCode()):x8}";
                    roms.Add(new ScannedRomEntry
                    {
                        Id = romId,
                        Name = rawName,
                        CleanTitle = cleanTitle,
                        RomPath = file,
                        RomDir = fDir,
                        Platform = rf.Platform,
                        EmulatorId = rf.EmulatorId,
                        EmulatorName = emu?.Name ?? rf.EmulatorId,
                        RetroArchCore = rf.RetroArchCore,
                        SizeGb = Math.Round(len / (1024.0 * 1024 * 1024), 2),
                        AddedTs = ts
                    });
                    folderCount++;
                }
            }
            catch { }

            rf.LastCount = folderCount;
            rf.LastScannedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        }

        lock (_lock)
        {
            _scannedRoms = roms;
            SaveScannedRomsLocked();
            SaveEmulatorsConfigLocked();
        }
        InvalidateAllGameCaches();
        return new
        {
            ok = true,
            romCount = roms.Count,
            romFolders = cfg.RomFolders,
            roms = roms.Take(250),
            message = $"Scanned {cfg.RomFolders.Count} ROM folder(s) -> {roms.Count} playable console ROM(s) indexed in Games Library!"
        };
    }

    private static string CleanRomTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "ROM";
        // Strip region/dump tags like (USA), (Europe), (En,Fr,De), [!], [b1], (Rev 1), (v1.02)
        string cleaned = Regex.Replace(raw, @"\s*(\([^)]*\)|\[[^\]]*\])", "").Trim();
        cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Replace('_', ' ').Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? raw : cleaned;
    }

    public async Task<object> LaunchEmulatorRomAsync(string romId)
    {
        var rom = GetScannedRoms().FirstOrDefault(r => r.Id.Equals(romId, StringComparison.OrdinalIgnoreCase));
        if (rom == null || !File.Exists(rom.RomPath))
            return new { ok = false, message = "ROM file not found on disk." };

        var emu = GetEmulatorProfiles(false).FirstOrDefault(e => e.Id.Equals(rom.EmulatorId, StringComparison.OrdinalIgnoreCase));
        if (emu == null || string.IsNullOrWhiteSpace(emu.ExePath) || !File.Exists(emu.ExePath))
            return new { ok = false, message = $"Emulator '{rom.EmulatorName}' executable is not configured yet. Open Games -> Playnite Studio / Emulators to set its .exe path." };

        string args = emu.DefaultArgs;
        if (emu.Id.Equals("retroarch", StringComparison.OrdinalIgnoreCase))
        {
            string coreDll = ResolveRetroArchCorePath(emu.ExePath, rom.Platform, rom.RetroArchCore);
            if (!string.IsNullOrEmpty(coreDll) && !args.Contains("-L ", StringComparison.OrdinalIgnoreCase))
                args = $"-L \"{coreDll}\" " + args;
        }

        args = args
            .Replace("{ImagePath}", rom.RomPath, StringComparison.OrdinalIgnoreCase)
            .Replace("{ImageDir}", rom.RomDir, StringComparison.OrdinalIgnoreCase)
            .Replace("{ImageNameNoExt}", Path.GetFileNameWithoutExtension(rom.RomPath), StringComparison.OrdinalIgnoreCase);

        var target = GameStart.Target(emu.ExePath);
        using var hold=GameStart.Reserve(target);
        if(hold==null || IsTrackingTarget(target) || GameStart.Find(target,default)!=null)
            return new {ok=false,message="Select a valid emulator and close other sessions before starting a ROM."};
        await RunPreLaunchScriptsAsync(rom.Id,rom.CleanTitle,rom.RomDir,emu.ExePath);
        _runner.LaunchDetached(emu.ExePath, args, Path.GetDirectoryName(emu.ExePath));
        return new { ok = true,state="requested",message = $"Requested {rom.CleanTitle} on {emu.Name}. The loaded ROM cannot be confirmed from the emulator process alone. No automatic playtime added." };
    }

    private static string ResolveRetroArchCorePath(string retroArchExe, string platform, string explicitCore)
    {
        string raDir = Path.GetDirectoryName(retroArchExe) ?? "";
        string coresDir = Path.Combine(raDir, "cores");
        if (!Directory.Exists(coresDir)) return "";

        if (!string.IsNullOrWhiteSpace(explicitCore))
        {
            string c = explicitCore.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? explicitCore : explicitCore + ".dll";
            string p = Path.Combine(coresDir, c);
            if (File.Exists(p)) return p;
        }

        string pLow = platform.ToLowerInvariant();
        string[] candidates = pLow.Contains("snes") || pLow.Contains("super nintendo") ? new[] { "bsnes_libretro.dll", "snes9x_libretro.dll" }
            : pLow.Contains("nes") ? new[] { "mesen_libretro.dll", "fceumm_libretro.dll" }
            : pLow.Contains("64") ? new[] { "mupen64plus_next_libretro.dll", "parallel_n64_libretro.dll" }
            : pLow.Contains("advance") || pLow.Contains("gba") ? new[] { "mgba_libretro.dll", "vba_next_libretro.dll" }
            : pLow.Contains("genesis") || pLow.Contains("mega drive") ? new[] { "genesis_plus_gx_libretro.dll", "picodrive_libretro.dll" }
            : pLow.Contains("playstation 1") || pLow.Contains("ps1") ? new[] { "swanstation_libretro.dll", "mednafen_psx_hw_libretro.dll" }
            : pLow.Contains("saturn") ? new[] { "mednafen_saturn_libretro.dll", "yabause_libretro.dll" }
            : pLow.Contains("dreamcast") ? new[] { "flycast_libretro.dll" }
            : pLow.Contains("ds") ? new[] { "melonds_libretro.dll", "desmume_libretro.dll" }
            : pLow.Contains("arcade") ? new[] { "fbneo_libretro.dll", "mame_libretro.dll" }
            : Array.Empty<string>();

        foreach (var cand in candidates)
        {
            string full = Path.Combine(coresDir, cand);
            if (File.Exists(full)) return full;
        }
        return "";
    }

    // =========================================================================
    // 4. MANUAL "ADD GAME" WIZARD & UWP / WINDOWS STORE APP SCANNER
    // =========================================================================
    public object AddOrUpdateCustomGame(JsonElement body)
    {
        string id = GetStr(body, "id");
        string name = GetStr(body, "name").Trim();
        string launchKind = GetStr(body, "launchKind", "exe").ToLowerInvariant();
        string targetPath = GetStr(body, "targetPath");
        if (string.IsNullOrWhiteSpace(targetPath)) targetPath = GetStr(body, "exePath");
        targetPath = targetPath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(targetPath))
            name = Path.GetFileNameWithoutExtension(targetPath);
        if (string.IsNullOrWhiteSpace(name))
            return new { ok = false, message = "Enter a game title." };
        if (string.IsNullOrWhiteSpace(targetPath))
            return new { ok = false, message = "Provide an executable path, shortcut, URL, or UWP App ID." };

        var list = GetCustomGames();
        ManualCustomGame entry;
        lock (_lock)
        {
            entry = (!string.IsNullOrWhiteSpace(id) ? list.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) : null)
                    ?? new ManualCustomGame();
            if (!list.Contains(entry)) list.Add(entry);

            entry.Name = name;
            entry.LaunchKind = launchKind;
            entry.TargetPath = targetPath;
            entry.InstallDir = GetStr(body, "installDir", !string.IsNullOrWhiteSpace(targetPath) && File.Exists(targetPath) ? (Path.GetDirectoryName(targetPath) ?? "") : "").Trim('"');
            entry.WorkingDir = GetStr(body, "workingDir", entry.InstallDir).Trim('"');
            entry.Arguments = GetStr(body, "arguments");
            entry.Source = GetStr(body, "source", launchKind == "uwp" ? "Microsoft Store" : "PC");
            entry.Platform = GetStr(body, "platform", "PC (Windows)");
            entry.Developer = GetStr(body, "developer");
            entry.ReleaseYear = body.TryGetProperty("releaseYear", out var ry) && ry.TryGetInt32(out int yr) ? yr : 0;
            entry.Summary = GetStr(body, "summary");
            entry.Genres = SplitCsvOrArray(body, "genres");
            entry.Tags = SplitCsvOrArray(body, "tags");
            entry.CoverArt = GetStr(body, "coverArt");
            entry.HeroArt = GetStr(body, "heroArt");
            SaveCustomGamesLocked();
        }

        if (!string.IsNullOrWhiteSpace(entry.CoverArt) || !string.IsNullOrWhiteSpace(entry.HeroArt))
        {
            SaveArtOverrideDirect(entry.Id, entry.CoverArt, entry.HeroArt);
        }

        InvalidateAllGameCaches();
        return new { ok = true, game = entry, message = $"Added '{entry.Name}' to your Games Library!" };
    }

    public object DeleteCustomGame(string id)
    {
        var list = GetCustomGames();
        int removed;
        lock (_lock)
        {
            removed = list.RemoveAll(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) SaveCustomGamesLocked();
        }
        InvalidateAllGameCaches();
        return new { ok = removed > 0, message = removed > 0 ? "Removed custom game from library." : "Custom game ID not found." };
    }

    public object ScanInstalledUwpApps()
    {
        var apps = new List<object>();
        var skipPrefixes = new[]
        {
            "Microsoft.Windows.", "Microsoft.NET.", "Microsoft.VCLibs.", "Microsoft.UI.Xaml",
            "Microsoft.Services.Store", "Microsoft.DesktopAppInstaller", "Microsoft.SecHealthUI",
            "Microsoft.AAD.", "Microsoft.AccountsControl", "Microsoft.AsyncTextService",
            "Microsoft.BioEnrollment", "Microsoft.CredDialogHost", "Microsoft.ECApp",
            "Microsoft.LockApp", "Microsoft.MicrosoftEdge", "MicrosoftWindows.Client",
            "Windows.CBSPreview", "Windows.PrintDialog", "NVIDIACorp.", "AdvancedMicroDevices",
            "RealtekSemiconductor"
        };

        try
        {
            using var pkgRoot = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            if (pkgRoot != null)
            {
                var seenFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string pkgFull in pkgRoot.GetSubKeyNames())
                {
                    if (skipPrefixes.Any(p => pkgFull.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
                    try
                    {
                        using var pk = pkgRoot.OpenSubKey(pkgFull);
                        if (pk == null) continue;
                        string rootFolder = (pk.GetValue("PackageRootFolder") as string ?? "").Trim();
                        string displayName = (pk.GetValue("DisplayName") as string ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(rootFolder)) continue;

                        // PackageFamilyName = <Name>_<PublisherId> (first + last underscore segments)
                        var parts = pkgFull.Split('_');
                        if (parts.Length < 5) continue;
                        string familyName = $"{parts[0]}_{parts[^1]}";
                        if (!seenFamilies.Add(familyName)) continue;

                        string appId = "App";
                        string manifestPath = Path.Combine(rootFolder, "AppxManifest.xml");
                        if (File.Exists(manifestPath))
                        {
                            try
                            {
                                var xdoc = XDocument.Load(manifestPath);
                                string? mName = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
                                if (!string.IsNullOrWhiteSpace(mName) && !mName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                                    displayName = mName.Trim();
                                string? firstAppId = xdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application")?.Attribute("Id")?.Value;
                                if (!string.IsNullOrWhiteSpace(firstAppId)) appId = firstAppId;
                            }
                            catch { }
                        }

                        if (string.IsNullOrWhiteSpace(displayName) || displayName.StartsWith("@{") || displayName.StartsWith("ms-resource:"))
                            displayName = parts[0].Split('.').Last();

                        apps.Add(new
                        {
                            name = displayName,
                            packageFamily = familyName,
                            appUserModelId = $"{familyName}!{appId}",
                            installDir = rootFolder
                        });
                    }
                    catch { }
                }
            }
        }
        catch { }

        var sorted = apps.OrderBy(a => ((dynamic)a).name as string, StringComparer.OrdinalIgnoreCase).Take(160).ToList();
        return new { ok = true, count = sorted.Count, apps = sorted };
    }

    // =========================================================================
    // 5. PER-GAME METADATA, PATHS, ARTWORK, VIDEO TRAILER & BULK EDITOR
    // =========================================================================
    private void SaveArtOverrideDirect(string gameId, string? cover, string? hero)
    {
        var map = GetOverrides();
        lock (_lock)
        {
            if (!map.TryGetValue(gameId, out var rec))
            {
                rec = new GameOverrideRecord { GameId = gameId };
                map[gameId] = rec;
            }
            if (!string.IsNullOrWhiteSpace(cover)) rec.CoverArt = cover;
            if (!string.IsNullOrWhiteSpace(hero)) rec.HeroArt = hero;
            rec.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            SaveOverridesLocked();
        }
    }

    public object SaveGameOverride(JsonElement body)
    {
        string gameId = GetStr(body, "gameId");
        if (string.IsNullOrWhiteSpace(gameId)) gameId = GetStr(body, "id");
        if (string.IsNullOrWhiteSpace(gameId))
            return new { ok = false, message = "Missing gameId." };

        var map = GetOverrides();
        GameOverrideRecord rec;
        lock (_lock)
        {
            if (!map.TryGetValue(gameId, out rec!))
            {
                rec = new GameOverrideRecord { GameId = gameId };
                map[gameId] = rec;
            }

            if (body.TryGetProperty("resetAll", out var ra) && ra.ValueKind == JsonValueKind.True)
            {
                map.Remove(gameId);
                SaveOverridesLocked();
                InvalidateAllGameCaches();
                return new { ok = true, reset = true, message = "Reset game metadata, paths, scripts & artwork overrides to automatic defaults." };
            }

            if (body.TryGetProperty("customTitle", out _)) rec.CustomTitle = NullIfEmpty(GetStr(body, "customTitle"));
            if (body.TryGetProperty("sortTitle", out _)) rec.SortTitle = NullIfEmpty(GetStr(body, "sortTitle"));
            if (body.TryGetProperty("customSource", out _)) rec.CustomSource = NullIfEmpty(GetStr(body, "customSource"));
            if (body.TryGetProperty("customDir", out _)) rec.CustomDir = NullIfEmpty(GetStr(body, "customDir").Trim('"'));
            if (body.TryGetProperty("customExe", out _)) rec.CustomExe = NullIfEmpty(GetStr(body, "customExe").Trim('"'));
            if (body.TryGetProperty("launchArgs", out _)) rec.LaunchArgs = GetStr(body, "launchArgs");
            if (body.TryGetProperty("workingDir", out _)) rec.WorkingDir = NullIfEmpty(GetStr(body, "workingDir").Trim('"'));
            if (body.TryGetProperty("hidden", out var hidEl) && hidEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                rec.Hidden = hidEl.GetBoolean();
            if (body.TryGetProperty("manualPlaytimeHours", out var mpEl))
                rec.ManualPlaytimeHours = mpEl.ValueKind == JsonValueKind.Number && mpEl.TryGetDouble(out double mph) && mph >= 0 ? Math.Round(mph, 1) : null;
            if (body.TryGetProperty("releaseYear", out var ryEl))
                rec.ReleaseYear = ryEl.ValueKind == JsonValueKind.Number && ryEl.TryGetInt32(out int yr) && yr > 1950 ? yr : null;
            if (body.TryGetProperty("developer", out _)) rec.Developer = NullIfEmpty(GetStr(body, "developer"));
            if (body.TryGetProperty("publisher", out _)) rec.Publisher = NullIfEmpty(GetStr(body, "publisher"));
            if (body.TryGetProperty("series", out _)) rec.Series = NullIfEmpty(GetStr(body, "series"));
            if (body.TryGetProperty("esrb", out _)) rec.Esrb = NullIfEmpty(GetStr(body, "esrb"));
            if (body.TryGetProperty("pegi", out _)) rec.Pegi = NullIfEmpty(GetStr(body, "pegi"));
            if (body.TryGetProperty("usk", out _)) rec.Usk = NullIfEmpty(GetStr(body, "usk"));
            if (body.TryGetProperty("metacriticScore", out var mcEl))
                rec.MetacriticScore = mcEl.ValueKind == JsonValueKind.Number && mcEl.TryGetInt32(out int mc) && mc > 0 ? Math.Clamp(mc, 1, 100) : null;
            if (body.TryGetProperty("estHours", out var ehEl))
                rec.EstHours = ehEl.ValueKind == JsonValueKind.Number && ehEl.TryGetDouble(out double eh) && eh > 0 ? Math.Round(eh, 1) : null;
            if (body.TryGetProperty("summary", out _)) rec.Summary = NullIfEmpty(GetStr(body, "summary"));
            if (body.TryGetProperty("genres", out _)) rec.Genres = SplitCsvOrArray(body, "genres");
            if (body.TryGetProperty("tags", out _)) rec.Tags = SplitCsvOrArray(body, "tags");
            if (body.TryGetProperty("coverArt", out _)) rec.CoverArt = NullIfEmpty(GetStr(body, "coverArt").Trim('"'));
            if (body.TryGetProperty("heroArt", out _)) rec.HeroArt = NullIfEmpty(GetStr(body, "heroArt").Trim('"'));
            if (body.TryGetProperty("iconArt", out _)) rec.IconArt = NullIfEmpty(GetStr(body, "iconArt").Trim('"'));
            if (body.TryGetProperty("logoArt", out _)) rec.LogoArt = NullIfEmpty(GetStr(body, "logoArt").Trim('"'));
            if (body.TryGetProperty("trailerUrl", out _)) rec.TrailerUrl = NullIfEmpty(GetStr(body, "trailerUrl"));
            if (body.TryGetProperty("preLaunchScript", out _)) rec.PreLaunchScript = GetStr(body, "preLaunchScript");
            if (body.TryGetProperty("postLaunchScript", out _)) rec.PostLaunchScript = GetStr(body, "postLaunchScript");
            if (body.TryGetProperty("postExitScript", out _)) rec.PostExitScript = GetStr(body, "postExitScript");
            if (body.TryGetProperty("autoCloseLauncher", out _)) rec.AutoCloseLauncher = GetStr(body, "autoCloseLauncher", "default");

            if (body.TryGetProperty("additionalActions", out var actsEl) && actsEl.ValueKind == JsonValueKind.Array)
            {
                var list = new List<CustomGameAction>();
                foreach (var a in actsEl.EnumerateArray())
                {
                    string an = GetStr(a, "name").Trim();
                    string ap = GetStr(a, "path").Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(an) || string.IsNullOrWhiteSpace(ap)) continue;
                    list.Add(new CustomGameAction
                    {
                        Id = GetStr(a, "id", Guid.NewGuid().ToString("N")[..10]),
                        Name = an,
                        Kind = GetStr(a, "kind", "exe"),
                        Path = ap,
                        Arguments = GetStr(a, "arguments"),
                        WorkingDir = GetStr(a, "workingDir").Trim('"')
                    });
                }
                rec.AdditionalActions = list;
            }

            rec.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            SaveOverridesLocked();
        }

        InvalidateAllGameCaches();
        return new { ok = true, record = rec, message = "Saved Playnite Studio game metadata, paths, actions & scripts!" };
    }

    public object UploadCustomGameArtwork(JsonElement body)
    {
        string gameId = GetStr(body, "gameId");
        string kind = GetStr(body, "kind", "cover").ToLowerInvariant(); // cover | hero | icon | logo
        string dataUrl = GetStr(body, "dataUrl");
        if (string.IsNullOrWhiteSpace(gameId) || string.IsNullOrWhiteSpace(dataUrl))
            return new { ok = false, message = "Missing gameId or image data." };

        int comma = dataUrl.IndexOf(',');
        string b64 = comma >= 0 ? dataUrl[(comma + 1)..] : dataUrl;
        string ext = dataUrl.Contains("image/png", StringComparison.OrdinalIgnoreCase) ? ".png"
            : dataUrl.Contains("image/webp", StringComparison.OrdinalIgnoreCase) ? ".webp"
            : ".jpg";

        byte[] bytes;
        try { bytes = Convert.FromBase64String(b64); }
        catch { return new { ok = false, message = "Invalid base64 image payload." }; }
        if (bytes.Length == 0 || bytes.Length > 15 * 1024 * 1024)
            return new { ok = false, message = "Artwork image must be under 15 MB." };

        string safeId = Regex.Replace(gameId, @"[^a-zA-Z0-9_-]", "_");
        string outPath = Path.Combine(_customArtDir, $"{safeId}_{kind}{ext}");
        File.WriteAllBytes(outPath, bytes);

        var map = GetOverrides();
        lock (_lock)
        {
            if (!map.TryGetValue(gameId, out var rec))
            {
                rec = new GameOverrideRecord { GameId = gameId };
                map[gameId] = rec;
            }
            switch (kind)
            {
                case "hero": rec.HeroArt = outPath; break;
                case "icon": rec.IconArt = outPath; break;
                case "logo": rec.LogoArt = outPath; break;
                default: rec.CoverArt = outPath; break;
            }
            rec.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            SaveOverridesLocked();
        }

        InvalidateAllGameCaches();
        return new { ok = true, path = outPath, kind, message = $"Saved custom {kind} artwork!" };
    }

    public (string? LocalFilePath, string? RedirectUrl, string ContentType) TryResolveCustomArt(
        string? gameId, string? playniteId, string? steamAppId, string kind)
    {
        var ov = FindOverride(gameId, playniteId, steamAppId);
        if (ov != null)
        {
            string? spec = kind.ToLowerInvariant() switch
            {
                "hero" => ov.HeroArt,
                "icon" => ov.IconArt,
                "logo" => ov.LogoArt,
                _ => ov.CoverArt
            };
            if (!string.IsNullOrWhiteSpace(spec))
            {
                if (spec.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || spec.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return (null, spec, "");
                if (File.Exists(spec))
                {
                    string mime = spec.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png"
                        : spec.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp"
                        : spec.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ? "image/x-icon"
                        : "image/jpeg";
                    return (spec, null, mime);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(gameId) && _discoveredCloudArt.TryGetValue(gameId, out var disc))
        {
            string art = kind.Equals("hero", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(disc.HeroUrl)
                ? disc.HeroUrl
                : disc.CoverUrl;
            if (!string.IsNullOrWhiteSpace(art))
            {
                if (art.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || art.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return (null, art, "");
                if (File.Exists(art))
                    return (art, null, art.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg");
            }
        }

        if (!string.IsNullOrWhiteSpace(gameId) && _tasteSvc != null)
        {
            var metaCache = _tasteSvc.GetGameMetaCache(false);
            if (metaCache.TryGetValue(gameId, out var gMeta))
            {
                string sgdbArt = kind.Equals("hero", StringComparison.OrdinalIgnoreCase)
                    ? (gMeta["sgdbHeroUrl"]?.GetValue<string>() ?? "")
                    : (gMeta["sgdbGridUrl"]?.GetValue<string>() ?? "");
                if (sgdbArt.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || sgdbArt.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return (null, sgdbArt, "");
            }
        }

        return (null, null, "");
    }

    public object ApplyBulkEdit(JsonElement body)
    {
        if (!body.TryGetProperty("gameIds", out var idsEl) || idsEl.ValueKind != JsonValueKind.Array)
            return new { ok = false, message = "Select at least one game." };

        var ids = idsEl.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return new { ok = false, message = "No valid game IDs supplied." };

        bool? setHidden = body.TryGetProperty("hidden", out var hEl) && hEl.ValueKind is JsonValueKind.True or JsonValueKind.False ? hEl.GetBoolean() : null;
        bool? setFav = body.TryGetProperty("isFavorite", out var fEl) && fEl.ValueKind is JsonValueKind.True or JsonValueKind.False ? fEl.GetBoolean() : null;
        string? status = NullIfEmpty(GetStr(body, "completionStatus"));
        string? rating = NullIfEmpty(GetStr(body, "userRating"));
        string? customSource = NullIfEmpty(GetStr(body, "customSource"));
        var addTags = SplitCsvOrArray(body, "addTags");
        var addGenres = SplitCsvOrArray(body, "addGenres");
        string? collectionId = NullIfEmpty(GetStr(body, "collectionId"));

        var map = GetOverrides();
        lock (_lock)
        {
            foreach (var gid in ids)
            {
                if (setHidden.HasValue || customSource != null || addTags.Count > 0 || addGenres.Count > 0)
                {
                    if (!map.TryGetValue(gid, out var rec))
                    {
                        rec = new GameOverrideRecord { GameId = gid };
                        map[gid] = rec;
                    }
                    if (setHidden.HasValue) rec.Hidden = setHidden.Value;
                    if (customSource != null) rec.CustomSource = customSource;
                    if (addTags.Count > 0)
                    {
                        rec.Tags ??= new List<string>();
                        foreach (var t in addTags)
                            if (!rec.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)) rec.Tags.Add(t);
                    }
                    if (addGenres.Count > 0)
                    {
                        rec.Genres ??= new List<string>();
                        foreach (var g in addGenres)
                            if (!rec.Genres.Contains(g, StringComparer.OrdinalIgnoreCase)) rec.Genres.Add(g);
                    }
                    rec.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                }
            }
            SaveOverridesLocked();
        }

        if (setFav.HasValue && _gamesSvc != null)
        {
            _gamesSvc.BulkSetFavorites(ids, setFav.Value);
        }

        if ((status != null || rating != null) && _tasteSvc != null)
        {
            foreach (var gid in ids)
                _tasteSvc.UpdateItemStatusOrRating("game", gid, status, rating, null, null, null);
        }

        if (collectionId != null && _collectionsSvc != null && _tasteSvc != null)
        {
            var byId = _tasteSvc.GetEnrichedGames(false).ToDictionary(g => g["id"]?.GetValue<string>() ?? "", StringComparer.OrdinalIgnoreCase);
            foreach (var gid in ids)
            {
                string title = byId.TryGetValue(gid, out var gObj) ? (gObj["name"]?.GetValue<string>() ?? gid) : gid;
                string src = byId.TryGetValue(gid, out var gObj2) ? (gObj2["source"]?.GetValue<string>() ?? "PC") : "PC";
                _collectionsSvc.AddItemToCollectionInternal(collectionId, new CollectionItemRef
                {
                    Domain = "game",
                    ItemId = gid,
                    Title = title,
                    Subtitle = src,
                    Source = "game",
                    AddedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                });
            }
        }

        InvalidateAllGameCaches();
        return new { ok = true, updatedCount = ids.Count, message = $"Applied bulk changes to {ids.Count} game(s)!" };
    }

    // Inline Video Trailer / Microtrailer Resolver (ExtraMetadata Parity)
    public async Task<object> GetGameTrailerAsync(string? gameId, string? steamAppId, string? title)
    {
        var ov = FindOverride(gameId, null, steamAppId);
        string ytSearchUrl = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString((title ?? "Game") + " official gameplay trailer")}";
        if (!string.IsNullOrWhiteSpace(ov?.TrailerUrl))
        {
            return new
            {
                ok = true,
                source = "Custom Override",
                videoUrl = ov.TrailerUrl,
                isDirectVideo = ov.TrailerUrl.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || ov.TrailerUrl.EndsWith(".webm", StringComparison.OrdinalIgnoreCase),
                youtubeSearchUrl = ytSearchUrl
            };
        }

        string appId = (steamAppId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(appId) || !appId.All(char.IsDigit))
        {
            appId = await _achJournal.ResolveOrLookupSteamAppIdByTitleAsync(title);
        }

        lock (_lock)
        {
            if (_trailersCache == null)
            {
                _trailersCache = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(_trailersCachePath))
                {
                    try
                    {
                        if (JsonNode.Parse(File.ReadAllText(_trailersCachePath)) is JsonObject root)
                            foreach (var kv in root)
                                if (kv.Value is JsonObject jo) _trailersCache[kv.Key] = jo;
                    }
                    catch { }
                }
            }
            if (!string.IsNullOrWhiteSpace(appId) && _trailersCache.TryGetValue(appId, out var cached))
            {
                return new
                {
                    ok = !string.IsNullOrWhiteSpace(cached["videoUrl"]?.GetValue<string>()),
                    source = "Steam Store Trailer (Cached)",
                    appId,
                    trailerName = cached["name"]?.GetValue<string>() ?? "",
                    videoUrl = cached["videoUrl"]?.GetValue<string>() ?? "",
                    microUrl = cached["microUrl"]?.GetValue<string>() ?? "",
                    thumbnailUrl = cached["thumb"]?.GetValue<string>() ?? "",
                    isDirectVideo = true,
                    youtubeSearchUrl = ytSearchUrl
                };
            }
        }

        if (!string.IsNullOrWhiteSpace(appId) && appId.All(char.IsDigit))
        {
            try
            {
                string json = await Http.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appId}&l=english");
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(appId, out var appNode) &&
                    appNode.TryGetProperty("data", out var data) &&
                    data.TryGetProperty("movies", out var movies) &&
                    movies.ValueKind == JsonValueKind.Array)
                {
                    foreach (var mv in movies.EnumerateArray())
                    {
                        string mvName = GetStr(mv, "name", "Official Trailer");
                        string thumb = GetStr(mv, "thumbnail");
                        string videoUrl = "";
                        if (mv.TryGetProperty("mp4", out var mp4))
                            videoUrl = GetStr(mp4, "max", GetStr(mp4, "480"));
                        if (string.IsNullOrWhiteSpace(videoUrl) && mv.TryGetProperty("webm", out var webm))
                            videoUrl = GetStr(webm, "max", GetStr(webm, "480"));
                        if (string.IsNullOrWhiteSpace(videoUrl))
                            videoUrl = GetStr(mv, "hls_h264");

                        string mvId = mv.TryGetProperty("id", out var idEl) ? idEl.GetRawText() : "";
                        string microUrl = !string.IsNullOrWhiteSpace(mvId) && mvId.All(char.IsDigit)
                            ? $"https://cdn.akamai.steamstatic.com/steam/apps/{mvId}/microtrailer.webm"
                            : "";

                        if (!string.IsNullOrWhiteSpace(videoUrl) || !string.IsNullOrWhiteSpace(microUrl))
                        {
                            videoUrl = videoUrl.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase);
                            var entry = new JsonObject
                            {
                                ["name"] = mvName,
                                ["videoUrl"] = !string.IsNullOrWhiteSpace(videoUrl) ? videoUrl : microUrl,
                                ["microUrl"] = microUrl,
                                ["thumb"] = thumb
                            };
                            lock (_lock)
                            {
                                _trailersCache![appId] = entry;
                                var rootObj = new JsonObject();
                                foreach (var kv in _trailersCache) rootObj[kv.Key] = kv.Value.DeepClone();
                                File.WriteAllText(_trailersCachePath, rootObj.ToJsonString(), new UTF8Encoding(false));
                            }
                            return new
                            {
                                ok = true,
                                source = "Steam Store HD Trailer",
                                appId,
                                trailerName = mvName,
                                videoUrl = entry["videoUrl"]!.GetValue<string>(),
                                microUrl,
                                thumbnailUrl = thumb,
                                isDirectVideo = !videoUrl.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase),
                                youtubeSearchUrl = ytSearchUrl
                            };
                        }
                    }
                }
            }
            catch { }
        }

        return new
        {
            ok = true,
            source = "YouTube Fallback",
            videoUrl = "",
            isDirectVideo = false,
            youtubeSearchUrl = ytSearchUrl,
            message = "No direct Steam MP4/WebM stream published for this title — click Open YouTube Trailer or paste a custom Trailer URL in Edit Game."
        };
    }

    // =========================================================================
    // 6. CUSTOM ACTIONS, PRE/POST/EXIT SCRIPTS, LIVE PLAYTIME & AUTO-CLOSE
    // =========================================================================
    public object ExecuteCustomGameAction(string gameId, string actionId)
    {
        var ov = FindOverride(gameId);
        var act = ov?.AdditionalActions.FirstOrDefault(a => a.Id.Equals(actionId, StringComparison.OrdinalIgnoreCase));
        if (act == null) return new { ok = false, message = "Custom action not found." };

        switch (act.Kind.ToLowerInvariant())
        {
            case "url":
                _runner.LaunchDetached(act.Path);
                return new { ok = true, message = $"Opened {act.Name}!" };
            case "folder":
                string dir = Directory.Exists(act.Path) ? act.Path : (Path.GetDirectoryName(act.Path) ?? act.Path);
                _runner.LaunchDetached("explorer.exe", $"\"{dir}\"");
                return new { ok = true, message = $"Opened folder for {act.Name}!" };
            case "script":
                RunUserScriptFireAndForget($"Custom Action ({act.Name})", act.Path, act.WorkingDir);
                return new { ok = true, message = $"Executed script action '{act.Name}'!" };
            default:
                if (!File.Exists(act.Path)) return new { ok = false, message = $"File not found: {act.Path}" };
                string wd = !string.IsNullOrWhiteSpace(act.WorkingDir) && Directory.Exists(act.WorkingDir)
                    ? act.WorkingDir : (Path.GetDirectoryName(act.Path) ?? "");
                _runner.LaunchDetached(act.Path, act.Arguments, wd);
                return new { ok = true, message = $"Launched '{act.Name}'!" };
        }
    }

    public async Task RunPreLaunchScriptsAsync(string gameId, string gameName, string gameDir, string exePath)
    {
        var settings = GetSettings();
        var ov = FindOverride(gameId);
        if (!string.IsNullOrWhiteSpace(settings.GlobalPreLaunchScript))
            await ExecuteHookScriptAsync("Global Pre-Launch", settings.GlobalPreLaunchScript, gameName, gameDir, exePath);
        if (!string.IsNullOrWhiteSpace(ov?.PreLaunchScript))
            await ExecuteHookScriptAsync($"{gameName} Pre-Launch", ov.PreLaunchScript, gameName, gameDir, exePath);
    }

    internal static bool PassiveEligible(JsonObject g)
    {
        static bool Flag(JsonNode? n,bool expected,bool optional=false) =>
            n==null ? optional : n is JsonValue scalar && scalar.TryGetValue<bool>(out var value) && value==expected;
        return Flag(g["isInstalled"],true) && Flag(g["isEmulatorRom"],false,true) && Flag(g["avPrimary"],true,true) &&
            !(g["id"]?.ToString()??"").TrimStart().StartsWith("rom_",StringComparison.OrdinalIgnoreCase);
    }

    internal static bool LauncherActive(string source)
    {
        string? stem=LauncherProcForSource(source);
        return !string.IsNullOrEmpty(stem) && ActiveProcessSnapshotService.IsProcessRunning(stem);
    }

    internal bool IsTrackingTarget(string target)=>target.Length!=0 && _activeSessions.ContainsKey(target);

    internal bool RegisterLaunchedSession(string gameId, string gameName, string source, string exePath, string gameDir,
        string? playniteId, DateTime requestedUtc, int pid=0, string? steamId=null, bool passive=false,int requestedLimit=0,
        bool launcherActive=true,Func<GameImage,Task>? onConfirmed=null)
    {
        string target=GameStart.Target(exePath);
        if (target.Length==0 || string.IsNullOrWhiteSpace(gameId) && string.IsNullOrWhiteSpace(gameName))return false;
        var settings=GetSettings();
        var ov=FindOverride(gameId, playniteId, steamId);
        bool wasRunning=passive || launcherActive;
        var session=new ActiveTrackedSession
        {
            GameId = string.IsNullOrWhiteSpace(gameId) ? gameName : gameId,
            GameName = gameName,
            Source = string.IsNullOrWhiteSpace(source) ? "PC" : source,
            ExePath = target,
            ProcName = Path.GetFileNameWithoutExtension(target),
            GameDir = gameDir,
            PostLaunchScript = passive ? "" : CombineScripts(settings.GlobalPostLaunchScript,ov?.PostLaunchScript),
            PostExitScript = passive ? "" : CombineScripts(ov?.PostExitScript,settings.GlobalPostExitScript),
            AutoCloseMode = passive ? "never" : ov?.AutoCloseLauncher ?? "default",
            LauncherWasRunningBefore = wasRunning,
            SteamAppId = steamId,
            RequestedLimit=requestedLimit,
            OnConfirmed=onConfirmed,
            RequestedUtc = requestedUtc,
            Pid = pid
        };
        if(!_activeSessions.TryAdd(target,session))return false;
        if(!passive && pid>0 && GameStart.Find(target,requestedUtc,pid) is { } observed)
            ConfirmGame(session,observed,DateTime.UtcNow);
        return true;
    }

    private void ConfirmGame(ActiveTrackedSession sess,GameImage image,DateTime now)
    {
        lock(sess)
        {
            if(sess.SawProcessAlive)return;
            GameCapProfiles.Attach(image,sess.RequestedLimit);
            sess.Pid=image.Pid;
            sess.ImageStartedUtc=image.StartedUtc;
            sess.StartUtc=now;
            sess.LastSeenAliveUtc=now;
            sess.SawProcessAlive=true;
        }
        if(sess.OnConfirmed is {} callback)
            _=Task.Run(async ()=>
            {
                try
                {
                    if(GameStart.Find(image.Path,default,image.Pid,image.StartedUtc)!=null)
                        await callback(image);
                }
                catch(Exception ex){_runner.Log("Game recipe","Could not confirm all optional changes.",ex.Message,true);}
            });
        _achJournal.RecordGameLaunched(sess.GameId,sess.GameName,sess.GameDir,sess.SteamAppId);
        InvalidateAllGameCaches();
        LiveEventBus.Emit(category:"action_applied",title:"Game process confirmed",
            summary:$"{sess.GameName} · PID {sess.Pid}",severity:"info",source:"Playtime",
            refreshTargets:new[] {"games","dashboard"},suppressPopup:true);
    }

    private static string CombineScripts(string? a, string? b)
    {
        bool ha = !string.IsNullOrWhiteSpace(a);
        bool hb = !string.IsNullOrWhiteSpace(b);
        if (ha && hb) return a!.Trim() + Environment.NewLine + b!.Trim();
        return ha ? a!.Trim() : (hb ? b!.Trim() : "");
    }

    private async Task ExecuteHookScriptAsync(string label, string scriptBodyOrPath, string gameName, string gameDir, string exePath)
    {
        if (string.IsNullOrWhiteSpace(scriptBodyOrPath)) return;
        try
        {
            string trimmed = scriptBodyOrPath.Trim();
            string tempScript = Path.Combine(Path.GetTempPath(), $"ucc_hook_{Guid.NewGuid():N}.ps1");
            string content = File.Exists(trimmed) && trimmed.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
                ? File.ReadAllText(trimmed)
                : trimmed;
            string preamble = $"$env:UCC_GAME_NAME = '{gameName.Replace("'", "''")}'; $env:UCC_GAME_DIR = '{gameDir.Replace("'", "''")}'; $env:UCC_GAME_EXE = '{exePath.Replace("'", "''")}';\r\n";
            await File.WriteAllTextAsync(tempScript, preamble + content, new UTF8Encoding(false));
            try
            {
                await _runner.RunPsScriptAsync(tempScript, null, 20000, true, $"Playnite Hook: {label}");
            }
            finally
            {
                try { File.Delete(tempScript); } catch { }
            }
        }
        catch (Exception ex)
        {
            _runner.Log("Script Hook", $"{label} error: {ex.Message}", "", true);
        }
    }

    private void RunUserScriptFireAndForget(string label, string scriptOrPath, string workingDir)
    {
        _ = Task.Run(() => ExecuteHookScriptAsync(label, scriptOrPath, label, workingDir, ""));
    }

    private volatile bool _passiveSessionTrackingEnabled = true;
    public bool GetPassiveSessionTrackingEnabled() => _passiveSessionTrackingEnabled;
    public void SetPassiveSessionTrackingEnabled(bool enabled)
    {
        _passiveSessionTrackingEnabled = enabled;
        try
        {
            var st = GetSettings();
            if (st.PassiveSessionTrackingEnabled != enabled)
            {
                st.PassiveSessionTrackingEnabled = enabled;
                SaveSettings(st);
            }
        }
        catch { }
    }

    private async Task SessionMonitorLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(2500, ct);
                if (!_passiveSessionTrackingEnabled && _activeSessions.IsEmpty) continue;
                var now = DateTime.UtcNow;
                var snapshot = ActiveProcessSnapshotService.Shared.GetSnapshot(1000);
                if (_passiveSessionTrackingEnabled && (now - _lastPassiveExeScanUtc).TotalSeconds >= 10 && _gamesSvc != null)
                {
                    _lastPassiveExeScanUtc = now;
                    try
                    {
                        foreach (var g in _gamesSvc.GetAllGames(false))
                        {
                            if(!PassiveEligible(g))continue;
                            string gid=g["id"]?.ToString()??"";
                            string target=GameStart.Target(g["exe"]?.ToString());
                            if (gid.Length==0 || target.Length==0 || IsTrackingTarget(target) ||
                                !snapshot.IsRunning(target))continue;
                            using var hold=GameStart.Reserve(target);
                            if(hold==null || IsTrackingTarget(target) || GameStart.Find(target,default,snapshot:snapshot) is not { } image)continue;
                            RegisterLaunchedSession(gid,g["name"]?.ToString()??Path.GetFileNameWithoutExtension(target),
                                g["source"]?.ToString()??"PC",target,g["dir"]?.ToString()??"",
                                g["playniteId"]?.ToString(),image.StartedUtc,image.Pid,g["steamAppId"]?.ToString(),true);
                        }
                    }
                    catch { }
                }
                foreach (var kv in _activeSessions.ToArray())
                {
                    var sess=kv.Value;
                    GameImage? match;
                    lock(sess)
                    {
                        match=GameStart.Find(sess.ExePath,sess.RequestedUtc,sess.Pid,sess.ImageStartedUtc,snapshot);
                        if(!sess.SawProcessAlive && !match.HasValue && sess.Pid>0)
                            match=GameStart.Find(sess.ExePath,sess.RequestedUtc,snapshot:snapshot);
                    }
                    if (match is { } image)
                    {
                        if (!sess.SawProcessAlive) ConfirmGame(sess,image,now);
                        sess.LastSeenAliveUtc = now;

                        if (!sess.PostLaunchRan)
                        {
                            sess.PostLaunchRan = true;
                            if (!string.IsNullOrWhiteSpace(sess.PostLaunchScript))
                                _ = ExecuteHookScriptAsync($"{sess.GameName} Post-Launch", sess.PostLaunchScript, sess.GameName, sess.GameDir, sess.ExePath);
                        }

                        // Sample live FPS & GPU temp from GameMetricsOverlayService if active
                        if (_metricsOverlay != null)
                        {
                            try
                            {
                                var live = _metricsOverlay.GetLiveSnapshot();
                                if (live.ActiveProcessId!=sess.Pid || !GameStart.CurrentFrame(live.Reading,sess.Pid,sess.LastFrameAt,Environment.TickCount64))continue;
                                sess.LastFrameAt=live.Reading.At;
                                sess.FpsSamples.Add(live.Reading.Fps);
                                if (live.Low1Fps > 1 && double.IsFinite(live.Low1Fps))
                                    sess.OnePctSamples.Add(live.Low1Fps);
                                if (live.GpuTemp is double gt && gt > sess.MaxGpuTempC)
                                    sess.MaxGpuTempC = gt;
                            }
                            catch { }
                        }
                    }
                    else
                    {
                        // Give Steam/Epic/launcher stubs up to 35s to spawn the game, and 10s grace after last seen alive
                        double sinceStart = (now - sess.RequestedUtc).TotalSeconds;
                        double sinceAlive = (now - sess.LastSeenAliveUtc).TotalSeconds;
                        bool timedOutWaitingForSpawn = !sess.SawProcessAlive && sinceStart >= 90;
                        bool exitedAfterRunning = sess.SawProcessAlive && sinceAlive >= 10;

                        if (timedOutWaitingForSpawn || exitedAfterRunning)
                        {
                            _activeSessions.TryRemove(kv.Key, out _);
                            if (exitedAfterRunning)
                                await FinalizeCompletedSessionAsync(sess);
                            else
                                LiveEventBus.Emit(category:"action_applied",title:"Game start unconfirmed",
                                    summary:$"{sess.GameName} · no matching process in 90 s. No playtime added.",severity:"warning",
                                    source:"Playtime",refreshTargets:new[] {"games","dashboard"});
                        }
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private async Task FinalizeCompletedSessionAsync(ActiveTrackedSession sess)
    {
        GameCapProfiles.Forget(sess.Pid,sess.ImageStartedUtc);
        DateTime endUtc = sess.LastSeenAliveUtc;
        int durSec = Math.Max(0, (int)Math.Round((endUtc - sess.StartUtc).TotalSeconds));
        long startTs = new DateTimeOffset(sess.StartUtc).ToUnixTimeSeconds();
        long endTs = new DateTimeOffset(endUtc).ToUnixTimeSeconds();

        var rec = new GamePlaySession
        {
            GameId = sess.GameId,
            GameName = sess.GameName,
            Source = sess.Source,
            StartTs = startTs,
            EndTs = endTs,
            StartIso = sess.StartUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            EndIso = endUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            DurationSec = durSec,
            AvgFps = sess.FpsSamples.Count > 0 ? Math.Round(sess.FpsSamples.Average(), 1) : 0,
            OnePctLow = sess.OnePctSamples.Count > 0 ? Math.Round(sess.OnePctSamples.Average(), 1) : 0,
            MaxGpuTempC = Math.Round(sess.MaxGpuTempC, 1)
        };

        var db = GetPlaytimeDb();
        lock (_lock)
        {
            db.Sessions.Insert(0, rec);
            if (!db.Totals.TryGetValue(sess.GameId, out var agg))
            {
                agg = new LocalPlaytimeAggregate { GameId = sess.GameId, GameName = sess.GameName };
                db.Totals[sess.GameId] = agg;
            }
            agg.GameName = sess.GameName;
            agg.TrackedSeconds += durSec;
            agg.PlayCount += 1;
            agg.LastPlayedTs = Math.Max(agg.LastPlayedTs, endTs);
            SavePlaytimeDbLocked();
        }

        _runner.Log("Playtime", $"Logged session for {sess.GameName}: {Math.Round(durSec / 60.0, 1)} min" + (rec.AvgFps > 0 ? $" ({rec.AvgFps} AVG FPS)" : ""));
        InvalidateAllGameCaches();

        if (_hydraParity != null)
        {
            _ = Task.Run(async () =>
            {
                try { await _hydraParity.OnGameSessionExitedAutoBackupAsync(sess.GameId, sess.GameName, sess.Source, sess.GameDir); }
                catch { }
            });
        }

        if (!string.IsNullOrWhiteSpace(sess.PostExitScript))
            await ExecuteHookScriptAsync($"{sess.GameName} Post-Exit", sess.PostExitScript, sess.GameName, sess.GameDir, sess.ExePath);

        // Auto-Close Third-Party Store Clients if enabled
        var settings = GetSettings();
        bool shouldAutoClose = sess.AutoCloseMode.Equals("always", StringComparison.OrdinalIgnoreCase)
            || (!sess.AutoCloseMode.Equals("never", StringComparison.OrdinalIgnoreCase) && settings.AutoCloseStoreClients);
        if (shouldAutoClose && !sess.LauncherWasRunningBefore)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(settings.AutoCloseGraceSec, 3, 120)));
                if (!_activeSessions.IsEmpty) return; // another game is running
                TryAutoCloseLauncherForSource(sess.Source, settings);
            });
        }
    }

    private static string? LauncherProcForSource(string source)
    {
        if (source.Contains("Epic", StringComparison.OrdinalIgnoreCase)) return "EpicGamesLauncher";
        if (source.Contains("EA", StringComparison.OrdinalIgnoreCase)) return "EADesktop";
        if (source.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase)) return "upc";
        if (source.Contains("GOG", StringComparison.OrdinalIgnoreCase)) return "GalaxyClient";
        if (source.Contains("Battle.net", StringComparison.OrdinalIgnoreCase)) return "Battle.net";
        if (source.Contains("Amazon", StringComparison.OrdinalIgnoreCase)) return "Amazon Games";
        return null;
    }

    private void TryAutoCloseLauncherForSource(string source, PlayniteGlobalSettings s)
    {
        string[] procs = source.Contains("Epic", StringComparison.OrdinalIgnoreCase) && s.CloseEpic ? new[] { "EpicGamesLauncher" }
            : source.Contains("EA", StringComparison.OrdinalIgnoreCase) && s.CloseEa ? new[] { "EADesktop" }
            : source.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase) && s.CloseUbisoft ? new[] { "upc", "UbisoftConnect" }
            : source.Contains("GOG", StringComparison.OrdinalIgnoreCase) && s.CloseGog ? new[] { "GalaxyClient" }
            : source.Contains("Battle.net", StringComparison.OrdinalIgnoreCase) && s.CloseBattleNet ? new[] { "Battle.net" }
            : source.Contains("Amazon", StringComparison.OrdinalIgnoreCase) && s.CloseAmazon ? new[] { "Amazon Games" }
            : Array.Empty<string>();

        int closed = 0;
        foreach (var pn in procs)
        {
            foreach (var p in Process.GetProcessesByName(pn))
            {
                try
                {
                    if (!p.CloseMainWindow())
                        p.Kill();
                    closed++;
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        if (closed > 0)
            _runner.Log("Auto-Close Client", $"Closed background {source} launcher client after game exit.");
    }

    public object GetPlaytimeAndSessions(string? gameId = null, int limit = 80)
    {
        var db = GetPlaytimeDb();
        lock (_lock)
        {
            var sessions = string.IsNullOrWhiteSpace(gameId)
                ? db.Sessions.Take(limit).ToList()
                : db.Sessions.Where(s => s.GameId.Equals(gameId, StringComparison.OrdinalIgnoreCase)).Take(limit).ToList();
            db.Totals.TryGetValue(gameId ?? "", out var agg);
            return new
            {
                ok = true,
                pendingLaunches = _activeSessions.Values.Where(a => !a.SawProcessAlive).Select(a => new
                {
                    a.GameId,a.GameName,a.Source,a.RequestedUtc
                }).ToList(),
                activeSessions = _activeSessions.Values.Where(a => a.SawProcessAlive).Select(a => new
                {
                    a.GameId,
                    a.GameName,
                    a.Source, a.Pid,
                    runningSec = (int)(DateTime.UtcNow - a.StartUtc).TotalSeconds
                }).ToList(),
                aggregate = agg,
                totalTrackedGames = db.Totals.Count,
                totalSessionsCount = db.Sessions.Count,
                sessions
            };
        }
    }

    // =========================================================================
    // 7. MERGE OVERRIDES & LOCAL PLAYTIME INTO EVERY LIBRARY CARD (O(1) LOOKUP)
    // =========================================================================
    // Keep every source record addressable. Only the library projection groups aliases.
    public void DescribeSharedLaunchTargets(List<JsonObject> cards)
    {
        var database = GetPlaytimeDb();
        GamePlaySession[] sessions;
        lock (_lock) sessions = database.Sessions.ToArray();
        DescribeTargets(cards, sessions);
    }

    public static void DescribeTargets(IEnumerable<JsonObject> cards, IEnumerable<GamePlaySession> sessions)
    {
        static string? Target(JsonObject card)
        {
            if (card["isInstalled"]?.GetValue<bool>() != true || card["isHidden"]?.GetValue<bool>() == true ||
                card["isEmulatorRom"]?.GetValue<bool>() == true || card["isCustomGame"]?.GetValue<bool>() == true)
                return null;
            var exe = card["exe"]?.ToString();
            if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                return string.Join('\0', Path.GetFullPath(exe).ToUpperInvariant(), card["exeArgs"]?.ToString(),
                    card["launchArgs"]?.ToString(), card["arguments"]?.ToString());
            }
            catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return null; }
        }

        foreach (var group in cards.GroupBy(Target).Where(g => g.Key != null && g.Count() > 1))
        {
            var members = group.ToList();
            var primary = members.OrderByDescending(c => c["profileFile"] != null)
                .ThenByDescending(c => c["playtimeHours"]?.GetValue<double>() ?? 0)
                .ThenBy(c => c["id"]?.ToString(), StringComparer.Ordinal).First();
            var ids = members.Select(c => c["id"]!.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var spans = sessions.Where(s => ids.Contains(s.GameId) && s.EndTs > s.StartTs && s.StartTs > 0)
                .OrderBy(s => s.StartTs).ToList();
            long seconds = 0, end = 0;
            int count = 0;
            foreach (var span in spans)
            {
                if (span.StartTs >= end) count++;
                seconds += Math.Max(0, span.EndTs - Math.Max(span.StartTs, end));
                end = Math.Max(end, span.EndTs);
            }
            // Session history can be pruned. Preserve historical totals without adding two
            // copies of the same imported library, or counting overlapping intervals twice.
            long retained = members.Max(c => c["trackedSeconds"]?.GetValue<long>() ?? 0);
            seconds = Math.Max(seconds, retained);
            double hours = members.Max(c => c["playtimeHours"]?.GetValue<double>() ?? 0);
            double local = seconds / 3600d;
            double imported = members.Max(c => c["source"]?.ToString() == "Steam" ? 0 : c["importedHours"]?.GetValue<double>() ?? 0);
            foreach (var c in members)
            {
                c["sharedTargetId"] = primary["id"]!.ToString();
                c["sharedSeconds"] = seconds;
                c["sharedPlayCount"] = Math.Max(count, members.Max(m => m["playCount"]?.GetValue<int>() ?? 0));
                c["sharedHours"] = primary["manualPlaytime"]?.GetValue<double>() ?? Math.Max(hours, Math.Round(imported + local, 1));
            }
        }
    }

    public void ApplyOverridesAndPlaytimeToCard(JsonObject g)
    {
        string id = g["id"]?.GetValue<string>() ?? "";
        string pnId = g["playniteId"]?.GetValue<string>() ?? "";
        string stId = g["steamAppId"]?.GetValue<string>() ?? "";
        string name = g["name"]?.GetValue<string>() ?? "";

        var ov = FindOverride(id, pnId, stId);
        var ptDb = GetPlaytimeDb();
        LocalPlaytimeAggregate? agg = null;
        lock (_lock)
        {
            if (!ptDb.Totals.TryGetValue(id, out agg) && !string.IsNullOrWhiteSpace(pnId))
                ptDb.Totals.TryGetValue(pnId, out agg);
        }

        double baseHrs = g["playtimeHours"]?.GetValue<double>() ?? 0;
        double trackedHrs = agg != null ? Math.Round(agg.TrackedSeconds / 3600.0, 2) : 0;
        string src = g["source"]?.GetValue<string>() ?? "PC";
        // For Steam games Steam tracks playtime natively; for DRM-free/non-Steam/emulators add or max local tracked hours
        double combinedHrs = src.Equals("Steam", StringComparison.OrdinalIgnoreCase)
            ? Math.Round(Math.Max(baseHrs, trackedHrs), 1)
            : Math.Round(baseHrs + trackedHrs, 1);

        if (ov?.ManualPlaytimeHours is { } manualHrs)
            combinedHrs = manualHrs;

        g["playtimeHours"] = combinedHrs;
        g["localTrackedHours"] = Math.Round(trackedHrs, 2);
        g["trackedSeconds"] = agg?.TrackedSeconds ?? 0L;
        g["importedHours"] = baseHrs;
        if (ov?.ManualPlaytimeHours is { } manual) g["manualPlaytime"] = manual;
        g["playCount"] = agg?.PlayCount ?? (combinedHrs > 0 ? 1 : 0);

        if (agg is { LastPlayedTs: > 100000 })
        {
            long curTs = g["lastPlayedTs"]?.GetValue<long>() ?? 0;
            if (agg.LastPlayedTs > curTs)
            {
                g["lastPlayedTs"] = agg.LastPlayedTs;
                g["lastPlayed"] = DateTimeOffset.FromUnixTimeSeconds(agg.LastPlayedTs).LocalDateTime.ToString("yyyy-MM-dd");
            }
        }

        g["isHidden"] = ov?.Hidden ?? false;
        g["hasOverride"] = ov != null;
        g["sortTitle"] = !string.IsNullOrWhiteSpace(ov?.SortTitle) ? ov.SortTitle : name;
        g["launchArgs"] = ov?.LaunchArgs ?? (g["launchArgs"]?.GetValue<string>() ?? "");
        g["workingDir"] = ov?.WorkingDir ?? (g["workingDir"]?.GetValue<string>() ?? "");
        g["series"] = ov?.Series ?? "";
        g["hasCustomArt"] = !string.IsNullOrWhiteSpace(ov?.CoverArt) || !string.IsNullOrWhiteSpace(ov?.HeroArt) || !string.IsNullOrWhiteSpace(ov?.LogoArt);
        g["customActionsCount"] = ov?.AdditionalActions?.Count ?? 0;
        if (ov?.AdditionalActions is { Count: > 0 })
            g["additionalActions"] = JsonSerializer.SerializeToNode(ov.AdditionalActions);
        else
            g["additionalActions"] = new JsonArray();

        if (ov == null) return;

        if (!string.IsNullOrWhiteSpace(ov.CustomTitle)) g["name"] = ov.CustomTitle;
        if (!string.IsNullOrWhiteSpace(ov.CustomSource)) g["source"] = ov.CustomSource;
        if (!string.IsNullOrWhiteSpace(ov.CustomDir)) g["dir"] = ov.CustomDir;
        if (!string.IsNullOrWhiteSpace(ov.CustomExe))
        {
            g["exe"] = ov.CustomExe;
            g["exeName"] = Path.GetFileName(ov.CustomExe);
            g["procName"] = Path.GetFileNameWithoutExtension(ov.CustomExe);
        }
        if (ov.ReleaseYear is > 1950) g["releaseYear"] = ov.ReleaseYear.Value;
        if (!string.IsNullOrWhiteSpace(ov.Developer)) g["developer"] = ov.Developer;
        if (!string.IsNullOrWhiteSpace(ov.Publisher)) g["publisher"] = ov.Publisher;
        if (!string.IsNullOrWhiteSpace(ov.Esrb)) g["esrb"] = ov.Esrb;
        if (!string.IsNullOrWhiteSpace(ov.Pegi)) g["pegi"] = ov.Pegi;
        if (!string.IsNullOrWhiteSpace(ov.Usk)) g["usk"] = ov.Usk;
        if (ov.MetacriticScore is > 0) g["metacriticScore"] = ov.MetacriticScore.Value;
        if (ov.EstHours is > 0) g["estHours"] = ov.EstHours.Value;
        if (!string.IsNullOrWhiteSpace(ov.Summary)) g["summary"] = ov.Summary;
        if (ov.Genres is { Count: > 0 }) g["genres"] = new JsonArray(ov.Genres.Select(x => (JsonNode)x).ToArray());
        if (ov.Tags is { Count: > 0 }) g["tags"] = new JsonArray(ov.Tags.Select(x => (JsonNode)x).ToArray());
    }

    // =========================================================================
    // 8. 1-CLICK PLAYNITE-STYLE LIBRARY BACKUP, RESTORE & CSV/JSON EXPORT
    // =========================================================================
    public string GetBackupFolder()
    {
        bool isTempIsolated = _ccDir.Contains(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) || PcProfileManager.PortableIsolatedMode;
        string saveRoot = PcProfileManager.Current.ResolveSaveBackupRoot();
        string preferred = (!isTempIsolated && !string.IsNullOrWhiteSpace(saveRoot))
            ? Path.Combine(saveRoot, "UCC-LibraryBackups")
            : Path.Combine(_ccDir, "LibraryBackups");
        Directory.CreateDirectory(preferred);
        return preferred;
    }

    private static readonly string[] BackupJsonFiles =
    {
        "game-overrides.json", "custom-games.json", "emulators-config.json", "rom-library.json",
        "playtime-sessions.json", "playnite-settings.json", "standalone-cloud-games.json",
        "ucc-migrated-library-snapshot.json", "epic-art-index.json",
        "games-user-state.json", "entertainment-ledger.json", "taste-weights.json",
        "collections-db.json", "user-collections.json", "saved-library.json",
        "per-item-optimal-overrides.json", "imported-graphics-guides.json",
        "couple-taste-model-v2.json", "cinema-user-state.json", "tv-series-tracker.json",
        "dynamic-collections.json", "user-customization.json", "user-ui-prefs.json",
        "hydra-sources-config.json", "hydra-savesync-config.json", "hydra-theme-config.json", "hydra-gamer-profile.json"
    };

    public void AttachHydraParity(HydraParityService hydraParity)
    {
        _hydraParity = hydraParity;
        _gamesSvc?.AttachHydraParity(hydraParity);
    }

    public object MigrateAndRetirePlaynite(bool retire = true)
    {
        string flagPath = Path.Combine(_ccDir, "playnite-retired.flag");
        string appDataPn = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Playnite");

        if (!retire)
        {
            if (File.Exists(flagPath)) File.Delete(flagPath);
            var stRe = GetSettings();
            stRe.PlayniteRetired = false;
            SaveSettings(stRe);
            return new { ok = true, playniteRetired = false, message = "Re-enabled Playnite background integration flag." };
        }

        int totalGamesMigrated = 0;
        int cloudNonSteamMigrated = 0;
        int epicArtMigrated = 0;
        int localArtFilesCopied = 0;
        int logosCopied = 0;
        int successStoryCopied = 0;
        double freedRamMb = 0;

        // 1. Permanently migrate ultimate_library_snapshot.json -> ControlCenter\ucc-migrated-library-snapshot.json
        //    AND populate standalone-cloud-games.json with all uninstalled cloud titles across Epic, Ubisoft, GOG & Steam!
        string srcSnap = Path.Combine(appDataPn, @"ExtensionsData\ultimate_library_snapshot.json");
        string dstSnap = Path.Combine(_ccDir, "ucc-migrated-library-snapshot.json");
        var nonSteamIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (File.Exists(srcSnap))
        {
            File.Copy(srcSnap, dstSnap, overwrite: true);
        }

        string activeSnap = File.Exists(dstSnap) ? dstSnap : srcSnap;
        if (File.Exists(activeSnap))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(activeSnap)) is JsonArray arr)
                {
                    var cloudEntries = new List<StandaloneCloudGameEntry>();
                    foreach (var s in arr.OfType<JsonObject>())
                    {
                        totalGamesMigrated++;
                        string id = s["id"]?.GetValue<string>() ?? "";
                        string name = s["name"]?.GetValue<string>() ?? "";
                        string src = s["source"]?.GetValue<string>() ?? "PC";
                        string gid = s["gameId"]?.GetValue<string>() ?? "";
                        bool inst = s["isInstalled"]?.GetValue<bool>() ?? false;
                        double hrs = Math.Round((s["playtimeSec"]?.GetValue<double>() ?? 0) / 3600.0, 1);
                        long lastTs = AchievementsAndJournalService.ParseIsoOrDateToUnix(s["lastActivity"]?.GetValue<string>());

                        if (!src.Equals("Steam", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(id))
                            nonSteamIds.Add(id);

                        if (!inst && !string.IsNullOrWhiteSpace(name))
                        {
                            if (!src.Equals("Steam", StringComparison.OrdinalIgnoreCase)) cloudNonSteamMigrated++;
                            cloudEntries.Add(new StandaloneCloudGameEntry
                            {
                                Id = !string.IsNullOrWhiteSpace(id) ? id : $"cloud_{NormId(src)}_{NormId(name)}",
                                StoreGameId = gid,
                                SteamAppId = src.Equals("Steam", StringComparison.OrdinalIgnoreCase) && gid.All(char.IsDigit) ? gid : "",
                                Name = name,
                                Source = src,
                                PlaytimeHours = hrs,
                                LastPlayedTs = lastTs
                            });
                        }
                    }

                    lock (_lock)
                    {
                        _cloudGames = cloudEntries;
                        SaveStandaloneCloudGamesLocked();
                    }
                }
            }
            catch { }
        }

        // 2. Permanently index all 307 Epic Store Cover & Hero CDN URLs -> ControlCenter\epic-art-index.json
        string epicCacheDir = Path.Combine(appDataPn, @"ExtensionsData\00000002-dbd1-46c6-b5d0-b1ba559d10e4\catalogcache");
        if (Directory.Exists(epicCacheDir))
        {
            var epicIdx = new JsonObject();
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
                                if (t.Equals("DieselGameBoxTall", StringComparison.OrdinalIgnoreCase) || t.Equals("OfferImageTall", StringComparison.OrdinalIgnoreCase)) tall = u;
                                else if (t.Equals("DieselGameBox", StringComparison.OrdinalIgnoreCase) || t.Equals("OfferImageWide", StringComparison.OrdinalIgnoreCase) || t.Equals("DieselStoreFrontWide", StringComparison.OrdinalIgnoreCase)) wide = u;
                                else if (string.IsNullOrEmpty(tall) && t.Equals("Thumbnail", StringComparison.OrdinalIgnoreCase)) tall = u;
                            }
                        }
                        if (string.IsNullOrEmpty(tall) && string.IsNullOrEmpty(wide)) continue;
                        if (string.IsNullOrEmpty(tall)) tall = wide;
                        if (string.IsNullOrEmpty(wide)) wide = tall;

                        JsonObject MkPair() => new() { ["cover"] = tall, ["hero"] = wide };
                        string cid = entry["id"]?.GetValue<string>() ?? "";
                        string ns = entry["namespace"]?.GetValue<string>() ?? "";
                        string title = entry["title"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrWhiteSpace(cid)) { epicIdx[cid] = MkPair(); epicArtMigrated++; }
                        if (!string.IsNullOrWhiteSpace(ns) && !epicIdx.ContainsKey(ns)) epicIdx[ns] = MkPair();
                        string normTitle = Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]+", "");
                        if (!string.IsNullOrWhiteSpace(normTitle) && !epicIdx.ContainsKey("title:" + normTitle))
                            epicIdx["title:" + normTitle] = MkPair();
                        if (entry["releaseInfo"] is JsonArray rels)
                        {
                            foreach (var r in rels.OfType<JsonObject>())
                            {
                                string appId = r["appId"]?.GetValue<string>() ?? "";
                                if (!string.IsNullOrWhiteSpace(appId)) epicIdx[appId] = MkPair();
                            }
                        }
                    }
                }
                catch { }
            }
            if (epicIdx.Count > 0)
                File.WriteAllText(Path.Combine(_ccDir, "epic-art-index.json"), epicIdx.ToJsonString(), new UTF8Encoding(false));
        }

        // 3. Copy non-Steam local cover/hero artwork + ExtraMetadata transparent logos into ControlCenter\migrated-art-vault\
        string pnFilesRoot = Path.Combine(appDataPn, @"library\files");
        string vaultFilesRoot = Path.Combine(_ccDir, @"migrated-art-vault\files");
        if (Directory.Exists(pnFilesRoot))
        {
            foreach (var guid in nonSteamIds)
            {
                string srcDir = Path.Combine(pnFilesRoot, guid);
                if (!Directory.Exists(srcDir)) continue;
                string dstDir = Path.Combine(vaultFilesRoot, guid);
                Directory.CreateDirectory(dstDir);
                foreach (var img in Directory.EnumerateFiles(srcDir))
                {
                    string dstImg = Path.Combine(dstDir, Path.GetFileName(img));
                    if (!File.Exists(dstImg)) File.Copy(img, dstImg, overwrite: false);
                    localArtFilesCopied++;
                }
            }
        }

        string pnExtraGames = Path.Combine(appDataPn, @"ExtraMetadata\games");
        string vaultLogosRoot = Path.Combine(_ccDir, @"migrated-art-vault\logos");
        if (Directory.Exists(pnExtraGames))
        {
            foreach (var gDir in Directory.EnumerateDirectories(pnExtraGames))
            {
                string logo = Path.Combine(gDir, "Logo.png");
                if (!File.Exists(logo)) continue;
                string guid = Path.GetFileName(gDir);
                string dstDir = Path.Combine(vaultLogosRoot, guid);
                Directory.CreateDirectory(dstDir);
                string dstLogo = Path.Combine(dstDir, "Logo.png");
                if (!File.Exists(dstLogo)) File.Copy(logo, dstLogo, overwrite: false);
                logosCopied++;
            }
        }

        // 4. Copy all SuccessStory achievement JSONs -> ControlCenter\success-story-vault\
        string ssSrc = Path.Combine(appDataPn, @"ExtensionsData\cebe6d32-8c46-4459-b993-5a5189d60788\SuccessStory");
        string ssDst = Path.Combine(_ccDir, "success-story-vault");
        if (Directory.Exists(ssSrc))
        {
            Directory.CreateDirectory(ssDst);
            foreach (var f in Directory.EnumerateFiles(ssSrc, "*.json"))
            {
                File.Copy(f, Path.Combine(ssDst, Path.GetFileName(f)), overwrite: true);
                successStoryCopied++;
            }
        }

        // 5. Disable Playnite auto-start & close-to-tray in %APPDATA%\Playnite\config.json + Windows Run registry
        string pnConfigPath = Path.Combine(appDataPn, "config.json");
        if (File.Exists(pnConfigPath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(pnConfigPath)) is JsonObject cfgObj)
                {
                    cfgObj["StartOnBoot"] = false;
                    cfgObj["StartOnBootClosedToTray"] = false;
                    cfgObj["CloseToTray"] = false;
                    cfgObj["MinimizeToTray"] = false;
                    cfgObj["EnableTray"] = false;
                    File.WriteAllText(pnConfigPath, cfgObj.ToJsonString(UccJson.Indented), new UTF8Encoding(false));
                }
            }
            catch { }
        }
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            runKey?.DeleteValue("Playnite", throwOnMissingValue: false);
        }
        catch { }

        // 6. Write playnite-retired.flag so Switch-CouchTvMode.ps1 & UCC never spawn Playnite in the background
        File.WriteAllText(flagPath, $"Retired at {DateTime.Now:yyyy-MM-dd HH:mm:ss}", new UTF8Encoding(false));

        // 7. Measure & shut down Playnite.DesktopApp, Playnite.FullscreenApp & all Playnite.BrowserProcess CEF workers
        foreach (var procName in new[] { "Playnite.DesktopApp", "Playnite.FullscreenApp", "Playnite.BrowserProcess" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { freedRamMb += p.WorkingSet64 / (1024.0 * 1024.0); } catch { }
                finally { p.Dispose(); }
            }
        }

        string pnExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Playnite\Playnite.DesktopApp.exe");
        if (File.Exists(pnExe) && ActiveProcessSnapshotService.IsProcessRunning("Playnite.DesktopApp", maxAgeMs: 0))
        {
            try { Process.Start(new ProcessStartInfo(pnExe, "--shutdown") { UseShellExecute = false, CreateNoWindow = true })?.WaitForExit(3000); } catch { }
        }

        foreach (var procName in new[] { "Playnite.DesktopApp", "Playnite.FullscreenApp", "Playnite.BrowserProcess" })
        {
            foreach (var p in Process.GetProcessesByName(procName))
            {
                try { p.Kill(); } catch { }
                finally { p.Dispose(); }
            }
        }

        freedRamMb = Math.Round(freedRamMb, 1);
        var st = GetSettings();
        st.PlayniteRetired = true;
        st.PlayniteMigratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        SaveSettings(st);
        InvalidateAllGameCaches();

        _runner.Log("Playnite Retired", $"Migrated {totalGamesMigrated} games ({cloudNonSteamMigrated} non-Steam cloud, {localArtFilesCopied} local art, {logosCopied} logos, {successStoryCopied} SuccessStory files) & freed {freedRamMb} MB RAM!");
        return new
        {
            ok = true,
            playniteRetired = true,
            totalGamesMigrated,
            cloudNonSteamMigrated,
            epicArtMigrated,
            localArtFilesCopied,
            logosCopied,
            successStoryCopied,
            freedRamMb,
            message = $"Migrated {totalGamesMigrated} games ({cloudNonSteamMigrated} Epic/Ubisoft/GOG cloud titles, {localArtFilesCopied} cover/hero files, {logosCopied} logos & {successStoryCopied} achievement files) into UCC's standalone vault, disabled Playnite tray/auto-start, and freed {freedRamMb} MB of RAM!"
        };
    }

    public object ListLibraryBackups()
    {
        string dir = GetBackupFolder();
        var items = Directory.EnumerateFiles(dir, "UCC-Library-Backup-*.zip")
            .Select(f =>
            {
                var fi = new FileInfo(f);
                return new
                {
                    fileName = fi.Name,
                    fullPath = fi.FullName,
                    sizeMb = Math.Round(fi.Length / (1024.0 * 1024.0), 2),
                    createdAt = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")
                };
            })
            .OrderByDescending(x => x.createdAt)
            .ToList();
        return new { ok = true, backupDir = dir, count = items.Count, backups = items };
    }

    public object CreateLibraryBackupZip()
    {
        string dir = GetBackupFolder();
        string zipPath = Path.Combine(dir, $"UCC-Library-Backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        int includedFiles = 0;

        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (var fn in BackupJsonFiles)
            {
                string src = Path.Combine(_ccDir, fn);
                if (!File.Exists(src)) continue;
                zip.CreateEntryFromFile(src, fn, CompressionLevel.Optimal);
                includedFiles++;
            }

            string parentJournal = Path.Combine(ProcessRunner.GameToolsDir, "couple-journal.json");
            if (File.Exists(parentJournal))
            {
                zip.CreateEntryFromFile(parentJournal, "parent-root/couple-journal.json", CompressionLevel.Optimal);
                includedFiles++;
            }

            if (Directory.Exists(_customArtDir))
            {
                foreach (var art in Directory.EnumerateFiles(_customArtDir))
                {
                    zip.CreateEntryFromFile(art, $"custom-game-art/{Path.GetFileName(art)}", CompressionLevel.Fastest);
                    includedFiles++;
                }
            }
        }

        _runner.Log("Library Backup", $"Created portable library backup: {zipPath} ({includedFiles} files)");
        return new
        {
            ok = true,
            zipPath,
            includedFiles,
            backups = ListLibraryBackups(),
            message = $"Backed up {includedFiles} library databases & custom artwork files to {zipPath}!"
        };
    }

    public object RestoreLibraryBackupZip(string zipPath)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return new { ok = false, message = $"Backup archive not found: {zipPath}" };

        string fullCcRoot = Path.GetFullPath(_ccDir) + Path.DirectorySeparatorChar;
        var allowedRoots = BackupJsonFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        int restored = 0;

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string normEntry = entry.FullName.Replace('\\', '/');
                if (normEntry.Equals("parent-root/couple-journal.json", StringComparison.OrdinalIgnoreCase))
                {
                    string pjDest = Path.Combine(ProcessRunner.GameToolsDir, "couple-journal.json");
                    entry.ExtractToFile(pjDest, overwrite: true);
                    restored++;
                    continue;
                }
                bool allowed = allowedRoots.Contains(normEntry)
                            || normEntry.StartsWith("custom-game-art/", StringComparison.OrdinalIgnoreCase);
                if (!allowed) continue;

                string destPath = Path.GetFullPath(Path.Combine(_ccDir, normEntry.Replace('/', Path.DirectorySeparatorChar)));
                if (!destPath.StartsWith(fullCcRoot, StringComparison.OrdinalIgnoreCase)) continue;

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);
                restored++;
            }
        }

        lock (_lock)
        {
            _overrides = null;
            _customGames = null;
            _emuState = null;
            _scannedRoms = null;
            _playtimeDb = null;
            _settings = null;
            _cloudGames = null;
        }
        InvalidateAllGameCaches();
        _runner.Log("Library Restore", $"Restored {restored} files from {zipPath}");
        return new { ok = true, restoredFiles = restored, message = $"Restored {restored} library database & artwork files from {Path.GetFileName(zipPath)}!" };
    }

    public (string Content, string ContentType, string FileName) ExportLibraryPayload(string format, List<JsonObject> games)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
        if (format.Equals("csv", StringComparison.OrdinalIgnoreCase))
        {
            var sb = new StringBuilder();
            sb.AppendLine("Id,Title,Source,Installed,CompletionStatus,PlaytimeHours,LastPlayed,Metacritic,SteamPct,ReleaseYear,Developer,Genres,HDR,SizeGB,InstallDir");
            foreach (var g in games)
            {
                string Csv(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
                string genres = string.Join("; ", g["genres"]?.AsArray()?.Select(x => x?.ToString() ?? "") ?? Array.Empty<string>());
                sb.AppendLine(string.Join(",",
                    Csv(g["id"]?.GetValue<string>()),
                    Csv(g["name"]?.GetValue<string>()),
                    Csv(g["source"]?.GetValue<string>()),
                    (g["isInstalled"]?.GetValue<bool>() ?? false) ? "Yes" : "No",
                    Csv(g["completionStatus"]?.GetValue<string>()),
                    (g["playtimeHours"]?.GetValue<double>() ?? 0).ToString(CultureInfo.InvariantCulture),
                    Csv(g["lastPlayed"]?.GetValue<string>()),
                    (g["metacriticScore"]?.GetValue<int>() ?? 0).ToString(CultureInfo.InvariantCulture),
                    (g["scorePct"]?.GetValue<int>() ?? 0).ToString(CultureInfo.InvariantCulture),
                    (g["releaseYear"]?.GetValue<int>() ?? 0).ToString(CultureInfo.InvariantCulture),
                    Csv(g["developer"]?.GetValue<string>()),
                    Csv(genres),
                    Csv(g["hdrStatus"]?.GetValue<string>()),
                    (g["sizeGb"]?.GetValue<double>() ?? 0).ToString(CultureInfo.InvariantCulture),
                    Csv(g["dir"]?.GetValue<string>())));
            }
            return (sb.ToString(), "text/csv", $"UCC-Games-Library-{stamp}.csv");
        }

        var arr = new JsonArray(games.Select(x => x.DeepClone()).ToArray());
        return (arr.ToJsonString(UccJson.Indented), "application/json", $"UCC-Games-Library-{stamp}.json");
    }

    // =========================================================================
    // HELPERS
    // =========================================================================
    private static string GetStr(JsonElement el, string prop, string fallback = "")
    {
        if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v))
        {
            if (v.ValueKind == JsonValueKind.String) return v.GetString() ?? fallback;
            if (v.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) return v.GetRawText();
        }
        return fallback;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string NormId(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');

    private static List<string> SplitCsvOrArray(JsonElement body, string prop)
    {
        if (!body.TryGetProperty(prop, out var el)) return new List<string>();
        if (el.ValueKind == JsonValueKind.Array)
            return el.EnumerateArray().Select(x => (x.GetString() ?? "").Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (el.ValueKind == JsonValueKind.String)
            return (el.GetString() ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new List<string>();
    }
}
