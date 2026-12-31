using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

public sealed class PersistentAppAudioRule
{
    public string ExeName { get; set; } = "";
    public string RenderDeviceId { get; set; } = "";
    public string CaptureDeviceId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string UpdatedAt { get; set; } = "";
}

public sealed class SavedAudioScene
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string SourceDeviceId { get; set; } = "";
    public string PrimaryDeviceId { get; set; } = "";
    public List<string> MirrorDeviceIds { get; set; } = new();
    public List<OutputMirrorTargetConfig> OutputTargets { get; set; } = new();
    public List<InputMixRouteConfig> InputRoutes { get; set; } = new();
    public string CommsDeviceId { get; set; } = "";
    public string MicDeviceId { get; set; } = "";
    public string CommsMicDeviceId { get; set; } = "";
    public bool PauseOnNucleus { get; set; } = true;
}

public sealed class VoiceAutomationConfig
{
    public bool DuckingEnabled { get; set; } = false;
    public int DuckPercent { get; set; } = 28;
    public int ThresholdPct { get; set; } = 12;
    public bool DuckOnMicPeak { get; set; } = false;
    public List<string> VoiceProcesses { get; set; } = new() { "Discord", "DiscordPTB", "DiscordCanary", "ts3client_win64", "mumble", "Zoom", "slack", "ms-teams" };
    public bool MicChordEnabled { get; set; } = true;
    public string MicChord { get; set; } = "Back+R3"; // Default Back+R3 so it never collides with Back+L3 Couch Mouse Mode!
}

public sealed class UndoStateSnapshot
{
    public string TriggerLabel { get; set; } = "";
    public string CapturedAt { get; set; } = "";
    public string DisplayMode { get; set; } = "Desk";
    public string GpuProfile { get; set; } = "Tuned";
    public string PrimaryRenderId { get; set; } = "";
    public string CommsRenderId { get; set; } = "";
    public string CaptureMicId { get; set; } = "";
}

public sealed class LanRemoteConfig
{
    public bool StartWithUcc { get; set; }
    internal bool RestoreStartupChoice() => Enabled = Enabled && StartWithUcc;
    public bool Enabled { get; set; } = false;
    public int Port { get; set; } = 48250;
    public string Pin { get; set; } = "482590";
}

public sealed class AudioAutomationAndRemoteService : IDisposable
{
    private readonly ProcessRunner _runner;
    private readonly AudioAndMicService _audio;
    private readonly NativeAudioRouterService _router;
    private readonly HardwareAndTvService _hwTv;
    private readonly GamesCoopAndOverlaysService _gamesCoop;
    private readonly HdrGuardAndModUpdaterService _hdrGuard;

    private static readonly string RulesPath = Path.Combine(ProcessRunner.GameToolsDir, "audio-app-rules.json");
    private static readonly string ScenesPath = Path.Combine(ProcessRunner.GameToolsDir, "audio-scenes.json");
    private static readonly string VoiceCfgPath = Path.Combine(ProcessRunner.GameToolsDir, "audio-voice-automation.json");
    private static readonly string UndoPath = Path.Combine(ProcessRunner.GameToolsDir, "undo-last-switch.json");
    private static readonly string RemoteCfgPath = Path.Combine(ProcessRunner.GameToolsDir, "lan-remote.json");

    private readonly Lock _lock = new();
    private List<PersistentAppAudioRule> _rules = new();
    private List<SavedAudioScene> _scenes = new();
    private VoiceAutomationConfig _voiceCfg = new();
    private UndoStateSnapshot? _lastUndo;
    private LanRemoteConfig _remoteCfg = new();

    private readonly ConcurrentDictionary<int, string> _appliedRuleByPid = new();
    private readonly ConcurrentDictionary<int, float> _duckedOriginalVolumes = new();
    private DateTime _lastVoicePeakUtc = DateTime.MinValue;
    private bool _currentlyDucking;

    private readonly CancellationTokenSource _bgCts = new();
    private bool _chordWasHeld;
    private string _lastChordEvent = "";
    private bool _micCurrentlyMuted;

    // Secondary opt-in LAN remote Kestrel host
    private readonly SharingGate _lanGate=new();
    private volatile WebApplication? _lanApp;
    internal object ShareSummary()
    {
        lock(_lock)return new {name="Phone remote",running=_lanRunning,port=_remoteCfg.Port,atStart=_remoteCfg.StartWithUcc};
    }
    private volatile bool _lanRunning;
    private volatile string _lanError = "";
    private Func<string, Task<object>>? _occasionRunner;

    // --- XInput 1.4 Native Interop (Dual-Controller Battery + Couch Push-to-Mute Chord) ---
    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static extern uint XInputGetBatteryInformation(uint dwUserIndex, byte devType, out XINPUT_BATTERY_INFORMATION pBatteryInfo);

    private const ushort XINPUT_START = 0x0010;
    private const ushort XINPUT_BACK = 0x0020;
    private const ushort XINPUT_L3 = 0x0040;
    private const ushort XINPUT_R3 = 0x0080;
    private const ushort XINPUT_LB = 0x0100;
    private const ushort XINPUT_RB = 0x0200;

    public AudioAutomationAndRemoteService(
        ProcessRunner runner,
        AudioAndMicService audio,
        NativeAudioRouterService router,
        HardwareAndTvService hwTv,
        GamesCoopAndOverlaysService gamesCoop,
        HdrGuardAndModUpdaterService hdrGuard)
    {
        _runner = runner;
        _audio = audio;
        _router = router;
        _hwTv = hwTv;
        _gamesCoop = gamesCoop;
        _hdrGuard = hdrGuard;

        LoadAllConfigs();
        if (!PcProfileManager.LocalOnly) StartBackgroundLoops();
    }

    public void AttachOccasionRunner(Func<string, Task<object>> occasionRunner) => _occasionRunner = occasionRunner;

