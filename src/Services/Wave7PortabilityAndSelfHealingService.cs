using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

public sealed class Wave7StudioConfig
{
    public bool AutoHealPathsOnBoot { get; set; } = true;
    public bool AutoSyncLudusaviConfig { get; set; } = true;
    public bool AutoBindDualPinkMicsInApo { get; set; } = true;
    public bool AutoUnloadAiVramOnGameLaunch { get; set; } = true;
    public bool FullStopLlamaSubprocessOnGameLaunch { get; set; } = true;
    public bool NvmeThermalWatchdogEnabled { get; set; } = true;
    public double NvmeThermalAlertThresholdC { get; set; } = 70.0;
    public Dictionary<string, string> PerDeviceApoIncludes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> CompetitiveHighHzGames { get; set; } = new()
    {
        "DOOM Eternal",
        "Counter-Strike 2",
        "Overwatch 2",
        "Apex Legends",
        "Quake Champions",
        "Tom Clancy's Rainbow Six Siege",
        "VALORANT"
    };
}

public sealed record PathDoctorFinding(
    string Id,
    string Domain,
    string ItemName,
    string OldPath,
    string SuggestedNewPath,
    string MatchMethod, // NtfsFileId | XxHash64_12KB | ExactExecutableLeaf | VolumeGuidRemap | BrokenOnly
    bool CanAutoHeal,
    bool Healed
);

public sealed record DiscoveredAiModelCard(
    string FileName,
    string FullPath,
    string Ecosystem, // GameTools | ExtraAiVault | HuggingFace | LMStudio | LlamaCache | Ollama
    double FileSizeGb,
    string Architecture,
    string Quantization,
    double EstimatedVram4kCtxGb,
    double EstimatedVram16kCtxGb,
    double MinRecommendedGpuVramGb,
    bool FitsCurrentGpu80Pct,
    bool IsOptimalForCurrentGpu
);

