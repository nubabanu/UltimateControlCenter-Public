using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
#pragma warning disable CS0618 // WasapiOut / WasapiCapture retained per AGENTS.md Shared MixFormat audio contract

namespace UltimateControlCenter.Services;

public sealed class OutputMirrorTargetConfig
{
    public string DeviceId { get; set; } = "";
    public string DeviceNameHint { get; set; } = "";
    public int GainPct { get; set; } = 100; // 0..200 software gain multiplier
    public bool Muted { get; set; }
    public int DelayMs { get; set; } // 0..250 ms lip-sync offset
}

public sealed class InputMixRouteConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string InputDeviceId { get; set; } = "";
    public string InputNameHint { get; set; } = "";
    public string OutputDeviceId { get; set; } = "";
    public string OutputNameHint { get; set; } = "";
    public int GainPct { get; set; } = 100; // 0..200
    public bool Muted { get; set; }
}

public sealed class NativeAudioRouterResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public List<object> Targets { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>
/// Pure in-process C# NAudio WASAPI multi-output mirroring AND multi-input mix-and-match engine.
/// Zero PowerShell spawns, zero external NAudio.dll copy fragility, instant live gain/mute/delay control,
/// honest per-target error reporting, automatic smart channel folding (7.1/5.1 &lt;-&gt; 2.0 &lt;-&gt; 1.0)
/// and sample-rate conversion (44.1 / 48 / 96 / 192 kHz via WDL resampler).
/// </summary>
public sealed class NativeAudioRouterService : IDisposable
{
    private readonly ProcessRunner _runner;
    private readonly Lock _outLock = new();
    private readonly Lock _inLock = new();

    private volatile WasapiLoopbackCapture? _loopback;
    private MMDevice? _loopbackSourceDev;
    private bool _syncVolumeWithSource = true;
    private float _lastSourceVolume = -1f;
    private bool _lastSourceMuted;
    private string _loopbackSourceId = "";
    private string _loopbackSourceName = "";
    private string _loopbackSourceFmt = "";
    private bool _pauseOnNucleus = true;
    private volatile bool _pausedByNucleus;
    private DateTime _outputStartedUtc = DateTime.MinValue;
    private int _volumeSyncEvents;
    private readonly List<OutputSinkPipe> _outSinks = new();
    private readonly List<string> _outLastErrors = new();
    private System.Threading.Timer? _nucleusWatchTimer;

    private readonly List<InputMixPipe> _inPipes = new();
    private readonly List<string> _inLastErrors = new();

    private NativeAutomationWatchersService? _watchers;

    public void AttachWatchers(NativeAutomationWatchersService watchers)
    {
        _watchers = watchers;
        lock (_outLock)
        {
            _syncVolumeWithSource = watchers.GetKeyboardMediaConfigSnapshot().SyncVolumeWheelAcrossActiveOutputs;
        }
        NativeAutomationWatchersService.KeyboardMediaChangedStatic += kb =>
        {
            lock (_outLock) _syncVolumeWithSource = kb.SyncVolumeWheelAcrossActiveOutputs;
        };
    }

    public bool IsVolumeSyncEnabled { get { lock (_outLock) return _syncVolumeWithSource; } }

    public NativeAudioRouterService(ProcessRunner runner)
    {
        _runner = runner;
        _nucleusWatchTimer = new System.Threading.Timer(CheckNucleusAutoPauseTick, null, 2000, 2000);
    }