    private void LoadAllConfigs()
    {
        try
        {
            if (File.Exists(RulesPath))
                _rules = JsonSerializer.Deserialize<List<PersistentAppAudioRule>>(File.ReadAllText(RulesPath)) ?? new();
        }
        catch { _rules = new(); }

        try
        {
            if (File.Exists(ScenesPath))
            {
                _scenes = JsonSerializer.Deserialize<List<SavedAudioScene>>(File.ReadAllText(ScenesPath)) ?? new();
                // Sanitize legacy emoji icons & migrate flat mirrorDeviceIds to OutputTargets cleanly
                bool dirty = false;
                foreach (var sc in _scenes)
                {
                    if (!string.IsNullOrEmpty(sc.Icon)) { sc.Icon = ""; dirty = true; }
                    if ((sc.OutputTargets == null || sc.OutputTargets.Count == 0) && sc.MirrorDeviceIds?.Count > 0)
                    {
                        sc.OutputTargets = sc.MirrorDeviceIds.Select(id => new OutputMirrorTargetConfig { DeviceId = id, GainPct = 100 }).ToList();
                        dirty = true;
                    }
                    sc.InputRoutes ??= new();
                }
                if (dirty) SaveJson(ScenesPath, _scenes);
            }
        }
        catch { _scenes = new(); }

        if (_scenes.Count == 0) SeedDefaultAudioScenes();

        try
        {
            if (File.Exists(VoiceCfgPath))
                _voiceCfg = JsonSerializer.Deserialize<VoiceAutomationConfig>(File.ReadAllText(VoiceCfgPath)) ?? new();
        }
        catch { _voiceCfg = new(); }

        try
        {
            if (File.Exists(UndoPath))
                _lastUndo = JsonSerializer.Deserialize<UndoStateSnapshot>(File.ReadAllText(UndoPath));
        }
        catch { }

        try
        {
            if (File.Exists(RemoteCfgPath))
                _remoteCfg = JsonSerializer.Deserialize<LanRemoteConfig>(File.ReadAllText(RemoteCfgPath)) ?? new();
            else
                _remoteCfg = new LanRemoteConfig { Enabled = false, Port = 48250, Pin = GenerateSixDigitPin() };
        }
        catch { _remoteCfg = new LanRemoteConfig { Enabled = false, Port = 48250, Pin = GenerateSixDigitPin() }; }

        if (_remoteCfg.RestoreStartupChoice() && !PcProfileManager.LocalOnly)
        {
            _ = Task.Run(() => _lanGate.ChangeAsync(async () =>
            {
                if (!_remoteCfg.Enabled || !_remoteCfg.StartWithUcc)return false;
                await StartLanRemoteServerAsync().ConfigureAwait(false);
                return _lanRunning;
            },startup:true));
        }
    }

    private void SeedDefaultAudioScenes()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var renders = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            var caps = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
            string FindId(IEnumerable<MMDevice> list, params string[] keys) =>
                list.FirstOrDefault(d => keys.Any(k => d.FriendlyName.Contains(k, StringComparison.OrdinalIgnoreCase)))?.ID ?? "";

            string mmx = FindId(renders, "Realtek", "Headphone", "MMX", "Speakers (Realtek");
            string razer = FindId(renders, "Razer", "USB", "Headset");
            string logi = FindId(renders, "2nd Output", "Logitech", "HD Audio 2nd");
            string mic = caps.FirstOrDefault()?.ID ?? "";

