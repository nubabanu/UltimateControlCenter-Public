using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace UltimateControlCenter.Services;

public sealed class OledWatcherConfig
{
    public bool Enabled { get; set; } = UserCustomizationAndRulesService.DetectIsOwnerRigFast();
    public int DesktopIdleSeconds { get; set; } = 240;
    public int FullscreenIdleSeconds { get; set; } = 600;
    public int AudioSilenceBufferSeconds { get; set; } = 300;
    public bool RespectVideoDisplayLock { get; set; } = true;
    public bool CtrlAltTToggleEnabled { get; set; } = true;
    public int PollIntervalMs { get; set; } = 3000;
    public float AudioThreshold { get; set; } = 0.0012f;
}

public sealed class EqCinemaWatcherConfig
{
    public int TuningChoicesVersion { get; set; }
    public bool AutoControllerMapping { get; set; }
    public bool Enabled { get; set; } = true;
    public bool AutoGenreEq { get; set; }
    public bool CinemaDarkLighting { get; set; }
    public bool LgTvFilmmakerMode { get; set; }
    public bool AutoEsports480Hz { get; set; }
    public bool AutoGpuProfilePerGame { get; set; }
    public bool AutoPowerPlanPerGame { get; set; }
    public bool LockMaxPerformancePowerPlan { get; set; }
    public string LockedPowerPlanTarget { get; set; } = UniversalPlatformResolver.IsDualCcdAsymmetricX3dProcessor() ? "balanced" : "ultimate"; // ultimate | high | balanced
    public bool LockGpuTuned24x7 { get; set; }
    public bool CpuMinState100PctWhenLocked { get; set; } = !UniversalPlatformResolver.IsModernCppcProcessor();
    public bool BoostActiveGameCpuAndTimer { get; set; } = true;
    public bool AutoAudioCompatPerGame { get; set; }
    public bool AutoRtssDisplaySync { get; set; }
    public string RtssVrrPolicyMode { get; set; } = "auto_vrr"; // auto_vrr | uncapped_safe | uncapped_all | custom_fps
    public int RtssCustomGlobalFps { get; set; } = 230;
    public string RtssWhenDisabledMode { get; set; } = "leave_as_is"; // uncapped_safe | uncapped_all | leave_as_is
    public int PollIntervalSeconds { get; set; } = 3;
    public List<string> Shooters { get; set; } = new()
    {
        "cs2", "cstrike_win64", "cstrike", "tf_win64", "tf", "AimLab_tb",
        "STRAFTAT", "RainbowSix", "RainbowSix_Vulkan", "bf1",
        "hyperdemon", "Dusk", "Duskworld", "ULTRAKILL", "Turbo Overkill",
        "ThankYouVeryCool-Win64-Shipping", "Prodeus", "fury", "HROT", "UT2004"
    };
    public List<string> Racers { get; set; } = new()
    {
        "BeamNG.drive.x64", "BeamNG.drive", "acs", "acs_x86",
        "F1_25", "ASN_App_PcDx9_Final", "Retrowave", "TaxiLife-Win64-Shipping"
    };
    public List<string> MoviePlayers { get; set; } = new()
    {
        "mpc-hc64", "mpc-hc", "mpc-be64", "vlc", "mpv", "PotPlayerMini64",
        "stremio", "plex", "jellyfinmediaplayer", "kodi"
    };
    public List<string> Cinematic { get; set; } = new()
    {
        "LOP-Win64-Shipping", "b1-Win64-Shipping", "eldenring", "sekiro",
        "DarkSoulsRemastered", "DarkSoulsII", "DarkSoulsIII",
        "PlagueProject-Win64-Shipping", "LOTF2-Win64-Shipping",
        "HellIsUs-Win64-Shipping", "MortalShell2-Win64-Shipping",
        "Cyberpunk2077", "RDR", "RDR2", "re4", "GoW", "ds", "SOTTR",
        "AtomicHeart-Win64-Shipping", "MetroExodus", "KingdomCome",
        "Tainted Grail FoA", "Achilles-Win64-Shipping", "Ghostrunner-Win64-Shipping",
        "NineSols", "hollow_knight", "Hollow Knight Silksong", "Indika-Win64-Shipping",
        "Prey", "HITMAN3", "Ancestors-Win64-Shipping", "Echo-Win64-Shipping",
        "TalosReawakened-Win64-Shipping", "NieR Replicant ver.1.22474487139", "P5R",
        "GTAIV", "SkyrimSE", "SniperElite4_DX11", "SniperElite4_DX12"
    };
}

public sealed class ControllerWatcherConfig
{
    public bool Enabled { get; set; } = true;
    public bool TvToggleEnabled { get; set; } = true;
    public double TvToggleHoldSeconds { get; set; } = 2.0;
    public bool ReplayChordEnabled { get; set; } = true;
    public int ReplayHoldMs { get; set; } = 350;
    public bool MouseModeEnabled { get; set; } = true;
    public string MouseChord { get; set; } = "Back+L3"; // Back+L3 | Start+L3 | Disabled
    public int MouseHoldMs { get; set; } = 400;
    public int MouseIdleExitSeconds { get; set; } = 180;
    public bool AltF4ChordEnabled { get; set; } = true;
    public double AltF4HoldSeconds { get; set; } = 1.5;
    public bool VoiceChordEnabled { get; set; } = true;
    public int VoiceChordHoldMs { get; set; } = 350;
    public bool AutoStartDs4Windows { get; set; }
    public bool Ds4StartupReviewed { get; set; }
    public bool AutoSuspendDs4ForNativeDualSense { get; set; } = true;
    public int PollIntervalMs { get; set; } = 250;
}

public sealed class GlobalShortcutBinding
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Hotkey { get; set; } = "";
    public string ActionType { get; set; } = "displaySwitch"; // toggleApp | displaySwitch | displayDesk | displayTv | dualModeToggle | dualMode480 | dualMode4K | audioPreset | micMute | hdrScreenshot | crosshair | shadowBoost | gpuProfile | script | executable
    public string ActionArg { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class ShortcutRuntimeStatus
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Hotkey { get; set; } = "";
    public string ActionType { get; set; } = "";
    public string ActionArg { get; set; } = "";
    public bool Enabled { get; set; }
    public bool Registered { get; set; }
    public int ErrorCode { get; set; }
    public string StatusNote { get; set; } = "";
}

public sealed class KeyboardMediaConfig
{
    public bool Enabled { get; set; } = true;
    public bool SyncVolumeWheelAcrossActiveOutputs { get; set; } = true;
    public bool GlobalMuteAllOutputs { get; set; } = true;
    public bool RouteMediaKeysEverywhere { get; set; } = true;
    public bool AutoHealKeyboardDriver { get; set; } // Legacy setting, not a startup permission.
    public bool StartKeyboardHelper { get; set; }
    public int VolumeStepPct { get; set; } = 2;

    // v7.99 Universal Per-Control Customization (works on ANY keyboard & ANY PC!)
    // WheelTargetMode: SyncedActiveOutputs | DefaultMainOnly | VoiceCommsOnly | SpecificDevice | AllPhysicalOutputs
    public string WheelTargetMode { get; set; } = "SyncedActiveOutputs";
    public string WheelTargetDeviceId { get; set; } = "";
    // Button actions: AutoMediaSmart | JukeboxOnly | CinemaOnly | OsDefaultOnly | GlobalMuteAll | MuteMainOnly | MuteVoiceOnly | MuteMicToggle | DeafenAudioAndMic | CycleAudioPreset | SwitchDisplayDeskTv | ToggleOverlay | Disabled
    public string MuteAction { get; set; } = "GlobalMuteAll";
    public string PrevAction { get; set; } = "AutoMediaSmart";
    public string PlayPauseAction { get; set; } = "AutoMediaSmart";
    public string StopAction { get; set; } = "AutoMediaSmart";
    public string NextAction { get; set; } = "AutoMediaSmart";
}

public sealed class WatchersConfig
{
    public bool UseNativeWatchers { get; set; } = true;
    public bool AutoStartOnLogin { get; set; } = true;
    public bool StartInTray { get; set; }
    public bool LoginFallback { get; set; }
    public bool AutoStartDefaultApplied { get; set; } = false;
    public OledWatcherConfig Oled { get; set; } = new();
    public EqCinemaWatcherConfig EqCinema { get; set; } = new();
    public ControllerWatcherConfig Controller { get; set; } = new();
    public KeyboardMediaConfig KeyboardMedia { get; set; } = new();
    public List<GlobalShortcutBinding>? Shortcuts { get; set; }
}