    // =========================================================================
    // 1. OUTPUT MIRROR GROUP ENGINE (1 Source Output -> 1..N Target Outputs)
    // =========================================================================
    public NativeAudioRouterResult StartOutputGroup(
        string? sourceDeviceId,
        List<OutputMirrorTargetConfig> targets,
        bool pauseOnNucleus = true,
        bool? syncVolumeWithSource = null)
    {
        StopOutputGroup(silent: true);

        var cleanTargets = (targets ?? new())
            .Where(t => !string.IsNullOrWhiteSpace(t.DeviceId) || !string.IsNullOrWhiteSpace(t.DeviceNameHint))
            .ToList();

        if (cleanTargets.Count == 0)
            return new NativeAudioRouterResult { Ok = true, Message = "Output mirroring stopped (solo mode)." };

        bool effectiveSyncVol = syncVolumeWithSource ?? (_watchers?.GetKeyboardMediaConfigSnapshot().SyncVolumeWheelAcrossActiveOutputs ?? true);

        lock (_outLock)
        {
            _outLastErrors.Clear();
            _pauseOnNucleus = pauseOnNucleus;
            _syncVolumeWithSource = effectiveSyncVol;
            _volumeSyncEvents = 0;
            _pausedByNucleus = false;

            using var enumerator = new MMDeviceEnumerator();
            var activeRender = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();

            MMDevice? src = null;
            if (!string.IsNullOrWhiteSpace(sourceDeviceId))
                src = activeRender.FirstOrDefault(d => d.ID.Equals(sourceDeviceId, StringComparison.OrdinalIgnoreCase));
            if (src == null)
            {
                try { src = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
                catch { }
            }
            if (src == null)
            {
                const string err = "No active Windows default playback device found to mirror from.";
                _outLastErrors.Add(err);
                return new NativeAudioRouterResult { Ok = false, Message = err, Errors = new() { err } };
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { src.ID };
            var resolved = new List<(MMDevice Dev, OutputMirrorTargetConfig Cfg)>();

            foreach (var t in cleanTargets)
            {
                MMDevice? dst = null;
                if (!string.IsNullOrWhiteSpace(t.DeviceId))
                    dst = activeRender.FirstOrDefault(d => d.ID.Equals(t.DeviceId, StringComparison.OrdinalIgnoreCase));
                if (dst == null && !string.IsNullOrWhiteSpace(t.DeviceNameHint))
                    dst = activeRender.FirstOrDefault(d => d.FriendlyName.Contains(t.DeviceNameHint, StringComparison.OrdinalIgnoreCase));

                if (dst == null)
                {
                    string lbl = !string.IsNullOrWhiteSpace(t.DeviceNameHint) ? t.DeviceNameHint : t.DeviceId;
                    _outLastErrors.Add($"Target not connected: {lbl}");
                    continue;
                }
                if (seen.Contains(dst.ID)) continue;
                seen.Add(dst.ID);
                resolved.Add((dst, new OutputMirrorTargetConfig
                {
                    DeviceId = dst.ID,
                    DeviceNameHint = dst.FriendlyName,
                    GainPct = Math.Clamp(t.GainPct < 0 ? 100 : t.GainPct, 0, 200),
                    Muted = t.Muted,
                    DelayMs = Math.Clamp(t.DelayMs, 0, 250)
                }));
            }

            if (resolved.Count == 0)
            {
                string msg = _outLastErrors.Count > 0
                    ? $"No valid mirror targets available: {string.Join("; ", _outLastErrors)}"
                    : "Choose at least one different target output to mirror to.";
                return new NativeAudioRouterResult { Ok = false, Message = msg, Errors = _outLastErrors.ToList() };
            }

            WasapiLoopbackCapture capture;
            try
            {
                capture = new WasapiLoopbackCapture(src);
            }
            catch (Exception ex)
            {
                string err = $"Could not open WASAPI loopback on '{src.FriendlyName}': {ex.Message}";
                _outLastErrors.Add(err);
                return new NativeAudioRouterResult { Ok = false, Message = err, Errors = new() { err } };
            }

            var srcFmt = capture.WaveFormat;
            _loopbackSourceId = src.ID;
            _loopbackSourceName = SafeFriendlyName(src);
            _loopbackSourceFmt = $"{srcFmt.Channels}ch {srcFmt.SampleRate}Hz";

            foreach (var (dst, cfg) in resolved)
            {
                string dName = SafeFriendlyName(dst);
                try
                {
                    try { if (dst.AudioEndpointVolume.Mute) dst.AudioEndpointVolume.Mute = false; } catch { }

                    var dstMix = dst.AudioClient.MixFormat;
                    var pipe = OutputSinkPipe.Create(dst, dName, srcFmt, dstMix, cfg);
                    _outSinks.Add(pipe);
                }
                catch (Exception ex)
                {
                    string err = $"{dName}: {ex.Message}";
                    _outLastErrors.Add(err);
                    _runner.Log("Native Audio Router", $"Failed target {err}", "", true);
                }
            }

            if (_outSinks.Count == 0)
            {
                capture.Dispose();
                string msg = $"All mirror targets failed to initialize: {string.Join("; ", _outLastErrors)}";
                return new NativeAudioRouterResult { Ok = false, Message = msg, Errors = _outLastErrors.ToList() };
            }

            capture.DataAvailable += OnLoopbackData;
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null)
                {
                    lock (_outLock)
                    {
                        _outLastErrors.Add($"Loopback stopped: {e.Exception.Message}");
                    }
                    _runner.Log("Native Audio Router", "Loopback stopped", e.Exception.Message, true);
                }
            };

            try
            {
                foreach (var s in _outSinks) s.Play();
                capture.StartRecording();
                _loopback = capture;
                _loopbackSourceDev = src;
                try
                {
                    _lastSourceVolume = src.AudioEndpointVolume.MasterVolumeLevelScalar;
                    _lastSourceMuted = src.AudioEndpointVolume.Mute;
                    src.AudioEndpointVolume.OnVolumeNotification += OnSourceVolumeNotification;
                }
                catch { }
                _outputStartedUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                capture.Dispose();
                foreach (var s in _outSinks) s.Dispose();
                _outSinks.Clear();
                string err = $"Failed starting loopback stream: {ex.Message}";
                _outLastErrors.Add(err);
                return new NativeAudioRouterResult { Ok = false, Message = err, Errors = _outLastErrors.ToList() };
            }

            string targetList = string.Join(" + ", _outSinks.Select(s => s.DeviceName));
            string partialNote = _outLastErrors.Count > 0 ? $" (skipped {_outLastErrors.Count}: {string.Join("; ", _outLastErrors)})" : "";
            string summary = $"Mirroring [{_loopbackSourceName}] -> [{targetList}]{partialNote}";
            _runner.Log("Native Audio Router", summary);

            return new NativeAudioRouterResult
            {
                Ok = true,
                Message = summary,
                Targets = _outSinks.Select(s => s.ToDto()).ToList(),
                Errors = _outLastErrors.ToList()
            };
        }
    }

    public object UpdateOutputTargetLive(string deviceId, int? gainPct, bool? muted, int? delayMs)
    {
        lock (_outLock)
        {
            var pipe = _outSinks.FirstOrDefault(s => s.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));
            if (pipe == null)
                return new { ok = false, message = "That output is not currently in the active mirror group." };
            pipe.UpdateControls(gainPct, muted, delayMs);
            return new { ok = true, target = pipe.ToDto(), message = $"Updated {pipe.DeviceName} live." };
        }
    }

    public object SetVolumeSyncEnabled(bool enabled)
    {
        lock (_outLock)
        {
            _syncVolumeWithSource = enabled;
            if (enabled && _loopbackSourceDev != null)
            {
                try
                {
                    _lastSourceVolume = _loopbackSourceDev.AudioEndpointVolume.MasterVolumeLevelScalar;
                    _lastSourceMuted = _loopbackSourceDev.AudioEndpointVolume.Mute;
                }
                catch { }
            }
        }
        // Keep canonical watchers-config.json KeyboardMediaConfig in lockstep!
        try
        {
            if (_watchers != null)
            {
                var kb = _watchers.GetKeyboardMediaConfigSnapshot();
                if (kb.SyncVolumeWheelAcrossActiveOutputs != enabled)
                {
                    kb.SyncVolumeWheelAcrossActiveOutputs = enabled;
                    kb.WheelTargetMode = enabled ? "SyncedActiveOutputs" : "DefaultMainOnly";
                    _watchers.UpdateKeyboardMediaConfig(kb);
                }
            }
        }
        catch { }
        _runner.Log("Native Audio Router", $"Keyboard volume roller sync across group -> {(enabled ? "ON" : "OFF")}");
        return new { ok = true, syncVolumeWithSource = enabled, message = enabled ? "Keyboard volume roller & mute now sync across all active outputs in the group." : "Volume roller sync paused (adjusts source output only)." };
    }

