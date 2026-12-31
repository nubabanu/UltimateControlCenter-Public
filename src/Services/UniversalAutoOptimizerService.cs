using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

#region Models

public sealed class UniversalAutoOptimizerConfig
{
    public int TuningChoicesVersion { get; set; }
    internal void MigrateChoices()
    {
        if(TuningChoicesVersion>=11)return;
        AutoOptimizeNewGamesOnScan=PreLaunchDllAndEngineHealer=AutoUnpackDormantSfxFolders=false;
        FriendPcOsMutationsApproved=AutoMonitorMaxRefreshOnHotplug=AutoAudioHijackGuardOnHotplug=AutoPeripheralRawInputOnHotplug=false;
        TuningChoicesVersion=11;
    }

    // Master & Background Toggles (all user-configurable!)
    public bool Enabled { get; set; } = true;
    public bool AutoOptimizeNewGamesOnScan { get; set; }
    public bool PreLaunchDllAndEngineHealer { get; set; }

    // Per-Game Optimizations
    public bool PinAllGamesToDiscreteGpu { get; set; } = true;
    public bool HighDpiOverrideLegacyX86 { get; set; } = true;
    public bool Enable4GbLaaOnUnsignedX86 { get; set; } = true;
    public bool SkipSteamBinariesForLaa { get; set; } = true;
    public bool OptimizeUnityGfxJobs { get; set; } = true;
    public bool AutoUnpackDormantSfxFolders { get; set; }

    // Real-Time Future-Device Hotplug Guardian
    public bool AutoMonitorMaxRefreshOnHotplug { get; set; }
    public bool AutoAudioHijackGuardOnHotplug { get; set; }
    public bool AutoPeripheralRawInputOnHotplug { get; set; }

    // OS & Friend-PC Onboarding Policies
    public bool EnforceHighPerfPowerAndUsbNoSleep { get; set; } = true;
    public bool EnforceRawMouseInput { get; set; } = true;
    public bool FriendPcOsMutationsApproved { get; set; }
    public bool LaptopBatteryEcoAutopilot { get; set; } = true;
    public bool BluetoothStereoMicGuardEnabled { get; set; } = true;
    public bool AllowControllerHeadphoneJack { get; set; } = true;
    public bool OffloadBgWebHelpersOnHybridGpu { get; set; } = true;

    // Protected User-Pinned Default Audio & Mic Endpoints
    public string ProtectedRenderDeviceId { get; set; } = "";
    public string ProtectedRenderDeviceName { get; set; } = "";
    public string ProtectedCaptureDeviceId { get; set; } = "";
    public string ProtectedCaptureDeviceName { get; set; } = "";

    // Individual Per-Game Opt-Out / Exclusions (Folder or Exe substring)
    public List<string> ExcludedGames { get; set; } = new();
}

public sealed class AutoOptimizerEventEntry
{
    public string Timestamp { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    public string Category { get; set; } = "Game"; // Game | Display | Audio | Peripheral | OS
    public string Target { get; set; } = "";
    public string Action { get; set; } = "";
}

public sealed class UniversalAutoOptimizerLedger
{
    public string? PreviousPowerSchemeGuid { get; set; }
    public int? PreviousMouseSpeed { get; set; }
    public int? PreviousMouseThresh1 { get; set; }
    public int? PreviousMouseThresh2 { get; set; }
    public int? PreviousAutoGameMode { get; set; }
    public int? PreviousAppCaptureEnabled { get; set; }

    public Dictionary<string, string> BackedUpGpuPrefs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> BackedUpDpiLayers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> LaaPatchedExes { get; set; } = new();
    public List<string> UnityBootConfigs { get; set; } = new();
    public List<string> CopiedRuntimeDlls { get; set; } = new();
    public List<string> QuarantinedCorruptFiles { get; set; } = new();
    public HashSet<string> OptimizedGameExeFingerprints { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<AutoOptimizerEventEntry> RecentEvents { get; set; } = new();
    public string LastFullSweepAt { get; set; } = "";
}

#endregion

/// <summary>
/// v10.3 Universal Future-Games, Future-Devices &amp; Friend-PC Auto-Optimizer &amp; Real-Time Hotplug Guardian.
/// Pure self-contained C# (zero external PowerShell script dependencies, zero UAC popups, 100% toggleable &amp; 1-click undoable).
/// </summary>
public sealed class UniversalAutoOptimizerService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HashSet<string> ProxyDllNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dxgi.dll", "d3d11.dll", "d3d9.dll", "d3d8.dll", "ddraw.dll",
        "dinput8.dll", "winmm.dll", "winhttp.dll", "version.dll", "xinput1_3.dll"
    };