/// <summary>
/// Wave 7 (v10.27.0) Universal Portability, Zero-Hardcoded-Path Architecture &amp; Self-Healing Studio:
/// - Pitch 1: Hybrid NTFS 64-bit FileId + 12 KB XxHash64 Fingerprint Path Doctor &amp; Broken .lnk Auto-Healer
/// - Pitch 2: Zero-Footprint 'Plug-Into-Any-PC' Portable NVMe/USB Mode + Dual Host/Portable Library Merge
/// - Pitch 3: Native Multi-Device Equalizer APO Studio (Simultaneous 'Device: &lt;Name&gt;; &lt;GUID&gt;' + Dual Rear/Front Pink Mic Auto-Bind)
/// - Pitch 4: GGUF 4KB Header VRAM Calculator + Multi-Cache Zero-Copy Importer + Instant 0-MB Game-Launch VRAM Unloader
/// - Pitch 5: Strict Hardware/Identity Split + AES-256-GCM Cross-PC Delta Sync
/// - Pitch 7: Auto-Synced Ludusavi config.yaml + Rescued Save Vault Inspector &amp; Importer
/// - Pitch 8: Universal Multi-Game 480 Hz Competitive Roster &amp; All-Engine HDR Peak-Nits Sync
/// - Pitch 9: Immutable Volume GUID Drive-Letter Shield &amp; Zero-Admin NVMe Thermal Watchdog
/// - Pitch 10: 1-Click Sanitized '.ucc-blueprint.json' Zero-Secret Friend Blueprint Exporter/Importer
/// - Pitch 11: Toggleable Per-Category Live Event Toasts (path_healed, vram_unloaded, storage_thermal, portable_sync)
/// </summary>
public sealed class Wave7PortabilityAndSelfHealingService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient LocalProbeHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    { Timeout = TimeSpan.FromMilliseconds(1800) };

    private readonly ProcessRunner _runner;
    private readonly string _ccDir;
    private readonly string _cfgPath;
    private readonly string _fileIndexCachePath;
    private readonly Lock _lock = new();
    private Wave7StudioConfig _cfg;

    private GameMetricsOverlayService? _gameOverlay;
    private CloudPartyAndSyncService? _cloudParty;
    private GamesCoopAndOverlaysService? _gamesCoop;
    private CinemaAndSystemService? _cinema;
    private TvSeriesService? _tvSeries;
    private DownloadsTrackerService? _dlTracker;

    private CancellationTokenSource? _watchdogCts;
    private bool _prevGameActive;
    private DateTime _lastThermalAlertUtc = DateTime.MinValue;
    private DateTime _lastVramUnloadUtc = DateTime.MinValue;
    private int _vramUnloadsSessionCount;
    private string _lastVramUnloadNote = "Armed — monitors 3D game launches & frees 100% Local AI GPU VRAM automatically.";
    private List<object> _lastPathDoctorReport = new();
    private DateTime _lastPathScanUtc = DateTime.MinValue;
    private object? _cachedFullStatus;
    private DateTime _cachedFullStatusUtc = DateTime.MinValue;

    public void InvalidateStatusCache()
    {
        lock (_lock)
        {
            _cachedFullStatus = null;
            _cachedFullStatusUtc = DateTime.MinValue;
        }
    }

    public Wave7PortabilityAndSelfHealingService(ProcessRunner runner)
    {
        _runner = runner;
        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(_ccDir);
        _cfgPath = Path.Combine(_ccDir, "wave7-portability-studio.json");
        _fileIndexCachePath = Path.Combine(_ccDir, "wave7-ntfs-fingerprint-index.json");
        _cfg = LoadConfig();
    }

    public void AttachServices(
        GameMetricsOverlayService gameOverlay,
        CloudPartyAndSyncService cloudParty,
        GamesCoopAndOverlaysService gamesCoop,
        CinemaAndSystemService cinema,
        TvSeriesService tvSeries,
        DownloadsTrackerService? dlTracker = null)
    {
        _gameOverlay = gameOverlay;
        _cloudParty = cloudParty;
        _gamesCoop = gamesCoop;
        _cinema = cinema;
        _tvSeries = tvSeries;
        _dlTracker = dlTracker;
    }

    private Wave7StudioConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_cfgPath))
            {
                var loaded = JsonSerializer.Deserialize<Wave7StudioConfig>(File.ReadAllText(_cfgPath), JsonOpts);
                if (loaded != null) return loaded;
            }
        }
        catch { }
        return new Wave7StudioConfig();
    }

    private void SaveConfigLocked()
    {
        try
        {
            AtomicJsonStore.WriteText(_cfgPath, JsonSerializer.Serialize(_cfg, JsonOpts));
        }
        catch { }
    }

    public void StartBackgroundGuardians(bool skipBackgroundWork = false)
    {
        if (skipBackgroundWork || PcProfileManager.PortableIsolatedMode) return;
        if (_watchdogCts != null) return;
        _watchdogCts = new CancellationTokenSource();
        var ct = _watchdogCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1800, ct);
                Wave7StudioConfig snap;
                lock (_lock) snap = _cfg;

                if (snap.AutoSyncLudusaviConfig)
                {
                    try { SyncLudusaviConfigFromProfile(emitToast: false); } catch { }
                }
                if (snap.AutoBindDualPinkMicsInApo)
                {
                    try { EnsureDualPinkMicsBoundInEqualizerApo(emitToast: false); } catch { }
                }
                if (snap.AutoHealPathsOnBoot)
                {
                    try { await ScanAndHealPathsAsync(autoHealSafe: true, emitToastOnlyIfHealed: true); } catch { }
                }

                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(3500, ct);
                    await PollGameLaunchVramAndThermalWatchdogAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }, ct);
    }

    private async Task PollGameLaunchVramAndThermalWatchdogAsync(CancellationToken ct)
    {
        Wave7StudioConfig snap;
        lock (_lock) snap = _cfg;

        // 1. Instant 0-MB Game-Launch Local AI VRAM Unloader + Automatic Online Game-Ping Torrent Bandwidth Guard
        var overlaySnap = _gameOverlay?.GetLiveSnapshot();
        bool isGameNow = overlaySnap?.IsGameActive ?? false;
        string activeApp = overlaySnap?.ActiveApp ?? "3D Game";
        string? activeExe = overlaySnap?.ActiveExe;
        if (isGameNow != _prevGameActive && _dlTracker != null)
        {
            try { await _dlTracker.NotifyGameActivityForBandwidthGuardAsync(isGameNow, activeExe); } catch { }
        }
        if (snap.AutoUnloadAiVramOnGameLaunch && isGameNow && !_prevGameActive)
        {
            if ((DateTime.UtcNow - _lastVramUnloadUtc).TotalSeconds > 10)
            {
                await UnloadAllLocalAiVramImmediatelyAsync($"3D Game Launched ({activeApp})", emitToast: true);
            }
        }
        _prevGameActive = isGameNow;

        // 2. Zero-Admin NVMe Thermal Watchdog (every ~60s, never wakes sleeping mechanical HDDs)
        if (snap.NvmeThermalWatchdogEnabled && (DateTime.UtcNow - _lastThermalAlertUtc).TotalSeconds >= 60)
        {
            var drives = UniversalPlatformResolver.GetAllDriveHardwareSnapshots();
            foreach (var d in drives)
            {
                if (d.TemperatureCelsius.HasValue && d.TemperatureCelsius.Value >= snap.NvmeThermalAlertThresholdC)
                {
                    _lastThermalAlertUtc = DateTime.UtcNow;
                    LiveEventBus.Emit(
                        category: "storage_thermal",
                        title: $"NVMe Thermal Warning: {d.DriveRoot.TrimEnd('\\')} at {d.TemperatureCelsius.Value:0.#} °C",
                        summary: $"Drive {d.DriveRoot} ({d.VolumeLabel}) exceeded {snap.NvmeThermalAlertThresholdC:0.#} °C threshold — check case airflow or switch GPU to Quiet mode.",
                        severity: "warn",
                        beforeValue: $"<{snap.NvmeThermalAlertThresholdC:0} °C",
                        afterValue: $"{d.TemperatureCelsius.Value:0.#} °C",
                        jumpTarget: new LiveEventJumpTarget { Tab = "tab-setup", SubTab = "portability", Label = "Open Portability & Storage Health" },
                        source: "NVMe Watchdog");
                    break;
                }
            }
        }
    }

    // =========================================================================
    // MASTER DASHBOARD STATUS
    // =========================================================================

    public async Task<object> GetFullStatusAsync(string? mode = null, bool forceRefresh = false)
    {
        bool pathDoctorOnly = string.Equals(mode, "path_doctor_only", StringComparison.OrdinalIgnoreCase);

        if (!pathDoctorOnly && !forceRefresh)
        {
            lock (_lock)
            {
                if (_cachedFullStatus != null && (DateTime.UtcNow - _cachedFullStatusUtc).TotalSeconds < 20)
                    return _cachedFullStatus;
            }
        }

        Wave7StudioConfig snap;
        lock (_lock) snap = _cfg;
        var prof = PcProfileManager.Current;
        var drives = UniversalPlatformResolver.GetAllDriveHardwareSnapshots(prof);

        if (pathDoctorOnly)
        {
            return new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["mode"] = "path_doctor_only",
                ["version"] = AppVersionInfo.Version,
                ["config"] = snap,
                ["storageAndVolumes"] = new Dictionary<string, object?>
                {
                    ["drives"] = drives,
                    ["knownVolumeGuidsCount"] = prof.KnownVolumeGuids.Count,
                    ["recentVolumeRemaps"] = UniversalPlatformResolver.GetRecentVolumeRemaps(),
                    ["disableArchiveHddWake"] = prof.DisableArchiveHddWake,
                    ["manualWakeAllowedDrives"] = prof.ManualWakeAllowedDrives,
                    ["manualSleepingPaths"] = prof.ManualSleepingPaths
                },
                ["pathDoctor"] = new Dictionary<string, object?>
                {
                    ["lastScannedUtc"] = _lastPathScanUtc == DateTime.MinValue ? null : _lastPathScanUtc.ToString("o"),
                    ["findings"] = _lastPathDoctorReport
                }
            };
        }

        var models = await DiscoverAllLocalAiModelsWithVramMathAsync();
        var apo = GetEqualizerApoMultiDeviceStatus();
        var ludu = InspectLudusaviAndRescuedSaves();
        var comp = GetCompetitiveRosterStatus();

        var fullResult = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["version"] = AppVersionInfo.Version,
            ["config"] = snap,
            ["portableMode"] = GetPortableModeStatus(),
            ["storageAndVolumes"] = new Dictionary<string, object?>
            {
                ["drives"] = drives,
                ["knownVolumeGuidsCount"] = prof.KnownVolumeGuids.Count,
                ["recentVolumeRemaps"] = UniversalPlatformResolver.GetRecentVolumeRemaps(),
                ["disableArchiveHddWake"] = prof.DisableArchiveHddWake,
                ["manualWakeAllowedDrives"] = prof.ManualWakeAllowedDrives,
                ["manualSleepingPaths"] = prof.ManualSleepingPaths
            },
            ["pathDoctor"] = new Dictionary<string, object?>
            {
                ["lastScannedUtc"] = _lastPathScanUtc == DateTime.MinValue ? null : _lastPathScanUtc.ToString("o"),
                ["findings"] = _lastPathDoctorReport
            },
            ["equalizerApoStudio"] = apo,
            ["localAiHub"] = models,
            ["vramWatchdog"] = new Dictionary<string, object?>
            {
                ["enabled"] = snap.AutoUnloadAiVramOnGameLaunch,
                ["fullStopSubprocess"] = snap.FullStopLlamaSubprocessOnGameLaunch,
                ["unloadsThisSession"] = _vramUnloadsSessionCount,
                ["lastNote"] = _lastVramUnloadNote
            },
            ["ludusaviAndSaves"] = ludu,
            ["competitiveRoster"] = comp
        };

        lock (_lock)
        {
            _cachedFullStatus = fullResult;
            _cachedFullStatusUtc = DateTime.UtcNow;
        }
        return fullResult;
    }

    public object UpdateStudioConfig(JsonElement body)
    {
        lock (_lock)
        {
            if (body.TryGetProperty("autoHealPathsOnBoot", out var ah) && ah.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoHealPathsOnBoot = ah.GetBoolean();
            if (body.TryGetProperty("autoSyncLudusaviConfig", out var al) && al.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoSyncLudusaviConfig = al.GetBoolean();
            if (body.TryGetProperty("autoBindDualPinkMicsInApo", out var am) && am.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoBindDualPinkMicsInApo = am.GetBoolean();
            if (body.TryGetProperty("autoUnloadAiVramOnGameLaunch", out var av) && av.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.AutoUnloadAiVramOnGameLaunch = av.GetBoolean();
            if (body.TryGetProperty("fullStopLlamaSubprocessOnGameLaunch", out var fs) && fs.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.FullStopLlamaSubprocessOnGameLaunch = fs.GetBoolean();
            if (body.TryGetProperty("nvmeThermalWatchdogEnabled", out var nt) && nt.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _cfg.NvmeThermalWatchdogEnabled = nt.GetBoolean();
            if (body.TryGetProperty("nvmeThermalAlertThresholdC", out var th) && th.TryGetDouble(out double tVal))
                _cfg.NvmeThermalAlertThresholdC = Math.Clamp(tVal, 50.0, 95.0);
            SaveConfigLocked();
        }

        // Optional drive sleep override updates on PcProfile
        bool profDirty = false;
        var p = PcProfileManager.Current;
        if (body.TryGetProperty("disableArchiveHddWake", out var dw) && dw.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            p.DisableArchiveHddWake = dw.GetBoolean();
            profDirty = true;
        }
        if (body.TryGetProperty("manualWakeAllowedDrives", out var mwa) && mwa.ValueKind == JsonValueKind.Array)
        {
            p.ManualWakeAllowedDrives = mwa.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            profDirty = true;
        }
        if (profDirty) PcProfileManager.Save(p);

        InvalidateStatusCache();
        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["config"] = _cfg,
            ["message"] = "Saved Wave 7 Portability, Self-Healing & Watchdog settings."
        };
    }

    // =========================================================================
    // PITCH 1: HYBRID NTFS FILE-ID + 12 KB XXHASH64 PATH DOCTOR & AUTO-HEALER
    // =========================================================================

    private sealed class StoredPathFingerprint
    {
        public string Path { get; set; } = "";
        public uint VolumeSerial { get; set; }
        public ulong NtfsFileId { get; set; }
        public string Fast12KbHash { get; set; } = "";
        public string LeafName { get; set; } = "";
    }

    public async Task<object> ScanAndHealPathsAsync(bool autoHealSafe = true, bool emitToastOnlyIfHealed = false)
    {
        return await Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            var p = PcProfileManager.Current;
            var findings = new List<Dictionary<string, object?>>();
            int healedCount = 0;

            // 1. Heal physical Volume GUID drive-letter shifts first (<20 ms)
            var volRemaps = UniversalPlatformResolver.SyncAndHealVolumeGuids(p, PcProfileManager.PortableIsolatedMode);
            if (volRemaps.Count > 0)
            {
                PcProfileManager.Save(p);
                foreach (var vr in volRemaps)
                {
                    healedCount += vr.RemappedFieldsCount;
                    findings.Add(new Dictionary<string, object?>
                    {
                        ["id"] = "vol_" + Guid.NewGuid().ToString("N")[..8],
                        ["domain"] = "Volume GUID",
                        ["itemName"] = vr.VolumeGuid,
                        ["oldPath"] = vr.OldDriveRoot,
                        ["newPath"] = vr.NewDriveRoot,
                        ["matchMethod"] = "VolumeGuidRemap",
                        ["canAutoHeal"] = true,
                        ["healed"] = true
                    });
                }
            }

            // 2. Load previous NTFS FileId + 12KB XxHash64 index and build fresh live vault index (skipping sleeping HDDs)
            var prevIndex = new Dictionary<string, StoredPathFingerprint>(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(_fileIndexCachePath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<StoredPathFingerprint>>(File.ReadAllText(_fileIndexCachePath), JsonOpts);
                    if (loaded != null)
                        foreach (var it in loaded)
                            if (!string.IsNullOrWhiteSpace(it.Path)) prevIndex[it.Path] = it;
                }
                catch { }
            }

            var byFileId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var byLeafDir = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var byLeafExeOrVideo = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var updatedIndex = new List<StoredPathFingerprint>();

            var scanRoots = p.AllGameVaults()
                .Concat(p.FilmRoots)
                .Concat(p.SeriesRoots)
                .Concat(p.ExtraFilmVaults)
                .Where(r => !string.IsNullOrWhiteSpace(r) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(r, p) && Directory.Exists(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var root in scanRoots)
            {
                try
                {
                    if (Path.GetPathRoot(root)?.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) == true)
                        continue; // Skip bare drive root enumeration for speed

                    foreach (var subDir in Directory.EnumerateDirectories(root))
                    {
                        string leaf = Path.GetFileName(subDir);
                        if (string.IsNullOrWhiteSpace(leaf) || leaf.StartsWith('.')) continue;
                        byLeafDir.TryAdd(leaf, subDir);

                        var idInfo = UniversalPlatformResolver.TryGetNtfsFileId(subDir);
                        if (idInfo.Ok)
                        {
                            string fidKey = $"{idInfo.VolumeSerial:X8}:{idInfo.FileId:X16}";
                            byFileId[fidKey] = subDir;
                            updatedIndex.Add(new StoredPathFingerprint
                            {
                                Path = subDir,
                                VolumeSerial = idInfo.VolumeSerial,
                                NtfsFileId = idInfo.FileId,
                                LeafName = leaf
                            });
                        }

                        // Index top-level & 1-level deep executables/videos for instant moved-item matching
                        try
                        {
                            var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 2 };
                            foreach (var fp in Directory.EnumerateFiles(subDir, "*.*", opts))
                            {
                                string ext = Path.GetExtension(fp);
                                if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                                    && !ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase)
                                    && !ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                                    continue;
                                string fn = Path.GetFileName(fp);
                                if (!byLeafExeOrVideo.TryGetValue(fn, out var list))
                                {
                                    list = new List<string>();
                                    byLeafExeOrVideo[fn] = list;
                                }
                                if (list.Count < 6) list.Add(fp);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            string? TryResolveMovedPath(string brokenPath, bool expectDir, out string method)
            {
                method = "BrokenOnly";
                if (string.IsNullOrWhiteSpace(brokenPath)) return null;

                // Method A: NTFS 64-bit VolumeSerial + FileId match (handles instant same-drive renames!)
                if (prevIndex.TryGetValue(brokenPath, out var prevFp) && prevFp.NtfsFileId != 0)
                {
                    string fidKey = $"{prevFp.VolumeSerial:X8}:{prevFp.NtfsFileId:X16}";
                    if (byFileId.TryGetValue(fidKey, out string? movedTo) && (expectDir ? Directory.Exists(movedTo) : File.Exists(movedTo)))
                    {
                        method = "NtfsFileId";
                        return movedTo;
                    }
                }

                // Method B: 12 KB Head/Mid/Tail XxHash64 content fingerprint match across drives
                string leaf = Path.GetFileName(brokenPath.TrimEnd('\\', '/'));
                if (!expectDir && !string.IsNullOrWhiteSpace(leaf) && byLeafExeOrVideo.TryGetValue(leaf, out var cands) && cands.Count > 0)
                {
                    if (prevIndex.TryGetValue(brokenPath, out var prevFileFp) && !string.IsNullOrEmpty(prevFileFp.Fast12KbHash))
                    {
                        foreach (var c in cands)
                        {
                            if (UniversalPlatformResolver.ComputeFast12KbFingerprint(c) == prevFileFp.Fast12KbHash)
                            {
                                method = "XxHash64_12KB";
                                return c;
                            }
                        }
                    }
                    if (cands.Count == 1 && File.Exists(cands[0]))
                    {
                        method = "ExactExecutableLeaf";
                        return cands[0];
                    }
                }

                // Method C: Exact folder leaf inside configured vaults (cross-drive folder move)
                if (expectDir && !string.IsNullOrWhiteSpace(leaf) && byLeafDir.TryGetValue(leaf, out string? dirMatch) && Directory.Exists(dirMatch))
                {
                    method = "VaultFolderMatch";
                    return dirMatch;
                }

                return null;
            }

            // 3. Check & heal tracked TV Series folders (tv-series-tracker.json)
            string tvTrackerPath = Path.Combine(_ccDir, "tv-series-tracker.json");
            if (File.Exists(tvTrackerPath))
            {
                try
                {
                    var node = JsonNode.Parse(File.ReadAllText(tvTrackerPath)) as JsonArray;
                    bool tvDirty = false;
                    if (node != null)
                    {
                        foreach (var item in node.OfType<JsonObject>())
                        {
                            string title = item["Title"]?.GetValue<string>() ?? item["title"]?.GetValue<string>() ?? "TV Series";
                            string loc = item["LocalFolder"]?.GetValue<string>() ?? item["localFolder"]?.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(loc) || UniversalPlatformResolver.ShouldSkipSleepingStorage(loc, p)) continue;
                            if (Directory.Exists(loc)) continue;

                            string? replacement = TryResolveMovedPath(loc, expectDir: true, out string mth);
                            bool healed = false;
                            if (autoHealSafe && !string.IsNullOrEmpty(replacement))
                            {
                                if (item.ContainsKey("LocalFolder")) item["LocalFolder"] = replacement;
                                else item["localFolder"] = replacement;
                                tvDirty = true;
                                healed = true;
                                healedCount++;
                            }
                            findings.Add(new Dictionary<string, object?>
                            {
                                ["id"] = "tv_" + Guid.NewGuid().ToString("N")[..8],
                                ["domain"] = "TV Series",
                                ["itemName"] = title,
                                ["oldPath"] = loc,
                                ["newPath"] = replacement ?? "",
                                ["matchMethod"] = mth,
                                ["canAutoHeal"] = !string.IsNullOrEmpty(replacement),
                                ["healed"] = healed
                            });
                        }
                        if (tvDirty)
                            File.WriteAllText(tvTrackerPath, node.ToJsonString(UccJson.Indented), new UTF8Encoding(false));
                    }
                }
                catch { }
            }

            // 4. Check & heal Custom Games / Game Overrides (custom-games.json & game-overrides.json)
            foreach (var cfgName in new[] { "custom-games.json", "game-overrides.json" })
            {
                string gp = Path.Combine(_ccDir, cfgName);
                if (!File.Exists(gp)) continue;
                try
                {
                    var arr = JsonNode.Parse(File.ReadAllText(gp)) as JsonArray;
                    if (arr == null) continue;
                    bool dirty = false;
                    foreach (var obj in arr.OfType<JsonObject>())
                    {
                        string gName = obj["name"]?.GetValue<string>() ?? obj["Name"]?.GetValue<string>() ?? cfgName;
                        foreach (var prop in new[] { "exe", "Exe", "CustomExe", "targetPath", "dir", "Dir", "CustomDir", "installDir" })
                        {
                            if (!obj.ContainsKey(prop) || obj[prop] == null) continue;
                            string val = obj[prop]!.GetValue<string>() ?? "";
                            if (string.IsNullOrWhiteSpace(val) || val.Contains("://") || UniversalPlatformResolver.ShouldSkipSleepingStorage(val, p)) continue;
                            bool isDirProp = prop.Contains("dir", StringComparison.OrdinalIgnoreCase);
                            bool exists = isDirProp ? Directory.Exists(val) : File.Exists(val);
                            if (exists) continue;

                            string? rep = TryResolveMovedPath(val, expectDir: isDirProp, out string mth);
                            bool healed = false;
                            if (autoHealSafe && !string.IsNullOrEmpty(rep))
                            {
                                obj[prop] = rep;
                                dirty = true;
                                healed = true;
                                healedCount++;
                            }
                            findings.Add(new Dictionary<string, object?>
                            {
                                ["id"] = "gm_" + Guid.NewGuid().ToString("N")[..8],
                                ["domain"] = "Games & Overrides",
                                ["itemName"] = $"{gName} ({prop})",
                                ["oldPath"] = val,
                                ["newPath"] = rep ?? "",
                                ["matchMethod"] = mth,
                                ["canAutoHeal"] = !string.IsNullOrEmpty(rep),
                                ["healed"] = healed
                            });
                        }
                    }
                    if (dirty)
                        AtomicJsonStore.WriteText(gp, arr.ToJsonString(UccJson.Indented));
                }
                catch { }
            }

            // 5. Check & heal Desktop, Start Menu (recursive Programs\GameTools\*.lnk) & GameTools root .lnk shortcuts
            if (!PcProfileManager.PortableIsolatedMode)
            {
                string currentAppExe = Path.Combine(p.GameToolsDir, @"ControlCenter\app\UltimateControlCenter.exe");
                if (!File.Exists(currentAppExe))
                    currentAppExe = Environment.ProcessPath ?? "";
                string gtNorm = p.GameToolsDir.TrimEnd('\\', '/');
                string localAiNorm = Path.Combine(gtNorm, "LocalAI");

                string? RewriteStaleGameToolsSegment(string? rawStr)
                {
                    if (string.IsNullOrWhiteSpace(rawStr)) return rawStr;
                    string s = Regex.Replace(rawStr, @"(?i)[A-Z]:\\Users\\(?!Public\\)[^\\""']+\\Documents\\GameTools(?=[\\""'\s]|$)", gtNorm);
                    s = Regex.Replace(s, @"(?i)%USERPROFILE%\\Documents\\GameTools(?=[\\""'\s]|$)", gtNorm);
                    s = Regex.Replace(s, @"(?i)[A-Z]:\\Users\\(?!Public\\)[^\\""']+\\Documents\\LocalAI(?=[\\""'\s]|$)", localAiNorm);
                    return s;
                }

                var lnkScanSpec = new (string Folder, SearchOption Opt)[]
                {
                    (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), SearchOption.TopDirectoryOnly),
                    (Environment.GetFolderPath(Environment.SpecialFolder.Programs), SearchOption.AllDirectories),
                    (gtNorm, SearchOption.TopDirectoryOnly)
                };

                foreach (var (scFolder, opt) in lnkScanSpec)
                {
                    if (string.IsNullOrWhiteSpace(scFolder) || !Directory.Exists(scFolder)) continue;
                    try
                    {
                        foreach (var lnk in Directory.EnumerateFiles(scFolder, "*.lnk", opt))
                        {
                            var (target, workDir, args) = UniversalPlatformResolver.InspectWindowsShortcut(lnk);
                            if (string.IsNullOrWhiteSpace(target)) continue;

                            bool targetExists = File.Exists(target) || Directory.Exists(target);
                            string newTarget = target;
                            string newWorkDir = workDir ?? "";
                            string newArgs = args ?? "";
                            string mth = "BrokenOnly";
                            bool needsHeal = false;

                            if (!targetExists)
                            {
                                string? candTarget = null;
                                if (target.EndsWith("UltimateControlCenter.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(currentAppExe))
                                {
                                    candTarget = currentAppExe;
                                    mth = "SelfAppRelocation";
                                }
                                else
                                {
                                    string? rewritten = RewriteStaleGameToolsSegment(target);
                                    if (!string.IsNullOrEmpty(rewritten) && !rewritten.Equals(target, StringComparison.OrdinalIgnoreCase) && (File.Exists(rewritten) || Directory.Exists(rewritten)))
                                    {
                                        candTarget = rewritten;
                                        mth = "GameToolsRootMigration";
                                    }
                                    else
                                    {
                                        candTarget = TryResolveMovedPath(target, expectDir: false, out mth);
                                    }
                                }
                                if (!string.IsNullOrEmpty(candTarget))
                                {
                                    newTarget = candTarget;
                                    needsHeal = true;
                                }
                            }

                            string rewrittenArgs = RewriteStaleGameToolsSegment(newArgs) ?? "";
                            if (!rewrittenArgs.Equals(newArgs, StringComparison.OrdinalIgnoreCase))
                            {
                                newArgs = rewrittenArgs;
                                needsHeal = true;
                                if (mth == "BrokenOnly") mth = "ShortcutArgumentsMigration";
                            }

                            string rewrittenWd = RewriteStaleGameToolsSegment(newWorkDir) ?? "";
                            if (!rewrittenWd.Equals(newWorkDir, StringComparison.OrdinalIgnoreCase)
                                || (!string.IsNullOrWhiteSpace(newWorkDir) && !Directory.Exists(newWorkDir) && Directory.Exists(Path.GetDirectoryName(newTarget) ?? "")))
                            {
                                newWorkDir = Directory.Exists(rewrittenWd) ? rewrittenWd : (Path.GetDirectoryName(newTarget) ?? "");
                                needsHeal = true;
                                if (mth == "BrokenOnly") mth = "ShortcutWorkingDirMigration";
                            }

                            if (needsHeal || (!targetExists && target.Contains("GameTools", StringComparison.OrdinalIgnoreCase)))
                            {
                                bool healed = false;
                                if (autoHealSafe && needsHeal && (File.Exists(newTarget) || Directory.Exists(newTarget)))
                                {
                                    healed = UniversalPlatformResolver.RepairWindowsShortcut(lnk, newTarget, newWorkDir, newArgs);
                                    if (healed) healedCount++;
                                }
                                findings.Add(new Dictionary<string, object?>
                                {
                                    ["id"] = "lnk_" + Guid.NewGuid().ToString("N")[..8],
                                    ["domain"] = "Windows Shortcut (.lnk)",
                                    ["itemName"] = Path.GetFileName(lnk),
                                    ["oldPath"] = !targetExists ? target : $"{target} {args}".Trim(),
                                    ["newPath"] = !targetExists ? newTarget : $"{newTarget} {newArgs}".Trim(),
                                    ["matchMethod"] = mth,
                                    ["canAutoHeal"] = needsHeal,
                                    ["healed"] = healed
                                });
                            }
                        }
                    }
                    catch { }
                }
            }

            // 6. Save refreshed NTFS FileId + Fingerprint index for future instant rename/move tracking
            if (!PcProfileManager.PortableIsolatedMode && updatedIndex.Count > 0)
            {
                try
                {
                    AtomicJsonStore.WriteText(_fileIndexCachePath, JsonSerializer.Serialize(updatedIndex.Take(4000), JsonOpts));
                }
                catch { }
            }

            _lastPathDoctorReport = findings.Cast<object>().ToList();
            _lastPathScanUtc = DateTime.UtcNow;
            sw.Stop();

            if (healedCount > 0 || !emitToastOnlyIfHealed)
            {
                LiveEventBus.Emit(
                    category: "path_healed",
                    title: healedCount > 0
                        ? $"Path Doctor Auto-Healed {healedCount} Moved Path(s)"
                        : "Path Doctor Scan Complete — 0 Broken Paths",
                    summary: $"Scanned {scanRoots.Count} vault(s) & shortcuts via NTFS FileId + 12 KB XxHash64 in {sw.ElapsedMilliseconds} ms ({findings.Count} finding(s), {healedCount} healed).",
                    severity: healedCount > 0 ? "success" : "info",
                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-setup", SubTab = "portability", Label = "Open Path Doctor" },
                    source: "Path Doctor");
            }

            return new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["elapsedMs"] = sw.ElapsedMilliseconds,
                ["scannedVaults"] = scanRoots.Count,
                ["indexedFolders"] = updatedIndex.Count,
                ["totalFindings"] = findings.Count,
                ["healedCount"] = healedCount,
                ["findings"] = findings,
                ["message"] = healedCount > 0
                    ? $"Path Doctor healed {healedCount} moved/stale path(s) in {sw.ElapsedMilliseconds} ms!"
                    : $"All library paths, shortcuts & Volume GUIDs are 100% healthy ({sw.ElapsedMilliseconds} ms)."
            };
        });
    }

    // =========================================================================
    // PITCH 2: ZERO-FOOTPRINT PORTABLE NVME/USB 'PLUG-INTO-ANY-PC' MODE
    // =========================================================================

    public object GetPortableModeStatus()
    {
        var p = PcProfileManager.Current;
        string markerPath = Path.Combine(p.GameToolsDir, ".portable-mode");
        string launcherPath = Path.Combine(p.GameToolsDir, "Start-UCC-Portable.cmd");
        string portLuduDir = Path.Combine(p.ResolveSystemStateDir(), "ludusavi-portable");
        return new Dictionary<string, object?>
        {
            ["enabled"] = p.PortableUsbMode,
            ["dualLibraryMerge"] = p.PortableDualLibraryMerge,
            ["markerFileExists"] = File.Exists(markerPath),
            ["portableLauncherPath"] = launcherPath,
            ["portableLauncherExists"] = File.Exists(launcherPath),
            ["portableLudusaviConfigDir"] = portLuduDir,
            ["webViewZeroFootprintTemp"] = p.PortableUsbMode,
            ["gameToolsDir"] = p.GameToolsDir
        };
    }

    public object SetPortableUsbMode(bool enabled, bool dualLibraryMerge = true)
    {
        var p = PcProfileManager.Current;
        bool prev = p.PortableUsbMode;
        p.PortableUsbMode = enabled;
        p.PortableDualLibraryMerge = dualLibraryMerge;
        PcProfileManager.Save(p);

        string markerPath = Path.Combine(p.GameToolsDir, ".portable-mode");
        try
        {
            if (enabled)
            {
                File.WriteAllText(markerPath, $"PortableUsbMode=1\nDualLibraryMerge={dualLibraryMerge}\nUpdatedUtc={DateTime.UtcNow:o}\n", new UTF8Encoding(false));
                EnsurePortableLauncherCmdExists(p.GameToolsDir);
                SyncLudusaviConfigFromProfile(emitToast: false);
            }
            else if (File.Exists(markerPath))
            {
                File.Delete(markerPath);
            }
        }
        catch { }

        LiveEventBus.Emit(
            category: "portable_sync",
            title: enabled ? "Zero-Footprint Portable SSD Mode Enabled" : "Standard Desktop Mode Restored",
            summary: enabled
                ? $"WebView2 & Ludusavi leave 0 host AppData trace • Dual Host+Portable Library Merge: {(dualLibraryMerge ? "ON" : "OFF")}."
                : "Switched back to standard installed desktop profile mode.",
            severity: "success",
            beforeValue: prev ? "Portable USB" : "Desktop",
            afterValue: enabled ? "Portable USB" : "Desktop",
            source: "Portability Studio");

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["portableMode"] = GetPortableModeStatus(),
            ["message"] = enabled
                ? "Enabled Zero-Footprint Portable SSD/USB Mode (Start-UCC-Portable.cmd ready)!"
                : "Restored Standard Desktop Mode."
        };
    }

    private static void EnsurePortableLauncherCmdExists(string gtDir)
    {
        string cmdPath = Path.Combine(gtDir, "Start-UCC-Portable.cmd");
        if (File.Exists(cmdPath)) return;
        const string body = "@echo off\r\nsetlocal\r\nset \"UCC_PORTABLE_USB=1\"\r\nset \"HERE=%~dp0\"\r\nif exist \"%HERE%ControlCenter\\app\\UltimateControlCenter.exe\" (\r\n    set \"UCC_GAMETOOLS_DIR=%HERE%\"\r\n    start \"\" \"%HERE%ControlCenter\\app\\UltimateControlCenter.exe\"\r\n    exit /b 0\r\n)\r\nif exist \"%HERE%UltimateControlCenter.exe\" (\r\n    set \"UCC_GAMETOOLS_DIR=%HERE%\"\r\n    start \"\" \"%HERE%UltimateControlCenter.exe\"\r\n    exit /b 0\r\n)\r\n";
        File.WriteAllText(cmdPath, body, new UTF8Encoding(false));
    }

    // =========================================================================
    // PITCH 3: NATIVE MULTI-DEVICE EQUALIZER APO STUDIO + DUAL PINK MIC AUTO-BIND
    // =========================================================================

    public object GetEqualizerApoMultiDeviceStatus()
    {
        string apoInstall = UniversalPlatformResolver.ResolveEqualizerApoInstallDir();
        string apoCfgDir = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
        string cfgTxt = Path.Combine(apoCfgDir, "config.txt");
        bool installed = Directory.Exists(apoCfgDir) && File.Exists(UniversalPlatformResolver.ResolveEqualizerApoDll());
        bool writable = false;
        if (Directory.Exists(apoCfgDir))
        {
            try
            {
                string probe = Path.Combine(apoCfgDir, ".ucc_w7_probe");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
                writable = true;
            }
            catch { }
        }

        var availableTxtFiles = Directory.Exists(apoCfgDir)
            ? Directory.EnumerateFiles(apoCfgDir, "*.txt", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n) && !n!.StartsWith("config", StringComparison.OrdinalIgnoreCase) && !n.Equals("demo.txt", StringComparison.OrdinalIgnoreCase) && !n.Equals("example.txt", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n)
                .ToList()
            : new List<string?>();

        var endpoints = new List<Dictionary<string, object?>>();
        if (!PcProfileManager.PortableIsolatedMode)
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
                {
                    foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                    {
                        try
                        {
                            string id = d.ID;
                            int brace = id.LastIndexOf('{');
                            string guid = brace >= 0 ? id[brace..] : id;
                            string name = d.FriendlyName;
                            bool hooked = installed && AudioAndMicService.IsEqualizerApoHookedOnDevice(flow == DataFlow.Render ? "Render" : "Capture", id);
                            string assignedFile;
                            lock (_lock)
                            {
                                _cfg.PerDeviceApoIncludes.TryGetValue(guid, out assignedFile!);
                            }
                            if (string.IsNullOrWhiteSpace(assignedFile))
                            {
                                assignedFile = SuggestDefaultApoIncludeForEndpoint(name, flow == DataFlow.Capture);
                            }

                            endpoints.Add(new Dictionary<string, object?>
                            {
                                ["id"] = id,
                                ["guid"] = guid,
                                ["name"] = name,
                                ["flow"] = flow == DataFlow.Capture ? "Capture" : "Render",
                                ["apoHooked"] = hooked,
                                ["assignedInclude"] = assignedFile
                            });
                        }
                        finally { try { d.Dispose(); } catch { } }
                    }
                }
            }
            catch { }
        }

        string rawConfigTxt = File.Exists(cfgTxt) ? File.ReadAllText(cfgTxt) : "";
        bool bothPinkMicsCovered = rawConfigTxt.Contains("Mic in at rear panel", StringComparison.OrdinalIgnoreCase)
                                && rawConfigTxt.Contains("Mic in at front panel", StringComparison.OrdinalIgnoreCase);

        return new Dictionary<string, object?>
        {
            ["installed"] = installed,
            ["writable"] = writable,
            ["installDir"] = apoInstall,
            ["configDir"] = apoCfgDir,
            ["activeHeadphoneEqFile"] = PcProfileManager.Current.ActiveHeadphoneEqFile,
            ["activeMicEqFile"] = PcProfileManager.Current.ActiveMicEqFile,
            ["bothPinkMicsCovered"] = bothPinkMicsCovered,
            ["availableIncludeFiles"] = availableTxtFiles,
            ["endpoints"] = endpoints,
            ["configTxtPreview"] = rawConfigTxt
        };
    }

    private static string SuggestDefaultApoIncludeForEndpoint(string friendlyName, bool isCapture)
    {
        var p = PcProfileManager.Current;
        if (isCapture)
        {
            if (friendlyName.Contains("Steam Streaming", StringComparison.OrdinalIgnoreCase)) return "";
            return p.ActiveMicEqFile;
        }
        if (friendlyName.Contains("Lautsprecher", StringComparison.OrdinalIgnoreCase) && friendlyName.Contains("Realtek", StringComparison.OrdinalIgnoreCase))
            return p.ActiveHeadphoneEqFile;
        return "";
    }

    /// <summary>
    /// Non-destructively upgrades Equalizer APO config.txt so BOTH Rear and Front Pink Realtek Microphones
    /// receive the active Studio Mic DSP curve (fixing silent/unfiltered voice when switching between front/rear jacks).
    /// </summary>
    public object EnsureDualPinkMicsBoundInEqualizerApo(bool emitToast = true)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new Dictionary<string, object?> { ["ok"] = true, ["message"] = "Skipped in isolated test mode." };

        string apoCfgDir = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
        string cfgTxt = Path.Combine(apoCfgDir, "config.txt");
        string micFile = PcProfileManager.Current.ActiveMicEqFile;
        if (!File.Exists(cfgTxt) || !File.Exists(Path.Combine(apoCfgDir, micFile)))
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = "Equalizer APO config.txt or active mic DSP file not present." };

        try
        {
            string raw = File.ReadAllText(cfgTxt);
            if (raw.Contains("Mic in at front panel", StringComparison.OrdinalIgnoreCase))
                return new Dictionary<string, object?> { ["ok"] = true, ["alreadyBound"] = true, ["message"] = "Both Rear and Front Pink Microphones are already bound in Equalizer APO." };

            // Locate active front pink mic GUID if connected so Equalizer APO matches by both substring and exact GUID
            string frontSelector = "Mic in at front panel (Pink) Realtek(R) Audio";
            try
            {
                using var en = new MMDeviceEnumerator();
                foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    try
                    {
                        if (d.FriendlyName.Contains("front panel", StringComparison.OrdinalIgnoreCase))
                        {
                            int br = d.ID.LastIndexOf('{');
                            string guid = br >= 0 ? d.ID[br..] : "";
                            frontSelector = string.IsNullOrEmpty(guid) ? d.FriendlyName : $"{d.FriendlyName}; {guid}";
                            break;
                        }
                    }
                    finally { try { d.Dispose(); } catch { } }
                }
            }
            catch { }

            string bak = Path.Combine(apoCfgDir, "config.txt.ucc-wave7.bak");
            if (!File.Exists(bak)) File.Copy(cfgTxt, bak, overwrite: false);

            // Expand existing Device: Mic in at rear panel ... line with `; <frontSelector>` so Equalizer APO OR-matches both jacks simultaneously!
            string updated = Regex.Replace(
                raw,
                @"(?m)^Device:\s*Lautsprecher Realtek R Audio\s*$",
                "Device: Lautsprecher Realtek(R) Audio");
            updated = Regex.Replace(
                updated,
                @"(?m)^(Device:\s*Mic in at rear panel[^\r\n]+)$",
                $"$1; {frontSelector}");

            if (updated == raw)
            {
                updated = raw.TrimEnd() + $"\r\n\r\nDevice: {frontSelector}\r\nInclude: {micFile}\r\nDevice: all\r\n";
            }

            File.WriteAllText(cfgTxt, updated, new UTF8Encoding(false));
            if (emitToast)
            {
                LiveEventBus.Emit(
                    category: "hardware_audio_display",
                    title: "Equalizer APO Dual-Mic Profile Synced",
                    summary: $"Bound '{micFile}' simultaneously to both Rear & Front Pink Microphones (0 ms live reload).",
                    severity: "success",
                    source: "Equalizer APO Studio");
            }
            return new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["message"] = $"Bound '{micFile}' to both Rear and Front Pink Microphones in Equalizer APO config.txt!"
            };
        }
        catch (Exception ex)
        {
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = ex.Message };
        }
    }

    public object ApplyPerDeviceEqualizerApoBindings(Dictionary<string, string> guidToIncludeMap)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new Dictionary<string, object?> { ["ok"] = true, ["message"] = "Saved in isolated test mode." };

        string apoCfgDir = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
        if (!Directory.Exists(apoCfgDir))
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = "Equalizer APO config folder not found." };

        lock (_lock)
        {
            _cfg.PerDeviceApoIncludes = new Dictionary<string, string>(guidToIncludeMap, StringComparer.OrdinalIgnoreCase);
            SaveConfigLocked();
        }

        try
        {
            var endpointNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var en = new MMDeviceEnumerator())
            {
                foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
                {
                    foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                    {
                        try
                        {
                            int br = d.ID.LastIndexOf('{');
                            string g = br >= 0 ? d.ID[br..] : d.ID;
                            endpointNames[g] = d.FriendlyName;
                        }
                        finally { try { d.Dispose(); } catch { } }
                    }
                }
            }

            string cfgTxt = Path.Combine(apoCfgDir, "config.txt");
            if (File.Exists(cfgTxt))
            {
                string bak = Path.Combine(apoCfgDir, "config.txt.ucc-perdevice.bak");
                File.Copy(cfgTxt, bak, overwrite: true);
            }

            var sb = new StringBuilder();
            sb.AppendLine($"# Ultimate Control Center {AppVersionInfo.DisplayVersion} — Native Multi-Device Simultaneous Equalizer APO Config");
            int activeBlocks = 0;
            foreach (var (guid, incRaw) in guidToIncludeMap)
            {
                string inc = Path.GetFileName((incRaw ?? "").Trim());
                if (string.IsNullOrWhiteSpace(inc)) continue;
                string fullInc = Path.Combine(apoCfgDir, inc);
                if (!File.Exists(fullInc))
                {
                    File.WriteAllText(fullInc, "# Created by Ultimate Control Center Per-Device EQ Studio\r\nPreamp: 0.0 dB\r\n", new UTF8Encoding(false));
                }
                string selector = endpointNames.TryGetValue(guid, out var fn) ? $"{fn}; {guid}" : guid;
                sb.AppendLine($"Device: {selector}");
                sb.AppendLine($"Include: {inc}");
                sb.AppendLine();
                activeBlocks++;
            }

            string hesuvi = Path.Combine(apoCfgDir, "hesuvi-cinematic.txt");
            if (File.Exists(hesuvi) && !guidToIncludeMap.Values.Any(v => v.Equals("hesuvi-cinematic.txt", StringComparison.OrdinalIgnoreCase)))
            {
                sb.AppendLine("Device: Lautsprecher Realtek(R) Audio");
                sb.AppendLine("Include: hesuvi-cinematic.txt");
                sb.AppendLine();
            }
            sb.AppendLine("Device: all");

            File.WriteAllText(cfgTxt, sb.ToString(), new UTF8Encoding(false));
            LiveEventBus.Emit(
                category: "hardware_audio_display",
                title: $"Saved {activeBlocks} Per-Device Equalizer APO Profile(s)",
                summary: "Independent simultaneous WASAPI EQ curves active with 0 ms endpoint switching lag.",
                severity: "success",
                source: "Equalizer APO Studio");

            return new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["activeBlocks"] = activeBlocks,
                ["status"] = GetEqualizerApoMultiDeviceStatus(),
                ["message"] = $"Applied {activeBlocks} simultaneous per-device Equalizer APO block(s)!"
            };
        }
        catch (Exception ex)
        {
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = ex.Message };
        }
    }

    // =========================================================================
    // PITCH 4: GGUF 4KB VRAM CALCULATOR + MULTI-CACHE DISCOVERY + 0-MB UNLOADER
    // =========================================================================

    public async Task<object> DiscoverAllLocalAiModelsWithVramMathAsync()
    {
        double gpuVramGb = 8.0;
        string gpuName = "Desktop GPU";
        try
        {
            var top = NativeGpuTelemetryReader.EnumerateAllAdapters()
                .Where(a => !a.Name.Contains("Microsoft Basic Render", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(a => a.DedicatedVramBytes)
                .FirstOrDefault();
            if (top.DedicatedVramBytes > 0)
            {
                gpuVramGb = Math.Round(top.DedicatedVramBytes / (1024.0 * 1024.0 * 1024.0), 1);
                gpuName = top.Name;
            }
        }
        catch { }

        double safeBudgetGb = Math.Round(gpuVramGb * 0.82, 2);
        var p = PcProfileManager.Current;
        string user = UniversalPlatformResolver.UserProfileDir;
        string localApp = UniversalPlatformResolver.LocalAppDataDir;
        string docs = UniversalPlatformResolver.MyDocumentsDir;

        var searchSources = new List<(string Dir, string Ecosystem, int MaxDepth)>
        {
            (Path.Combine(p.GameToolsDir, @"LocalAI\models"), "GameTools", 2),
            (Path.Combine(docs, @"LocalAI\models"), "GameTools", 2),
            (Environment.GetEnvironmentVariable("LLAMA_CACHE") ?? Path.Combine(localApp, @"llama.cpp\cache"), "LlamaCache", 2),
            (Path.Combine(user, @".lmstudio\models"), "LMStudio", 4),
            (Environment.GetEnvironmentVariable("HF_HUB_CACHE") ?? Path.Combine(user, @".cache\huggingface\hub"), "HuggingFace", 5)
        };
        foreach (var extra in p.ExtraAiModelDirs)
        {
            string exp = UniversalPlatformResolver.ExpandPortableTokens(extra, p);
            if (!string.IsNullOrWhiteSpace(exp))
                searchSources.Insert(0, (exp, "ExtraAiVault", 2));
        }

        var cards = new List<DiscoveredAiModelCard>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (dir, eco, depth) in searchSources)
        {
            if (string.IsNullOrWhiteSpace(dir) || UniversalPlatformResolver.ShouldSkipSleepingStorage(dir, p) || !Directory.Exists(dir))
                continue;
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = depth };
                foreach (var fp in Directory.EnumerateFiles(dir, "*.gguf", opts))
                {
                    var fi = new FileInfo(fp);
                    if (fi.Length < 50L * 1024 * 1024) continue; // Skip tiny test/vocab stubs
                    string dedupeKey = $"{fi.Name.ToLowerInvariant()}|{fi.Length}";
                    if (!seenFiles.Add(dedupeKey)) continue;

                    var (arch, quant, vram4k, vram16k) = InspectGguf4KbHeaderAndEstimateVram(fp, fi.Length);
                    double minGpu = Math.Round(vram4k / 0.82, 1);
                    bool fits = vram4k <= safeBudgetGb;

                    cards.Add(new DiscoveredAiModelCard(
                        fi.Name,
                        fp,
                        eco,
                        Math.Round(fi.Length / (1024.0 * 1024.0 * 1024.0), 2),
                        arch,
                        quant,
                        vram4k,
                        vram16k,
                        minGpu,
                        fits,
                        false));
                }
            }
            catch { }
        }

        // Also query local Ollama daemon (127.0.0.1:11434/api/tags) if running!
        if (!PcProfileManager.PortableIsolatedMode)
        {
            try
            {
                using var resp = await LocalProbeHttp.GetAsync("http://127.0.0.1:11434/api/tags");
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in arr.EnumerateArray())
                        {
                            string name = m.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "ollama-model") : "ollama-model";
                            long sz = m.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out long b) ? b : 0;
                            double gb = Math.Round(sz / (1024.0 * 1024.0 * 1024.0), 2);
                            double v4k = Math.Round(gb + 0.85, 2);
                            double v16k = Math.Round(gb + 2.1, 2);
                            cards.Add(new DiscoveredAiModelCard(
                                name,
                                $"ollama://{name}",
                                "Ollama",
                                gb,
                                "Ollama Managed",
                                "Auto",
                                v4k,
                                v16k,
                                Math.Round(v4k / 0.82, 1),
                                v4k <= safeBudgetGb,
                                false));
                        }
                    }
                }
            }
            catch { }
        }

        // Mark the highest-capability model that fits comfortably inside 82% of GPU VRAM as Optimal!
        var fitting = cards.Where(c => c.FitsCurrentGpu80Pct).OrderByDescending(c => c.FileSizeGb).FirstOrDefault();
        if (fitting != null)
        {
            int idx = cards.IndexOf(fitting);
            cards[idx] = fitting with { IsOptimalForCurrentGpu = true };
        }

        return new Dictionary<string, object?>
        {
            ["gpuName"] = gpuName,
            ["gpuVramGb"] = gpuVramGb,
            ["safeVramBudgetGb"] = safeBudgetGb,
            ["optimalModel"] = fitting?.FileName ?? "",
            ["optimalModelPath"] = fitting?.FullPath ?? "",
            ["totalDiscovered"] = cards.Count,
            ["models"] = cards.OrderByDescending(c => c.IsOptimalForCurrentGpu).ThenByDescending(c => c.FitsCurrentGpu80Pct).ThenByDescending(c => c.FileSizeGb).ToList()
        };
    }

    public static (string Architecture, string Quantization, double Vram4kGb, double Vram16kGb) InspectGguf4KbHeaderAndEstimateVram(string filePath, long fileBytes)
    {
        double weightsGb = fileBytes / (1024.0 * 1024.0 * 1024.0);
        string arch = "LLM";
        try
        {
            byte[] header = new byte[4096];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int read = fs.Read(header, 0, header.Length);
            if (read >= 24 && header[0] == (byte)'G' && header[1] == (byte)'G' && header[2] == (byte)'U' && header[3] == (byte)'F')
            {
                // Extract printable ASCII strings from the 4 KB GGUF KV metadata table (e.g. general.architecture -> qwen3 / gemma3 / gemma4 / llama)
                string ascii = Encoding.ASCII.GetString(header, 0, read);
                foreach (var candidateArch in new[] { "gemma4", "gemma3", "gemma2", "qwen3moe", "qwen3", "qwen2", "llama4", "llama", "deepseek2", "mistral", "phi3" })
                {
                    if (ascii.Contains(candidateArch, StringComparison.OrdinalIgnoreCase))
                    {
                        arch = candidateArch.ToUpperInvariant();
                        break;
                    }
                }
            }
        }
        catch { }

        string fn = Path.GetFileNameWithoutExtension(filePath);
        var qm = Regex.Match(fn, @"(?i)\b((?:UD-)?I?Q[2-8]_[A-Z0-9_]+|BF16|F16|Q8_0|Q4_0)\b");
        string quant = qm.Success ? qm.Groups[1].Value.ToUpperInvariant() : "GGUF";

        // Empirical Vulkan/CUDA runtime overhead + FP16/Q8 KV-cache formula:
        // Vulkan compute buffers (~0.45 GB) + KV cache scales sub-linearly with model size (~0.35–0.9 GB @ 4K ctx, ~1.2–2.8 GB @ 16K ctx)
        double kv4k = Math.Clamp(0.35 + weightsGb * 0.045, 0.35, 1.15);
        double kv16k = Math.Clamp(1.10 + weightsGb * 0.14, 1.10, 3.40);
        const double vulkanRuntimeOverhead = 0.42;

        return (
            arch,
            quant,
            Math.Round(weightsGb + vulkanRuntimeOverhead + kv4k, 2),
            Math.Round(weightsGb + vulkanRuntimeOverhead + kv16k, 2));
    }

    public async Task<object> UnloadAllLocalAiVramImmediatelyAsync(string reason = "Manual VRAM Free", bool emitToast = true)
    {
        var actions = new List<string>();
        bool fullStop;
        lock (_lock) fullStop = _cfg.FullStopLlamaSubprocessOnGameLaunch;

        // 1. Call llama-server Router Mode /models/unload on ports 8080 and 18080
        foreach (int port in new[] { 8080, 18080 })
        {
            try
            {
                using var mResp = await LocalProbeHttp.GetAsync($"http://127.0.0.1:{port}/models");
                if (mResp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await mResp.Content.ReadAsStringAsync());
                    if (doc.RootElement.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in dataArr.EnumerateArray())
                        {
                            string id = item.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                            if (string.IsNullOrEmpty(id)) continue;
                            using var req = new StringContent(JsonSerializer.Serialize(new { model = id }), Encoding.UTF8, "application/json");
                            using var _ = await LocalProbeHttp.PostAsync($"http://127.0.0.1:{port}/models/unload", req);
                            actions.Add($"Unloaded '{id}' on llama-server :{port}");
                        }
                    }
                }
            }
            catch { }
        }

        // 2. Evict any loaded Ollama models from VRAM via keep_alive: 0
        try
        {
            using var psResp = await LocalProbeHttp.GetAsync("http://127.0.0.1:11434/api/ps");
            if (psResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await psResp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in arr.EnumerateArray())
                    {
                        string name = m.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                        if (string.IsNullOrEmpty(name)) continue;
                        using var body = new StringContent(JsonSerializer.Serialize(new { model = name, keep_alive = 0 }), Encoding.UTF8, "application/json");
                        using var _ = await LocalProbeHttp.PostAsync("http://127.0.0.1:11434/api/generate", body);
                        actions.Add($"Evicted Ollama '{name}' from GPU VRAM");
                    }
                }
            }
        }
        catch { }

        // 2b. Evict AMD Lemonade Server GPU VRAM across both :13305 and :8000
        foreach (int lemPort in new[] { 13305, 8000 })
        {
            try
            {
                using var emptyJson = new StringContent("{}", Encoding.UTF8, "application/json");
                using var lemResp = await LocalProbeHttp.PostAsync($"http://127.0.0.1:{lemPort}/api/v1/unload", emptyJson);
                if (lemResp.IsSuccessStatusCode)
                    actions.Add($"Unloaded AMD Lemonade models on :{lemPort}");
            }
            catch { }
        }

        // 2c. Immediately terminate any warm whisper-server.exe loopback daemon to free resident STT memory/VRAM
        try
        {
            int stoppedWhisper = MobileRemoteAndVoiceAlertsService.StopWarmWhisperServerStatic(reason);
            if (stoppedWhisper > 0)
                actions.Add("Parked warm whisper-server daemon (:18179)");
            else if (!PcProfileManager.PortableIsolatedMode)
            {
                foreach (var wp in Process.GetProcessesByName("whisper-server"))
                {
                    try
                    {
                        int wpid = wp.Id;
                        wp.Kill(entireProcessTree: true);
                        actions.Add($"Parked whisper-server (PID {wpid})");
                    }
                    catch { }
                    finally { try { wp.Dispose(); } catch { } }
                }
            }
        }
        catch { }

        // 3. Optionally terminate resident llama-server process to release the final ~450 MB Vulkan context handle
        if (fullStop && !PcProfileManager.PortableIsolatedMode)
        {
            foreach (var proc in Process.GetProcessesByName("llama-server"))
            {
                try
                {
                    int pid = proc.Id;
                    proc.Kill(entireProcessTree: true);
                    actions.Add($"Parked llama-server (PID {pid}) -> 0 MB Vulkan VRAM");
                }
                catch { }
                finally { try { proc.Dispose(); } catch { } }
            }
        }

        _lastVramUnloadUtc = DateTime.UtcNow;
        if (actions.Count > 0)
        {
            Interlocked.Increment(ref _vramUnloadsSessionCount);
            _lastVramUnloadNote = $"{DateTime.Now:HH:mm:ss} ({reason}): {string.Join(" • ", actions)}";
            if (emitToast)
            {
                LiveEventBus.Emit(
                    category: "vram_unloaded",
                    title: "Freed 100% Local AI GPU VRAM for Gaming",
                    summary: $"{reason} -> {string.Join(" • ", actions)} (Copilot seamlessly routed to Zero-VRAM Cloud Turbo).",
                    severity: "success",
                    afterValue: "0 MB Local AI VRAM",
                    source: "AI VRAM Guard");
            }
        }

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["freedAny"] = actions.Count > 0,
            ["actions"] = actions,
            ["message"] = actions.Count > 0
                ? $"Freed Local AI GPU VRAM ({string.Join(", ", actions)})!"
                : "0 MB Local AI GPU VRAM is currently allocated — 100% of VRAM is already free for games."
        };
    }

    // =========================================================================
    // PITCH 5: STRICT HARDWARE/IDENTITY SPLIT + AES-256-GCM CROSS-PC SYNC
    // =========================================================================

    private static readonly string[] PortableIdentityJsonFiles =
    {
        "cinema-user-state.json",
        "tv-series-tracker.json",
        "games-user-state.json",
        "taste-weights.json",
        "collections-db.json",
        "user-collections.json",
        "entertainment-ledger.json",
        "wave6-open-media.json"
    };

    public byte[] BuildEncryptedCrossPcIdentityBundle(string passphrase, bool includeRecentSaveZips = false)
    {
        var payload = new JsonObject
        {
            ["schema"] = "ucc-crosspc-identity-v1",
            ["exportedUtc"] = DateTime.UtcNow.ToString("o"),
            ["appVersion"] = AppVersionInfo.Version,
            ["hardwareCleanGuaranteed"] = true,
            ["files"] = new JsonObject(),
            ["competitiveRoster"] = JsonSerializer.SerializeToNode(_cfg.CompetitiveHighHzGames),
            ["saveSnapshots"] = new JsonArray()
        };

        var filesObj = payload["files"]!.AsObject();
        foreach (var fn in PortableIdentityJsonFiles)
        {
            string fp = Path.Combine(_ccDir, fn);
            if (!File.Exists(fp)) continue;
            try
            {
                string raw = File.ReadAllText(fp);
                // Scrub any machine-local folder strings inside tv-series-tracker so another PC keeps its own SeriesRoots!
                if (fn.Equals("tv-series-tracker.json", StringComparison.OrdinalIgnoreCase))
                {
                    var arr = JsonNode.Parse(raw) as JsonArray;
                    if (arr != null)
                    {
                        foreach (var it in arr.OfType<JsonObject>())
                        {
                            it.Remove("LocalFolder");
                            it.Remove("localFolder");
                        }
                        raw = arr.ToJsonString();
                    }
                }
                filesObj[fn] = raw;
            }
            catch { }
        }

        if (includeRecentSaveZips)
        {
            string luduVault = Path.Combine(PcProfileManager.Current.ResolveSaveBackupRoot(), "Ludusavi");
            if (Directory.Exists(luduVault))
            {
                var saveArr = payload["saveSnapshots"]!.AsArray();
                long totalAddedBytes = 0;
                const long maxBundleSaveBytes = 24L * 1024 * 1024;
                foreach (var zip in Directory.EnumerateFiles(luduVault, "*.zip", SearchOption.AllDirectories)
                    .Select(z => new FileInfo(z))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(12))
                {
                    if (totalAddedBytes + zip.Length > maxBundleSaveBytes) continue;
                    totalAddedBytes += zip.Length;
                    string relGame = Path.GetFileName(zip.DirectoryName ?? "Game");
                    saveArr.Add(new JsonObject
                    {
                        ["game"] = relGame,
                        ["fileName"] = zip.Name,
                        ["base64"] = Convert.ToBase64String(File.ReadAllBytes(zip.FullName))
                    });
                }
            }
        }

        byte[] plain = Encoding.UTF8.GetBytes(payload.ToJsonString());
        return EncryptAes256Gcm(plain, string.IsNullOrWhiteSpace(passphrase) ? "ucc-default-room-sync" : passphrase);
    }

    public object ImportEncryptedCrossPcIdentityBundle(byte[] encryptedBytes, string passphrase)
    {
        byte[] plain = DecryptAes256Gcm(encryptedBytes, string.IsNullOrWhiteSpace(passphrase) ? "ucc-default-room-sync" : passphrase);
        var root = JsonNode.Parse(Encoding.UTF8.GetString(plain)) as JsonObject
            ?? throw new InvalidOperationException("Invalid Cross-PC Sync bundle payload.");

        int restoredFiles = 0;
        int restoredSaves = 0;
        if (root["files"] is JsonObject filesObj)
        {
            foreach (var kv in filesObj)
            {
                if (!PortableIdentityJsonFiles.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)) continue;
                string? content = kv.Value?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(content)) continue;

                string dst = Path.Combine(_ccDir, kv.Key);
                // Preserve this PC's own LocalFolder mappings when merging tv-series-tracker.json!
                if (kv.Key.Equals("tv-series-tracker.json", StringComparison.OrdinalIgnoreCase) && File.Exists(dst))
                {
                    try
                    {
                        var localFoldersByTitle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (JsonNode.Parse(File.ReadAllText(dst)) is JsonArray existingArr)
                        {
                            foreach (var ex in existingArr.OfType<JsonObject>())
                            {
                                string t = ex["Title"]?.GetValue<string>() ?? "";
                                string lf = ex["LocalFolder"]?.GetValue<string>() ?? "";
                                if (!string.IsNullOrWhiteSpace(t) && !string.IsNullOrWhiteSpace(lf))
                                    localFoldersByTitle[t] = lf;
                            }
                        }
                        if (JsonNode.Parse(content) is JsonArray incomingArr)
                        {
                            foreach (var inc in incomingArr.OfType<JsonObject>())
                            {
                                string t = inc["Title"]?.GetValue<string>() ?? "";
                                if (localFoldersByTitle.TryGetValue(t, out string? keepFolder))
                                    inc["LocalFolder"] = keepFolder;
                            }
                            content = incomingArr.ToJsonString(UccJson.Indented);
                        }
                    }
                    catch { }
                }

                if (dst.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    AtomicJsonStore.WriteText(dst, content);
                else
                    File.WriteAllText(dst, content, new UTF8Encoding(false));
                restoredFiles++;
            }
        }

        if (root["saveSnapshots"] is JsonArray savesArr && savesArr.Count > 0)
        {
            string luduVault = Path.Combine(PcProfileManager.Current.ResolveSaveBackupRoot(), "Ludusavi");
            foreach (var s in savesArr.OfType<JsonObject>())
            {
                string game = SanitizeSafeFolderLeaf(s["game"]?.GetValue<string>() ?? "SyncedGame");
                string fn = SanitizeSafeFolderLeaf(s["fileName"]?.GetValue<string>() ?? "");
                string b64 = s["base64"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(fn) || string.IsNullOrWhiteSpace(b64)) continue;
                string gameDir = Path.Combine(luduVault, game);
                Directory.CreateDirectory(gameDir);
                string outZip = Path.Combine(gameDir, fn);
                if (!File.Exists(outZip))
                {
                    File.WriteAllBytes(outZip, Convert.FromBase64String(b64));
                    restoredSaves++;
                }
            }
        }

        LiveEventBus.Emit(
            category: "portable_sync",
            title: "Cross-PC Encrypted Sync Applied (Hardware Untouched)",
            summary: $"Restored {restoredFiles} user progress/preference dataset(s) and {restoredSaves} save snapshot(s) without altering local PcProfile hardware paths.",
            severity: "success",
            source: "Cross-PC Sync");

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["restoredFiles"] = restoredFiles,
            ["restoredSaves"] = restoredSaves,
            ["hardwareProfileTouched"] = false,
            ["message"] = $"Imported {restoredFiles} synced progress dataset(s) & {restoredSaves} save snapshot(s) cleanly (local drive/display/audio hardware profile kept 100% intact)!"
        };
    }

    private static byte[] EncryptAes256Gcm(byte[] plaintext, string passphrase)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, 100_000, HashAlgorithmName.SHA256, 32);
        byte[] cipher = new byte[plaintext.Length];
        byte[] tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plaintext, cipher, tag);
        }
        byte[] magic = Encoding.ASCII.GetBytes("UCC7SYNC");
        byte[] output = new byte[magic.Length + salt.Length + nonce.Length + tag.Length + cipher.Length];
        int pos = 0;
        Buffer.BlockCopy(magic, 0, output, pos, magic.Length); pos += magic.Length;
        Buffer.BlockCopy(salt, 0, output, pos, salt.Length); pos += salt.Length;
        Buffer.BlockCopy(nonce, 0, output, pos, nonce.Length); pos += nonce.Length;
        Buffer.BlockCopy(tag, 0, output, pos, tag.Length); pos += tag.Length;
        Buffer.BlockCopy(cipher, 0, output, pos, cipher.Length);
        return output;
    }

    private static byte[] DecryptAes256Gcm(byte[] packet, string passphrase)
    {
        if (packet.Length < 8 + 16 + 12 + 16 || Encoding.ASCII.GetString(packet, 0, 8) != "UCC7SYNC")
            throw new CryptographicException("Invalid UCC7SYNC encrypted bundle header.");
        byte[] salt = packet[8..24];
        byte[] nonce = packet[24..36];
        byte[] tag = packet[36..52];
        byte[] cipher = packet[52..];
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, 100_000, HashAlgorithmName.SHA256, 32);
        byte[] plain = new byte[cipher.Length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, cipher, tag, plain);
        return plain;
    }

    // =========================================================================
    // PITCH 7: AUTO-SYNCED LUDUSAVI CONFIG.YAML + RESCUED SAVE INSPECTOR
    // =========================================================================

    public string ResolveActiveLudusaviConfigYamlPath()
    {
        var p = PcProfileManager.Current;
        if (p.PortableUsbMode || PcProfileManager.PortableIsolatedMode)
        {
            string portDir = Path.Combine(p.ResolveSystemStateDir(), "ludusavi-portable");
            Directory.CreateDirectory(portDir);
            return Path.Combine(portDir, "config.yaml");
        }
        string appDataDir = Path.Combine(UniversalPlatformResolver.RoamingAppDataDir, "ludusavi");
        Directory.CreateDirectory(appDataDir);
        return Path.Combine(appDataDir, "config.yaml");
    }

    public object SyncLudusaviConfigFromProfile(bool emitToast = true)
    {
        var p = PcProfileManager.Current;
        string yamlPath = ResolveActiveLudusaviConfigYamlPath();
        string targetBackupDir = Path.Combine(p.ResolveSaveBackupRoot(), "Ludusavi");
        try { Directory.CreateDirectory(targetBackupDir); } catch { }

        var roots = new List<(string Path, string Store)>();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRoot(string? raw, string store)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string exp = UniversalPlatformResolver.ExpandPortableTokens(raw, p).TrimEnd('\\', '/');
            if (exp.Length <= 3 || UniversalPlatformResolver.ShouldSkipSleepingStorage(exp, p) || !Directory.Exists(exp))
                return;
            // Convert steamapps\common -> parent SteamLibrary root expected by Ludusavi
            if (exp.EndsWith(@"\steamapps\common", StringComparison.OrdinalIgnoreCase))
            {
                exp = Path.GetDirectoryName(Path.GetDirectoryName(exp)!) ?? exp;
                store = "steam";
            }
            if (seenRoots.Add(exp))
                roots.Add((exp.Replace('\\', '/'), store));
        }

        AddRoot(UniversalPlatformResolver.ResolveSteamRoot(p.SteamRoot), "steam");
        AddRoot(p.PrimaryGameVault, "other");
        foreach (var ev in p.ExtraGameVaults)
            AddRoot(ev, ev.Contains("Steam", StringComparison.OrdinalIgnoreCase) ? "steam" : "other");

        var sb = new StringBuilder();
        sb.AppendLine("runtime:");
        sb.AppendLine("  threads: 6");
        sb.AppendLine("manifest:");
        sb.AppendLine("  url: \"https://raw.githubusercontent.com/mtkennerly/ludusavi-manifest/master/data/manifest.yaml\"");
        sb.AppendLine("roots:");
        foreach (var (rPath, store) in roots)
        {
            sb.AppendLine($"  - path: \"{rPath}\"");
            sb.AppendLine($"    store: {store}");
        }
        sb.AppendLine("backup:");
        sb.AppendLine($"  path: \"{targetBackupDir.Replace('\\', '/')}\"");
        sb.AppendLine("  format:");
        sb.AppendLine("    chosen: zip");
        sb.AppendLine("    zip:");
        sb.AppendLine("      compression: deflate");
        sb.AppendLine("  retention:");
        sb.AppendLine("    full: 3");
        sb.AppendLine("    differential: 7");
        sb.AppendLine("restore:");
        sb.AppendLine($"  path: \"{targetBackupDir.Replace('\\', '/')}\"");

        try
        {
            if (File.Exists(yamlPath) && !File.Exists(yamlPath + ".ucc.bak"))
                File.Copy(yamlPath, yamlPath + ".ucc.bak", overwrite: false);
            File.WriteAllText(yamlPath, sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = ex.Message };
        }

        if (emitToast)
        {
            LiveEventBus.Emit(
                category: "portable_sync",
                title: "Ludusavi Save Vault Auto-Synced",
                summary: $"Linked {roots.Count} game library root(s) -> {targetBackupDir}",
                severity: "success",
                source: "Save Vault");
        }

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["configYamlPath"] = yamlPath,
            ["backupVaultPath"] = targetBackupDir,
            ["syncedRootsCount"] = roots.Count,
            ["roots"] = roots.Select(r => new { path = r.Path, store = r.Store }).ToList(),
            ["message"] = $"Synchronized Ludusavi config.yaml with {roots.Count} dynamic game root(s) -> {targetBackupDir}!"
        };
    }

    public object InspectLudusaviAndRescuedSaves()
    {
        var p = PcProfileManager.Current;
        string yamlPath = ResolveActiveLudusaviConfigYamlPath();
        string luduVault = Path.Combine(p.ResolveSaveBackupRoot(), "Ludusavi");
        int backedUpGames = Directory.Exists(luduVault) ? Directory.GetDirectories(luduVault).Length : 0;

        var rescued = new List<Dictionary<string, object?>>();
        foreach (var prot in p.ProtectedPaths)
        {
            string exp = UniversalPlatformResolver.ExpandPortableTokens(prot, p);
            if (string.IsNullOrWhiteSpace(exp) || UniversalPlatformResolver.ShouldSkipSleepingStorage(exp, p) || !Directory.Exists(exp))
                continue;
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(exp))
                {
                    string name = Path.GetFileName(sub);
                    if (!name.Contains("save", StringComparison.OrdinalIgnoreCase)) continue;
                    var files = Directory.GetFiles(sub, "*.*", SearchOption.AllDirectories);
                    long bytes = files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
                    string importedTarget = Path.Combine(p.ResolveSaveBackupRoot(), "Rescued-Saves", SanitizeSafeFolderLeaf(name));
                    rescued.Add(new Dictionary<string, object?>
                    {
                        ["name"] = name,
                        ["sourcePath"] = sub,
                        ["fileCount"] = files.Length,
                        ["sizeMb"] = Math.Round(bytes / (1024.0 * 1024.0), 2),
                        ["alreadyImported"] = Directory.Exists(importedTarget),
                        ["importTarget"] = importedTarget
                    });
                }
            }
            catch { }
        }

        return new Dictionary<string, object?>
        {
            ["configYamlPath"] = yamlPath,
            ["configExists"] = File.Exists(yamlPath),
            ["saveBackupRoot"] = p.ResolveSaveBackupRoot(),
            ["ludusaviVaultPath"] = luduVault,
            ["backedUpGamesCount"] = backedUpGames,
            ["rescuedSaveFolders"] = rescued
        };
    }

    public object ImportRescuedSaveFolderToVault(string sourceFolder)
    {
        if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = "Rescued save folder not found." };

        string leaf = SanitizeSafeFolderLeaf(Path.GetFileName(sourceFolder.TrimEnd('\\', '/')));
        string destRoot = Path.Combine(PcProfileManager.Current.ResolveSaveBackupRoot(), "Rescued-Saves", leaf);
        Directory.CreateDirectory(destRoot);

        int copied = 0;
        foreach (var srcFile in Directory.EnumerateFiles(sourceFolder, "*.*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceFolder, srcFile);
            string dstFile = Path.Combine(destRoot, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
            File.Copy(srcFile, dstFile, overwrite: true);
            copied++;
        }

        LiveEventBus.Emit(
            category: "portable_sync",
            title: $"Archived Rescued Saves: {leaf}",
            summary: $"Safely copied {copied} rescued save file(s) into {destRoot} (original rescue copy kept intact).",
            severity: "success",
            source: "Save Vault");

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["copiedFiles"] = copied,
            ["destination"] = destRoot,
            ["message"] = $"Imported {copied} rescued save file(s) into {destRoot}!"
        };
    }

    // =========================================================================
    // TOOL #14: LUDUSAVI NATIVE JSON '--API' TIME-MACHINE & CLOUD SYNC
    // =========================================================================

    private (string ExePath, string ConfigDir, string VaultDir) PrepareLudusaviCliContext()
    {
        string exe = UniversalPlatformResolver.ResolveToolExe("ludusavi");
        string yamlPath = ResolveActiveLudusaviConfigYamlPath();
        if (!File.Exists(yamlPath))
        {
            try { SyncLudusaviConfigFromProfile(emitToast: false); } catch { }
        }
        string cfgDir = Path.GetDirectoryName(yamlPath) ?? Path.Combine(UniversalPlatformResolver.RoamingAppDataDir, "ludusavi");
        var p = PcProfileManager.Current;
        string vaultDir = !string.IsNullOrWhiteSpace(p.SaveBackupRoot)
            ? Path.Combine(UniversalPlatformResolver.ExpandPortableTokens(p.SaveBackupRoot, p), "Ludusavi")
            : Path.Combine(p.GameToolsDir, "SaveBackups", "Ludusavi");
        try { Directory.CreateDirectory(vaultDir); } catch { }
        return (exe, cfgDir, vaultDir);
    }

    private static long MeasureGameBackupFolderBytes(string vaultDir, string gameName, out Dictionary<string, long> perBackupFileBytes)
    {
        perBackupFileBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(vaultDir) || !Directory.Exists(vaultDir)) return 0;
        string candidateDir = Path.Combine(vaultDir, gameName);
        if (!Directory.Exists(candidateDir))
        {
            string safe = SanitizeSafeFolderLeaf(gameName);
            candidateDir = Path.Combine(vaultDir, safe);
            if (!Directory.Exists(candidateDir)) return 0;
        }

        long total = 0;
        try
        {
            foreach (var fp in Directory.EnumerateFiles(candidateDir, "*.*", SearchOption.AllDirectories))
            {
                try
                {
                    var fi = new FileInfo(fp);
                    total += fi.Length;
                    string stem = Path.GetFileNameWithoutExtension(fi.Name);
                    perBackupFileBytes[stem] = perBackupFileBytes.TryGetValue(stem, out long prev) ? prev + fi.Length : fi.Length;
                    perBackupFileBytes[fi.Name] = fi.Length;
                }
                catch { }
            }
        }
        catch { }
        return total;
    }

    public async Task<object> GetLudusaviBackupsCatalogAsync(string? gameFilter = null)
    {
        var (luduExe, cfgDir, vaultDir) = PrepareLudusaviCliContext();
        string filter = (gameFilter ?? "").Trim();

        if (string.IsNullOrWhiteSpace(luduExe) || !File.Exists(luduExe))
        {
            return new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["ludusaviInstalled"] = false,
                ["vaultPath"] = vaultDir,
                ["gamesCount"] = 0,
                ["games"] = Array.Empty<object>(),
                ["message"] = "Ludusavi is not installed yet — install it in 1 click from Companion Setup Hub."
            };
        }

        var args = new List<string> { "--config", cfgDir, "backups", "--api" };
        var res = await _runner.RunProcessAsync(luduExe, args, timeoutMs: 30000, workingDir: vaultDir);
        string rawJson = (res.StdOut ?? "").Trim();
        int braceStart = rawJson.IndexOf('{');
        if (braceStart > 0) rawJson = rawJson[braceStart..];

        if (string.IsNullOrWhiteSpace(rawJson) || !rawJson.StartsWith('{'))
        {
            return new Dictionary<string, object?>
            {
                ["ok"] = res.Ok,
                ["ludusaviInstalled"] = true,
                ["ludusaviExe"] = luduExe,
                ["vaultPath"] = vaultDir,
                ["gamesCount"] = 0,
                ["games"] = Array.Empty<object>(),
                ["message"] = res.Ok ? "No Ludusavi backups exist in the Save Vault yet." : $"Ludusavi backups query failed: {res.Combined}"
            };
        }

        var gameCatalog = new List<Dictionary<string, object?>>();
        long grandTotalBytes = 0;
        int totalSnapshots = 0;

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.TryGetProperty("games", out var gamesEl) && gamesEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var gProp in gamesEl.EnumerateObject())
                {
                    string gName = gProp.Name;
                    if (!string.IsNullOrEmpty(filter) && !gName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    long diskTotalBytes = MeasureGameBackupFolderBytes(vaultDir, gName, out var perFileBytes);
                    var snapshots = new List<Dictionary<string, object?>>();

                    if (gProp.Value.TryGetProperty("backups", out var bArr) && bArr.ValueKind == JsonValueKind.Array)
                    {
                        int idx = 0;
                        foreach (var b in bArr.EnumerateArray())
                        {
                            string bId = b.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? ".") : ".";
                            string whenStr = b.TryGetProperty("when", out var wEl) ? (wEl.GetString() ?? "") : "";
                            string comment = b.TryGetProperty("comment", out var cEl) ? (cEl.GetString() ?? "") : "";
                            string osName = b.TryGetProperty("os", out var oEl) ? (oEl.GetString() ?? "windows") : "windows";
                            bool locked = b.TryGetProperty("locked", out var lEl) && lEl.ValueKind == JsonValueKind.True;
                            bool isDiff = (b.TryGetProperty("differential", out var dEl) && dEl.ValueKind == JsonValueKind.True)
                                       || (b.TryGetProperty("isDifferential", out var d2El) && d2El.ValueKind == JsonValueKind.True)
                                       || (b.TryGetProperty("base", out var baseEl) && baseEl.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(baseEl.GetString()))
                                       || (idx > 0 && bId.Contains("diff", StringComparison.OrdinalIgnoreCase));

                            long snapBytes = 0;
                            if (b.TryGetProperty("bytes", out var byEl) && byEl.TryGetInt64(out long jb))
                                snapBytes = jb;
                            else if (perFileBytes.TryGetValue(bId, out long fb))
                                snapBytes = fb;
                            else if (bId == "." && perFileBytes.TryGetValue("backup", out long rootFb))
                                snapBytes = rootFb;

                            snapshots.Add(new Dictionary<string, object?>
                            {
                                ["backupId"] = bId,
                                ["when"] = whenStr,
                                ["os"] = osName,
                                ["comment"] = comment,
                                ["locked"] = locked,
                                ["isDifferential"] = isDiff,
                                ["sizeBytes"] = snapBytes,
                                ["sizeMb"] = Math.Round(snapBytes / (1024.0 * 1024.0), 2)
                            });
                            idx++;
                        }
                    }

                    snapshots = snapshots.OrderByDescending(s => s["when"]?.ToString() ?? "").ToList();
                    if (diskTotalBytes <= 0)
                        diskTotalBytes = snapshots.Sum(s => s["sizeBytes"] is long lb ? lb : 0L);

                    grandTotalBytes += diskTotalBytes;
                    totalSnapshots += snapshots.Count;

                    gameCatalog.Add(new Dictionary<string, object?>
                    {
                        ["gameName"] = gName,
                        ["backupCount"] = snapshots.Count,
                        ["totalBackupBytes"] = diskTotalBytes,
                        ["totalBackupMb"] = Math.Round(diskTotalBytes / (1024.0 * 1024.0), 2),
                        ["latestBackupWhen"] = snapshots.FirstOrDefault()?["when"]?.ToString() ?? "",
                        ["latestBackupId"] = snapshots.FirstOrDefault()?["backupId"]?.ToString() ?? "",
                        ["hasDifferential"] = snapshots.Any(s => s["isDifferential"] is true),
                        ["backups"] = snapshots
                    });
                }
            }
        }
        catch (Exception ex)
        {
            return new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["ludusaviInstalled"] = true,
                ["vaultPath"] = vaultDir,
                ["message"] = $"Could not parse Ludusavi --api catalog JSON: {ex.Message}"
            };
        }

        var ordered = gameCatalog
            .OrderByDescending(g => g["latestBackupWhen"]?.ToString() ?? "")
            .ThenBy(g => g["gameName"]?.ToString() ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["ludusaviInstalled"] = true,
            ["ludusaviExe"] = luduExe,
            ["configDir"] = cfgDir,
            ["vaultPath"] = vaultDir,
            ["gamesCount"] = ordered.Count,
            ["totalSnapshots"] = totalSnapshots,
            ["totalVaultBytes"] = grandTotalBytes,
            ["totalVaultMb"] = Math.Round(grandTotalBytes / (1024.0 * 1024.0), 2),
            ["games"] = ordered
        };
    }

    public async Task<object> RunLudusaviBackupApiAsync(string? gameName = null)
    {
        var (luduExe, cfgDir, vaultDir) = PrepareLudusaviCliContext();
        if (string.IsNullOrWhiteSpace(luduExe) || !File.Exists(luduExe))
        {
            return new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["ludusaviInstalled"] = false,
                ["message"] = "Ludusavi is not installed yet — install it in 1 click from Companion Setup Hub."
            };
        }

        string targetGame = (gameName ?? "").Trim();
        var args = new List<string> { "--config", cfgDir, "backup", "--force", "--api" };
        if (!string.IsNullOrEmpty(targetGame))
            args.Add(targetGame);

        var res = await _runner.RunProcessAsync(
            luduExe,
            args,
            timeoutMs: string.IsNullOrEmpty(targetGame) ? 240000 : 90000,
            workingDir: vaultDir,
            logActivity: true,
            logTitle: string.IsNullOrEmpty(targetGame) ? "Ludusavi Full Save Vault Backup" : $"Ludusavi Backup: {targetGame}");

        string rawJson = (res.StdOut ?? "").Trim();
        int braceStart = rawJson.IndexOf('{');
        if (braceStart > 0) rawJson = rawJson[braceStart..];

        int totalGames = 0, processedGames = 0, newGames = 0, updatedGames = 0, sameGames = 0;
        long totalBytes = 0, processedBytes = 0;
        var backedUpTitles = new List<string>();

        if (!string.IsNullOrWhiteSpace(rawJson) && rawJson.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (doc.RootElement.TryGetProperty("overall", out var ov) && ov.ValueKind == JsonValueKind.Object)
                {
                    if (ov.TryGetProperty("totalGames", out var tg) && tg.TryGetInt32(out int tgVal)) totalGames = tgVal;
                    if (ov.TryGetProperty("processedGames", out var pg) && pg.TryGetInt32(out int pgVal)) processedGames = pgVal;
                    if (ov.TryGetProperty("totalBytes", out var tb) && tb.TryGetInt64(out long tbVal)) totalBytes = tbVal;
                    if (ov.TryGetProperty("processedBytes", out var pb) && pb.TryGetInt64(out long pbVal)) processedBytes = pbVal;
                    if (ov.TryGetProperty("changedGames", out var cg) && cg.ValueKind == JsonValueKind.Object)
                    {
                        if (cg.TryGetProperty("new", out var nEl) && nEl.TryGetInt32(out int nVal)) newGames = nVal;
                        if (cg.TryGetProperty("different", out var dEl) && dEl.TryGetInt32(out int dVal)) updatedGames = dVal;
                        if (cg.TryGetProperty("same", out var sEl) && sEl.TryGetInt32(out int sVal)) sameGames = sVal;
                    }
                }
                if (doc.RootElement.TryGetProperty("games", out var gObj) && gObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var gp in gObj.EnumerateObject())
                    {
                        string dec = gp.Value.TryGetProperty("decision", out var decEl) ? (decEl.GetString() ?? "") : "";
                        string chg = gp.Value.TryGetProperty("change", out var chgEl) ? (chgEl.GetString() ?? "") : "";
                        if (!dec.Equals("Ignored", StringComparison.OrdinalIgnoreCase) && !chg.Equals("Same", StringComparison.OrdinalIgnoreCase))
                            backedUpTitles.Add(gp.Name);
                    }
                }
            }
            catch { }
        }

        long bytesSaved = processedBytes > 0 ? processedBytes : totalBytes;
        double mbSaved = Math.Round(bytesSaved / (1024.0 * 1024.0), 2);
        bool ok = res.Ok || processedGames > 0 || totalGames > 0;

        if (ok)
        {
            LiveEventBus.Emit(
                category: "portable_sync",
                title: string.IsNullOrEmpty(targetGame)
                    ? $"Ludusavi Save Vault Backed Up ({processedGames} Game(s))"
                    : $"Saved Snapshot: {targetGame}",
                summary: $"Processed {processedGames} game(s) ({newGames} new, {updatedGames} updated, {sameGames} unchanged • {mbSaved:0.00} MB) -> {vaultDir}",
                severity: "success",
                source: "Ludusavi Time-Machine");
        }

        return new Dictionary<string, object?>
        {
            ["ok"] = ok,
            ["targetGame"] = targetGame,
            ["vaultPath"] = vaultDir,
            ["totalGames"] = totalGames,
            ["processedGames"] = processedGames,
            ["newGames"] = newGames,
            ["updatedGames"] = updatedGames,
            ["unchangedGames"] = sameGames,
            ["bytesSaved"] = bytesSaved,
            ["megabytesSaved"] = mbSaved,
            ["changedTitles"] = backedUpTitles.Take(40).ToList(),
            ["message"] = ok
                ? $"Ludusavi backup complete: {processedGames} game(s) checked ({newGames} new, {updatedGames} updated • {mbSaved:0.00} MB saved in {vaultDir})!"
                : $"Ludusavi backup exited ({res.ExitCode}): {ProcessRunner.SanitizeSingleLine(res.Combined, 200)}"
        };
    }

    public async Task<object> RestoreLudusaviBackupApiAsync(string gameName, string? backupId = null)
    {
        string cleanGame = (gameName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanGame))
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = "Specify a gameName to restore." };

        var (luduExe, cfgDir, vaultDir) = PrepareLudusaviCliContext();
        if (string.IsNullOrWhiteSpace(luduExe) || !File.Exists(luduExe))
        {
            return new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["ludusaviInstalled"] = false,
                ["message"] = "Ludusavi is not installed yet — install it in 1 click from Companion Setup Hub."
            };
        }

        string cleanBackupId = (backupId ?? "").Trim();
        var args = new List<string> { "--config", cfgDir, "restore", "--force", "--api" };
        if (!string.IsNullOrEmpty(cleanBackupId))
        {
            args.Add("--backup");
            args.Add(cleanBackupId);
        }
        args.Add(cleanGame);

        var res = await _runner.RunProcessAsync(
            luduExe,
            args,
            timeoutMs: 90000,
            workingDir: vaultDir,
            logActivity: true,
            logTitle: $"Ludusavi Restore: {cleanGame}{(string.IsNullOrEmpty(cleanBackupId) ? "" : $" [{cleanBackupId}]")}");

        string rawJson = (res.StdOut ?? "").Trim();
        int braceStart = rawJson.IndexOf('{');
        if (braceStart > 0) rawJson = rawJson[braceStart..];

        int processedGames = 0;
        long processedBytes = 0;
        bool unknownGame = false;
        if (!string.IsNullOrWhiteSpace(rawJson) && rawJson.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (doc.RootElement.TryGetProperty("overall", out var ov) && ov.ValueKind == JsonValueKind.Object)
                {
                    if (ov.TryGetProperty("processedGames", out var pg) && pg.TryGetInt32(out int pgVal)) processedGames = pgVal;
                    if (ov.TryGetProperty("processedBytes", out var pb) && pb.TryGetInt64(out long pbVal)) processedBytes = pbVal;
                }
                if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Object)
                {
                    if (errs.TryGetProperty("unknownGames", out var ug) && ug.ValueKind == JsonValueKind.Array && ug.GetArrayLength() > 0)
                        unknownGame = true;
                }
            }
            catch { }
        }

        bool ok = res.Ok && !unknownGame && processedGames > 0;
        double mbRestored = Math.Round(processedBytes / (1024.0 * 1024.0), 2);
        if (ok)
        {
            LiveEventBus.Emit(
                category: "portable_sync",
                title: $"Restored Save Snapshot: {cleanGame}",
                summary: $"Restored {(string.IsNullOrEmpty(cleanBackupId) ? "latest snapshot" : cleanBackupId)} ({mbRestored:0.00} MB) from {vaultDir}",
                severity: "success",
                source: "Ludusavi Time-Machine");
        }

        return new Dictionary<string, object?>
        {
            ["ok"] = ok,
            ["gameName"] = cleanGame,
            ["backupId"] = string.IsNullOrEmpty(cleanBackupId) ? "latest" : cleanBackupId,
            ["processedGames"] = processedGames,
            ["bytesRestored"] = processedBytes,
            ["megabytesRestored"] = mbRestored,
            ["message"] = ok
                ? $"Restored '{cleanGame}' ({(string.IsNullOrEmpty(cleanBackupId) ? "latest snapshot" : cleanBackupId)} • {mbRestored:0.00} MB)!"
                : (unknownGame
                    ? $"No backup found for '{cleanGame}' in Ludusavi Save Vault ({vaultDir})."
                    : $"Ludusavi restore failed ({res.ExitCode}): {ProcessRunner.SanitizeSingleLine(res.Combined, 200)}")
        };
    }

    // =========================================================================
    // PITCH 8: MULTI-GAME 480HZ COMPETITIVE ROSTER & ALL-ENGINE HDR NITS SYNC
    // =========================================================================

    public object GetCompetitiveRosterStatus()
    {
        List<string> roster;
        lock (_lock) roster = _cfg.CompetitiveHighHzGames.ToList();

        var installedMatches = new List<Dictionary<string, object?>>();
        var allGames = _gamesCoop?.GetAllGames(false) ?? new List<JsonObject>();
        foreach (var g in allGames)
        {
            if (!(g["isInstalled"]?.GetValue<bool>() ?? false)) continue;
            string nm = g["name"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(nm)) continue;
            bool inRoster = roster.Any(r => nm.Contains(r, StringComparison.OrdinalIgnoreCase) || r.Contains(nm, StringComparison.OrdinalIgnoreCase));
            if (inRoster)
            {
                installedMatches.Add(new Dictionary<string, object?>
                {
                    ["name"] = nm,
                    ["dir"] = g["dir"]?.GetValue<string>() ?? "",
                    ["exeName"] = g["exeName"]?.GetValue<string>() ?? ""
                });
            }
        }

        return new Dictionary<string, object?>
        {
            ["roster"] = roster,
            ["installedCompetitiveGames"] = installedMatches,
            ["competitiveFlagActive"] = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "mode480-competitive.flag")),
            ["peakNitsDesk4k"] = PcProfileManager.Current.PeakNitsDesk4k,
            ["peakNitsDesk480"] = PcProfileManager.Current.PeakNitsDesk480,
            ["peakNitsTv"] = PcProfileManager.Current.PeakNitsTv
        };
    }

    public object UpdateCompetitiveRoster(IEnumerable<string> games)
    {
        var clean = games.Select(g => (g ?? "").Trim()).Where(g => g.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        lock (_lock)
        {
            _cfg.CompetitiveHighHzGames = clean;
            SaveConfigLocked();
        }
        try
        {
            string esportsJson = Path.Combine(ProcessRunner.GameToolsDir, "esports-480hz-games.json");
            File.WriteAllText(esportsJson, JsonSerializer.Serialize(new { games = clean }, JsonOpts), new UTF8Encoding(false));
        }
        catch { }

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["roster"] = clean,
            ["message"] = $"Updated Multi-Game Competitive High-Hz Roster ({clean.Count} game(s))."
        };
    }

    public async Task<object> SyncAllEnginesHdrPeakNitsAsync()
    {
        string script = Path.Combine(ProcessRunner.GameToolsDir, "Sync-HdrPeakNits.ps1");
        if (!File.Exists(script))
            script = Path.Combine(AppContext.BaseDirectory, "scripts", "Sync-HdrPeakNits.ps1");
        if (!File.Exists(script))
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = "Sync-HdrPeakNits.ps1 not found." };

        var res = await _runner.RunPsScriptAsync(script, null, 30000, true, "Sync All-Engine HDR Peak Nits");
        LiveEventBus.Emit(
            category: "hardware_audio_display",
            title: "Synced All-Engine HDR Peak Nits",
            summary: string.IsNullOrWhiteSpace(res.Combined) ? "Synchronized Unreal Engine, RenoDX, Luma & Special K peak luminance." : res.Combined,
            severity: res.Ok ? "success" : "warn",
            source: "HDR Engine");
        return new Dictionary<string, object?>
        {
            ["ok"] = res.Ok,
            ["message"] = string.IsNullOrWhiteSpace(res.Combined) ? "Synced HDR Peak Nits across all installed engines!" : res.Combined
        };
    }

    // =========================================================================
    // PITCH 10: SANITIZED ZERO-SECRET '.UCC-BLUEPRINT.JSON' EXPORTER/IMPORTER
    // =========================================================================

    private static readonly Regex PersonalLeakGuardRx = new(
        @"(?i)([A-Z]:\\Users\\[^""\\\s]+|192\.168\.\d+\.\d+|100\.\d+\.\d+\.\d+|([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}|sk-[A-Za-z0-9]{16,}|gsk_[A-Za-z0-9]{16,})",
        RegexOptions.Compiled);

    public string ExportSanitizedFriendBlueprintJson()
    {
        List<string> roster;
        lock (_lock) roster = _cfg.CompetitiveHighHzGames.ToList();

        JsonNode? wave6Feeds = null;
        string w6Path = Path.Combine(_ccDir, "wave6-open-media.json");
        if (File.Exists(w6Path))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(w6Path)) as JsonObject;
                if (node != null)
                {
                    // Strip personal itch.io / Jamendo / Prowlarr API keys before exporting!
                    node.Remove("itchIoApiKey");
                    node.Remove("ItchIoApiKey");
                    node.Remove("jamendoClientId");
                    node.Remove("JamendoClientId");
                    node.Remove("prowlarrApiKey");
                    node.Remove("ProwlarrApiKey");
                    node.Remove("jackettApiKey");
                    node.Remove("JackettApiKey");
                    node.Remove("prowlarrUrl");
                    node.Remove("jackettUrl");
                    wave6Feeds = node;
                }
            }
            catch { }
        }

        var blueprint = new JsonObject
        {
            ["schema"] = "ucc-friend-blueprint-v1",
            ["appVersion"] = AppVersionInfo.Version,
            ["exportedUtc"] = DateTime.UtcNow.ToString("o"),
            ["zeroSecretsVerified"] = true,
            ["recommendedStarterCompanions"] = new JsonArray("mpv", "7zip", "ffmpeg", "ytdlp", "ludusavi", "eqapo", "rtss"),
            ["competitiveHighHzRoster"] = JsonSerializer.SerializeToNode(roster),
            ["defaultEqPresets"] = new JsonObject
            {
                ["neutral"] = AudioAndMicService.GetBuiltInEqPresetText("neutral"),
                ["natural_fps"] = AudioAndMicService.GetBuiltInEqPresetText("natural"),
                ["cinematic"] = AudioAndMicService.GetBuiltInEqPresetText("cinematic"),
                ["racing"] = AudioAndMicService.GetBuiltInEqPresetText("racing")
            },
            ["wave6OpenMediaPreset"] = wave6Feeds ?? new JsonObject()
        };

        string json = blueprint.ToJsonString(UccJson.Indented);
        json = PersonalLeakGuardRx.Replace(json, "[SANITIZED]");
        return json;
    }

    public object ImportSanitizedFriendBlueprintJson(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = "Empty blueprint JSON." };

        var node = JsonNode.Parse(rawJson) as JsonObject
            ?? throw new InvalidOperationException("Invalid .ucc-blueprint.json format.");
        string schema = node["schema"]?.GetValue<string>() ?? "";
        if (!schema.StartsWith("ucc-friend-blueprint", StringComparison.OrdinalIgnoreCase))
            return new Dictionary<string, object?> { ["ok"] = false, ["message"] = "Unrecognized blueprint schema." };

        int appliedSections = 0;
        if (node["competitiveHighHzRoster"] is JsonArray compArr)
        {
            var games = compArr.Select(x => x?.GetValue<string>() ?? "").Where(s => s.Length >= 2).ToList();
            if (games.Count > 0)
            {
                UpdateCompetitiveRoster(games);
                appliedSections++;
            }
        }

        if (node["wave6OpenMediaPreset"] is JsonObject w6 && w6.Count > 0)
        {
            string w6Path = Path.Combine(_ccDir, "wave6-open-media.json");
            if (!File.Exists(w6Path))
            {
                File.WriteAllText(w6Path, w6.ToJsonString(UccJson.Indented), new UTF8Encoding(false));
                appliedSections++;
            }
        }

        LiveEventBus.Emit(
            category: "portable_sync",
            title: "Imported Friend Rig Blueprint",
            summary: $"Applied {appliedSections} curated preset section(s) while keeping 100% of this PC's auto-detected drives & hardware.",
            severity: "success",
            source: "Blueprint Studio");

        return new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["appliedSections"] = appliedSections,
            ["message"] = $"Imported Friend Blueprint ({appliedSections} section(s) applied; local drives, monitors & GPU untouched)!"
        };
    }

    private static string SanitizeSafeFolderLeaf(string raw)
    {
        string s = (raw ?? "Item").Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return string.IsNullOrWhiteSpace(s) ? "Item" : s;
    }

    public void Dispose()
    {
        try { _watchdogCts?.Cancel(); } catch { }
        try { _watchdogCts?.Dispose(); } catch { }
        _watchdogCts = null;
    }
}