    private void OnSourceVolumeNotification(AudioVolumeNotificationData data)
    {
        try
        {
            List<MMDevice> targetsSnapshot;
            float delta;
            bool muteChanged;
            bool newMute = data.Muted;

            lock (_outLock)
            {
                if (!_syncVolumeWithSource || _outSinks.Count == 0)
                {
                    _lastSourceVolume = data.MasterVolume;
                    _lastSourceMuted = data.Muted;
                    return;
                }
                delta = _lastSourceVolume >= 0f ? (data.MasterVolume - _lastSourceVolume) : 0f;
                muteChanged = data.Muted != _lastSourceMuted;
                _lastSourceVolume = data.MasterVolume;
                _lastSourceMuted = data.Muted;
                if (Math.Abs(delta) < 0.0005f && !muteChanged) return;
                targetsSnapshot = _outSinks.Select(s => s.Device).ToList();
                _volumeSyncEvents++;
            }

            foreach (var dst in targetsSnapshot)
            {
                try
                {
                    var epVol = dst.AudioEndpointVolume;
                    if (Math.Abs(delta) >= 0.0005f)
                    {
                        float next = Math.Clamp(epVol.MasterVolumeLevelScalar + delta, 0f, 1f);
                        epVol.MasterVolumeLevelScalar = next;
                    }
                    if (muteChanged && epVol.Mute != newMute)
                        epVol.Mute = newMute;
                }
                catch { }
            }
        }
        catch { }
    }

    public object StopOutputGroup(bool silent = false)
    {
        int stopped;
        MMDevice? oldSourceDev;
        WasapiLoopbackCapture? oldLoopback;
        List<OutputSinkPipe> oldSinks;

        // Detach references inside _outLock, then dispose OUTSIDE _outLock to eliminate AB-BA deadlock with OnLoopbackData!
        lock (_outLock)
        {
            stopped = _outSinks.Count;
            oldSourceDev = _loopbackSourceDev;
            oldLoopback = _loopback;
            oldSinks = _outSinks.ToList();
            _loopbackSourceDev = null;
            _loopback = null;
            _outSinks.Clear();
            _loopbackSourceId = "";
            _loopbackSourceName = "";
            _loopbackSourceFmt = "";
            _lastSourceVolume = -1f;
            _pausedByNucleus = false;
            _outputStartedUtc = DateTime.MinValue;
            if (!silent) _outLastErrors.Clear();
        }

        if (oldSourceDev != null)
        {
            try { oldSourceDev.AudioEndpointVolume.OnVolumeNotification -= OnSourceVolumeNotification; } catch { }
            try { oldSourceDev.Dispose(); } catch { }
        }
        if (oldLoopback != null)
        {
            try { oldLoopback.DataAvailable -= OnLoopbackData; } catch { }
            try { oldLoopback.StopRecording(); } catch { }
            try { oldLoopback.Dispose(); } catch { }
        }
        foreach (var s in oldSinks)
        {
            try { s.Dispose(); } catch { }
        }

        // Also ensure any legacy Start-MultiAudioRouter.ps1 PID file is cleaned up
        CleanupLegacyRouterFiles();
        if (!silent && stopped > 0)
            _runner.Log("Native Audio Router", $"Stopped output mirror group ({stopped} target(s)).");
        return new { ok = true, stopped, message = stopped > 0 ? $"Stopped mirroring ({stopped} target(s))." : "Mirroring is already off." };
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        if (_pausedByNucleus || e.BytesRecorded <= 0) return;
        lock (_outLock)
        {
            for (int i = 0; i < _outSinks.Count; i++)
                _outSinks[i].PushBytes(e.Buffer, e.BytesRecorded);
        }
    }

    private void CheckNucleusAutoPauseTick(object? _)
    {
        if (_loopback == null || !_pauseOnNucleus) return;
        try
        {
            bool nucRunning = ActiveProcessSnapshotService.Shared.IsRunning("NucleusCoop", 1200);
            if (nucRunning && !_pausedByNucleus)
            {
                _pausedByNucleus = true;
                lock (_outLock)
                {
                    foreach (var s in _outSinks) s.ClearBuffer();
                }
                _runner.Log("Native Audio Router", "Nucleus Co-Op detected — paused shared mirror for independent player audio.");
            }
            else if (!nucRunning && _pausedByNucleus)
            {
                _pausedByNucleus = false;
                _runner.Log("Native Audio Router", "Nucleus Co-Op exited — resumed output mirror group.");
            }
        }
        catch { }
    }

