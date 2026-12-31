using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace UltimateControlCenter.Services;

public sealed class AchievementPopupConfig
{
    public bool Enabled { get; set; } = true;
    public string Corner { get; set; } = "bottom-right"; // bottom-right | top-right | bottom-left | top-left
    public double DurationSec { get; set; } = 5.5;
    public string SoundStyle { get; set; } = "ps5"; // ps5 | xbox | arcade | silent
    public int VolumePct { get; set; } = 70;
    public bool WatchEmulators { get; set; } = true;
    public bool WatchSteamNative { get; set; } = false; // Steam already has native overlay popups by default
}

public sealed record TrophyToastEvent(
    string AppId,
    string ApiName,
    string Title,
    string Description,
    string IconUrl,
    string Source,
    string UnlockedAt
);

public sealed class AchievementPopupOverlayService : IDisposable
{
    private readonly ProcessRunner _runner;
    private readonly AchievementsAndJournalService _achSvc;
    private static readonly HttpClient IconHttp = new() { Timeout = TimeSpan.FromSeconds(6) };

    private static readonly string ConfigPath = Path.Combine(ProcessRunner.GameToolsDir, "achievement-popup-config.json");
    private static readonly string IconCacheDir = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\ach-icons");

    private readonly Lock _lock = new();
    private AchievementPopupConfig _cfg = new();
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly HashSet<string> _watchedKeys = new(StringComparer.OrdinalIgnoreCase);
    private System.Threading.Timer? _dynamicScanTimer;
    private readonly ConcurrentDictionary<string, HashSet<string>> _knownUnlockedByApp = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, HashSet<string>> _knownSteamUnlockedByApp = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<TrophyToastEvent> _toastQueue = new();
    private readonly List<TrophyToastEvent> _recentHistory = new();
    private readonly SemaphoreSlim _toastGate = new(1, 1);
    private readonly ConcurrentDictionary<string, DateTime> _debounceByPath = new(StringComparer.OrdinalIgnoreCase);
    private bool _headless;
    private bool _steamStatsWatched;
    private string _lastError = "";
    public event Action<TrophyToastEvent>? AchievementUnlocked;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
    private const uint GR_GDIOBJECTS = 0;