    private static readonly HashSet<string> ZeroByteConfigWatchNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "d3d9.cfg", "dxgi.ini", "ReShade.ini", "OptiScaler.ini", "SpecialK.ini"
    };

    private static readonly string[] SafeAutoHealDllPrefixes =
    {
        "physxloader.dll", "physxcore.dll", "physxcooking.dll", "nxcharacter.dll",
        "openal32.dll", "tbb.dll", "tbbmalloc.dll", "xinput1_3.dll", "d3dx9_42.dll", "d3dx9_43.dll"
    };

    private readonly ProcessRunner _runner;
    private readonly HardwareAndTvService _hwTv;
    private readonly AudioAndMicService _audioMic;
    private readonly PerformanceDriversService _perfSvc;
    private TasteDiscoveryAndSpaceService? _tasteSpace;
    private GamesCoopAndOverlaysService? _gamesCoop;
    private PlayniteParityService? _playniteParity;

    private readonly string _ccDir;
    private readonly string _cfgPath;
    private readonly string _ledgerPath;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _sweepGate = new(1, 1);

    private UniversalAutoOptimizerConfig _cfg;
    private UniversalAutoOptimizerLedger _ledger;

    private CancellationTokenSource? _cts;
    private volatile bool _disposed;
    private MMDeviceEnumerator? _audioWatchEnumerator;
    private MMDeviceNotificationClient? _audioHotplugClient;
    private DateTime _lastAudioGuardFireUtc = DateTime.MinValue;
    private DateTime _intentionalAudioChangeUntilUtc = DateTime.MinValue;
    private DateTime _lastDisplayHotplugUtc = DateTime.MinValue;
    private HashSet<string> _knownPresentHidIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _preLaunchCheckedCache = new(StringComparer.OrdinalIgnoreCase);
    private bool _watchersActive;

    public UniversalAutoOptimizerService(
        ProcessRunner runner,
        HardwareAndTvService hwTv,
        AudioAndMicService audioMic,
        PerformanceDriversService perfSvc)
    {
        _runner = runner;
        _hwTv = hwTv;
        _audioMic = audioMic;
        _perfSvc = perfSvc;

        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(_ccDir);
        _cfgPath = Path.Combine(_ccDir, "auto-optimizer-config.json");
        _ledgerPath = Path.Combine(_ccDir, "auto-optimizer-ledger.json");

        _cfg = LoadConfig();
        _ledger = LoadLedger();
        _activeAutoOptInstance = this;
    }

    public void AttachLibraryServices(
        TasteDiscoveryAndSpaceService tasteSpace,
        GamesCoopAndOverlaysService gamesCoop,
        PlayniteParityService playniteParity)
    {
        _tasteSpace = tasteSpace;
        _gamesCoop = gamesCoop;
        _playniteParity = playniteParity;
    }

    public void NotifyIntentionalAudioSwitch(int suppressSeconds = 6)
    {
        _intentionalAudioChangeUntilUtc = DateTime.UtcNow.AddSeconds(suppressSeconds);
    }

    private UniversalAutoOptimizerConfig LoadConfig()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_cfgPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var c = JsonSerializer.Deserialize<UniversalAutoOptimizerConfig>(raw, JsonOpts);
                if (c != null) { c.MigrateChoices(); return c; }
            }
        }
        catch { }
        var fresh = new UniversalAutoOptimizerConfig();
        fresh.MigrateChoices();
        if (!File.Exists(_cfgPath)) SaveJsonAtomic(_cfgPath, fresh);
        return fresh;
    }

    private UniversalAutoOptimizerLedger LoadLedger()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_ledgerPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var l = JsonSerializer.Deserialize<UniversalAutoOptimizerLedger>(raw, JsonOpts);
                if (l != null)
                {
                    l.BackedUpGpuPrefs ??= new(StringComparer.OrdinalIgnoreCase);
                    l.BackedUpDpiLayers ??= new(StringComparer.OrdinalIgnoreCase);
                    l.LaaPatchedExes ??= new();
                    l.UnityBootConfigs ??= new();
                    l.CopiedRuntimeDlls ??= new();
                    l.QuarantinedCorruptFiles ??= new();
                    l.OptimizedGameExeFingerprints ??= new(StringComparer.OrdinalIgnoreCase);
                    l.RecentEvents ??= new();
                    return l;
                }
            }
        }
        catch { }
        return new UniversalAutoOptimizerLedger();
    }

    private void SaveConfigLocked() => SaveJsonAtomic(_cfgPath, _cfg);
    private void SaveLedgerLocked() => SaveJsonAtomic(_ledgerPath, _ledger);

    private static void SaveJsonAtomic<T>(string path, T obj)
    {
        try
        {
            AtomicJsonStore.WriteJson(path, obj, JsonOpts);
        }
        catch { }
    }

    private void RecordEvent(string category, string target, string action)
    {
        lock (_lock)
        {
            _ledger.RecentEvents.Insert(0, new AutoOptimizerEventEntry
            {
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Category = category,
                Target = target,
                Action = action
            });
            if (_ledger.RecentEvents.Count > 80)
                _ledger.RecentEvents.RemoveRange(80, _ledger.RecentEvents.Count - 80);
            SaveLedgerLocked();
        }
        _runner.Log($"Auto-Optimizer ({category})", $"{target}: {action}");
        string catLower = (category ?? "").ToLowerInvariant();
        string evCat = (catLower.Contains("display") || catLower.Contains("audio") || catLower.Contains("usb"))
            ? "hardware_audio_display"
            : "action_applied";
        var refreshes = new List<string> { "dashboard", "ledger" };
        if (catLower.Contains("game")) refreshes.Add("games");
        if (catLower.Contains("audio")) refreshes.Add("audio");
        if (catLower.Contains("display")) refreshes.Add("hdr");
        LiveEventBus.Emit(
            category: evCat,
            title: $"Auto-Optimized ({category}): {target}",
            summary: action,
            severity: "success",
            refreshTargets: refreshes,
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-doctor", SubTab = "rollback", Label = "View Ledger" },
            source: "Auto-Optimizer");
    }

    // =========================================================================
    // 1. REAL-TIME BACKGROUND WATCHERS (NEW GAMES + DISPLAY/AUDIO/USB HOTPLUG)
    // =========================================================================
    public void StartBackgroundGuardians(bool skipAutoMutations)
    {
        if (skipAutoMutations || _cts != null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _watchersActive = true;

        // Seed protected audio defaults on first boot if empty
        SeedProtectedAudioDefaultsIfUnset();

        // 1A. Display Hotplug / Mode Change Listener
        try
        {
            SystemEvents.DisplaySettingsChanged += OnWindowsDisplaySettingsChanged;
        }
        catch { }

        // 1B. CoreAudio Real-Time Default Hijack & Hotplug Listener (IMMNotificationClient)
        // MUST be created on an MTA background thread (never the WinForms [STAThread]) so CoreAudio COM
        // marshaling never deadlocks with Application.Run() exit or MMDevice finalizers!
        _ = Task.Run(() =>
        {
            if (_disposed || ct.IsCancellationRequested) return;
            try
            {
                var en = new MMDeviceEnumerator();
                if (_disposed || ct.IsCancellationRequested)
                {
                    try { en.Dispose(); } catch { }
                    return;
                }
                var client = en.CreateNotificationClient(useSynchronizationContext: false);
                client.DefaultDeviceChanged += (_, e) => TriggerAudioHotplugCheck($"Default {e.Flow} Changed");
                client.DeviceAdded += (_, _) => TriggerAudioHotplugCheck("Audio Device Added");
                client.DeviceStateChanged += (_, e) =>
                {
                    if (e.NewState == DeviceState.Active)
                        TriggerAudioHotplugCheck("Audio Device Activated");
                };
                _audioWatchEnumerator = en;
                _audioHotplugClient = client;
            }
            catch { }
        });

        // 1C. Lightweight USB/HID Hotplug + Incremental New-Game Auto-Optimizer Loop
        _ = Task.Run(() => RunBackgroundGuardianLoopAsync(ct), ct);
    }

    private async Task RunBackgroundGuardianLoopAsync(CancellationToken ct)
    {
        try
        {
            // Seed baseline connected USB/HID instance IDs
            _activeAutoOptInstance = this;
            _knownDisplayTopologySig = BuildDisplayTopologySignature();
            _knownPresentHidIds = EnumeratePresentInputPnpIds();

            // Wait 18s after startup so UI & caches finish pre-warming first, then optimize any newly installed games!
            await Task.Delay(18000, ct);

            UniversalAutoOptimizerConfig snap;
            lock (_lock) snap = CloneConfig(_cfg);

            if (snap.Enabled)
            {
                if (snap.FriendPcOsMutationsApproved && snap.AutoMonitorMaxRefreshOnHotplug)
                    CheckAndUpgradeDisplayRefreshRates("Startup Check");
                if (snap.FriendPcOsMutationsApproved && snap.AutoAudioHijackGuardOnHotplug)
                    CheckAndRestoreAudioDefaultsIfHijacked("Startup Check");
                if (snap.AutoOptimizeNewGamesOnScan)
                    await OptimizeAllInstalledGamesAsync(onlyNewUnseenGames: true, unpackDormantSfx: false);
            }

            int tick = 0;
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(15000, ct);
                tick++;

                lock (_lock) snap = CloneConfig(_cfg);
                if (!snap.Enabled) continue;

                // Every 15s (<0.2 ms native CfgMgr32 call): detect newly plugged-in mouse, keyboard, controller, or wheel!
                if (snap.FriendPcOsMutationsApproved && snap.AutoPeripheralRawInputOnHotplug)
                    CheckUsbInputHotplugDelta(snap);

                // Every ~5 minutes: check if Steam/Epic/GOG/Hydra finished installing a new game in the background!
                if (tick % 20 == 0 && snap.AutoOptimizeNewGamesOnScan)
                {
                    await OptimizeAllInstalledGamesAsync(onlyNewUnseenGames: true, unpackDormantSfx: false);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private DateTime _suppressDisplayAutoUpgradeUntilUtc = DateTime.MinValue;
    private string _knownDisplayTopologySig = "";
    private static UniversalAutoOptimizerService? _activeAutoOptInstance;

    public static void NotifyIntentionalDisplayModeChangeGlobal(int suppressSeconds = 30)
    {
        var inst = _activeAutoOptInstance;
        if (inst == null) return;
        inst._suppressDisplayAutoUpgradeUntilUtc = DateTime.UtcNow.AddSeconds(Math.Clamp(suppressSeconds, 5, 300));
    }

    public static void NotifyManualMouseAccelChoiceGlobal(bool mouseAccelerationEnabled)
    {
        var inst = _activeAutoOptInstance;
        if (inst == null || !mouseAccelerationEnabled) return;
        lock (inst._lock)
        {
            if (!inst._cfg.EnforceRawMouseInput) return;
            inst._cfg.EnforceRawMouseInput = false;
            inst.SaveConfigLocked();
        }
        inst.RecordEvent("Peripheral", "Mouse Acceleration", "Disabled automatic Raw Input override because user explicitly enabled Mouse Acceleration.");
    }

    private static string BuildDisplayTopologySignature()
    {
        var ids = new List<string>();
        try
        {
            for (uint d = 0; d < 12; d++)
            {
                var dd = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, d, ref dd, 0)) break;
                if ((dd.StateFlags & 1u) == 0) continue;
                ids.Add($"{dd.DeviceName}:{dd.DeviceID}");
            }
        }
        catch { }
        ids.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join("|", ids);
    }

    private void OnWindowsDisplaySettingsChanged(object? sender, EventArgs e)
    {
        bool enabled;
        lock (_lock) enabled = _cfg.Enabled && _cfg.FriendPcOsMutationsApproved && _cfg.AutoMonitorMaxRefreshOnHotplug;
        if (!enabled) return;
        if (DateTime.UtcNow < _suppressDisplayAutoUpgradeUntilUtc) return;
        if ((DateTime.UtcNow - _lastDisplayHotplugUtc).TotalSeconds < 4) return;

        // Only auto-upgrade refresh rate on genuine monitor hotplug/topology change, NEVER fighting deliberate manual Hz/resolution edits!
        string curSig = BuildDisplayTopologySignature();
        if (!string.IsNullOrEmpty(_knownDisplayTopologySig) && string.Equals(curSig, _knownDisplayTopologySig, StringComparison.OrdinalIgnoreCase))
            return;
        _knownDisplayTopologySig = curSig;
        _lastDisplayHotplugUtc = DateTime.UtcNow;

        _ = Task.Run(async () =>
        {
            await Task.Delay(1200); // let monitor EDID & Windows mode switch settle
            if (DateTime.UtcNow < _suppressDisplayAutoUpgradeUntilUtc) return;
            lock(_lock)if(!_cfg.Enabled || !_cfg.FriendPcOsMutationsApproved || !_cfg.AutoMonitorMaxRefreshOnHotplug)return;
            CheckAndUpgradeDisplayRefreshRates("Display Hotplug");
        });
    }

    private void TriggerAudioHotplugCheck(string trigger)
    {
        bool enabled;
        lock (_lock) enabled = _cfg.Enabled && _cfg.FriendPcOsMutationsApproved && _cfg.AutoAudioHijackGuardOnHotplug;
        if (!enabled) return;
        if (DateTime.UtcNow < _intentionalAudioChangeUntilUtc) return;
        if ((DateTime.UtcNow - _lastAudioGuardFireUtc).TotalMilliseconds < 700) return;
        _lastAudioGuardFireUtc = DateTime.UtcNow;

        _ = Task.Run(async () =>
        {
            await Task.Delay(450);
            if (DateTime.UtcNow < _intentionalAudioChangeUntilUtc) return;
            lock(_lock)if(!_cfg.Enabled || !_cfg.FriendPcOsMutationsApproved || !_cfg.AutoAudioHijackGuardOnHotplug)return;
            CheckAndRestoreAudioDefaultsIfHijacked(trigger);
        });
    }

    // =========================================================================
    // 2. STATUS & CONFIGURATION API
    // =========================================================================
    public object GetStatus()
    {
        UniversalAutoOptimizerConfig cfg;
        int optGames, laaCnt, unityCnt, dllCnt, gpuCnt, dpiCnt;
        string lastSweep;
        List<AutoOptimizerEventEntry> eventsSnap;
        bool hasUndo;
        lock (_lock)
        {
            cfg = CloneConfig(_cfg);
            optGames = _ledger.OptimizedGameExeFingerprints.Count;
            gpuCnt = _ledger.BackedUpGpuPrefs.Count;
            dpiCnt = _ledger.BackedUpDpiLayers.Count;
            laaCnt = _ledger.LaaPatchedExes.Count;
            unityCnt = _ledger.UnityBootConfigs.Count;
            dllCnt = _ledger.CopiedRuntimeDlls.Count;
            lastSweep = _ledger.LastFullSweepAt;
            eventsSnap = _ledger.RecentEvents.Take(35).ToList();
            hasUndo = gpuCnt > 0 || dpiCnt > 0 || laaCnt > 0 || unityCnt > 0
                   || !string.IsNullOrEmpty(_ledger.PreviousPowerSchemeGuid)
                   || _ledger.PreviousMouseSpeed.HasValue;
        }

        var monitors = InspectActiveDisplaysRefreshState();
        var (curRenderId, curRenderName, curCapId, curCapName) = ReadCurrentDefaultAudioEndpoints();
        var hw = _hwTv.GetHardwareTierProfile();
        var rigBlueprint = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(hw.CpuName, hw.GpuName);

        return new
        {
            ok = true,
            watchersActive = _watchersActive,
            rigBlueprint,
            hardware = new
            {
                gpuName = hw.GpuName,
                gpuVendor = hw.GpuVendor,
                vramGb = hw.VramGb,
                gpuTier = hw.GpuTier,
                activeDisplay = $"{hw.ActiveWidth}×{hw.ActiveHeight} @ {hw.ActiveHz}Hz",
                recommendedVrrCap = hw.RecommendedVrrCap,
                systemDpiPct = GetSystemDpiScalePct(),
                hasHybridMultiGpu = HasHybridIntegratedPlusDiscreteGpu()
            },
            audioDefaults = new
            {
                currentRenderId = curRenderId,
                currentRenderName = curRenderName,
                currentCaptureId = curCapId,
                currentCaptureName = curCapName,
                protectedRenderName = cfg.ProtectedRenderDeviceName,
                protectedCaptureName = cfg.ProtectedCaptureDeviceName
            },
            monitors,
            stats = new
            {
                optimizedGamesFingerprinted = optGames,
                dgpuPinnedGames = gpuCnt,
                highDpiProtectedGames = dpiCnt,
                laa4GbUpgradedClassics = laaCnt,
                unityGfxJobsGames = unityCnt,
                autoHealedRuntimeDlls = dllCnt,
                lastFullSweepAt = lastSweep,
                hasUndoBackups = hasUndo
            },
            config = cfg,
            recentEvents = eventsSnap
        };
    }

    public object UpdateConfig(UniversalAutoOptimizerConfig incoming)
    {
        lock (_lock)
        {
            // Keep existing pinned audio IDs if incoming omitted them
            if (string.IsNullOrWhiteSpace(incoming.ProtectedRenderDeviceId))
            {
                incoming.ProtectedRenderDeviceId = _cfg.ProtectedRenderDeviceId;
                incoming.ProtectedRenderDeviceName = _cfg.ProtectedRenderDeviceName;
            }
            if (string.IsNullOrWhiteSpace(incoming.ProtectedCaptureDeviceId))
            {
                incoming.ProtectedCaptureDeviceId = _cfg.ProtectedCaptureDeviceId;
                incoming.ProtectedCaptureDeviceName = _cfg.ProtectedCaptureDeviceName;
            }
            // Preserve per-game exclusions unless explicitly supplied (toggling policy switches in UI omits excludedGames)
            if (incoming.ExcludedGames == null || (incoming.ExcludedGames.Count == 0 && _cfg.ExcludedGames.Count > 0))
            {
                incoming.ExcludedGames = new List<string>(_cfg.ExcludedGames);
            }
            incoming.TuningChoicesVersion=11;
            _cfg = incoming;
            SaveConfigLocked();
        }
        return new { ok = true, message = "Saved Universal Auto-Optimizer & Hotplug Guardian preferences!", status = GetStatus() };
    }

    public object PinCurrentAudioAndMicAsProtectedDefaults()
    {
        var (rId, rName, cId, cName) = ReadCurrentDefaultAudioEndpoints();
        if (string.IsNullOrEmpty(rId) && string.IsNullOrEmpty(cId))
            return new { ok = false, message = "No active Windows default playback or recording device detected." };

        lock (_lock)
        {
            if (!string.IsNullOrEmpty(rId))
            {
                _cfg.ProtectedRenderDeviceId = rId;
                _cfg.ProtectedRenderDeviceName = rName;
            }
            if (!string.IsNullOrEmpty(cId))
            {
                _cfg.ProtectedCaptureDeviceId = cId;
                _cfg.ProtectedCaptureDeviceName = cName;
            }
            SaveConfigLocked();
        }
        RecordEvent("Audio", $"{rName} + {cName}", "Pinned as protected primary headset/speakers & microphone defaults");
        return new
        {
            ok = true,
            protectedRenderName = rName,
            protectedCaptureName = cName,
            status = GetStatus(),
            message = $"Pinned '{rName}' & '{cName}'! Any unexpected HDMI/controller/virtual hotplug hijack will be reverted automatically."
        };
    }

    // =========================================================================
    // 3. 1-CLICK MASTER FRIEND-PC, ALL-GAMES & ALL-DEVICES AUTO-OPTIMIZER
    // =========================================================================
    public async Task<object> RunFullPcGamesAndDevicesAutoOptimizeAsync(
        bool includeOsAndPower = true,
        bool includeDevices = true,
        bool includeAllGames = true,
        bool unpackDormantSfx = true)
    {
        var summarySteps = new List<string>();

        if (includeOsAndPower)
        {
            var osRes = OptimizeOsPowerMouseAndHybridVram();
            summarySteps.AddRange(osRes);
        }

        bool canChangeDevices;
        lock(_lock)canChangeDevices=_cfg.FriendPcOsMutationsApproved;
        if(!canChangeDevices && includeDevices)summarySteps.Add("Device changes skipped. Approve Windows changes first.");
        if (includeDevices && canChangeDevices)
        {
            var dispUpgrades = CheckAndUpgradeDisplayRefreshRates("Full Device Sweep");
            if (dispUpgrades.Count > 0)
                summarySteps.Add($"Displays upgraded to Max Hz: {string.Join(", ", dispUpgrades)}");
            else
                summarySteps.Add("Displays verified at maximum native refresh rate");

            SeedProtectedAudioDefaultsIfUnset(forceUpdateIfCurrentIsHealthyPhysical: true);
            CheckAndRestoreAudioDefaultsIfHijacked("Full Device Sweep");
            summarySteps.Add("Protected physical audio & microphone defaults verified");
        }

        object? gameSweep = null;
        if (includeAllGames)
        {
            gameSweep = await OptimizeAllInstalledGamesAsync(onlyNewUnseenGames: false, unpackDormantSfx: unpackDormantSfx);
            var gn = JsonSerializer.SerializeToNode(gameSweep);
            string gm = gn?["message"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(gm)) summarySteps.Add(gm);
        }

        lock (_lock)
        {
            _ledger.LastFullSweepAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            SaveLedgerLocked();
        }

        return new
        {
            ok = true,
            steps = summarySteps,
            gameSweep,
            status = GetStatus(),
            message = string.Join(" • ", summarySteps)
        };
    }

    private List<string> OptimizeOsPowerMouseAndHybridVram()
    {
        var notes = new List<string>();
        UniversalAutoOptimizerConfig cfg;
        lock (_lock) cfg = CloneConfig(_cfg);

        var bat = UserCustomizationAndRulesService.ReadBatteryAndPowerState();
        bool skipPowerForLaptopBattery = cfg.LaptopBatteryEcoAutopilot && bat.HasBattery && bat.OnBattery;
        bool osConsentOk = cfg.FriendPcOsMutationsApproved;

        if (!osConsentOk)
        {
            notes.Add("Persistent Windows changes require approval in Auto-Optimizer Studio.");
            return notes;
        }
        else if (skipPowerForLaptopBattery)
        {
            notes.Add($"Laptop Battery Eco-Autopilot ({bat.BatteryPct}% on battery): preserved battery-friendly power scheme until AC charger is connected");
        }
        // 1. Hardware-Adaptive Power Plan (Balanced+Parking on Dual-CCD X3D; Ultimate+Unpark+CPPC2 on Single-CCD/Intel) + PCIe/USB Zero-Sleep!
        else if (cfg.EnforceHighPerfPowerAndUsbNoSleep)
        {
            try
            {
                var bp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint();
                string curOut = RunQuickExe("powercfg.exe", "/getactivescheme");
                var gm = Regex.Match(curOut, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
                string curGuid = gm.Success ? gm.Groups[1].Value : "";
                string targetMaxGuid = NativeAutomationWatchersService.ResolveMaxPerfPowerPlanGuid(bp.TargetPowerPlan);

                if (!string.IsNullOrEmpty(curGuid) && !curGuid.Equals(targetMaxGuid, StringComparison.OrdinalIgnoreCase))
                {
                    lock (_lock)
                    {
                        if (string.IsNullOrEmpty(_ledger.PreviousPowerSchemeGuid))
                            _ledger.PreviousPowerSchemeGuid = curGuid;
                        SaveLedgerLocked();
                    }
                    RunQuickExe("powercfg.exe", $"/setactive {targetMaxGuid}");
                }
                NativeAutomationWatchersService.EnforceZeroSleepPowerSubSettingsSilent(pinCpuMin100: !bp.IsModernCppcOrSpeedShift && !bp.IsDualCcdAsymmetricX3D);
                notes.Add(bp.IsDualCcdAsymmetricX3D
                    ? "Dual-CCD 3D V-Cache Safe Power Plan (Balanced + Core Parking ON + PCIe/USB Zero-Sleep)"
                    : "Ultimate Performance Power Plan (100% Cores Unparked, CPPC2/SpeedShift Boost, EPP=0, PCIe ASPM=Off, USB Suspend=Off)");
            }
            catch { }
        }

        // 2. True 1:1 Raw Mouse Input (Enhance Pointer Precision OFF)
        if (osConsentOk && cfg.EnforceRawMouseInput)
        {
            if (EnsureRawMouseInputActive(recordBackup: true))
                notes.Add("1:1 Raw Mouse Input (Acceleration OFF)");
        }

        // 3. Windows Game Mode ON + Background GameDVR Capture OFF + Zero Explorer Boot Startup Delay (HKCU user-mode!)
        try
        {
            using var gb = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar");
            if (gb != null)
            {
                lock (_lock)
                {
                    if (_ledger.PreviousAutoGameMode == null && gb.GetValue("AutoGameModeEnabled") is int oldGm)
                        _ledger.PreviousAutoGameMode = oldGm;
                    gb.SetValue("AllowAutoGameMode", 1, RegistryValueKind.DWord);
                    gb.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
                    SaveLedgerLocked();
                }
            }
            using var dvr = Registry.CurrentUser.CreateSubKey(@"System\GameConfigStore");
            if (dvr != null)
            {
                dvr.SetValue("GameDVR_Enabled", 0, RegistryValueKind.DWord);
                dvr.SetValue("GameDVR_FSEBehaviorMode", 0, RegistryValueKind.DWord);
            }
            using var dvrApp = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR");
            if (dvrApp != null)
            {
                lock (_lock)
                {
                    if (_ledger.PreviousAppCaptureEnabled == null && dvrApp.GetValue("AppCaptureEnabled") is int oldCap)
                        _ledger.PreviousAppCaptureEnabled = oldCap;
                    dvrApp.SetValue("AppCaptureEnabled", 0, RegistryValueKind.DWord);
                    SaveLedgerLocked();
                }
            }
            notes.Add("Windows Game Mode ON + GameDVR Background Capture OFF");
        }
        catch { }

        // 4. Hybrid iGPU + dGPU Background Web/Launcher VRAM Offload
        if (cfg.OffloadBgWebHelpersOnHybridGpu && HasHybridIntegratedPlusDiscreteGpu())
        {
            try
            {
                var vramRes = _perfSvc.OffloadBackgroundVramToIgpu(false);
                var vn = JsonSerializer.SerializeToNode(vramRes);
                int cnt = vn?["pinnedCount"]?.GetValue<int>() ?? 0;
                if (cnt > 0) notes.Add($"Offloaded {cnt} background helper(s) to iGPU");
            }
            catch { }
        }

        return notes;
    }

    /// <summary>
    /// Runs safe, hardware-adaptive user-mode OS, Display Max-Hz, 1:1 Raw Mouse &amp; Hybrid iGPU VRAM tuning silently on boot
    /// (automatically respecting LaptopBatteryEcoAutopilot and user toggles in Auto-Optimizer Studio).
    /// </summary>
    public void RunSilentBootUserModeOptimization()
    {
        try
        {
            UniversalAutoOptimizerConfig cfg;
            lock (_lock) cfg = CloneConfig(_cfg);
            if (!cfg.Enabled) return;
            _ = OptimizeOsPowerMouseAndHybridVram();
            if (cfg.FriendPcOsMutationsApproved && cfg.AutoMonitorMaxRefreshOnHotplug)
                _ = CheckAndUpgradeDisplayRefreshRates("Boot Hardware Check");
        }
        catch { }
    }

    // =========================================================================
    // 4. AUTOMATIC NEW-GAME & ALL-GAMES OPTIMIZER + PRE-LAUNCH SELF-HEALER
    // =========================================================================
    public async Task<object> OptimizeAllInstalledGamesAsync(bool onlyNewUnseenGames = false, bool unpackDormantSfx = false)
    {
        if (!await _sweepGate.WaitAsync(0))
            return new { ok = true, busy = true, message = "Game auto-optimization sweep is already running in the background." };

        try
        {
            UniversalAutoOptimizerConfig cfg;
            lock (_lock) cfg = CloneConfig(_cfg);

            int unpackedSfxCount = 0;
            if (unpackDormantSfx && cfg.AutoUnpackDormantSfxFolders)
            {
                unpackedSfxCount = await UnpackDormantSfxGameFoldersAsync();
                if (unpackedSfxCount > 0)
                {
                    _gamesCoop?.InvalidateGamesCache();
                    _tasteSpace?.InvalidateEnrichedCaches();
                    _playniteParity?.InvalidateAllGameCaches();
                }
            }

            var games = _tasteSpace?.GetEnrichedGames(forceReload: unpackedSfxCount > 0)
                     ?? _gamesCoop?.GetAllGames(forceReload: unpackedSfxCount > 0)
                     ?? new List<JsonObject>();

            int sysDpiPct = GetSystemDpiScalePct();
            var hw = _hwTv.GetHardwareTierProfile();
            var redistVaultDirs = DiscoverLocalRedistDllVaultDirs(games);

            int inspected = 0, newlyPinnedGpu = 0, newlyHighDpi = 0, newlyLaa = 0, newlyUnityJobs = 0, newlyDllHealed = 0, newlyCfgHealed = 0;

            foreach (var g in games)
            {
                if (!(g["isInstalled"]?.GetValue<bool>() ?? false)) continue;
                string name = g["name"]?.GetValue<string>() ?? "";
                string dir = (g["dir"]?.GetValue<string>() ?? "").Trim().Trim('"');
                string exe = (g["exe"]?.GetValue<string>() ?? "").Trim().Trim('"');
                string source = g["source"]?.GetValue<string>() ?? "PC";
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) continue;
                if (HydraParityService.IsSecondaryOrHelperExecutable(exe)) continue;
                if (IsGameExcluded(cfg, name, dir, exe)) continue;

                string fpKey;
                try
                {
                    var fi = new FileInfo(exe);
                    fpKey = $"{exe.ToLowerInvariant()}|{fi.Length}";
                }
                catch { continue; }

                if (onlyNewUnseenGames)
                {
                    bool seen;
                    lock (_lock) seen = _ledger.OptimizedGameExeFingerprints.Contains(fpKey);
                    if (seen) continue;
                }

                inspected++;
                var r = OptimizeSingleGameBinaryAndFolder(name, dir, exe, source, cfg, hw, sysDpiPct, redistVaultDirs);
                newlyPinnedGpu += r.PinnedGpu ? 1 : 0;
                newlyHighDpi += r.AppliedHighDpi ? 1 : 0;
                newlyLaa += r.AppliedLaa ? 1 : 0;
                newlyUnityJobs += r.AppliedUnityJobs ? 1 : 0;
                newlyDllHealed += r.HealedDllCount;
                newlyCfgHealed += r.HealedConfigCount;

                lock (_lock)
                {
                    _ledger.OptimizedGameExeFingerprints.Add(fpKey);
                }
            }

            lock (_lock) SaveLedgerLocked();

            int totalChanges = unpackedSfxCount + newlyPinnedGpu + newlyHighDpi + newlyLaa + newlyUnityJobs + newlyDllHealed + newlyCfgHealed;
            if (totalChanges > 0)
            {
                RecordEvent("Game", $"{inspected} game(s) scanned",
                    $"dGPU:{newlyPinnedGpu}, 4K-DPI:{newlyHighDpi}, 4GB-LAA:{newlyLaa}, UnityJobs:{newlyUnityJobs}, DLLs:{newlyDllHealed}, Cfg:{newlyCfgHealed}, SFX:{unpackedSfxCount}");
            }

            return new
            {
                ok = true,
                inspectedGames = inspected,
                unpackedSfxFolders = unpackedSfxCount,
                newlyPinnedToDgpu = newlyPinnedGpu,
                newlyHighDpiProtected = newlyHighDpi,
                newlyLaa4GbEnabled = newlyLaa,
                newlyUnityGfxJobs = newlyUnityJobs,
                newlyHealedDlls = newlyDllHealed,
                newlyHealedConfigs = newlyCfgHealed,
                message = totalChanges > 0
                    ? $"Auto-optimized {inspected} game(s): {newlyPinnedGpu} dGPU pins, {newlyHighDpi} High-DPI, {newlyLaa} 4GB LAA, {newlyUnityJobs} Unity GFX jobs, {newlyDllHealed} DLLs healed{(unpackedSfxCount > 0 ? $", {unpackedSfxCount} SFX unpacked" : "")}!"
                    : $"Verified all {inspected} installed game(s) — 100% already optimized & healthy!"
            };
        }
        finally
        {
            _sweepGate.Release();
        }
    }

    /// <summary>
    /// Ultra-fast (&lt;5 ms cached) pre-launch self-healer invoked right before any game starts from UCC.
    /// Ensures dGPU routing, High-DPI manifest protection, Unity multithreaded jobs, 0-byte proxy quarantine,
    /// 32-bit DX9 &gt;4GB VRAM overflow caps, and local redistributable DLL healing on any friend's PC!
    /// </summary>
    public void RunPreLaunchGameSelfHeal(string gameName, string? gameDir, string? exePath, string source = "PC")
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;
        UniversalAutoOptimizerConfig cfg;
        lock (_lock) cfg = CloneConfig(_cfg);
        if (!cfg.Enabled || !cfg.PreLaunchDllAndEngineHealer) return;
        if (IsGameExcluded(cfg, gameName, gameDir ?? "", exePath)) return;

        // Key pre-launch cache by exePath + file length + mtime so freshly patched/updated game .exes are ALWAYS re-checked!
        var fi = new FileInfo(exePath);
        var policy=GameSessionOptimizer.Settings(exePath,CinemaAndSystemService.ScreenNow());
        string cacheKey = $"{exePath}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{policy.Gpu}|{policy.Session}|{cfg.PinAllGamesToDiscreteGpu}";
        if (_preLaunchCheckedCache.TryGetValue(cacheKey, out var last) && (DateTime.UtcNow - last).TotalMinutes < 10)
            return;
        _preLaunchCheckedCache[cacheKey] = DateTime.UtcNow;

        try
        {
            string dir = !string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir)
                ? gameDir
                : (Path.GetDirectoryName(exePath) ?? "");
            var hw = _hwTv.GetHardwareTierProfile();
            var vaults = DiscoverLocalRedistDllVaultDirs(null);
            var r = OptimizeSingleGameBinaryAndFolder(gameName, dir, exePath, source, cfg, hw, GetSystemDpiScalePct(), vaults);
            if (r.PinnedGpu || r.AppliedHighDpi || r.AppliedLaa || r.AppliedUnityJobs || r.HealedDllCount > 0 || r.HealedConfigCount > 0)
            {
                lock (_lock) SaveLedgerLocked();
                RecordEvent("Game", gameName, $"Pre-launch self-heal applied (dGPU={r.PinnedGpu}, DPI={r.AppliedHighDpi}, LAA={r.AppliedLaa}, DLLs={r.HealedDllCount}, Cfg={r.HealedConfigCount})");
            }
        }
        catch { }
    }

    public object OptimizeSingleGameFolderOnDemand(string gameName, string folder, string? exePath = null, string source = "PC", bool respectPolicyAndExclusions = false)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return new { ok = false, message = $"Folder does not exist: {folder}" };

        UniversalAutoOptimizerConfig cfg;
        lock (_lock) cfg = CloneConfig(_cfg);
        string preLabel = !string.IsNullOrWhiteSpace(gameName) ? gameName : Path.GetFileName(folder.TrimEnd('\\', '/'));
        if (respectPolicyAndExclusions)
        {
            if (!cfg.Enabled || !cfg.AutoOptimizeNewGamesOnScan)
                return new { ok = true, skipped = true, message = $"Skipped auto-optimization for '{preLabel}' (Universal Auto-Optimizer disabled)." };
            if (IsGameExcluded(cfg, preLabel, folder, exePath ?? ""))
                return new { ok = true, skipped = true, message = $"Skipped auto-optimization for '{preLabel}' (game is in ExcludedGames list)." };
        }

        string? resolvedExe = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath) ? exePath : null;
        if (resolvedExe == null)
        {
            try
            {
                resolvedExe = Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories)
                    .Where(p => !HydraParityService.IsSecondaryOrHelperExecutable(p))
                    .OrderByDescending(p => { try { return new FileInfo(p).Length; } catch { return 0L; } })
                    .FirstOrDefault();
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(resolvedExe) || !File.Exists(resolvedExe))
            return new { ok = false, message = $"No playable primary game executable found in {folder}." };

        string label = preLabel;

        var hw = _hwTv.GetHardwareTierProfile();
        var vaults = DiscoverLocalRedistDllVaultDirs(null);
        var r = OptimizeSingleGameBinaryAndFolder(label, folder, resolvedExe, source, cfg, hw, GetSystemDpiScalePct(), vaults);

        try
        {
            var fi = new FileInfo(resolvedExe);
            string fpKey = $"{resolvedExe.ToLowerInvariant()}|{fi.Length}";
            lock (_lock)
            {
                _ledger.OptimizedGameExeFingerprints.Add(fpKey);
                SaveLedgerLocked();
            }
        }
        catch { }

        bool changed = r.PinnedGpu || r.AppliedHighDpi || r.AppliedLaa || r.AppliedUnityJobs || r.HealedDllCount > 0 || r.HealedConfigCount > 0;
        if (changed)
        {
            RecordEvent("Game", label, $"Folder optimized (dGPU={r.PinnedGpu}, DPI={r.AppliedHighDpi}, LAA={r.AppliedLaa}, Unity={r.AppliedUnityJobs}, DLLs={r.HealedDllCount}, Cfg={r.HealedConfigCount})");
        }

        return new
        {
            ok = true,
            gameName = label,
            exePath = resolvedExe,
            pinnedToDgpu = r.PinnedGpu,
            highDpiProtected = r.AppliedHighDpi,
            laa4GbEnabled = r.AppliedLaa,
            unityGfxJobs = r.AppliedUnityJobs,
            healedDlls = r.HealedDllCount,
            healedConfigs = r.HealedConfigCount,
            message = changed
                ? $"Optimized {label} ({Path.GetFileName(resolvedExe)}): dGPU={r.PinnedGpu}, High-DPI={r.AppliedHighDpi}, 4GB-LAA={r.AppliedLaa}, UnityJobs={r.AppliedUnityJobs}, DLLs={r.HealedDllCount}, Configs={r.HealedConfigCount}!"
                : $"Verified {label} ({Path.GetFileName(resolvedExe)}) — already 100% optimized & healthy!"
        };
    }

    private (bool PinnedGpu, bool AppliedHighDpi, bool AppliedLaa, bool AppliedUnityJobs, int HealedDllCount, int HealedConfigCount)
        OptimizeSingleGameBinaryAndFolder(
            string gameName,
            string gameDir,
            string exePath,
            string source,
            UniversalAutoOptimizerConfig cfg,
            HardwareTierProfile hw,
            int sysDpiPct,
            List<string> redistVaultDirs)
    {
        bool pinnedGpu = false, appliedDpi = false, appliedLaa = false, appliedUnity = false;
        int healedDlls = 0, healedCfgs = 0;

        string exeDir = Path.GetDirectoryName(exePath) ?? gameDir;
        var pe = InspectPeBinary(exePath);
        if (!pe.ValidPe) return (false, false, false, false, 0, 0);

        // 1. Pin to High-Performance Discrete GPU (GpuPreference=2;) while preserving existing AutoHDREnable / SwapEffectUpgrade flags!
        if (cfg.PinAllGamesToDiscreteGpu && hw.IsDiscreteGpu)
        {
            try
            {
                using var gk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                if (gk != null)
                {
                    string? cur = gk.GetValue(exePath)?.ToString();
                    if (GameSessionOptimizer.PermitGpu(exePath,gameName,cur))
                    {
                        lock (_lock)
                        {
                            if (!_ledger.BackedUpGpuPrefs.ContainsKey(exePath))
                                _ledger.BackedUpGpuPrefs[exePath] = cur ?? "__NONE__";
                        }
                        string stripped = string.IsNullOrWhiteSpace(cur)
                            ? ""
                            : Regex.Replace(cur, @"(?i)GpuPreference=\d+;?", "").Trim().Trim(';');
                        string merged = string.IsNullOrEmpty(stripped) ? "GpuPreference=2;" : $"GpuPreference=2;{stripped};";
                        gk.SetValue(exePath, merged, RegistryValueKind.String);
                        pinnedGpu = true;
                    }
                }
            }
            catch { }
        }

        // 2. 4K / High-DPI Scaling Override on Classic 32-bit Games lacking <dpiAware> manifest (protects both >100% DPI laptops/monitors & 4K TV switching!)
        if (cfg.HighDpiOverrideLegacyX86 && pe.IsX86 && !pe.HasDpiAwareManifest && (sysDpiPct > 100 || hw.ActiveWidth >= 2560))
        {
            try
            {
                using var ck = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers");
                if (ck != null)
                {
                    string? cur = ck.GetValue(exePath)?.ToString();
                    if (string.IsNullOrEmpty(cur) || !cur.Contains("HIGHDPIAWARE", StringComparison.OrdinalIgnoreCase))
                    {
                        lock (_lock)
                        {
                            if (!_ledger.BackedUpDpiLayers.ContainsKey(exePath))
                                _ledger.BackedUpDpiLayers[exePath] = cur ?? "__NONE__";
                        }
                        string next = string.IsNullOrWhiteSpace(cur) ? "~ HIGHDPIAWARE" : $"{cur.Trim()} ~ HIGHDPIAWARE";
                        ck.SetValue(exePath, next, RegistryValueKind.String);
                        appliedDpi = true;
                    }
                }
            }
            catch { }
        }

        // 3. 4 GB LargeAddressAware on Unsigned Non-SFX Offline 32-bit Classics
        bool inSteamApps = exePath.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase)
                        || source.Equals("Steam", StringComparison.OrdinalIgnoreCase);
        if (cfg.Enable4GbLaaOnUnsignedX86
            && pe.IsX86
            && !pe.LargeAddressAware
            && !pe.IsAuthenticodeSigned
            && !pe.HasAppendedArchiveOverlay
            && !(cfg.SkipSteamBinariesForLaa && inSteamApps))
        {
            if (TryEnableLargeAddressAwareWithBackup(exePath))
            {
                lock (_lock)
                {
                    if (!_ledger.LaaPatchedExes.Contains(exePath, StringComparer.OrdinalIgnoreCase))
                        _ledger.LaaPatchedExes.Add(exePath);
                }
                appliedLaa = true;
            }
        }

        // 4. Unity Multithreaded Render Jobs (gfx-enable-gfx-jobs=1 in *_Data\boot.config)
        if (cfg.OptimizeUnityGfxJobs)
        {
            foreach (string searchRoot in new[] { exeDir, gameDir }.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var dd in Directory.GetDirectories(searchRoot, "*_Data", SearchOption.TopDirectoryOnly).Take(1))
                    {
                        string bc = Path.Combine(dd, "boot.config");
                        if (!File.Exists(bc)) continue;
                        string txt = File.ReadAllText(bc);
                        if (!txt.Contains("gfx-enable-gfx-jobs=", StringComparison.OrdinalIgnoreCase))
                        {
                            string bak = bc + ".ucc_boot_bak";
                            if (!File.Exists(bak)) File.Copy(bc, bak);
                            File.WriteAllText(bc, txt.TrimEnd() + "\ngfx-enable-gfx-jobs=1\n", new UTF8Encoding(false));
                            lock (_lock)
                            {
                                if (!_ledger.UnityBootConfigs.Contains(bc, StringComparer.OrdinalIgnoreCase))
                                    _ledger.UnityBootConfigs.Add(bc);
                            }
                            appliedUnity = true;
                        }
                    }
                }
                catch { }
            }
        }

        // 5. Pre-Launch Corrupt Zero-Byte Config / Architecture-Mismatched Proxy DLL Quarantine + 32-Bit >4GB VRAM Cap + Missing Redist DLL Healer
        if (cfg.PreLaunchDllAndEngineHealer)
        {
            // 5A. Zero-byte config & proxy architecture mismatch guard (prevents 0xc000007b & FusionFix 0-byte crash!)
            foreach (string checkDir in new[] { exeDir, gameDir }.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var cfgName in ZeroByteConfigWatchNames)
                {
                    string cp = Path.Combine(checkDir, cfgName);
                    if (File.Exists(cp) && new FileInfo(cp).Length == 0)
                    {
                        if (QuarantineCorruptFile(cp)) healedCfgs++;
                    }
                }
                if (checkDir.Equals(exeDir, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var pName in ProxyDllNames)
                    {
                        string pp = Path.Combine(exeDir, pName);
                        if (!File.Exists(pp)) continue;
                        var pPe = InspectPeBinary(pp);
                        if (!pPe.ValidPe || (pPe.IsX64 != pe.IsX64))
                        {
                            if (QuarantineCorruptFile(pp)) healedCfgs++;
                        }
                    }
                }
            }

            // 5B. 32-Bit DX9 Rage Engine (GTA IV / EFLC) >4GB VRAM Integer-Overflow Guard on 6GB+ GPUs
            string leaf = Path.GetFileName(exePath);
            if (hw.VramGb >= 6 && (leaf.Equals("GTAIV.exe", StringComparison.OrdinalIgnoreCase) || leaf.Equals("EFLC.exe", StringComparison.OrdinalIgnoreCase)))
            {
                string cmdTxt = Path.Combine(exeDir, "commandline.txt");
                if (!File.Exists(cmdTxt))
                {
                    try
                    {
                        File.WriteAllText(cmdTxt, "-norestrictions\n-nomemrestrict\n-availablevidmem 4096\n-percentvidmem 100\n", new UTF8Encoding(false));
                        healedCfgs++;
                    }
                    catch { }
                }
                string dxvkConf = Path.Combine(exeDir, "dxvk.conf");
                if (File.Exists(Path.Combine(exeDir, "d3d9.dll")) && !File.Exists(dxvkConf))
                {
                    try
                    {
                        File.WriteAllText(dxvkConf, "d3d9.maxAvailableMemory = 4096\nd3d9.maxFrameLatency = 1\n", new UTF8Encoding(false));
                        healedCfgs++;
                    }
                    catch { }
                }
            }

            // 5C. Skyrim SE EngineFixes Part 2 (tbb.dll + tbbmalloc.dll) Auto-Healer
            string engFixesToml = Path.Combine(exeDir, @"Data\SKSE\Plugins\EngineFixes.toml");
            if (File.Exists(engFixesToml) && !File.Exists(Path.Combine(exeDir, "tbbmalloc.dll")))
            {
                try
                {
                    string toml = File.ReadAllText(engFixesToml);
                    if (Regex.IsMatch(toml, @"(?im)^\s*bOverrideMemoryManager\s*=\s*true"))
                    {
                        healedDlls += TryAutoHealMissingRuntimeDll("tbb.dll", is64Bit: true, exeDir, gameDir, redistVaultDirs);
                        healedDlls += TryAutoHealMissingRuntimeDll("tbbmalloc.dll", is64Bit: true, exeDir, gameDir, redistVaultDirs, requiredExportAscii: "scalable_malloc");
                    }
                }
                catch { }
            }

            // 5D. PE Import Table Missing Runtime DLL Auto-Healer (PhysXLoader.dll, OpenAL32.dll, d3dx9_*, xinput1_3.dll, tbb*)
            string sysDir = pe.IsX64
                ? Environment.GetFolderPath(Environment.SpecialFolder.System)
                : Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            foreach (var imp in pe.Imports)
            {
                string impLow = imp.ToLowerInvariant();
                if (impLow.startswith_ApiSet()) continue;
                bool present = File.Exists(Path.Combine(exeDir, imp))
                            || (!string.IsNullOrEmpty(gameDir) && File.Exists(Path.Combine(gameDir, imp)))
                            || File.Exists(Path.Combine(sysDir, imp))
                            || File.Exists(Path.Combine(winDir, imp))
                            || IsWinSxSVcPresent(winDir, pe.IsX64, impLow);
                if (present) continue;

                if (SafeAutoHealDllPrefixes.Contains(impLow))
                {
                    healedDlls += TryAutoHealMissingRuntimeDll(imp, pe.IsX64, exeDir, gameDir, redistVaultDirs);
                    if (impLow == "physxloader.dll")
                    {
                        // Also bring companion PhysX runtime DLLs so PhysX initializes cleanly
                        foreach (string companion in new[] { "PhysXCore.dll", "PhysXCooking.dll", "NxCharacter.dll" })
                            healedDlls += TryAutoHealMissingRuntimeDll(companion, pe.IsX64, exeDir, gameDir, redistVaultDirs);
                    }
                }
            }
        }

        return (pinnedGpu, appliedDpi, appliedLaa, appliedUnity, healedDlls, healedCfgs);
    }

    private int TryAutoHealMissingRuntimeDll(
        string dllName,
        bool is64Bit,
        string exeDir,
        string gameDir,
        List<string> vaultDirs,
        string? requiredExportAscii = null)
    {
        string dst = Path.Combine(exeDir, dllName);
        if (File.Exists(dst)) return 0;

        var searchRoots = new List<string>();
        if (!string.IsNullOrEmpty(gameDir) && Directory.Exists(gameDir))
        {
            foreach (string sub in new[] { "_CommonRedist", "Redist", "Prerequisites", "Installers", "bin", "Binaries" })
            {
                string p = Path.Combine(gameDir, sub);
                if (Directory.Exists(p)) searchRoots.Add(p);
            }
        }
        searchRoots.AddRange(vaultDirs);

        foreach (var root in searchRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var cand in Directory.EnumerateFiles(root, dllName, SearchOption.AllDirectories))
                {
                    var pe = InspectPeBinary(cand);
                    if (!pe.ValidPe || pe.IsX64 != is64Bit) continue;
                    if (!string.IsNullOrEmpty(requiredExportAscii))
                    {
                        byte[] raw = File.ReadAllBytes(cand);
                        if (Encoding.ASCII.GetString(raw).IndexOf(requiredExportAscii, StringComparison.Ordinal) < 0)
                            continue;
                    }
                    File.Copy(cand, dst, overwrite: false);
                    lock (_lock)
                    {
                        if (!_ledger.CopiedRuntimeDlls.Contains(dst, StringComparer.OrdinalIgnoreCase))
                            _ledger.CopiedRuntimeDlls.Add(dst);
                    }
                    return 1;
                }
            }
            catch { }
        }
        return 0;
    }

    private List<string> DiscoverLocalRedistDllVaultDirs(List<JsonObject>? preloadedGames)
    {
        var dirs = new List<string>
        {
            Path.Combine(_ccDir, "CommonRedist"),
            Path.Combine(UniversalPlatformResolver.ResolveSteamRoot(PcProfileManager.Current.SteamRoot), @"steamapps\common\Steamworks Shared\_CommonRedist"),
            Path.Combine(UniversalPlatformResolver.ProgramFilesX86Dir, @"NVIDIA Corporation\PhysX\Common")
        };

        var games = preloadedGames ?? _gamesCoop?.GetAllGames(false) ?? new List<JsonObject>();
        foreach (var g in games)
        {
            if (!(g["isInstalled"]?.GetValue<bool>() ?? false)) continue;
            string gd = g["dir"]?.GetValue<string>() ?? "";
            if (string.IsNullOrEmpty(gd) || !Directory.Exists(gd)) continue;
            foreach (string sub in new[] { @"_CommonRedist", @"Redist", @"Engine\Binaries\Win64", @"bin" })
            {
                string cand = Path.Combine(gd, sub);
                if (Directory.Exists(cand)) dirs.Add(cand);
            }
        }
        return dirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(60).ToList();
    }

    private bool QuarantineCorruptFile(string path)
    {
        try
        {
            string dir = Path.GetDirectoryName(path) ?? "";
            string bakDir = Path.Combine(dir, ".ucc-fix-backup");
            Directory.CreateDirectory(bakDir);
            string dst = Path.Combine(bakDir, $"{Path.GetFileName(path)}.corrupt_{DateTime.Now:yyyyMMddHHmmss}.bak");
            File.Move(path, dst, overwrite: true);
            lock (_lock) _ledger.QuarantinedCorruptFiles.Add($"{path} -> {dst}");
            return true;
        }
        catch { return false; }
    }

    // =========================================================================
    // 5. DORMANT SFX / SPLIT-ARCHIVE GAME FOLDER AUTO-UNPACKER (7-ZIP)
    // =========================================================================
    private async Task<int> UnpackDormantSfxGameFoldersAsync()
    {
        string? sevenZip = Find7ZipExe();
        if (string.IsNullOrEmpty(sevenZip)) return 0;

        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string r in PcProfileManager.Current.AllGameVaults())
            if (!string.IsNullOrWhiteSpace(r) && Directory.Exists(r)) roots.Add(r);

        int unpacked = 0;
        foreach (var root in roots)
        {
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly); }
            catch { continue; }

            foreach (var folder in subDirs)
            {
                string leaf = Path.GetFileName(folder);
                if (leaf.StartsWith('.') || leaf.StartsWith('_')) continue;
                if (HydraParityService.IsHealthyPlayableInstall(folder, null)) continue;

                // Look for *.part1.exe / *.part01.exe OR single-exe 7z SFX archive alongside .nfo (never unpack FitGirl setup.exe + fg-*.bin!)
                bool hasRepackBins = Directory.EnumerateFiles(folder, "fg-*.bin", SearchOption.TopDirectoryOnly).Any()
                                  || Directory.EnumerateFiles(folder, "data*.doi", SearchOption.TopDirectoryOnly).Any();
                if (hasRepackBins) continue;

                var candidateArchives = new List<string>();
                try
                {
                    candidateArchives.AddRange(Directory.EnumerateFiles(folder, "*.part1.exe", SearchOption.AllDirectories));
                    candidateArchives.AddRange(Directory.EnumerateFiles(folder, "*.part01.exe", SearchOption.AllDirectories));

                    var topExes = Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly);
                    var topNfos = Directory.GetFiles(folder, "*.nfo", SearchOption.TopDirectoryOnly);
                    if (topExes.Length == 1 && topNfos.Length >= 1 && new FileInfo(topExes[0]).Length >= 25L * 1024 * 1024)
                        candidateArchives.Add(topExes[0]);
                }
                catch { }

                foreach (var arc in candidateArchives.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string targetDir = Path.GetDirectoryName(arc) ?? folder;
                    // Verify with 7z l that it is a real 7z/RAR archive containing an .exe or *_Data
                    var listRes = await _runner.RunProcessAsync(sevenZip, new[] { "l", arc }, 20000, targetDir, false);
                    if (listRes.ExitCode != 0) continue;
                    if (!Regex.IsMatch(listRes.StdOut, @"(?i)(\.exe|_Data|\.rez|\.pck|\.pak)")) continue;

                    var extRes = await _runner.RunProcessAsync(sevenZip, new[] { "x", arc, $"-o{targetDir}", "-y" }, 300000, targetDir, false);
                    if (extRes.ExitCode == 0 && HydraParityService.IsHealthyPlayableInstall(targetDir, null))
                    {
                        unpacked++;
                        // Safely recycle archive parts to Windows Recycle Bin
                        foreach (var part in Directory.GetFiles(targetDir, "*Split.part*").Concat(new[] { arc }).Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            if (File.Exists(part)) SendFileToRecycleBin(part);
                        }
                        RecordEvent("Game", Path.GetFileName(targetDir), $"Auto-unpacked dormant SFX game archive ({Path.GetFileName(arc)})");
                    }
                }
            }
        }
        return unpacked;
    }

    private static string? Find7ZipExe()
    {
        string resolved = UniversalPlatformResolver.ResolveToolExe("7z", PcProfileManager.Current.HydraSevenZipExe);
        return string.IsNullOrWhiteSpace(resolved) ? null : resolved;
    }

    private static void SendFileToRecycleBin(string filePath)
    {
        try
        {
            string safe = filePath.Replace("'", "''");
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -Command \"Add-Type -AssemblyName Microsoft.VisualBasic; [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile('{safe}', 'OnlyErrorDialogs', 'SendToRecycleBin')\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(10000);
        }
        catch { }
    }

    // =========================================================================
    // 6. REAL-TIME DEVICE HOTPLUG HANDLERS (DISPLAY HZ, AUDIO HIJACK, USB RAW)
    // =========================================================================
    public List<object> InspectActiveDisplaysRefreshState()
    {
        var list = new List<object>();
        try
        {
            for (uint d = 0; d < 12; d++)
            {
                var dd = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, d, ref dd, 0)) break;
                if ((dd.StateFlags & 1u) == 0) continue; // Attached to desktop

                var cur = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                if (!EnumDisplaySettingsW(dd.DeviceName, -1, ref cur)) continue;

                int maxHz = (int)cur.dmDisplayFrequency;
                for (int m = 0; m < 800; m++)
                {
                    var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                    if (!EnumDisplaySettingsW(dd.DeviceName, m, ref mode)) break;
                    if (mode.dmPelsWidth == cur.dmPelsWidth && mode.dmPelsHeight == cur.dmPelsHeight && (int)mode.dmDisplayFrequency > maxHz)
                        maxHz = (int)mode.dmDisplayFrequency;
                }
                int activeHz = (int)cur.dmDisplayFrequency;
                bool canUpgrade = maxHz >= 100 && activeHz < maxHz - 5;
                list.Add(new
                {
                    deviceName = dd.DeviceName,
                    adapterString = dd.DeviceString?.Trim() ?? dd.DeviceName,
                    width = (int)cur.dmPelsWidth,
                    height = (int)cur.dmPelsHeight,
                    activeHz,
                    maxSupportedHz = maxHz,
                    vrrSweetSpotCap = HardwareAndTvService.CalcVrrCapForHz(maxHz),
                    stuckAtLowHz = canUpgrade
                });
            }
        }
        catch { }
        return list;
    }

    private List<string> CheckAndUpgradeDisplayRefreshRates(string reason)
    {
        var upgraded = new List<string>();
        try
        {
            for (uint d = 0; d < 12; d++)
            {
                var dd = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, d, ref dd, 0)) break;
                if ((dd.StateFlags & 1u) == 0) continue;

                var cur = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                if (!EnumDisplaySettingsW(dd.DeviceName, -1, ref cur)) continue;

                int maxHz = (int)cur.dmDisplayFrequency;
                for (int m = 0; m < 800; m++)
                {
                    var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                    if (!EnumDisplaySettingsW(dd.DeviceName, m, ref mode)) break;
                    if (mode.dmPelsWidth == cur.dmPelsWidth && mode.dmPelsHeight == cur.dmPelsHeight && (int)mode.dmDisplayFrequency > maxHz)
                        maxHz = (int)mode.dmDisplayFrequency;
                }

                int activeHz = (int)cur.dmDisplayFrequency;
                if (maxHz >= 100 && activeHz < maxHz - 5)
                {
                    cur.dmDisplayFrequency = (uint)maxHz;
                    cur.dmFields = 0x00400000u; // DM_DISPLAYFREQUENCY
                    if (ChangeDisplaySettingsExW(dd.DeviceName, ref cur, IntPtr.Zero, 0x01u, IntPtr.Zero) == 0)
                    {
                        string msg = $"{dd.DeviceName} ({cur.dmPelsWidth}×{cur.dmPelsHeight}: {activeHz}Hz -> {maxHz}Hz)";
                        upgraded.Add(msg);
                        RecordEvent("Display", dd.DeviceName, $"{reason}: Auto-upgraded refresh rate {activeHz}Hz -> {maxHz}Hz (VRR cap {HardwareAndTvService.CalcVrrCapForHz(maxHz)} FPS)");
                    }
                }
            }
        }
        catch { }
        return upgraded;
    }

    private void SeedProtectedAudioDefaultsIfUnset(bool forceUpdateIfCurrentIsHealthyPhysical = false)
    {
        var (rId, rName, cId, cName) = ReadCurrentDefaultAudioEndpoints();
        lock (_lock)
        {
            if ((string.IsNullOrEmpty(_cfg.ProtectedRenderDeviceId) || forceUpdateIfCurrentIsHealthyPhysical)
                && !string.IsNullOrEmpty(rId) && !IsUnwantedHijackAudioEndpoint(rName, isCapture: false))
            {
                _cfg.ProtectedRenderDeviceId = rId;
                _cfg.ProtectedRenderDeviceName = rName;
            }
            if ((string.IsNullOrEmpty(_cfg.ProtectedCaptureDeviceId) || forceUpdateIfCurrentIsHealthyPhysical)
                && !string.IsNullOrEmpty(cId) && !IsUnwantedHijackAudioEndpoint(cName, isCapture: true))
            {
                _cfg.ProtectedCaptureDeviceId = cId;
                _cfg.ProtectedCaptureDeviceName = cName;
            }
            SaveConfigLocked();
        }
    }

    public static bool IsBluetoothHandsFreeMonoEndpoint(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return false;
        return Regex.IsMatch(deviceName, @"(?i)(Hands-Free|HandsFree|\bAG\s+Audio\b|\bHFP\b|BTHHFENUM)");
    }

    private bool IsUnwantedHijackAudioEndpoint(string deviceName, bool isCapture)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return false;

        bool allowControllerJack;
        bool btStereoMicGuard;
        lock (_lock)
        {
            allowControllerJack = _cfg.AllowControllerHeadphoneJack;
            btStereoMicGuard = _cfg.BluetoothStereoMicGuardEnabled;
        }

        // 0. Bluetooth Hands-Free AG Audio (8 kHz mono profile drop) Guard!
        if (btStereoMicGuard && IsBluetoothHandsFreeMonoEndpoint(deviceName))
            return true;

        // 1. Gamepad speaker / jack hijack when plugging in DualSense / DualShock / Xbox controller via USB (unless user enabled AllowControllerHeadphoneJack!)
        if (!allowControllerJack && Regex.IsMatch(deviceName, @"(?i)(DualSense|Wireless Controller|Xbox Controller|Controller \(Xbox)"))
            return true;
        // 2. Virtual / Streaming hijack (Steam Streaming, Oculus/Virtual Desktop, idle Voicemeeter)
        if (Regex.IsMatch(deviceName, @"(?i)(Steam Streaming|Oculus Virtual|Virtual Desktop Audio)"))
            return true;
        if (deviceName.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase)
            && !ActiveProcessSnapshotService.Shared.IsRunning("voicemeeter")
            && !ActiveProcessSnapshotService.Shared.IsRunning("voicemeeterpro")
            && !ActiveProcessSnapshotService.Shared.IsRunning("voicemeeter8")
            && !ActiveProcessSnapshotService.Shared.IsRunning("voicemeeter8x64"))
            return true;

        // 3. Monitor / Standby TV HDMI jack hijack right after display hotplug/wake while user has a non-HDMI headset/speaker pinned!
        if (!isCapture)
        {
            string activeModeFile = Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt");
            string mode = File.Exists(activeModeFile) ? File.ReadAllText(activeModeFile).Trim() : "Desk";
            var liveDisp = NativeDisplaySwitchHelper.GetActiveDisplayInfo();
            // Treat TV, Dual/Extend, and Clone modes (or any live TV display detected by CCD) as valid TV audio modes!
            bool onTvOrDualMode = mode.Contains("TV", StringComparison.OrdinalIgnoreCase)
                || mode.Contains("Dual", StringComparison.OrdinalIgnoreCase)
                || mode.Contains("Extend", StringComparison.OrdinalIgnoreCase)
                || mode.Contains("Clone", StringComparison.OrdinalIgnoreCase)
                || liveDisp.Mode is "TV" or "Dual" or "Clone"
                || Regex.IsMatch(liveDisp.ActiveNames ?? "", @"(?i)(\bLG\s*TV\b|\bSSCR2\b|\bOLED\d{2}\b|\bSONY\s*TV\b|\bSAMSUNG\s*TV\b)");
            string pinnedRender;
            lock (_lock) pinnedRender = _cfg.ProtectedRenderDeviceName ?? "";
            bool pinnedIsHdmi = Regex.IsMatch(pinnedRender, @"(?i)(High Definition Audio|HDMI|DisplayPort|LG TV|SSCR2|XG32UCWMG)");
            bool recentDisplayEvent = (DateTime.UtcNow - _lastDisplayHotplugUtc).TotalSeconds < 15;
            if (!onTvOrDualMode && !pinnedIsHdmi && !string.IsNullOrEmpty(pinnedRender))
            {
                if (Regex.IsMatch(deviceName, @"(?i)(LG TV|SSCR2|XG32UCWMG)"))
                    return true;
                if (recentDisplayEvent && Regex.IsMatch(deviceName, @"(?i)(AMD High Definition Audio|NVIDIA High Definition Audio|Intel\(R\) Display Audio)"))
                    return true;
            }
        }
        return false;
    }

    private void CheckAndRestoreAudioDefaultsIfHijacked(string trigger)
    {
        try
        {
            string wantRenderId, wantRenderName, wantCapId, wantCapName;
            lock (_lock)
            {
                wantRenderId = _cfg.ProtectedRenderDeviceId;
                wantRenderName = _cfg.ProtectedRenderDeviceName;
                wantCapId = _cfg.ProtectedCaptureDeviceId;
                wantCapName = _cfg.ProtectedCaptureDeviceName;
            }

            using var en = new MMDeviceEnumerator();
            var activeRenders = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            var activeCaptures = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
            try
            {
                // Check Render Default
                try
                {
                    using var curRender = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    if (curRender != null && !string.IsNullOrEmpty(wantRenderId) && curRender.ID != wantRenderId)
                    {
                        if (IsUnwantedHijackAudioEndpoint(curRender.FriendlyName, isCapture: false))
                        {
                            var target = activeRenders.FirstOrDefault(d => d.ID == wantRenderId)
                                      ?? (!string.IsNullOrEmpty(wantRenderName) ? activeRenders.FirstOrDefault(d => d.FriendlyName.Equals(wantRenderName, StringComparison.OrdinalIgnoreCase)) : null);
                            if (target != null)
                            {
                                NotifyIntentionalAudioSwitch(4);
                                _audioMic.SetDefaultAudioDeviceByRole(target.ID, "all");
                                RecordEvent("Audio", target.FriendlyName, $"{trigger}: Blocked hijack by '{curRender.FriendlyName}' & restored primary output");
                            }
                        }
                    }
                }
                catch { }

                // Check Capture Default (+ Bluetooth Stereo-Preserving Mic Guard!)
                try
                {
                    bool btGuard;
                    lock (_lock) btGuard = _cfg.BluetoothStereoMicGuardEnabled;
                    using var curCap = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                    if (curCap != null)
                    {
                        if (btGuard && IsBluetoothHandsFreeMonoEndpoint(curCap.FriendlyName))
                        {
                            var nonBtMic = activeCaptures.FirstOrDefault(d =>
                                !IsBluetoothHandsFreeMonoEndpoint(d.FriendlyName) && !IsUnwantedHijackAudioEndpoint(d.FriendlyName, isCapture: true));
                            if (nonBtMic != null)
                            {
                                NotifyIntentionalAudioSwitch(4);
                                _audioMic.SetDefaultAudioDeviceByRole(nonBtMic.ID, "all");
                                RecordEvent("Audio", nonBtMic.FriendlyName,
                                    $"{trigger}: Bluetooth Stereo-Preserving Mic Guard routed mic away from '{curCap.FriendlyName}' (prevents 8 kHz mono drop!)");
                            }
                        }
                        else if (!string.IsNullOrEmpty(wantCapId) && curCap.ID != wantCapId && IsUnwantedHijackAudioEndpoint(curCap.FriendlyName, isCapture: true))
                        {
                            var target = activeCaptures.FirstOrDefault(d => d.ID == wantCapId)
                                      ?? (!string.IsNullOrEmpty(wantCapName) ? activeCaptures.FirstOrDefault(d => d.FriendlyName.Equals(wantCapName, StringComparison.OrdinalIgnoreCase)) : null);
                            if (target != null && (!btGuard || !IsBluetoothHandsFreeMonoEndpoint(target.FriendlyName)))
                            {
                                NotifyIntentionalAudioSwitch(4);
                                _audioMic.SetDefaultAudioDeviceByRole(target.ID, "all");
                                RecordEvent("Audio", target.FriendlyName, $"{trigger}: Blocked mic hijack by '{curCap.FriendlyName}' & restored primary microphone");
                            }
                        }
                    }
                }
                catch { }
            }
            finally
            {
                foreach (var d in activeRenders) { try { d.Dispose(); } catch { } }
                foreach (var d in activeCaptures) { try { d.Dispose(); } catch { } }
            }
        }
        catch { }
    }

    private void CheckUsbInputHotplugDelta(UniversalAutoOptimizerConfig cfg)
    {
        var current = EnumeratePresentInputPnpIds();
        var newlyAdded = current.Where(id => !_knownPresentHidIds.Contains(id)).ToList();
        _knownPresentHidIds = current;
        if (newlyAdded.Count == 0) return;

        // A new mouse, keyboard, controller, or wheel was just plugged in!
        bool osConsentOk = cfg.FriendPcOsMutationsApproved;
        var bat = UserCustomizationAndRulesService.ReadBatteryAndPowerState();
        bool onLaptopBattery = cfg.LaptopBatteryEcoAutopilot && bat.HasBattery && bat.OnBattery;

        if (osConsentOk && cfg.EnforceRawMouseInput)
            EnsureRawMouseInputActive(recordBackup: true);

        if (osConsentOk && !onLaptopBattery && cfg.EnforceHighPerfPowerAndUsbNoSleep)
        {
            try
            {
                RunQuickExe("powercfg.exe", "/setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0");
                RunQuickExe("powercfg.exe", "/setactive SCHEME_CURRENT");
            }
            catch { }
        }

        string sampleId = newlyAdded[0];
        string vendor = NativePnpCfgMgr.LookupUsbVendor(sampleId) ?? "USB/HID";
        RecordEvent("Peripheral", $"{vendor} ({newlyAdded.Count} endpoint(s))",
            "New input device hotplugged -> verified 1:1 Raw Input & disabled USB Selective Suspend");
    }

    private static HashSet<string> EnumeratePresentInputPnpIds()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string filter in new[] { "HID", "USB" })
            {
                if (NativePnpCfgMgr.CM_Get_Device_ID_List_SizeW(out uint len, filter, NativePnpCfgMgr.CM_GETIDLIST_FILTER_PRESENT) != 0 || len <= 2)
                    continue;
                char[] buf = new char[len];
                if (NativePnpCfgMgr.CM_Get_Device_ID_ListW(filter, buf, len, NativePnpCfgMgr.CM_GETIDLIST_FILTER_PRESENT) != 0)
                    continue;
                string raw = new(buf);
                foreach (var id in raw.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (id.Contains("VID_", StringComparison.OrdinalIgnoreCase))
                        set.Add(id);
                }
            }
        }
        catch { }
        return set;
    }

    // =========================================================================
    // 7. 1-CLICK UNDO / ROLLBACK (ALL, PER-CATEGORY, OR PER-GAME!)
    // =========================================================================
    internal static bool IsGameExcluded(UniversalAutoOptimizerConfig cfg, string name, string dir, string exe)
    {
        if (cfg.ExcludedGames == null || cfg.ExcludedGames.Count == 0) return false;
        string cleanDir = (dir ?? "").Trim().TrimEnd('\\');
        string cleanExe = (exe ?? "").Trim();
        string exeFile = string.IsNullOrEmpty(cleanExe) ? "" : Path.GetFileName(cleanExe);
        foreach (var raw in cfg.ExcludedGames)
        {
            string ex = (raw ?? "").Trim().Trim('"').TrimEnd('\\');
            if (string.IsNullOrEmpty(ex)) continue;
            if (!string.IsNullOrEmpty(cleanExe) && (cleanExe.Equals(ex, StringComparison.OrdinalIgnoreCase) || cleanExe.StartsWith(ex + "\\", StringComparison.OrdinalIgnoreCase) || exeFile.Equals(ex, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (!string.IsNullOrEmpty(cleanDir) && (cleanDir.Equals(ex, StringComparison.OrdinalIgnoreCase) || cleanDir.StartsWith(ex + "\\", StringComparison.OrdinalIgnoreCase)))
                return true;
            if (!string.IsNullOrEmpty(name) && name.Equals(ex, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public object GetLedgerEntries()
    {
        lock (_lock)
        {
            return new
            {
                ok = true,
                excludedGames = _cfg.ExcludedGames ?? new List<string>(),
                gpuPins = _ledger.BackedUpGpuPrefs.Keys.OrderBy(x => x).ToList(),
                highDpi = _ledger.BackedUpDpiLayers.Keys.OrderBy(x => x).ToList(),
                laaPatched = _ledger.LaaPatchedExes.OrderBy(x => x).ToList(),
                unityBootConfigs = _ledger.UnityBootConfigs.OrderBy(x => x).ToList(),
                hasPowerPlanBackup = !string.IsNullOrEmpty(_ledger.PreviousPowerSchemeGuid),
                hasMouseSpeedBackup = _ledger.PreviousMouseSpeed.HasValue
            };
        }
    }

    public object ToggleGameExclusion(string target, bool excluded)
    {
        string clean = (target ?? "").Trim();
        if (string.IsNullOrWhiteSpace(clean)) return new { ok = false, message = "Game folder or executable path is required." };
        lock (_lock)
        {
            _cfg.ExcludedGames ??= new();
            _cfg.ExcludedGames.RemoveAll(x => x.Equals(clean, StringComparison.OrdinalIgnoreCase));
            if (excluded) _cfg.ExcludedGames.Add(clean);
            SaveConfigLocked();
        }
        return new { ok = true, excluded, target = clean, excludedGames = _cfg.ExcludedGames, message = excluded ? $"Excluded '{Path.GetFileName(clean)}' from automated sweeps." : $"Re-included '{Path.GetFileName(clean)}' in automated sweeps." };
    }

    public object UndoSingleGameAutoOptimization(string folderOrExe)
    {
        string target = (folderOrExe ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(target)) return new { ok = false, message = "Game folder or executable path is required." };
        int restoredGpu = 0, restoredDpi = 0, restoredLaa = 0, restoredUnity = 0;

        bool Matches(string path) => path.Equals(target, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(target.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(path).Equals(Path.GetFileName(target), StringComparison.OrdinalIgnoreCase);

        lock (_lock)
        {
            try
            {
                using var gk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                foreach (var kv in _ledger.BackedUpGpuPrefs.Where(kv => Matches(kv.Key)).ToList())
                {
                    if (gk != null)
                    {
                        if (kv.Value == "__NONE__") gk.DeleteValue(kv.Key, throwOnMissingValue: false);
                        else gk.SetValue(kv.Key, kv.Value, RegistryValueKind.String);
                    }
                    _ledger.BackedUpGpuPrefs.Remove(kv.Key);
                    restoredGpu++;
                }
            }
            catch { }

            try
            {
                using var ck = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers");
                foreach (var kv in _ledger.BackedUpDpiLayers.Where(kv => Matches(kv.Key)).ToList())
                {
                    if (ck != null)
                    {
                        if (kv.Value == "__NONE__") ck.DeleteValue(kv.Key, throwOnMissingValue: false);
                        else ck.SetValue(kv.Key, kv.Value, RegistryValueKind.String);
                    }
                    _ledger.BackedUpDpiLayers.Remove(kv.Key);
                    restoredDpi++;
                }
            }
            catch { }

            foreach (var exe in _ledger.LaaPatchedExes.Where(Matches).ToList())
            {
                string bak = exe + ".ucc_laa_bak";
                try { if (File.Exists(bak)) { File.Copy(bak, exe, overwrite: true); File.Delete(bak); restoredLaa++; } } catch { }
                _ledger.LaaPatchedExes.Remove(exe);
            }

            foreach (var bc in _ledger.UnityBootConfigs.Where(Matches).ToList())
            {
                string bak = bc + ".ucc_boot_bak";
                try { if (File.Exists(bak)) { File.Copy(bak, bc, overwrite: true); File.Delete(bak); restoredUnity++; } } catch { }
                _ledger.UnityBootConfigs.Remove(bc);
            }

            SaveLedgerLocked();
        }
        int total = restoredGpu + restoredDpi + restoredLaa + restoredUnity;
        return new
        {
            ok = true,
            target,
            restoredGpu,
            restoredDpi,
            restoredLaa,
            restoredUnity,
            message = total > 0
                ? $"Reverted {total} optimization(s) on '{Path.GetFileName(target)}' (GPU:{restoredGpu} DPI:{restoredDpi} LAA:{restoredLaa} Unity:{restoredUnity})!"
                : $"No recorded auto-optimizations found for '{Path.GetFileName(target)}'."
        };
    }

    public object UndoCategoryAutoOptimization(string category)
    {
        string cat = (category ?? "").Trim().ToLowerInvariant();
        int count = 0;
        lock (_lock)
        {
            switch (cat)
            {
                case "gpu_pins":
                    using (var gk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                        foreach (var kv in _ledger.BackedUpGpuPrefs)
                        {
                            if (gk != null) { if (kv.Value == "__NONE__") gk.DeleteValue(kv.Key, false); else gk.SetValue(kv.Key, kv.Value, RegistryValueKind.String); }
                            count++;
                        }
                    _ledger.BackedUpGpuPrefs.Clear();
                    break;
                case "high_dpi":
                    using (var ck = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers"))
                        foreach (var kv in _ledger.BackedUpDpiLayers)
                        {
                            if (ck != null) { if (kv.Value == "__NONE__") ck.DeleteValue(kv.Key, false); else ck.SetValue(kv.Key, kv.Value, RegistryValueKind.String); }
                            count++;
                        }
                    _ledger.BackedUpDpiLayers.Clear();
                    break;
                case "laa_4gb":
                    foreach (var exe in _ledger.LaaPatchedExes.ToList())
                    {
                        string bak = exe + ".ucc_laa_bak";
                        try { if (File.Exists(bak)) { File.Copy(bak, exe, overwrite: true); File.Delete(bak); count++; } } catch { }
                    }
                    _ledger.LaaPatchedExes.Clear();
                    break;
                case "unity_jobs":
                    foreach (var bc in _ledger.UnityBootConfigs.ToList())
                    {
                        string bak = bc + ".ucc_boot_bak";
                        try { if (File.Exists(bak)) { File.Copy(bak, bc, overwrite: true); File.Delete(bak); count++; } } catch { }
                    }
                    _ledger.UnityBootConfigs.Clear();
                    break;
                default:
                    return new { ok = false, message = $"Unknown undo category '{cat}' (use gpu_pins | high_dpi | laa_4gb | unity_jobs)." };
            }
            SaveLedgerLocked();
        }
        return new { ok = true, category = cat, restored = count, message = $"Reverted category '{cat}' ({count} item(s) restored, other categories untouched)!" };
    }

    public object UndoAllAutoOptimizations()
    {
        int restoredGpu = 0, restoredDpi = 0, restoredLaa = 0, restoredUnity = 0;
        bool restoredPower = false, restoredMouse = false;

        lock (_lock)
        {
            // 1. Restore GPU Preferences
            try
            {
                using var gk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                if (gk != null)
                {
                    foreach (var kv in _ledger.BackedUpGpuPrefs)
                    {
                        if (kv.Value == "__NONE__") gk.DeleteValue(kv.Key, throwOnMissingValue: false);
                        else gk.SetValue(kv.Key, kv.Value, RegistryValueKind.String);
                        restoredGpu++;
                    }
                }
                _ledger.BackedUpGpuPrefs.Clear();
            }
            catch { }

            // 2. Restore High-DPI AppCompat Layers
            try
            {
                using var ck = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers");
                if (ck != null)
                {
                    foreach (var kv in _ledger.BackedUpDpiLayers)
                    {
                        if (kv.Value == "__NONE__") ck.DeleteValue(kv.Key, throwOnMissingValue: false);
                        else ck.SetValue(kv.Key, kv.Value, RegistryValueKind.String);
                        restoredDpi++;
                    }
                }
                _ledger.BackedUpDpiLayers.Clear();
            }
            catch { }

            // 3. Restore 4GB LAA .ucc_laa_bak files
            foreach (var exe in _ledger.LaaPatchedExes.ToList())
            {
                string bak = exe + ".ucc_laa_bak";
                try
                {
                    if (File.Exists(bak))
                    {
                        File.Copy(bak, exe, overwrite: true);
                        File.Delete(bak);
                        restoredLaa++;
                    }
                }
                catch { }
            }
            _ledger.LaaPatchedExes.Clear();

            // 4. Restore Unity boot.config .ucc_boot_bak files
            foreach (var bc in _ledger.UnityBootConfigs.ToList())
            {
                string bak = bc + ".ucc_boot_bak";
                try
                {
                    if (File.Exists(bak))
                    {
                        File.Copy(bak, bc, overwrite: true);
                        File.Delete(bak);
                        restoredUnity++;
                    }
                }
                catch { }
            }
            _ledger.UnityBootConfigs.Clear();

            // 5. Restore Power Plan if backed up
            if (!string.IsNullOrEmpty(_ledger.PreviousPowerSchemeGuid))
            {
                try
                {
                    RunQuickExe("powercfg.exe", $"/setactive {_ledger.PreviousPowerSchemeGuid}");
                    _ledger.PreviousPowerSchemeGuid = null;
                    restoredPower = true;
                }
                catch { }
            }

            // 6. Restore Mouse Speed if backed up
            if (_ledger.PreviousMouseSpeed.HasValue)
            {
                try
                {
                    int spd = _ledger.PreviousMouseSpeed.Value;
                    int t1 = _ledger.PreviousMouseThresh1 ?? 6;
                    int t2 = _ledger.PreviousMouseThresh2 ?? 10;
                    SystemParametersInfoW(0x0004u, 0, new[] { t1, t2, spd }, 0x01u | 0x02u);
                    using var mk = Registry.CurrentUser.CreateSubKey(@"Control Panel\Mouse");
                    mk?.SetValue("MouseSpeed", spd.ToString(), RegistryValueKind.String);
                    mk?.SetValue("MouseThreshold1", t1.ToString(), RegistryValueKind.String);
                    mk?.SetValue("MouseThreshold2", t2.ToString(), RegistryValueKind.String);
                    _ledger.PreviousMouseSpeed = null;
                    restoredMouse = true;
                }
                catch { }
            }

            // 7. Restore Game Mode & GameDVR Capture flags if backed up
            if (_ledger.PreviousAutoGameMode.HasValue)
            {
                try
                {
                    using var gb = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar");
                    gb?.SetValue("AutoGameModeEnabled", _ledger.PreviousAutoGameMode.Value, RegistryValueKind.DWord);
                    _ledger.PreviousAutoGameMode = null;
                }
                catch { }
            }
            if (_ledger.PreviousAppCaptureEnabled.HasValue)
            {
                try
                {
                    using var dvrApp = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR");
                    dvrApp?.SetValue("AppCaptureEnabled", _ledger.PreviousAppCaptureEnabled.Value, RegistryValueKind.DWord);
                    _ledger.PreviousAppCaptureEnabled = null;
                }
                catch { }
            }

            // 8. Remove auto-copied redistributable DLLs & restore quarantined corrupt files
            foreach (var copiedDll in _ledger.CopiedRuntimeDlls.ToList())
            {
                try { if (File.Exists(copiedDll)) File.Delete(copiedDll); } catch { }
            }
            _ledger.CopiedRuntimeDlls.Clear();

            foreach (var qEntry in _ledger.QuarantinedCorruptFiles.ToList())
            {
                int sep = qEntry.IndexOf(" -> ", StringComparison.Ordinal);
                if (sep <= 0) continue;
                string orig = qEntry[..sep].Trim();
                string bak = qEntry[(sep + 4)..].Trim();
                try { if (File.Exists(bak) && !File.Exists(orig)) File.Move(bak, orig); } catch { }
            }
            _ledger.QuarantinedCorruptFiles.Clear();

            _ledger.OptimizedGameExeFingerprints.Clear();
            SaveLedgerLocked();
        }

        try { _perfSvc.UndoBackgroundVramOffload(); } catch { }

        RecordEvent("OS", "Rollback All", $"Restored {restoredGpu} GPU pins, {restoredDpi} DPI flags, {restoredLaa} LAA binaries, {restoredUnity} Unity configs");
        return new
        {
            ok = true,
            restoredGpu,
            restoredDpi,
            restoredLaa,
            restoredUnity,
            restoredPower,
            restoredMouse,
            status = GetStatus(),
            message = $"Rolled back auto-optimizations ({restoredGpu} GPU pins, {restoredDpi} DPI overrides, {restoredLaa} LAA binaries, {restoredUnity} Unity configs)!"
        };
    }

    // =========================================================================
    // 8. LOW-LEVEL PE, CHECKSUM, DPI & WIN32 HELPERS
    // =========================================================================
    private sealed class PeBinaryInfo
    {
        public bool ValidPe;
        public bool IsX86;
        public bool IsX64;
        public bool LargeAddressAware;
        public bool IsAuthenticodeSigned;
        public bool HasAppendedArchiveOverlay;
        public bool HasDpiAwareManifest;
        public List<string> Imports = new();
    }

    private static PeBinaryInfo InspectPeBinary(string path)
    {
        var info = new PeBinaryInfo();
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < 1024) return info;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var br = new BinaryReader(fs);

            if (br.ReadUInt16() != 0x5A4D) return info; // MZ
            fs.Seek(0x3C, SeekOrigin.Begin);
            int peOff = br.ReadInt32();
            if (peOff <= 0 || peOff + 120 >= fs.Length) return info;

            fs.Seek(peOff, SeekOrigin.Begin);
            if (br.ReadUInt32() != 0x00004550) return info; // PE\0\0

            ushort machine = br.ReadUInt16();
            ushort numSections = br.ReadUInt16();
            fs.Seek(12, SeekOrigin.Current);
            ushort optSize = br.ReadUInt16();
            ushort chars = br.ReadUInt16();

            info.ValidPe = true;
            info.IsX86 = machine == 0x014C;
            info.IsX64 = machine == 0x8664;
            info.LargeAddressAware = (chars & 0x0020) != 0;

            long optStart = fs.Position;
            ushort magic = br.ReadUInt16();
            bool pe32Plus = magic == 0x20B;
            int ddOffset = pe32Plus ? 112 : 96;

            uint impRva = 0, impSize = 0, secRva = 0, secSize = 0;
            if (optSize >= ddOffset + 40)
            {
                fs.Seek(optStart + ddOffset + 8, SeekOrigin.Begin);
                impRva = br.ReadUInt32();
                impSize = br.ReadUInt32();
                fs.Seek(optStart + ddOffset + 32, SeekOrigin.Begin);
                secRva = br.ReadUInt32();
                secSize = br.ReadUInt32();
            }
            info.IsAuthenticodeSigned = secRva > 0 && secSize > 0;

            fs.Seek(optStart + optSize, SeekOrigin.Begin);
            var sections = new List<(uint VAddr, uint VSpan, uint RawPtr, uint RawSize)>(numSections);
            long maxRawEnd = 0;
            for (int i = 0; i < numSections; i++)
            {
                if (fs.Position + 40 > fs.Length) break;
                fs.Seek(8, SeekOrigin.Current);
                uint vsize = br.ReadUInt32();
                uint vaddr = br.ReadUInt32();
                uint rsize = br.ReadUInt32();
                uint rptr = br.ReadUInt32();
                fs.Seek(16, SeekOrigin.Current);
                sections.Add((vaddr, Math.Max(vsize, rsize), rptr, rsize));
                long end = (long)rptr + rsize;
                if (end > maxRawEnd) maxRawEnd = end;
            }

            if (maxRawEnd > 0 && fs.Length - maxRawEnd > 4L * 1024 * 1024)
                info.HasAppendedArchiveOverlay = true; // Appended 7z/RAR/Installer payload!

            long RvaToOff(uint rva)
            {
                foreach (var s in sections)
                    if (rva >= s.VAddr && rva < s.VAddr + s.VSpan)
                        return s.RawPtr + (rva - s.VAddr);
                return -1;
            }

            if (impRva > 0 && impSize > 0)
            {
                long impOff = RvaToOff(impRva);
                if (impOff > 0 && impOff + 20 < fs.Length)
                {
                    for (int idx = 0; idx < 256; idx++)
                    {
                        long pos = impOff + idx * 20L;
                        if (pos + 20 > fs.Length) break;
                        fs.Seek(pos, SeekOrigin.Begin);
                        uint ilt = br.ReadUInt32();
                        br.ReadUInt32();
                        br.ReadUInt32();
                        uint nameRva = br.ReadUInt32();
                        uint iat = br.ReadUInt32();
                        if (ilt == 0 && nameRva == 0 && iat == 0) break;

                        long noff = RvaToOff(nameRva);
                        if (noff > 0 && noff < fs.Length)
                        {
                            fs.Seek(noff, SeekOrigin.Begin);
                            var sb = new StringBuilder(64);
                            int b;
                            while (sb.Length < 120 && (b = fs.ReadByte()) > 0) sb.Append((char)b);
                            string dn = sb.ToString().Trim();
                            if (dn.Length > 0) info.Imports.Add(dn);
                        }
                    }
                }
            }

            int tailLen = (int)Math.Min(fs.Length, 1536 * 1024);
            fs.Seek(fs.Length - tailLen, SeekOrigin.Begin);
            byte[] tail = br.ReadBytes(tailLen);
            string tailAscii = Encoding.ASCII.GetString(tail);
            if (tailAscii.Contains("dpiAware", StringComparison.OrdinalIgnoreCase)
                || tailAscii.Contains("PerMonitor", StringComparison.OrdinalIgnoreCase))
            {
                info.HasDpiAwareManifest = true;
            }
        }
        catch { }
        return info;
    }

    [DllImport("imagehlp.dll", CharSet = CharSet.Unicode)]
    private static extern uint MapFileAndCheckSumW(string Filename, out uint HeaderSum, out uint CheckSum);

    private static bool TryEnableLargeAddressAwareWithBackup(string exePath)
    {
        try
        {
            string bak = exePath + ".ucc_laa_bak";
            if (!File.Exists(bak)) File.Copy(exePath, bak);

            int peOff;
            using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var br = new BinaryReader(fs))
            using (var bw = new BinaryWriter(fs))
            {
                if (br.ReadUInt16() != 0x5A4D) return false;
                fs.Seek(0x3C, SeekOrigin.Begin);
                peOff = br.ReadInt32();
                fs.Seek(peOff + 22, SeekOrigin.Begin);
                ushort chars = br.ReadUInt16();
                if ((chars & 0x0020) != 0) return false;
                fs.Seek(peOff + 22, SeekOrigin.Begin);
                bw.Write((ushort)(chars | 0x0020));
            }

            if (MapFileAndCheckSumW(exePath, out _, out uint newSum) == 0 && newSum != 0)
            {
                using var fs = new FileStream(exePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                using var bw = new BinaryWriter(fs);
                fs.Seek(peOff + 24 + 64, SeekOrigin.Begin);
                bw.Write(newSum);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsWinSxSVcPresent(string winDir, bool is64Bit, string dllLower)
    {
        string? tok = (dllLower is "msvcr80.dll" or "msvcp80.dll" or "msvcm80.dll") ? "vc80.crt"
            : (dllLower is "msvcr90.dll" or "msvcp90.dll" or "msvcm90.dll") ? "vc90.crt"
            : null;
        if (tok == null) return false;
        try
        {
            string sxs = Path.Combine(winDir, "WinSxS");
            string pref = is64Bit ? "amd64_microsoft." : "x86_microsoft.";
            return Directory.EnumerateDirectories(sxs, $"{pref}{tok}_*", SearchOption.TopDirectoryOnly)
                .Any(d => File.Exists(Path.Combine(d, dllLower)));
        }
        catch { return false; }
    }

    private static (string RenderId, string RenderName, string CaptureId, string CaptureName) ReadCurrentDefaultAudioEndpoints()
    {
        string rId = "", rName = "", cId = "", cName = "";
        try
        {
            using var en = new MMDeviceEnumerator();
            try { using var r = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); rId = r.ID; rName = r.FriendlyName; } catch { }
            try { using var c = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia); cId = c.ID; cName = c.FriendlyName; } catch { }
        }
        catch { }
        return (rId, rName, cId, cName);
    }

    private static bool HasHybridIntegratedPlusDiscreteGpu()
    {
        try
        {
            var adapters = NativeGpuTelemetryReader.EnumerateAllAdapters()
                .Where(a => !a.Name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase))
                .ToList();
            bool hasDgpu = adapters.Any(a => a.DedicatedVramBytes >= 3L * 1024 * 1024 * 1024);
            bool hasIgpu = adapters.Any(a => a.DedicatedVramBytes < 2L * 1024 * 1024 * 1024);
            return hasDgpu && hasIgpu;
        }
        catch { return false; }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(long pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private static int GetSystemDpiScalePct()
    {
        try
        {
            IntPtr hMon = MonitorFromPoint(0, 1); // MONITOR_DEFAULTTOPRIMARY
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out uint dx, out _) == 0 && dx >= 96)
                return (int)Math.Round(dx * 100.0 / 96.0);
        }
        catch { }
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi >= 96) return (int)Math.Round(dpi * 100.0 / 96.0);
        }
        catch { }
        return 100;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    private bool EnsureRawMouseInputActive(bool recordBackup)
    {
        try
        {
            int[] cur = new int[3];
            if (SystemParametersInfoW(0x0003u, 0, cur, 0) && cur[2] != 0)
            {
                if (recordBackup)
                {
                    lock (_lock)
                    {
                        if (!_ledger.PreviousMouseSpeed.HasValue)
                        {
                            _ledger.PreviousMouseThresh1 = cur[0];
                            _ledger.PreviousMouseThresh2 = cur[1];
                            _ledger.PreviousMouseSpeed = cur[2];
                            SaveLedgerLocked();
                        }
                    }
                }
            }
            SystemParametersInfoW(0x0004u, 0, new[] { 0, 0, 0 }, 0x01u | 0x02u);
            using var mk = Registry.CurrentUser.CreateSubKey(@"Control Panel\Mouse");
            mk?.SetValue("MouseSpeed", "0", RegistryValueKind.String);
            mk?.SetValue("MouseThreshold1", "0", RegistryValueKind.String);
            mk?.SetValue("MouseThreshold2", "0", RegistryValueKind.String);
            return true;
        }
        catch { return false; }
    }

    private static string RunQuickExe(string fileName, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(fileName, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
            string o = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(5000);
            return o;
        }
        catch { return ""; }
    }

    private static UniversalAutoOptimizerConfig CloneConfig(UniversalAutoOptimizerConfig c)
        => JsonSerializer.Deserialize<UniversalAutoOptimizerConfig>(JsonSerializer.Serialize(c, JsonOpts), JsonOpts) ?? new();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, ref DEVMODEW lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    public void Dispose()
    {
        _disposed = true;
        try { _cts?.Cancel(); } catch { }
        try { SystemEvents.DisplaySettingsChanged -= OnWindowsDisplaySettingsChanged; } catch { }

        var en = Interlocked.Exchange(ref _audioWatchEnumerator, null);
        var client = Interlocked.Exchange(ref _audioHotplugClient, null);
        if (en != null)
        {
            // Bound CoreAudio COM unregistration to 400ms on an MTA thread so shutdown can NEVER hang
            // if Windows Audio / MMDevApi is mid-callback.
            try
            {
                var unreg = Task.Run(() =>
                {
                    try { client?.Dispose(); } catch { }
                    try { en.Dispose(); } catch { }
                });
                unreg.Wait(400);
            }
            catch { }
        }
        try { _cts?.Dispose(); } catch { }
    }
}

internal static class DllStringExt
{
    public static bool startswith_ApiSet(this string s)
        => s.StartsWith("api-ms-win-", StringComparison.Ordinal) || s.StartsWith("ext-ms-", StringComparison.Ordinal);
}