    // =========================================================================
    // 2. INPUT / MIC MIX-AND-MATCH ENGINE (Any Input(s) -> Any Output(s))
    // =========================================================================
    public NativeAudioRouterResult ApplyInputRoutes(List<InputMixRouteConfig> routes)
    {
        StopAllInputRoutes(silent: true);

        var clean = (routes ?? new())
            .Where(r => (!string.IsNullOrWhiteSpace(r.InputDeviceId) || !string.IsNullOrWhiteSpace(r.InputNameHint))
                     && (!string.IsNullOrWhiteSpace(r.OutputDeviceId) || !string.IsNullOrWhiteSpace(r.OutputNameHint)))
            .ToList();

        if (clean.Count == 0)
            return new NativeAudioRouterResult { Ok = true, Message = "All input/mic monitor routes stopped." };

        lock (_inLock)
        {
            _inLastErrors.Clear();
            using var en = new MMDeviceEnumerator();
            var caps = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
            var rens = en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();

            var seenPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in clean)
            {
                var inDev = !string.IsNullOrWhiteSpace(r.InputDeviceId)
                    ? caps.FirstOrDefault(d => d.ID.Equals(r.InputDeviceId, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (inDev == null && !string.IsNullOrWhiteSpace(r.InputNameHint))
                    inDev = caps.FirstOrDefault(d => d.FriendlyName.Contains(r.InputNameHint, StringComparison.OrdinalIgnoreCase));

                var outDev = !string.IsNullOrWhiteSpace(r.OutputDeviceId)
                    ? rens.FirstOrDefault(d => d.ID.Equals(r.OutputDeviceId, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (outDev == null && !string.IsNullOrWhiteSpace(r.OutputNameHint))
                    outDev = rens.FirstOrDefault(d => d.FriendlyName.Contains(r.OutputNameHint, StringComparison.OrdinalIgnoreCase));

                if (inDev == null || outDev == null)
                {
                    _inLastErrors.Add($"Route skipped (device unavailable): {r.InputNameHint} -> {r.OutputNameHint}");
                    continue;
                }

                string pairKey = $"{inDev.ID}|{outDev.ID}";
                if (!seenPairs.Add(pairKey)) continue;

                try
                {
                    string rid = string.IsNullOrWhiteSpace(r.Id) ? Guid.NewGuid().ToString("N")[..8] : r.Id;
                    var pipe = InputMixPipe.Create(rid, inDev, outDev, Math.Clamp(r.GainPct, 0, 200), r.Muted);
                    pipe.Start();
                    _inPipes.Add(pipe);
                }
                catch (Exception ex)
                {
                    string err = $"{SafeFriendlyName(inDev)} -> {SafeFriendlyName(outDev)}: {ex.Message}";
                    _inLastErrors.Add(err);
                    _runner.Log("Input Mix Router", err, "", true);
                }
            }

            if (_inPipes.Count == 0)
            {
                string msg = $"No input routes could start: {string.Join("; ", _inLastErrors)}";
                return new NativeAudioRouterResult { Ok = false, Message = msg, Errors = _inLastErrors.ToList() };
            }

            string summary = $"Active {_inPipes.Count} input route(s): " +
                             string.Join(", ", _inPipes.Select(p => $"{p.InputName} -> {p.OutputName}"));
            _runner.Log("Input Mix Router", summary);
            return new NativeAudioRouterResult
            {
                Ok = true,
                Message = summary,
                Targets = _inPipes.Select(p => p.ToDto()).ToList(),
                Errors = _inLastErrors.ToList()
            };
        }
    }

    public object UpdateInputRouteLive(string routeId, int? gainPct, bool? muted)
    {
        lock (_inLock)
        {
            var p = _inPipes.FirstOrDefault(x => x.RouteId.Equals(routeId, StringComparison.OrdinalIgnoreCase));
            if (p == null) return new { ok = false, message = "Input route is not currently active." };
            p.UpdateControls(gainPct, muted);
            return new { ok = true, route = p.ToDto(), message = $"Updated {p.InputName} -> {p.OutputName} live." };
        }
    }

    public object StopAllInputRoutes(bool silent = false)
    {
        int n;
        lock (_inLock)
        {
            n = _inPipes.Count;
            foreach (var p in _inPipes) p.Dispose();
            _inPipes.Clear();
            if (!silent) _inLastErrors.Clear();
        }
        if (!silent && n > 0)
            _runner.Log("Input Mix Router", $"Stopped {n} input route(s).");
        return new { ok = true, stopped = n, message = n > 0 ? $"Stopped {n} input route(s)." : "No input routes active." };
    }

    public object StopSingleInputRoute(string routeId)
    {
        lock (_inLock)
        {
            int idx = _inPipes.FindIndex(x => x.RouteId.Equals(routeId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return new { ok = false, message = "Input route not found." };
            var p = _inPipes[idx];
            _inPipes.RemoveAt(idx);
            p.Dispose();
            return new { ok = true, message = $"Stopped {p.InputName} -> {p.OutputName}." };
        }
    }

    // =========================================================================
    // 3. LIVE STATUS SNAPSHOT
    // =========================================================================
    public (string SourceId, List<string> TargetIds) GetActiveOutputDeviceIds()
    {
        lock (_outLock)
        {
            if (_loopback == null || _outSinks.Count == 0)
                return ("", new List<string>());
            return (_loopbackSourceId, _outSinks.Select(s => s.DeviceId).Where(x => !string.IsNullOrWhiteSpace(x)).ToList());
        }
    }

    public object GetStatusSnapshot()
    {
        bool outActive;
        string srcId, srcName, srcFmt;
        bool pauseOnNuc, pausedByNuc, syncVol;
        int uptimeSec, volEvents;
        List<object> targets;
        List<string> outErrs;
        lock (_outLock)
        {
            outActive = _loopback != null && _outSinks.Count > 0;
            srcId = _loopbackSourceId;
            srcName = _loopbackSourceName;
            srcFmt = _loopbackSourceFmt;
            pauseOnNuc = _pauseOnNucleus;
            pausedByNuc = _pausedByNucleus;
            syncVol = _syncVolumeWithSource;
            volEvents = _volumeSyncEvents;
            uptimeSec = outActive && _outputStartedUtc != DateTime.MinValue ? (int)(DateTime.UtcNow - _outputStartedUtc).TotalSeconds : 0;
            targets = _outSinks.Select(s => s.ToDto()).ToList();
            outErrs = _outLastErrors.ToList();
        }

        List<object> inRoutes;
        List<string> inErrs;
        lock (_inLock)
        {
            inRoutes = _inPipes.Select(p => p.ToDto()).ToList();
            inErrs = _inLastErrors.ToList();
        }

        string summary = outActive
            ? (pausedByNuc
                ? $"Paused (Nucleus Co-Op active) • {srcName} -> {targets.Count} target(s)"
                : $"Mirroring {srcName} ({srcFmt}) -> {string.Join(" + ", _outSinksSnapshotNames())}")
            : "Single / Independent Output Mode";

        return new
        {
            active = outActive,
            engine = "native-naudio",
            sourceDeviceId = srcId,
            sourceDeviceName = srcName,
            sourceFormat = srcFmt,
            pauseOnNucleus = pauseOnNuc,
            pausedByNucleus = pausedByNuc,
            syncVolumeWithSource = syncVol,
            volumeSyncEvents = volEvents,
            uptimeSec,
            summary,
            targets,
            errors = outErrs,
            inputRoutesActive = inRoutes.Count > 0,
            inputRoutes = inRoutes,
            inputErrors = inErrs
        };
    }

    private List<string> _outSinksSnapshotNames()
    {
        lock (_outLock) return _outSinks.Select(s => s.DeviceName).ToList();
    }

    public static bool IsVirtualCableDeviceName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
            || name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase)
            || name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase)
            || name.Contains("VoiceMeeter", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Hi-Fi Cable", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Virtual Audio Cable", StringComparison.OrdinalIgnoreCase)
            || name.Contains("SteelSeries Sonar", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Wave Link", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAnyVirtualDeviceName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return IsVirtualCableDeviceName(name)
            || name.Contains("Steam Streaming", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Oculus Virtual", StringComparison.OrdinalIgnoreCase);
    }

    private static void CleanupLegacyRouterFiles()
    {
        try
        {
            string pidFile = Path.Combine(ProcessRunner.GameToolsDir, "multi-audio-router.pid");
            string stateFile = Path.Combine(ProcessRunner.GameToolsDir, "multi-audio-router-state.json");
            if (File.Exists(pidFile))
            {
                if (int.TryParse(File.ReadAllText(pidFile).Trim(), out int pid))
                {
                    try
                    {
                        using var pr = Process.GetProcessById(pid);
                        if (pr.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase))
                            pr.Kill();
                    }
                    catch { }
                }
                File.Delete(pidFile);
            }
            if (File.Exists(stateFile)) File.Delete(stateFile);
        }
        catch { }
    }

    private static string SafeFriendlyName(MMDevice d)
    {
        try { return d.FriendlyName; } catch { return d.ID; }
    }

    public void Dispose()
    {
        try { _nucleusWatchTimer?.Dispose(); } catch { }
        _nucleusWatchTimer = null;
        StopOutputGroup(silent: true);
        StopAllInputRoutes(silent: true);
    }

    // =========================================================================
    // INTERNAL DSP SAMPLE PROVIDERS & PIPES
    // =========================================================================
    internal sealed class SmartChannelAdapter : ISampleProvider
    {
        private readonly ISampleProvider _src;
        private readonly int _srcCh;
        private readonly int _dstCh;
        private float[] _srcBuf = Array.Empty<float>();
        public WaveFormat WaveFormat { get; }

        public SmartChannelAdapter(ISampleProvider src, int dstChannels)
        {
            _src = src;
            _srcCh = Math.Max(1, src.WaveFormat.Channels);
            _dstCh = Math.Max(1, dstChannels);
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(src.WaveFormat.SampleRate, _dstCh);
        }

        private static float Clamp(float v) => v > 1f ? 1f : (v < -1f ? -1f : v);

        public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            if (_srcCh == _dstCh) return _src.Read(buffer);

            int frames = buffer.Length / _dstCh;
            int srcNeeded = frames * _srcCh;
            if (_srcBuf.Length < srcNeeded) _srcBuf = new float[srcNeeded];

            int srcRead = _src.Read(_srcBuf.AsSpan(0, srcNeeded));
            int framesRead = srcRead / _srcCh;

            for (int f = 0; f < framesRead; f++)
            {
                int si = f * _srcCh;
                int di = f * _dstCh;

                float l = _srcBuf[si];
                float r = _srcCh >= 2 ? _srcBuf[si + 1] : l;

                if (_srcCh >= 6)
                {
                    float c = _srcBuf[si + 2];
                    float lfe = _srcBuf[si + 3];
                    float bl = _srcBuf[si + 4];
                    float br = _srcBuf[si + 5];
                    float sl = _srcCh >= 8 ? _srcBuf[si + 6] : 0f;
                    float sr = _srcCh >= 8 ? _srcBuf[si + 7] : 0f;
                    l = Clamp(l + 0.7071f * c + 0.35f * lfe + 0.7071f * bl + 0.7071f * sl);
                    r = Clamp(r + 0.7071f * c + 0.35f * lfe + 0.7071f * br + 0.7071f * sr);
                }

                if (_dstCh == 1)
                {
                    buffer[di] = 0.5f * (l + r);
                }
                else
                {
                    buffer[di] = l;
                    buffer[di + 1] = r;
                    for (int ch = 2; ch < _dstCh; ch++) buffer[di + ch] = 0f;
                }
            }
            return framesRead * _dstCh;
        }
    }

    internal sealed class AdaptiveClockDriftSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _src;
        private readonly Func<double> _getBufferedMs;
        private readonly int _channels;
        private readonly float[] _prevFrame;
        private readonly float[] _currFrame;
        private float[] _pullBuf = new float[4096];
        private int _pullAvailFrames;
        private int _pullReadFrameIdx;
        private bool _primed;
        private double _fracPhase;
        private double _emaBufferedMs = 32.0;
        private double _integralErr;
        private double _currentStepRatio = 1.0;
        private readonly Lock _dspLock = new();
        public volatile int TargetDelayMs;

        public WaveFormat WaveFormat => _src.WaveFormat;
        public double CurrentStepRatio => Volatile.Read(ref _currentStepRatio);
        public double SmoothedBufferedMs => Volatile.Read(ref _emaBufferedMs);

        public AdaptiveClockDriftSampleProvider(ISampleProvider src, Func<double> getBufferedMs, int initialDelayMs)
        {
            _src = src;
            _getBufferedMs = getBufferedMs;
            _channels = Math.Max(1, src.WaveFormat.Channels);
            _prevFrame = new float[_channels];
            _currFrame = new float[_channels];
            TargetDelayMs = Math.Clamp(initialDelayMs, 0, 250);
            _emaBufferedMs = 32.0 + TargetDelayMs;
        }

        public void ResetPhase(int delayMs)
        {
            lock (_dspLock)
            {
                TargetDelayMs = Math.Clamp(delayMs, 0, 250);
                _emaBufferedMs = 32.0 + TargetDelayMs;
                _integralErr = 0;
                _currentStepRatio = 1.0;
                _primed = false;
                _pullAvailFrames = 0;
                _pullReadFrameIdx = 0;
                _fracPhase = 0;
                Array.Clear(_prevFrame, 0, _channels);
                Array.Clear(_currFrame, 0, _channels);
            }
        }

        private bool PullNextSourceFrame()
        {
            if (_pullReadFrameIdx >= _pullAvailFrames)
            {
                const int chunkFrames = 256;
                int neededSamples = chunkFrames * _channels;
                if (_pullBuf.Length < neededSamples) _pullBuf = new float[neededSamples];
                int got = _src.Read(_pullBuf.AsSpan(0, neededSamples));
                _pullAvailFrames = got / _channels;
                _pullReadFrameIdx = 0;
                if (_pullAvailFrames <= 0) return false;
            }

            Array.Copy(_currFrame, 0, _prevFrame, 0, _channels);
            int baseIdx = _pullReadFrameIdx * _channels;
            for (int c = 0; c < _channels; c++)
                _currFrame[c] = _pullBuf[baseIdx + c];
            _pullReadFrameIdx++;
            return true;
        }

        public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            int outFrames = buffer.Length / _channels;
            if (outFrames <= 0) return 0;
            int outSamples = outFrames * _channels;

            lock (_dspLock)
            {
                double rawBufMs = _getBufferedMs();
                double sampleRate = Math.Max(8000.0, _src.WaveFormat.SampleRate);
                double dtScale = Math.Clamp((outFrames / sampleRate) / 0.020, 0.15, 4.0); // normalized to 20ms nominal callback

                double step;
                if (rawBufMs < 1.5)
                {
                    // Loopback silence / paused stream: freeze PI integrator (anti-windup!) and gently relax toward 1.0
                    _integralErr *= Math.Pow(0.96, dtScale);
                    step = 1.0;
                    Volatile.Write(ref _currentStepRatio, step);
                }
                else
                {
                    double alpha = Math.Clamp(0.06 * dtScale, 0.01, 0.25);
                    double ema = _emaBufferedMs * (1.0 - alpha) + rawBufMs * alpha;
                    Volatile.Write(ref _emaBufferedMs, ema);

                    double targetMs = 32.0 + TargetDelayMs;
                    double errMs = ema - targetMs;
                    if (Math.Abs(errMs) < 0.8) errMs *= 0.25; // ultra-quiet deadband around lock point

                    _integralErr = Math.Clamp(_integralErr + errMs * 0.00000018 * dtScale, -0.00045, 0.00045);
                    // Clamp strictly within ±1000 ppm (±0.10% = <1.7 cents, 100% pitch-imperceptible!)
                    step = Math.Clamp(1.0 + (errMs * 0.000022) + _integralErr, 0.9990, 1.0010);
                    Volatile.Write(ref _currentStepRatio, step);
                }

                if (!_primed)
                {
                    if (!PullNextSourceFrame())
                    {
                        buffer[..outSamples].Clear();
                        return outSamples;
                    }
                    Array.Copy(_currFrame, 0, _prevFrame, 0, _channels);
                    if (!PullNextSourceFrame())
                    {
                        buffer[..outSamples].Clear();
                        return outSamples;
                    }
                    _primed = true;
                    _fracPhase = 0.0;
                }

                for (int f = 0; f < outFrames; f++)
                {
                    bool underflow = false;
                    while (_fracPhase >= 1.0)
                    {
                        _fracPhase -= 1.0;
                        if (!PullNextSourceFrame())
                        {
                            underflow = true;
                            break;
                        }
                    }

                    int outBase = f * _channels;
                    if (underflow)
                    {
                        // Clean silence zero-fill & phase hold on underflow (prevents DC pop/buzz and _fracPhase runaway)
                        buffer.Slice(outBase, (outFrames - f) * _channels).Clear();
                        _fracPhase = 0.0;
                        break;
                    }

                    float frac = (float)Math.Clamp(_fracPhase, 0.0, 1.0);
                    for (int c = 0; c < _channels; c++)
                    {
                        float p = _prevFrame[c];
                        buffer[outBase + c] = p + (_currFrame[c] - p) * frac;
                    }

                    _fracPhase += step;
                }

                return outSamples;
            }
        }
    }