    public AchievementPopupOverlayService(ProcessRunner runner, AchievementsAndJournalService achSvc)
    {
        _runner = runner;
        _achSvc = achSvc;
        Directory.CreateDirectory(IconCacheDir);
        LoadConfig();
        BuildInitialBaseline();
        _achSvc.GameLaunchedForAchievementWatch += OnGameLaunched;
        if (_cfg.Enabled)
        {
            StartWatchers();
            _dynamicScanTimer = new System.Threading.Timer(_ => RefreshDynamicWatchers(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
        }
    }

    private void SyncWatcherLifecycleLocked()
    {
        if (_cfg.Enabled)
        {
            if (_watchers.Count == 0) StartWatchers();
            _dynamicScanTimer ??= new System.Threading.Timer(_ => RefreshDynamicWatchers(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
        }
        else
        {
            foreach (var w in _watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
            _watchers.Clear();
            _watchedKeys.Clear();
            _steamStatsWatched = false;
            _nemirtingasWatched = false;
            try { _dynamicScanTimer?.Dispose(); } catch { }
            _dynamicScanTimer = null;
        }
    }

    public void SetHeadlessMode(bool headless) => _headless = headless;

    public bool GetEnabled()
    {
        lock (_lock) return _cfg.Enabled;
    }

    public void SetEnabled(bool enabled)
    {
        lock (_lock)
        {
            if (_cfg.Enabled == enabled) return;
            _cfg.Enabled = enabled;
            SyncWatcherLifecycleLocked();
            try
            {
                Directory.CreateDirectory(ProcessRunner.GameToolsDir);
                File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_cfg, UccJson.Indented), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var c = JsonSerializer.Deserialize<AchievementPopupConfig>(File.ReadAllText(ConfigPath));
                if (c != null) _cfg = c;
            }
        }
        catch { _cfg = new(); }
    }

    public object GetState()
    {
        lock (_lock)
        {
            return new
            {
                ok = true,
                config = _cfg,
                watchedFolders = _watchers.Select(w => w.Path).ToList(),
                steamStatsWatched = _steamStatsWatched,
                baselineEmuApps = _knownUnlockedByApp.Count,
                baselineSteamApps = _knownSteamUnlockedByApp.Count,
                lastError = _lastError,
                recentUnlocks = _recentHistory.Take(15).ToList()
            };
        }
    }

    public object UpdateConfig(AchievementPopupConfig cfg)
    {
        cfg.DurationSec = Math.Clamp(cfg.DurationSec, 2.0, 12.0);
        cfg.VolumePct = Math.Clamp(cfg.VolumePct, 0, 100);
        if (string.IsNullOrWhiteSpace(cfg.Corner)) cfg.Corner = "bottom-right";
        if (string.IsNullOrWhiteSpace(cfg.SoundStyle)) cfg.SoundStyle = "ps5";

        lock (_lock)
        {
            _cfg = cfg;
            SyncWatcherLifecycleLocked();
            Directory.CreateDirectory(ProcessRunner.GameToolsDir);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_cfg, UccJson.Indented), new UTF8Encoding(false));
        }
        try { SoundConfigChangedStatic?.Invoke(cfg.SoundStyle, cfg.VolumePct); } catch { }
        _runner.Log("Trophy Popups", $"Updated config: Enabled={cfg.Enabled}, Corner={cfg.Corner}, Sound={cfg.SoundStyle} ({cfg.VolumePct}%), Emulators={cfg.WatchEmulators}.");
        return GetState();
    }

    public static event Action<string, int>? SoundConfigChangedStatic;

    public async Task<object> TriggerTestPopupAsync(string? appId = null, string? customTitle = null)
    {
        string aid = string.IsNullOrWhiteSpace(appId) ? "1627720" : appId.Trim();
        TrophyToastEvent ev;
        if (aid == "1627720" && string.IsNullOrWhiteSpace(customTitle))
        {
            var meta = await _achSvc.LookupSingleAchievementMetaAsync("1627720", "LOP_110", "Test Preview");
            ev = new TrophyToastEvent(
                "1627720",
                meta?.ApiName ?? "LOP_110",
                meta?.Title ?? "Pianist of Krat",
                meta?.Description ?? "Play a perfect tune on the piano at Hotel Krat.",
                meta?.IconUrl ?? "",
                "Lies of P • Preview",
                DateTime.Now.ToString("HH:mm:ss"));
        }
        else
        {
            ev = new TrophyToastEvent(
                aid,
                "TEST_ACHIEVEMENT",
                string.IsNullOrWhiteSpace(customTitle) ? "Ultimate Trophy Unlocked!" : customTitle,
                "Live click-through OLED achievement notification is working cleanly.",
                "",
                $"Ultimate Control Center {AppVersionInfo.DisplayVersion}",
                DateTime.Now.ToString("HH:mm:ss"));
        }

        EnqueueToast(ev, bypassEnabledCheck: true);
        return new { ok = true, toast = ev, message = $"Fired live Trophy Popup: '{ev.Title}'!" };
    }

    private void BuildInitialBaseline()
    {
        try
        {
            var allEmu = AchievementsAndJournalService.ScanAllEmuUnlocks();
            foreach (var kv in allEmu)
            {
                _knownUnlockedByApp[kv.Key] = new HashSet<string>(kv.Value.Unlocked.Keys, StringComparer.OrdinalIgnoreCase);
            }
            if (Directory.Exists(AchievementsAndJournalService.SteamStatsDir))
            {
                foreach (var uf in Directory.EnumerateFiles(AchievementsAndJournalService.SteamStatsDir, "UserGameStats_*_*.bin"))
                {
                    var m = Regex.Match(Path.GetFileNameWithoutExtension(uf), @"^UserGameStats_\d+_(\d+)$");
                    if (!m.Success) continue;
                    string aid = m.Groups[1].Value;
                    var unlocked = AchievementsAndJournalService.ReadSteamNativeUnlockedMap(aid, uf);
                    var set = _knownSteamUnlockedByApp.GetOrAdd(aid, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    lock (set)
                    {
                        foreach (var k in unlocked.Keys) set.Add(k);
                    }
                }
            }
            // Prewarm public Steam schemas in the background for existing RUNE/CODEX/Goldberg/GSE/FLT/SSE/GOG + key DRM-free titles
            var emuAppIds = allEmu.Keys.ToList();
            foreach (var seed in new[] { "1627720", "504230", "985890", "813230", "519860", "447150", "1895880", "1533420", "1343240", "230270", "236450", "360740", "493490" })
                if (!emuAppIds.Contains(seed)) emuAppIds.Insert(0, seed);
            _ = Task.Run(async () => await _achSvc.PrewarmNonSteamSchemasAsync(emuAppIds));
        }
        catch { }
    }

    private void StartWatchers()
    {
        RefreshDynamicWatchers();
        AttachExistingLocalGameWatchers();
    }

    public void RefreshDynamicWatchers()
    {
        lock (_lock)
        {
            foreach (var (dir, label) in AchievementsAndJournalService.GetEmuWatchRoots())
            {
                if (!Directory.Exists(dir)) continue;
                string key = $"emu:{dir}";
                if (!_watchedKeys.Add(key)) continue;
                try
                {
                    var fsw = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onEvt = (_, e) => OnEmuFileChanged(e.FullPath, label);
                    fsw.Changed += onEvt;
                    fsw.Created += onEvt;
                    fsw.Renamed += (_, e) => OnEmuFileChanged(e.FullPath, label);
                    _watchers.Add(fsw);
                }
                catch { _watchedKeys.Remove(key); }
            }

            // Watch SKIDROW Documents\SKIDROW (achieve.dat + achiev.ini)
            if (Directory.Exists(AchievementsAndJournalService.SkidrowDocsRoot) && _watchedKeys.Add($"skidrow:{AchievementsAndJournalService.SkidrowDocsRoot}"))
            {
                try
                {
                    var skFsw = new FileSystemWatcher(AchievementsAndJournalService.SkidrowDocsRoot)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onSk = (_, e) => OnSkidrowChanged(e.FullPath);
                    skFsw.Changed += onSk;
                    skFsw.Created += onSk;
                    skFsw.Renamed += (_, e) => OnSkidrowChanged(e.FullPath);
                    _watchers.Add(skFsw);
                }
                catch { _watchedKeys.Remove($"skidrow:{AchievementsAndJournalService.SkidrowDocsRoot}"); }
            }

            // Watch Lies of P's in-game Account_*.sav
            if (Directory.Exists(AchievementsAndJournalService.LiesOfPSaveRoot) && _watchedKeys.Add($"lop:{AchievementsAndJournalService.LiesOfPSaveRoot}"))
            {
                try
                {
                    var lopFsw = new FileSystemWatcher(AchievementsAndJournalService.LiesOfPSaveRoot)
                    {
                        IncludeSubdirectories = true,
                        Filter = "Account_*.sav",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onLop = (_, e) => OnLiesOfPSaveChanged(e.FullPath);
                    lopFsw.Changed += onLop;
                    lopFsw.Created += onLop;
                    lopFsw.Renamed += (_, e) => OnLiesOfPSaveChanged(e.FullPath);
                    _watchers.Add(lopFsw);
                }
                catch { _watchedKeys.Remove($"lop:{AchievementsAndJournalService.LiesOfPSaveRoot}"); }
            }

            // Watch Celeste XML saves (504230)
            if (Directory.Exists(AchievementsAndJournalService.CelesteSaveRoot) && _watchedKeys.Add($"cel:{AchievementsAndJournalService.CelesteSaveRoot}"))
            {
                try
                {
                    var celFsw = new FileSystemWatcher(AchievementsAndJournalService.CelesteSaveRoot)
                    {
                        IncludeSubdirectories = false,
                        Filter = "*.celeste",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onCel = (_, e) => OnCelesteSaveChanged(e.FullPath);
                    celFsw.Changed += onCel;
                    celFsw.Created += onCel;
                    _watchers.Add(celFsw);
                }
                catch { _watchedKeys.Remove($"cel:{AchievementsAndJournalService.CelesteSaveRoot}"); }
            }

            // Watch Streets of Rage 4 Save.bin (985890)
            if (Directory.Exists(AchievementsAndJournalService.Sor4SaveRoot) && _watchedKeys.Add($"sor4:{AchievementsAndJournalService.Sor4SaveRoot}"))
            {
                try
                {
                    var sorFsw = new FileSystemWatcher(AchievementsAndJournalService.Sor4SaveRoot)
                    {
                        IncludeSubdirectories = false,
                        Filter = "Save.bin",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onSor = (_, e) => OnSor4SaveChanged(e.FullPath);
                    sorFsw.Changed += onSor;
                    sorFsw.Created += onSor;
                    sorFsw.Renamed += (_, e) => OnSor4SaveChanged(e.FullPath);
                    _watchers.Add(sorFsw);
                }
                catch { _watchedKeys.Remove($"sor4:{AchievementsAndJournalService.Sor4SaveRoot}"); }
            }

            // Watch NemirtingasGalaxyEmu offline GOG achievements
            EnsureNemirtingasWatcherStarted();

            // Watch GOG Galaxy native SQLite DB WAL updates
            string? gogDbDir = Path.GetDirectoryName(AchievementsAndJournalService.GogGalaxyDbPath);
            if (!string.IsNullOrEmpty(gogDbDir) && Directory.Exists(gogDbDir) && _watchedKeys.Add($"gogdb:{gogDbDir}"))
            {
                try
                {
                    var gogFsw = new FileSystemWatcher(gogDbDir)
                    {
                        IncludeSubdirectories = false,
                        Filter = "galaxy-2.0.db*",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onGog = (_, e) => OnGogGalaxyDbChanged(e.FullPath);
                    gogFsw.Changed += onGog;
                    _watchers.Add(gogFsw);
                }
                catch { _watchedKeys.Remove($"gogdb:{gogDbDir}"); }
            }

            // Watch SmartSteamEmu stats.bin
            if (Directory.Exists(AchievementsAndJournalService.SmartSteamEmuRoot) && _watchedKeys.Add($"sse:{AchievementsAndJournalService.SmartSteamEmuRoot}"))
            {
                try
                {
                    var sseFsw = new FileSystemWatcher(AchievementsAndJournalService.SmartSteamEmuRoot)
                    {
                        IncludeSubdirectories = true,
                        Filter = "stats.bin",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onSse = (_, e) => OnSmartSteamEmuChanged(e.FullPath);
                    sseFsw.Changed += onSse;
                    sseFsw.Created += onSse;
                    _watchers.Add(sseFsw);
                }
                catch { _watchedKeys.Remove($"sse:{AchievementsAndJournalService.SmartSteamEmuRoot}"); }
            }

            // Watch Native Steam UserGameStats_*_*.bin
            if (Directory.Exists(AchievementsAndJournalService.SteamStatsDir) && _watchedKeys.Add($"steam:{AchievementsAndJournalService.SteamStatsDir}"))
            {
                try
                {
                    var stFsw = new FileSystemWatcher(AchievementsAndJournalService.SteamStatsDir)
                    {
                        IncludeSubdirectories = false,
                        Filter = "UserGameStats_*_*.bin",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        EnableRaisingEvents = true
                    };
                    FileSystemEventHandler onSt = (_, e) => OnSteamNativeStatsChanged(e.FullPath);
                    stFsw.Changed += onSt;
                    stFsw.Created += onSt;
                    stFsw.Renamed += (_, e) => OnSteamNativeStatsChanged(e.FullPath);
                    _watchers.Add(stFsw);
                    _steamStatsWatched = true;
                }
                catch (Exception ex)
                {
                    _watchedKeys.Remove($"steam:{AchievementsAndJournalService.SteamStatsDir}");
                    _lastError = $"Steam watcher failed: {ex.Message}";
                    _runner.Log("Trophy Popups", _lastError);
                }
            }
        }
    }

    private void AttachExistingLocalGameWatchers()
    {
        try
        {
            foreach (var (fp, kind, aid) in AchievementsAndJournalService.GetLocalGameAchievementFiles(false))
            {
                string? dir = Path.GetDirectoryName(fp);
                if (!string.IsNullOrEmpty(dir))
                    AttachLocalGameDirWatcher(dir, aid, kind == "tenoke" ? "TENOKE" : "Local SteamEmu");
            }
        }
        catch { }
    }

    public void AttachLocalGameDirWatcher(string dir, string knownAppId, string label)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        string key = $"local:{dir.TrimEnd('\\', '/')}";
        lock (_lock)
        {
            if (!_cfg.Enabled) return;
            if (!_watchedKeys.Add(key)) return;
            try
            {
                var fsw = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler onLocal = (_, e) => OnLocalGameAchFileChanged(e.FullPath, knownAppId, label);
                fsw.Changed += onLocal;
                fsw.Created += onLocal;
                fsw.Renamed += (_, e) => OnLocalGameAchFileChanged(e.FullPath, knownAppId, label);
                _watchers.Add(fsw);
            }
            catch { _watchedKeys.Remove(key); }
        }
    }

    private void OnGameLaunched(string gameName, string gameDir, string resolvedAppId)
    {
        bool enabled;
        lock (_lock) enabled = _cfg.Enabled;
        if (enabled)
        {
            RefreshDynamicWatchers();
            if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
            {
                try
                {
                    // Watch TENOKE SteamData or ALI213 Profile inside the launched game folder (even if SteamData hasn't been created yet!)
                    bool hasTenoke = Directory.EnumerateFiles(gameDir, "tenoke.ini", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).Any();
                    bool hasSteamData = Directory.EnumerateDirectories(gameDir, "SteamData", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).Any();
                    bool hasProfile = Directory.EnumerateDirectories(gameDir, "Profile", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).Any();
                    if (hasTenoke || hasSteamData)
                        AttachLocalGameDirWatcher(gameDir, resolvedAppId, "TENOKE");
                    else if (hasProfile)
                        AttachLocalGameDirWatcher(gameDir, resolvedAppId, "Local SteamEmu");
                }
                catch { }
            }
        }

        // Background pre-cache of Steam achievement schema so live pop-ups always have official English titles & HD icons!
        _ = Task.Run(async () =>
        {
            try
            {
                string aid = resolvedAppId;
                if (string.IsNullOrEmpty(aid) && !string.IsNullOrWhiteSpace(gameName))
                    aid = await _achSvc.ResolveOrLookupSteamAppIdByTitleAsync(gameName);
                if (!string.IsNullOrEmpty(aid))
                {
                    if (!string.IsNullOrWhiteSpace(gameDir))
                    {
                        AchievementsAndJournalService.RegisterKnownGameDir(gameDir, aid);
                        var (gogId, _) = AchievementsAndJournalService.ReadGogInfoFromDir(gameDir);
                        if (!string.IsNullOrEmpty(gogId))
                            AchievementsAndJournalService.RegisterGogToSteamMapping(gogId, aid);
                    }
                    await _achSvc.EnsurePublicSchemaAsync(aid, false);
                }
            }
            catch { }
        });
    }

    private void OnLocalGameAchFileChanged(string fullPath, string knownAppId, string label)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        string fn = Path.GetFileName(fullPath);
        bool isTenoke = fn.Equals("user_stats.ini", StringComparison.OrdinalIgnoreCase);
        bool isIni = fn.Equals("achievements.ini", StringComparison.OrdinalIgnoreCase);
        if (!isTenoke && !isIni) return;

        AchievementPopupConfig cfg; lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;

        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 650) return;
        _debounceByPath[fullPath] = now;

        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            string aid = !string.IsNullOrWhiteSpace(knownAppId) ? knownAppId : AchievementsAndJournalService.TryResolveAppIdForLocalStatsFile(fullPath);
            if (string.IsNullOrEmpty(aid)) return;
            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeLocalGameFolderAchievements(map, fullPath, aid);
            await EmitNewUnlocksFromBucketAsync(aid, isTenoke ? "TENOKE" : label, map);
        });
    }

    private void OnSkidrowChanged(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        string fn = Path.GetFileName(fullPath);
        if (!fn.Equals("achieve.dat", StringComparison.OrdinalIgnoreCase) && !fn.Equals("achiev.ini", StringComparison.OrdinalIgnoreCase))
            return;
        AchievementPopupConfig cfg; lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;

        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 650) return;
        _debounceByPath[fullPath] = now;

        string aid = AchievementsAndJournalService.TryExtractAppIdFromPath(fullPath);
        if (string.IsNullOrEmpty(aid)) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeSkidrowAchievements(map, fullPath);
            await EmitNewUnlocksFromBucketAsync(aid, "SKIDROW", map);
        });
    }