/// <summary>
/// Unified native C# replacement for the 3 standalone PowerShell watchers:
///   1) OLED 0-Nit Burn-In Shield + Ctrl+Alt+T global hotkey (STA WinForms message loop, cached COM audio meters)
///   2) Auto Genre EQ, Dark-Room Cinema Lighting, LG TV Filmmaker &amp; 1080p 480 Hz Esports auto-switcher
///   3) Universal Controller Couch Toggle, 90s HDR Instant Replay, Back+L3 Couch Mouse Mode &amp; Alt+F4 listener
/// Zero extra powershell.exe daemons, live hot-reloadable settings, and 1-click reversible fallback to legacy tasks.
/// </summary>
public sealed class NativeAutomationWatchersService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] LegacyTaskNames =
    {
        "GameTools-OledIdleGuard",
        "GameTools-EQ-Auto",
        "GameTools-ControllerCouchWake"
    };

    private static readonly HashSet<string> MediaPlayersSet = new(StringComparer.OrdinalIgnoreCase)
    {
        "mpc-hc64", "mpc-hc", "mpc-be64", "mpc-be", "vlc", "mpv", "mpvnet",
        "PotPlayerMini64", "PotPlayerMini", "stremio", "plex", "PlexMediaPlayer",
        "jellyfinmediaplayer", "kodi", "Video.UI", "wmplayer"
    };

    private static readonly HashSet<string> BrowsersSet = new(StringComparer.OrdinalIgnoreCase)
    {
        "firefox", "chrome", "msedge", "brave", "opera", "vivaldi", "zen"
    };

    private readonly ProcessRunner _runner;
    private readonly Lock _cfgLock = new();
    private WatchersConfig _config = new();
    private bool _started;
    private bool _headlessOrIsolated;
    private CancellationTokenSource? _cts;
    private Thread? _oledThread;
    private Task? _eqTask;
    private Task? _sessionTask;
    private Task? _padTask;

    // Live runtime telemetry
    private volatile bool _oledLoopAlive;
    private volatile bool _oledBlanked;
    private volatile bool _hotkeyRegistered;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _hotkeyMap = new(StringComparer.OrdinalIgnoreCase);
    private List<ShortcutRuntimeStatus> _shortcutStates = new();
    private readonly Lock _hkStateLock = new();
    private volatile int _hotkeysDirty = 1;
    private int _hotkeySyncGen;

    private Func<string, Task<object>>? _displaySwitchHandler;
    private Func<string, Task<object>>? _audioPresetHandler;
    private Func<string, Task<object>>? _dualModeHandler;
    private Action? _trayToggleHandler;
    private Func<(bool Ok, bool Muted, string Friendly)>? _micMuteHandler;
    private Func<string, Task<object>>? _gpuProfileHandler;
    private Action? _overlayToggleHandler;
    private Action? _overlayCycleHandler;
    private Action? _screenshotHandler;
    private Action? _recordingToggleHandler;
    private Action? _timelineMarkerHandler;
    private Action? _pinnedNotesToggleHandler;
    private Action? _pinnedClickThroughHandler;
    private Action? _voiceCopilotHandler;
    private Action? _benchmark60sHandler;
    private Action<string, string>? _mediaKeyHandler;
    private volatile bool _rawMediaRegistered;

    public bool IsRawMediaRegistered => _rawMediaRegistered;

    public void AttachMediaKeyHandler(Action<string, string> handler)
    {
        _mediaKeyHandler = handler;
    }

    public KeyboardMediaConfig GetKeyboardMediaConfigSnapshot()
    {
        lock (_cfgLock)
        {
            var km = _config.KeyboardMedia ?? new KeyboardMediaConfig();
            return new KeyboardMediaConfig
            {
                Enabled = km.Enabled,
                SyncVolumeWheelAcrossActiveOutputs = km.SyncVolumeWheelAcrossActiveOutputs,
                GlobalMuteAllOutputs = km.GlobalMuteAllOutputs,
                RouteMediaKeysEverywhere = km.RouteMediaKeysEverywhere,
                AutoHealKeyboardDriver = km.AutoHealKeyboardDriver,
                StartKeyboardHelper = km.StartKeyboardHelper,
                VolumeStepPct = Math.Clamp(km.VolumeStepPct <= 0 ? 2 : km.VolumeStepPct, 1, 10),
                WheelTargetMode = string.IsNullOrWhiteSpace(km.WheelTargetMode) ? "SyncedActiveOutputs" : km.WheelTargetMode,
                WheelTargetDeviceId = km.WheelTargetDeviceId ?? "",
                MuteAction = string.IsNullOrWhiteSpace(km.MuteAction) ? (km.GlobalMuteAllOutputs ? "GlobalMuteAll" : "MuteMainOnly") : km.MuteAction,
                PrevAction = string.IsNullOrWhiteSpace(km.PrevAction) ? "AutoMediaSmart" : km.PrevAction,
                PlayPauseAction = string.IsNullOrWhiteSpace(km.PlayPauseAction) ? "AutoMediaSmart" : km.PlayPauseAction,
                StopAction = string.IsNullOrWhiteSpace(km.StopAction) ? "AutoMediaSmart" : km.StopAction,
                NextAction = string.IsNullOrWhiteSpace(km.NextAction) ? "AutoMediaSmart" : km.NextAction
            };
        }
    }

    public static volatile bool IsAutoTuneGameSessionActiveStatic = false;
    public static event Action<KeyboardMediaConfig>? KeyboardMediaChangedStatic;
    private static NativeAutomationWatchersService? _activeWatchersInstance;

    public static void NotifyManualPowerPlanSwitch(string mode)
    {
        var inst = _activeWatchersInstance;
        if (inst == null) return;
        string m = (mode ?? "").Trim().ToLowerInvariant();
        lock (inst._cfgLock)
        {
            if (inst._watcherRecovery != null) return;
            if (!inst._config.EqCinema.LockMaxPerformancePowerPlan) return;
            if (m is "balanced" or "powersaver")
            {
                inst._config.EqCinema.LockMaxPerformancePowerPlan = false;
                inst.SaveConfigInternal(inst._config);
                inst._runner.Log("Power Lock", $"Unlocked 24/7 Max-Perf Power Lock because user manually selected '{mode}'.");
            }
            else if (m is "high" or "ultimate" && !string.Equals(inst._config.EqCinema.LockedPowerPlanTarget, m, StringComparison.OrdinalIgnoreCase))
            {
                inst._config.EqCinema.LockedPowerPlanTarget = m;
                inst.SaveConfigInternal(inst._config);
                inst._runner.Log("Power Lock", $"Updated 24/7 Power Lock target to '{m}' to match user's manual selection.");
            }
        }
    }

    public static void NotifyManualGpuProfileSwitch(string mode)
    {
        var inst = _activeWatchersInstance;
        string m = (mode ?? "").Trim().ToLowerInvariant();
        if (m is not ("quiet" or "stock" or "tuned")) return;
        // The hardware service notifies us only after a successful manual
        // selection, including an explicit choice to stay Tuned after a game.
        try { File.Delete(PendingQuietPath); }
        catch (Exception ex) { inst?._runner.Log("GPU profile", "Could not clear the pending Quiet restore.", ex.Message, true); }
        if (inst == null) return;
        inst._autoGpuBoostActive = false;
        if (m is not ("quiet" or "stock")) return;
        lock (inst._cfgLock)
        {
            if (inst._watcherRecovery != null) return;
            if (!inst._config.EqCinema.LockGpuTuned24x7) return;
            inst._config.EqCinema.LockGpuTuned24x7 = false;
            IsGpuTuned24x7LockedStatic = false;
            inst.SaveConfigInternal(inst._config);
            inst._runner.Log("GPU Max OC Lock", $"Unlocked 24/7 Tuned GPU Lock because user manually selected '{mode}'.");
        }
    }

    public KeyboardMediaConfig UpdateKeyboardMediaConfig(KeyboardMediaConfig incoming)
    {
        lock (_cfgLock)
        {
            EnsureWatcherWritable();
            string wheelMode = string.IsNullOrWhiteSpace(incoming.WheelTargetMode)
                ? (incoming.SyncVolumeWheelAcrossActiveOutputs ? "SyncedActiveOutputs" : "DefaultMainOnly")
                : incoming.WheelTargetMode;
            string muteAct = string.IsNullOrWhiteSpace(incoming.MuteAction)
                ? (incoming.GlobalMuteAllOutputs ? "GlobalMuteAll" : "MuteMainOnly")
                : incoming.MuteAction;

            _config.KeyboardMedia = new KeyboardMediaConfig
            {
                Enabled = incoming.Enabled,
                SyncVolumeWheelAcrossActiveOutputs = wheelMode is "SyncedActiveOutputs" or "AllPhysicalOutputs",
                GlobalMuteAllOutputs = muteAct is "GlobalMuteAll" or "DeafenAudioAndMic",
                RouteMediaKeysEverywhere = incoming.RouteMediaKeysEverywhere,
                AutoHealKeyboardDriver = incoming.AutoHealKeyboardDriver,
                StartKeyboardHelper = incoming.StartKeyboardHelper,
                VolumeStepPct = Math.Clamp(incoming.VolumeStepPct <= 0 ? 2 : incoming.VolumeStepPct, 1, 10),
                WheelTargetMode = wheelMode,
                WheelTargetDeviceId = incoming.WheelTargetDeviceId ?? "",
                MuteAction = muteAct,
                PrevAction = string.IsNullOrWhiteSpace(incoming.PrevAction) ? "AutoMediaSmart" : incoming.PrevAction,
                PlayPauseAction = string.IsNullOrWhiteSpace(incoming.PlayPauseAction) ? "AutoMediaSmart" : incoming.PlayPauseAction,
                StopAction = string.IsNullOrWhiteSpace(incoming.StopAction) ? "AutoMediaSmart" : incoming.StopAction,
                NextAction = string.IsNullOrWhiteSpace(incoming.NextAction) ? "AutoMediaSmart" : incoming.NextAction
            };
            SaveConfigInternal(_config);
        }
        var snap = GetKeyboardMediaConfigSnapshot();
        try { KeyboardMediaChangedStatic?.Invoke(snap); } catch { }
        return snap;
    }

    public void TriggerNamedShortcutAction(string actionType, string actionArg = "")
    {
        ExecuteShortcutBindingCore(new GlobalShortcutBinding
        {
            Id = "manual_trigger",
            Label = actionType,
            Hotkey = "Test",
            ActionType = actionType,
            ActionArg = actionArg ?? "",
            Enabled = true
        });
    }

    private void ExecuteShortcutBindingCore(GlobalShortcutBinding b)
    {
        switch (b.ActionType)
        {
            case "toggleApp":
                _trayToggleHandler?.Invoke();
                return;
            case "toggleOverlay":
                _overlayToggleHandler?.Invoke();
                return;
            case "cycleOverlayMode":
                _overlayCycleHandler?.Invoke();
                return;
            case "toggleRecording":
                _recordingToggleHandler?.Invoke();
                return;
            case "dropTimelineMarker":
                _timelineMarkerHandler?.Invoke();
                return;
            case "togglePinnedNotes":
                _pinnedNotesToggleHandler?.Invoke();
                return;
            case "togglePinnedClickThrough":
                _pinnedClickThroughHandler?.Invoke();
                return;
            case "voiceCopilot":
                _voiceCopilotHandler?.Invoke();
                return;
            case "toggleBenchmark60s":
                _benchmark60sHandler?.Invoke();
                return;
            case "displaySwitch":
            case "displayDesk":
            case "displayTv":
            {
                string mode = b.ActionType == "displayDesk" ? "Desk" : (b.ActionType == "displayTv" ? "TV" : "Toggle");
                if (_displaySwitchHandler != null)
                    _ = Task.Run(async () =>
                    {
                        try { await _displaySwitchHandler(mode); }
                        catch (Exception ex) { _runner.Log("Hotkeys", $"{b.Hotkey} error", ex.Message, true); }
                    });
                else
                    RunCouchToggleScript($"-Mode {mode} -PowerOffTv");
                _runner.Log("Hotkeys", $"{b.Hotkey} -> {b.Label} ({mode})");
                return;
            }
            case "dualModeToggle":
            case "dualMode480":
            case "dualMode4K":
            {
                string dm = b.ActionType == "dualMode480" ? "480" : (b.ActionType == "dualMode4K" ? "4K" : "Toggle");
                if (_dualModeHandler != null)
                    _ = Task.Run(async () =>
                    {
                        try { await _dualModeHandler(dm); }
                        catch (Exception ex) { _runner.Log("Hotkeys", $"{b.Hotkey} dual-mode error", ex.Message, true); }
                    });
                else
                    RunHiddenPsFile(Path.Combine(ProcessRunner.GameToolsDir, "Switch-MonitorMode.ps1"), $"-Mode {dm} -Quiet", _runner, b.Label);
                return;
            }
            case "audioPreset":
            {
                string preset = string.IsNullOrWhiteSpace(b.ActionArg) ? "SoloHeadphone1" : b.ActionArg;
                if (_audioPresetHandler != null)
                    _ = Task.Run(async () =>
                    {
                        try { await _audioPresetHandler(preset); }
                        catch (Exception ex) { _runner.Log("Hotkeys", $"{b.Hotkey} audio error", ex.Message, true); }
                    });
                else
                    RunHiddenPsFile(Path.Combine(ProcessRunner.GameToolsDir, "Set-AudioMatrix.ps1"), $"-Mode {preset}", _runner, b.Label);
                _runner.Log("Hotkeys", $"{b.Hotkey} -> Audio {preset} (native)");
                return;
            }
            case "micMute":
                _micMuteHandler?.Invoke();
                return;
            case "hdrScreenshot":
            {
                string hdrShot = ProcessRunner.ResolveScriptPath(Path.Combine(ProcessRunner.GameToolsDir, "Save-HdrScreenshot.ps1"));
                if (File.Exists(hdrShot))
                    RunHiddenPsFile(hdrShot, "", _runner, b.Label);
                else
                    _screenshotHandler?.Invoke();
                return;
            }
            case "crosshair":
                RunHiddenPsFile(Path.Combine(ProcessRunner.GameToolsDir, "Toggle-OledGamePlus.ps1"), "-Feature Crosshair", _runner, b.Label);
                return;
            case "shadowBoost":
                RunHiddenPsFile(Path.Combine(ProcessRunner.GameToolsDir, "Toggle-OledGamePlus.ps1"), "-Feature ShadowBoost", _runner, b.Label);
                return;
            case "gpuProfile":
            {
                string gp = string.IsNullOrWhiteSpace(b.ActionArg) ? "Tuned" : b.ActionArg;
                if (_gpuProfileHandler != null)
                    _ = Task.Run(async () => { try { await _gpuProfileHandler(gp); } catch { } });
                return;
            }
            case "script":
                if (!string.IsNullOrWhiteSpace(b.ActionArg) && File.Exists(b.ActionArg) && b.ActionArg.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
                    RunHiddenPsFile(b.ActionArg, "", _runner, b.Label);
                else
                    _runner.Log("Hotkeys", $"Script not found for {b.Hotkey}: {b.ActionArg}", null, true);
                return;
            case "executable":
                if (!string.IsNullOrWhiteSpace(b.ActionArg) && File.Exists(b.ActionArg))
                {
                    try { Process.Start(new ProcessStartInfo { FileName = b.ActionArg, UseShellExecute = false }); }
                    catch (Exception ex) { _runner.Log("Hotkeys", $"Launch failed for {b.Hotkey}", ex.Message, true); }
                }
                else
                    _runner.Log("Hotkeys", $"Program not found for {b.Hotkey}: {b.ActionArg}", null, true);
                return;
        }
    }

    public void AttachHotkeyActions(
        Func<string, Task<object>> displaySwitchHandler,
        Func<string, Task<object>> audioPresetHandler,
        Func<string, Task<object>> dualModeHandler,
        Action? trayToggleHandler = null,
        Func<(bool Ok, bool Muted, string Friendly)>? micMuteHandler = null,
        Func<string, Task<object>>? gpuProfileHandler = null,
        Action? overlayToggleHandler = null,
        Action? overlayCycleHandler = null,
        Action? screenshotHandler = null,
        Action? recordingToggleHandler = null,
        Action? timelineMarkerHandler = null,
        Action? pinnedNotesToggleHandler = null,
        Action? pinnedClickThroughHandler = null,
        Action? voiceCopilotHandler = null,
        Action? benchmark60sHandler = null)
    {
        _displaySwitchHandler = displaySwitchHandler;
        _audioPresetHandler = audioPresetHandler;
        _dualModeHandler = dualModeHandler;
        _trayToggleHandler = trayToggleHandler;
        _micMuteHandler = micMuteHandler;
        _gpuProfileHandler = gpuProfileHandler;
        _overlayToggleHandler = overlayToggleHandler;
        _overlayCycleHandler = overlayCycleHandler;
        _screenshotHandler = screenshotHandler;
        _recordingToggleHandler = recordingToggleHandler;
        _timelineMarkerHandler = timelineMarkerHandler;
        _pinnedNotesToggleHandler = pinnedNotesToggleHandler;
        _pinnedClickThroughHandler = pinnedClickThroughHandler;
        _voiceCopilotHandler = voiceCopilotHandler;
        _benchmark60sHandler = benchmark60sHandler;
    }

    public static List<GlobalShortcutBinding> CreateDefaultShortcuts() => new()
    {
        new() { Id = "toggle_app",   Label = "Show / Hide Control Center",        Hotkey = "Ctrl+Shift+Space", ActionType = "toggleApp",      ActionArg = "",                   Enabled = true },
        new() { Id = "toggle_tv",    Label = "Toggle Desk OLED <-> 48\" LG TV",   Hotkey = "Ctrl+Alt+T",     ActionType = "displaySwitch",  ActionArg = "Toggle",             Enabled = true },
        new() { Id = "audio_solo",   Label = "Audio 1: Solo Headphones",          Hotkey = "Ctrl+Alt+1",     ActionType = "audioPreset",    ActionArg = "SoloHeadphone1",     Enabled = true },
        new() { Id = "audio_dual",   Label = "Audio 2: Two Headphones Same",      Hotkey = "Ctrl+Alt+2",     ActionType = "audioPreset",    ActionArg = "DualHeadphonesSame", Enabled = true },
        new() { Id = "audio_spk",    Label = "Audio 3: Desk Speakers Only",       Hotkey = "Ctrl+Alt+3",     ActionType = "audioPreset",    ActionArg = "SoloSpeakers",       Enabled = true },
        new() { Id = "audio_all",    Label = "Audio 4: All Outputs Together",     Hotkey = "Ctrl+Alt+4",     ActionType = "audioPreset",    ActionArg = "AllTogether",        Enabled = true },
        new() { Id = "oled_cross",   Label = "OLED Hardware Crosshair",           Hotkey = "Ctrl+Alt+F10",   ActionType = "crosshair",      ActionArg = "",                   Enabled = true },
        new() { Id = "oled_shadow",  Label = "OLED Hardware ShadowBoost",         Hotkey = "Ctrl+Alt+F11",   ActionType = "shadowBoost",    ActionArg = "",                   Enabled = true },
        new() { Id = "dual_mode",    Label = "Monitor 4K 240 <-> 1080p 480",      Hotkey = "Ctrl+Alt+F12",   ActionType = "dualModeToggle", ActionArg = "Toggle",             Enabled = true },
        new() { Id = "hdr_shot",     Label = "Clean HDR-to-SDR Screenshot",       Hotkey = "Ctrl+Alt+P",     ActionType = "hdrScreenshot",  ActionArg = "",                   Enabled = true },
        new() { Id = "toggle_overlay", Label = "Toggle Performance Overlay",      Hotkey = "Ctrl+Alt+O",     ActionType = "toggleOverlay",  ActionArg = "",                   Enabled = true },
        new() { Id = "cycle_overlay",  Label = "Cycle Overlay (Full/Compact/Min)",Hotkey = "Ctrl+Alt+Shift+O",ActionType = "cycleOverlayMode",ActionArg = "",                 Enabled = true },
        new() { Id = "toggle_rec",     Label = "Start / Stop Game Recording",     Hotkey = "Ctrl+Alt+R",     ActionType = "toggleRecording",ActionArg = "",                  Enabled = true },
        new() { Id = "drop_marker",    Label = "Save Instant Replay / Drop Marker", Hotkey = "Ctrl+Alt+B",     ActionType = "dropTimelineMarker",ActionArg = "",               Enabled = true },
        new() { Id = "toggle_notes",   Label = "Toggle Pinned In-Game Notes/Timer",Hotkey = "Ctrl+Alt+N",    ActionType = "togglePinnedNotes",ActionArg = "",                Enabled = true },
        new() { Id = "lock_notes",     Label = "Lock/Unlock Note Click-Through",  Hotkey = "Ctrl+Alt+Shift+N",ActionType = "togglePinnedClickThrough",ActionArg = "",        Enabled = true },
        new() { Id = "voice_copilot",  Label = "Hands-Free Voice Copilot (Speak / Send)", Hotkey = "Ctrl+Alt+V", ActionType = "voiceCopilot", ActionArg = "",                Enabled = true },
        new() { Id = "benchmark_60s",  Label = "Start / Stop 60s A/B Game Benchmark", Hotkey = "Ctrl+Alt+Shift+B", ActionType = "toggleBenchmark60s", ActionArg = "",        Enabled = true }
    };

    private static readonly object[] ShortcutActionCatalog =
    {
        new { type = "toggleApp",      label = "Show / Hide Control Center",     domain = "sky",     needsArg = false, argPlaceholder = "" },
        new { type = "toggleOverlay",  label = "Toggle Performance Overlay (OSD)",domain = "copper", needsArg = false, argPlaceholder = "" },
        new { type = "cycleOverlayMode",label = "Cycle Overlay Mode (Full/Compact/Min)",domain = "copper",needsArg = false,argPlaceholder = "" },
        new { type = "toggleBenchmark60s",label = "Start / Stop 60s A/B Game Benchmark",domain = "copper",needsArg = false,argPlaceholder = "" },
        new { type = "toggleRecording",label = "Start / Stop Game Recording",    domain = "crimson", needsArg = false, argPlaceholder = "" },
        new { type = "dropTimelineMarker",label = "Save Instant Replay / Recording Marker",domain = "gold",  needsArg = false, argPlaceholder = "" },
        new { type = "togglePinnedNotes",label = "Toggle Pinned In-Game Notes & Timer",domain = "teal",needsArg = false,argPlaceholder = "" },
        new { type = "togglePinnedClickThrough",label = "Toggle Pinned Notes Click-Through Lock",domain = "teal",needsArg = false,argPlaceholder = "" },
        new { type = "voiceCopilot",   label = "Hands-Free Voice Copilot (Speak / Send)", domain = "violet", needsArg = false, argPlaceholder = "" },
        new { type = "displaySwitch",  label = "Toggle Desk <-> TV Display",     domain = "sky",     needsArg = false, argPlaceholder = "" },
        new { type = "displayDesk",    label = "Switch to Desk Display",         domain = "sky",     needsArg = false, argPlaceholder = "" },
        new { type = "displayTv",      label = "Switch to TV Display",           domain = "gold",    needsArg = false, argPlaceholder = "" },
        new { type = "dualModeToggle", label = "Monitor Dual-Mode Toggle",       domain = "sky",     needsArg = false, argPlaceholder = "" },
        new { type = "dualMode480",    label = "Monitor 1080p 480 Hz",           domain = "sky",     needsArg = false, argPlaceholder = "" },
        new { type = "dualMode4K",     label = "Monitor 4K 240 Hz",              domain = "sky",     needsArg = false, argPlaceholder = "" },
        new { type = "audioPreset",    label = "Audio Preset (Solo/Dual/Spk/All)", domain = "teal",  needsArg = true,  argPlaceholder = "SoloHeadphone1 | DualHeadphonesSame | SoloSpeakers | AllTogether" },
        new { type = "micMute",        label = "Toggle Default Mic Mute",        domain = "teal",    needsArg = false, argPlaceholder = "" },
        new { type = "hdrScreenshot",  label = "HDR-to-SDR Screenshot",          domain = "gold",    needsArg = false, argPlaceholder = "" },
        new { type = "crosshair",      label = "OLED Hardware Crosshair",        domain = "gold",    needsArg = false, argPlaceholder = "" },
        new { type = "shadowBoost",    label = "OLED Hardware ShadowBoost",      domain = "gold",    needsArg = false, argPlaceholder = "" },
        new { type = "gpuProfile",     label = "GPU Profile (Tuned/Quiet/Stock)", domain = "copper", needsArg = true,  argPlaceholder = "Tuned | Quiet | Stock" },
        new { type = "script",         label = "Run PowerShell Script (.ps1)",   domain = "emerald", needsArg = true,  argPlaceholder = "C:\\Path\\To\\Script.ps1" },
        new { type = "executable",     label = "Launch Program (.exe)",          domain = "emerald", needsArg = true,  argPlaceholder = "C:\\Path\\To\\App.exe" }
    };
    private volatile bool _videoLockActive;
    private double _lastIdleSeconds;
    private double _lastSinceAudioSeconds = 999999;
    private float _lastAudioPeak;
    private volatile int _previewRequest;
    private volatile int _forceUnblankRequest;

    private volatile bool _eqLoopAlive;
    private string _eqCurrentProfile = "";
    private volatile bool _cinemaDarkActive;
    private volatile bool _esports480Active;
    private string _lastEqChange = "";
    private string _activeAutoPilotGame = "";
    private volatile bool _autoGpuBoostActive;
    private volatile bool _autoPowerPlanActive;
    private volatile bool _autoAudioCompat16Active;
    private string _lastSyncedRtssDisplayMode = "";
    private long _rtssRetryAt;
    private volatile bool _rtssPolicyPending;
    private int _indexedLibraryExesCount;
    private readonly Lock _sessionLock = new();
    private GameSessionLease? _sessionLease;
    private volatile string _indexError = "";
    private volatile SessionCheck? _sessionCheck;
    private volatile SessionCheck? _lastGameCheck;
    private volatile WatcherFault? _lastWatcherFault;
    private sealed record SessionCheck(DateTime AtUtc, int Pid, string Title, string Reason,
        string Strategy = "", string ActualPriority = "");
    private sealed record WatcherFault(DateTime AtUtc, string Stage, string Error);
    private object SessionDiagnostics() => new
    {
        started = _started, isolated = _headlessOrIsolated, eqRunning = _eqLoopAlive,
        sessionRunning = _sessionTask is { IsCompleted: false },
        indexed = _indexedLibraryExesCount, indexError = _indexError, lastCheck = _sessionCheck,
        lastGameCheck = _lastGameCheck, lastFault = _lastWatcherFault
    };

    internal static object SessionPolicyState()
    {
        var watcher = _activeWatchersInstance;
        var config=watcher?.GetConfigSnapshot()?.EqCinema;
        return new { enabled=config?.Enabled, cpu=config?.BoostActiveGameCpuAndTimer, displaySync=config?.AutoRtssDisplaySync,
            seconds=config?.PollIntervalSeconds, diagnostics=watcher?.SessionDiagnostics() };
    }
    public sealed record PassiveGameEntry(
        string ExeStem,
        string GameName,
        string InstallDirPrefix,
        string FullExePath,
        string EqPreset,
        bool NeedsTunedGpu,
        bool Needs16BitAudio,bool Competitive=false,bool Legacy=false,bool Protected=false,bool SharedConflict=false);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    private static string TryGetProcessExePathFast(int pid)
    {
        if (pid <= 4) return "";
        IntPtr h = OpenProcess(0x1000u, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(512);
            uint sz = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref sz) ? sb.ToString() : "";
        }
        catch { return ""; }
        finally { CloseHandle(h); }
    }

    private static readonly HashSet<string> IgnoredHelperExeStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "steam", "steamwebhelper", "steamservice", "epicgameslauncher", "epicwebhelper",
        "galaxyclient", "upc", "ubisoftconnect", "eaapp", "eadesktop", "playnite.desktopapp",
        "playnite.fullscreenapp", "ultimatecontrolcenter", "launcher", "launch", "setup", "install",
        "unins000", "unins001", "uninstall", "unitycrashhandler64", "unitycrashhandler32",
        "crashreportclient", "unrealcefsubprocess", "cefsharp.browsersubprocess", "crs-handler",
        "crashpad_handler", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "BEClient2",
        "dxsetup", "vcredist_x64", "vcredist_x86", "dotnet", "powershell", "pwsh", "cmd",
        "python", "node", "git", "rtss", "hwinfo64", "msiafterburner", "radeonsoftware",
        "mpv", "mpc-hc64", "vlc", "discord", "chrome", "msedge", "firefox", "llama-server"
    };

    private static readonly Regex PassiveShooterRx = new(
        @"(?i)\b(shooter|fps|sniper|counter-strike|doom|ultrakill|dusk|amid\s*evil|turbo\s*overkill|black\s*mesa|half-life|metro|stalker|prey|wolfenstein|bioshock|titanfall|left\s*4\s*dead|halo|battlefield|call\s*of\s*duty|rainbow\s*six|far\s*cry|prodeus|hrot)\b",
        RegexOptions.Compiled);

    private static readonly Regex PassiveRacerRx = new(
        @"(?i)\b(racing|driving|assetto|beamng|forza|dirt|f1\s*20|F1_2|project\s*cars|euro\s*truck|american\s*truck|wreckfest|need\s*for\s*speed|trackmania)\b",
        RegexOptions.Compiled);

    private static readonly Regex PassiveLightweightRx = new(
        @"(?i)\b(tis-100|baba\s*is\s*you|7\s*billion\s*humans|last\s*call\s*bbs|infinifactory|opus\s*magnum|shenzhen|exapunks|molek-syntez|balatro|slay\s*the\s*spire|vampire\s*survivors|ufo\s*50|ibb\s*&\s*obb|into\s*the\s*breach|ftl|papers\s*please|obra\s*dinn|stardew|terraria|celeste|shovel\s*knight|dead\s*cells|necrodancer|spelunky|hacknet|80\s*days|5d\s*chess|60\s*seconds|broforce|streets\s*of\s*rage|river\s*city\s*girls|super\s*hexagon)\b",
        RegexOptions.Compiled);

    private Func<List<JsonObject>>? _libraryGamesProvider;
    private Func<(bool Is3dActive, string ActiveExe, string ActiveApp)>? _live3dOverlayDetector;
    private Func<string>? _getGpuProfileFn;
    private Func<string, Task<ExecResult>>? _setGpuProfileFn;
    private Func<bool, string, bool>? _setAudioCompat16Fn;
    private UniversalPeripheralEngineService? _peripheralEngine;
    private Func<bool, string?, Task<object>>? _hidHideGameSwitchHandler;
    // Published atomically after a complete rebuild. Readers never mutate the published buckets.
    private volatile Dictionary<string, List<PassiveGameEntry>> _libExeIndex = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastLibIndexBuildUtc = DateTime.MinValue;

    // Automatic Native Sony DualSense DS4Windows Auto-Suspend runtime state
    private static readonly Lock _ds4AutoSuspendLock = new();
    private static bool? _ds4AutoSuspendEnabledCache;
    private static string _ds4AutoSuspendCachedPath = "";
    private static volatile bool _ds4SuspendedForNativeGameStatic;
    private static string _ds4SuspendedGameNameStatic = "";

    private volatile bool _ds4SuspendedForNativeGame;
    private string _ds4SuspendedGameName = "";
    private volatile bool _nativeDualSenseGameActiveNow;
    private volatile bool _ds4ResumePendingAfterNativeGame;

    private static string Ds4NativeAutoSuspendFlagPath =>
        Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "ds4w-native-autosuspend.flag");

    private static bool ReadDs4AutoSuspendEnabledLocked()
    {
        string path = Ds4NativeAutoSuspendFlagPath;
        if (_ds4AutoSuspendEnabledCache.HasValue && string.Equals(_ds4AutoSuspendCachedPath, path, StringComparison.OrdinalIgnoreCase))
            return _ds4AutoSuspendEnabledCache.Value;

        bool enabled = true; // default true!
        try
        {
            if (File.Exists(path))
            {
                string raw = (File.ReadAllText(path) ?? "").Trim();
                if (raw.Equals("false", StringComparison.OrdinalIgnoreCase)
                    || raw.Equals("0", StringComparison.Ordinal)
                    || raw.Equals("off", StringComparison.OrdinalIgnoreCase)
                    || raw.Equals("disabled", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = false;
                }
            }
        }
        catch { }

        _ds4AutoSuspendEnabledCache = enabled;
        _ds4AutoSuspendCachedPath = path;
        return enabled;
    }

    public static (bool Enabled, bool SuspendedNow, string ActiveGame) GetDs4AutoSuspendRuntimeState()
    {
        lock (_ds4AutoSuspendLock)
        {
            bool enabled = ReadDs4AutoSuspendEnabledLocked();
            bool suspended = _ds4SuspendedForNativeGameStatic;
            string activeGame = suspended ? _ds4SuspendedGameNameStatic : "";
            return (enabled, suspended, activeGame);
        }
    }

    public static void SetAutoSuspendDs4ForNativeDualSenseStatic(bool enable)
    {
        string path = Ds4NativeAutoSuspendFlagPath;
        lock (_ds4AutoSuspendLock)
        {
            _ds4AutoSuspendEnabledCache = enable;
            _ds4AutoSuspendCachedPath = path;
            if (!enable)
            {
                _ds4SuspendedForNativeGameStatic = false;
                _ds4SuspendedGameNameStatic = "";
            }
        }

        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, enable ? "true" : "false", Encoding.ASCII);
        }
        catch { }

        var inst = _activeWatchersInstance;
        if (inst != null)
        {
            if (!enable)
            {
                inst._ds4SuspendedForNativeGame = false;
                inst._ds4SuspendedGameName = "";
                inst._nativeDualSenseGameActiveNow = false;
            }
            lock (inst._cfgLock)
            {
                if (inst._watcherRecovery != null) return;
                if (inst._config.Controller.AutoSuspendDs4ForNativeDualSense != enable)
                {
                    inst._config.Controller.AutoSuspendDs4ForNativeDualSense = enable;
                    try { inst.SaveConfigInternal(inst._config); } catch { }
                }
            }
        }
    }

    private void SetDs4SuspendedRuntimeState(bool suspended, string gameLabel)
    {
        string cleanLabel = suspended ? (gameLabel ?? "") : "";
        _ds4SuspendedForNativeGame = suspended;
        _ds4SuspendedGameName = cleanLabel;
        lock (_ds4AutoSuspendLock)
        {
            _ds4SuspendedForNativeGameStatic = suspended;
            _ds4SuspendedGameNameStatic = cleanLabel;
        }
    }

    private static readonly HashSet<string> NativeDualSenseExeStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "helldivers2",
        "bg3",
        "bg3_dx11",
        "witcher3",
        "Marvel-Win64-Shipping",
        "MarvelRivals",
        "Spider-Man",
        "Spider-Man2",
        "MilesMorales",
        "GhostOfTsushima",
        "GoW",
        "GoWR",
        "RiftApart",
        "HorizonForbiddenWest",
        "HorizonZeroDawnRemastered",
        "Returnal",
        "Returnal-Win64-Shipping",
        "Cyberpunk2077",
        "DeathStranding",
        "SHProto-Win64-Shipping",
        "SilentHill2",
        "tlou-i",
        "tlou-i-l",
        "tlou-ii",
        "AlanWake2"
    };

    private static readonly Regex NativeDualSenseTitleRx = new(
        @"(?i)(helldivers\s*2|baldur'?s\s*gate\s*3|witcher\s*3|marvel\s*rivals|spider-?man|miles\s*morales|ghost\s*of\s*tsushima|god\s*of\s*war|ratchet\s*(?:&|and)\s*clank|rift\s*apart|horizon\s*(?:forbidden\s*west|zero\s*dawn)|(?:\b|^)horizon(?:\b|$)|returnal|cyberpunk\s*2077|death\s*stranding|silent\s*hill\s*2|the\s*last\s*of\s*us)",
        RegexOptions.Compiled);

    public static bool IsNativeDualSenseGame(string? activeExePath, string? activeAppName)
    {
        string cleanExe = (activeExePath ?? "").Trim().Trim('"');
        string cleanApp = (activeAppName ?? "").Trim();
        if (string.IsNullOrEmpty(cleanExe) && string.IsNullOrEmpty(cleanApp))
            return false;

        if (!string.IsNullOrEmpty(cleanApp) && NativeDualSenseTitleRx.IsMatch(cleanApp))
            return true;

        if (!string.IsNullOrEmpty(cleanExe))
        {
            string stem = Path.GetFileNameWithoutExtension(cleanExe);
            if (!string.IsNullOrEmpty(stem) && NativeDualSenseExeStems.Contains(stem))
                return true;

            if (NativeDualSenseTitleRx.IsMatch(cleanExe))
                return true;

            try
            {
                string? exeDir = Directory.Exists(cleanExe) ? cleanExe : Path.GetDirectoryName(cleanExe);
                if (!string.IsNullOrWhiteSpace(exeDir) && Directory.Exists(exeDir))
                {
                    if (FolderContainsNativeDualSenseDll(exeDir, maxChildDepth: 2))
                        return true;

                    // Unreal / Nixxes ports often run from <GameRoot>\...\Binaries\Win64\<Game>-Win64-Shipping.exe
                    string? cur = exeDir;
                    for (int up = 0; up < 3 && !string.IsNullOrWhiteSpace(cur); up++)
                    {
                        string leaf = Path.GetFileName(cur.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        if (!leaf.Equals("Win64", StringComparison.OrdinalIgnoreCase)
                            && !leaf.Equals("x64", StringComparison.OrdinalIgnoreCase)
                            && !leaf.Equals("bin", StringComparison.OrdinalIgnoreCase)
                            && !leaf.Equals("Binaries", StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                        cur = Path.GetDirectoryName(cur);
                        if (!string.IsNullOrWhiteSpace(cur) && Directory.Exists(cur) && FolderContainsNativeDualSenseDll(cur, maxChildDepth: 2))
                            return true;
                    }
                }
            }
            catch { }
        }

        return false;
    }

    private static bool FolderContainsNativeDualSenseDll(string dir, int maxChildDepth)
    {
        try
        {
            string full = Path.GetFullPath(dir);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return false;

            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(winDir) && full.StartsWith(winDir, StringComparison.OrdinalIgnoreCase))
                return false;

            if (HasDualSenseSdkDllInSingleDir(full))
                return true;

            if (maxChildDepth <= 0)
                return false;

            int scannedDirs = 0;
            foreach (var sub1 in Directory.EnumerateDirectories(full))
            {
                if (++scannedDirs > 40) break;
                if (HasDualSenseSdkDllInSingleDir(sub1))
                    return true;

                if (maxChildDepth >= 2)
                {
                    try
                    {
                        foreach (var sub2 in Directory.EnumerateDirectories(sub1))
                        {
                            if (++scannedDirs > 80) break;
                            if (HasDualSenseSdkDllInSingleDir(sub2))
                                return true;
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return false;
    }

    private static bool HasDualSenseSdkDllInSingleDir(string dir)
    {
        try
        {
            if (File.Exists(Path.Combine(dir, "libScePad.dll")) || File.Exists(Path.Combine(dir, "ScePad.dll")))
                return true;
            return Directory.EnumerateFiles(dir, "DualSense*.dll", SearchOption.TopDirectoryOnly).Any();
        }
        catch
        {
            return false;
        }
    }

    private static readonly HashSet<string> ExactSimRacingOrFlightStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "assettocorsa",
        "acs",
        "acs_x86",
        "acc",
        "AC2-Win64-Shipping",
        "AssettoCorsaEVO",
        "iRacingSim64DX11",
        "eurotrucks2",
        "amtrucks",
        "DirtRally",
        "dirtrally2",
        "WRC",
        "FlightSimulator",
        "FlightSimulator2024",
        "DCS",
        "AMS2AVX",
        "Automobilista2",
        "rFactor2",
        "LeMansUltimate",
        "X-Plane"
    };

    private static readonly string[] SubstringSimRacingOrFlightTokens =
    {
        "assettocorsa",
        "AC2-Win64-Shipping",
        "iRacingSim",
        "F1_2",
        "ForzaHorizon",
        "forza_gaming",
        "BeamNG",
        "eurotrucks2",
        "amtrucks",
        "DirtRally",
        "FlightSimulator"
    };

    private static readonly Regex SimRacingOrFlightTitleRx = new(
        @"(?i)(\bassetto\s*corsa\b|\biracing\b|\bf1\s*20\d\d\b|\bf1\s*2[0-9]\b|\bf1_2[0-9]?\b|\bforza\s*(?:horizon|motorsport)\b|\bforza_gaming\b|\bbeamng\b|\beuro\s*truck\s*simulator\b|\beurotrucks2\b|\bamerican\s*truck\s*simulator\b|\bamtrucks\b|\bdirt\s*rally\b|\bwrc\b|\bflight\s*simulator\b|\bdcs(?:\s*world)?\b|\bautomobilista\b|\brfactor\s*2\b|\ble\s*mans\s*ultimate\b|\bx-plane\b)",
        RegexOptions.Compiled);

    public static bool IsSimRacingOrFlightTitle(string? exeName, string? appName)
    {
        string cleanExe = (exeName ?? "").Trim().Trim('"');
        string cleanApp = (appName ?? "").Trim();

        if (!string.IsNullOrEmpty(cleanExe))
        {
            string stem = Path.GetFileNameWithoutExtension(cleanExe);
            if (!string.IsNullOrEmpty(stem))
            {
                if (ExactSimRacingOrFlightStems.Contains(stem))
                    return true;
                if (stem.StartsWith("WRC", StringComparison.OrdinalIgnoreCase))
                    return true;
                foreach (var tok in SubstringSimRacingOrFlightTokens)
                {
                    if (stem.Contains(tok, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
        }

        if (!string.IsNullOrEmpty(cleanApp))
        {
            if (ExactSimRacingOrFlightStems.Contains(cleanApp))
                return true;
            foreach (var tok in SubstringSimRacingOrFlightTokens)
            {
                if (cleanApp.Contains(tok, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if (SimRacingOrFlightTitleRx.IsMatch(cleanApp))
                return true;
        }

        return false;
    }

    public void AttachPeripheralEngine(UniversalPeripheralEngineService? peripheralEngine)
    {
        _peripheralEngine = peripheralEngine;
    }

    public void AttachHidHideGameSwitchHandler(Func<bool, string?, Task<object>>? handler)
    {
        _hidHideGameSwitchHandler = handler;
    }

    public void AttachPerGameAutoPilot(
        Func<List<JsonObject>> libraryGamesProvider,
        Func<(bool Is3dActive, string ActiveExe, string ActiveApp)> live3dOverlayDetector,
        Func<string> getGpuProfileFn,
        Func<string, Task<ExecResult>> setGpuProfileFn,
        Func<bool, string, bool> setAudioCompat16Fn,
        UniversalPeripheralEngineService? peripheralEngine = null)
    {
        _libraryGamesProvider = libraryGamesProvider;
        _live3dOverlayDetector = live3dOverlayDetector;
        _getGpuProfileFn = getGpuProfileFn;
        _setGpuProfileFn = setGpuProfileFn;
        _setAudioCompat16Fn = setAudioCompat16Fn;
        if (peripheralEngine != null)
            _peripheralEngine = peripheralEngine;
    }

    private void RefreshLibraryExeIndexIfNeeded()
    {
        if (_libraryGamesProvider == null) return;
        if (_libExeIndex.Count > 0 && (DateTime.UtcNow - _lastLibIndexBuildUtc).TotalMinutes < 3) return;

        try
        {
            var compatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Red Dead Redemption" };
            string afPath = Path.Combine(ProcessRunner.GameToolsDir, "audio-format-games.json");
            if (File.Exists(afPath))
            {
                try
                {
                    var gamesObj = JsonNode.Parse(File.ReadAllText(afPath))?["games"]?.AsObject();
                    if (gamesObj != null)
                    {
                        foreach (var kv in gamesObj)
                        {
                            string? nm = kv.Value?["name"]?.GetValue<string>();
                            if (!string.IsNullOrWhiteSpace(nm)) compatNames.Add(nm.Trim());
                        }
                    }
                }
                catch { }
            }

            var map = new Dictionary<string, List<PassiveGameEntry>>(StringComparer.OrdinalIgnoreCase);
            int totalEntries = 0;
            foreach (var g in _libraryGamesProvider())
            {
                if (!PlayniteParityService.PassiveEligible(g)) continue;
                string name = g["name"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;
                string dir = (g["dir"]?.ToString() ?? "").Trim().Trim('"').TrimEnd('\\', '/');
                string dirPrefix = string.IsNullOrWhiteSpace(dir) ? "" : (dir + "\\");
                string genres = string.Join(" ", (g["genres"] as JsonArray)?.Select(x => x?.ToString() ?? "") ?? Enumerable.Empty<string>());
                string blob = $"{name} {genres}";

                string eq = PassiveShooterRx.IsMatch(blob) ? "natural"
                    : PassiveRacerRx.IsMatch(blob) ? "racing"
                    : "cinematic";
                bool needsTuned = !PassiveLightweightRx.IsMatch(name);
                bool needs16Bit = compatNames.Any(cn =>
                    name.Equals(cn, StringComparison.OrdinalIgnoreCase)
                    || (cn.Equals("Red Dead Redemption", StringComparison.OrdinalIgnoreCase)
                        && name.Contains("Red Dead Redemption", StringComparison.OrdinalIgnoreCase)
                        && !name.Contains("2", StringComparison.OrdinalIgnoreCase)
                        && !name.Contains("Red Dead Redemption II", StringComparison.OrdinalIgnoreCase)));

                void AddStem(string? rawPath)
                {
                    if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains("://", StringComparison.Ordinal)) return;
                    string cleanFull=GameStart.Target(rawPath);
                    if (cleanFull.Length==0) return;
                    string stem = Path.GetFileNameWithoutExtension(cleanFull);
                    if (string.IsNullOrWhiteSpace(stem) || stem.Length < 2 || IgnoredHelperExeStems.Contains(stem)) return;
                    string effPrefix = dirPrefix;
                    if (string.IsNullOrEmpty(effPrefix) && File.Exists(cleanFull))
                    {
                        string? pd = Path.GetDirectoryName(cleanFull);
                        if (!string.IsNullOrWhiteSpace(pd)) effPrefix = pd.TrimEnd('\\', '/') + "\\";
                    }
                    if (string.IsNullOrEmpty(effPrefix)) return; // Require real directory prefix so system tools (e.g. voidtools Everything.exe) never collide with game Everything.exe!

                    if (!map.TryGetValue(stem, out var bucket))
                    {
                        bucket = new List<PassiveGameEntry>(1);
                        map[stem] = bucket;
                    }
                    if (!bucket.Any(x=>cleanFull.Equals(x.FullExePath,StringComparison.OrdinalIgnoreCase)))
                    {
                        bucket.Add(new PassiveGameEntry(stem, name, effPrefix, cleanFull, eq, needsTuned, needs16Bit,
                            GameSessionOptimizer.IsCompetitive(g),GameSessionOptimizer.IsLegacy(g),
                            g["steamDisplayProtected"]?.ToString().Equals("true",StringComparison.OrdinalIgnoreCase)==true ||
                            GamesCoopAndOverlaysService.KeepSteamProfileDefaults(g),GameSessionOptimizer.SharedConflict(g)));
                        totalEntries++;
                    }
                }

                AddStem(g["exe"]?.ToString());
            }

            _libExeIndex = map;
            _indexedLibraryExesCount = totalEntries;
            _lastLibIndexBuildUtc = DateTime.UtcNow;
            _indexError = "";
        }
        catch (Exception ex) { _indexError = ex.GetType().Name; }
    }

    private static string GetFastActivePowerPlanGuid()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg.exe", "/getactivescheme")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            string txt = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(2000);
            var m = Regex.Match(txt, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
            return m.Success ? m.Groups[1].Value.ToLowerInvariant() : "";
        }
        catch { return ""; }
    }

    public static volatile bool IsGpuTuned24x7LockedStatic;
    public static volatile bool IsAnyGameActiveStatic;
    private static string? _cachedUltimatePlanGuid;

    public static string ResolveMaxPerfPowerPlanGuid(string? target)
    {
        const string balGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
        const string highGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        const string ultGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        if (string.Equals(target, "balanced", StringComparison.OrdinalIgnoreCase))
            return balGuid;
        if (string.Equals(target, "high", StringComparison.OrdinalIgnoreCase))
            return highGuid;

        if (!string.IsNullOrEmpty(_cachedUltimatePlanGuid))
            return _cachedUltimatePlanGuid;

        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg.exe", "/list")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            string txt = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(2000);
            if (txt.Contains(ultGuid, StringComparison.OrdinalIgnoreCase))
            {
                _cachedUltimatePlanGuid = ultGuid;
                return ultGuid;
            }
            // Check any duplicated Ultimate Performance scheme by name
            foreach (var line in txt.Split('\n'))
            {
                if (line.Contains("Ultimate Performance", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("Ultimative Leistung", StringComparison.OrdinalIgnoreCase))
                {
                    var m = Regex.Match(line, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
                    if (m.Success)
                    {
                        _cachedUltimatePlanGuid = m.Groups[1].Value.ToLowerInvariant();
                        return _cachedUltimatePlanGuid;
                    }
                }
            }
            // Duplicate Ultimate Performance from Microsoft's built-in hidden template if not yet unlocked
            using var dup = Process.Start(new ProcessStartInfo("powercfg.exe", $"-duplicatescheme {ultGuid}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            string dupTxt = dup?.StandardOutput.ReadToEnd() ?? "";
            dup?.WaitForExit(2500);
            var dm = Regex.Match(dupTxt, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
            if (dm.Success)
            {
                _cachedUltimatePlanGuid = dm.Groups[1].Value.ToLowerInvariant();
                return _cachedUltimatePlanGuid;
            }
        }
        catch { }
        return highGuid;
    }

    public static void EnforceZeroSleepPowerSubSettingsSilent(bool pinCpuMin100 = false)
    {
        try
        {
            bool isDualCcdX3d = UniversalPlatformResolver.IsDualCcdAsymmetricX3dProcessor();
            int minProcPct = pinCpuMin100 ? 100 : (UniversalPlatformResolver.IsModernCppcProcessor() ? 5 : 100);
            var cmds = new List<string>
            {
                "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100",                                            // Max Processor State = 100%
                "/setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0",  // USB Selective Suspend = Disabled
                "/setacvalueindex SCHEME_CURRENT 501a4d13-42af-4429-9fd1-a8218c268e20 ee12f906-d277-404b-b6da-e5fa1a576df5 0",  // PCIe ASPM Link State Power Management = Off
                "/setacvalueindex SCHEME_CURRENT 0012ee47-9041-4b5d-9b77-535fba8b1442 6738e2c4-e8a5-4a42-b16a-e040e769756e 0",  // Primary NVMe / Disk Idle Turn Off = Never
                "/setacvalueindex SCHEME_CURRENT 19cbb8fa-5279-450e-9fac-8a3d5fedd0c1 12bbebe6-58d6-4636-95bb-3217ef867c1a 0",  // Wireless Adapter Power Saving = Maximum Performance
            };
            if (!isDualCcdX3d)
            {
                // Single-CCD Ryzen, Intel SpeedShift & Desktop CPUs: 100% Core Unpark + Aggressive Boost + EPP 0.
                // (On Dual-CCD 7900/7950/9900/9950X3D we intentionally preserve Windows Core Parking so amd3dvcacheSvc parks CCD1 in games!)
                cmds.Add("/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR CPMINCORES 100");
                cmds.Add($"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN {minProcPct}");
                cmds.Add("/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE 2");
                cmds.Add("/setacvalueindex SCHEME_CURRENT 54533251-82be-4824-96c1-47b60b740d00 36687f9e-e3a5-4dbf-b1dc-15eb381c6863 0");
            }
            cmds.Add("/setactive SCHEME_CURRENT");
            foreach (var args in cmds)
            {
                using var p = Process.Start(new ProcessStartInfo("powercfg.exe", args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                p?.WaitForExit(2000);
            }
        }
        catch { }
    }

    private static void SetPowerPlanGuidSilent(string guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg.exe", $"/setactive {guid}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(2500);
        }
        catch { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, IntPtr lpDevMode);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string lpLibFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void RtssUpdateProfilesDelegate();

    public static string DetectActiveRtssDisplayToken()
    {
        IntPtr p = Marshal.AllocHGlobal(512);
        try
        {
            for (int i = 0; i < 512; i++) Marshal.WriteByte(p, i, 0);
            Marshal.WriteInt16(p, 68, 220);
            if (!EnumDisplaySettingsW(null, -1, p)) return "";
            int w = Marshal.ReadInt32(p, 172);
            int h = Marshal.ReadInt32(p, 176);
            int hz = Marshal.ReadInt32(p, 184);
            if (w == 1920 && h == 1080 && hz is >=479 and <=480) return "FHD480";
            if (w == 3840 && h == 2160 && hz is >=239 and <=240) return "4K240";
            if (w == 3840 && h == 2160 && hz is >=119 and <=120 && NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode=="TV") return "TV120";
            if (hz >= 50 && hz <= 1000) return $"VRR_{hz}HZ";
            return $"{w}x{h}@{hz}";
        }
        catch { return ""; }
        finally { Marshal.FreeHGlobal(p); }
    }

    public static bool IsRecognizedRtssModeToken(string? dispToken)
    {
        if (string.IsNullOrWhiteSpace(dispToken)) return false;
        if (dispToken is "4K240" or "FHD480" or "TV120" or "UNCAPPED_SAFE" or "UNCAPPED_ALL") return true;
        return Regex.IsMatch(dispToken, @"^(VRR_[0-9]{2,4}HZ|CUSTOM_[0-9]{1,4}FPS)$", RegexOptions.CultureInvariant);
    }

    public static string NormalizeRtssPolicyMode(string? raw)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant();
        return s is "auto_vrr" or "uncapped_safe" or "uncapped_all" or "custom_fps" ? s : "auto_vrr";
    }

    public static string NormalizeRtssWhenDisabledMode(string? raw)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant();
        return s is "uncapped_safe" or "uncapped_all" or "leave_as_is" ? s : "uncapped_safe";
    }

    public static string ResolveEffectiveRtssModeToken(EqCinemaWatcherConfig eq, string? detectedDisplayToken = null)
    {
        if (!eq.AutoRtssDisplaySync)
        {
            string dis = NormalizeRtssWhenDisabledMode(eq.RtssWhenDisabledMode);
            if (dis == "leave_as_is") return "";
            return dis == "uncapped_all" ? "UNCAPPED_ALL" : "UNCAPPED_SAFE";
        }
        string pol = NormalizeRtssPolicyMode(eq.RtssVrrPolicyMode);
        return pol switch
        {
            "uncapped_safe" => "UNCAPPED_SAFE",
            "uncapped_all" => "UNCAPPED_ALL",
            "custom_fps" => $"CUSTOM_{Math.Clamp(eq.RtssCustomGlobalFps <= 0 ? 230 : eq.RtssCustomGlobalFps, 1, 1000)}FPS",
            _ => !string.IsNullOrWhiteSpace(detectedDisplayToken) ? detectedDisplayToken : DetectActiveRtssDisplayToken()
        };
    }

    public static int ComputeUniversalVrrCap(int hz)
    {
        if (hz <= 0) return 230;
        if (hz < 75) return hz;
        if (hz is >= 119 and <= 121) return 116;
        if (hz is >= 239 and <= 241) return 230;
        if (hz is >= 479 and <= 481) return 460;
        return (int)Math.Round(hz * (230.0 / 240.0));
    }

    public static int ResolvePerGameVrrCap(int cap240, int cap480, int cap120, string chosenToken, int globalWant)
    {
        if (chosenToken.Equals("UNCAPPED_ALL", StringComparison.OrdinalIgnoreCase)) return 0;
        int maxPreset = Math.Max(cap240, Math.Max(cap480, cap120));
        if (chosenToken.Equals("UNCAPPED_SAFE", StringComparison.OrdinalIgnoreCase))
            return (maxPreset > 0 && maxPreset < 460) ? maxPreset : 0;
        if (chosenToken.Equals("4K240", StringComparison.OrdinalIgnoreCase)) return cap240;
        if (chosenToken.Equals("FHD480", StringComparison.OrdinalIgnoreCase)) return cap480;
        if (chosenToken.Equals("TV120", StringComparison.OrdinalIgnoreCase)) return cap120;
        if (globalWant == 0) return 0;
        if (cap240 == 0 && cap480 == 0) return 0;
        if (maxPreset > 0 && maxPreset < 460)
            return Math.Min(globalWant, maxPreset);
        return globalWant;
    }

    public static void EnsureRtssCapsTableSeeded()
    {
        try
        {
            string gtDir = ProcessRunner.GameToolsDir;
            if (string.IsNullOrWhiteSpace(gtDir)) return;
            string rootTable = Path.Combine(gtDir, "rtss-caps.json");
            if (File.Exists(rootTable)) return;

            string[] templates =
            {
                Path.Combine(AppContext.BaseDirectory, "scripts", "templates", "rtss-caps.template.json"),
                Path.Combine(gtDir, "ControlCenter", "scripts", "templates", "rtss-caps.template.json")
            };
            string? src = templates.FirstOrDefault(File.Exists);
            if (string.IsNullOrWhiteSpace(src)) return;

            string raw = File.ReadAllText(src);
            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(rootTable, raw, utf8);
            string sysState = Path.Combine(gtDir, "SystemState");
            Directory.CreateDirectory(sysState);
            File.WriteAllText(Path.Combine(sysState, "rtss-caps.json"), raw, utf8);
        }
        catch { }
    }

    public static string ResolveRtssInstallDir()
    {
        try
        {
            using var rk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Unwinder\RTSS");
            string? regDir = rk?.GetValue("InstallDir") as string;
            if (!string.IsNullOrWhiteSpace(regDir) && Directory.Exists(regDir))
                return regDir;
        }
        catch { }
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string fallback = Path.Combine(pf86, "RivaTuner Statistics Server");
        return Directory.Exists(fallback) ? fallback : "";
    }

    public static bool ReloadRtssHooksProfilesLive()
    {
        try
        {
            if (Process.GetProcessesByName("RTSS").Length == 0) return false;
            string rtssDir = ResolveRtssInstallDir();
            if (string.IsNullOrWhiteSpace(rtssDir)) return false;
            string dllPath = Path.Combine(rtssDir, "RTSSHooks64.dll");
            if (!File.Exists(dllPath)) return false;
            IntPtr hMod = LoadLibraryW(dllPath);
            if (hMod == IntPtr.Zero) return false;
            IntPtr fn = GetProcAddress(hMod, "UpdateProfiles");
            if (fn == IntPtr.Zero) return false;
            var call = Marshal.GetDelegateForFunctionPointer<RtssUpdateProfilesDelegate>(fn);
            call();
            return true;
        }
        catch { return false; }
    }

    public static int ExpectedGlobalVrrCapForToken(string? dispToken)
    {
        string upper = (dispToken ?? "").ToUpperInvariant();
        if (upper is "UNCAPPED_SAFE" or "UNCAPPED_ALL") return 0;
        if (upper == "FHD480") return 460;
        if (upper == "TV120") return 116;
        if (upper == "4K240") return 230;
        var cm = Regex.Match(upper, @"^CUSTOM_([0-9]{1,4})FPS$");
        if (cm.Success && int.TryParse(cm.Groups[1].Value, out int cfps))
            return Math.Clamp(cfps, 0, 1000);
        var m = Regex.Match(upper, @"^VRR_([0-9]{2,4})HZ$");
        if (m.Success && int.TryParse(m.Groups[1].Value, out int hz))
            return ComputeUniversalVrrCap(hz);
        return 230;
    }

    public static (
        bool RtssInstalled,
        bool RtssRunning,
        string ActiveToken,
        string EffectiveToken,
        int ExpectedGlobalCap,
        int? CurrentGlobalCap,
        int? CurrentPassiveWait,
        bool TaskRegistered,
        bool AdminScriptHealthy,
        string AdminScriptPath,
        string Summary) InspectRtssVrrState(EqCinemaWatcherConfig? eqOverride = null)
    {
        string rtssDir = ResolveRtssInstallDir();
        bool installed = !string.IsNullOrWhiteSpace(rtssDir) && Directory.Exists(Path.Combine(rtssDir, "Profiles"));
        bool running = Process.GetProcessesByName("RTSS").Length > 0;
        string tok = DetectActiveRtssDisplayToken();
        var eq = eqOverride ?? _activeWatchersInstance?.GetConfigSnapshot().EqCinema ?? new EqCinemaWatcherConfig();
        string effTok = ResolveEffectiveRtssModeToken(eq, tok);
        string targetTok = !string.IsNullOrWhiteSpace(effTok) ? effTok : tok;
        int expected = ExpectedGlobalVrrCapForToken(targetTok);

        int? curLimit = null;
        int? curPw = null;
        if (installed)
        {
            string globalPath = Path.Combine(rtssDir, "Profiles", "Global");
            if (File.Exists(globalPath))
            {
                try
                {
                    string raw = Encoding.Latin1.GetString(File.ReadAllBytes(globalPath));
                    var sec = Regex.Match(raw, @"(?ms)^\[Framerate\][ \t]*\r?\n(?<body>.*?)(?=^\[|\z)");
                    if (sec.Success)
                    {
                        var lm = Regex.Match(sec.Groups["body"].Value, @"(?m)^Limit=(?<v>[0-9]{1,5})[ \t]*\r?$");
                        if (lm.Success && int.TryParse(lm.Groups["v"].Value, out int lv)) curLimit = lv;
                        var pwm = Regex.Match(sec.Groups["body"].Value, @"(?m)^PassiveWait=(?<v>[0-9]+)[ \t]*\r?$");
                        if (pwm.Success && int.TryParse(pwm.Groups["v"].Value, out int pwv)) curPw = pwv;
                    }
                }
                catch { }
            }
        }

        string adminScript = RtssTaskScript;
        bool scriptHealthy = InstalledRtssScriptCurrent();

        bool taskOk = CheckRtssCapsTaskExists();
        if (!installed)
        {
            return (false, false, tok, targetTok, expected, null, null, taskOk, scriptHealthy, adminScript,
                "RTSS not installed — PresentMon fallback active for FPS telemetry.");
        }

        bool leaveAsIs = !eq.AutoRtssDisplaySync && NormalizeRtssWhenDisabledMode(eq.RtssWhenDisabledMode) == "leave_as_is";
        bool modeRecognized = IsRecognizedRtssModeToken(targetTok);
        bool capAligned = leaveAsIs || !modeRecognized || (curLimit == expected && (expected == 0 || (curPw ?? 0) == 0));
        string modeLabel = tok switch
        {
            "FHD480" => "1080p 480 Hz",
            "4K240" => "4K 240 Hz",
            "TV120" => "TV 4K 120 Hz",
            _ when tok.StartsWith("VRR_", StringComparison.OrdinalIgnoreCase) && tok.EndsWith("HZ", StringComparison.OrdinalIgnoreCase)
                => $"{tok[4..^2]} Hz Display",
            _ => string.IsNullOrWhiteSpace(tok) ? "Desktop" : tok
        };

        string targetLabel = targetTok switch
        {
            "UNCAPPED_SAFE" => "Uncapped (0 FPS • 60/120 Physics Safe)",
            "UNCAPPED_ALL" => "Uncapped Everywhere (0 FPS)",
            _ when targetTok.StartsWith("CUSTOM_", StringComparison.OrdinalIgnoreCase) => $"Custom {expected} FPS",
            _ => $"{expected} FPS VRR"
        };

        string summary;
        if (!scriptHealthy)
        {
            summary = $"One-time UAC upgrade needed for Set-RtssCaps.ps1 ({modeLabel}: Global={curLimit?.ToString() ?? "?"}, target={targetLabel})";
        }
        else if (leaveAsIs)
        {
            summary = $"RTSS Auto-Sync Paused (Manual RTSS Global={curLimit?.ToString() ?? "?"} FPS left untouched)";
        }
        else if (capAligned)
        {
            summary = $"RTSS Active ({modeLabel} -> {targetLabel} • Precision PassiveWait=0{(running ? " • RTSS Live" : "")})";
        }
        else
        {
            summary = $"RTSS Drift ({modeLabel}: Global={curLimit?.ToString() ?? "?"} vs target {targetLabel})";
        }

        return (installed, running, tok, targetTok, expected, curLimit, curPw, taskOk, scriptHealthy, adminScript, summary);
    }

    private static bool? _hasRtssCapsTaskCache;
    public static void InvalidateRtssCapsTaskCache() => _hasRtssCapsTaskCache = null;

    private static bool CheckRtssCapsTaskExists()
    {
        try
        {
            if (!_hasRtssCapsTaskCache.HasValue)
            {
                using var q = Process.Start(new ProcessStartInfo("schtasks.exe", "/query /tn \"GameTools-RtssCaps\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                });
                q?.WaitForExit(2000);
                _hasRtssCapsTaskCache = q?.ExitCode == 0;
            }
            return _hasRtssCapsTaskCache == true;
        }
        catch { return false; }
    }

    // The protected task owns write history. A second writer would turn a later
    // display switch into a false custom override or overwrite a pinned profile.
    private static bool HasRtssWriteHistory()
    {
        using var machine = Microsoft.Win32.RegistryKey.OpenBaseKey(
            Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
        using var state = machine.OpenSubKey(@"SOFTWARE\UltimateControlCenter\RtssCaps\LastAppliedV1");
        return state != null;
    }

    internal static bool RequiresRtssTask(string token, bool managed) =>
        managed || Regex.IsMatch(token, @"^VRR_0*64HZ$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool TrySyncUserWritableRtssProfilesDirect(string mode,bool includeExclusions=true)
    {
        try
        {
            string rtssDir = ResolveRtssInstallDir();
            if (string.IsNullOrWhiteSpace(rtssDir)) return false;
            string profDir = Path.Combine(rtssDir, "Profiles");
            string globalPath = Path.Combine(profDir, "Global");
            if (!File.Exists(globalPath)) return false;

            string chosen = IsRecognizedRtssModeToken(mode) ? mode : DetectActiveRtssDisplayToken();
            if (!IsRecognizedRtssModeToken(chosen) || RequiresRtssTask(chosen, HasRtssWriteHistory())) return false;
            int globalWant = ExpectedGlobalVrrCapForToken(chosen);

            if (!PcProfileManager.PortableIsolatedMode)
                EnsureRtssCapsTableSeeded();

            // Quick write-permission probe on Global; if RTSS lives in Program Files (x86) without elevation, fall through cleanly to scheduled task
            byte[] gBytes = File.ReadAllBytes(globalPath);
            string gText = Encoding.Latin1.GetString(gBytes);
            string gUpdated = RewriteRtssProfileLimitAndPrecision(gText, globalWant);
            if (!string.Equals(gText, gUpdated, StringComparison.Ordinal))
                File.WriteAllBytes(globalPath, Encoding.Latin1.GetBytes(gUpdated));

            string tablePath = Path.Combine(ProcessRunner.GameToolsDir, "rtss-caps.json");
            if (!File.Exists(tablePath))
                tablePath = Path.Combine(ProcessRunner.GameToolsDir, "SystemState", "rtss-caps.json");
            if (File.Exists(tablePath))
            {
                var root = JsonNode.Parse(File.ReadAllText(tablePath))?.AsObject();
                var caps = root?["caps"]?.AsArray();
                if (caps != null)
                {
                    foreach (var c in caps.OfType<JsonObject>())
                    {
                        string file = c["file"]?.GetValue<string>() ?? "";
                        if (!file.EndsWith(".exe.cfg",StringComparison.OrdinalIgnoreCase) || file!=Path.GetFileName(file) ||
                            GameCapProfiles.Count(Path.GetFileNameWithoutExtension(file))!=1) continue;
                        int c240 = c["limits"]?["4K240"]?.GetValue<int>() ?? globalWant;
                        int c480 = c["limits"]?["FHD480"]?.GetValue<int>() ?? globalWant;
                        int c120 = c["limits"]?["TV120"]?.GetValue<int>() ?? Math.Min(116, globalWant);
                        int want = ResolvePerGameVrrCap(c240, c480, c120, chosen, globalWant);
                        string pFile = Path.Combine(profDir, file);
                        if (!File.Exists(pFile)) continue;
                        string pText = Encoding.Latin1.GetString(File.ReadAllBytes(pFile));
                        if (Regex.IsMatch(pText, @"(?m)^EnableHooking=0[ \t]*\r?$")) continue;
                        string pUpd = RewriteRtssProfileLimitAndPrecision(pText, want);
                        if (!string.Equals(pText, pUpd, StringComparison.Ordinal))
                            File.WriteAllBytes(pFile, Encoding.Latin1.GetBytes(pUpd));
                    }
                }
            }
            if(includeExclusions)EnsureMediaPlayerRtssExclusionsInDir(profDir);
            ReloadRtssHooksProfilesLive();
            return true;
        }
        catch { return false; }
    }

    public static readonly string[] MediaPlayerRtssExclusions =
    {
        "mpv.exe.cfg",
        "vlc.exe.cfg",
        "mpc-hc64.exe.cfg",
        "mpc-hc.exe.cfg",
        "mpc-be64.exe.cfg",
        "kodi.exe.cfg",
        "PotPlayerMini64.exe.cfg",
        "JellyfinMediaPlayer.exe.cfg"
    };

    public static int EnsureMediaPlayerRtssExclusionsInDir(string profDir)
    {
        if (string.IsNullOrWhiteSpace(profDir) || !Directory.Exists(profDir)) return 0;
        const string content = "[Hooking]\r\nEnableHooking=0\r\n[OSD]\r\nEnableOSD=0\r\n[Framerate]\r\nLimit=0\r\n";
        int wrote = 0;
        foreach (var fileName in MediaPlayerRtssExclusions)
        {
            string full = Path.Combine(profDir, fileName);
            try
            {
                if (File.Exists(full))
                {
                    string existing = Encoding.Latin1.GetString(File.ReadAllBytes(full));
                    if (Regex.IsMatch(existing, @"(?m)^EnableHooking\s*=\s*0[ \t]*\r?$")) continue;
                }
                File.WriteAllBytes(full, Encoding.Latin1.GetBytes(content));
                wrote++;
            }
            catch { }
        }
        return wrote;
    }

    private static string RewriteRtssProfileLimitAndPrecision(string text, int wantLimit)
    {
        return Regex.Replace(
            text,
            @"(?ms)(^\[Framerate\][ \t]*\r?\n)(?<body>.*?)(?=^\[|\z)",
            m =>
            {
                string body = Regex.Replace(m.Groups["body"].Value, @"(?m)^Limit=[0-9]{1,5}([ \t]*\r?)$", $"Limit={wantLimit}$1");
                body = Regex.Replace(body, @"(?m)^PassiveWait=[0-9]+([ \t]*\r?)$", "PassiveWait=0$1");
                return m.Groups[1].Value + body;
            });
    }

    private static string RtssTaskScript => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "GameTools-System", "Set-RtssCaps.ps1");

    // A first run can stop at the physical display check, before LastAppliedV1 exists.
    // Assess the installed script independently of profile ownership and reject old copies.
    internal static bool MatchesRtssScript(string installed, string bundled) =>
        bundled.Contains("if (-not (Test-RtssDisplayMode $chosen))", StringComparison.Ordinal) &&
        bundled.Contains("LastAppliedV1", StringComparison.Ordinal) &&
        installed.ReplaceLineEndings("\n").Equals(bundled.ReplaceLineEndings("\n"), StringComparison.Ordinal);

    private static bool InstalledRtssScriptCurrent()
    {
        try
        {
            string bundled = Path.Combine(AppContext.BaseDirectory, "scripts", "Set-RtssCaps.ps1");
            return File.Exists(RtssTaskScript) && File.Exists(bundled) &&
                MatchesRtssScript(File.ReadAllText(RtssTaskScript), File.ReadAllText(bundled));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return false; }
    }

    // Only the installed action accepts a verified mode. Running schtasks /run would
    // lose Arg0 and would only tell us whether the task was submitted.
    internal static bool MatchesRtssAction(string executable, string arguments, string script)
    {
        string host = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return executable.Equals(host, StringComparison.OrdinalIgnoreCase) &&
            arguments.Equals($"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" $(Arg0)",
                StringComparison.OrdinalIgnoreCase);
    }

    internal static bool? RtssTaskCompletion(string previousRun, string lastRun, int state, int result)
    {
        // TASK_STATE_READY means no queued or running instance. The last result alone
        // could still be from a successful run on the previous display.
        if (state != 3 || string.IsNullOrWhiteSpace(lastRun) || lastRun == previousRun) return null;
        return result == 0;
    }

    private static readonly Lock RtssTaskLock = new();
    private static bool RunRtssTaskAndWait(string mode)
    {
        if (!RtssTaskLock.TryEnter()) return false;
        try
        {
            if (!InstalledRtssScriptCurrent()) return false;
            var scheduler = Type.GetTypeFromProgID("Schedule.Service");
            if (scheduler == null) return false;
            dynamic? service = Activator.CreateInstance(scheduler);
            if (service == null) return false;
            service.Connect();
            dynamic folder = service.GetFolder("\\");
            const string taskName = "GameTools-RtssCaps";
            dynamic task = folder.GetTask(taskName);
            if ((int)task.State != 3) return false;
            dynamic actions = task.Definition.Actions;
            if ((int)actions.Count != 1) return false;
            dynamic action = actions.Item(1);
            if ((int)action.Type != 0 || !MatchesRtssAction((string)action.Path, (string)action.Arguments, RtssTaskScript)) return false;
            string previous = Convert.ToString((object)task.LastRunTime, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            if (task.Run(mode) == null) return false;
            long deadline = Environment.TickCount64 + 10000;
            do
            {
                Thread.Sleep(200);
                dynamic current = folder.GetTask(taskName);
                string last = Convert.ToString((object)current.LastRunTime, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                if (RtssTaskCompletion(previous, last, (int)current.State, (int)current.LastTaskResult) is bool success)
                    return success;
            }
            while (Environment.TickCount64 < deadline);
            return false;
        }
        catch (Exception) { return false; }
        finally { RtssTaskLock.Exit(); }
    }

    public static bool TryTriggerRtssCapsSyncTask(string mode = "auto", bool scheduleLiveHookReload = true)
    {
        if (PcProfileManager.PortableIsolatedMode) return false;
        EnsureRtssCapsTableSeeded();
        string argMode = IsRecognizedRtssModeToken(mode) ? mode : "auto";
        // TrySyncUserWritableRtssProfilesDirect already refuses managed limits and
        // unconfirmed 64 Hz modes. Only the current protected script may handle those.
        if (TrySyncUserWritableRtssProfilesDirect(argMode)) return true;
        if (!RunRtssTaskAndWait(argMode)) return false;
        if (scheduleLiveHookReload) ReloadRtssHooksProfilesLive();
        return true;
    }

    private volatile bool _padLoopAlive;
    private volatile bool _mouseModeActive;
    private volatile int _connectedXInputCount;
    private volatile int _sonyNintendoCount;
    private string _lastChordAction = "";

    // Cached esports-480hz-games.json
    private DateTime _esportsJsonMtime = DateTime.MinValue;
    private bool _esportsJsonEnabled = true;
    private List<string> _esportsJsonProcs = new();

    // Cached legacy task state (to keep GET /api/watchers/status snappy)
    private DateTime _taskCacheUtc = DateTime.MinValue;
    private List<object> _cachedTasks = new();

    private string? _watcherRecovery;
    private readonly Lock _loginLock=new();
    private string ConfigPath => Path.Combine(ProcessRunner.GameToolsDir, "watchers-config.json");

    public NativeAutomationWatchersService(ProcessRunner runner)
    {
        _runner = runner;
        _activeWatchersInstance = this;
        _config = LoadConfigInternal();
    }

    public WatchersConfig GetConfigSnapshot()
    {
        lock (_cfgLock)
        {
            string raw = JsonSerializer.Serialize(_config, JsonOpts);
            return JsonSerializer.Deserialize<WatchersConfig>(raw, JsonOpts) ?? new WatchersConfig();
        }
    }

    public void Start(bool headlessOrIsolated)
    {
        _headlessOrIsolated = headlessOrIsolated;
        if (headlessOrIsolated) return; // Never steal global hotkeys, blank real displays, or poll HID during automated tests

        // v7.90: Auto-enable Windows login startup on FIRST run (friends zero-config!),
        // and permanently respect the user's choice once they toggle it OFF!
        try
        {
            using var rk=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath,false);
            string? existing=rk?.GetValue(RunValueName) as string;
            var check=InspectLoginTask();
            string? task=check.Command;
            bool preserve = _watcherRecovery!=null || RunStartupBlocked() || check.State is not ("missing" or "active");
            if(!preserve && !_config.AutoStartDefaultApplied && _config.AutoStartOnLogin && task==null)
            {
                if(existing==null || OurLoginCommand(existing))
                    SetAutoStartEnabled(true,existing==null?_config.StartInTray:IsTrayCommand(existing));
            }
            else if(!preserve && task==null && _config.AutoStartOnLogin && existing!=null && OurLoginCommand(existing) &&
                    !_config.LoginFallback)
                SetAutoStartEnabled(true,IsTrayCommand(existing));
            else if(!preserve && task!=null && existing!=null && string.Equals(task,existing,StringComparison.OrdinalIgnoreCase) && ReadLoginTask()==task)
            {
                using var writable=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath,true);
                if(writable?.GetValue(RunValueName) as string==existing)writable.DeleteValue(RunValueName,false);
            }
        }
        catch { }

        lock (_cfgLock)
        {
            if (_started || !_config.UseNativeWatchers) return;
            _started = true;
        }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _oledThread = new Thread(() => RunOledStaLoop(ct))
        {
            IsBackground = true,
            Name = "UCC-NativeOledShield"
        };
        _oledThread.SetApartmentState(ApartmentState.STA);
        _oledThread.Start();

        _sessionTask = Task.Run(() => RetryWatcherAsync(RunForegroundLoopAsync, ex => RecordWatcherFault("foreground", ex), ct), ct);
        _eqTask = Task.Run(() => RetryWatcherAsync(RunEqCinemaLoopAsync, ex => RecordWatcherFault("eq-cinema", ex), ct), ct);
        _padTask = Task.Run(() => RunControllerLoopAsync(ct), ct);

        _runner.Log("Watchers", "Started unified native C# automation engine (OLED Shield + Auto EQ/Cinema/480Hz + Controller Couch Listener)");
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Thread? oledThread;
        lock (_cfgLock)
        {
            if (!_started) return;
            _started = false;
            cts = _cts;
            _cts = null;
            oledThread = _oledThread;
            _oledThread = null;
        }

        try { cts?.Cancel(); } catch { }
        try { _setAudioCompat16Fn?.Invoke(false, ""); } catch { }
        try { oledThread?.Join(2500); } catch { }
        try { cts?.Dispose(); } catch { }

        _oledLoopAlive = false;
        _oledBlanked = false;
        _hotkeyRegistered = false;
        _eqLoopAlive = false;
        _padLoopAlive = false;
        _mouseModeActive = false;
    }

    private volatile string _customMouseChord = "Back+L3";

    public string GetMouseChord()
    {
        lock (_cfgLock) return string.IsNullOrWhiteSpace(_config.Controller.MouseChord) ? "Back+L3" : _config.Controller.MouseChord;
    }

    public void SetMouseChord(string mouseChord)
    {
        if (string.IsNullOrWhiteSpace(mouseChord)) return;
        string trimmed = mouseChord.Trim();
        lock (_cfgLock)
        {
            EnsureWatcherWritable();
            _config.Controller.MouseChord = trimmed;
            _config.Controller.MouseModeEnabled = !trimmed.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
            _customMouseChord = trimmed;
            SaveConfigInternal(_config);
        }
    }

    public void SetEqCinemaEnabled(bool enabled)
    {
        lock (_cfgLock)
        {
            EnsureWatcherWritable();
            _config.EqCinema.Enabled = enabled;
            SaveConfigInternal(_config);
        }
    }

    public void SetControllerEnabled(bool enabled)
    {
        lock (_cfgLock)
        {
            EnsureWatcherWritable();
            _config.Controller.Enabled = enabled;
            SaveConfigInternal(_config);
        }
    }

    public void SyncFromMasterMatrix(bool oledEnabled, bool autoPilotEnabled, bool controllerEnabled, string mouseChord)
    {
        lock (_cfgLock)
        {
            EnsureWatcherWritable();
            _config.Oled.Enabled = oledEnabled;
            _config.EqCinema.Enabled = autoPilotEnabled;
            _config.Controller.Enabled = controllerEnabled;
            if (!string.IsNullOrWhiteSpace(mouseChord))
            {
                string trimmed = mouseChord.Trim();
                _config.Controller.MouseChord = trimmed;
                _config.Controller.MouseModeEnabled = !trimmed.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
                _customMouseChord = trimmed;
            }
            SaveConfigInternal(_config);
        }
        if (!oledEnabled && _oledBlanked) Interlocked.Exchange(ref _forceUnblankRequest, 1);
    }

    public void Dispose() => Stop();

    internal static void MigrateWatcherChoices(EqCinemaWatcherConfig eq)
    {
        if(eq.TuningChoicesVersion>=11)return;
        // v10 shipped these as enabled without recording a user choice.
        // Leave the user's lists, plan, custom caps and exclusions available.
        eq.AutoGpuProfilePerGame=eq.AutoPowerPlanPerGame=eq.LockGpuTuned24x7=eq.LockMaxPerformancePowerPlan=false;
        eq.AutoRtssDisplaySync=eq.AutoEsports480Hz=eq.AutoControllerMapping=false;
        eq.AutoAudioCompatPerGame=eq.AutoGenreEq=eq.CinemaDarkLighting=eq.LgTvFilmmakerMode=false;
        eq.RtssWhenDisabledMode="leave_as_is";
        eq.TuningChoicesVersion=11;
    }

    internal static (WatchersConfig Config,string? Recovery) ReadWatcherFile(string path)
    {
        static WatchersConfig? Read(string file)
        {
            try
            {
                string json=File.ReadAllText(file);
                using var doc=JsonDocument.Parse(json);
                if(doc.RootElement.ValueKind!=JsonValueKind.Object || !doc.RootElement.EnumerateObject().Any(p=>
                    typeof(WatchersConfig).GetProperties().Any(v=>v.Name.Equals(p.Name,StringComparison.OrdinalIgnoreCase))))return null;
                var cfg=JsonSerializer.Deserialize<WatchersConfig>(json,JsonOpts);
                return cfg==null?null:NormalizeConfig(cfg);
            }
            catch{return null;}
        }
        if(!File.Exists(path) && !File.Exists(path+".prev") && !Directory.Exists(path))return (NormalizeConfig(new()),null);
        if(Read(path) is {} current)return (current,null);
        var previous=Read(path+".prev");
        var safe=previous??NormalizeConfig(new(){UseNativeWatchers=false,AutoStartOnLogin=false,AutoStartDefaultApplied=true});
        return (safe,previous!=null?"Watcher settings are damaged. The previous copy is in use. Review it and save to recover. Windows startup was left unchanged.":
            "Watcher settings could not be read. Automation is paused. Review the defaults and save to recover. Windows startup was left unchanged.");
    }

    private WatchersConfig LoadConfigInternal()
    {
        var (cfg,recovery)=ReadWatcherFile(ConfigPath);
        _watcherRecovery=recovery;
        if(recovery!=null)_runner.Log("Watchers",recovery);
        MigrateWatcherChoices(cfg.EqCinema);
        // Earlier defaults did not distinguish an intentional auto-start.
        if (!cfg.Controller.Ds4StartupReviewed)cfg.Controller.AutoStartDs4Windows=false;
        IsGpuTuned24x7LockedStatic = cfg.EqCinema.LockGpuTuned24x7;
        _customMouseChord = string.IsNullOrWhiteSpace(cfg.Controller.MouseChord) ? "Back+L3" : cfg.Controller.MouseChord;
        return cfg;
    }

    private static WatchersConfig NormalizeConfig(WatchersConfig c)
    {
        c.Oled ??= new OledWatcherConfig();
        c.Oled.DesktopIdleSeconds = Math.Clamp(c.Oled.DesktopIdleSeconds, 30, 3600);
        c.Oled.FullscreenIdleSeconds = Math.Clamp(c.Oled.FullscreenIdleSeconds, 60, 7200);
        c.Oled.AudioSilenceBufferSeconds = Math.Clamp(c.Oled.AudioSilenceBufferSeconds, 0, 1800);
        c.Oled.PollIntervalMs = Math.Clamp(c.Oled.PollIntervalMs, 1000, 15000);
        c.Oled.AudioThreshold = Math.Clamp(c.Oled.AudioThreshold, 0.0001f, 0.1f);

        c.EqCinema ??= new EqCinemaWatcherConfig();
        c.EqCinema.PollIntervalSeconds = Math.Clamp(c.EqCinema.PollIntervalSeconds, 1, 15);
        c.EqCinema.RtssVrrPolicyMode = NormalizeRtssPolicyMode(c.EqCinema.RtssVrrPolicyMode);
        c.EqCinema.RtssCustomGlobalFps = Math.Clamp(c.EqCinema.RtssCustomGlobalFps <= 0 ? 230 : c.EqCinema.RtssCustomGlobalFps, 1, 1000);
        c.EqCinema.RtssWhenDisabledMode = NormalizeRtssWhenDisabledMode(c.EqCinema.RtssWhenDisabledMode);
        c.EqCinema.Shooters = CleanList(c.EqCinema.Shooters);
        c.EqCinema.Racers = CleanList(c.EqCinema.Racers);
        c.EqCinema.MoviePlayers = CleanList(c.EqCinema.MoviePlayers);
        c.EqCinema.Cinematic = CleanList(c.EqCinema.Cinematic);

        c.Controller ??= new ControllerWatcherConfig();
        if (string.IsNullOrWhiteSpace(c.Controller.MouseChord)) c.Controller.MouseChord = "Back+L3";
        c.Controller.TvToggleHoldSeconds = Math.Clamp(c.Controller.TvToggleHoldSeconds, 0.8, 4.0);
        c.Controller.ReplayHoldMs = Math.Clamp(c.Controller.ReplayHoldMs, 150, 1500);
        c.Controller.MouseHoldMs = Math.Clamp(c.Controller.MouseHoldMs, 150, 1500);
        c.Controller.MouseIdleExitSeconds = Math.Clamp(c.Controller.MouseIdleExitSeconds, 30, 900);
        c.Controller.AltF4HoldSeconds = Math.Clamp(c.Controller.AltF4HoldSeconds, 0.8, 4.0);
        c.Controller.VoiceChordHoldMs = Math.Clamp(c.Controller.VoiceChordHoldMs <= 0 ? 350 : c.Controller.VoiceChordHoldMs, 150, 1500);
        c.Controller.PollIntervalMs = Math.Clamp(c.Controller.PollIntervalMs, 100, 1000);

        c.KeyboardMedia ??= new KeyboardMediaConfig();
        c.KeyboardMedia.VolumeStepPct = Math.Clamp(c.KeyboardMedia.VolumeStepPct <= 0 ? 2 : c.KeyboardMedia.VolumeStepPct, 1, 10);

        if (c.Shortcuts == null)
        {
            c.Shortcuts = CreateDefaultShortcuts();
            var tv = c.Shortcuts.FirstOrDefault(s => s.Id == "toggle_tv");
            if (tv != null) tv.Enabled = c.Oled.CtrlAltTToggleEnabled;
        }
        else
        {
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clean = new List<GlobalShortcutBinding>();
            foreach (var s in c.Shortcuts)
            {
                if (s == null) continue;
                string id = string.IsNullOrWhiteSpace(s.Id) ? "hk_" + Guid.NewGuid().ToString("N")[..8] : s.Id.Trim();
                if (!seenIds.Add(id)) id = id + "_" + Guid.NewGuid().ToString("N")[..4];
                string hk = (s.Hotkey ?? "").Trim();
                if (TryParseHotkey(hk, out _, out _, out var normHk, out _)) hk = normHk;
                clean.Add(new GlobalShortcutBinding
                {
                    Id = id,
                    Label = string.IsNullOrWhiteSpace(s.Label) ? (s.ActionType ?? "Shortcut") : s.Label.Trim(),
                    Hotkey = hk,
                    ActionType = string.IsNullOrWhiteSpace(s.ActionType) ? "displaySwitch" : s.ActionType.Trim(),
                    ActionArg = (s.ActionArg ?? "").Trim(),
                    Enabled = s.Enabled
                });
            }
            c.Shortcuts = clean;
            if (!c.Shortcuts.Any(s => s.ActionType.Equals("toggleOverlay", StringComparison.OrdinalIgnoreCase)) && !c.Shortcuts.Any(s => s.Id == "toggle_overlay"))
                c.Shortcuts.Add(new() { Id = "toggle_overlay", Label = "Toggle Performance Overlay", Hotkey = "Ctrl+Alt+O", ActionType = "toggleOverlay", ActionArg = "", Enabled = true });
            if (!c.Shortcuts.Any(s => s.ActionType.Equals("cycleOverlayMode", StringComparison.OrdinalIgnoreCase)) && !c.Shortcuts.Any(s => s.Id == "cycle_overlay"))
                c.Shortcuts.Add(new() { Id = "cycle_overlay", Label = "Cycle Overlay (Full/Compact/Min)", Hotkey = "Ctrl+Alt+Shift+O", ActionType = "cycleOverlayMode", ActionArg = "", Enabled = true });
            if (!c.Shortcuts.Any(s => s.ActionType.Equals("toggleRecording", StringComparison.OrdinalIgnoreCase)) && !c.Shortcuts.Any(s => s.Id == "toggle_rec"))
                c.Shortcuts.Add(new() { Id = "toggle_rec", Label = "Start / Stop Game Recording", Hotkey = "Ctrl+Alt+R", ActionType = "toggleRecording", ActionArg = "", Enabled = true });
            if (!c.Shortcuts.Any(s => s.ActionType.Equals("dropTimelineMarker", StringComparison.OrdinalIgnoreCase)) && !c.Shortcuts.Any(s => s.Id == "drop_marker"))
                c.Shortcuts.Add(new() { Id = "drop_marker", Label = "Save Instant Replay / Drop Marker", Hotkey = "Ctrl+Alt+B", ActionType = "dropTimelineMarker", ActionArg = "", Enabled = true });
            if (!c.Shortcuts.Any(s => s.ActionType.Equals("togglePinnedNotes", StringComparison.OrdinalIgnoreCase)) && !c.Shortcuts.Any(s => s.Id == "toggle_notes"))
                c.Shortcuts.Add(new() { Id = "toggle_notes", Label = "Toggle Pinned In-Game Notes/Timer", Hotkey = "Ctrl+Alt+N", ActionType = "togglePinnedNotes", ActionArg = "", Enabled = true });
            if (!c.Shortcuts.Any(s => s.ActionType.Equals("togglePinnedClickThrough", StringComparison.OrdinalIgnoreCase)) && !c.Shortcuts.Any(s => s.Id == "lock_notes"))
                c.Shortcuts.Add(new() { Id = "lock_notes", Label = "Lock/Unlock Note Click-Through", Hotkey = "Ctrl+Alt+Shift+N", ActionType = "togglePinnedClickThrough", ActionArg = "", Enabled = true });
            if (!c.Shortcuts.Any(s => s.ActionType.Equals("voiceCopilot", StringComparison.OrdinalIgnoreCase)) && !c.Shortcuts.Any(s => s.Id == "voice_copilot"))
                c.Shortcuts.Add(new() { Id = "voice_copilot", Label = "Hands-Free Voice Copilot (Speak / Send)", Hotkey = "Ctrl+Alt+V", ActionType = "voiceCopilot", ActionArg = "", Enabled = true });
            if (!c.Shortcuts.Any(s => s.ActionType.Equals("toggleBenchmark60s", StringComparison.OrdinalIgnoreCase)) && !c.Shortcuts.Any(s => s.Id == "benchmark_60s"))
                c.Shortcuts.Add(new() { Id = "benchmark_60s", Label = "Start / Stop 60s A/B Game Benchmark", Hotkey = "Ctrl+Alt+Shift+B", ActionType = "toggleBenchmark60s", ActionArg = "", Enabled = true });
            var tv = c.Shortcuts.FirstOrDefault(s => s.ActionType.Equals("displaySwitch", StringComparison.OrdinalIgnoreCase) && s.Id == "toggle_tv");
            if (tv != null) c.Oled.CtrlAltTToggleEnabled = tv.Enabled;
        }
        return c;
    }

    public static bool TryParseHotkey(string? combo, out uint mod, out uint vk, out string normalized, out string error)
    {
        mod = 0x4000u; // MOD_NOREPEAT
        vk = 0;
        normalized = "";
        error = "";
        if (string.IsNullOrWhiteSpace(combo)) { error = "Empty hotkey"; return false; }

        bool ctrl = false, alt = false, shift = false, win = false;
        string? keyToken = null;
        foreach (var raw in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": ctrl = true; break;
                case "alt": case "menu": alt = true; break;
                case "shift": shift = true; break;
                case "win": case "meta": case "super": win = true; break;
                default:
                    if (keyToken != null) { error = "Only one non-modifier key allowed"; return false; }
                    keyToken = raw;
                    break;
            }
        }
        if (keyToken == null) { error = "Missing main key"; return false; }
        if (!ctrl && !alt && !shift && !win && !(keyToken.StartsWith("F", StringComparison.OrdinalIgnoreCase) && int.TryParse(keyToken[1..], out _)))
        {
            error = "Add at least Ctrl, Alt, Shift, or Win (or use F1-F24)";
            return false;
        }

        string k = keyToken.ToUpperInvariant();
        string prettyKey = k;
        if (k.Length == 1 && k[0] >= 'A' && k[0] <= 'Z') { vk = k[0]; }
        else if (k.Length == 1 && k[0] >= '0' && k[0] <= '9') { vk = k[0]; }
        else if (k.StartsWith("F") && int.TryParse(k[1..], out int fn) && fn is >= 1 and <= 24) { vk = (uint)(0x6F + fn); prettyKey = $"F{fn}"; }
        else if (k.StartsWith("NUMPAD") && int.TryParse(k[6..], out int np) && np is >= 0 and <= 9) { vk = (uint)(0x60 + np); prettyKey = $"Numpad{np}"; }
        else
        {
            (vk, prettyKey) = k switch
            {
                "SPACE" or " " => (0x20u, "Space"),
                "TAB" => (0x09u, "Tab"),
                "ENTER" or "RETURN" => (0x0Du, "Enter"),
                "ESCAPE" or "ESC" => (0x1Bu, "Escape"),
                "BACKSPACE" or "BACK" => (0x08u, "Backspace"),
                "INSERT" or "INS" => (0x2Du, "Insert"),
                "DELETE" or "DEL" => (0x2Eu, "Delete"),
                "HOME" => (0x24u, "Home"),
                "END" => (0x23u, "End"),
                "PAGEUP" or "PGUP" => (0x21u, "PageUp"),
                "PAGEDOWN" or "PGDN" => (0x22u, "PageDown"),
                "UP" or "ARROWUP" => (0x26u, "Up"),
                "DOWN" or "ARROWDOWN" => (0x28u, "Down"),
                "LEFT" or "ARROWLEFT" => (0x25u, "Left"),
                "RIGHT" or "ARROWRIGHT" => (0x27u, "Right"),
                "PAUSE" => (0x13u, "Pause"),
                "MINUS" or "-" => (0xBDu, "Minus"),
                "EQUAL" or "=" => (0xBBu, "Equal"),
                "BRACKETLEFT" or "[" => (0xDBu, "BracketLeft"),
                "BRACKETRIGHT" or "]" => (0xDDu, "BracketRight"),
                "SEMICOLON" or ";" => (0xBAu, "Semicolon"),
                "QUOTE" or "'" => (0xDEu, "Quote"),
                "COMMA" or "," => (0xBCu, "Comma"),
                "PERIOD" or "." => (0xBEu, "Period"),
                "SLASH" or "/" => (0xBFu, "Slash"),
                "BACKSLASH" or "\\" => (0xDCu, "Backslash"),
                "BACKQUOTE" or "`" => (0xC0u, "Backquote"),
                _ => (0u, k)
            };
        }
        if (vk == 0) { error = $"Unsupported key '{keyToken}'"; return false; }

        if (alt) mod |= 0x0001u;
        if (ctrl) mod |= 0x0002u;
        if (shift) mod |= 0x0004u;
        if (win) mod |= 0x0008u;

        var parts = new List<string>();
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win) parts.Add("Win");
        parts.Add(prettyKey);
        normalized = string.Join("+", parts);
        return true;
    }

    public (bool IsHeadless, bool LoopAlive, List<ShortcutRuntimeStatus> Statuses) GetShortcutRuntimeDiagnostics()
    {
        List<ShortcutRuntimeStatus> states;
        lock (_hkStateLock) { states = _shortcutStates.ToList(); }
        return (_headlessOrIsolated, _oledLoopAlive, states);
    }

    public async Task<(bool Ok, int RegisteredCount, int FailedCount, List<ShortcutRuntimeStatus> Statuses)> ForceReRegisterHotkeysAsync()
    {
        int prevGen = Volatile.Read(ref _hotkeySyncGen);
        Interlocked.Exchange(ref _hotkeysDirty, 1);
        if (!_headlessOrIsolated && _oledLoopAlive)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(1000);
            while (DateTime.UtcNow < deadline && Volatile.Read(ref _hotkeySyncGen) == prevGen)
                await Task.Delay(35);
        }
        List<ShortcutRuntimeStatus> states;
        lock (_hkStateLock) { states = _shortcutStates.ToList(); }
        int reg = states.Count(s => s.Enabled && s.Registered);
        int fail = states.Count(s => s.Enabled && !s.Registered);
        return (fail == 0, reg, fail, states);
    }

    public object GetShortcutsSnapshot()
    {
        List<GlobalShortcutBinding> list;
        List<ShortcutRuntimeStatus> states;
        lock (_cfgLock) { list = GetConfigSnapshot().Shortcuts ?? CreateDefaultShortcuts(); }
        lock (_hkStateLock) { states = _shortcutStates.ToList(); }

        if (states.Count == 0)
        {
            states = list.Select(s => new ShortcutRuntimeStatus
            {
                Id = s.Id, Label = s.Label, Hotkey = s.Hotkey, ActionType = s.ActionType, ActionArg = s.ActionArg,
                Enabled = s.Enabled, Registered = false, ErrorCode = 0,
                StatusNote = _headlessOrIsolated ? "Headless test mode (active in app)" : (s.Enabled ? "Pending sync" : "Disabled")
            }).ToList();
        }
        return new
        {
            ok = true,
            isHeadless = _headlessOrIsolated,
            shortcuts = list,
            statuses = states,
            actionCatalog = ShortcutActionCatalog
        };
    }

    public async Task<object> SaveShortcutsAsync(List<GlobalShortcutBinding> incoming)
    {
        int prevGen = Volatile.Read(ref _hotkeySyncGen);
        lock (_cfgLock)
        {
            if (_watcherRecovery != null) return new { ok=false, message=WatcherBlocked };
            _config.Shortcuts = incoming ?? new List<GlobalShortcutBinding>();
            _config = NormalizeConfig(_config);
            SaveConfigInternal(_config);
        }
        Interlocked.Exchange(ref _hotkeysDirty, 1);

        if (!_headlessOrIsolated && _oledLoopAlive)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(900);
            while (DateTime.UtcNow < deadline && Volatile.Read(ref _hotkeySyncGen) == prevGen)
                await Task.Delay(40);
        }
        _runner.Log("Hotkeys", $"Saved {(_config.Shortcuts?.Count ?? 0)} global shortcut(s) and reloaded live.");
        return GetShortcutsSnapshot();
    }

    public async Task<object> ResetShortcutsAsync() => await SaveShortcutsAsync(CreateDefaultShortcuts());

    public async Task<object> ResetSingleShortcutAsync(string id)
    {
        var def = CreateDefaultShortcuts().FirstOrDefault(s => s.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
        if (def == null)
            return new { ok = false, message = $"No built-in default found for shortcut '{id}'." };
        List<GlobalShortcutBinding> next;
        lock (_cfgLock)
        {
            next = (_config.Shortcuts ?? new List<GlobalShortcutBinding>()).ToList();
            int idx = next.FindIndex(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) next[idx] = def;
            else next.Add(def);
        }
        return await SaveShortcutsAsync(next);
    }

    public object TriggerShortcutById(string id)
    {
        GlobalShortcutBinding? sc;
        lock (_cfgLock)
            sc = (_config.Shortcuts ?? new List<GlobalShortcutBinding>()).FirstOrDefault(s => s.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));
        if (sc == null)
            return new { ok = false, message = $"Shortcut '{id}' not found." };
        TriggerNamedShortcutAction(sc.ActionType, sc.ActionArg);
        return new { ok = true, id = sc.Id, label = sc.Label, actionType = sc.ActionType, message = $"Triggered '{sc.Label}' ({sc.ActionType})!" };
    }

    public async Task<object> ReregisterAllShortcutsAsync()
    {
        List<GlobalShortcutBinding> snap;
        lock (_cfgLock) snap = (_config.Shortcuts ?? new List<GlobalShortcutBinding>()).ToList();
        return await SaveShortcutsAsync(snap);
    }

    public object ResetWatcherSection(string section)
    {
        string sec = (section ?? "all").Trim().ToLowerInvariant();
        var def = NormalizeConfig(new WatchersConfig());
        bool sync480 = false;
        bool new480 = false;
        lock (_cfgLock)
        {
            if (_watcherRecovery != null) return new { ok=false, message=WatcherBlocked };
            if (sec is "all" or "oled")
            {
                _config.Oled = def.Oled;
                var tv = _config.Shortcuts?.FirstOrDefault(s => s.Id == "toggle_tv");
                if (tv != null) tv.Enabled = _config.Oled.CtrlAltTToggleEnabled;
            }
            if (sec is "all" or "eqcinema" or "eq")
            {
                _config.EqCinema = def.EqCinema;
                IsGpuTuned24x7LockedStatic = _config.EqCinema.LockGpuTuned24x7;
                sync480 = true;
                new480 = _config.EqCinema.AutoEsports480Hz;
            }
            if (sec is "all" or "controller" or "chords")
            {
                _config.Controller = def.Controller;
                _customMouseChord = _config.Controller.MouseChord;
            }
            SaveConfigInternal(_config);
        }
        Interlocked.Exchange(ref _hotkeysDirty, 1);
        if (sync480) SyncEsports480JsonEnabled(new480);
        return new { ok = true, section = sec, config = GetConfigSnapshot(), message = $"Reset '{sec}' watcher settings back to defaults!" };
    }

    public object ProbeShortcut(string? hotkey, string? ignoreId = null)
    {
        if (!TryParseHotkey(hotkey, out uint mod, out uint vk, out string norm, out string err))
            return new { ok = false, valid = false, available = false, normalized = hotkey ?? "", message = err };

        lock (_cfgLock)
        {
            var dup = (_config.Shortcuts ?? new List<GlobalShortcutBinding>())
                .FirstOrDefault(s => s.Enabled && !s.Id.Equals(ignoreId ?? "", StringComparison.OrdinalIgnoreCase) && s.Hotkey.Equals(norm, StringComparison.OrdinalIgnoreCase));
            if (dup != null)
                return new { ok = true, valid = true, available = false, normalized = norm, inAppDuplicate = true, message = $"Already assigned to '{dup.Label}' inside this app." };
        }

        if (_headlessOrIsolated)
            return new { ok = true, valid = true, available = true, normalized = norm, message = "Valid key combo." };

        // Check if currently owned by one of our own live bindings (ignoreId)
        lock (_hkStateLock)
        {
            var mine = _shortcutStates.FirstOrDefault(s => s.Id.Equals(ignoreId ?? "", StringComparison.OrdinalIgnoreCase) && s.Hotkey.Equals(norm, StringComparison.OrdinalIgnoreCase) && s.Registered);
            if (mine != null)
                return new { ok = true, valid = true, available = true, normalized = norm, message = "Currently assigned to this shortcut." };
        }

        bool free = Win32Watchers.RegisterHotKey(IntPtr.Zero, 99123, mod, vk);
        int code = free ? 0 : Marshal.GetLastWin32Error();
        if (free) Win32Watchers.UnregisterHotKey(IntPtr.Zero, 99123);
        return new
        {
            ok = true,
            valid = true,
            available = free,
            normalized = norm,
            errorCode = code,
            message = free ? "Available!" : (code == 1409 ? "Conflict: already held by another Windows app (1409)." : $"Unavailable (Win32 err={code}).")
        };
    }

    // ==================== SYSTEM SHORTCUTS & CONFLICT INSPECTOR (v7.58) ====================

    private static readonly string[] CommonProbeCombos =
    {
        "Ctrl+Alt+Space", "Ctrl+Shift+Space", "Alt+Space", "Ctrl+Alt+Shift+Space",
        "Ctrl+Alt+T", "Ctrl+Alt+V", "Ctrl+Alt+P", "Ctrl+Alt+M", "Ctrl+Alt+F12", "Ctrl+Alt+F11", "Ctrl+Alt+F10",
        "Ctrl+Alt+1", "Ctrl+Alt+2", "Ctrl+Alt+3", "Ctrl+Alt+4",
        "Alt+Z", "Alt+R", "Alt+F9", "Alt+F10", "Ctrl+Shift+E", "Ctrl+Shift+K"
    };

    private static readonly (string Pattern, string Display, string Tip)[] KnownHotkeyApps =
    {
        ("Discord", "Discord", "User Settings -> Keybinds"),
        ("Everything", "Everything Search", "Tools -> Options -> General -> Keyboard"),
        ("RadeonSoftware", "AMD Adrenalin", "Settings -> Hotkeys"),
        ("RazerAppEngine", "Razer Synapse", "Keybinds / Global Shortcuts"),
        ("RazerExperienceService", "Razer Services", "Razer AppEngine -> Settings"),
        ("lghub", "Logitech G HUB", "Active Profile -> Assignments"),
        ("iCUE", "Corsair iCUE", "Key Assignments"),
        ("steam", "Steam", "Settings -> In-Game -> Overlay Shortcut"),
        ("PowerToys", "PowerToys", "PowerToys Settings -> Module Shortcuts"),
        ("ShareX", "ShareX", "Hotkey Settings"),
        ("AutoHotkey", "AutoHotkey", "Inspect loaded .ahk scripts"),
        ("QuickLook", "QuickLook", "Tray -> Options"),
        ("Listary", "Listary", "Options -> Hotkeys"),
        ("Obsidian", "Obsidian", "Settings -> Hotkeys"),
        ("Notion", "Notion", "Settings -> Desktop Shortcuts"),
        ("wallpaper32", "Wallpaper Engine", "Settings -> General -> Hotkeys"),
        ("wallpaper64", "Wallpaper Engine", "Settings -> General -> Hotkeys")
    };

    public object InspectSystemShortcuts()
    {
        List<GlobalShortcutBinding> bindings;
        List<ShortcutRuntimeStatus> states;
        lock (_cfgLock) { bindings = (GetConfigSnapshot().Shortcuts ?? CreateDefaultShortcuts()).ToList(); }
        lock (_hkStateLock) { states = _shortcutStates.ToList(); }

        var allCombos = CommonProbeCombos
            .Concat(bindings.Where(b => b.Enabled).Select(b => b.Hotkey))
            .Select(h => TryParseHotkey(h, out _, out _, out var n, out _) ? n : h)
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var probeMap = new List<object>();
        foreach (var combo in allCombos)
        {
            if (!TryParseHotkey(combo, out uint mod, out uint vk, out string norm, out _)) continue;
            var mine = states.FirstOrDefault(s => s.Registered && s.Hotkey.Equals(norm, StringComparison.OrdinalIgnoreCase));
            var mineCfg = mine != null ? bindings.FirstOrDefault(b => b.Id == mine.Id) : null;
            if (mine != null)
            {
                probeMap.Add(new { hotkey = norm, status = "ucc", owner = mineCfg?.Label ?? mine.Id, errorCode = 0 });
                continue;
            }
            if (_headlessOrIsolated)
            {
                var cfgHit = bindings.FirstOrDefault(b => b.Enabled && b.Hotkey.Equals(norm, StringComparison.OrdinalIgnoreCase));
                probeMap.Add(new { hotkey = norm, status = cfgHit != null ? "ucc" : "free", owner = cfgHit?.Label ?? "", errorCode = 0 });
                continue;
            }
            bool free = Win32Watchers.RegisterHotKey(IntPtr.Zero, 99124, mod, vk);
            int code = free ? 0 : Marshal.GetLastWin32Error();
            if (free) Win32Watchers.UnregisterHotKey(IntPtr.Zero, 99124);
            probeMap.Add(new { hotkey = norm, status = free ? "free" : "occupied", owner = free ? "" : "Another Windows app", errorCode = code });
        }

        // Compute verified-free alternatives for any conflicted UCC binding (errorCode == 1409)
        var suggestions = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var usedByUcc = new HashSet<string>(bindings.Where(b => b.Enabled).Select(b => b.Hotkey), StringComparer.OrdinalIgnoreCase);
        foreach (var st in states.Where(s => s.ErrorCode == 1409))
        {
            var b = bindings.FirstOrDefault(x => x.Id == st.Id);
            if (b == null || !b.Enabled) continue;
            var parts = b.Hotkey.Split('+');
            string key = parts.Length > 0 ? parts[^1] : "";
            if (string.IsNullOrWhiteSpace(key)) continue;

            var cands = new[] { $"Ctrl+Shift+{key}", $"Alt+Shift+{key}", $"Ctrl+Alt+Shift+{key}", $"Win+Alt+{key}", $"Ctrl+Win+{key}" };
            var freeList = new List<string>();
            foreach (var cand in cands)
            {
                if (!TryParseHotkey(cand, out uint cMod, out uint cVk, out string cNorm, out _)) continue;
                if (usedByUcc.Contains(cNorm)) continue;
                if (_headlessOrIsolated) { freeList.Add(cNorm); }
                else
                {
                    bool ok = Win32Watchers.RegisterHotKey(IntPtr.Zero, 99125, cMod, cVk);
                    if (ok) { Win32Watchers.UnregisterHotKey(IntPtr.Zero, 99125); freeList.Add(cNorm); }
                }
                if (freeList.Count >= 3) break;
            }
            suggestions[b.Id] = freeList;
        }

        // Read-only local shortcut configs (.lnk, Everything.ini, PowerToys, ShareX, AutoHotkey)
        var discoveredConfigs = new List<object>();
        ScanLnkHotkeys(discoveredConfigs);
        ScanEverythingIni(discoveredConfigs);
        ScanPowerToysSettings(discoveredConfigs);
        ScanShareXHotkeys(discoveredConfigs);
        ScanAutoHotkeyScripts(discoveredConfigs);

        // Running shortcut-capable background apps
        var runningApps = new List<object>();
        if (!_headlessOrIsolated)
        {
            try
            {
                var snap = ActiveProcessSnapshotService.Shared.GetSnapshot(1200);
                var grouped = new Dictionary<string, (string Display, string Tip, int Count, int SamplePid)>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in snap.PidsByStem)
                {
                    string pn = kv.Key;
                    foreach (var (pat, disp, tip) in KnownHotkeyApps)
                    {
                        if (!pn.Contains(pat, StringComparison.OrdinalIgnoreCase)) continue;
                        int cnt = kv.Value.Count;
                        int samplePid = kv.Value.Count > 0 ? kv.Value[0] : 0;
                        if (grouped.TryGetValue(disp, out var cur))
                            grouped[disp] = (disp, tip, cur.Count + cnt, cur.SamplePid);
                        else
                            grouped[disp] = (disp, tip, cnt, samplePid);
                        break;
                    }
                }
                foreach (var kv in grouped.OrderBy(x => x.Key))
                    runningApps.Add(new { app = kv.Value.Display, tip = kv.Value.Tip, count = kv.Value.Count, pid = kv.Value.SamplePid });
            }
            catch { }
        }

        return new
        {
            ok = true,
            scannedAt = DateTime.Now.ToString("HH:mm:ss"),
            windowsLimitationNote = "Windows provides no documented API to identify which process owns an occupied (1409) shortcut. Use the detected configs, running apps list, and verified-free suggestions to resolve conflicts cleanly.",
            probeMap,
            suggestions,
            discoveredConfigs,
            runningApps
        };
    }

    private static void ScanLnkHotkeys(List<object> outList)
    {
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        };
        foreach (var d in dirs.Where(x => !string.IsNullOrEmpty(x) && Directory.Exists(x)))
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(d, "*.lnk", SearchOption.AllDirectories).Take(250); }
            catch { continue; }
            foreach (var f in files)
            {
                try
                {
                    // ShellLink binary spec: 4-byte HeaderSize (0x4C), HotKey WORD at offset 0x40 (low=VK, high=mods: 1=Shift,2=Ctrl,4=Alt)
                    byte[] hdr = new byte[0x44];
                    using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    if (fs.Read(hdr, 0, hdr.Length) < hdr.Length) continue;
                    if (hdr[0] != 0x4C) continue;
                    byte vk = hdr[0x40];
                    byte mod = hdr[0x41];
                    if (vk == 0 || (mod == 0 && vk < 0x70)) continue; // skip cleared/non-keyboard ghost bytes (e.g. 0x05)
                    var parts = new List<string>();
                    if ((mod & 2) != 0) parts.Add("Ctrl");
                    if ((mod & 4) != 0) parts.Add("Alt");
                    if ((mod & 1) != 0) parts.Add("Shift");
                    parts.Add(VkToLabel(vk));
                    outList.Add(new { app = "Windows .lnk", hotkey = string.Join("+", parts), action = Path.GetFileNameWithoutExtension(f), source = f });
                }
                catch { }
            }
        }
    }

    private static void ScanEverythingIni(List<object> outList)
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Everything\Everything.ini");
        if (!File.Exists(path)) return;
        try
        {
            foreach (var ln in File.ReadLines(path))
            {
                var m = Regex.Match(ln, @"^(new_window_key|show_window_key|toggle_window_key)=(\d+)\s*$");
                if (!m.Success) continue;
                int val = int.Parse(m.Groups[2].Value);
                if (val == 0) continue;
                int vk = val & 0xFF;
                int mod = (val >> 8) & 0xFF;
                var parts = new List<string>();
                if ((mod & 2) != 0) parts.Add("Ctrl");
                if ((mod & 4) != 0) parts.Add("Alt");
                if ((mod & 1) != 0) parts.Add("Shift");
                parts.Add(VkToLabel((byte)vk));
                outList.Add(new { app = "Everything", hotkey = string.Join("+", parts), action = m.Groups[1].Value.Replace('_', ' '), source = "Everything.ini" });
            }
        }
        catch { }
    }

    private static void ScanPowerToysSettings(List<object> outList)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\PowerToys");
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                string cfg = Path.Combine(dir, "settings.json");
                if (!File.Exists(cfg)) continue;
                string modName = Path.GetFileName(dir);
                var doc = JsonNode.Parse(File.ReadAllText(cfg));
                WalkPowerToysNode(doc?["properties"], $"PowerToys ({modName})", "", outList, 0);
            }
        }
        catch { }
    }

    private static void WalkPowerToysNode(JsonNode? node, string app, string label, List<object> outList, int depth)
    {
        if (node == null || depth > 4 || outList.Count > 120) return;
        if (node is JsonObject obj)
        {
            if (obj["win"] != null && obj["ctrl"] != null && obj["code"] != null)
            {
                int code = obj["code"]?.GetValue<int>() ?? 0;
                if (code > 0)
                {
                    var parts = new List<string>();
                    if (obj["win"]?.GetValue<bool>() == true) parts.Add("Win");
                    if (obj["ctrl"]?.GetValue<bool>() == true) parts.Add("Ctrl");
                    if (obj["alt"]?.GetValue<bool>() == true) parts.Add("Alt");
                    if (obj["shift"]?.GetValue<bool>() == true) parts.Add("Shift");
                    parts.Add(VkToLabel((byte)code));
                    outList.Add(new { app, hotkey = string.Join("+", parts), action = label.Replace('_', ' '), source = "PowerToys settings.json" });
                }
                return;
            }
            foreach (var kv in obj)
                WalkPowerToysNode(kv.Value, app, kv.Key == "value" ? label : kv.Key, outList, depth + 1);
        }
    }

    private static void ScanShareXHotkeys(List<object> outList)
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"ShareX\HotkeysConfig.json");
        if (!File.Exists(path)) return;
        try
        {
            var arr = JsonNode.Parse(File.ReadAllText(path))?["Hotkeys"]?.AsArray();
            if (arr == null) return;
            foreach (var it in arr.Take(40))
            {
                string hk = it?["HotkeyInfo"]?["Hotkey"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(hk) || hk == "None") continue;
                string act = it?["TaskSettings"]?["Job"]?.GetValue<string>() ?? "ShareX task";
                outList.Add(new { app = "ShareX", hotkey = hk.Replace(" ", "").Replace(",", "+"), action = act, source = "HotkeysConfig.json" });
            }
        }
        catch { }
    }

    private static void ScanAutoHotkeyScripts(List<object> outList)
    {
        var dirs = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AutoHotkey"),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup)
        };
        foreach (var d in dirs.Where(Directory.Exists))
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(d, "*.ahk").Take(20))
                {
                    foreach (var ln in File.ReadLines(f).Take(200))
                    {
                        var m = Regex.Match(ln.Trim(), @"^([#!^+<>]+(?:[A-Za-z0-9]|F\d{1,2}|Space|Tab|Enter))::");
                        if (!m.Success) continue;
                        string raw = m.Groups[1].Value;
                        var parts = new List<string>();
                        if (raw.Contains('^')) parts.Add("Ctrl");
                        if (raw.Contains('!')) parts.Add("Alt");
                        if (raw.Contains('+')) parts.Add("Shift");
                        if (raw.Contains('#')) parts.Add("Win");
                        string key = Regex.Replace(raw, @"[#!^+<>]", "");
                        parts.Add(key.Length == 1 ? key.ToUpperInvariant() : key);
                        outList.Add(new { app = "AutoHotkey", hotkey = string.Join("+", parts), action = Path.GetFileName(f), source = f });
                    }
                }
            }
            catch { }
        }
    }

    private static string VkToLabel(byte vk) => vk switch
    {
        0x20 => "Space",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Esc",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        _ => $"VK{vk:X2}"
    };

    private static List<string> CleanList(List<string>? list)
        => (list ?? new List<string>())
            .Select(s => (s ?? "").Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private const string WatcherBlocked = "Recover the watcher settings under Automations before making changes.";
    private void EnsureWatcherWritable()
    {
        if (_watcherRecovery != null) throw new InvalidOperationException(WatcherBlocked);
    }

    private void SaveConfigInternal(WatchersConfig cfg)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        EnsureWatcherWritable();
        AtomicJsonStore.WriteText(ConfigPath,JsonSerializer.Serialize(cfg,JsonOpts));
    }

    public object UpdateConfigPatch(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return new { ok = false, message = "Invalid watcher config payload." };

        var snap = GetConfigSnapshot();
        bool hasOled = body.TryGetProperty("oled", out var oledEl) && oledEl.ValueKind == JsonValueKind.Object;
        bool hasEq = body.TryGetProperty("eqCinema", out var eqEl) && eqEl.ValueKind == JsonValueKind.Object;
        bool hasCtrl = body.TryGetProperty("controller", out var ctrlEl) && ctrlEl.ValueKind == JsonValueKind.Object;
        bool hasKb = body.TryGetProperty("keyboardMedia", out var kbEl) && kbEl.ValueKind == JsonValueKind.Object;
        bool hasShortcuts = body.TryGetProperty("shortcuts", out var scEl) && scEl.ValueKind == JsonValueKind.Array;

        if (hasOled)
        {
            var parsedOled = JsonSerializer.Deserialize<OledWatcherConfig>(oledEl.GetRawText(), JsonOpts);
            if (parsedOled != null) snap.Oled = parsedOled;
        }
        if (hasEq)
        {
            var parsedEq = JsonSerializer.Deserialize<EqCinemaWatcherConfig>(eqEl.GetRawText(), JsonOpts);
            if (parsedEq != null) snap.EqCinema = parsedEq;
        }
        if (hasCtrl)
        {
            var parsedCtrl = JsonSerializer.Deserialize<ControllerWatcherConfig>(ctrlEl.GetRawText(), JsonOpts);
            if (parsedCtrl != null)
            {
                if (string.IsNullOrWhiteSpace(parsedCtrl.MouseChord))
                    parsedCtrl.MouseChord = snap.Controller.MouseChord;
                snap.Controller = parsedCtrl;
            }
        }
        if (hasKb)
        {
            var parsedKb = JsonSerializer.Deserialize<KeyboardMediaConfig>(kbEl.GetRawText(), JsonOpts);
            if (parsedKb != null) snap.KeyboardMedia = parsedKb;
        }
        if (hasShortcuts)
        {
            var parsedSc = JsonSerializer.Deserialize<List<GlobalShortcutBinding>>(scEl.GetRawText(), JsonOpts);
            if (parsedSc != null) snap.Shortcuts = parsedSc;
        }
        else if (hasOled && snap.Shortcuts != null)
        {
            // Keep canonical toggle_tv shortcut synced when OLED section explicitly edits Ctrl+Alt+T
            var tv = snap.Shortcuts.FirstOrDefault(s => s.Id == "toggle_tv");
            if (tv != null) tv.Enabled = snap.Oled.CtrlAltTToggleEnabled;
        }

        return UpdateConfig(snap);
    }

    public object UpdateConfig(WatchersConfig incoming)
    {
        bool prevOledTvToggle;
        lock (_cfgLock) prevOledTvToggle = _config.Oled.CtrlAltTToggleEnabled;

        // If caller sent a full config snapshot where Oled.CtrlAltTToggleEnabled changed while shortcuts[toggle_tv] stayed stale, honor the user's toggle
        if (incoming.Shortcuts != null && incoming.Oled != null && incoming.Oled.CtrlAltTToggleEnabled != prevOledTvToggle)
        {
            var tvIn = incoming.Shortcuts.FirstOrDefault(s => s.Id == "toggle_tv");
            if (tvIn != null && tvIn.Enabled == prevOledTvToggle)
                tvIn.Enabled = incoming.Oled.CtrlAltTToggleEnabled;
        }

        var norm = NormalizeConfig(incoming);
        norm.EqCinema.TuningChoicesVersion=11;
        norm.Controller.Ds4StartupReviewed=true;
        bool prevAuto480;
        bool prevRtssSync;
        string prevRtssPolicy;
        int prevRtssCustom;
        string prevRtssDisabledMode;
        lock (_cfgLock)
        {
            prevAuto480 = _config.EqCinema.AutoEsports480Hz;
            prevRtssSync = _config.EqCinema.AutoRtssDisplaySync;
            prevRtssPolicy = _config.EqCinema.RtssVrrPolicyMode;
            prevRtssCustom = _config.EqCinema.RtssCustomGlobalFps;
            prevRtssDisabledMode = _config.EqCinema.RtssWhenDisabledMode;
            norm.AutoStartDefaultApplied=_config.AutoStartDefaultApplied;
            norm.AutoStartOnLogin=_config.AutoStartOnLogin;
            norm.StartInTray=_config.StartInTray;
            norm.LoginFallback=_config.LoginFallback;
            if(_watcherRecovery!=null)
                return new {ok=false,message="Review the saved watcher recovery copy first."};
            norm.UseNativeWatchers = _config.UseNativeWatchers; // mode switches go through SetModeAsync
            if (incoming.Shortcuts == null && _config.Shortcuts != null)
            {
                norm.Shortcuts = _config.Shortcuts;
                var tv = norm.Shortcuts.FirstOrDefault(s => s.Id == "toggle_tv");
                if (tv != null) tv.Enabled = norm.Oled.CtrlAltTToggleEnabled;
            }
            _config = norm;
            IsGpuTuned24x7LockedStatic = norm.EqCinema.LockGpuTuned24x7;
            _customMouseChord = string.IsNullOrWhiteSpace(_config.Controller.MouseChord) ? "Back+L3" : _config.Controller.MouseChord;
            SaveConfigInternal(_config);
        }
        Interlocked.Exchange(ref _hotkeysDirty, 1);
        try { KeyboardMediaChangedStatic?.Invoke(norm.KeyboardMedia); } catch { }

        if (!norm.Oled.Enabled && _oledBlanked) Interlocked.Exchange(ref _forceUnblankRequest, 1);

        // Keep esports-480hz-games.json in sync when user toggles Auto 480 Hz
        if (prevAuto480 != norm.EqCinema.AutoEsports480Hz)
            SyncEsports480JsonEnabled(norm.EqCinema.AutoEsports480Hz);

        // Invalidate the observed mode on a policy change.
        bool rtssChanged = prevRtssSync != norm.EqCinema.AutoRtssDisplaySync
                        || !string.Equals(prevRtssPolicy, norm.EqCinema.RtssVrrPolicyMode, StringComparison.OrdinalIgnoreCase)
                        || prevRtssCustom != norm.EqCinema.RtssCustomGlobalFps
                        || !string.Equals(prevRtssDisabledMode, norm.EqCinema.RtssWhenDisabledMode, StringComparison.OrdinalIgnoreCase);
        // Only the watcher owns RTSS writes. Release any per-game
        // change there before a global policy can take effect.
        if (rtssChanged)
        {
            _lastSyncedRtssDisplayMode = "";
            _rtssRetryAt = 0;
            _rtssPolicyPending = norm.EqCinema.AutoRtssDisplaySync || ResolveEffectiveRtssModeToken(norm.EqCinema) != "";
        }

        _runner.Log("Watchers", "Updated native automation watcher settings live (zero restart needed)");
        return new { ok = true, message = "Watcher settings saved and applied live!", config = GetConfigSnapshot() };
    }

    internal static WatchersConfig WatcherDefaultsKeepingSignIn(WatchersConfig cur) => new()
    {
        UseNativeWatchers=cur.UseNativeWatchers,AutoStartOnLogin=cur.AutoStartOnLogin,StartInTray=cur.StartInTray,
        AutoStartDefaultApplied=cur.AutoStartDefaultApplied,LoginFallback=cur.LoginFallback
    };
    public object RecoverWatcherSettings()
    {
        lock (_cfgLock)
        {
            if (_watcherRecovery==null)return new {ok=false,message="No recovery is pending."};
            if (ReadWatcherFile(ConfigPath).Recovery==null)return new {ok=false,message="Settings changed outside UCC. Restart to reload."};
            if (File.Exists(ConfigPath))File.Copy(ConfigPath,ConfigPath+".damaged-"+Guid.NewGuid().ToString("N"));
            _config.AutoStartDefaultApplied=true;
            AtomicJsonStore.WriteText(ConfigPath,JsonSerializer.Serialize(_config,JsonOpts));
            if (ReadWatcherFile(ConfigPath).Recovery!=null)return new {ok=false,message="Could not verify the recovered settings."};
            _watcherRecovery=null;
            return new {ok=true,message="Recovered watcher settings. Windows sign-in was left unchanged."};
        }
    }

    public object ResetDefaults()
    {
        var cur = GetConfigSnapshot();
        var fresh = NormalizeConfig(WatcherDefaultsKeepingSignIn(cur));
        lock (_cfgLock)
        {
            if (_watcherRecovery != null) return new { ok=false, message=WatcherBlocked };
            _config = fresh;
            IsGpuTuned24x7LockedStatic = fresh.EqCinema.LockGpuTuned24x7;
            _customMouseChord = fresh.Controller.MouseChord;
            SaveConfigInternal(_config);
        }
        Interlocked.Exchange(ref _hotkeysDirty, 1);
        try { KeyboardMediaChangedStatic?.Invoke(fresh.KeyboardMedia); } catch { }
        SyncEsports480JsonEnabled(fresh.EqCinema.AutoEsports480Hz);
        if (!fresh.Oled.Enabled && _oledBlanked) Interlocked.Exchange(ref _forceUnblankRequest, 1);
        return new { ok = true, message = "Reset all automation watcher settings to defaults.", config = GetConfigSnapshot() };
    }

    public void SetAutoGenreEqEnabled(bool enabled)
    {
        lock (_cfgLock)
        {
            EnsureWatcherWritable();
            _config.EqCinema.AutoGenreEq = enabled;
            SaveConfigInternal(_config);
        }
    }

    public void SetEsportsAuto480Enabled(bool enabled)
    {
        lock (_cfgLock)
        {
            EnsureWatcherWritable();
            _config.EqCinema.AutoEsports480Hz = enabled;
            SaveConfigInternal(_config);
        }
        SyncEsports480JsonEnabled(enabled);
    }

    public void SetOledShieldState(bool enabled, int? desktopIdleSeconds = null)
    {
        lock (_cfgLock)
        {
            EnsureWatcherWritable();
            _config.Oled.Enabled = enabled;
            if (desktopIdleSeconds.HasValue)
                _config.Oled.DesktopIdleSeconds = Math.Clamp(desktopIdleSeconds.Value, 30, 3600);
            SaveConfigInternal(_config);
        }
        if (!enabled && _oledBlanked) Interlocked.Exchange(ref _forceUnblankRequest, 1);
    }

    public bool IsNativeModeActive => _config.UseNativeWatchers;
    public bool IsOledLoopAlive => _oledLoopAlive;
    public bool IsOledEnabled => _config.Oled.Enabled;
    public bool IsControllerLoopAlive => _padLoopAlive;

    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "UltimateControlCenter";

    private const string LoginTaskName="UCC - Start at sign-in";
    private static dynamic LoginScheduler()
    {
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
        service.Connect();
        return service;
    }
    internal static bool IsTrayCommand(string value) =>
        value.Equals(BuildAutoStartCommand(Environment.ProcessPath??"",true),StringComparison.OrdinalIgnoreCase);
    internal static bool OurLoginCommand(string value) => IsTrayCommand(value) ||
        value.Equals(BuildAutoStartCommand(Environment.ProcessPath??"",false),StringComparison.OrdinalIgnoreCase);
    // Never edit StartupApproved or migrate a disabled or unrecognized Windows Startup entry.
    internal static bool StartupApprovalBlocked(object? value) =>
        value is not null && value is not byte[] { Length: >= 4 } ||
        value is byte[] bytes && bytes.Length >= 4 && BitConverter.ToUInt32(bytes,0) is not (2u or 6u);

    private static bool RunStartupBlocked()
    {
        try
        {
            using var approval=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",false);
            return StartupApprovalBlocked(approval?.GetValue(RunValueName));
        }
        catch { return true; }
    }

    private static string? ReadLoginTask() => InspectLoginTask().Command;
    private static (string State,string? Command) InspectLoginTask()
    {
        try
        {
            dynamic task=LoginScheduler().GetFolder("\\").GetTask(LoginTaskName);
            if(!(bool)task.Enabled)return ("disabled",null);
            if((string)task.Definition.RegistrationInfo.Description!="UCC desktop at sign-in")return ("foreign",null);
            using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
            bool Mine(string? account)=>account!=null && (account.Equals(identity.Name,StringComparison.OrdinalIgnoreCase)
                || account.Equals(identity.User?.Value,StringComparison.OrdinalIgnoreCase)
                || account.Equals(Environment.UserName,StringComparison.OrdinalIgnoreCase));
            dynamic definition=task.Definition;
            if((int)definition.Principal.RunLevel!=0 || (int)definition.Principal.LogonType!=3 ||
                !Mine((string?)definition.Principal.UserId) || (int)definition.Actions.Count!=1 || (int)definition.Triggers.Count!=1)return ("foreign",null);
            dynamic trigger=definition.Triggers.Item(1);
            if((int)trigger.Type!=9 || !(bool)trigger.Enabled || !Mine((string?)trigger.UserId))return ("foreign",null);
            dynamic item=definition.Actions.Item(1);
            string value=($"\"{item.Path}\" {item.Arguments}").TrimEnd();
            return OurLoginCommand(value)?("active",value):("foreign",null);
        }
        catch(Exception ex) when(ex.HResult==unchecked((int)0x80070002)){return ("missing",null);}
        catch{return ("unavailable",null);}
    }
    private static bool RegisterLoginTask(string command)
    {
        try
        {
            int end=command.IndexOf('"',1);
            if(end<2 || command[0]!='"')return false;
            using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
            dynamic service=LoginScheduler(),folder=service.GetFolder("\\");
            var check=InspectLoginTask();
            if(check.State is not ("active" or "missing"))return false;
            bool updating=check.State=="active";
            if(!updating)
            {
                try{if(folder.GetTask(LoginTaskName)!=null)return false;}
                catch(Exception ex) when(ex.HResult==unchecked((int)0x80070002)){ }
            }
            dynamic definition=service.NewTask(0);
            definition.RegistrationInfo.Description="UCC desktop at sign-in";
            definition.Principal.UserId=identity.Name;
            definition.Principal.RunLevel=0;
            definition.Principal.LogonType=3;
            definition.Settings.DisallowStartIfOnBatteries=false;
            definition.Settings.StopIfGoingOnBatteries=false;
            definition.Settings.ExecutionTimeLimit="PT0S";
            definition.Settings.MultipleInstances=2;
            dynamic trigger=definition.Triggers.Create(9);
            trigger.UserId=identity.Name;
            dynamic action=definition.Actions.Create(0);
            action.Path=command[1..end];
            action.Arguments=command[(end+1)..].Trim();
            folder.RegisterTaskDefinition(LoginTaskName,definition,updating?4:2,identity.Name,null,3);
            return string.Equals(ReadLoginTask(),command,StringComparison.OrdinalIgnoreCase);
        }
        catch{return false;}
    }

    internal static string BuildAutoStartCommand(string exePath,bool tray=false)
    {
        return $"\"{exePath}\"" + (tray?" --start-minimized":"");
    }

    public bool GetAutoStartEnabled()
    {
        if (_headlessOrIsolated) return false;
        try
        {
            using var rk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return ReadLoginTask()!=null || !RunStartupBlocked() && rk?.GetValue(RunValueName) is string s && OurLoginCommand(s);
        }
        catch { return false; }
    }

    public object SetAutoStartEnabled(bool enable,bool? tray=null)
    {
        lock(_loginLock)return SetLoginLocked(enable,tray);
    }
    private object SetLoginLocked(bool enable,bool? tray)
    {
        if (_headlessOrIsolated)
            return new { ok = true, autoStartEnabled = enable, message = $"Auto-start {(enable ? "enabled" : "disabled")} (simulated in isolated test mode)." };
        try
        {
            using var rk = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath);
            string? old=rk.GetValue(RunValueName) as string;
            var check=InspectLoginTask();
            string? task=check.Command;
            if(_watcherRecovery!=null || check.State is not ("active" or "missing"))
                return new {ok=false,message="Review watcher recovery and the UCC sign-in task in Windows Task Scheduler. No registration was changed."};
            if (enable && RunStartupBlocked())
                return new {ok=false,message="Windows Startup has disabled this entry or could not verify it. Review UCC in Windows Settings → Apps → Startup."};
            if(old!=null && !OurLoginCommand(old))
                return new {ok=false,message="Another UCC installation owns sign-in. Change it in that installation first."};
            bool minimized=tray??_config.StartInTray, fallback=false;
            if(enable)
            {
                string exe=Environment.ProcessPath??"";
                if(string.IsNullOrWhiteSpace(exe))return new {ok=false,message="Executable path unavailable."};
                string command=BuildAutoStartCommand(exe,minimized);
                if(RegisterLoginTask(command))
                {
                    if(old!=null && rk.GetValue(RunValueName) as string==old)rk.DeleteValue(RunValueName,false);
                }
                else
                {
                    if(task!=null || InspectLoginTask().State!="missing" || rk.GetValue(RunValueName) as string!=old)
                        return new {ok=false,message="Could not verify the sign-in task. Previous preferences retained."};
                    rk.SetValue(RunValueName,command,Microsoft.Win32.RegistryValueKind.String);
                    fallback=true;
                }
                if(!string.Equals(ReadLoginTask()??rk.GetValue(RunValueName) as string,command,StringComparison.OrdinalIgnoreCase))
                    return new {ok=false,message="Windows sign-in registration could not be verified."};
            }
            else
            {
                if(task!=null && ReadLoginTask()==task)LoginScheduler().GetFolder("\\").DeleteTask(LoginTaskName,0);
                if(old!=null && rk.GetValue(RunValueName) as string==old)rk.DeleteValue(RunValueName,false);
                if(InspectLoginTask().State!="missing" || GetAutoStartEnabled())return new {ok=false,message="Windows sign-in is still enabled."};
            }
            lock(_cfgLock)
            {
                _config.AutoStartDefaultApplied=true;
                _config.AutoStartOnLogin=enable;
                _config.StartInTray=minimized;
                _config.LoginFallback=fallback;
                SaveConfigInternal(_config);
            }
            string message=!enable?"Sign-in disabled.":fallback?"Enabled through Windows Run. Windows can delay startup.":"Sign-in task verified.";
            _runner.Log("Autostart",message);
            return new {ok=true,autoStartEnabled=enable,fallback,message};
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    public object RequestOledPreview()
    {
        if (_headlessOrIsolated)
            return new { ok = true, message = "Preview simulated cleanly (headless/isolated mode)." };
        if (!_oledLoopAlive)
            return new { ok = false, message = "Native OLED Shield loop is not running — switch to Native mode first." };
        Interlocked.Exchange(ref _previewRequest, 1);
        return new { ok = true, message = "Previewing 0-nit OLED Burn-In Curtain for 2.5s." };
    }

    public async Task<object> SetModeAsync(bool useNative)
    {
        lock (_cfgLock)
            if (_watcherRecovery != null) return new { ok=false, message=WatcherBlocked };
        if (_headlessOrIsolated)
        {
            lock (_cfgLock)
            {
                _config.UseNativeWatchers = useNative;
                SaveConfigInternal(_config);
            }
            return new
            {
                ok = true,
                useNative,
                message = useNative ? "Switched config to Native mode (test mode: tasks untouched)." : "Switched config to Legacy mode (test mode: tasks untouched)."
            };
        }

        if (useNative)
        {
            // Disable & stop the 3 legacy PS1 scheduled tasks (reversible — never deleted!)
            string ps = @"
$names = @('GameTools-OledIdleGuard','GameTools-EQ-Auto','GameTools-ControllerCouchWake')
foreach ($n in $names) {
  if (Get-ScheduledTask -TaskName $n -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $n -ErrorAction SilentlyContinue
    Disable-ScheduledTask -TaskName $n -ErrorAction SilentlyContinue | Out-Null
  }
}
Get-CimInstance Win32_Process -Filter ""Name='powershell.exe'"" | Where-Object {
  $_.CommandLine -match 'Start-OledIdleGuard\.ps1|EQ-Auto\.ps1|Watch-ControllerCouchWake\.ps1'
} | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Remove-Item '" + Path.Combine(ProcessRunner.GameToolsDir, "oled-guard.pid").Replace("'", "''") + @"' -Force -ErrorAction SilentlyContinue
Write-Output 'LEGACY_DISABLED'
";
            await _runner.RunPsCommandAsync(ps, 15000, true, "Disable 3 Legacy PowerShell Watchers");

            lock (_cfgLock)
            {
                _config.UseNativeWatchers = true;
                SaveConfigInternal(_config);
            }
            Start(headlessOrIsolated: false);
            _taskCacheUtc = DateTime.MinValue;
            return new { ok = true, useNative = true, message = "Native C# watchers active! All 3 legacy PowerShell tasks are disabled (reversible anytime)." };
        }
        else
        {
            Stop();
            lock (_cfgLock)
            {
                _config.UseNativeWatchers = false;
                SaveConfigInternal(_config);
            }
            string ps = @"
$names = @('GameTools-OledIdleGuard','GameTools-EQ-Auto','GameTools-ControllerCouchWake')
foreach ($n in $names) {
  if (Get-ScheduledTask -TaskName $n -ErrorAction SilentlyContinue) {
    Enable-ScheduledTask -TaskName $n -ErrorAction SilentlyContinue | Out-Null
    Start-ScheduledTask -TaskName $n -ErrorAction SilentlyContinue
  }
}
Write-Output 'LEGACY_ENABLED'
";
            await _runner.RunPsCommandAsync(ps, 15000, true, "Re-enable 3 Legacy PowerShell Watchers");
            _taskCacheUtc = DateTime.MinValue;
            return new { ok = true, useNative = false, message = "Native watchers stopped and all 3 legacy PowerShell tasks re-enabled & started." };
        }
    }

    private (string Method,bool Enabled,bool? Tray,string? Notice) ActualLogin()
    {
        if(_headlessOrIsolated)return ("Isolated session",false,null,"Windows settings unavailable in a test session.");
        try
        {
            var task=InspectLoginTask();
            using var rk=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath,false);
            var run=rk?.GetValue(RunValueName) as string;
            bool blocked=RunStartupBlocked();
            var warning=task.State switch
            {
                "disabled"=>"Task disabled in Windows Task Scheduler.",
                "foreign"=>"A different task owns this name. Review it in Task Scheduler.",
                "unavailable"=>"Windows Task Scheduler could not be read.",
                _ when run!=null&&!OurLoginCommand(run)=>"Another installation owns the Windows Run entry.",
                _ when blocked=>"Check Windows Settings → Apps → Startup.",
                _=>null
            };
            if(task.Command!=null)return ("Task Scheduler",true,IsTrayCommand(task.Command),warning);
            if(!blocked&&run!=null&&OurLoginCommand(run))return ("Windows Run",true,IsTrayCommand(run),warning);
            return ("No verified registration",false,null,warning);
        }
        catch{return ("Unknown",false,null,"Windows startup status unavailable.");}
    }

    public async Task<object> GetStatusAsync(bool forceRefreshTasks = false)
    {
        if (!_headlessOrIsolated && (forceRefreshTasks || (DateTime.UtcNow - _taskCacheUtc).TotalSeconds >= 10))
        {
            _cachedTasks = await QueryLegacyTasksAsync();
            _taskCacheUtc = DateTime.UtcNow;
        }
        var cfg = GetConfigSnapshot();
        var login=ActualLogin();
        return new
        {
            ok = true,
            useNative = cfg.UseNativeWatchers,
            autoStartEnabled=login.Enabled,loginMethod=login.Method,loginTray=login.Tray,
            loginNotice=login.Notice,watcherRecovery=_watcherRecovery,
            configPath = ConfigPath,
            config = cfg,
            legacyTasks = _cachedTasks,
            runtime = new
            {
                oledRunning = _oledLoopAlive,
                oledBlanked = _oledBlanked,
                hotkeyRegistered = _hotkeyRegistered,
                hotkeys = _hotkeyMap.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value),
                videoLockActive = _videoLockActive,
                idleSeconds = Math.Round(_lastIdleSeconds, 1),
                sinceAudioSeconds = _lastSinceAudioSeconds >= 99999 ? -1 : Math.Round(_lastSinceAudioSeconds, 0),
                audioPeak = Math.Round(_lastAudioPeak, 4),
                eqRunning = _eqLoopAlive,
                sessionWatcher = SessionDiagnostics(),
                eqCurrentProfile = _eqCurrentProfile,
                cinemaDarkActive = _cinemaDarkActive,
                esports480Active = _esports480Active,
                lastEqChange = _lastEqChange,
                autoPilotGame = _activeAutoPilotGame,
                autoGpuBoostActive = _autoGpuBoostActive,
                autoPowerPlanActive = _autoPowerPlanActive,
                autoAudioCompat16Active = _autoAudioCompat16Active,
                rtssDisplayCapMode = _lastSyncedRtssDisplayMode,
                indexedLibraryExes = _indexedLibraryExesCount,
                controllerRunning = _padLoopAlive,
                mouseModeActive = _mouseModeActive,
                connectedXInputCount = _connectedXInputCount,
                sonyNintendoCount = _sonyNintendoCount,
                lastChordAction = _lastChordAction,
                ds4AutoSuspendEnabled = GetDs4AutoSuspendRuntimeState().Enabled,
                ds4SuspendedForNativeGame = _ds4SuspendedForNativeGame,
                ds4SuspendedGame = _ds4SuspendedGameName
            }
        };
    }

    private async Task<List<object>> QueryLegacyTasksAsync()
    {
        var list = new List<object>();
        try
        {
            string ps = "@('GameTools-OledIdleGuard','GameTools-EQ-Auto','GameTools-ControllerCouchWake') | ForEach-Object { $t = Get-ScheduledTask -TaskName $_ -ErrorAction SilentlyContinue; [PSCustomObject]@{ name = $_; exists = [bool]$t; state = if ($t) { [string]$t.State } else { 'Missing' } } } | ConvertTo-Json -Compress";
            var res = await _runner.RunPsCommandAsync(ps, 8000);
            if (res.Ok && !string.IsNullOrWhiteSpace(res.StdOut))
            {
                using var doc = JsonDocument.Parse(res.StdOut.Trim());
                var arr = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToArray() : new[] { doc.RootElement };
                foreach (var el in arr)
                {
                    list.Add(new
                    {
                        name = el.GetProperty("name").GetString() ?? "",
                        exists = el.GetProperty("exists").GetBoolean(),
                        state = el.GetProperty("state").GetString() ?? "Unknown"
                    });
                }
            }
        }
        catch { }
        return list;
    }

    private void SyncEsports480JsonEnabled(bool enable)
    {
        try
        {
            string p = Path.Combine(ProcessRunner.GameToolsDir, "esports-480hz-games.json");
            if (File.Exists(p))
            {
                var node = JsonNode.Parse(File.ReadAllText(p))?.AsObject();
                if (node != null)
                {
                    node["enabled"] = enable;
                    File.WriteAllText(p, node.ToJsonString(UccJson.Indented), new UTF8Encoding(false));
                }
            }
        }
        catch { }
    }

    // =========================================================================
    // 1. NATIVE OLED 0-NIT BURN-IN SHIELD + CTRL+ALT+T (STA WINFORMS LOOP)
    // =========================================================================
    private void RunOledStaLoop(CancellationToken ct)
    {
        _oledLoopAlive = true;
        var curtains = new List<Form>();
        bool blanked = false;
        bool previewing = false;
        DateTime previewEndUtc = DateTime.MinValue;
        DateTime lastAudioActive = DateTime.MinValue;
        DateTime lastHotkeyUtc = DateTime.MinValue;

        var tracker = new OledIdleTracker();

        void Wake()
        {
            if (!blanked && !previewing) return;
            blanked = false;
            previewing = false;
            _oledBlanked = false;
            CloseCurtains(curtains);
            try { Cursor.Show(); } catch { }
            _runner.Log("OLED Shield", "Woke displays — 0-nit curtain lifted");
        }

        var activeBindings = new Dictionary<int, GlobalShortcutBinding>();
        var lastPerIdUtc = new Dictionary<int, DateTime>();

        void ExecuteBinding(GlobalShortcutBinding b)
        {
            if (blanked && (b.ActionType is "displaySwitch" or "displayDesk" or "displayTv" or "toggleApp")) Wake();
            ExecuteShortcutBindingCore(b);
        }

        void DispatchHotkey(int id)
        {
            if (!activeBindings.TryGetValue(id, out var b)) return;
            double minGap = b.ActionType is "displaySwitch" or "displayDesk" or "displayTv" ? 1.2 : 0.25;
            if (lastPerIdUtc.TryGetValue(id, out var prev) && (DateTime.UtcNow - prev).TotalSeconds < minGap) return;
            lastPerIdUtc[id] = DateTime.UtcNow;
            ExecuteBinding(b);
        }

        using var hkWin = new HotkeyMessageWindow(DispatchHotkey, (mediaAction, srcTag) =>
        {
            try { _mediaKeyHandler?.Invoke(mediaAction, srcTag); } catch { }
        });
        IntPtr hkHandle = hkWin.Handle;
        _rawMediaRegistered = hkWin.RawInputRegistered;

        void ReloadAllHotkeys()
        {
            foreach (int prevId in activeBindings.Keys.ToList())
            {
                try { Win32Watchers.UnregisterHotKey(hkHandle, prevId); } catch { }
            }
            activeBindings.Clear();
            _hotkeyMap.Clear();

            List<GlobalShortcutBinding> list;
            lock (_cfgLock) { list = (_config.Shortcuts ?? CreateDefaultShortcuts()).ToList(); }

            var states = new List<ShortcutRuntimeStatus>(list.Count);
            bool tvOk = false;
            int nextId = 100;
            foreach (var b in list)
            {
                var st = new ShortcutRuntimeStatus
                {
                    Id = b.Id, Label = b.Label, Hotkey = b.Hotkey,
                    ActionType = b.ActionType, ActionArg = b.ActionArg, Enabled = b.Enabled
                };
                if (!b.Enabled)
                {
                    st.StatusNote = "Disabled";
                    states.Add(st);
                    continue;
                }
                if (!TryParseHotkey(b.Hotkey, out uint mod, out uint vk, out string norm, out string parseErr))
                {
                    st.StatusNote = parseErr;
                    states.Add(st);
                    continue;
                }
                st.Hotkey = norm;
                int regId = nextId++;
                bool ok = Win32Watchers.RegisterHotKey(hkHandle, regId, mod, vk);
                int errCode = ok ? 0 : Marshal.GetLastWin32Error();
                st.Registered = ok;
                st.ErrorCode = errCode;
                st.StatusNote = ok ? "Registered" : (errCode == 1409 ? "Conflict (1409 — used by another app)" : $"Failed (err={errCode})");
                _hotkeyMap[norm] = ok;
                if (ok) activeBindings[regId] = b;
                if (b.Id == "toggle_tv" && ok) tvOk = true;
                if (!ok) _runner.Log("Hotkeys", $"{norm} ({b.Label}) not registered: {st.StatusNote}");
                states.Add(st);
            }

            _hotkeyRegistered = tvOk;
            lock (_hkStateLock) { _shortcutStates = states; }
            Interlocked.Increment(ref _hotkeySyncGen);
        }

        tracker.GetCombinedIdleSeconds(); // prime XInput/WinMM baselines
        Interlocked.Exchange(ref _hotkeysDirty, 0);
        ReloadAllHotkeys();

        using var timer = new System.Windows.Forms.Timer();
        timer.Interval = 300; // fast check for cancel/preview/wake/hotkey reload while gating heavy polling to PollIntervalMs
        DateTime nextPollUtc = DateTime.MinValue;

        timer.Tick += (_, _) =>
        {
            if (ct.IsCancellationRequested)
            {
                if (blanked || previewing) Wake();
                timer.Stop();
                Application.ExitThread();
                return;
            }

            if (Interlocked.Exchange(ref _hotkeysDirty, 0) == 1)
                ReloadAllHotkeys();

            OledWatcherConfig cfg;
            lock (_cfgLock) { cfg = _config.Oled; }

            if (Interlocked.Exchange(ref _forceUnblankRequest, 0) == 1 && (blanked || previewing))
            {
                Wake();
            }

            if (Interlocked.Exchange(ref _previewRequest, 0) == 1)
            {
                if (!blanked && !previewing)
                {
                    previewing = true;
                    previewEndUtc = DateTime.UtcNow.AddMilliseconds(2500);
                    curtains = CreateCurtains(null);
                    try { Cursor.Hide(); } catch { }
                }
            }

            if (previewing)
            {
                if (DateTime.UtcNow >= previewEndUtc) Wake();
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (!blanked && now < nextPollUtc) return;
            nextPollUtc = now.AddMilliseconds(blanked ? 300 : cfg.PollIntervalMs);

            if (!cfg.Enabled)
            {
                if (blanked) Wake();
                _videoLockActive = false;
                return;
            }

            double idle = tracker.GetCombinedIdleSeconds();
            float peak = tracker.GetAudioPeak();
            _lastIdleSeconds = idle;
            _lastAudioPeak = peak;

            if (peak > cfg.AudioThreshold)
                lastAudioActive = now;

            double sinceAudio = lastAudioActive == DateTime.MinValue ? 999999.0 : (now - lastAudioActive).TotalSeconds;
            _lastSinceAudioSeconds = sinceAudio;

            if (blanked)
            {
                if (idle < 1.2 || peak > Math.Max(0.008f, cfg.AudioThreshold * 4f))
                    Wake();
                return;
            }

            if (sinceAudio < cfg.AudioSilenceBufferSeconds)
            {
                _videoLockActive = false;
                return;
            }

            bool videoLock = cfg.RespectVideoDisplayLock && IsVideoPlaybackHoldingDisplay();
            _videoLockActive = videoLock;
            if (videoLock) return;

            bool fs = IsFullscreenOnAnyScreen();
            int threshold = fs ? Math.Max(cfg.DesktopIdleSeconds, cfg.FullscreenIdleSeconds) : cfg.DesktopIdleSeconds;
            if (idle >= threshold)
            {
                blanked = true;
                _oledBlanked = true;
                curtains = CreateCurtains(Wake);
                try { Cursor.Hide(); } catch { }
                _runner.Log("OLED Shield", $"Blanked {curtains.Count} screen(s) to 0-nit black (idle {idle:F0}s, fullscreen={fs})");
            }
        };

        timer.Start();
        try
        {
            Application.Run();
        }
        finally
        {
            if (blanked || previewing) CloseCurtains(curtains);
            try { Cursor.Show(); } catch { }
            foreach (int prevId in activeBindings.Keys.ToList())
            {
                try { Win32Watchers.UnregisterHotKey(hkHandle, prevId); } catch { }
            }
            activeBindings.Clear();
            _hotkeyMap.Clear();
            _rawMediaRegistered = false;
            tracker.Dispose();
            _oledLoopAlive = false;
        }
    }

    private static List<Form> CreateCurtains(Action? onWake)
    {
        var list = new List<Form>();
        Point startPt = Cursor.Position;
        foreach (var scr in Screen.AllScreens)
        {
            var f = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Bounds = scr.Bounds,
                BackColor = Color.Black,
                TopMost = true,
                ShowInTaskbar = false,
                KeyPreview = true
            };
            if (onWake != null)
            {
                f.KeyDown += (_, _) => onWake();
                f.MouseDown += (_, _) => onWake();
                f.MouseMove += (_, _) =>
                {
                    Point cur = Cursor.Position;
                    if (Math.Abs(cur.X - startPt.X) > 3 || Math.Abs(cur.Y - startPt.Y) > 3) onWake();
                };
            }
            f.Show();
            list.Add(f);
        }
        return list;
    }

    private static void CloseCurtains(List<Form> list)
    {
        foreach (var f in list)
        {
            try { f.Close(); f.Dispose(); } catch { }
        }
        list.Clear();
    }

    internal static bool IsFullscreenProcessGameCandidate(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        string stem = Path.GetFileNameWithoutExtension(processName.Trim());
        if (BrowsersSet.Contains(stem) || MediaPlayersSet.Contains(stem)) return false;
        if (stem.Equals("ultimatecontrolcenter", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("explorer", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("shellexperiencehost", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    internal static bool IsForegroundWindowFullscreenOnAnyScreen()
    {
        if (!IsFullscreenOnAnyScreen()) return false;
        try
        {
            IntPtr fg = Win32Watchers.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                Win32Watchers.GetWindowThreadProcessId(fg, out uint pid);
                if (pid > 4)
                {
                    using var p = Process.GetProcessById((int)pid);
                    return IsFullscreenProcessGameCandidate(p.ProcessName);
                }
            }
        }
        catch { }
        return true;
    }

    private static bool IsFullscreenOnAnyScreen()
    {
        IntPtr fg = Win32Watchers.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Win32Watchers.GetDesktopWindow() || fg == Win32Watchers.GetShellWindow()) return false;
        if (!Win32Watchers.GetWindowRect(fg, out var r)) return false;
        foreach (var scr in Screen.AllScreens)
        {
            Rectangle b = scr.Bounds;
            if (r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom) return true;
        }
        return false;
    }

    private static bool IsVideoPlaybackHoldingDisplay()
    {
        try
        {
            if (Win32Watchers.CallNtPowerInformation(16, IntPtr.Zero, 0, out uint state, 4) != 0) return false;
            if ((state & 0x00000002u) == 0) return false; // ES_DISPLAY_REQUIRED
        }
        catch { return false; }

        var snapMedia = ActiveProcessSnapshotService.Shared.GetSnapshot(1200);
        if (snapMedia.Stems.Any(s => MediaPlayersSet.Contains(s))) return true;

        try
        {
            IntPtr fg = Win32Watchers.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                Win32Watchers.GetWindowThreadProcessId(fg, out uint pid);
                if (pid != 0)
                {
                    using var fgProc = Process.GetProcessById((int)pid);
                    if (BrowsersSet.Contains(fgProc.ProcessName)) return true;
                }
            }
        }
        catch { }
        return false;
    }

    // =========================================================================
    // 2. NATIVE AUTO GENRE EQ, CINEMA LIGHTING & 1080P 480HZ ESPORTS SWITCHER
    // =========================================================================
    internal static async Task RetryWatcherAsync(Func<CancellationToken,Task> run, Action<Exception> report,
        CancellationToken ct, int delayMs = 5000)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await run(ct); return; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { report(ex); }
            try { await Task.Delay(delayMs,ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        }
    }

    private void RecordWatcherFault(string stage, Exception ex)
    {
        if (stage == "eq-cinema") _eqLoopAlive = false;
        var old = _lastWatcherFault;
        var fault = new WatcherFault(DateTime.UtcNow, stage, ex.GetType().Name);
        _lastWatcherFault = fault;
        if (old?.Stage == stage && old.Error == fault.Error && (fault.AtUtc - old.AtUtc).TotalMinutes < 1) return;
        try { _runner.Log("Watchers", $"{stage} stopped ({fault.Error}). Retrying in 5 seconds."); } catch { }
    }

    private static int ForegroundPid()
    {
        var window = Win32Watchers.GetForegroundWindow();
        return window != IntPtr.Zero && Win32Watchers.GetWindowThreadProcessId(window, out var pid) != 0 ? (int)pid : 0;
    }

    internal static string SessionBlockReason(EqCinemaWatcherConfig cfg, int pid, string path,
        PassiveGameEntry? game, ProcessTableSnapshot? snap)
    {
        if (!cfg.Enabled) return "watcher-disabled";
        if (!cfg.BoostActiveGameCpuAndTimer) return "cpu-and-timer-disabled";
        if (pid <= 4) return "no-foreground-process";
        if (path.Length == 0) return "process-path-unavailable";
        if (game == null) return "outside-library";
        if (!Path.IsPathFullyQualified(path) || !path.Equals(game.FullExePath,StringComparison.OrdinalIgnoreCase))
            return "path-mismatch";
        if (game.Protected || Wave4SemanticMediaAndHardwareService.DetectAntiCheatProtection(game.GameName,null).IsProtected)
            return "protected-or-excluded";
        if (snap == null || snap.Stems.Count == 0 || !snap.PidsByStem.TryGetValue(game.ExeStem,out var pids) || !pids.Contains(pid))
            return "unverified-process";
        return UniversalPlatformResolver.HasActiveKernelAntiCheat(snap.Stems) ? "active-anti-cheat" : "";
    }

    // Audio, GPU and controller operations may wait on another app. Their latency or a fault must
    // never leave a background process boosted, or prevent the next foreground game being checked.
    private async Task RunForegroundLoopAsync(CancellationToken ct)
    {
        GameSessionLease? lease = null;
        try
        {
            lock (_sessionLock)
            {
                ct.ThrowIfCancellationRequested();
                _sessionLease?.Dispose();
                _sessionLease = lease = new GameSessionLease(_runner);
            }
            while (!ct.IsCancellationRequested)
            {
                EqCinemaWatcherConfig cfg;
                lock (_cfgLock) cfg = _config.EqCinema;
                if (cfg.Enabled) RefreshLibraryExeIndexIfNeeded();
                int pid = cfg.Enabled && cfg.BoostActiveGameCpuAndTimer ? ForegroundPid() : 0;
                var path = TryGetProcessExePathFast(pid);
                _libExeIndex.TryGetValue(Path.GetFileNameWithoutExtension(path), out var candidates);
                var game = candidates?.FirstOrDefault(entry=>path.Equals(entry.FullExePath,StringComparison.OrdinalIgnoreCase));
                var snap = game == null ? null : ActiveProcessSnapshotService.Shared.GetSnapshot(0);
                var reason = SessionBlockReason(cfg, pid, path, game, snap);
                if (pid > 4 && _indexError != "") reason = "index-unavailable";
                else if (pid > 4 && _libExeIndex.Count == 0) reason = "empty-index";
                lock (_sessionLock)
                {
                    ct.ThrowIfCancellationRequested();
                    if (reason == "" && pid != ForegroundPid()) reason = "focus-changed";
                    if (reason == "")
                    {
                        lease.Update(pid,path,game!.GameName,game.Competitive,game.Legacy,true,game.SharedConflict);
                        _sessionCheck = new(DateTime.UtcNow,pid,game.GameName,lease.Reason,lease.Strategy,lease.ActualPriority);
                    }
                    else
                    {
                        lease.Release();
                        _sessionCheck = new(DateTime.UtcNow,pid,game?.GameName ?? "",reason);
                    }
                    // Keep the result available when the user switches back to UCC to inspect it.
                    if (game != null) _lastGameCheck = _sessionCheck;
                    UniversalPlatformResolver.SetHighPrecisionMultimediaTimer(lease.Active);
                }
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(cfg.PollIntervalSeconds,1,15)),ct);
            }
        }
        finally
        {
            lock (_sessionLock)
            {
                if (_sessionLease == lease)
                {
                    _sessionLease = null;
                    UniversalPlatformResolver.SetHighPrecisionMultimediaTimer(false);
                    lease?.Dispose();
                }
            }
        }
    }

    private static string PendingQuietPath => Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","gpu-auto-elevated.flag");

    internal static async Task<ExecResult> RestoreQuietAsync(string marker, Func<string, Task<ExecResult>> setProfile)
    {
        if (!File.Exists(marker)) return new(-1,"","No Quiet restore is pending.",0);
        var result=await setProfile("Quiet");
        if (result.Ok) File.Delete(marker);
        return result;
    }

    private async Task RunEqCinemaLoopAsync(CancellationToken ct)
    {
        _eqLoopAlive = true;
        string eqDir = Path.Combine(ProcessRunner.GameToolsDir, "EQ");
        string eqCfgDir = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
        string activeEq = Path.Combine(eqCfgDir, PcProfileManager.Current.ActiveHeadphoneEqFile);
        string lightTool = Path.Combine(ProcessRunner.GameToolsDir, "Set-DynamicLighting.ps1");
        string oledTool = Path.Combine(ProcessRunner.GameToolsDir, "Set-OledMode.ps1");
        string gmState = Path.Combine(ProcessRunner.GameToolsDir, "gamemode-state.json");
        string dispState = Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt");
        string esportsCfg = Path.Combine(ProcessRunner.GameToolsDir, "esports-480hz-games.json");
        string switchMon = Path.Combine(ProcessRunner.GameToolsDir, "Switch-MonitorMode.ps1");
        string esportsFlag = Path.Combine(ProcessRunner.GameToolsDir, "mode480-auto-esports.flag");
        string pn480Flag = Path.Combine(ProcessRunner.GameToolsDir, "mode480-by-playnite.flag");

        string universalEq = Path.Combine(eqCfgDir, "ucc-headphone-eq.txt");
        string currentEq = "";
        try
        {
            // Seed currentEq from existing active EQ file on cold boot so startup never wipes custom user EQ to neutral!
            if (File.Exists(activeEq))
            {
                string existingTxt = File.ReadAllText(activeEq);
                foreach (var candidate in new[] { "neutral", "natural", "cinematic", "racing" })
                {
                    string cPath = Path.Combine(eqDir, $"mmx330pro-{candidate}.txt");
                    if (File.Exists(cPath) && string.Equals(existingTxt, File.ReadAllText(cPath), StringComparison.Ordinal))
                    {
                        currentEq = candidate;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(currentEq) && existingTxt.Length > 10)
                    currentEq = "custom_boot";
            }
            else if (File.Exists(universalEq))
            {
                string existingUni = File.ReadAllText(universalEq);
                if (existingUni.Length > 10) currentEq = "custom_boot";
            }
        }
        catch { }
        bool hadActiveGameBefore = false;
        bool cinemaDarkActive = false;
        bool esportsSeen = false;
        bool bootPowerSubSettingsApplied = false;
        int consecutiveLive3dTicks = 0;
        string lastNativeDualSenseHandledGame = "";
        bool? lastHidHideAutoIsSim = null;
        DateTime lastPowerLockCheckUtc = DateTime.MinValue;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        string gpuElevFlag = PendingQuietPath;
        long retryGpuAt = 0;
        string pwrElevFlag = Path.Combine(ccDir, "powerplan-auto-elevated.txt");
        bool compatibilityAttempted = false;
        DateTime retryRecoveryUtc = DateTime.MinValue;
        void SetCompatibility(string? game)
        {
            if (_setAudioCompat16Fn == null) return;
            if (game != null && !ct.IsCancellationRequested)
            {
                if (compatibilityAttempted) return;
                compatibilityAttempted = true;
                _autoAudioCompat16Active = _setAudioCompat16Fn(true, game);
            }
            else if (compatibilityAttempted || DateTime.UtcNow >= retryRecoveryUtc || ct.IsCancellationRequested)
            {
                compatibilityAttempted = false;
                retryRecoveryUtc = DateTime.UtcNow.AddMinutes(2);
                _autoAudioCompat16Active = _setAudioCompat16Fn(false, "");
            }
        }

        try
        {
            while (!ct.IsCancellationRequested)
            {
                EqCinemaWatcherConfig cfg;
                lock (_cfgLock) { cfg = _config.EqCinema; }

                if (cfg.Enabled)
                {
                    var snap = ActiveProcessSnapshotService.Shared.GetSnapshot(1200);
                    var running = new HashSet<string>(snap.Stems, StringComparer.OrdinalIgnoreCase);
                    if(snap.PidsByStem.TryGetValue("mpv",out var players) && players.All(CinemaAndSystemService.IsMusicPlayer))
                        running.Remove("mpv");
                    PassiveGameEntry? matchedLibGame = null;
                    PassiveGameEntry? compat16Game = null;
                    string matchedProcExePath = "";
                    bool matchedIsForeground = false;
                    uint fgPid = 0;
                    try
                    {
                        IntPtr fgHwnd = Win32Watchers.GetForegroundWindow();
                        if (fgHwnd != IntPtr.Zero)
                            Win32Watchers.GetWindowThreadProcessId(fgHwnd, out fgPid);
                    }
                    catch { }

                    foreach (var kv in snap.PidsByStem)
                    {
                        string pn = kv.Key;
                        if (!_libExeIndex.TryGetValue(pn, out var candidates)) continue;
                        foreach (int pid in kv.Value)
                        {
                            string procPath = TryGetProcessExePathFast(pid);
                            if (string.IsNullOrEmpty(procPath)) continue;
                            var libHit=candidates.FirstOrDefault(c=>procPath.Equals(c.FullExePath,StringComparison.OrdinalIgnoreCase));
                            if (libHit != null)
                            {
                                bool isFg = fgPid != 0 && pid == (int)fgPid;
                                if (matchedLibGame == null || (isFg && !matchedIsForeground) || (!matchedIsForeground && libHit.NeedsTunedGpu))
                                {
                                    matchedLibGame = libHit;
                                    matchedProcExePath = procPath;
                                    if (isFg) matchedIsForeground = true;
                                }
                                if (libHit.Needs16BitAudio) compat16Game = libHit;
                            }
                        }
                    }

                    var live3d = _live3dOverlayDetector?.Invoke() ?? (false, "", "");
                    // 2-tick anti-blip debounce for unindexed 3D hooks (prevents 1-frame desktop/WebView2 blips from bouncing GPU/PowerPlan!)
                    if (matchedLibGame == null && live3d.Is3dActive) consecutiveLive3dTicks++;
                    else consecutiveLive3dTicks = 0;
                    bool live3dConfirmed = live3d.Is3dActive && (matchedLibGame != null || consecutiveLive3dTicks >= 2);
                    bool anyGameActive = matchedLibGame != null || live3dConfirmed;
                    IsAnyGameActiveStatic = anyGameActive;
                    string activeGameLabel = matchedLibGame?.GameName
                        ?? (!string.IsNullOrWhiteSpace(live3d.ActiveApp) && !live3d.ActiveApp.Equals("Desktop", StringComparison.OrdinalIgnoreCase)
                            ? live3d.ActiveApp
                            : live3d.ActiveExe);
                    _activeAutoPilotGame = anyGameActive ? activeGameLabel : "";

                    string activeGameExePath = matchedProcExePath;
                    if (string.IsNullOrWhiteSpace(activeGameExePath) && !string.IsNullOrWhiteSpace(matchedLibGame?.FullExePath))
                        activeGameExePath = matchedLibGame.FullExePath;
                    if (string.IsNullOrWhiteSpace(activeGameExePath) && live3dConfirmed && !string.IsNullOrWhiteSpace(live3d.ActiveExe))
                    {
                        string lStem = Path.GetFileNameWithoutExtension(live3d.ActiveExe.Trim().Trim('"'));
                        if (!string.IsNullOrWhiteSpace(lStem) && snap.PidsByStem.TryGetValue(lStem, out var lPids) && lPids.Count > 0)
                            activeGameExePath = TryGetProcessExePathFast(lPids[0]);
                        if (string.IsNullOrWhiteSpace(activeGameExePath))
                            activeGameExePath = live3d.ActiveExe;
                    }

                    // A0) Automatic Native Sony DualSense Game DS4Windows Auto-Suspend & Clean Resume
                    bool ds4AutoSuspendEnabled = cfg.AutoControllerMapping && GetDs4AutoSuspendRuntimeState().Enabled;
                    bool nativeDualSenseActive = anyGameActive
                        && ds4AutoSuspendEnabled
                        && IsNativeDualSenseGame(activeGameExePath, activeGameLabel);
                    _nativeDualSenseGameActiveNow = nativeDualSenseActive;

                    if (nativeDualSenseActive)
                    {
                        string ds4Label = !string.IsNullOrWhiteSpace(activeGameLabel)
                            ? activeGameLabel
                            : Path.GetFileNameWithoutExtension(activeGameExePath);
                        if (!string.Equals(lastNativeDualSenseHandledGame, ds4Label, StringComparison.OrdinalIgnoreCase))
                        {
                            lastNativeDualSenseHandledGame = ds4Label;
                            if (HasProcess("DS4Windows"))
                            {
                                string ds4Exe = UniversalPeripheralEngineService.ResolveDs4WindowsExe();
                                if (!string.IsNullOrWhiteSpace(ds4Exe) && File.Exists(ds4Exe))
                                {
                                    try
                                    {
                                        Process.Start(new ProcessStartInfo
                                        {
                                            FileName = ds4Exe,
                                            Arguments = "-command Shutdown",
                                            WorkingDirectory = Path.GetDirectoryName(ds4Exe) ?? ProcessRunner.GameToolsDir,
                                            UseShellExecute = false,
                                            CreateNoWindow = true
                                        });
                                    }
                                    catch { }
                                }
                                _ds4ResumePendingAfterNativeGame = true;
                                SetDs4SuspendedRuntimeState(true, ds4Label);
                                _runner.Log("DS4Windows Auto-Pilot", $"Paused DS4Windows for native Sony DualSense Adaptive Triggers & Haptics ({ds4Label})");
                                LiveEventBus.Emit(
                                    category: "hardware_audio_display",
                                    title: "Paused DS4Windows for native Sony DualSense Adaptive Triggers & Haptics",
                                    summary: $"Gracefully suspended DS4Windows while '{ds4Label}' is active so native Sony DualSense Adaptive Triggers & Haptics work directly.",
                                    severity: "info",
                                    afterValue: ds4Label,
                                    refreshTargets: new[] { "devices" },
                                    jumpTarget: new LiveEventJumpTarget { Tab = "tab-devices", Label = "Controllers" },
                                    source: "DS4Windows Auto-Pilot");
                            }
                        }
                    }
                    else
                    {
                        lastNativeDualSenseHandledGame = "";
                        if (_ds4SuspendedForNativeGame)
                        {
                            SetDs4SuspendedRuntimeState(false, "");
                        }
                    }

                    // A0b) Automatic Per-Game HidHide Sim-Racing vs. Standard Gamepad Zero-UAC Switch
                    if (cfg.AutoControllerMapping && anyGameActive)
                    {
                        string simCheckExe = !string.IsNullOrWhiteSpace(activeGameExePath)
                            ? activeGameExePath
                            : (live3d.ActiveExe ?? matchedLibGame?.ExeStem ?? "");
                        bool isSim = IsSimRacingOrFlightTitle(simCheckExe, activeGameLabel);
                        if (!lastHidHideAutoIsSim.HasValue || lastHidHideAutoIsSim.Value != isSim)
                        {
                            var periph = _peripheralEngine ?? UniversalPeripheralEngineService.ActiveInstance;
                            if (_hidHideGameSwitchHandler != null)
                            {
                                lastHidHideAutoIsSim = isSim;
                                try { await _hidHideGameSwitchHandler(isSim, activeGameLabel); } catch { }
                            }
                            else if (periph != null)
                            {
                                lastHidHideAutoIsSim = isSim;
                                try { await periph.TryApplyZeroUacHidHideGameSwitchAsync(isSim, activeGameLabel); } catch { }
                            }
                        }
                    }

                    // A) Auto Genre EQ (Hardcoded lists + ALL 1,450+ Library Games + Fallback for any active 3D game!)
                    // Yield to Auto-Tune explicit game launch overrides & avoid wiping custom boot EQ when no transition happened!
                    bool autoTuneOverrideActive = IsAutoTuneGameSessionActiveStatic;
                    bool gameTransitioned = anyGameActive != hadActiveGameBefore;
                    hadActiveGameBefore = anyGameActive;
                    if (cfg.AutoGenreEq && Directory.Exists(eqCfgDir) && !autoTuneOverrideActive)
                    {
                        string want = "neutral";
                        if (cfg.Shooters.Any(running.Contains)) want = "natural";
                        else if (cfg.Racers.Any(running.Contains)) want = "racing";
                        else if (cfg.MoviePlayers.Any(running.Contains) || cfg.Cinematic.Any(running.Contains)) want = "cinematic";
                        else if (matchedLibGame != null) want = matchedLibGame.EqPreset;
                        else if (live3d.Is3dActive)
                        {
                            string lBlob = $"{live3d.ActiveApp} {live3d.ActiveExe}";
                            want = PassiveShooterRx.IsMatch(lBlob) ? "natural"
                                : PassiveRacerRx.IsMatch(lBlob) ? "racing"
                                : "cinematic";
                        }

                        // On cold boot at Desktop with a custom EQ already active, keep custom EQ until an actual game/cinema transition occurs
                        bool preserveCustomBootEq = currentEq == "custom_boot" && want == "neutral" && !gameTransitioned;
                        if (want != currentEq && !preserveCustomBootEq)
                        {
                            string src = Path.Combine(eqDir, $"mmx330pro-{want}.txt");
                            if (File.Exists(src))
                            {
                                try
                                {
                                    File.Copy(src, activeEq, overwrite: true);
                                    currentEq = want;
                                    _eqCurrentProfile = want;
                                    _lastEqChange = DateTime.Now.ToString("HH:mm:ss");
                                    _runner.Log("Auto EQ", $"EQ preset -> {want}{(anyGameActive && !string.IsNullOrEmpty(activeGameLabel) ? $" ({activeGameLabel})" : "")}");
                                }
                                catch { }
                            }
                            else if (File.Exists(universalEq))
                            {
                                string? builtIn = AudioAndMicService.GetBuiltInEqPresetText(want);
                                if (!string.IsNullOrEmpty(builtIn))
                                {
                                    try
                                    {
                                        File.WriteAllText(universalEq, builtIn, new UTF8Encoding(false));
                                        currentEq = want;
                                        _eqCurrentProfile = want;
                                        _lastEqChange = DateTime.Now.ToString("HH:mm:ss");
                                        _runner.Log("Auto EQ", $"Universal EQ preset -> {want}");
                                    }
                                    catch { }
                                }
                            }
                        }
                    }

                    SetCompatibility(cfg.AutoAudioCompatPerGame ? compat16Game?.GameName : null);

                    // A3) Passive Per-Game GPU Silicon Auto-Boost OR Permanent 24/7 Max OC Tuned Lock
                    // Dense-LLM PSU Transient Guard ALWAYS takes priority over GPU boost to prevent >600W OCP shutdowns!
                    if (_getGpuProfileFn != null && _setGpuProfileFn != null && !AiAssistantService.IsDenseLlmPowerGuardActive &&
                        Environment.TickCount64 >= retryGpuAt)
                    {
                        bool stockPaused = HardwareAndTvService.RestorePaused || File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "gpu-stock.flag"));
                        if (stockPaused)
                        {
                            _autoGpuBoostActive = false;
                        }
                        else if (cfg.LockGpuTuned24x7 || (cfg.AutoGpuProfilePerGame && !autoTuneOverrideActive))
                        {
                            bool wantTunedNow = cfg.LockGpuTuned24x7 ||
                                (matchedLibGame != null && matchedLibGame.NeedsTunedGpu) ||
                                (matchedLibGame == null && live3dConfirmed && !PassiveLightweightRx.IsMatch($"{live3d.ActiveApp} {live3d.ActiveExe}"));
                            try
                            {
                                string current = _getGpuProfileFn();
                                if (wantTunedNow && current.Equals("Quiet",StringComparison.OrdinalIgnoreCase))
                                {
                                    // Save the prior selection before changing the driver, including
                                    // the interval between a successful write and a process exit.
                                    if (!cfg.LockGpuTuned24x7 && !File.Exists(gpuElevFlag))
                                    {
                                        Directory.CreateDirectory(ccDir);
                                        File.WriteAllText(gpuElevFlag, $"Restore Quiet after {activeGameLabel} ({DateTime.Now:s})", Encoding.UTF8);
                                    }
                                    var result=await _setGpuProfileFn("Tuned");
                                    _autoGpuBoostActive=result.Ok;
                                    if (result.Ok)
                                        _runner.Log("Per-Game Auto-Pilot", "Selected the Tuned GPU profile.");
                                    else
                                    {
                                        retryGpuAt=Environment.TickCount64+30000;
                                        _runner.Log("Per-Game Auto-Pilot","GPU tuning deferred.",result.Combined,true);
                                    }
                                }
                                else if (!wantTunedNow && !anyGameActive && File.Exists(gpuElevFlag))
                                {
                                    var result=await RestoreQuietAsync(gpuElevFlag,_setGpuProfileFn);
                                    if (result.Ok)
                                    {
                                        _autoGpuBoostActive=false;
                                        _runner.Log("Per-Game Auto-Pilot","Restored the Quiet GPU profile after game exit.");
                                    }
                                    else
                                    {
                                        retryGpuAt=Environment.TickCount64+30000;
                                        _runner.Log("Per-Game Auto-Pilot","Quiet restore deferred. Will retry while idle.",result.Combined,true);
                                    }
                                }
                                else if (current=="Tuned" && (cfg.LockGpuTuned24x7 || File.Exists(gpuElevFlag)))
                                    _autoGpuBoostActive = true;
                            }
                            catch (Exception ex)
                            {
                                retryGpuAt=Environment.TickCount64+30000;
                                _runner.Log("Per-Game Auto-Pilot","GPU profile request failed. Will retry.",ex.Message,true);
                            }
                        }
                    }

                    // A4) Windows Power Plan Guard: Either Permanent 24/7 Max-Performance Lock OR Passive Per-Game Elevation
                    var batState = UserCustomizationAndRulesService.ReadBatteryAndPowerState();
                    bool onUnpluggedLaptopBattery = batState.HasBattery && batState.OnBattery;
                    if (cfg.LockMaxPerformancePowerPlan && !onUnpluggedLaptopBattery)
                    {
                        if (File.Exists(pwrElevFlag)) { try { File.Delete(pwrElevFlag); } catch { } }
                        _autoPowerPlanActive = true;
                        if (!bootPowerSubSettingsApplied || (DateTime.UtcNow - lastPowerLockCheckUtc).TotalSeconds >= 30)
                        {
                            lastPowerLockCheckUtc = DateTime.UtcNow;
                            string wantGuid = ResolveMaxPerfPowerPlanGuid(cfg.LockedPowerPlanTarget);
                            string curPlan = GetFastActivePowerPlanGuid();
                            bool switchedPlan = !string.IsNullOrEmpty(wantGuid) && !curPlan.Equals(wantGuid, StringComparison.OrdinalIgnoreCase);
                            if (switchedPlan)
                            {
                                SetPowerPlanGuidSilent(wantGuid);
                            }
                            if (switchedPlan || !bootPowerSubSettingsApplied)
                            {
                                bootPowerSubSettingsApplied = true;
                                EnforceZeroSleepPowerSubSettingsSilent(cfg.CpuMinState100PctWhenLocked);
                                if (switchedPlan)
                                {
                                    string label = cfg.LockedPowerPlanTarget.Equals("high", StringComparison.OrdinalIgnoreCase) ? "High Performance" : "Ultimate Performance";
                                    _runner.Log("Power Lock", $"Re-enforced locked {label} Power Plan + Zero-Sleep AC Sub-Settings (blocked external switch to {curPlan})");
                                }
                            }
                        }
                    }
                    else if (cfg.AutoPowerPlanPerGame && !onUnpluggedLaptopBattery)
                    {
                        if (anyGameActive && !File.Exists(pwrElevFlag))
                        {
                            string curPlan = GetFastActivePowerPlanGuid();
                            // Elevate if currently on Balanced (381b4222...) or Power Saver (a1841308...)
                            if (curPlan is "381b4222-f694-41f0-9685-ff5bb260df2e" or "a1841308-3541-4fab-bc81-f71556f20b4a")
                            {
                                try
                                {
                                    Directory.CreateDirectory(ccDir);
                                    File.WriteAllText(pwrElevFlag, curPlan, Encoding.ASCII);
                                    SetPowerPlanGuidSilent(ResolveMaxPerfPowerPlanGuid(cfg.LockedPowerPlanTarget));
                                    _autoPowerPlanActive = true;
                                    _runner.Log("Per-Game Auto-Pilot", $"Elevated Windows Power Plan -> Max Performance for {activeGameLabel}");
                                }
                                catch { }
                            }
                        }
                        else if (anyGameActive && File.Exists(pwrElevFlag))
                        {
                            _autoPowerPlanActive = true;
                        }
                        else if (!anyGameActive && File.Exists(pwrElevFlag))
                        {
                            try
                            {
                                string prevPlan = File.ReadAllText(pwrElevFlag).Trim();
                                File.Delete(pwrElevFlag);
                                _autoPowerPlanActive = false;
                                if (!string.IsNullOrWhiteSpace(prevPlan))
                                {
                                    SetPowerPlanGuidSilent(prevPlan);
                                    _runner.Log("Per-Game Auto-Pilot", "Restored Desktop Windows Power Plan after game exit");
                                }
                            }
                            catch { }
                        }
                    }

                    // A5) Display-Aware RTSS Per-Game & Global VRR Cap Auto-Sync (Auto VRR | Uncapped Safe/All | Custom FPS | PassiveWait=0)
                    if ((cfg.AutoRtssDisplaySync || _rtssPolicyPending) && Environment.TickCount64 >= _rtssRetryAt && !_headlessOrIsolated &&
                        HardwareAndTvService.DisplayHealth(HardwareAndTvService.PrimaryHz(), HardwareAndTvService.DisplayDrivers())=="ready")
                    {
                        string dispTok = DetectActiveRtssDisplayToken();
                        string effTok = ResolveEffectiveRtssModeToken(cfg, dispTok);
                        if (!string.IsNullOrEmpty(effTok) && !string.Equals(effTok, _lastSyncedRtssDisplayMode, StringComparison.OrdinalIgnoreCase))
                        {
                            string prevTok = _lastSyncedRtssDisplayMode;
                            if (IsRecognizedRtssModeToken(effTok))
                            {
                                bool shouldSync = _rtssPolicyPending || !string.IsNullOrEmpty(prevTok);
                                if (!shouldSync)
                                {
                                    var rtssSnap = InspectRtssVrrState(cfg);
                                    int wantCap = ExpectedGlobalVrrCapForToken(effTok);
                                    shouldSync = rtssSnap.RtssInstalled && (rtssSnap.CurrentGlobalCap != wantCap || (wantCap > 0 && (rtssSnap.CurrentPassiveWait ?? 0) != 0));
                                }
                                if (shouldSync)
                                {
                                    bool managed, synced;
                                    lock (_sessionLock)
                                    {
                                        ct.ThrowIfCancellationRequested();
                                        _sessionLease?.Release();
                                        UniversalPlatformResolver.SetHighPrecisionMultimediaTimer(false);
                                        managed = RequiresRtssTask(effTok, HasRtssWriteHistory()) ||
                                            (InstalledRtssScriptCurrent() && CheckRtssCapsTaskExists());
                                        synced=!File.Exists(SessionCapRecovery.Journal) &&
                                            (managed
                                                ? RunRtssTaskAndWait(effTok)
                                                : TrySyncUserWritableRtssProfilesDirect(effTok,includeExclusions:false));
                                    }
                                    _rtssPolicyPending = !synced;
                                    _lastSyncedRtssDisplayMode = synced ? effTok : "";
                                    if (!synced)
                                    {
                                        _rtssRetryAt = Environment.TickCount64 + 60000;
                                    }
                                    _runner.Log("RTSS VRR Sync",synced
                                        ? $"Completed {effTok} via {(managed ? "protected RTSS task" : "local profiles")}. Verify actual limits in the RTSS status."
                                        : $"Could not confirm {effTok}. Check cap recovery or use Setup → Repair & Sync for protected RTSS profiles. Retrying in one minute.");
                                }
                                else _lastSyncedRtssDisplayMode = effTok;
                            }
                        }
                    }

                    // B) Dark-Room Cinema Lighting & LG TV Filmmaker Mode
                    bool movieOpen = cfg.MoviePlayers.Any(running.Contains);
                    bool inGameMode = File.Exists(gmState);
                    bool onTv = File.Exists(dispState) && (File.ReadAllText(dispState).Trim().Equals("TV", StringComparison.OrdinalIgnoreCase));
                    string lgCli = ProcessRunner.LgTvCli;

                    if ((cfg.CinemaDarkLighting || cfg.LgTvFilmmakerMode) && movieOpen && !cinemaDarkActive && !inGameMode)
                    {
                        cinemaDarkActive = true;
                        _cinemaDarkActive = true;
                        if (cfg.CinemaDarkLighting)
                        {
                            RunHiddenPsFile(lightTool, "-Mode Game");
                            RunHiddenPsFile(oledTool, "-Mode Cinema -NoWindow");
                            var periph = _peripheralEngine ?? UniversalPeripheralEngineService.ActiveInstance;
                            if (periph != null)
                                _ = Task.Run(async () => { try { await periph.SetCinemaDarkRoomBlackoutAsync(true); } catch { } });
                        }
                        if (cfg.LgTvFilmmakerMode && onTv && File.Exists(lgCli))
                            RunHiddenExe(lgCli, "-picturemode hdrFilmMaker");
                        _runner.Log("Cinema", "Dark-Room Cinema ON");
                    }
                    else if (!movieOpen && cinemaDarkActive)
                    {
                        cinemaDarkActive = false;
                        _cinemaDarkActive = false;
                        if (cfg.LgTvFilmmakerMode && onTv && File.Exists(lgCli))
                            RunHiddenExe(lgCli, "-picturemode hdrGame");
                        if (cfg.CinemaDarkLighting && !inGameMode)
                        {
                            RunHiddenPsFile(lightTool, "-Mode Desktop");
                            RunHiddenPsFile(oledTool, "-Mode Desktop -NoWindow");
                            var periph = _peripheralEngine ?? UniversalPeripheralEngineService.ActiveInstance;
                            if (periph != null)
                                _ = Task.Run(async () => { try { await periph.SetCinemaDarkRoomBlackoutAsync(false); } catch { } });
                        }
                        _runner.Log("Cinema", "Dark-Room Cinema OFF");
                    }

                    // C) Hands-free 1080p @ 480 Hz Esports Auto-Switch (respects both cfg.AutoEsports480Hz and esports-480hz-games.json enabled flag)
                    if (cfg.AutoEsports480Hz && !_headlessOrIsolated && File.Exists(esportsCfg) && File.Exists(switchMon)
                        && HardwareAndTvService.DisplayHealth(HardwareAndTvService.PrimaryHz(), HardwareAndTvService.DisplayDrivers())=="ready")
                    {
                        RefreshEsportsJsonCache(esportsCfg);
                        {
                            string? hit = _esportsJsonEnabled ? _esportsJsonProcs.FirstOrDefault(running.Contains) : null;
                            if (hit != null && !esportsSeen)
                            {
                                esportsSeen = true;
                                if (!onTv && !File.Exists(pn480Flag) && !File.Exists(esportsFlag))
                                {
                                    var primary = Screen.PrimaryScreen;
                                    if (primary != null && primary.Bounds.Width >= 3000)
                                    {
                                        try { File.WriteAllText(esportsFlag, $"auto-switched to 1080p 480 Hz at {DateTime.Now:s} for {hit}", Encoding.UTF8); } catch { }
                                        RunHiddenPsFile(switchMon, "-Mode 480 -Quiet");
                                        _lastSyncedRtssDisplayMode = "";
                                        _esports480Active = true;
                                        _runner.Log("Esports 480Hz", $"Auto-switched 1080p 480 Hz for {hit}");
                                    }
                                }
                            }
                            else if (hit == null && esportsSeen)
                            {
                                esportsSeen = false;
                                _esports480Active = false;
                                if (File.Exists(esportsFlag))
                                {
                                    try { File.Delete(esportsFlag); } catch { }
                                    if (!onTv)
                                    {
                                        RunHiddenPsFile(switchMon, "-Mode 4K -Quiet");
                                        _lastSyncedRtssDisplayMode = "";
                                        _runner.Log("Esports 480Hz", "Restored 4K 240 Hz");
                                    }
                                }
                            }
                        }
                    }
                }

                if(!cfg.Enabled)
                {
                    SetCompatibility(null);
                }
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(cfg.PollIntervalSeconds, 1, 15)), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            _eqLoopAlive = false;
            SetCompatibility(null);
        }
    }

    private void RefreshEsportsJsonCache(string path)
    {
        try
        {
            var mt = File.GetLastWriteTimeUtc(path);
            if (mt == _esportsJsonMtime) return;
            _esportsJsonMtime = mt;
            var node = JsonNode.Parse(File.ReadAllText(path));
            _esportsJsonEnabled = node?["enabled"]?.GetValue<bool>() ?? true;
            var procs = new List<string>();
            if (node?["processes"] is JsonArray arr)
            {
                foreach (var x in arr)
                {
                    string? s = x?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(s)) procs.Add(s.Trim());
                }
            }
            _esportsJsonProcs = procs;
        }
        catch { }
    }

    // =========================================================================
    // 3. NATIVE UNIVERSAL CONTROLLER COUCH, REPLAY, MOUSE & ALT+F4 LISTENER
    // =========================================================================
    private async Task RunControllerLoopAsync(CancellationToken ct)
    {
        _padLoopAlive = true;
        var pad = new UniversalPadPoller();
        string dispState = Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt");
        string gmState = Path.Combine(ProcessRunner.GameToolsDir, "gamemode-state.json");
        string ds4Pause = Path.Combine(ProcessRunner.GameToolsDir, "ds4w-pause.flag");

        bool ds4Attempted=false;
        long ds4RetryAt = 0;
        int holdTicks = 0, replayTicks = 0, mouseToggleTicks = 0, quitTicks = 0, voiceTicks = 0, ds4Ticks = 0;
        int lastGuidePad = 0, mousePad = 0;
        bool mouseMode = false;
        DateTime lastMouseUse = DateTime.UtcNow;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                ControllerWatcherConfig cfg;
                lock (_cfgLock) { cfg = _config.Controller; }
                int pollMs = Math.Clamp(cfg.PollIntervalMs, 100, 1000);

                if (!cfg.Enabled)
                {
                    if (mouseMode) { mouseMode = false; _mouseModeActive = false; pad.ResetMouseButtons(); }
                    await Task.Delay(500, ct);
                    continue;
                }

                if(!cfg.AutoStartDs4Windows)ds4Attempted=false;
                if (!PcProfileManager.LocalOnly && (cfg.AutoStartDs4Windows || _ds4ResumePendingAfterNativeGame) && ++ds4Ticks >= Math.Max(1, 3000 / pollMs))
                {
                    ds4Ticks = 0;
                    bool connected=pad.HasSonyOrNintendoConnected();
                    if (!connected)ds4Attempted=false;
                    bool running=HasProcess("DS4Windows");
                    if (running)
                    {
                        ds4Attempted=connected;
                        _ds4ResumePendingAfterNativeGame=false;
                    }
                    if (!_ds4SuspendedForNativeGame && !_nativeDualSenseGameActiveNow && !File.Exists(ds4Pause) && !running)
                    {
                        bool resumedAfterNative = _ds4ResumePendingAfterNativeGame;
                        bool shouldWake = resumedAfterNative || (cfg.AutoStartDs4Windows && connected && !ds4Attempted);
                        string ds4Exe = shouldWake ? UniversalPeripheralEngineService.ResolveDs4WindowsExe() : "";
                        if (shouldWake && Environment.TickCount64 >= ds4RetryAt && !string.IsNullOrWhiteSpace(ds4Exe) && File.Exists(ds4Exe))
                        {
                            try
                            {
                                ds4RetryAt = Environment.TickCount64 + 30000;
                                using var sc = new System.ServiceProcess.ServiceController("ViGEmBus");
                                _ = sc.Status;
                                using var launched=Process.Start(new ProcessStartInfo
                                {
                                    FileName = ds4Exe,
                                    Arguments = "-m",
                                    WorkingDirectory = Path.GetDirectoryName(ds4Exe) ?? ProcessRunner.GameToolsDir,
                                    UseShellExecute = false
                                });
                                if (launched != null && !launched.HasExited)
                                {
                                    ds4Attempted=true;
                                    _ds4ResumePendingAfterNativeGame=false;
                                }
                                _lastChordAction=launched==null?"DS4Windows launch unconfirmed":
                                    $"{(resumedAfterNative?"Resume":"Start")} requested for DS4Windows ({DateTime.Now:HH:mm:ss})";
                            }
                            catch(Exception ex)
                            {
                                _lastChordAction="DS4Windows did not start. Check Devices before retrying.";
                                _runner.Log("Controller",_lastChordAction,ex.Message);
                            }
                        }
                    }
                }

                int chord = pad.PollControllerChord(_customMouseChord);
                _connectedXInputCount = pad.ConnectedXInputCount;
                _sonyNintendoCount = pad.SonyNintendoCount;

                if (mouseMode)
                {
                    int exitHoldTicks = Math.Max(1, cfg.MouseHoldMs / 16);
                    if (chord >= 20 && chord <= 24)
                    {
                        mouseToggleTicks++;
                        if (mouseToggleTicks >= exitHoldTicks)
                        {
                            mouseMode = false;
                            _mouseModeActive = false;
                            pad.ResetMouseButtons();
                            pad.PulseRumble(mousePad, 120);
                            _lastChordAction = $"Couch Mouse Mode OFF ({DateTime.Now:HH:mm:ss})";
                            mouseToggleTicks = 0;
                            await Task.Delay(600, ct);
                            continue;
                        }
                    }
                    else mouseToggleTicks = 0;

                    if (pad.StepMouseFrame(mousePad)) lastMouseUse = DateTime.UtcNow;
                    else if ((DateTime.UtcNow - lastMouseUse).TotalSeconds > cfg.MouseIdleExitSeconds)
                    {
                        mouseMode = false;
                        _mouseModeActive = false;
                        pad.ResetMouseButtons();
                    }
                    await Task.Delay(16, ct);
                    continue;
                }

                int tvMinTicks = Math.Max(2, (int)Math.Round(cfg.TvToggleHoldSeconds * 1000.0 / pollMs));
                int tvMaxTicks = tvMinTicks + Math.Max(8, (int)Math.Round(2500.0 / pollMs));
                int replayNeedTicks = Math.Max(1, (int)Math.Round((double)cfg.ReplayHoldMs / pollMs));
                int mouseNeedTicks = Math.Max(1, (int)Math.Round((double)cfg.MouseHoldMs / pollMs));
                int quitNeedTicks = Math.Max(2, (int)Math.Round(cfg.AltF4HoldSeconds * 1000.0 / pollMs));
                int voiceNeedTicks = Math.Max(1, (int)Math.Round((double)cfg.VoiceChordHoldMs / pollMs));

                if (cfg.AltF4ChordEnabled && chord >= 30 && chord <= 34)
                {
                    voiceTicks = 0;
                    quitTicks++;
                    if (quitTicks >= quitNeedTicks)
                    {
                        int pIdx = chord - 30;
                        pad.PulseRumble(pIdx, 260);
                        pad.SendAltF4();
                        _lastChordAction = $"Alt+F4 sent ({DateTime.Now:HH:mm:ss})";
                        _runner.Log("Controller", _lastChordAction);
                        quitTicks = 0;
                        await Task.Delay(2000, ct);
                        continue;
                    }
                }
                else if (cfg.VoiceChordEnabled && chord >= 40 && chord <= 44)
                {
                    quitTicks = 0; mouseToggleTicks = 0; replayTicks = 0; holdTicks = 0;
                    voiceTicks++;
                    if (voiceTicks >= voiceNeedTicks)
                    {
                        int pIdx = chord - 40;
                        pad.PulseRumble(pIdx, 150);
                        _voiceCopilotHandler?.Invoke();
                        _lastChordAction = $"Voice Copilot chord triggered ({DateTime.Now:HH:mm:ss})";
                        _runner.Log("Controller", _lastChordAction);
                        voiceTicks = 0;
                        await Task.Delay(1200, ct);
                        continue;
                    }
                }
                else if (cfg.MouseModeEnabled && chord >= 20 && chord <= 24)
                {
                    quitTicks = 0; voiceTicks = 0;
                    mouseToggleTicks++;
                    if (mouseToggleTicks >= mouseNeedTicks)
                    {
                        mousePad = chord - 20;
                        mouseMode = true;
                        _mouseModeActive = true;
                        lastMouseUse = DateTime.UtcNow;
                        pad.PulseRumble(mousePad, 160);
                        _lastChordAction = $"Couch Mouse Mode ON ({DateTime.Now:HH:mm:ss})";
                        mouseToggleTicks = 0;
                        await Task.Delay(500, ct);
                        continue;
                    }
                }
                else if (cfg.ReplayChordEnabled && chord >= 10 && chord <= 14)
                {
                    quitTicks = 0; voiceTicks = 0; mouseToggleTicks = 0; holdTicks = 0;
                    replayTicks++;
                    if (replayTicks >= replayNeedTicks)
                    {
                        int pIdx = chord - 10;
                        // Prefer UCC's own Zero-Copy ddagrab Instant Replay / Bookmark handler over raw Ctrl+Shift+S!
                        if (_timelineMarkerHandler != null)
                        {
                            _timelineMarkerHandler.Invoke();
                            pad.PulseRumble(pIdx, 140);
                            _lastChordAction = $"Instant Replay / Bookmark triggered ({DateTime.Now:HH:mm:ss})";
                        }
                        else
                        {
                            pad.TriggerReplaySaveAndDoublePulse(pIdx);
                            _lastChordAction = $"Replay chord triggered ({DateTime.Now:HH:mm:ss})";
                        }
                        _runner.Log("Controller", _lastChordAction);
                        replayTicks = 0;
                        await Task.Delay(2000, ct);
                        continue;
                    }
                }
                else if (cfg.TvToggleEnabled && chord >= 0 && chord <= 4)
                {
                    quitTicks = 0; voiceTicks = 0; mouseToggleTicks = 0; replayTicks = 0;
                    lastGuidePad = chord;
                    holdTicks++;
                    if (holdTicks == tvMinTicks) pad.PulseRumble(lastGuidePad);
                }
                else
                {
                    quitTicks = 0; voiceTicks = 0; mouseToggleTicks = 0; replayTicks = 0;
                    if (cfg.TvToggleEnabled && holdTicks >= tvMinTicks && holdTicks <= tvMaxTicks)
                    {
                        var dispInfo = NativeDisplaySwitchHelper.GetActiveDisplayInfo();
                        bool onTv = dispInfo.Mode == "TV";
                        bool pnFull = HasProcess("Playnite.FullscreenApp");
                        if (onTv || pnFull)
                        {
                            if (pnFull) { ClosePlayniteFullscreen(); await Task.Delay(600, ct); }
                            if (_displaySwitchHandler != null)
                                _ = Task.Run(async () => { try { await _displaySwitchHandler("Desk"); } catch { } });
                            else
                                RunCouchToggleScript("-Mode Desk -PowerOffTv");
                            _lastChordAction = $"Switched to 32\" Desk ({DateTime.Now:HH:mm:ss})";
                        }
                        else
                        {
                            if (_displaySwitchHandler != null)
                                _ = Task.Run(async () => { try { await _displaySwitchHandler("TV"); } catch { } });
                            else
                            {
                                bool pnRetired = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\playnite-retired.flag"));
                                bool mediaOrGame = pnRetired || File.Exists(gmState) || HasAnyProcess(new[] { "mpc-hc64", "mpc-hc", "vlc", "mpv", "stremio", "plex", "kodi" });
                                RunCouchToggleScript(mediaOrGame ? "-Mode TV -NoPlaynite" : "-Mode TV -LaunchPlaynite -WaitAndRestore");
                            }
                            _lastChordAction = $"Switched to 48\" LG TV ({DateTime.Now:HH:mm:ss})";
                        }
                        _runner.Log("Controller", _lastChordAction);
                        holdTicks = 0;
                        await Task.Delay(4000, ct);
                        continue;
                    }
                    holdTicks = 0;
                }

                await Task.Delay(pollMs, ct);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (mouseMode) pad.ResetMouseButtons();
            _mouseModeActive = false;
            _padLoopAlive = false;
        }
    }

    private static bool HasProcess(string name) =>
        ActiveProcessSnapshotService.Shared.IsRunning(name, 1200);

    private static bool HasAnyProcess(IEnumerable<string> names)
    {
        var snap = ActiveProcessSnapshotService.Shared.GetSnapshot(1200);
        return names.Any(n => snap.IsRunning(n));
    }

    private static void ClosePlayniteFullscreen()
    {
        foreach (var p in Process.GetProcessesByName("Playnite.FullscreenApp"))
        {
            try { p.CloseMainWindow(); } catch { }
            finally { try { p.Dispose(); } catch { } }
        }
    }

    private static void RunCouchToggleScript(string args)
    {
        string script = Path.Combine(ProcessRunner.GameToolsDir, "Switch-CouchTvMode.ps1");
        if (File.Exists(script)) RunHiddenPsFile(script, args);
    }

    private static void RunHiddenPsFile(string scriptPath, string extraArgs, ProcessRunner? runner = null, string? label = null)
    {
        scriptPath = ProcessRunner.ResolveScriptPath(scriptPath);
        if (!File.Exists(scriptPath)) return;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ProcessRunner.PsExe,
                Arguments = $"-NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\" {extraArgs}".Trim(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = runner != null,
                RedirectStandardError = runner != null
            };
            var proc = Process.Start(psi);
            if (proc != null && runner != null)
            {
                var errBuf = new StringBuilder();
                proc.OutputDataReceived += (_, _) => { };
                proc.ErrorDataReceived += (_, ev) => { if (ev.Data != null && errBuf.Length < 4000) errBuf.AppendLine(ev.Data); };
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                string lbl = label ?? Path.GetFileName(scriptPath);
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (proc.WaitForExit(45000) && proc.ExitCode != 0)
                            runner.Log("Hotkeys", $"{lbl} exited {proc.ExitCode}", errBuf.ToString().Trim(), true);
                    }
                    catch { }
                    finally { proc.Dispose(); }
                });
            }
        }
        catch (Exception ex)
        {
            runner?.Log("Hotkeys", $"Launch failed for {Path.GetFileName(scriptPath)}", ex.Message, true);
        }
    }

    private static void RunHiddenExe(string exePath, string args)
    {
        if (!File.Exists(exePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch { }
    }

    // =========================================================================
    // WIN32 / COM / XINPUT / WINMM HELPERS (CACHED, ZERO LEAK)
    // =========================================================================
    private sealed class HotkeyMessageWindow : Form
    {
        private readonly Action<int> _onHotkey;
        private readonly Action<string, string>? _onMediaKey;
        private readonly Dictionary<IntPtr, byte[]> _preparsedCache = new();
        private readonly Dictionary<IntPtr, HashSet<ushort>> _activeConsumerUsages = new();
        private readonly Dictionary<string, long> _lastTransportTick = new(StringComparer.Ordinal);
        private long _lastWheelUpTick;
        private long _lastWheelDownTick;
        public bool RawInputRegistered { get; private set; }

        public HotkeyMessageWindow(Action<int> onHotkey, Action<string, string>? onMediaKey = null)
        {
            _onHotkey = onHotkey;
            _onMediaKey = onMediaKey;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Minimized;
        }

        protected override void SetVisibleCore(bool value)
        {
            base.SetVisibleCore(false);
            if (!IsHandleCreated) CreateHandle();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterPassiveMediaRawInput();
        }

        private void RegisterPassiveMediaRawInput()
        {
            try
            {
                int cb = Marshal.SizeOf<Win32Watchers.RAWINPUTDEVICE>();
                var devs = new Win32Watchers.RAWINPUTDEVICE[]
                {
                    // Passive HID Consumer Control sink (0x0C / 0x01): Razer BlackWidow V4 roller & media buttons, Logitech G815 roller & 4 media keys, DACs, headsets
                    new() { usUsagePage = 0x000C, usUsage = 0x0001, dwFlags = 0x00000100u, hwndTarget = Handle },
                    // Passive HID Keyboard sink (0x01 / 0x06): Fn+Media keys & keyboards emitting VK_VOLUME_* / VK_MEDIA_* directly
                    new() { usUsagePage = 0x0001, usUsage = 0x0006, dwFlags = 0x00000100u, hwndTarget = Handle }
                };
                RawInputRegistered = Win32Watchers.RegisterRawInputDevices(devs, (uint)devs.Length, (uint)cb);
            }
            catch { RawInputRegistered = false; }
        }

        private void EmitMediaAction(string action, string source)
        {
            if (_onMediaKey == null) return;
            long nowMs = Environment.TickCount64;
            if (action == "VolumeUp")
            {
                // Deduplicate simultaneous HID Consumer 0xE9 + Keyboard 0xAF for the same single notch (<5ms), while preserving 10-15ms fast roller spins!
                if (nowMs - _lastWheelUpTick < 5) return;
                _lastWheelUpTick = nowMs;
            }
            else if (action == "VolumeDown")
            {
                if (nowMs - _lastWheelDownTick < 5) return;
                _lastWheelDownTick = nowMs;
            }
            else
            {
                // Transport & Mute buttons (Prev, PlayPause, Stop, Next, VolumeMute): 110ms cross-interface debounce
                if (_lastTransportTick.TryGetValue(action, out long prev) && (nowMs - prev) < 110) return;
                _lastTransportTick[action] = nowMs;
            }
            _onMediaKey(action, source);
        }

        private void HandleRawInput(IntPtr hRawInput)
        {
            uint size = 0;
            uint hdrSize = (uint)Marshal.SizeOf<Win32Watchers.RAWINPUTHEADER>();
            if (Win32Watchers.GetRawInputData(hRawInput, 0x10000003u, IntPtr.Zero, ref size, hdrSize) != 0 || size < hdrSize || size > 4096)
                return;

            byte[] buf = new byte[size];
            IntPtr pBuf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Win32Watchers.GetRawInputData(hRawInput, 0x10000003u, pBuf, ref size, hdrSize) == unchecked((uint)-1))
                    return;
                Marshal.Copy(pBuf, buf, 0, (int)size);
                var hdr = Marshal.PtrToStructure<Win32Watchers.RAWINPUTHEADER>(pBuf);
                int off = (int)hdrSize;

                if (hdr.dwType == 1 && buf.Length >= off + 10) // RIM_TYPEKEYBOARD
                {
                    ushort flags = BitConverter.ToUInt16(buf, off + 2);
                    if ((flags & 0x0001) != 0) return; // Ignore key-up (RI_KEY_BREAK)
                    ushort vkey = BitConverter.ToUInt16(buf, off + 6);
                    string? act = vkey switch
                    {
                        0xAD => "VolumeMute",
                        0xAE => "VolumeDown",
                        0xAF => "VolumeUp",
                        0xB0 => "MediaNext",
                        0xB1 => "MediaPrev",
                        0xB2 => "MediaStop",
                        0xB3 => "MediaPlayPause",
                        _ => null
                    };
                    if (act != null) EmitMediaAction(act, "VK");
                }
                else if (hdr.dwType == 2 && buf.Length >= off + 8) // RIM_TYPEHID (Consumer Control 0x0C / 0x01)
                {
                    uint dwSizeHid = BitConverter.ToUInt32(buf, off);
                    uint dwCount = BitConverter.ToUInt32(buf, off + 4);
                    if (dwSizeHid == 0 || dwCount == 0 || buf.Length < off + 8 + (int)(dwSizeHid * dwCount))
                        return;

                    if (!_preparsedCache.TryGetValue(hdr.hDevice, out var preparsed))
                    {
                        uint ppSize = 0;
                        Win32Watchers.GetRawInputDeviceInfo(hdr.hDevice, 0x20000005u, IntPtr.Zero, ref ppSize);
                        if (ppSize == 0 || ppSize > 65536) return;
                        preparsed = new byte[ppSize];
                        IntPtr ppPtr = Marshal.AllocHGlobal((int)ppSize);
                        try
                        {
                            if (Win32Watchers.GetRawInputDeviceInfo(hdr.hDevice, 0x20000005u, ppPtr, ref ppSize) == unchecked((uint)-1))
                                return;
                            Marshal.Copy(ppPtr, preparsed, 0, (int)ppSize);
                            _preparsedCache[hdr.hDevice] = preparsed;
                        }
                        finally { Marshal.FreeHGlobal(ppPtr); }
                    }

                    if (!_activeConsumerUsages.TryGetValue(hdr.hDevice, out var prevHeld))
                    {
                        prevHeld = new HashSet<ushort>();
                        _activeConsumerUsages[hdr.hDevice] = prevHeld;
                    }

                    ushort[] usages = new ushort[16];
                    for (uint r = 0; r < dwCount; r++)
                    {
                        IntPtr repPtr = IntPtr.Add(pBuf, off + 8 + (int)(r * dwSizeHid));
                        uint uLen = (uint)usages.Length;
                        int st = Win32Watchers.HidP_GetUsages(0, 0x000C, 0, usages, ref uLen, preparsed, repPtr, dwSizeHid);
                        var curHeld = new HashSet<ushort>();
                        if (st == 0x00110000) // HIDP_STATUS_SUCCESS
                        {
                            for (int i = 0; i < uLen; i++)
                            {
                                ushort u = usages[i];
                                if (u == 0) continue;
                                curHeld.Add(u);
                                if (!prevHeld.Contains(u))
                                {
                                    string? act = u switch
                                    {
                                        0x00E9 => "VolumeUp",
                                        0x00EA => "VolumeDown",
                                        0x00E2 => "VolumeMute",
                                        0x00CD or 0x00B0 or 0x00B1 => "MediaPlayPause",
                                        0x00B7 => "MediaStop",
                                        0x00B5 => "MediaNext",
                                        0x00B6 => "MediaPrev",
                                        _ => null
                                    };
                                    if (act != null) EmitMediaAction(act, "HID");
                                }
                            }
                        }
                        prevHeld.Clear();
                        foreach (var u in curHeld) prevHeld.Add(u);
                    }
                }
            }
            catch { }
            finally { Marshal.FreeHGlobal(pBuf); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312)
            {
                _onHotkey(m.WParam.ToInt32());
                return;
            }
            if (m.Msg == 0x00FF) // WM_INPUT
            {
                HandleRawInput(m.LParam);
            }
            base.WndProc(ref m);
        }
    }

    private static class Win32Watchers
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICELIST
        {
            public IntPtr hDevice;
            public uint dwType;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RID_DEVICE_INFO_HID
        {
            public uint dwVendorId;
            public uint dwProductId;
            public uint dwVersionNumber;
            public ushort usUsagePage;
            public ushort usUsage;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[]? pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices([In] RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

        /// <summary>
        /// Zero-handle-leak user-mode RawInput HID probe for Sony (0x054C) &amp; Nintendo (0x057E) gamepads.
        /// Prevents calling Windows 11's buggy winmm.dll joyGetPosEx/joyGetDevCapsW (~12 leaked HKCU Registry handles per call!)
        /// when no Sony/Nintendo gamepad is physically connected.
        /// </summary>
        public static (bool HasSonyOrNintendoPad, int TotalHidDevices) ProbeSonyNintendoHidZeroLeak()
        {
            try
            {
                uint count = 0;
                uint listItemSz = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
                if (GetRawInputDeviceList(null, ref count, listItemSz) != 0 || count == 0)
                    return (false, 0);
                var list = new RAWINPUTDEVICELIST[count];
                uint res = GetRawInputDeviceList(list, ref count, listItemSz);
                if (res == uint.MaxValue) return (false, 0);

                int hidCount = 0;
                // RID_DEVICE_INFO is 32 bytes: [0..3]=cbSize, [4..7]=dwType, [8..27]=RID_DEVICE_INFO_HID
                IntPtr infoBuf = Marshal.AllocHGlobal(64);
                try
                {
                    for (int i = 0; i < res; i++)
                    {
                        if (list[i].dwType != 2) continue; // RIM_TYPEHID = 2
                        hidCount++;
                        uint sz = 32;
                        Marshal.WriteInt32(infoBuf, 0, 32);
                        if (GetRawInputDeviceInfo(list[i].hDevice, 0x2000000b, infoBuf, ref sz) != uint.MaxValue)
                        {
                            var hid = Marshal.PtrToStructure<RID_DEVICE_INFO_HID>(IntPtr.Add(infoBuf, 8));
                            if (hid.usUsagePage == 0x01 && (hid.usUsage == 0x04 || hid.usUsage == 0x05)
                                && (hid.dwVendorId == 0x054C || hid.dwVendorId == 0x057E))
                            {
                                return (true, hidCount);
                            }
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(infoBuf); }
                return (false, hidCount);
            }
            catch { return (false, 0); }
        }

        [DllImport("hid.dll", SetLastError = false)]
        public static extern int HidP_GetUsages(
            int ReportType,
            ushort UsagePage,
            ushort LinkCollection,
            [Out] ushort[] UsageList,
            ref uint UsageLength,
            [In] byte[] PreparsedData,
            IntPtr Report,
            uint ReportLength);
        [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct XINPUT_GAMEPAD { public ushort wButtons; public byte bLeftTrigger, bRightTrigger; public short sThumbLX, sThumbLY, sThumbRX, sThumbRY; }
        [StructLayout(LayoutKind.Sequential)] public struct XINPUT_STATE { public uint dwPacketNumber; public XINPUT_GAMEPAD Gamepad; }
        [StructLayout(LayoutKind.Sequential)] public struct XINPUT_VIBRATION { public ushort wLeftMotorSpeed, wRightMotorSpeed; }
        [StructLayout(LayoutKind.Sequential)] public struct JOYINFOEX { public uint dwSize, dwFlags, dwXpos, dwYpos, dwZpos, dwRpos, dwUpos, dwVpos, dwButtons, dwButtonNumber, dwPOV, dwReserved1, dwReserved2; }

        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);
        [DllImport("xinput1_4.dll", EntryPoint = "#100")] public static extern uint XInputGetStateEx14(uint dwUserIndex, out XINPUT_STATE pState);
        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] public static extern uint XInputGetState14(uint dwUserIndex, out XINPUT_STATE pState);
        [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")] public static extern uint XInputSetState14(uint dwUserIndex, ref XINPUT_VIBRATION pVibration);
        [DllImport("winmm.dll")] public static extern uint joyGetNumDevs();
        [DllImport("winmm.dll")] public static extern uint joyGetDevCapsW(uint uJoyID, byte[] pjc, uint cbjc);
        [DllImport("winmm.dll")] public static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);
        [DllImport("powrprof.dll")] public static extern uint CallNtPowerInformation(int InformationLevel, IntPtr lpInputBuffer, uint nInputBufferSize, out uint lpOutputBuffer, uint nOutputBufferSize);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] public class MMDeviceEnumeratorCom { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }
        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float pfPeak);
        }
    }

    private sealed class OledIdleTracker : IDisposable
    {
        private readonly uint[] _lastPackets = new uint[4];
        private readonly bool[] _xinputConnected = new bool[4];
        private bool _xinputInit;
        private DateTime _lastXInputScan = DateTime.MinValue;
        private DateTime _lastPadChange = DateTime.UtcNow;
        private Win32Watchers.IAudioMeterInformation? _meter0;
        private Win32Watchers.IAudioMeterInformation? _meter1;
        private DateTime _lastMeterRefresh = DateTime.MinValue;

        public double GetCombinedIdleSeconds()
        {
            DateTime now = DateTime.UtcNow;
            try
            {
                bool probeEmpty = !_xinputInit || (now - _lastXInputScan).TotalSeconds >= 6.0;
                if (probeEmpty) _lastXInputScan = now;
                for (uint i = 0; i < 4; i++)
                {
                    if (!probeEmpty && !_xinputConnected[i]) continue;
                    if (Win32Watchers.XInputGetState14(i, out var st) == 0)
                    {
                        _xinputConnected[i] = true;
                        if (!_xinputInit) _lastPackets[i] = st.dwPacketNumber;
                        else if (st.dwPacketNumber != _lastPackets[i])
                        {
                            _lastPackets[i] = st.dwPacketNumber;
                            _lastPadChange = now;
                        }
                    }
                    else _xinputConnected[i] = false;
                }
                _xinputInit = true;
            }
            catch { }

            // Intentionally avoid polling legacy winmm.dll joyGetPosEx here: on Windows 11 24H2/26H2,
            // every joyGetPosEx call leaks ~12 DirectInput HKCU registry handles inside winmm.dll!
            var lii = new Win32Watchers.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<Win32Watchers.LASTINPUTINFO>() };
            double kbm = Win32Watchers.GetLastInputInfo(ref lii) ? unchecked((uint)Environment.TickCount - lii.dwTime) / 1000.0 : 0;
            return Math.Min(kbm, (now - _lastPadChange).TotalSeconds);
        }

        public float GetAudioPeak()
        {
            if ((DateTime.UtcNow - _lastMeterRefresh).TotalSeconds >= 15.0)
            {
                ReleaseMeter(ref _meter0);
                ReleaseMeter(ref _meter1);
                Win32Watchers.IMMDeviceEnumerator? en = null;
                try
                {
                    en = (Win32Watchers.IMMDeviceEnumerator)new Win32Watchers.MMDeviceEnumeratorCom();
                    _meter0 = ResolveMeter(en, 0);
                    _meter1 = ResolveMeter(en, 1);
                }
                catch { }
                finally { if (en != null) try { Marshal.ReleaseComObject(en); } catch { } }
                _lastMeterRefresh = DateTime.UtcNow;
            }
            return Math.Max(ReadMeter(ref _meter0), ReadMeter(ref _meter1));
        }

        private float ReadMeter(ref Win32Watchers.IAudioMeterInformation? meter)
        {
            if (meter == null) return 0f;
            try
            {
                if (meter.GetPeakValue(out float peak) != 0)
                {
                    ReleaseMeter(ref meter);
                    _lastMeterRefresh = DateTime.MinValue;
                    return 0f;
                }
                return peak;
            }
            catch
            {
                ReleaseMeter(ref meter);
                _lastMeterRefresh = DateTime.MinValue;
                return 0f;
            }
        }

        private static Win32Watchers.IAudioMeterInformation? ResolveMeter(Win32Watchers.IMMDeviceEnumerator en, int role)
        {
            Win32Watchers.IMMDevice? dev = null;
            object? obj = null;
            try
            {
                if (en.GetDefaultAudioEndpoint(0, role, out dev) != 0 || dev == null) return null;
                var iid = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out obj) != 0 || obj == null) return null;
                return (Win32Watchers.IAudioMeterInformation)obj;
            }
            catch
            {
                if (obj != null) try { Marshal.ReleaseComObject(obj); } catch { }
                return null;
            }
            finally { if (dev != null) try { Marshal.ReleaseComObject(dev); } catch { } }
        }

        private static void ReleaseMeter(ref Win32Watchers.IAudioMeterInformation? m)
        {
            if (m != null) { try { Marshal.ReleaseComObject(m); } catch { } m = null; }
        }

        public void Dispose() { ReleaseMeter(ref _meter0); ReleaseMeter(ref _meter1); }
    }

    private sealed class UniversalPadPoller
    {
        private readonly bool[] _xinputConnected = new bool[4];
        private DateTime _lastXInputScan = DateTime.MinValue;
        private uint[] _sonySlots = Array.Empty<uint>();
        private DateTime _lastJoyScan = DateTime.MinValue;
        private int _lastHidCountForJoy = -1;
        private bool _prevLeftClick;
        private bool _prevRightClick;
        private int _scrollTick;

        public int ConnectedXInputCount => _xinputConnected.Count(x => x);
        public int SonyNintendoCount => _sonySlots.Length;

        private void RefreshJoyCache(DateTime now)
        {
            if ((now - _lastJoyScan).TotalSeconds < 6.0) return;
            _lastJoyScan = now;
            try
            {
                // Gate legacy winmm.dll scan behind zero-leak RawInput HID detection so we NEVER leak DirectInput
                // HKCU Registry handles on Windows 11 when no Sony/Nintendo gamepad is physically connected!
                var (hasSonyOrNintendo, hidCount) = Win32Watchers.ProbeSonyNintendoHidZeroLeak();
                if (!hasSonyOrNintendo)
                {
                    _sonySlots = Array.Empty<uint>();
                    _lastHidCountForJoy = hidCount;
                    return;
                }
                if (_sonySlots.Length > 0 && hidCount == _lastHidCountForJoy)
                    return;
                _lastHidCountForJoy = hidCount;

                uint n = Math.Min(Win32Watchers.joyGetNumDevs(), 16u);
                byte[] caps = new byte[728];
                var ji = new Win32Watchers.JOYINFOEX { dwSize = 52, dwFlags = 0x80 };
                var found = new List<uint>();
                for (uint j = 0; j < n; j++)
                {
                    if (Win32Watchers.joyGetPosEx(j, ref ji) != 0) continue;
                    if (Win32Watchers.joyGetDevCapsW(j, caps, 728) != 0) continue;
                    ushort vid = BitConverter.ToUInt16(caps, 0);
                    if (vid is 0x054C or 0x057E) found.Add(j);
                }
                _sonySlots = found.ToArray();
            }
            catch { _sonySlots = Array.Empty<uint>(); }
        }

        public bool HasSonyOrNintendoConnected() { RefreshJoyCache(DateTime.UtcNow); return _sonySlots.Length > 0; }

        public int PollControllerChord(string mouseChord = "Back+L3")
        {
            DateTime now = DateTime.UtcNow;
            bool probeEmpty = (now - _lastXInputScan).TotalSeconds >= 2.0;
            if (probeEmpty) _lastXInputScan = now;

            ushort mouseMask = mouseChord switch
            {
                "Disabled" => 0,
                "Back+R3" => 0x00A0,
                "Start+L3" => 0x0050,
                "Start+R3" => 0x0090,
                _ => 0x0060 // Back+L3
            };

            for (uint i = 0; i < 4; i++)
            {
                if (!probeEmpty && !_xinputConnected[i]) continue;
                try
                {
                    if (Win32Watchers.XInputGetStateEx14(i, out var st) == 0)
                    {
                        _xinputConnected[i] = true;
                        ushort b = st.Gamepad.wButtons;
                        if ((b & 0x0330) == 0x0330) return (int)(30 + i);
                        if ((b & 0x0330) == 0x0320) return (int)(40 + i); // LB + RB + Back (without Start) -> Voice Copilot
                        if (mouseMask != 0 && ((b & mouseMask) == mouseMask) && (mouseMask == 0x0050 || mouseMask == 0x0090 || (b & 0x0010) == 0)) return (int)(20 + i);
                        if ((b & 0x0400) != 0 || (b & 0x0030) == 0x0030) return (int)i;
                        if ((b & 0x0330) == 0x0220) return (int)(10 + i); // RB + Back (without LB/Start) -> Instant Replay
                    }
                    else _xinputConnected[i] = false;
                }
                catch { _xinputConnected[i] = false; }
            }

            RefreshJoyCache(now);
            if (_sonySlots.Length > 0)
            {
                (uint sonyMouseMask, uint sonyMouseForbid) = mouseChord switch
                {
                    "Disabled" => (0u, 0u),
                    "Start+L3" => (0x0600u, 0x0100u), // Options (0x0200) + L3 (0x0400), without Share (0x0100)
                    "Back+R3" => (0x0900u, 0x0200u),  // Share (0x0100) + R3 (0x0800), without Options (0x0200)
                    "Start+R3" => (0x0A00u, 0x0100u), // Options (0x0200) + R3 (0x0800), without Share (0x0100)
                    _ => (0x0500u, 0x0200u)           // Back+L3: Share (0x0100) + L3 (0x0400), without Options (0x0200)
                };
                try
                {
                    var ji = new Win32Watchers.JOYINFOEX { dwSize = 52, dwFlags = 0x80 };
                    foreach (uint j in _sonySlots)
                    {
                        if (Win32Watchers.joyGetPosEx(j, ref ji) != 0) { _lastJoyScan = DateTime.MinValue; continue; }
                        uint btn = ji.dwButtons;
                        if (btn == 0) continue;
                        if (sonyMouseMask != 0u && ((btn & sonyMouseMask) == sonyMouseMask) && ((btn & sonyMouseForbid) == 0)) return 24;
                        if ((btn & 0x1000u) != 0 || (btn & 0x0300u) == 0x0300u) return 4;
                        if ((btn & 0x0330u) == 0x0130u) return 44; // L1 + R1 + Share (without Options) -> Voice Copilot
                        if (((btn & 0x0330u) == 0x0120u) || ((btn & 0x2020u) == 0x2020u)) return 14;
                    }
                }
                catch { }
            }
            return -1;
        }

        public bool StepMouseFrame(int padIdx)
        {
            bool active = false, lDown = false, rDown = false, wheelUp = false, wheelDn = false;
            double nx = 0, ny = 0;

            if (padIdx is >= 0 and <= 3)
            {
                if (Win32Watchers.XInputGetStateEx14((uint)padIdx, out var st) == 0)
                {
                    if (Math.Abs((int)st.Gamepad.sThumbRX) > 4500) nx = st.Gamepad.sThumbRX / 32767.0;
                    if (Math.Abs((int)st.Gamepad.sThumbRY) > 4500) ny = -st.Gamepad.sThumbRY / 32767.0;
                    ushort b = st.Gamepad.wButtons;
                    lDown = (b & 0x1000) != 0; rDown = (b & 0x4000) != 0;
                    wheelUp = (b & 0x0001) != 0; wheelDn = (b & 0x0002) != 0;
                }
            }
            else if (_sonySlots.Length > 0)
            {
                var ji = new Win32Watchers.JOYINFOEX { dwSize = 52, dwFlags = 0xFF };
                if (Win32Watchers.joyGetPosEx(_sonySlots[0], ref ji) == 0)
                {
                    int rx = (int)ji.dwZpos - 32767, ry = (int)ji.dwRpos - 32767;
                    if (Math.Abs(rx) > 5000) nx = rx / 32767.0;
                    if (Math.Abs(ry) > 5000) ny = ry / 32767.0;
                    lDown = (ji.dwButtons & 0x0002u) != 0; rDown = (ji.dwButtons & 0x0001u) != 0;
                    wheelUp = ji.dwPOV == 0; wheelDn = ji.dwPOV == 18000;
                }
            }

            if (nx != 0 || ny != 0)
            {
                const double speed = 26.0;
                int dx = (int)Math.Round((nx * 0.35 + nx * nx * nx * 0.65) * speed);
                int dy = (int)Math.Round((ny * 0.35 + ny * ny * ny * 0.65) * speed);
                if (dx == 0 && nx != 0) dx = nx > 0 ? 1 : -1;
                if (dy == 0 && ny != 0) dy = ny > 0 ? 1 : -1;
                Win32Watchers.mouse_event(0x0001, dx, dy, 0, UIntPtr.Zero);
                active = true;
            }
            if (lDown != _prevLeftClick) { Win32Watchers.mouse_event(lDown ? 0x0002u : 0x0004u, 0, 0, 0, UIntPtr.Zero); _prevLeftClick = lDown; active = true; }
            if (rDown != _prevRightClick) { Win32Watchers.mouse_event(rDown ? 0x0008u : 0x0010u, 0, 0, 0, UIntPtr.Zero); _prevRightClick = rDown; active = true; }
            if (wheelUp || wheelDn)
            {
                _scrollTick++;
                if (_scrollTick % 4 == 1) Win32Watchers.mouse_event(0x0800, 0, 0, wheelUp ? 120 : -120, UIntPtr.Zero);
                active = true;
            }
            else _scrollTick = 0;
            return active;
        }

        public void ResetMouseButtons()
        {
            if (_prevLeftClick) { Win32Watchers.mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); _prevLeftClick = false; }
            if (_prevRightClick) { Win32Watchers.mouse_event(0x0010, 0, 0, 0, UIntPtr.Zero); _prevRightClick = false; }
        }

        public void SendAltF4()
        {
            Win32Watchers.keybd_event(0x12, 0, 0, UIntPtr.Zero);
            Win32Watchers.keybd_event(0x73, 0, 0, UIntPtr.Zero);
            Thread.Sleep(45);
            Win32Watchers.keybd_event(0x73, 0, 0x0002, UIntPtr.Zero);
            Win32Watchers.keybd_event(0x12, 0, 0x0002, UIntPtr.Zero);
        }

        public void PulseRumble(int idx, int ms = 220)
        {
            if (idx is < 0 or > 3) return;
            try
            {
                var on = new Win32Watchers.XINPUT_VIBRATION { wLeftMotorSpeed = 18000, wRightMotorSpeed = 24000 };
                var off = new Win32Watchers.XINPUT_VIBRATION();
                Win32Watchers.XInputSetState14((uint)idx, ref on);
                Thread.Sleep(ms);
                Win32Watchers.XInputSetState14((uint)idx, ref off);
            }
            catch { }
        }

        public void TriggerReplaySaveAndDoublePulse(int idx)
        {
            Win32Watchers.keybd_event(0x11, 0, 0, UIntPtr.Zero);
            Win32Watchers.keybd_event(0x10, 0, 0, UIntPtr.Zero);
            Win32Watchers.keybd_event(0x53, 0, 0, UIntPtr.Zero);
            Thread.Sleep(45);
            Win32Watchers.keybd_event(0x53, 0, 0x0002, UIntPtr.Zero);
            Win32Watchers.keybd_event(0x10, 0, 0x0002, UIntPtr.Zero);
            Win32Watchers.keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
            if (idx is < 0 or > 3) return;
            try
            {
                var tap = new Win32Watchers.XINPUT_VIBRATION { wLeftMotorSpeed = 12000, wRightMotorSpeed = 32000 };
                var off = new Win32Watchers.XINPUT_VIBRATION();
                Win32Watchers.XInputSetState14((uint)idx, ref tap); Thread.Sleep(85);
                Win32Watchers.XInputSetState14((uint)idx, ref off); Thread.Sleep(65);
                Win32Watchers.XInputSetState14((uint)idx, ref tap); Thread.Sleep(95);
                Win32Watchers.XInputSetState14((uint)idx, ref off);
            }
            catch { }
        }
    }
}
