using System.Collections.Concurrent;
using System.Text;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

/// <summary>
/// Event-driven watcher that:
/// 1) Automatically ingests newly completed downloads &amp; external file drops (Movies, TV Series episodes,
///    Music FLAC/MP3, and Games) across DownloadsDir and configured library vaults without manual Rescan clicks.
/// 2) Listens to Windows WM_DEVICECHANGE (PnP hotplug / driver install), SystemEvents.DisplaySettingsChanged,
///    and Display/Audio Class Registry DriverVersion updates to automatically invalidate &amp; rescan
///    PerformanceDriversService, DevicesAndHistoryService, and installed companion tools.
/// Both behaviors are individually configurable via PcProfile.AutoIngestDownloadsToLibrary and
/// PcProfile.AutoRescanOnHardwareAndDriverEvents.
/// </summary>
public sealed class LiveLibraryAndHardwareWatcherService : IDisposable
{
    public const int WM_DEVICECHANGE = 0x0219;
    public const int DBT_DEVNODES_CHANGED = 0x0007;
    public const int DBT_DEVICEARRIVAL = 0x8000;
    public const int DBT_DEVICEREMOVECOMPLETE = 0x8004;

    private static readonly HashSet<string> WatchedMediaAndGameExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m2ts", ".avi", ".webm", ".mov", ".wmv",
        ".srt", ".ass", ".ssa", ".vtt",
        ".flac", ".mp3", ".wav", ".m4a", ".ogg", ".opus", ".aac",
        ".iso", ".nsp", ".xci", ".exe"
    };

    private static readonly HashSet<string> IgnoredTempExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".!qb", ".part", ".crdownload", ".tmp", ".partial", ".downloading", ".aria2",
        ".json", ".log", ".db", ".db-wal", ".db-shm", ".bak", ".old"
    };

    private readonly ProcessRunner _runner;
    private readonly CinemaAndSystemService _cinema;
    private readonly TvSeriesService _tv;
    private readonly TasteDiscoveryAndSpaceService _tasteSpace;
    private readonly GamesCoopAndOverlaysService _games;
    private readonly MusicAndQobuzService _musicQobuz;
    private readonly CollectionsAndMusicDlService _universalMusic;
    private readonly PerformanceDriversService _perf;
    private readonly DevicesAndHistoryService _devices;

    private readonly List<FileSystemWatcher> _fsWatchers = new();
    private readonly ConcurrentDictionary<string, string> _pendingFsPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _recentlyHandledPaths = new(StringComparer.OrdinalIgnoreCase);
    private System.Threading.Timer? _fsDebounceTimer;
    private System.Threading.Timer? _hwDebounceTimer;
    private System.Threading.Timer? _driverRegistryPollTimer;

    private readonly Lock _hwGate = new();
    private string _pendingHwReason = "";
    private long _lastHwRescanUnixMs;
    private int _hwRescanRunning;
    private Dictionary<string, string> _baselineDriverVersions = new(StringComparer.OrdinalIgnoreCase);
    private bool _displayEventSubscribed;
    private volatile bool _disposed;

    public LiveLibraryAndHardwareWatcherService(
        ProcessRunner runner,
        CinemaAndSystemService cinema,
        TvSeriesService tv,
        TasteDiscoveryAndSpaceService tasteSpace,
        GamesCoopAndOverlaysService games,
        MusicAndQobuzService musicQobuz,
        CollectionsAndMusicDlService universalMusic,
        PerformanceDriversService perf,
        DevicesAndHistoryService devices)
    {
        _runner = runner;
        _cinema = cinema;
        _tv = tv;
        _tasteSpace = tasteSpace;
        _games = games;
        _musicQobuz = musicQobuz;
        _universalMusic = universalMusic;
        _perf = perf;
        _devices = devices;
    }

    public void Start(bool skipOsHooks = false)
    {
        if (skipOsHooks || _disposed) return;

        try
        {
            _baselineDriverVersions = ReadCoreDriverVersionsSnapshot();
        }
        catch { }

        SetupLibraryFileWatchers();

        try
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _displayEventSubscribed = true;
        }
        catch { }

        // Lightweight <0.4ms registry DriverVersion check every 25s to catch silent GPU/Chipset/Audio driver installs
        _driverRegistryPollTimer = new System.Threading.Timer(_ => PollDriverRegistryChanges(), null, TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(25));
    }

    /// <summary>
    /// Called synchronously when DownloadsTrackerService finishes a torrent/direct download so backend caches
    /// are invalidated BEFORE the UI receives the SSE refreshTargets notification.
    /// </summary>
    public string HandleCompletedDownloadImmediately(string title, string? path)
    {
        string domain = LiveEventBus.InferDomainFromPath(path, title);
        if (!string.IsNullOrWhiteSpace(path))
            _recentlyHandledPaths[path] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (PcProfileManager.Current.AutoIngestDownloadsToLibrary)
            InvalidateDomainCaches(domain);

        return domain;
    }

    public void InvalidateDomainCaches(string domain)
    {
        switch ((domain ?? "").ToLowerInvariant())
        {
            case "films":
                _cinema.InvalidateFilmsCache();
                _tasteSpace.InvalidateEnrichedCaches();
                break;
            case "tv":
                try { _tv.ScanAndMergeLocalSeries(); } catch { }
                break;
            case "music":
                _universalMusic.InvalidateLocalTracksCache();
                _musicQobuz.InvalidateMusicCache();
                break;
            case "games":
                _games.InvalidateGamesCache();
                _tasteSpace.InvalidateEnrichedCaches();
                break;
            default:
                // Unknown container inside Downloads\: refresh all 4 lightweight caches so whatever landed appears immediately
                _cinema.InvalidateFilmsCache();
                try { _tv.ScanAndMergeLocalSeries(); } catch { }
                _universalMusic.InvalidateLocalTracksCache();
                _games.InvalidateGamesCache();
                _tasteSpace.InvalidateEnrichedCaches();
                break;
        }
    }

    public void NotifyWindowsDeviceChange(int wParam)
    {
        if (_disposed || !PcProfileManager.Current.AutoRescanOnHardwareAndDriverEvents) return;
        if (wParam != DBT_DEVNODES_CHANGED && wParam != DBT_DEVICEARRIVAL && wParam != DBT_DEVICEREMOVECOMPLETE)
            return;

        string reason = wParam switch
        {
            DBT_DEVICEARRIVAL => "Device Connected",
            DBT_DEVICEREMOVECOMPLETE => "Device Disconnected",
            _ => "Windows PnP / Driver Node Change"
        };
        ScheduleHardwareAndDriverRescan(reason, debounceMs: 2800);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed || !PcProfileManager.Current.AutoRescanOnHardwareAndDriverEvents) return;
        ScheduleHardwareAndDriverRescan("Display Topology / Refresh Rate Changed", debounceMs: 2200);
    }

    private void ScheduleHardwareAndDriverRescan(string reason, int debounceMs)
    {
        if (_disposed) return;
        lock (_hwGate)
        {
            _pendingHwReason = reason;
            if (_hwDebounceTimer == null)
                _hwDebounceTimer = new System.Threading.Timer(_ => ExecuteHardwareAndDriverRescanAsync(), null, debounceMs, Timeout.Infinite);
            else
                _hwDebounceTimer.Change(debounceMs, Timeout.Infinite);
        }
    }

    private void PollDriverRegistryChanges()
    {
        if (_disposed || !PcProfileManager.Current.AutoRescanOnHardwareAndDriverEvents) return;
        try
        {
            var current = ReadCoreDriverVersionsSnapshot();
            if (current.Count == 0) return;

            var diffs = new List<(string Device, string OldVer, string NewVer)>();
            foreach (var kv in current)
            {
                if (_baselineDriverVersions.TryGetValue(kv.Key, out var oldVer))
                {
                    if (!string.Equals(oldVer, kv.Value, StringComparison.OrdinalIgnoreCase))
                        diffs.Add((kv.Key, oldVer, kv.Value));
                }
                else if (_baselineDriverVersions.Count > 0)
                {
                    diffs.Add((kv.Key, "Not Installed", kv.Value));
                }
            }

            _baselineDriverVersions = current;
            if (diffs.Count > 0)
            {
                var first = diffs[0];
                _ = RunHardwareRescanCoreAsync(
                    reason: $"Driver Updated: {first.Device}",
                    driverDiff: first);
            }
        }
        catch { }
    }

    private void ExecuteHardwareAndDriverRescanAsync()
    {
        if (_disposed || !PcProfileManager.Current.AutoRescanOnHardwareAndDriverEvents) return;
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (nowMs - Interlocked.Read(ref _lastHwRescanUnixMs) < 7500) return;

        string reason;
        lock (_hwGate) { reason = _pendingHwReason; }

        // Check if this WM_DEVICECHANGE / DisplaySettingsChanged also brought a new GPU or Audio driver version!
        (string Device, string OldVer, string NewVer)? detectedDriverDiff = null;
        try
        {
            var current = ReadCoreDriverVersionsSnapshot();
            foreach (var kv in current)
            {
                if (_baselineDriverVersions.TryGetValue(kv.Key, out var oldVer) && !string.Equals(oldVer, kv.Value, StringComparison.OrdinalIgnoreCase))
                {
                    detectedDriverDiff = (kv.Key, oldVer, kv.Value);
                    break;
                }
            }
            if (current.Count > 0) _baselineDriverVersions = current;
        }
        catch { }

        _ = RunHardwareRescanCoreAsync(reason, detectedDriverDiff);
    }

    private async Task RunHardwareRescanCoreAsync(string reason, (string Device, string OldVer, string NewVer)? driverDiff)
    {
        if (Interlocked.CompareExchange(ref _hwRescanRunning, 1, 0) != 0) return;
        Interlocked.Exchange(ref _lastHwRescanUnixMs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        try
        {
            PcProfileManager.RefreshInstalledTools();
            _devices.InvalidateAndRescanBackground();
            _perf.InvalidateOverviewCache();
            await _perf.GetOverviewAsync(forceRefresh: true);

            if (driverDiff.HasValue)
            {
                var d = driverDiff.Value;
                _runner.Log("Hardware Watcher", $"Auto-detected driver update on {d.Device}: {d.OldVer} -> {d.NewVer}");
                LiveEventBus.Emit(
                    category: "hardware_audio_display",
                    title: $"Driver Update Detected: {d.Device}",
                    summary: "Automatically refreshed Driver Inventory, Hardware Readiness & Connected Devices.",
                    severity: "success",
                    beforeValue: d.OldVer,
                    afterValue: d.NewVer,
                    refreshTargets: new[] { "perf", "devices", "displays", "audio", "dashboard" },
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-drivers", Label = "Open Drivers & Hardware" },
                    source: "Hardware Watcher");
            }
            else
            {
                _runner.Log("Hardware Watcher", $"Auto-rescanned hardware & devices ({reason})");
                LiveEventBus.Emit(
                    category: "hardware_audio_display",
                    title: $"Hardware Auto-Scan: {reason}",
                    summary: "Synced Connected Devices, Display Topology & Driver Inventory.",
                    severity: "info",
                    refreshTargets: new[] { "devices", "perf", "displays", "audio", "dashboard" },
                    source: "Hardware Watcher",
                    suppressPopup: true);
            }
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _hwRescanRunning, 0);
        }
    }

    public static Dictionary<string, string> ReadCoreDriverVersionsSnapshot()
    {
        var snap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Display Adapters ({4d36e968...}) + Sound/Video/Game Controllers ({4d36e96c...})
        string[] classGuids =
        {
            @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}",
            @"SYSTEM\CurrentControlSet\Control\Class\{4d36e96c-e325-11ce-bfc1-08002be10318}"
        };
        foreach (var rel in classGuids)
        {
            try
            {
                using var cls = Registry.LocalMachine.OpenSubKey(rel);
                if (cls == null) continue;
                foreach (var sub in cls.GetSubKeyNames())
                {
                    if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                    using var k = cls.OpenSubKey(sub);
                    string desc = (k?.GetValue("DriverDesc")?.ToString() ?? "").Trim();
                    string ver = (k?.GetValue("DriverVersion")?.ToString() ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(desc) || string.IsNullOrWhiteSpace(ver)) continue;
                    snap[$"{desc} [{sub}]"] = ver;
                }
            }
            catch { }
        }
        return snap;
    }

    private void SetupLibraryFileWatchers()
    {
        var prof = PcProfileManager.Current;
        var candidateDirs = new List<string?>
        {
            prof.DownloadsDir,
            prof.PrimaryFilmDir,
            prof.MusicLibraryDir,
            prof.PrimaryGameVault
        };
        if (prof.FilmRoots != null) candidateDirs.AddRange(prof.FilmRoots);
        if (prof.SeriesRoots != null) candidateDirs.AddRange(prof.SeriesRoots);
        if (prof.ExtraGameVaults != null) candidateDirs.AddRange(prof.ExtraGameVaults);

        var uniqueDirs = candidateDirs
            .Where(d => !string.IsNullOrWhiteSpace(d) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(d))
            .Select(d => { try { return Path.GetFullPath(d!).TrimEnd('\\'); } catch { return ""; } })
            .Where(d => d.Length >= 3 && Directory.Exists(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Remove subdirectories already covered by a watched parent directory
        var rootsOnly = uniqueDirs
            .Where(d => !uniqueDirs.Any(parent => !parent.Equals(d, StringComparison.OrdinalIgnoreCase) && d.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        foreach (var dir in rootsOnly)
        {
            try
            {
                var fsw = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 32768,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size
                };
                fsw.Created += (_, e) => OnMediaFileEvent(e.FullPath);
                fsw.Renamed += (_, e) => OnMediaFileEvent(e.FullPath);
                fsw.EnableRaisingEvents = true;
                _fsWatchers.Add(fsw);
            }
            catch { }
        }
    }

    private void OnMediaFileEvent(string? fullPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(fullPath) || !PcProfileManager.Current.AutoIngestDownloadsToLibrary)
            return;

        if (fullPath.Contains(@"\ControlCenter\", StringComparison.OrdinalIgnoreCase)
            || fullPath.Contains(@"\WebView2Data\", StringComparison.OrdinalIgnoreCase)
            || fullPath.Contains(".ucc_", StringComparison.OrdinalIgnoreCase)
            || fullPath.Contains(@"\$RECYCLE.BIN\", StringComparison.OrdinalIgnoreCase))
            return;

        string ext = Path.GetExtension(fullPath);
        if (string.IsNullOrWhiteSpace(ext) || IgnoredTempExts.Contains(ext) || !WatchedMediaAndGameExts.Contains(ext))
            return;

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_recentlyHandledPaths.TryGetValue(fullPath, out long handledMs) && (nowMs - handledMs) < 15000)
            return;

        string domain = LiveEventBus.InferDomainFromPath(fullPath);
        if (domain == "downloads") return;

        _pendingFsPaths[fullPath] = domain;
        if (_fsDebounceTimer == null)
            _fsDebounceTimer = new System.Threading.Timer(_ => FlushPendingMediaEvents(), null, 2400, Timeout.Infinite);
        else
            _fsDebounceTimer.Change(2400, Timeout.Infinite);
    }

    private void FlushPendingMediaEvents()
    {
        if (_disposed || _pendingFsPaths.IsEmpty || !PcProfileManager.Current.AutoIngestDownloadsToLibrary)
            return;

        var batch = new List<(string Path, string Domain)>();
        foreach (var kv in _pendingFsPaths.ToArray())
        {
            if (_pendingFsPaths.TryRemove(kv.Key, out var dom))
                batch.Add((kv.Key, dom));
        }
        if (batch.Count == 0) return;

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var valid = new List<(string Path, string Domain)>();
        foreach (var item in batch)
        {
            if (_recentlyHandledPaths.TryGetValue(item.Path, out long prev) && (nowMs - prev) < 15000)
                continue;
            try
            {
                if (!File.Exists(item.Path)) continue;
                var fi = new FileInfo(item.Path);
                if (fi.Length < 512) continue; // skip 0-byte preallocated placeholders
                valid.Add(item);
                _recentlyHandledPaths[item.Path] = nowMs;
            }
            catch { }
        }

        if (_recentlyHandledPaths.Count > 200)
        {
            foreach (var kv in _recentlyHandledPaths.ToArray())
                if (nowMs - kv.Value > 60000) _recentlyHandledPaths.TryRemove(kv.Key, out _);
        }

        if (valid.Count == 0) return;

        var affectedDomains = valid.Select(v => v.Domain).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var dom in affectedDomains)
            InvalidateDomainCaches(dom);

        string primaryDom = affectedDomains[0];
        string firstFile = Path.GetFileName(valid[0].Path);
        var refreshTargets = new List<string>(affectedDomains) { "quickhub", "dashboard" };
        _runner.Log("Auto-Library", $"Auto-ingested {valid.Count} new media/game file(s) -> {string.Join(", ", affectedDomains)} ({firstFile})");

        LiveEventBus.Emit(
            category: "download_finished",
            title: valid.Count == 1 ? $"Added to Library: {firstFile}" : $"Added {valid.Count} New Items to Library",
            summary: $"Automatically indexed into {string.Join(", ", affectedDomains.Select(d => d.ToUpperInvariant()))} library.",
            severity: "success",
            refreshTargets: refreshTargets,
            jumpTarget: LiveEventBus.BuildJumpForDomain(primaryDom),
            source: "Auto-Library Watcher");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_displayEventSubscribed)
        {
            try { SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged; } catch { }
            _displayEventSubscribed = false;
        }
        try { _fsDebounceTimer?.Dispose(); } catch { }
        try { _hwDebounceTimer?.Dispose(); } catch { }
        try { _driverRegistryPollTimer?.Dispose(); } catch { }
        foreach (var fsw in _fsWatchers)
        {
            try
            {
                fsw.EnableRaisingEvents = false;
                fsw.Dispose();
            }
            catch { }
        }
        _fsWatchers.Clear();
    }
}