            if (!string.IsNullOrEmpty(mmx))
            {
                if (!string.IsNullOrEmpty(razer))
                    _scenes.Add(new SavedAudioScene
                    {
                        Id = "scene-wife-coop",
                        Name = "Late-Night Wife Co-Op (2 Headsets)",
                        Icon = "",
                        PrimaryDeviceId = mmx,
                        MirrorDeviceIds = new List<string> { razer },
                        CommsDeviceId = mmx,
                        MicDeviceId = mic
                    });
                if (!string.IsNullOrEmpty(logi))
                    _scenes.Add(new SavedAudioScene
                    {
                        Id = "scene-mmx-logitech",
                        Name = "MMX + Logitech Living Room Party",
                        Icon = "",
                        PrimaryDeviceId = mmx,
                        MirrorDeviceIds = new List<string> { logi },
                        CommsDeviceId = mmx,
                        MicDeviceId = mic
                    });
                _scenes.Add(new SavedAudioScene
                {
                    Id = "scene-solo-discord",
                    Name = "Solo Desk + Clean Discord",
                    Icon = "",
                    PrimaryDeviceId = mmx,
                    MirrorDeviceIds = new List<string>(),
                    CommsDeviceId = mmx,
                    MicDeviceId = mic
                });
                SaveJson(ScenesPath, _scenes);
            }
        }
        catch { }
    }

    private static void SaveJson<T>(string path, T value)
    {
        Directory.CreateDirectory(ProcessRunner.GameToolsDir);
        File.WriteAllText(path, JsonSerializer.Serialize(value, UccJson.Indented), new UTF8Encoding(false));
    }

    private static string GenerateSixDigitPin() => RandomNumberGenerator.GetInt32(100000, 999999).ToString();

    // =========================================================================
    // 1. PERSISTENT PER-APP AUDIO AUTO-ROUTING RULES
    // =========================================================================
    public List<PersistentAppAudioRule> GetAppRules()
    {
        lock (_lock) return _rules.ToList();
    }

    public object SaveAppRule(string exeName, string renderDeviceId, string captureDeviceId, bool enabled = true)
    {
        string clean = Path.GetFileNameWithoutExtension((exeName ?? "").Trim());
        if (string.IsNullOrWhiteSpace(clean)) return new { ok = false, message = "Missing app process name." };

        lock (_lock)
        {
            var existing = _rules.FirstOrDefault(r => r.ExeName.Equals(clean, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.RenderDeviceId = renderDeviceId ?? "";
                existing.CaptureDeviceId = captureDeviceId ?? "";
                existing.Enabled = enabled;
                existing.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            }
            else
            {
                _rules.Add(new PersistentAppAudioRule
                {
                    ExeName = clean,
                    RenderDeviceId = renderDeviceId ?? "",
                    CaptureDeviceId = captureDeviceId ?? "",
                    Enabled = enabled,
                    UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                });
            }
            SaveJson(RulesPath, _rules);
        }
        _appliedRuleByPid.Clear();
        int applied = ApplyMatchingRulesOnce();
        _runner.Log("Audio Auto-Rules", $"Saved persistent rule for '{clean}' (immediately applied to {applied} active PID(s)).");
        return new { ok = true, applied, rules = GetAppRules(), message = $"Saved auto-route rule for {clean} (applied to {applied} active process)." };
    }

    public object DeleteAppRule(string exeName)
    {
        lock (_lock)
        {
            _rules.RemoveAll(r => r.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));
            SaveJson(RulesPath, _rules);
        }
        return new { ok = true, rules = GetAppRules(), message = $"Removed auto-route rule for {exeName}." };
    }

    public int ApplyMatchingRulesOnce()
    {
        List<PersistentAppAudioRule> rules;
        lock (_lock) rules = _rules.Where(r => r.Enabled).ToList();
        if (rules.Count == 0) return 0;

        int count = 0;
        var activePids = new HashSet<int>();
        try
        {
            var procSnap = ActiveProcessSnapshotService.Shared.GetSnapshot(1200);
            foreach (var r in rules)
            {
                var pids = procSnap.GetPids(r.ExeName);
                foreach (int pid in pids)
                {
                    activePids.Add(pid);
                    string sig = $"{r.RenderDeviceId}|{r.CaptureDeviceId}";
                    if (_appliedRuleByPid.TryGetValue(pid, out var prev) && prev == sig)
                        continue;

                    bool okAny = false;
                    if (!string.IsNullOrWhiteSpace(r.RenderDeviceId))
                    {
                        var res = _audio.RouteAppAudioEndpoint(pid, r.RenderDeviceId, "render");
                        if (JsonSerializer.Serialize(res).Contains("\"ok\":true")) okAny = true;
                    }
                    if (!string.IsNullOrWhiteSpace(r.CaptureDeviceId))
                    {
                        var res = _audio.RouteAppAudioEndpoint(pid, r.CaptureDeviceId, "capture");
                        if (JsonSerializer.Serialize(res).Contains("\"ok\":true")) okAny = true;
                    }
                    if (okAny)
                    {
                        _appliedRuleByPid[pid] = sig;
                        count++;
                    }
                }
            }
            // Prune exited PIDs
            foreach (var k in _appliedRuleByPid.Keys.ToList())
                if (!activePids.Contains(k)) _appliedRuleByPid.TryRemove(k, out _);
        }
        catch { }
        return count;
    }

    // =========================================================================
    // 2. SAVED CUSTOM AUDIO MATRIX SCENES
    // =========================================================================
    public List<SavedAudioScene> GetAudioScenes()
    {
        lock (_lock) return _scenes.ToList();
    }

    public object SaveAudioScene(SavedAudioScene scene)
    {
        if (string.IsNullOrWhiteSpace(scene.Name) || string.IsNullOrWhiteSpace(scene.PrimaryDeviceId))
            return new { ok = false, message = "Scene name and primary device are required." };

        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(scene.Id)) scene.Id = Guid.NewGuid().ToString("N")[..8];
            int idx = _scenes.FindIndex(s => s.Id.Equals(scene.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _scenes[idx] = scene;
            else _scenes.Add(scene);
            SaveJson(ScenesPath, _scenes);
        }
        _runner.Log("Audio Scenes", $"Saved Audio Matrix Scene '{scene.Name}'.");
        return new { ok = true, scene, scenes = GetAudioScenes(), message = $"Saved Audio Scene '{scene.Name}'." };
    }

    public object DeleteAudioScene(string id)
    {
        lock (_lock)
        {
            _scenes.RemoveAll(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            SaveJson(ScenesPath, _scenes);
        }
        return new { ok = true, scenes = GetAudioScenes(), message = "Deleted Audio Scene." };
    }

    public async Task<object> ApplyAudioSceneAsync(string id,bool captureUndo=true)
    {
        SavedAudioScene? scene;
        lock (_lock) scene = _scenes.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (scene == null) return new { ok = false, message = "Audio Scene not found." };

        if(captureUndo)CapturePreSwitchSnapshot($"Audio Scene: {scene.Name}");
        var outRes = await _audio.ApplyCustomMultiOutputMatrixAsync(
            scene.PrimaryDeviceId,
            scene.MirrorDeviceIds ?? new(),
            string.IsNullOrWhiteSpace(scene.CommsDeviceId) ? null : scene.CommsDeviceId,
            string.IsNullOrWhiteSpace(scene.MicDeviceId) ? null : scene.MicDeviceId,
            string.IsNullOrWhiteSpace(scene.SourceDeviceId) ? null : scene.SourceDeviceId,
            scene.OutputTargets?.Count > 0 ? scene.OutputTargets : null,
            string.IsNullOrWhiteSpace(scene.CommsMicDeviceId) ? null : scene.CommsMicDeviceId,
            scene.PauseOnNucleus);

        NativeAudioRouterResult? inRes = null;
        if (scene.InputRoutes != null && scene.InputRoutes.Count > 0)
            inRes = _router.ApplyInputRoutes(scene.InputRoutes);
        else
            _router.StopAllInputRoutes(silent: true);

        return inRes == null
            ? outRes
            : new { ok = JsonSerializer.Serialize(outRes).Contains("\"ok\":true") || inRes.Ok, message = $"Scene '{scene.Name}' applied. Input mix: {inRes.Message}" };
    }

    // =========================================================================
    // 3. VOICE DUCKING + COUCH PUSH-TO-MUTE CHORD + DUAL-CONTROLLER BATTERY
    // =========================================================================
    public object GetVoiceAutomationState()
    {
        lock (_lock)
        {
            return new
            {
                ok = true,
                config = _voiceCfg,
                currentlyDucking = _currentlyDucking,
                micMuted = _micCurrentlyMuted,
                lastChordEvent = _lastChordEvent
            };
        }
    }

    public object UpdateVoiceAutomationConfig(VoiceAutomationConfig cfg)
    {
        cfg.DuckPercent = Math.Clamp(cfg.DuckPercent, 10, 75);
        cfg.ThresholdPct = Math.Clamp(cfg.ThresholdPct, 3, 60);
        if (string.IsNullOrWhiteSpace(cfg.MicChord)) cfg.MicChord = "Back+R3";

        lock (_lock)
        {
            _voiceCfg = cfg;
            SaveJson(VoiceCfgPath, _voiceCfg);
        }
        if (!cfg.DuckingEnabled) RestoreDuckedSessions();
        _runner.Log("Voice Automation", $"Updated: Ducking={(cfg.DuckingEnabled ? $"ON (-{cfg.DuckPercent}%)" : "OFF")}, MicChord={(cfg.MicChordEnabled ? cfg.MicChord : "OFF")}");
        return GetVoiceAutomationState();
    }

    public object ToggleDefaultMicMute(string source = "manual")
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var commsMic = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            bool next = !commsMic.AudioEndpointVolume.Mute;
            commsMic.AudioEndpointVolume.Mute = next;
            try
            {
                var multiMic = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                if (!string.Equals(multiMic.ID, commsMic.ID, StringComparison.OrdinalIgnoreCase))
                    multiMic.AudioEndpointVolume.Mute = next;
            }
            catch { }
            _micCurrentlyMuted = next;
            _lastChordEvent = $"{(next ? "Mic Muted" : "Mic Live")} ({source} @ {DateTime.Now:HH:mm:ss})";
            try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
            _runner.Log("Couch Mic Mute", _lastChordEvent);
            return new { ok = true, muted = next, message = _lastChordEvent };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Mic toggle failed: {ex.Message}" };
        }
    }

    public List<object> GetControllerBatteryState()
    {
        var list = new List<object>();
        for (uint i = 0; i < 4; i++)
        {
            try
            {
                if (XInputGetState(i, out _) != 0) continue;
                XInputGetBatteryInformation(i, 0, out var bat);
                string batType = bat.BatteryType switch
                {
                    0x00 => "Disconnected",
                    0x01 => "Wired",
                    0x02 => "Alkaline",
                    0x03 => "NiMH / Rechargeable",
                    _ => "Unknown"
                };
                int pct = bat.BatteryType == 0x01 ? 100 : bat.BatteryLevel switch
                {
                    0x00 => 10,
                    0x01 => 30,
                    0x02 => 65,
                    0x03 => 100,
                    _ => 100
                };
                string levelName = bat.BatteryType == 0x01 ? "Wired" : bat.BatteryLevel switch
                {
                    0x00 => "Empty",
                    0x01 => "Low",
                    0x02 => "Medium",
                    0x03 => "Full",
                    _ => "Full"
                };
                bool low = bat.BatteryType != 0x01 && bat.BatteryType != 0xFF && bat.BatteryLevel <= 0x01;
                list.Add(new
                {
                    slot = i + 1,
                    connected = true,
                    batteryType = batType,
                    batteryLevel = levelName,
                    batteryPct = pct,
                    isLowBattery = low
                });
            }
            catch { }
        }
        return list;
    }

    private void StartBackgroundLoops()
    {
        // Loop 1: Auto-Routing Rules (3.5s) + Voice Ducking (450ms)
        _ = Task.Run(async () =>
        {
            int tick = 0;
            while (!_bgCts.IsCancellationRequested)
            {
                try
                {
                    if (tick % 8 == 0) ApplyMatchingRulesOnce();
                    RunVoiceDuckingTick();
                    tick++;
                }
                catch { }
                try { await Task.Delay(450, _bgCts.Token); } catch { break; }
            }
        });

        // Loop 2: XInput Couch Push-to-Mute Controller Chord (120ms)
        _ = Task.Run(async () =>
        {
            while (!_bgCts.IsCancellationRequested)
            {
                try
                {
                    bool chordEnabled;
                    string chordMode;
                    lock (_lock) { chordEnabled = _voiceCfg.MicChordEnabled; chordMode = _voiceCfg.MicChord; }

                    if (chordEnabled && !string.Equals(chordMode, "Disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        ushort mask = chordMode switch
                        {
                            "Back+L3" => (ushort)(XINPUT_BACK | XINPUT_L3),
                            "Start+R3" => (ushort)(XINPUT_START | XINPUT_R3),
                            "LB+RB+L3" => (ushort)(XINPUT_LB | XINPUT_RB | XINPUT_L3),
                            _ => (ushort)(XINPUT_BACK | XINPUT_R3)
                        };
                        bool heldNow = false;
                        for (uint i = 0; i < 2; i++)
                        {
                            if (XInputGetState(i, out var st) == 0 && (st.Gamepad.wButtons & mask) == mask)
                            {
                                heldNow = true;
                                break;
                            }
                        }
                        if (heldNow && !_chordWasHeld)
                            ToggleDefaultMicMute($"Pad Chord {chordMode}");
                        _chordWasHeld = heldNow;
                    }
                }
                catch { }
                try { await Task.Delay(120, _bgCts.Token); } catch { break; }
            }
        });
    }

    private void RunVoiceDuckingTick()
    {
        VoiceAutomationConfig cfg;
        lock (_lock) cfg = _voiceCfg;
        if (!cfg.DuckingEnabled) return;

        bool voiceActive = false;
        float thresh = cfg.ThresholdPct / 100f;
        var voiceSet = new HashSet<string>(cfg.VoiceProcesses ?? new(), StringComparer.OrdinalIgnoreCase);

        var otherSessions = new List<(int Pid, AudioSessionControl Session)>();
        var openedDevices = new List<MMDevice>();
        var allDisposables = new List<AudioSessionControl>();
        try
        {
            using var en = new MMDeviceEnumerator();
            if (cfg.DuckOnMicPeak)
            {
                try
                {
                    using var mic = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                    if (!mic.AudioEndpointVolume.Mute && mic.AudioMeterInformation.MasterPeakValue >= thresh)
                        voiceActive = true;
                }
                catch { }
            }

            // Build PID -> ProcessName map once from unified zero-handle Toolhelp32 snapshotter
            var pidToName = new Dictionary<int, string>();
            foreach (var kv in ActiveProcessSnapshotService.Shared.GetSnapshot().PidsByStem)
                foreach (var p in kv.Value)
                    pidToName.TryAdd(p, kv.Key);

            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                openedDevices.Add(dev);
                try
                {
                    var sessions = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        var s = sessions[i];
                        allDisposables.Add(s);
                        int pid = (int)s.GetProcessID;
                        if (pid <= 0 || s.IsSystemSoundsSession) continue;
                        if (!pidToName.TryGetValue(pid, out string? pname) || string.IsNullOrEmpty(pname)) continue;
                        if (pname.Equals("UltimateControlCenter", StringComparison.OrdinalIgnoreCase)) continue;

                        if (voiceSet.Contains(pname))
                        {
                            if (s.AudioMeterInformation.MasterPeakValue >= thresh) voiceActive = true;
                        }
                        else
                        {
                            otherSessions.Add((pid, s));
                        }
                    }
                }
                catch { }
            }

            if (voiceActive)
            {
                _lastVoicePeakUtc = DateTime.UtcNow;
                float factor = 1f - (cfg.DuckPercent / 100f);
                foreach (var (pid, s) in otherSessions)
                {
                    try
                    {
                        float cur = s.SimpleAudioVolume.Volume;
                        float orig = _duckedOriginalVolumes.GetOrAdd(pid, cur);
                        float target = Math.Clamp(orig * factor, 0.05f, 1f);
                        if (Math.Abs(cur - target) > 0.02f) s.SimpleAudioVolume.Volume = target;
                    }
                    catch { }
                }
                _currentlyDucking = true;
            }
            else if (_currentlyDucking && (DateTime.UtcNow - _lastVoicePeakUtc).TotalMilliseconds > 1800)
            {
                RestoreDuckedSessions();
            }
        }
        catch { }
        finally
        {
            foreach (var s in allDisposables) { try { s.Dispose(); } catch { } }
            foreach (var d in openedDevices) { try { d.Dispose(); } catch { } }
        }
    }

    private void RestoreDuckedSessions()
    {
        _currentlyDucking = false;
        if (_duckedOriginalVolumes.IsEmpty) return;
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var dev in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    try
                    {
                        var sessions = dev.AudioSessionManager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            using var s = sessions[i];
                            int pid = (int)s.GetProcessID;
                            if (_duckedOriginalVolumes.TryRemove(pid, out float orig))
                            {
                                try { s.SimpleAudioVolume.Volume = orig; } catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        _duckedOriginalVolumes.Clear();
    }

    // =========================================================================
    // 4. "UNDO LAST SWITCH" & "BACK TO DESK SOLO" PANIC BUTTON
    // =========================================================================
    public UndoStateSnapshot CapturePreSwitchSnapshot(string triggerLabel)
    {
        string dispMode="";
        try
        {
            var active=NativeDisplaySwitchHelper.GetActiveDisplayInfo();
            if(!string.IsNullOrWhiteSpace(active.ActiveNames))dispMode=active.Mode;
        }
        catch { }
        bool stock=File.Exists(Path.Combine(ProcessRunner.GameToolsDir,"gpu-stock.flag"));
        bool quiet=File.Exists(Path.Combine(ProcessRunner.GameToolsDir,"gpu-quiet.flag"));
        string gpuProf=stock==quiet?"":stock?"Stock":"Quiet";

        string primaryId = "", commsId = "", micId = "";
        try
        {
            using var en = new MMDeviceEnumerator();
            primaryId = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
            commsId = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications).ID;
            micId = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).ID;
        }
        catch { }

        var snap = new UndoStateSnapshot
        {
            TriggerLabel = triggerLabel,
            CapturedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            DisplayMode = dispMode,
            GpuProfile = gpuProf,
            PrimaryRenderId = primaryId,
            CommsRenderId = commsId,
            CaptureMicId = micId
        };
        lock (_lock)
        {
            _lastUndo = snap;
            SaveJson(UndoPath, snap);
        }
        return snap;
    }

    public object GetUndoState()
    {
        lock (_lock)
        {
            return new { ok = true, hasSnapshot = _lastUndo != null, snapshot = _lastUndo };
        }
    }

    public async Task<object> RevertLastSwitchAsync()
    {
        UndoStateSnapshot? snap;
        lock (_lock) snap = _lastUndo;
        if (snap == null) return new { ok = false, message = "No previous switch snapshot recorded yet." };

        var names=new List<string>();
        var failed=new List<string>();
        void Record(string name,object result)
        {
            if(OccasionsAndEncyclopediaService.StepAccepted(result))names.Add(name);
            else failed.Add(name);
        }
        if(snap.DisplayMode is "Desk" or "TV" or "Dual" or "Clone")
            Record("display",await _hwTv.ToggleSystemFeatureAsync("switchDisplay",JsonSerializer.SerializeToElement(new{mode=snap.DisplayMode,skipUndoCapture=true})));
        if (!string.IsNullOrWhiteSpace(snap.PrimaryRenderId))
            Record("audio",await _audio.ApplyCustomMultiOutputMatrixAsync(snap.PrimaryRenderId,new(),snap.CommsRenderId,snap.CaptureMicId));
        if(snap.GpuProfile is "Stock" or "Quiet")
            Record("GPU",await _hwTv.SetGpuProfileAsync(snap.GpuProfile,fromAutomation:false,captureUndo:false));
        string report=$"Restore accepted for {string.Join(", ",names.DefaultIfEmpty("no devices"))}. "+
            (failed.Count==0?"":$"Check {string.Join(", ",failed)}. ")+"Only recorded display, audio and GPU selections are covered.";
        _runner.Log("Undo Switch",report);
        return new {ok=names.Count>0 && failed.Count==0,message=report};
    }

    public string GetEffectiveMicMuteChord()
    {
        lock (_lock)
        {
            if (!_voiceCfg.MicChordEnabled) return "Disabled";
            return string.IsNullOrWhiteSpace(_voiceCfg.MicChord) ? "Back+R3" : _voiceCfg.MicChord;
        }
    }

    public void SetMicMuteChord(string chord)
    {
        if (string.IsNullOrWhiteSpace(chord)) return;
        string trimmed = chord.Trim();
        lock (_lock)
        {
            if (trimmed.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
            {
                _voiceCfg.MicChordEnabled = false;
            }
            else
            {
                _voiceCfg.MicChordEnabled = true;
                _voiceCfg.MicChord = trimmed;
            }
            try { File.WriteAllText(VoiceCfgPath, JsonSerializer.Serialize(_voiceCfg, UccJson.Indented)); } catch { }
        }
    }

    public async Task<object> PanicBackToDeskSoloAsync()
    {
        CapturePreSwitchSnapshot("Back to Desk Solo");
        await _hwTv.ToggleSystemFeatureAsync("switchDisplay", JsonDocument.Parse("{\"mode\":\"Desk\"}").RootElement);
        await _audio.SetAudioMatrixModeAsync("SoloHeadphone1");
        await _hwTv.SetGpuProfileAsync("Tuned");
        if (_hdrGuard.LoadNitsConfig().AutoSyncOnDisplaySwitch)
            _hdrGuard.SyncPeakNitsForDisplay("Desk");
        string deskLbl = PcProfileManager.Current.DeskDisplayLabel;
        _runner.Log("Back to Desk Solo", $"Restored {deskLbl} + Solo Primary Audio + Tuned GPU + HDR sync.");
        return new { ok = true, message = $"Back to Desk Solo complete ({deskLbl} + Solo Primary Audio + Tuned GPU)!" };
    }

    // =========================================================================
    // 5. OPT-IN LOCAL WI-FI PHONE / TABLET COUCH REMOTE (LAN + PIN + QR SVG)
    // =========================================================================
    private static string DetectLanIp() => PcProfileManager.DetectLanIp();

    public object GetLanRemoteState()
    {
        string lanIp = DetectLanIp();
        LanRemoteConfig cfg;
        lock (_lock) cfg = _remoteCfg;
        string url = $"http://{lanIp}:{cfg.Port}/remote";
        return new
        {
            ok = cfg.Enabled==_lanRunning,
            enabled = cfg.Enabled,
            startWithUcc = cfg.StartWithUcc,
            running = _lanRunning,
            lanIp,
            port = cfg.Port,
            pin = cfg.Pin,
            url,
            error = _lanError,
            qrSvg = QrSvgGenerator.GenerateSvg(url, 5, 3)
        };
    }

    public async Task<object> ConfigureLanRemoteAsync(bool enabled, bool regeneratePin = false, int? port = null, bool startWithUcc = false)
    {
        if(enabled && PcProfileManager.LocalOnly)
            return new {ok=false,message="Enable LAN remote from the desktop app."};
        lock (_lock)
        {
            _remoteCfg.Enabled = enabled;
            _remoteCfg.StartWithUcc = enabled && startWithUcc;
            if (regeneratePin) _remoteCfg.Pin = GenerateSixDigitPin();
            if (port.HasValue && port.Value >= 1024 && port.Value <= 65000) _remoteCfg.Port = port.Value;
            SaveJson(RemoteCfgPath, _remoteCfg);
        }

        await _lanGate.ChangeAsync(async () =>
        {
            bool run;
            lock(_lock)run=_remoteCfg.Enabled;
            if(run)await StartLanRemoteServerAsync().ConfigureAwait(false);
            else { await StopLanRemoteServerAsync().ConfigureAwait(false); _lanError=""; }
            return run==_lanRunning;
        }).ConfigureAwait(false);
        return GetLanRemoteState();
    }

    private async Task StartLanRemoteServerAsync()
    {
        if (PcProfileManager.LocalOnly) { _lanError="Remote control disabled for this session."; return; }
        await StopLanRemoteServerAsync().ConfigureAwait(false);
        _lanError = "";
        int port;
        lock (_lock) port = _remoteCfg.Port;

        try
        {
            var b = WebApplication.CreateBuilder();
            b.Logging.ClearProviders();
            b.WebHost.UseUrls($"http://0.0.0.0:{port}");
            var app = b.Build();

            var failedByIp = new System.Collections.Concurrent.ConcurrentDictionary<string, (int Count, DateTime LockUntilUtc, DateTime LastFailUtc)>(StringComparer.OrdinalIgnoreCase);
            static bool IsPrivateOrTailscaleIp(System.Net.IPAddress? ip)
            {
                if (ip == null) return false;
                if (System.Net.IPAddress.IsLoopback(ip)) return true;
                if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                var b = ip.GetAddressBytes();
                if (b.Length == 4)
                    return b[0] == 10
                        || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                        || (b[0] == 192 && b[1] == 168)
                        || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                        || (b[0] == 169 && b[1] == 254);
                return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (b.Length == 16 && (b[0] & 0xFE) == 0xFC);
            }
            bool CheckPin(HttpContext ctx)
            {
                if (!IsPrivateOrTailscaleIp(ctx.Connection.RemoteIpAddress)) return false;
                string ipKey = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var now = DateTime.UtcNow;
                if (failedByIp.TryGetValue(ipKey, out var st) && now < st.LockUntilUtc)
                    return false;

                string? p = ctx.Request.Headers["X-Remote-Pin"].FirstOrDefault() ?? ctx.Request.Query["pin"].FirstOrDefault();
                string expectedPin;
                lock (_lock) expectedPin = _remoteCfg.Pin ?? "";
                bool ok = !string.IsNullOrEmpty(p) && !string.IsNullOrEmpty(expectedPin)
                    && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(p), Encoding.UTF8.GetBytes(expectedPin));
                if (ok)
                {
                    failedByIp.TryRemove(ipKey, out _);
                    return true;
                }
                int baseCount = (st.Count > 0 && (now - st.LastFailUtc).TotalSeconds <= 180) ? st.Count : 0;
                int nextCount = baseCount + 1;
                failedByIp[ipKey] = (nextCount, nextCount >= 5 ? now.AddSeconds(60) : DateTime.MinValue, now);
                return false;
            }

            app.MapGet("/", () => Results.Redirect("/remote"));
            app.MapGet("/remote", () => Results.Content(BuildMobileRemoteHtml(), "text/html; charset=utf-8"));

            app.MapGet("/remote-api/state", async (HttpContext ctx) =>
            {
                if (!CheckPin(ctx)) return Results.Unauthorized();
                var dash = await _hwTv.GetLiveDashboardAsync(false);
                var aud = _audio.GetFullAudioAndMicState();
                var apps = _audio.GetActiveAudioAppSessions();
                return Results.Json(new
                {
                    ok = true,
                    dashboard = dash,
                    audio = aud,
                    apps,
                    scenes = GetAudioScenes(),
                    voice = GetVoiceAutomationState(),
                    controllers = GetControllerBatteryState(),
                    undo = GetUndoState()
                });
            });

            app.MapPost("/remote-api/action", async (HttpContext ctx, JsonElement body) =>
            {
                if (!CheckPin(ctx)) return Results.Unauthorized();
                string kind = body.TryGetProperty("kind", out var k) ? (k.GetString() ?? "") : "";
                switch (kind)
                {
                    case "volume":
                        return Results.Json(_audio.SetDeviceVolumeOrMute(
                            body.GetProperty("id").GetString() ?? "",
                            body.TryGetProperty("volumePct", out var v) ? v.GetInt32() : null,
                            body.TryGetProperty("mute", out var m) && m.ValueKind is JsonValueKind.True or JsonValueKind.False ? m.GetBoolean() : null,
                            false));
                    case "appVolume":
                        return Results.Json(_audio.SetAppSessionVolumeOrMute(
                            body.GetProperty("pid").GetInt32(),
                            body.TryGetProperty("volumePct", out var av) ? av.GetInt32() : null,
                            body.TryGetProperty("mute", out var am) && am.ValueKind is JsonValueKind.True or JsonValueKind.False ? am.GetBoolean() : null));
                    case "audioMatrix":
                        return Results.Json(await _audio.SetAudioMatrixModeAsync(body.GetProperty("mode").GetString() ?? "SoloHeadphone1"));
                    case "audioScene":
                        return Results.Json(await ApplyAudioSceneAsync(body.GetProperty("id").GetString() ?? ""));
                    case "micToggle":
                        return Results.Json(ToggleDefaultMicMute("Phone Remote"));
                    case "tv":
                        return Results.Json(await _hwTv.SendLgTvCommandAsync(
                            body.GetProperty("command").GetString() ?? "powerOn",
                            body.TryGetProperty("arg", out var a) ? a.GetString() : null));
                    case "display":
                        CapturePreSwitchSnapshot("Phone Display Switch");
                        return Results.Json(await _hwTv.ToggleSystemFeatureAsync("switchDisplay", body));
                    case "occasion":
                        if (_occasionRunner != null)
                            return Results.Json(await _occasionRunner(body.GetProperty("id").GetString() ?? ""));
                        return Results.Json(new { ok = false, message = "Occasion runner unavailable." });
                    case "mediaKey":
                        SendMediaKey(body.GetProperty("key").GetString() ?? "playPause");
                        return Results.Json(new { ok = true, message = "Sent media key." });
                    case "undo":
                        return Results.Json(await RevertLastSwitchAsync());
                    case "deskSolo":
                        return Results.Json(await PanicBackToDeskSoloAsync());
                    default:
                        return Results.Json(new { ok = false, message = $"Unknown remote action: {kind}" });
                }
            });

            try { await app.StartAsync().ConfigureAwait(false); }
            catch { await app.DisposeAsync().ConfigureAwait(false); throw; }
            _lanApp = app;
            _lanRunning = true;
            _runner.Log("Phone Remote", $"LAN Couch Remote LIVE on http://{DetectLanIp()}:{port}/remote (PIN protected).");
        }
        catch (Exception ex)
        {
            _lanRunning = false;
            _lanError = ex.Message;
            _runner.Log("Phone Remote", $"Failed starting LAN Remote on port {port}: {ex.Message}");
        }
    }

    private async Task StopLanRemoteServerAsync()
    {
        if (_lanApp != null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _lanApp.StopAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { _lanError=ex.Message; }
            await _lanApp.DisposeAsync().ConfigureAwait(false);
            _lanApp = null;
        }
        _lanRunning = false;
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private static void SendMediaKey(string key)
    {
        byte vk = key switch
        {
            "next" => 0xB0,
            "prev" => 0xB1,
            "stop" => 0xB2,
            _ => 0xB3 // playPause
        };
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, 2, UIntPtr.Zero);
    }

    private static string BuildMobileRemoteHtml() => @"<!doctype html>