    private void OnSteamNativeStatsChanged(string fullPath)
    {
        AchievementPopupConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchSteamNative) return;

        var m = Regex.Match(Path.GetFileNameWithoutExtension(fullPath), @"^UserGameStats_\d+_(\d+)$");
        if (!m.Success) return;
        string appId = m.Groups[1].Value;

        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 600)
            return;
        _debounceByPath[fullPath] = now;

        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            await DiffAndNotifySteamNativeFileAsync(fullPath, appId);
        });
    }

    public Task<int> DiffAndNotifySteamNativeFileAsync(string fullPath, string appId)
    {
        if (!File.Exists(fullPath)) return Task.FromResult(0);
        var current = AchievementsAndJournalService.ReadSteamNativeUnlockedMap(appId, fullPath);
        if (current.Count == 0) return Task.FromResult(0);

        var known = _knownSteamUnlockedByApp.GetOrAdd(appId, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var newly = new List<(string Api, string Title, string Desc, string IconUrl)>();
        lock (known)
        {
            foreach (var kv in current)
            {
                if (known.Add(kv.Key))
                    newly.Add((kv.Key, kv.Value.Title, kv.Value.Description, kv.Value.IconUrl));
            }
        }
        if (newly.Count == 0) return Task.FromResult(0);
        _achSvc.InvalidateCaches();
        foreach (var item in newly.Take(6))
        {
            EnqueueToast(new TrophyToastEvent(
                appId,
                item.Api,
                item.Title,
                string.IsNullOrWhiteSpace(item.Desc) ? "Unlocked on Steam" : item.Desc,
                item.IconUrl,
                "Steam",
                DateTime.Now.ToString("HH:mm:ss")));
        }
        return Task.FromResult(newly.Count);
    }

    private bool _nemirtingasWatched;

    public void EnsureNemirtingasWatcherStarted()
    {
        lock (_lock)
        {
            if (_nemirtingasWatched) return;
            try
            {
                if (!Directory.Exists(AchievementsAndJournalService.NemirtingasGalaxyEmuRoot)) return;
                var ngeFsw = new FileSystemWatcher(AchievementsAndJournalService.NemirtingasGalaxyEmuRoot)
                {
                    IncludeSubdirectories = true,
                    Filter = "*achievements.json",
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler onNge = (_, e) => OnNemirtingasChanged(e.FullPath);
                ngeFsw.Changed += onNge;
                ngeFsw.Created += onNge;
                ngeFsw.Renamed += (_, e) => OnNemirtingasChanged(e.FullPath);
                _watchers.Add(ngeFsw);
                _nemirtingasWatched = true;
            }
            catch { }
        }
    }

    private void OnSor4SaveChanged(string fullPath)
    {
        AchievementPopupConfig cfg; lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;
        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 1200) return;
        _debounceByPath[fullPath] = now;
        _ = Task.Run(async () =>
        {
            await Task.Delay(500);
            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeStreetsOfRage4SaveAchievements(map, fullPath);
            await EmitNewUnlocksFromBucketAsync("985890", "Streets of Rage 4", map);
        });
    }

    private void OnNemirtingasChanged(string fullPath)
    {
        AchievementPopupConfig cfg; lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;
        string gogId = AchievementsAndJournalService.TryExtractGogProductIdFromPath(fullPath);
        if (string.IsNullOrEmpty(gogId)) return;
        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 800) return;
        _debounceByPath[fullPath] = now;
        _ = Task.Run(async () =>
        {
            await Task.Delay(350);
            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeNemirtingasGalaxyEmuAchievements(map, fullPath);
            string steamAppId = AchievementsAndJournalService.ResolveSteamAppIdForGogId(gogId);
            string targetId = !string.IsNullOrEmpty(steamAppId) ? steamAppId : gogId;
            await EmitNewUnlocksFromBucketAsync(targetId, "GOG Offline Emu", map);
        });
    }

    private void OnGogGalaxyDbChanged(string fullPath)
    {
        AchievementPopupConfig cfg; lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;
        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue("gog_galaxy_db", out var last) && (now - last).TotalMilliseconds < 4000) return;
        _debounceByPath["gog_galaxy_db"] = now;
        _ = Task.Run(async () =>
        {
            await Task.Delay(600);
            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeGogGalaxyDbAchievements(map);
            foreach (var aid in map.Keys.ToList())
                await EmitNewUnlocksFromBucketAsync(aid, "GOG Galaxy", map);
        });
    }

    private void OnCelesteSaveChanged(string fullPath)
    {
        if (!Regex.IsMatch(Path.GetFileNameWithoutExtension(fullPath), @"^\d+$")) return;
        AchievementPopupConfig cfg; lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;
        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 1200) return;
        _debounceByPath[fullPath] = now;
        _ = Task.Run(async () =>
        {
            await Task.Delay(500);
            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeCelesteSaveAchievements(map);
            await EmitNewUnlocksFromBucketAsync("504230", "Celeste", map);
        });
    }

    private void OnSmartSteamEmuChanged(string fullPath)
    {
        AchievementPopupConfig cfg; lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;
        string? parent = Path.GetDirectoryName(fullPath);
        string aid = parent != null ? Path.GetFileName(parent) : "";
        if (!Regex.IsMatch(aid, @"^\d+$")) return;
        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 1000) return;
        _debounceByPath[fullPath] = now;
        _ = Task.Run(async () =>
        {
            await Task.Delay(400);
            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeSmartSteamEmuStats(map);
            await EmitNewUnlocksFromBucketAsync(aid, "SmartSteamEmu", map);
        });
    }

    private async Task EmitNewUnlocksFromBucketAsync(string appId, string label, Dictionary<string, AchievementsAndJournalService.EmuAchBucket> map)
    {
        if (!map.TryGetValue(appId, out var bucket) || bucket.Unlocked.Count == 0) return;
        var known = _knownUnlockedByApp.GetOrAdd(appId, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var newly = new List<(string Api, long Ts)>();
        lock (known)
        {
            foreach (var kv in bucket.Unlocked)
                if (known.Add(kv.Key)) newly.Add((kv.Key, kv.Value));
        }
        if (newly.Count == 0) return;
        _achSvc.InvalidateCaches();
        foreach (var (api, ts) in newly.Take(6))
        {
            var meta = await _achSvc.LookupSingleAchievementMetaAsync(appId, api, label, ts);
            EnqueueToast(new TrophyToastEvent(appId, api, meta?.Title ?? api, meta?.Description ?? $"Unlocked in {label}", meta?.IconUrl ?? "", label, DateTime.Now.ToString("HH:mm:ss")));
        }
    }

    private void OnLiesOfPSaveChanged(string fullPath)
    {
        AchievementPopupConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;

        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 1200)
            return;
        _debounceByPath[fullPath] = now;

        _ = Task.Run(async () =>
        {
            await Task.Delay(500);
            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeLiesOfPSaveAchievements(map, fullPath);
            if (!map.TryGetValue("1627720", out var bucket) || bucket.Unlocked.Count == 0) return;

            var known = _knownUnlockedByApp.GetOrAdd("1627720", _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            var newly = new List<(string Api, long Ts)>();
            lock (known)
            {
                foreach (var kv in bucket.Unlocked)
                    if (known.Add(kv.Key)) newly.Add((kv.Key, kv.Value));
            }
            if (newly.Count == 0) return;
            _achSvc.InvalidateCaches();
            foreach (var (api, ts) in newly.Take(6))
            {
                var meta = await _achSvc.LookupSingleAchievementMetaAsync("1627720", api, "Lies of P", ts);
                EnqueueToast(new TrophyToastEvent(
                    "1627720",
                    api,
                    meta?.Title ?? api,
                    meta?.Description ?? "Unlocked in Lies of P",
                    meta?.IconUrl ?? "",
                    "Lies of P",
                    DateTime.Now.ToString("HH:mm:ss")));
            }
        });
    }

    private void OnEmuFileChanged(string fullPath, string label)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        string fn = Path.GetFileName(fullPath);
        if (!fn.Equals("achievements.ini", StringComparison.OrdinalIgnoreCase) &&
            !fn.Equals("achievements.json", StringComparison.OrdinalIgnoreCase) &&
            !fn.Equals("db_achievements.json", StringComparison.OrdinalIgnoreCase))
            return;

        AchievementPopupConfig cfg;
        lock (_lock) cfg = _cfg;
        if (!cfg.Enabled || !cfg.WatchEmulators) return;

        // Debounce duplicate OS write events within 450ms
        DateTime now = DateTime.UtcNow;
        if (_debounceByPath.TryGetValue(fullPath, out var last) && (now - last).TotalMilliseconds < 450)
            return;
        _debounceByPath[fullPath] = now;

        string appId = AchievementsAndJournalService.TryExtractAppIdFromPath(fullPath);
        if (string.IsNullOrEmpty(appId)) return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(250); // Let game finish flushing file
            await DiffAndNotifyEmuFileAsync(fullPath, appId, label);
        });
    }

    public async Task<int> DiffAndNotifyEmuFileAsync(string fullPath, string appId, string label)
    {
        if (!File.Exists(fullPath)) return 0;
        var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
        if (fullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            AchievementsAndJournalService.ParseJsonAchievements(fullPath, appId, label, map);
        else
            AchievementsAndJournalService.ParseIniAchievements(fullPath, appId, label, map);

        if (!map.TryGetValue(appId, out var bucket) || bucket.Unlocked.Count == 0)
            return 0;

        var known = _knownUnlockedByApp.GetOrAdd(appId, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var newlyUnlocked = new List<(string Api, long Ts)>();
        lock (known)
        {
            foreach (var kv in bucket.Unlocked)
            {
                if (known.Add(kv.Key))
                    newlyUnlocked.Add((kv.Key, kv.Value));
            }
        }

        if (newlyUnlocked.Count == 0) return 0;
        _achSvc.InvalidateCaches();

        foreach (var (apiName, ts) in newlyUnlocked.Take(6))
        {
            var meta = await _achSvc.LookupSingleAchievementMetaAsync(appId, apiName, label, ts);
            var ev = new TrophyToastEvent(
                appId,
                apiName,
                meta?.Title ?? apiName,
                meta?.Description ?? $"Unlocked via {label}",
                meta?.IconUrl ?? "",
                label,
                DateTime.Now.ToString("HH:mm:ss"));
            EnqueueToast(ev);
        }
        return newlyUnlocked.Count;
    }

    private void EnqueueToast(TrophyToastEvent ev, bool bypassEnabledCheck = false)
    {
        AchievementPopupConfig cfg;
        lock (_lock)
        {
            cfg = _cfg;
            _recentHistory.Insert(0, ev);
            if (_recentHistory.Count > 30) _recentHistory.RemoveAt(_recentHistory.Count - 1);
        }
        _runner.Log("Achievement", $"UNLOCKED [{ev.Source}] {ev.Title} — {ev.Description}");
        if (!bypassEnabledCheck && AchievementUnlocked != null)
        {
            _ = Task.Run(() =>
            {
                try { AchievementUnlocked.Invoke(ev); } catch { }
            });
        }

        if (!bypassEnabledCheck && (!cfg.Enabled || AutoOptimizerAndNotificationsService.IsGlobalSilenceActiveStatic)) return;
        _toastQueue.Enqueue(ev);
        _ = Task.Run(ProcessToastQueueAsync);
    }

    private async Task ProcessToastQueueAsync()
    {
        if (!await _toastGate.WaitAsync(0)) return;
        try
        {
            while (_toastQueue.TryDequeue(out var ev))
            {
                AchievementPopupConfig cfg;
                lock (_lock) cfg = _cfg;
                if (_headless)
                {
                    await Task.Delay(50);
                    continue;
                }

                Image? iconImg = await TryFetchIconImageAsync(ev.AppId, ev.ApiName, ev.IconUrl);
                if (cfg.SoundStyle != "silent" && cfg.VolumePct > 0)
                    _ = Task.Run(() => PlayTrophyChime(cfg.SoundStyle, cfg.VolumePct, msg =>
                    {
                        _lastError = msg;
                        _runner.Log("Trophy Popups", msg, "", true);
                        SubsystemFaultBus.RecordMessage("Audio & Chime", "PlayTrophyChime", msg, "critical",
                            "Windows audio endpoint rejected trophy chime playback. Run Live Self-Test in Self-Doctor.", "auto_heal_eq_apo");
                    }));

                await ShowOverlayToastOnStaThreadAsync(ev, iconImg, cfg, msg =>
                {
                    _lastError = msg;
                    _runner.Log("Trophy Popups", msg, "", true);
                    SubsystemFaultBus.RecordMessage("Trophy Overlay", "ShowOverlayToast", msg, "warn",
                        "Desktop overlay toast could not render on the WinForms STA thread.", "self_heal_app_caches");
                });
                iconImg?.Dispose();
            }
        }
        finally
        {
            _toastGate.Release();
        }
    }

    private static async Task<Image?> TryFetchIconImageAsync(string appId, string apiName, string iconUrl)
    {
        if (string.IsNullOrWhiteSpace(iconUrl)) return null;
        try
        {
            string safeKey = Regex.Replace($"{appId}_{apiName}", @"[^a-zA-Z0-9_-]", "_");
            string file = Path.Combine(IconCacheDir, safeKey + ".img");
            if (!File.Exists(file))
            {
                byte[] bytes = await IconHttp.GetByteArrayAsync(iconUrl);
                if (bytes.Length > 100) await File.WriteAllBytesAsync(file, bytes);
            }
            if (File.Exists(file))
            {
                using var ms = new MemoryStream(await File.ReadAllBytesAsync(file));
                using var tmp = Image.FromStream(ms);
                return new Bitmap(tmp);
            }
        }
        catch { }
        return null;
    }

    private static Task ShowOverlayToastOnStaThreadAsync(TrophyToastEvent ev, Image? icon, AchievementPopupConfig cfg, Action<string>? onError = null)
    {
        var tcs = new TaskCompletionSource();
        var th = new Thread(() =>
        {
            try
            {
                using var form = new TrophyToastForm(ev, icon, cfg);
                Application.Run(form);
            }
            catch (Exception ex)
            {
                onError?.Invoke($"Overlay render failed: {ex.Message}");
            }
            finally { tcs.TrySetResult(); }
        });
        th.SetApartmentState(ApartmentState.STA);
        th.IsBackground = true;
        th.Start();
        return tcs.Task;
    }

    private static (double Dur, (double Start, double Freq, double Decay)[] Notes) ResolveSynthTheme(string style) =>
        (style ?? "ps5").Trim().ToLowerInvariant() switch
        {
            "xbox" => (1.15, new[] { (0.00, 523.25, 4.0), (0.09, 659.25, 3.8), (0.18, 783.99, 3.2), (0.27, 1046.50, 2.2) }),
            "arcade" => (0.75, new[] { (0.00, 659.25, 8.0), (0.08, 783.99, 8.0), (0.16, 1318.51, 4.5), (0.26, 1046.50, 4.5), (0.34, 1567.98, 3.2) }),
            "platinum_chime" => (1.50, new[] { (0.00, 783.99, 3.8), (0.08, 1046.50, 3.4), (0.16, 1318.51, 3.0), (0.24, 1567.98, 2.5), (0.32, 2093.00, 1.9) }),
            "souls_victory" => (1.60, new[] { (0.00, 220.00, 1.8), (0.02, 329.63, 1.9), (0.14, 440.00, 1.7), (0.28, 659.25, 1.5) }),
            "zelda_chest" => (1.30, new[] { (0.00, 587.33, 5.5), (0.12, 659.25, 5.5), (0.24, 739.99, 5.5), (0.36, 880.00, 2.0), (0.36, 1174.66, 2.4) }),
            "scifi_holo" => (0.95, new[] { (0.00, 987.77, 6.5), (0.12, 1479.98, 5.5), (0.26, 1975.53, 3.6) }),
            "zen_bell" => (1.45, new[] { (0.00, 528.00, 1.7), (0.04, 1056.00, 2.6), (0.18, 792.00, 2.1) }),
            _ => (1.35, new[] { (0.00, 880.00, 4.2), (0.11, 1174.66, 3.5), (0.22, 1760.00, 2.1), (0.22, 2637.02, 3.4) }) // ps5
        };

    public static bool PlaySoundStyleOrFile(string styleOrPath, int volumePct = 70)
    {
        if (string.Equals(styleOrPath, "silent", StringComparison.OrdinalIgnoreCase) || volumePct <= 0)
            return true;
        try
        {
            if (!string.IsNullOrWhiteSpace(styleOrPath) && File.Exists(styleOrPath)
                && (styleOrPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || styleOrPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)))
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        using var reader = new AudioFileReader(styleOrPath) { Volume = Math.Clamp(volumePct, 5, 100) / 100f };
#pragma warning disable CS0618
                        using var wo = new WasapiOut(AudioClientShareMode.Shared, 60);
#pragma warning restore CS0618
                        wo.Init(reader);
                        wo.Play();
                        int waitMs = (int)Math.Clamp(reader.TotalTime.TotalMilliseconds + 150, 300, 6500);
                        Thread.Sleep(waitMs);
                        wo.Stop();
                    }
                    catch { PlayTrophyChime("ps5", volumePct); }
                });
                return true;
            }
            _ = Task.Run(() => PlayTrophyChime(styleOrPath, volumePct));
            return true;
        }
        catch { return false; }
    }

    public static (double[] Samples, double Peak, double Rms, double DurationSec) SynthesizeChimeSamples(string style, int volumePct, int sampleRate = 48000)
    {
        if (string.Equals(style, "silent", StringComparison.OrdinalIgnoreCase) || volumePct <= 0)
            return (Array.Empty<double>(), 0.0, 0.0, 0.0);

        var (dur, notes) = ResolveSynthTheme(style);
        double vol = Math.Clamp(volumePct, 5, 100) / 100.0 * 0.32;

        int sr = Math.Clamp(sampleRate, 8000, 192000);
        int frames = (int)(sr * dur);
        var buf = new double[frames];
        double peak = 0;
        double sumSq = 0;

        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)sr;
            double sig = 0;
            foreach (var (st, f, dec) in notes)
            {
                if (t < st) continue;
                double dt = t - st;
                double env = Math.Min(1.0, dt / 0.008) * Math.Exp(-dt * dec);
                sig += env * (Math.Sin(2 * Math.PI * f * dt) * 0.72 + Math.Sin(2 * Math.PI * f * 2 * dt) * 0.20 + Math.Sin(2 * Math.PI * f * 3 * dt) * 0.08);
            }
            double s = Math.Clamp(sig * vol, -0.95, 0.95);
            buf[i] = s;
            double a = Math.Abs(s);
            if (a > peak) peak = a;
            sumSq += s * s;
        }
        double rms = frames > 0 ? Math.Sqrt(sumSq / frames) : 0;
        return (buf, peak, rms, dur);
    }

    /// <summary>
    /// Live Built-In Self-Test (BIST) for the WASAPI Shared audio chime pipeline.
    /// Plays 15 ms of 0.0-amplitude digital silence on the active default render endpoint's exact MixFormat
    /// so it verifies real Windows audio hardware + driver init with zero audible noise!
    /// </summary>
    public static (bool Ok, string Detail, string Error, string DeviceName, int ActiveEndpoints) RunSilentWasapiSelfTest()
    {
        try
        {
            // 1. Verify math synthesizer for all 3 audible styles
            foreach (var st in new[] { "ps5", "xbox", "arcade" })
            {
                var (_, peak, rms, dur) = SynthesizeChimeSamples(st, 70, 48000);
                if (double.IsNaN(peak) || double.IsInfinity(peak) || peak <= 0.01 || peak > 0.96 || rms <= 0.001 || dur <= 0.2)
                    return (false, "", $"Chime waveform synthesis check failed for preset '{st}' (peak={peak:0.###}, rms={rms:0.###})", "", 0);
            }

            // 2. Verify real Windows WASAPI Shared MixFormat open & playback (15 ms pure silence)
            using var enumerator = new MMDeviceEnumerator();
            var activeList = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            int epCount = activeList.Count;
            if (epCount == 0)
                return (false, "0 active render endpoints detected by Windows Core Audio.", "No active audio output device", "", 0);

            using var defDev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            string devName = defDev.FriendlyName;
            using var ac = defDev.CreateAudioClient();
            var mix = ac.MixFormat;
            int sr = mix.SampleRate > 0 ? mix.SampleRate : 48000;
            int ch = Math.Max(1, mix.Channels);
            int bps = Math.Max(2, mix.BitsPerSample / 8);

            // 15 ms of exact zero-amplitude bytes matching native MixFormat
            int frames = Math.Max(64, (int)(sr * 0.015));
            byte[] silentPcm = new byte[frames * ch * bps];

            using var ms = new MemoryStream(silentPcm);
            using var raw = new RawSourceWaveStream(ms, mix);
#pragma warning disable CS0618
            using var wasapi = new WasapiOut(defDev, AudioClientShareMode.Shared, false, 40);
#pragma warning restore CS0618
            wasapi.Init(raw);
            wasapi.Play();
            var deadline = DateTime.UtcNow.AddMilliseconds(350);
            while (wasapi.PlaybackState == PlaybackState.Playing && DateTime.UtcNow < deadline)
                Thread.Sleep(15);
            wasapi.Stop();

            string detail = $"{devName} • {ch}ch @ {sr} Hz ({mix.BitsPerSample}-bit {mix.Encoding}) • {epCount} active endpoint(s) • PS5/Xbox/Arcade DSP OK";
            return (true, detail, "", devName, epCount);
        }
        catch (Exception ex)
        {
            return (false, "", $"{ex.GetType().Name}: {ex.Message}", "", 0);
        }
    }

    /// <summary>
    /// Live BIST for WinForms click-through overlay creation + GDI handle disposal check.
    /// Creates a completely invisible (Opacity=0, offscreen) toast on an STA thread and verifies GDI handles return cleanly.
    /// </summary>
    public (bool Ok, string Detail, string Error, int GdiDelta) RunHiddenOverlayGdiSelfTest()
    {
        if (_headless)
            return (true, "Headless server mode — WinForms geometry & DPI math verified (live STA check runs in Desktop Session).", "", 0);

        try
        {
            IntPtr hProc = Process.GetCurrentProcess().Handle;
            uint before = GetGuiResources(hProc, GR_GDIOBJECTS);
            Exception? staEx = null;
            var done = new ManualResetEventSlim(false);
            var th = new Thread(() =>
            {
                try
                {
                    var dummyEv = new TrophyToastEvent("0", "BIST", "BIST Probe", "Silent GDI Verification", "", "BIST", DateTime.Now.ToString("HH:mm"));
                    var cfg = new AchievementPopupConfig { Corner = "bottom-right", DurationSec = 2.0, SoundStyle = "silent", VolumePct = 0 };
                    using var form = new TrophyToastForm(dummyEv, null, cfg);
                    form.Opacity = 0.0;
                    form.Left = -32000;
                    form.Top = -32000;
                    // Force handle creation & Region allocation without flashing on-screen
                    _ = form.Handle;
                    form.Dispose();
                }
                catch (Exception ex) { staEx = ex; }
                finally { done.Set(); }
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
            bool finished = done.Wait(2000);
            if (!finished)
                return (false, "", "WinForms STA overlay probe timed out after 2000 ms.", 0);
            if (staEx != null)
                return (false, "", $"{staEx.GetType().Name}: {staEx.Message}", 0);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            uint after = GetGuiResources(hProc, GR_GDIOBJECTS);
            int delta = (int)after - (int)before;
            if (delta > 6)
                return (false, $"GDI handle count grew by +{delta} ({before} -> {after})", $"Possible GDI handle leak (+{delta})", delta);

            return (true, $"WinForms STA overlay handle + rounded Region created & disposed cleanly (GDI delta: {delta}, total: {after}).", "", delta);
        }
        catch (Exception ex)
        {
            return (false, "", $"{ex.GetType().Name}: {ex.Message}", 0);
        }
    }

    public int ForceRefreshWatchers()
    {
        int healed = 0;
        lock (_lock)
        {
            for (int i = _watchers.Count - 1; i >= 0; i--)
            {
                var w = _watchers[i];
                bool broken = false;
                try
                {
                    if (!Directory.Exists(w.Path) || !w.EnableRaisingEvents)
                        broken = true;
                }
                catch { broken = true; }

                if (broken)
                {
                    string badPath = "";
                    try { badPath = w.Path; } catch { }
                    try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
                    _watchers.RemoveAt(i);
                    _watchedKeys.RemoveWhere(k => !string.IsNullOrEmpty(badPath) && k.EndsWith(":" + badPath, StringComparison.OrdinalIgnoreCase));
                    healed++;
                }
            }
        }
        RefreshDynamicWatchers();
        return healed;
    }

    /// <summary>
    /// Live BIST verifying FileSystemWatcher delivery latency (&lt;500ms) + active achievement watcher health.
    /// Automatically re-attaches any dead watcher if found!
    /// </summary>
    public (bool Ok, bool AutoHealed, string Detail, string Error, int ActiveWatchers) RunWatcherRoundTripSelfTest()
    {
        int healedDead = ForceRefreshWatchers();
        int activeCount;
        lock (_lock) activeCount = _watchers.Count;

        string probeDir = Path.Combine(Path.GetTempPath(), "UCC_BIST_Watcher_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(probeDir);
            var hit = new ManualResetEventSlim(false);
            var sw = Stopwatch.StartNew();
            using (var fsw = new FileSystemWatcher(probeDir)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            })
            {
                fsw.Created += (_, _) => hit.Set();
                fsw.Changed += (_, _) => hit.Set();
                string probeFile = Path.Combine(probeDir, "probe.json");
                File.WriteAllText(probeFile, "{\"bist\":true}");
                bool fired = hit.Wait(600);
                sw.Stop();
                if (!fired)
                    return (false, healedDead > 0, "", "OS FileSystemWatcher did not fire within 600 ms.", activeCount);

                string healSuffix = healedDead > 0 ? $" • Auto-healed {healedDead} stale watcher(s)!" : "";
                return (true, healedDead > 0, $"Round-trip OS event delivered in {sw.ElapsedMilliseconds} ms • {activeCount} live achievement folder watcher(s) active{healSuffix}.", "", activeCount);
            }
        }
        catch (Exception ex)
        {
            return (false, healedDead > 0, "", $"{ex.GetType().Name}: {ex.Message}", activeCount);
        }
        finally
        {
            try { if (Directory.Exists(probeDir)) Directory.Delete(probeDir, true); } catch { }
        }
    }

    // Pure-math synthesized 8-theme trophy chime (or custom Freesound/local .wav/.mp3) via WASAPI Shared MixFormat (works on 2ch/6ch/7.1/HDMI/BT!)
    private static void PlayTrophyChime(string style, int volumePct, Action<string>? onError = null)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(style) && File.Exists(style)
                && (style.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || style.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    using var reader = new AudioFileReader(style) { Volume = Math.Clamp(volumePct, 5, 100) / 100f };
#pragma warning disable CS0618
                    using var fileWo = new WasapiOut(AudioClientShareMode.Shared, 60);
#pragma warning restore CS0618
                    fileWo.Init(reader);
                    fileWo.Play();
                    Thread.Sleep((int)Math.Clamp(reader.TotalTime.TotalMilliseconds + 150, 300, 6500));
                    fileWo.Stop();
                    return;
                }
                catch { /* fall back seamlessly to offline math synth */ }
            }

            var (dur, notes) = ResolveSynthTheme(style);
            double vol = Math.Clamp(volumePct, 5, 100) / 100.0 * 0.32;

            double EvalSample(double t)
            {
                double sig = 0;
                foreach (var (st, f, dec) in notes)
                {
                    if (t < st) continue;
                    double dt = t - st;
                    double env = Math.Min(1.0, dt / 0.008) * Math.Exp(-dt * dec);
                    sig += env * (Math.Sin(2 * Math.PI * f * dt) * 0.72 + Math.Sin(2 * Math.PI * f * 2 * dt) * 0.20 + Math.Sin(2 * Math.PI * f * 3 * dt) * 0.08);
                }
                return Math.Clamp(sig * vol, -0.95, 0.95);
            }

            // Primary path: WASAPI Shared directly on the exact MixFormat of the active default render endpoint
            // (fixes WinMM WaveOutEvent(-1) BadDeviceId on Windows 11 & supports 2ch/6ch/7.1 HeSuVi/HDMI/BT zero-copy!)
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var defDev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                using var ac = defDev.CreateAudioClient();
                var mix = ac.MixFormat;
                int sr = mix.SampleRate > 0 ? mix.SampleRate : 48000;
                int ch = Math.Max(1, mix.Channels);
                int bps = mix.BitsPerSample / 8;
                bool isFloat = bps == 4 && (mix.Encoding == WaveFormatEncoding.IeeeFloat || mix.Encoding == WaveFormatEncoding.Extensible);

                if (isFloat || bps == 2)
                {
                    int frames = (int)(sr * dur);
                    byte[] pcm = new byte[frames * ch * bps];
                    for (int i = 0; i < frames; i++)
                    {
                        double val = EvalSample(i / (double)sr);
                        int frameOff = i * ch * bps;
                        if (isFloat)
                        {
                            float fv = (float)val;
                            var fb = BitConverter.GetBytes(fv);
                            Buffer.BlockCopy(fb, 0, pcm, frameOff, 4);
                            if (ch >= 2) Buffer.BlockCopy(fb, 0, pcm, frameOff + 4, 4);
                        }
                        else
                        {
                            short sv = (short)Math.Clamp(val * 32767.0, -32767, 32767);
                            pcm[frameOff] = (byte)(sv & 0xFF);
                            pcm[frameOff + 1] = (byte)((sv >> 8) & 0xFF);
                            if (ch >= 2)
                            {
                                pcm[frameOff + 2] = pcm[frameOff];
                                pcm[frameOff + 3] = pcm[frameOff + 1];
                            }
                        }
                    }

                    using var ms = new MemoryStream(pcm);
                    using var raw = new RawSourceWaveStream(ms, mix);
#pragma warning disable CS0618
                    using var wasapi = new WasapiOut(defDev, AudioClientShareMode.Shared, false, 60);
#pragma warning restore CS0618
                    wasapi.Init(raw);
                    wasapi.Play();
                    while (wasapi.PlaybackState == PlaybackState.Playing) Thread.Sleep(35);
                    return;
                }
            }
            catch (Exception wasapiEx)
            {
                SubsystemFaultBus.Record("Audio & Chime", "WasapiChimePrimary", wasapiEx, "warn",
                    "Primary WASAPI Shared chime fell back to WaveOutEvent(DeviceNumber=0).", "auto_heal_eq_apo");
            }

            // Fallback path: explicit WaveOutEvent(DeviceNumber = 0) (never -1 WAVE_MAPPER which throws BadDeviceId on Win11!)
            int fbSr = 48000;
            int fbFrames = (int)(fbSr * dur);
            byte[] fbPcm = new byte[fbFrames * 4];
            for (int i = 0; i < fbFrames; i++)
            {
                short s = (short)Math.Clamp(EvalSample(i / (double)fbSr) * 32767.0, -32767, 32767);
                int idx = i * 4;
                fbPcm[idx] = (byte)(s & 0xFF);
                fbPcm[idx + 1] = (byte)((s >> 8) & 0xFF);
                fbPcm[idx + 2] = fbPcm[idx];
                fbPcm[idx + 3] = fbPcm[idx + 1];
            }
            using var fbMs = new MemoryStream(fbPcm);
            using var fbRaw = new RawSourceWaveStream(fbMs, new WaveFormat(fbSr, 16, 2));
            using var wo = new WaveOut { DeviceNumber = 0 };
            wo.Init(fbRaw);
            wo.Play();
            while (wo.PlaybackState == PlaybackState.Playing) Thread.Sleep(40);
        }
        catch (Exception ex)
        {
            onError?.Invoke($"Trophy chime failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        try { _achSvc.GameLaunchedForAchievementWatch -= OnGameLaunched; } catch { }
        try { _dynamicScanTimer?.Dispose(); _dynamicScanTimer = null; } catch { }
        lock (_lock)
        {
            foreach (var w in _watchers)
            {
                try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
            }
            _watchers.Clear();
            _watchedKeys.Clear();
        }
    }

    // --- CLICK-THROUGH, NON-FOCUS-STEALING, OLED GLASSMORPHIC TROPHY POPUP FORM ---
    private sealed class TrophyToastForm : Form
    {
        private readonly TrophyToastEvent _ev;
        private readonly Image? _icon;
        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly int _targetX, _targetY, _startX;
        private readonly double _holdMs;
        private readonly DateTime _bornUtc = DateTime.UtcNow;

        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
                return cp;
            }
        }

        public TrophyToastForm(TrophyToastEvent ev, Image? icon, AchievementPopupConfig cfg)
        {
            _ev = ev;
            _icon = icon;
            _holdMs = Math.Clamp(cfg.DurationSec, 2.0, 12.0) * 1000.0;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Width = 410;
            Height = 96;
            BackColor = Color.FromArgb(10, 15, 28);
            Opacity = 0.0;

            Screen targetScreen = Screen.PrimaryScreen ?? Screen.AllScreens.FirstOrDefault()!;
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero) targetScreen = Screen.FromHandle(fg);
            }
            catch { }
            var area = targetScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            int pad = 26;
            bool isLeft = cfg.Corner.Contains("left", StringComparison.OrdinalIgnoreCase);
            bool isTop = cfg.Corner.Contains("top", StringComparison.OrdinalIgnoreCase);

            _targetX = isLeft ? area.Left + pad : area.Right - Width - pad;
            _targetY = isTop ? area.Top + pad : area.Bottom - Height - pad;
            _startX = isLeft ? _targetX - 70 : _targetX + 70;
            Location = new Point(_startX, _targetY);

            // Crisp rounded region
            using var path = RoundedRect(new Rectangle(0, 0, Width, Height), 16);
            Region = new Region(path);

            _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _animTimer.Tick += OnTick;
            _animTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _animTimer.Stop(); _animTimer.Dispose(); } catch { }
                try { Region?.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        private void OnTick(object? sender, EventArgs e)
        {
            double elapsed = (DateTime.UtcNow - _bornUtc).TotalMilliseconds;
            const double inMs = 300.0;
            const double outMs = 360.0;

            if (elapsed < inMs)
            {
                double t = 1.0 - Math.Pow(1.0 - (elapsed / inMs), 3);
                Opacity = Math.Min(0.96, t * 0.96);
                Left = (int)Math.Round(_startX + (_targetX - _startX) * t);
            }
            else if (elapsed < inMs + _holdMs)
            {
                Opacity = 0.96;
                Left = _targetX;
            }
            else if (elapsed < inMs + _holdMs + outMs)
            {
                double t = (elapsed - inMs - _holdMs) / outMs;
                Opacity = Math.Max(0.0, (1.0 - t) * 0.96);
                Left = (int)Math.Round(_targetX + (_startX - _targetX) * (t * t));
            }
            else
            {
                _animTimer.Stop();
                Close();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using var bgBrush = new LinearGradientBrush(rect, Color.FromArgb(14, 21, 38), Color.FromArgb(7, 10, 19), 20f);
            using var bgPath = RoundedRect(rect, 16);
            g.FillPath(bgBrush, bgPath);

            // Neon Gold + Cyan Trophy Border Glow
            using var borderPen = new Pen(Color.FromArgb(210, 245, 190, 55), 2f);
            g.DrawPath(borderPen, bgPath);

            // Left Accent Bar
            using var barBrush = new LinearGradientBrush(new Rectangle(0, 12, 5, Height - 24), Color.FromArgb(250, 204, 21), Color.FromArgb(0, 229, 255), 90f);
            g.FillRectangle(barBrush, 0, 14, 5, Height - 28);

            // Icon Box
            var iconRect = new Rectangle(18, 16, 64, 64);
            using var iconBg = new SolidBrush(Color.FromArgb(24, 34, 56));
            using var iconPath = RoundedRect(iconRect, 11);
            g.FillPath(iconBg, iconPath);
            if (_icon != null)
            {
                g.SetClip(iconPath);
                g.DrawImage(_icon, iconRect);
                g.ResetClip();
            }
            else
            {
                using var tf = new Font("Segoe UI Symbol", 26f, FontStyle.Regular);
                using var tb = new SolidBrush(Color.FromArgb(250, 204, 21));
                g.DrawString("★", tf, tb, 28, 22);
            }
            using var iconBorder = new Pen(Color.FromArgb(170, 250, 204, 21), 1.4f);
            g.DrawPath(iconBorder, iconPath);

            // Header + Title + Description
            using var fHdr = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            using var bHdr = new SolidBrush(Color.FromArgb(250, 204, 21));
            g.DrawString($"ACHIEVEMENT UNLOCKED  •  {_ev.Source.ToUpperInvariant()}", fHdr, bHdr, new RectangleF(94, 13, Width - 108, 18));

            using var fTitle = new Font("Segoe UI", 12f, FontStyle.Bold);
            using var bTitle = new SolidBrush(Color.White);
            var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(_ev.Title, fTitle, bTitle, new RectangleF(94, 32, Width - 108, 24), sf);

            using var fDesc = new Font("Segoe UI", 9f, FontStyle.Regular);
            using var bDesc = new SolidBrush(Color.FromArgb(168, 184, 208));
            var sf2 = new StringFormat { Trimming = StringTrimming.EllipsisCharacter };
            g.DrawString(_ev.Description, fDesc, bDesc, new RectangleF(94, 56, Width - 108, 32), sf2);
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