    internal sealed class GainMuteMeterProvider : ISampleProvider
    {
        private readonly ISampleProvider _src;
        public volatile float Gain = 1f;
        public volatile bool Muted;
        private int _peakBits;
        public float Peak => BitConverter.Int32BitsToSingle(Volatile.Read(ref _peakBits));
        public WaveFormat WaveFormat => _src.WaveFormat;

        public GainMuteMeterProvider(ISampleProvider src, int gainPct, bool muted)
        {
            _src = src;
            Gain = Math.Clamp(gainPct, 0, 200) / 100f;
            Muted = muted;
        }

        public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            int read = _src.Read(buffer);
            float g = Muted ? 0f : Gain;
            float maxAbs = 0f;

            for (int i = 0; i < read; i++)
            {
                float s = buffer[i] * g;
                if (s > 1f) s = 1f;
                else if (s < -1f) s = -1f;
                buffer[i] = s;
                float a = s < 0f ? -s : s;
                if (a > maxAbs) maxAbs = a;
            }
            // Fast decay smoothing for responsive UI meters
            float prev = BitConverter.Int32BitsToSingle(Volatile.Read(ref _peakBits));
            float next = maxAbs >= prev ? maxAbs : prev * 0.85f;
            Volatile.Write(ref _peakBits, BitConverter.SingleToInt32Bits(next));
            return read;
        }
    }

    internal sealed class ExactMixFormatWaveProvider : IWaveProvider
    {
        private readonly IWaveProvider _inner;
        public WaveFormat WaveFormat { get; }

        public ExactMixFormatWaveProvider(IWaveProvider inner, WaveFormat exactTargetMixFormat)
        {
            _inner = inner;
            WaveFormat = exactTargetMixFormat;
        }

        public int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer.AsSpan(offset, count));

        public int Read(Span<byte> buffer) => _inner.Read(buffer);
    }

    internal static IWaveProvider WrapForWasapiMixFormat(IWaveProvider ieeeFloatWaveProvider, WaveFormat dstMix)
    {
        if (dstMix != null
            && dstMix.Channels == ieeeFloatWaveProvider.WaveFormat.Channels
            && dstMix.SampleRate == ieeeFloatWaveProvider.WaveFormat.SampleRate
            && dstMix.BitsPerSample == 32
            && (dstMix.Encoding == WaveFormatEncoding.IeeeFloat || dstMix is WaveFormatExtensible))
        {
            return new ExactMixFormatWaveProvider(ieeeFloatWaveProvider, dstMix);
        }
        return ieeeFloatWaveProvider;
    }

    private sealed class OutputSinkPipe : IDisposable
    {
        public MMDevice Device { get; }
        public string DeviceId { get; }
        public string DeviceName { get; }
        public string TargetFormat { get; }
        public string SyncMode { get; }
        private readonly BufferedWaveProvider _buffer;
        private readonly AdaptiveClockDriftSampleProvider _driftResampler;
        private readonly GainMuteMeterProvider _gainMeter;
        private readonly WasapiOut _output;
        private volatile int _delayMs;
        private volatile int _gainPct;
        private volatile bool _muted;
        private long _framesPushed;
        private long _hardResets;

        public static OutputSinkPipe Create(MMDevice dst, string dName, WaveFormat srcFmt, WaveFormat dstMix, OutputMirrorTargetConfig cfg)
        {
            var buf = new BufferedWaveProvider(srcFmt, TimeSpan.FromMilliseconds(650))
            {
                DiscardOnBufferOverflow = true,
                ReadFully = true
            };

            ISampleProvider sp = buf.ToSampleProvider();
            if (sp.WaveFormat.SampleRate != dstMix.SampleRate)
                sp = new WdlResamplingSampleProvider(sp, dstMix.SampleRate);
            if (sp.WaveFormat.Channels != dstMix.Channels)
                sp = new SmartChannelAdapter(sp, dstMix.Channels);
            var drift = new AdaptiveClockDriftSampleProvider(sp, () => buf.BufferedDuration.TotalMilliseconds, cfg.DelayMs);
            var gm = new GainMuteMeterProvider(drift, cfg.GainPct, cfg.Muted);
            // Preserve the target endpoint's exact WaveFormatExtensible (ChannelMask) so WASAPI accepts 5.1 (6ch) & 7.1 (8ch) targets!
            IWaveProvider wp = WrapForWasapiMixFormat(new SampleToWaveProvider(gm), dstMix);

            // Try low-latency event-sync first, fall back to shared polling for HDMI/USB drivers that reject event sync
            WasapiOut outDev;
            string syncMode = "EventSync 25ms + AdaptiveDrift";
            try
            {
                outDev = new WasapiOut(dst, AudioClientShareMode.Shared, true, 25);
                outDev.Init(wp);
            }
            catch
            {
                outDev = new WasapiOut(dst, AudioClientShareMode.Shared, false, 45);
                outDev.Init(wp);
                syncMode = "Polling 45ms + AdaptiveDrift";
            }

            string fmt = $"{dstMix.Channels}ch {dstMix.SampleRate}Hz";
            var pipe = new OutputSinkPipe(dst, dst.ID, dName, fmt, syncMode, buf, drift, gm, outDev, cfg, srcFmt);
            pipe.ApplySilenceDelayPad(cfg.DelayMs);
            return pipe;
        }

        private readonly WaveFormat _srcFmt;

        private OutputSinkPipe(MMDevice dev, string id, string name, string fmt, string syncMode, BufferedWaveProvider buf, AdaptiveClockDriftSampleProvider drift, GainMuteMeterProvider gm, WasapiOut output, OutputMirrorTargetConfig cfg, WaveFormat srcFmt)
        {
            Device = dev;
            DeviceId = id;
            DeviceName = name;
            TargetFormat = fmt;
            SyncMode = syncMode;
            _buffer = buf;
            _driftResampler = drift;
            _gainMeter = gm;
            _output = output;
            _srcFmt = srcFmt;
            _delayMs = Math.Clamp(cfg.DelayMs, 0, 250);
            _gainPct = Math.Clamp(cfg.GainPct, 0, 200);
            _muted = cfg.Muted;
        }

        public void ApplySilenceDelayPad(int delayMs)
        {
            int clamped = Math.Clamp(delayMs, 0, 250);
            _delayMs = clamped;
            _buffer.ClearBuffer();
            _driftResampler.ResetPhase(clamped);
            int seedMs = clamped + 32;
            int frames = (int)((long)_srcFmt.SampleRate * seedMs / 1000);
            int bytes = frames * _srcFmt.BlockAlign;
            if (bytes > 0) _buffer.AddSamples(new byte[bytes], 0, bytes);
        }

        public void Play() => _output.Play();

        public void PushBytes(byte[] data, int count)
        {
            // Adaptive fractional resampler continuously holds bufferedMs near (_delayMs + 32ms);
            // only perform emergency hard resync if OS hibernation/device stall exceeds +240ms!
            double emergencyMaxMs = Math.Max(260, _delayMs + 240);
            if (_buffer.BufferedDuration.TotalMilliseconds > emergencyMaxMs)
            {
                Interlocked.Increment(ref _hardResets);
                ApplySilenceDelayPad(_delayMs);
            }
            _buffer.AddSamples(data, 0, count);
            Interlocked.Add(ref _framesPushed, count);
        }

        public void ClearBuffer() => _buffer.ClearBuffer();

        public void UpdateControls(int? gainPct, bool? muted, int? delayMs)
        {
            if (gainPct.HasValue)
            {
                _gainPct = Math.Clamp(gainPct.Value, 0, 200);
                _gainMeter.Gain = _gainPct / 100f;
            }
            if (muted.HasValue)
            {
                _muted = muted.Value;
                _gainMeter.Muted = _muted;
            }
            if (delayMs.HasValue)
            {
                int next = Math.Clamp(delayMs.Value, 0, 250);
                if (next != _delayMs)
                {
                    _delayMs = next;
                    ApplySilenceDelayPad(next);
                }
            }
        }

        public object ToDto() => new
        {
            deviceId = DeviceId,
            deviceName = DeviceName,
            format = TargetFormat,
            syncMode = SyncMode,
            gainPct = _gainPct,
            muted = _muted,
            delayMs = _delayMs,
            targetBufferMs = _delayMs + 32,
            bufferedMs = (int)Math.Round(_buffer.BufferedDuration.TotalMilliseconds),
            emaBufferedMs = Math.Round(_driftResampler.SmoothedBufferedMs, 1),
            driftPpm = Math.Round((_driftResampler.CurrentStepRatio - 1.0) * 1_000_000.0, 1),
            hardResets = Interlocked.Read(ref _hardResets),
            peakPct = Math.Round(_gainMeter.Peak * 100.0, 1),
            status = _output.PlaybackState == PlaybackState.Playing ? "Streaming" : _output.PlaybackState.ToString(),
            bytesPushed = Interlocked.Read(ref _framesPushed)
        };

        public void Dispose()
        {
            try { _output.Stop(); } catch { }
            try { _output.Dispose(); } catch { }
            try { Device.Dispose(); } catch { }
        }
    }

    private sealed class InputMixPipe : IDisposable
    {
        public string RouteId { get; }
        public string InputDeviceId { get; }
        public string InputName { get; }
        public string OutputDeviceId { get; }
        public string OutputName { get; }
        public string SyncMode { get; }
        private readonly WasapiCapture _capture;
        private readonly BufferedWaveProvider _buffer;
        private readonly GainMuteMeterProvider _gainMeter;
        private readonly WasapiOut _output;
        private volatile int _gainPct;
        private volatile bool _muted;

        private InputMixPipe(string routeId, string inId, string inName, string outId, string outName, string syncMode,
            WasapiCapture cap, BufferedWaveProvider buf, GainMuteMeterProvider gm, WasapiOut output, int gainPct, bool muted)
        {
            RouteId = routeId;
            InputDeviceId = inId;
            InputName = inName;
            OutputDeviceId = outId;
            OutputName = outName;
            SyncMode = syncMode;
            _capture = cap;
            _buffer = buf;
            _gainMeter = gm;
            _output = output;
            _gainPct = gainPct;
            _muted = muted;
        }

        public static InputMixPipe Create(string routeId, MMDevice inDev, MMDevice outDev, int gainPct, bool muted)
        {
            string inName = SafeFriendlyName(inDev);
            string outName = SafeFriendlyName(outDev);
            var cap = new WasapiCapture(inDev);
            var srcFmt = cap.WaveFormat;
            var dstMix = outDev.AudioClient.MixFormat;

            var buf = new BufferedWaveProvider(srcFmt, TimeSpan.FromMilliseconds(220))
            {
                DiscardOnBufferOverflow = true,
                ReadFully = true
            };

            ISampleProvider sp = buf.ToSampleProvider();
            if (sp.WaveFormat.SampleRate != dstMix.SampleRate)
                sp = new WdlResamplingSampleProvider(sp, dstMix.SampleRate);
            if (sp.WaveFormat.Channels != dstMix.Channels)
                sp = new SmartChannelAdapter(sp, dstMix.Channels);
            var gm = new GainMuteMeterProvider(sp, gainPct, muted);
            IWaveProvider wp = WrapForWasapiMixFormat(new SampleToWaveProvider(gm), dstMix);

            WasapiOut outObj;
            string syncMode = "EventSync 25ms";
            try
            {
                outObj = new WasapiOut(outDev, AudioClientShareMode.Shared, true, 25);
                outObj.Init(wp);
            }
            catch
            {
                outObj = new WasapiOut(outDev, AudioClientShareMode.Shared, false, 40);
                outObj.Init(wp);
                syncMode = "Polling 40ms";
            }

            cap.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded <= 0) return;
                if (buf.BufferedDuration.TotalMilliseconds > 70) buf.ClearBuffer();
                buf.AddSamples(e.Buffer, 0, e.BytesRecorded);
            };

            return new InputMixPipe(routeId, inDev.ID, inName, outDev.ID, outName, syncMode, cap, buf, gm, outObj, gainPct, muted);
        }

        public void Start()
        {
            _output.Play();
            _capture.StartRecording();
        }

        public void UpdateControls(int? gainPct, bool? muted)
        {
            if (gainPct.HasValue)
            {
                _gainPct = Math.Clamp(gainPct.Value, 0, 200);
                _gainMeter.Gain = _gainPct / 100f;
            }
            if (muted.HasValue)
            {
                _muted = muted.Value;
                _gainMeter.Muted = _muted;
            }
        }

        public object ToDto() => new
        {
            id = RouteId,
            inputDeviceId = InputDeviceId,
            inputName = InputName,
            outputDeviceId = OutputDeviceId,
            outputName = OutputName,
            syncMode = SyncMode,
            gainPct = _gainPct,
            muted = _muted,
            peakPct = Math.Round(_gainMeter.Peak * 100.0, 1),
            bufferedMs = (int)Math.Round(_buffer.BufferedDuration.TotalMilliseconds),
            status = _output.PlaybackState == PlaybackState.Playing ? "Active" : _output.PlaybackState.ToString()
        };

        public void Dispose()
        {
            try { _capture.StopRecording(); } catch { }
            try { _capture.Dispose(); } catch { }
            try { _output.Stop(); } catch { }
            try { _output.Dispose(); } catch { }
        }
    }
}