<html lang='en'><head><meta charset='utf-8'/><meta name='viewport' content='width=device-width,initial-scale=1,maximum-scale=1'/>
<title>Ultimate Couch Remote</title>
<style>
:root{--bg:#06080d;--card:#101624;--b:#23314d;--c:#00e5ff;--p:#a855f7;--g:#10b981;--r:#f43f5e;--t:#f1f5f9;--m:#94a3b8}
*{box-sizing:border-box;font-family:system-ui,-apple-system,Segoe UI,sans-serif}
body{margin:0;background:var(--bg);color:var(--t);padding:14px;padding-bottom:40px}
h1{font-size:18px;margin:0 0 12px;color:var(--c);display:flex;justify-content:space-between;align-items:center}
.card{background:var(--card);border:1px solid var(--b);border-radius:14px;padding:13px;margin-bottom:12px}
.row{display:flex;gap:8px;flex-wrap:wrap;align-items:center}
.btn{background:#182235;color:var(--t);border:1px solid var(--b);border-radius:10px;padding:10px 13px;font-weight:700;font-size:13px;flex:1;min-width:95px}
.btn:active{transform:scale(.97)}.btn.c{border-color:var(--c);color:var(--c)}.btn.g{border-color:var(--g);color:var(--g)}.btn.r{border-color:var(--r);color:var(--r)}.btn.p{border-color:var(--p);color:var(--p)}
input[type=range]{width:100%;accent-color:var(--c);height:28px}
input[type=password],input[type=tel]{width:100%;padding:12px;border-radius:10px;border:1px solid var(--b);background:#090d16;color:var(--t);font-size:20px;text-align:center;letter-spacing:6px}
.sub{font-size:12px;color:var(--m);margin-bottom:6px}.status{font-size:12px;color:var(--g);min-height:18px;margin-bottom:8px}
</style></head><body>
<h1><span>Ultimate Couch Remote</span><button class='btn' style='flex:0;padding:6px 10px' onclick='refresh()'>↻</button></h1>
<div id='pinBox' class='card'>
  <div class='sub'>Enter 6-Digit Remote PIN shown on PC</div>
  <input id='pinIn' type='tel' maxlength='6' placeholder='••••••'/>
  <div id='pinErr' class='sub' style='color:var(--r);margin-top:6px;min-height:16px'></div>
  <div class='row' style='margin-top:6px'><button class='btn c' onclick='unlock()'>Connect to PC</button></div>
</div>
<div id='ui' style='display:none'>
  <div class='status' id='msg'>Connected</div>
  <div class='card'>
    <div class='sub'>Quick Actions & Panic Restore</div>
    <div class='row'>
      <button class='btn c' onclick=""act({kind:'display',mode:'Toggle'})"">Desk ↔ TV</button>
      <button class='btn r' onclick=""act({kind:'micToggle'})"">Mic Mute</button>
    </div>
    <div class='row' style='margin-top:8px'>
      <button class='btn p' onclick=""act({kind:'undo'})"">↩ Undo Switch</button>
      <button class='btn g' onclick=""act({kind:'deskSolo'})"">Desk Solo</button>
    </div>
  </div>
  <div class='card'>
    <div class='sub'>Media & 48"" LG OLED TV</div>
    <div class='row'>
      <button class='btn' onclick=""act({kind:'mediaKey',key:'prev'})"">Prev</button>
      <button class='btn c' onclick=""act({kind:'mediaKey',key:'playPause'})"">Play / Pause</button>
      <button class='btn' onclick=""act({kind:'mediaKey',key:'next'})"">Next</button>
    </div>
    <div class='row' style='margin-top:8px'>
      <button class='btn g' onclick=""act({kind:'tv',command:'powerOn'})"">TV On</button>
      <button class='btn r' onclick=""act({kind:'tv',command:'powerOff'})"">⏻ TV Off</button>
      <button class='btn' onclick=""act({kind:'tv',command:'screenOff'})"">0-Nit Blank</button>
    </div>
  </div>
  <div class='card'>
    <div class='sub'>Output Volumes</div>
    <div id='devs'></div>
  </div>
  <div class='card'>
    <div class='sub'>Audio Matrix & Saved Scenes</div>
    <div class='row'>
      <button class='btn' onclick=""act({kind:'audioMatrix',mode:'SoloHeadphone1'})"">Solo Primary</button>
      <button class='btn' onclick=""act({kind:'audioMatrix',mode:'DualHeadphonesSame'})"">2 Outputs</button>
      <button class='btn' onclick=""act({kind:'audioMatrix',mode:'SoloSpeakers'})"">Speakers</button>
    </div>
    <div id='scenes' class='row' style='margin-top:8px'></div>
  </div>
  <div class='card'>
    <div class='sub'>Running Apps Volume</div>
    <div id='apps'></div>
  </div>
</div>
<script>
let PIN = localStorage.getItem('ucc_pin') || '';
if(PIN){ document.getElementById('pinIn').value = PIN; unlock(); }
function esc(s){ return String(s||'').replace(/[&<>""']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','""':'&quot;',""'"":'&#39;'}[c])); }
async function unlock(){
  PIN = document.getElementById('pinIn').value.trim();
  const errEl = document.getElementById('pinErr');
  errEl.textContent = '';
  const r = await fetch('/remote-api/state', { headers: {'X-Remote-Pin': PIN} });
  if(!r.ok){ errEl.textContent = 'Invalid PIN (or temporarily locked after 5 failed tries).'; return; }
  localStorage.setItem('ucc_pin', PIN);
  document.getElementById('pinBox').style.display='none';
  document.getElementById('ui').style.display='block';
  render(await r.json());
}
async function refresh(){
  const r = await fetch('/remote-api/state', { headers: {'X-Remote-Pin': PIN} });
  if(r.ok) render(await r.json());
}
async function act(body){
  const r = await fetch('/remote-api/action', { method:'POST', headers:{'Content-Type':'application/json','X-Remote-Pin':PIN}, body: JSON.stringify(body) });
  const d = await r.json();
  document.getElementById('msg').textContent = d.message || (d.ok ? 'Done' : 'Failed');
  setTimeout(refresh, 400);
}
function render(d){
  const devs = (d.audio && d.audio.renderDevices) || [];
  document.getElementById('devs').innerHTML = devs.map(x => `
    <div style='margin-bottom:8px'>
      <div style='display:flex;justify-content:space-between;font-size:13px'><span>${x.isDefault?'[Default] ':''}${esc(x.name)}</span><span>${Number(x.volumePct)||0}%</span></div>
      <input type='range' min='0' max='100' value='${Number(x.volumePct)||0}' onchange=""act({kind:'volume',id:'${esc(x.id)}',volumePct:+this.value})""/>
    </div>`).join('');
  const sc = d.scenes || [];
  document.getElementById('scenes').innerHTML = sc.map(s => `<button class='btn p' onclick=""act({kind:'audioScene',id:'${esc(s.id)}'})"">${esc(s.name)}</button>`).join('');
  const apps = (d.apps && d.apps.apps) || [];
  document.getElementById('apps').innerHTML = apps.length ? apps.map(a => `
    <div style='margin-bottom:8px'>
      <div style='display:flex;justify-content:space-between;font-size:13px'><span>${esc(a.name)}</span><span>${Number(a.volumePct)||0}%</span></div>
      <input type='range' min='0' max='100' value='${Number(a.volumePct)||0}' onchange=""act({kind:'appVolume',pid:${Number(a.pid)||0},volumePct:+this.value})""/>
    </div>`).join('') : '<div class=sub>No active audio apps</div>';
}
</script></body></html>";

    public void Dispose()
    {
        _bgCts.Cancel();
        RestoreDuckedSessions();
        try
        {
            _lanGate.ChangeAsync(async () => { await StopLanRemoteServerAsync().ConfigureAwait(false); return true; },shutdown:true)
                .GetAwaiter().GetResult();
        }
        catch { }
    }
}
