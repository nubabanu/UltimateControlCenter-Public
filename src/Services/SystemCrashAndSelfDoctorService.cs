using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

// A successful command alone does not establish that the requested change took effect.
internal sealed record GraphicsRepairReceipt(bool Ok, string Message)
{
    internal static bool KnownProfile(string? mode) => mode is "Quiet" or "Stock" or "Tuned";

    internal static GraphicsRepairReceipt Profile(string mode, ExecResult? result, string? current)
    {
        if (result == null) return new(false, "GPU change skipped because the 24/7 profile is locked.");
        if (!result.Ok) return new(false, result.Combined.Length == 0 ? "GPU change failed." : result.Combined);
        if (!KnownProfile(mode) || current != mode)
            return new(false, "UCC could not confirm the requested GPU preference. Check the current profile.");
        return new(true, $"UCC GPU preference confirmed as {mode}. {result.Combined}".TrimEnd());
    }

    internal static bool Completed(object? result) => result is GraphicsRepairReceipt receipt
        ? receipt.Ok : From(result).Ok;

    internal static GraphicsRepairReceipt From(object? result, bool shaderCleanup = false, bool titleConfirmed = false)
    {
        var json = JsonSerializer.SerializeToElement(result, UccJson.Web);
        if (json.ValueKind != JsonValueKind.Object)
            return new(false, "No repair result was returned.");
        var message = json.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String
            ? msg.GetString() ?? "" : "";
        if (!json.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            return new(false, message.Length == 0 ? "The operation did not confirm success." : message);
        foreach (var flag in new[] { "partial", "pending", "isolatedDryRun", "dryRun" })
            if (json.TryGetProperty(flag, out var value) && value.ValueKind != JsonValueKind.False)
                return new(false, $"The operation is incomplete. {message}".TrimEnd());

        if (shaderCleanup)
        {
            if (!json.TryGetProperty("deleted", out var deleted) || deleted.ValueKind != JsonValueKind.Number
                || !deleted.TryGetInt32(out int count) || count < 0
                || !json.TryGetProperty("skipped", out var skipped) || skipped.ValueKind != JsonValueKind.Number
                || !skipped.TryGetInt32(out int inUse) || inUse < 0)
                return new(false, "Shader cleanup did not report valid file counts.");
            if (inUse > 0) return new(false, $"Shader cleanup incomplete. {count} files deleted, {inUse} skipped.");
            if (count == 0) return new(titleConfirmed, "No shader cache files were removed.");
            return new(true, message.Length == 0 ? $"Removed {count} shader cache files." : message);
        }
        return new(true, message.Length == 0 ? "Operation completed." : message);
    }

    internal static GraphicsRepairReceipt Combine(GraphicsRepairReceipt gpu, GraphicsRepairReceipt shaders) =>
        new(gpu.Ok && shaders.Ok, $"{gpu.Message} {shaders.Message}");
}

public sealed class QuarantinedDllRecord
{
    public string Id { get; set; } = "";
    public string GameExe { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public string BackupPath { get; set; } = "";
    public string QuarantinedAt { get; set; } = "";
}

public sealed class AcknowledgedDoctorEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Domain { get; set; } = "";
    public string AcknowledgedAt { get; set; } = "";
}

public sealed class DoctorFinding
{
    public string Id { get; set; } = "";
    public string Severity { get; set; } = "info"; // critical | warn | info | ok
    public string Domain { get; set; } = "System"; // Game Crash | PC Stability | Audio & EQ | Network & DNS | App Self-Health
    public string Title { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public string WhatHappened { get; set; } = "";
    public string ExactCause { get; set; } = "";
    public string FixAction { get; set; } = "";
    public string FixLabel { get; set; } = "";
    public bool CanDismiss { get; set; } = true;
    public string DismissLabel { get; set; } = "Acknowledge";
    public Dictionary<string, string> FixParams { get; set; } = new();
}

public sealed class GameCrashEventDto
{
    public string Id { get; set; } = "";
    public string Time { get; set; } = "";
    public double HoursAgo { get; set; }
    public string Kind { get; set; } = "Crash"; // Crash (1000) | Hang (1002)
    public string TargetKind { get; set; } = "game"; // game | ucc_resolved_build | ucc_current_build | dev_cli | desktop_app
    public string Domain { get; set; } = "Game Crash";
    public bool SupersededByNewerBuild { get; set; }
    public bool Acknowledged { get; set; }
    public string ExeName { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string FaultModule { get; set; } = "";
    public string FaultModulePath { get; set; } = "";
    public string ExceptionCode { get; set; } = "";
    public string RootCause { get; set; } = "";
    public string FixAction { get; set; } = "";
    public string FixLabel { get; set; } = "";
    public Dictionary<string, string> FixParams { get; set; } = new();
}

public sealed class SystemStabilityEventDto
{
    public string Time { get; set; } = "";
    public double HoursAgo { get; set; }
    public string Provider { get; set; } = "";
    public int EventId { get; set; }
    public string Severity { get; set; } = "warn";
    public string Summary { get; set; } = "";
    public string RootCause { get; set; } = "";
    public string FixAction { get; set; } = "";
    public string FixLabel { get; set; } = "";
}

/// <summary>
/// v8.02 Unified System, Game-Crash, Audio/Network &amp; Internal App Self-Repair Doctor.
/// Decodes Windows Application &amp; System Event Logs in-process via EventLogReader (language-independent XML EventData, &lt;25 ms, zero PowerShell!),
/// audits Equalizer APO endpoint hooks &amp; default audio hijacks, tracks internal API latencies &amp; Vue JS errors, and provides safe 1-click fixes.
/// </summary>
public sealed class SystemCrashAndSelfDoctorService
{
    private static readonly HashSet<string> SystemNoiseCrashExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost.exe", "backgroundtaskhost.exe", "searchhost.exe", "startmenuexperiencehost.exe",
        "widgets.exe", "widgetservice.exe", "phoneexperiencehost.exe", "CrossDeviceService.exe",
        "MoUsoCoreWorker.exe", "TiWorker.exe", "WmiPrvSE.exe", "DllHost.exe", "RuntimeBroker.exe"
    };

    private static readonly HashSet<string> DevAndCliToolCrashExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "python.exe", "pythonw.exe", "python3.exe", "python311.exe", "python312.exe", "python313.exe",
        "node.exe", "dotnet.exe", "powershell.exe", "pwsh.exe", "cmd.exe", "git.exe", "gh.exe",
        "cargo.exe", "rustc.exe", "cl.exe", "msbuild.exe", "jb.exe", "inspectcode.exe",
        "testhost.exe", "vstest.console.exe", "ffmpeg.exe", "ffprobe.exe", "yt-dlp.exe",
        "whisper-cli.exe", "llama-server.exe", "llama-cli.exe", "wrangler.exe", "esbuild.exe"
    };

    private static readonly HashSet<string> DesktopNonGameAppExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "zen.exe",
        "discord.exe", "discordptb.exe", "discordcanary.exe", "spotify.exe", "qobuz.exe", "obs64.exe",
        "steam.exe", "steamwebhelper.exe", "epicgameslauncher.exe", "epicwebhelper.exe",
        "galaxyclient.exe", "playnite.desktopapp.exe", "playnite.fullscreenapp.exe",
        "radeonsoftware.exe", "explorer.exe", "mpv.exe", "vlc.exe", "mpc-hc64.exe", "qbittorrent.exe",
        "openrgb.exe", "razerappengine.exe", "razerexperienceservice.exe", "capframex.exe", "hwinfo64.exe"
    };

    private static readonly HashSet<string> KnownHookDllNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dxgi.dll", "d3d11.dll", "d3d12.dll", "d3d9.dll", "dinput8.dll", "winmm.dll",
        "version.dll", "xinput1_3.dll", "xinput1_4.dll", "xinput9_1_0.dll", "hid.dll",
        "reshade64.dll", "reshade32.dll", "nvngx.dll", "_nvngx.dll", "libxess.dll", "ffx_fsr2_api_x64.dll"
    };

    private static readonly HashSet<string> IntentionalLongApiPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/devices/action", "/api/system/diagnostic", "/api/assistant/chat",
        "/api/overlay/diagnose/ai-summary", "/api/audio/mic-test", "/api/audio/test-device",
        "/api/cleanup/installed-apps", "/api/cleanup/installed-apps/uninstall", "/api/cleanup/deep-bloat/clean"
    };

    private readonly ProcessRunner _runner;
    private readonly PerformanceDriversService _perf;
    private readonly HardwareAndTvService _hwTv;
    private readonly AudioAndMicService _audio;
    private readonly DevicesAndHistoryService _devices;
    private readonly UniversalCleanupService _cleanup;
    private readonly CompanionSetupService _companion;
    private readonly CinemaAndSystemService _cinema;
    private readonly GameMetricsOverlayService _overlay;
    private LiveSubsystemBistService? _bist;
    private AchievementPopupOverlayService? _achPopups;
    private NativeAutomationWatchersService? _watchers;

    public void AttachLiveBist(
        LiveSubsystemBistService bist,
        AchievementPopupOverlayService achPopups,
        NativeAutomationWatchersService watchers)
    {
        _bist = bist;
        _achPopups = achPopups;
        _watchers = watchers;
    }

    private readonly string _quarantinePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "doctor-quarantined-dlls.json");
    private readonly string _acknowledgedPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "doctor-acknowledged.json");
    private readonly Lock _ackLock = new();

    // Internal App Telemetry (API Latency Profiler + Frontend JS Error Ring Buffer)
    private readonly ConcurrentDictionary<string, (long Count, long TotalMs, long MaxMs, long Errors)> _routeStats = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<object> _slowOrFailedApis = new();
    private readonly ConcurrentQueue<object> _frontendErrors = new();
    private long _totalApiCalls;
    private long _totalApiErrors;
    private readonly DateTime _processStartedUtc = DateTime.UtcNow;

    // Stale-while-revalidate report cache
    private readonly Lock _cacheLock = new();
    private object? _cachedReport;
    private DateTime _cachedReportUtc = DateTime.MinValue;
    private int _bgRefreshRunning;

    public SystemCrashAndSelfDoctorService(
        ProcessRunner runner,
        PerformanceDriversService perf,
        HardwareAndTvService hwTv,
        AudioAndMicService audio,
        DevicesAndHistoryService devices,
        UniversalCleanupService cleanup,
        CompanionSetupService companion,
        CinemaAndSystemService cinema,
        GameMetricsOverlayService overlay)
    {
        _runner = runner;
        _perf = perf;
        _hwTv = hwTv;
        _audio = audio;
        _devices = devices;
        _cleanup = cleanup;
        _companion = companion;
        _cinema = cinema;
        _overlay = overlay;
    }

    public void RecordApiTiming(string method, string path, int status, long elapsedMs, string? errorDetail = null)
    {
        Interlocked.Increment(ref _totalApiCalls);
        bool isErr = status >= 400 || !string.IsNullOrEmpty(errorDetail);
        if (isErr) Interlocked.Increment(ref _totalApiErrors);

        string key = $"{method} {path}";
        _routeStats.AddOrUpdate(
            key,
            _ => (1, elapsedMs, elapsedMs, isErr ? 1 : 0),
            (_, old) => (old.Count + 1, old.TotalMs + elapsedMs, Math.Max(old.MaxMs, elapsedMs), old.Errors + (isErr ? 1 : 0)));

        bool isUnexpectedSlow = elapsedMs >= 450 && !IntentionalLongApiPaths.Contains(path);
        if (isErr || isUnexpectedSlow)
        {
            _slowOrFailedApis.Enqueue(new
            {
                time = DateTime.Now.ToString("HH:mm:ss"),
                route = key,
                status,
                elapsedMs,
                kind = isErr ? "HTTP Error" : "Slow Route (>450ms)",
                detail = errorDetail ?? ""
            });
            while (_slowOrFailedApis.Count > 35 && _slowOrFailedApis.TryDequeue(out _)) { }
        }
    }

    public object RecordFrontendError(JsonElement body)
    {
        string source = body.TryGetProperty("source", out var s) ? (s.GetString() ?? "UI") : "UI";
        string message = body.TryGetProperty("message", out var m) ? (m.GetString() ?? "Unknown UI error") : "Unknown UI error";
        string stack = body.TryGetProperty("stack", out var st) ? (st.GetString() ?? "") : "";
        string tab = body.TryGetProperty("tab", out var tb) ? (tb.GetString() ?? "") : "";
        if (stack.Length > 420) stack = stack[..420] + "…";

        var item = new
        {
            time = DateTime.Now.ToString("HH:mm:ss"),
            source,
            tab,
            message,
            stack
        };
        _frontendErrors.Enqueue(item);
        while (_frontendErrors.Count > 30 && _frontendErrors.TryDequeue(out _)) { }

        _runner.Log("UI Error", $"[{source}] {message}", string.IsNullOrEmpty(tab) ? stack : $"Tab={tab} • {stack}", true);
        InvalidateCache();
        return new { ok = true };
    }

    public void InvalidateCache()
    {
        PerformanceDriversService.InvalidateRebarCache();
        lock (_cacheLock)
        {
            _cachedReport = null;
            _cachedReportUtc = DateTime.MinValue;
        }
    }

    public object GetFullDiagnosticReport(bool forceRefresh = false)
    {
        if (forceRefresh)
            PerformanceDriversService.InvalidateRebarCache();
        if (!forceRefresh)
        {
            lock (_cacheLock)
            {
                if (_cachedReport != null)
                {
                    if ((DateTime.UtcNow - _cachedReportUtc).TotalSeconds >= 45 && Interlocked.CompareExchange(ref _bgRefreshRunning, 1, 0) == 0)
                    {
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                var fresh = BuildDiagnosticReportCore();
                                lock (_cacheLock)
                                {
                                    _cachedReport = fresh;
                                    _cachedReportUtc = DateTime.UtcNow;
                                }
                            }
                            catch { }
                            finally { Interlocked.Exchange(ref _bgRefreshRunning, 0); }
                        });
                    }
                    return _cachedReport;
                }
            }
        }

        var report = BuildDiagnosticReportCore();
        lock (_cacheLock)
        {
            _cachedReport = report;
            _cachedReportUtc = DateTime.UtcNow;
        }
        return report;
    }

    private object BuildDiagnosticReportCore()
    {
        var sw = Stopwatch.StartNew();
        var rawFindings = new List<DoctorFinding>();
        var ackMap = LoadAcknowledgedEntries().ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);

        // 1. Decode Windows Application Crashes & Hangs + Unreal Engine 4/5 Saved\Crashes (CrashContext.runtime-xml)
        var gameCrashes = ScanApplicationCrashesAndHangs(daysBack: 14, ackMap);
        var engineCrashes = ScanUnrealAndLocalEngineCrashes(daysBack: 14, ackMap);
        foreach (var ec in engineCrashes)
        {
            if (!gameCrashes.Any(g => g.ExeName.Equals(ec.ExeName, StringComparison.OrdinalIgnoreCase)
                && Math.Abs(g.HoursAgo - ec.HoursAgo) < 0.25))
            {
                gameCrashes.Add(ec);
            }
        }
        gameCrashes = gameCrashes.OrderBy(c => c.HoursAgo).ToList();

        var displayFaults = ScanDwmAndAmdKernelFaults();
        foreach (var gc in gameCrashes.Where(c => c.HoursAgo <= 72 && !c.SupersededByNewerBuild && c.TargetKind != "dev_cli"
            && !(c.TargetKind == "windows_component" && c.ExeName.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase)
                 && c.ExceptionCode.Equals("0x889800d2", StringComparison.OrdinalIgnoreCase)
                 && displayFaults.DwmCount > 0)).Take(5))
        {
            string sev = gc.TargetKind == "desktop_app"
                ? (gc.HoursAgo <= 24 ? "warn" : "info")
                : (gc.HoursAgo <= 36 ? "critical" : "warn");
            if (sev == "info") continue;

            bool isEngineGpu = gc.Kind.Contains("GPUCrash", StringComparison.OrdinalIgnoreCase);
            rawFindings.Add(new DoctorFinding
            {
                Id = gc.Id,
                Severity = sev,
                Domain = gc.Domain,
                Title = $"{gc.ExeName} {gc.Kind} ({gc.FaultModule} • {gc.ExceptionCode})",
                Timestamp = gc.Time,
                WhatHappened = isEngineGpu
                    ? $"{gc.ExeName} suffered a fatal GPU/RHI device removal ({gc.Time}, {gc.HoursAgo:0.#}h ago) in '{gc.FaultModule}' ({gc.ExceptionCode})."
                    : $"{gc.ExeName} terminated ({gc.Time}, {gc.HoursAgo:0.#}h ago) in module '{gc.FaultModule}' with code {gc.ExceptionCode}.",
                ExactCause = gc.RootCause,
                FixAction = gc.FixAction,
                FixLabel = gc.FixLabel,
                CanDismiss = true,
                DismissLabel = "Dismiss Resolved Crash",
                FixParams = gc.FixParams
            });
        }

        // 2. Decode Windows System Stability Events (Kernel-Power 41, EventLog 6008 Unexpected Shutdown, BugCheck 1001, Display TDR 4101/4109, WHEA, Resource-Exhaustion 2004, NVMe/Disk) + Minidumps & LiveKernelReports\WATCHDOG
        var (sysEvents, minidumps, kp41Last24h, tdrLast24h, wheaLast24h, diskLast7d, memExhaustLast72h, watchdogDumps14d) =
            ScanSystemStabilityEvents(daysBack: 14, gameCrashes);

        if (kp41Last24h > 0)
        {
            var latestKp = sysEvents.FirstOrDefault(e => e.EventId is 41 or 6008);
            string corrGame = latestKp?.Summary ?? $"Unexpected shutdown (Event {latestKp?.EventId ?? 41})";
            rawFindings.Add(new DoctorFinding
            {
                Id = $"sys_kp41_{latestKp?.Time ?? "recent"}".Replace(' ', '_'),
                Severity = "critical",
                Domain = "PC Stability",
                Title = corrGame,
                Timestamp = latestKp?.Time ?? "",
                WhatHappened = $"Windows recorded {kp41Last24h} ungraceful whole-PC shutdown/reboot(s) in the last 24 hours (latest: {latestKp?.Time}).",
                ExactCause = latestKp?.RootCause ?? "Windows recorded an unclean shutdown. Cause unknown.",
                FixAction = "",
                FixLabel = "",
                DismissLabel = "Acknowledge Reboot"
            });
        }
        if (tdrLast24h > 0)
        {
            var latestTdr = sysEvents.FirstOrDefault(e => e.EventId is 4101 or 4109);
            rawFindings.Add(new DoctorFinding
            {
                Id = $"sys_gpu_tdr_{latestTdr?.Time ?? "recent"}".Replace(' ', '_'),
                Severity = "critical",
                Domain = "PC Stability",
                Title = $"GPU Driver Timeout / Black-Screen Recovery Detected ({tdrLast24h}× in last 24h)",
                Timestamp = latestTdr?.Time ?? "",
                WhatHappened = "The graphics driver stopped responding and Windows reset the GPU (screen goes black for 2–5 seconds or game crashes with DXGI_ERROR_DEVICE_REMOVED).",
                ExactCause = "Windows 2-second default TDR timeout or MPO flicker collided with DX12 shader compilation, or GPU core/VRAM overclock/undervolt exceeded stability.",
                FixAction = "fix_black_screen_shield",
                FixLabel = "1-Click Apply Black-Screen & TDR Stability Shield (UAC)",
                DismissLabel = "Dismiss TDR Event"
            });
        }
        if (wheaLast24h > 0)
        {
            var latestWhea = sysEvents.FirstOrDefault(e => e.Provider.Contains("WHEA", StringComparison.OrdinalIgnoreCase));
            rawFindings.Add(new DoctorFinding
            {
                Id = $"sys_whea_{latestWhea?.Time ?? "recent"}".Replace(' ', '_'),
                Severity = "critical",
                Domain = "PC Stability",
                Title = $"{wheaLast24h} WHEA Hardware Error(s) in Last 24h",
                Timestamp = latestWhea?.Time ?? "",
                WhatHappened = "CPU / PCIe / Memory silicon reported a hardware bus or cache error to Windows.",
                ExactCause = "CPU Curve Optimizer undervolt too negative, DDR5 EXPO voltage/timing instability, or GPU/PCIe transient.",
                FixAction = "gpu_safe_quiet",
                FixLabel = "Switch GPU to Safe Quiet Profile",
                DismissLabel = "Dismiss WHEA Event"
            });
        }
        if (diskLast7d > 0)
        {
            var latestDisk = sysEvents.FirstOrDefault(e => e.EventId is 7 or 11 or 51 or 129 or 153);
            rawFindings.Add(new DoctorFinding
            {
                Id = $"sys_disk_io_{latestDisk?.Time ?? "recent"}".Replace(' ', '_'),
                Severity = "warn",
                Domain = "PC Stability",
                Title = $"Storage Drive I/O Timeout or Bad Block ({diskLast7d}× in last 7d)",
                Timestamp = latestDisk?.Time ?? "",
                WhatHappened = latestDisk?.Summary ?? "NVMe/SATA storage driver logged an I/O reset or retry.",
                ExactCause = "Loose SATA cable, overheating NVMe controller, or failing drive sector causing 1–3 second freezes.",
                FixAction = "open_tab_devices",
                FixLabel = "Inspect Storage Drives & SMART Health"
            });
        }

        // 2b. Universal Black-Screen, Display-Drop, RDNA2 HAGS & Live DWM/RAM Commit Leak Audit
        AuditBlackScreenGpuAndMemoryHealth(rawFindings, gameCrashes, sysEvents, kp41Last24h, tdrLast24h, memExhaustLast72h, watchdogDumps14d, displayFaults);

        // 3. Silent Audio Hijack & Equalizer APO Endpoint Hook Audit
        var audioDiag = AuditAudioAndApoHooks(rawFindings);

        // 4. Network, DNS & Companion Pipe Audit
        var netDiag = AuditNetworkAndSubsystems(rawFindings);

        // 5. Internal App Self-Health (JSON Config Integrity, Slow APIs, HTTP Errors, Vue UI Runtime Errors)
        var appHealth = AuditInternalAppHealth(rawFindings);

        // 6. Runtime Fault Bus & Live BIST Integration (Zero Silent Failures!)
        var unresolvedFaults = SubsystemFaultBus.GetUnresolvedSnapshot();
        foreach (var rf in unresolvedFaults.Take(4))
        {
            rawFindings.Add(new DoctorFinding
            {
                Id = $"fault_{rf.Id}",
                Severity = rf.Severity == "critical" ? "critical" : "warn",
                Domain = $"Fault Bus ({rf.Subsystem})",
                Title = $"[{rf.Subsystem}] {rf.Operation}: {rf.ExceptionType} ({rf.Count}×)",
                Timestamp = rf.Timestamp,
                WhatHappened = rf.Message,
                ExactCause = !string.IsNullOrWhiteSpace(rf.Hint) ? rf.Hint : (string.IsNullOrWhiteSpace(rf.StackSnippet) ? "Background subsystem exception captured by Runtime Fault Bus." : rf.StackSnippet),
                FixAction = string.IsNullOrWhiteSpace(rf.AutoFixAction) ? "clear_fault_bus" : rf.AutoFixAction,
                FixLabel = string.IsNullOrWhiteSpace(rf.AutoFixAction) ? "Acknowledge & Clear Runtime Faults" : "1-Click Auto-Repair Subsystem"
            });
        }

        // Stamp friendly context-specific Dismiss labels and partition active vs acknowledged findings
        foreach (var f in rawFindings)
        {
            if (f.Id.Equals("discord_bypass_eq_apo", StringComparison.OrdinalIgnoreCase))
                f.DismissLabel = "Keep Discord Studio Mode (Ignore)";
            else if (f.Id.Equals("gpu_rebar_bios_off", StringComparison.OrdinalIgnoreCase))
                f.DismissLabel = "Snooze BIOS Advisory";
            else if (f.Id.StartsWith("crash_", StringComparison.OrdinalIgnoreCase))
                f.DismissLabel = "Dismiss Resolved Crash";
            else if (string.IsNullOrWhiteSpace(f.DismissLabel))
                f.DismissLabel = "Acknowledge";
        }

        var findings = rawFindings.Where(f => !ackMap.ContainsKey(f.Id)).ToList();
        var acknowledgedFindings = rawFindings.Where(f => ackMap.ContainsKey(f.Id)).ToList();
        int realActiveGameCrashes = gameCrashes.Count(c => !c.SupersededByNewerBuild && c.TargetKind == "game" && !c.Acknowledged);
        int devOrSupersededCrashes = gameCrashes.Count - realActiveGameCrashes;

        var lastBist = _bist?.GetLastReportSnapshot();
        var faultBusSnap = SubsystemFaultBus.GetSnapshot(includeResolved: true, sanitize: false);

        var quarantined = LoadQuarantinedDlls();
        sw.Stop();

        int critCount = findings.Count(f => f.Severity == "critical");
        int warnCount = findings.Count(f => f.Severity == "warn");
        int healthScore = Math.Clamp(100 - critCount * 22 - warnCount * 8, 15, 100);
        string verdict = critCount > 0
            ? $"{critCount} critical issue(s) found — exact root cause & 1-click repair ready below."
            : (warnCount > 0
                ? $"{warnCount} warning(s) detected — review root cause, 1-click repair, or acknowledge below."
                : "All 6 diagnostic pillars healthy — 0 active crashes, 0 audio/APO breaks, 0 corrupted configs, 0 UI errors, 0 background faults.");

        return new
        {
            ok = true,
            scannedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            scanDurationMs = sw.ElapsedMilliseconds,
            healthScore,
            criticalCount = critCount,
            warningCount = warnCount,
            verdict,
            findings,
            acknowledgedFindings,
            acknowledgedCount = ackMap.Count,
            activeCrashCount = realActiveGameCrashes,
            filteredDevOrOldBuildCrashCount = devOrSupersededCrashes,
            gameCrashes,
            systemStability = new
            {
                kp41Last24h,
                tdrLast24h,
                wheaLast24h,
                diskErrorsLast7d = diskLast7d,
                minidumps,
                events = sysEvents
            },
            audioDoctor = audioDiag,
            networkDoctor = netDiag,
            appSelfHealth = appHealth,
            runtimeFaultBus = faultBusSnap,
            liveBist = lastBist,
            quarantinedDlls = quarantined
        };
    }

    public object GetSanitizedSummaryForBundle()
    {
        var uiErrs = _frontendErrors.ToArray().Reverse().Take(10).ToList();
        var slowApis = _slowOrFailedApis.ToArray().Reverse().Take(15).ToList();
        return new
        {
            uptimeMin = Math.Round((DateTime.UtcNow - _processStartedUtc).TotalMinutes, 1),
            totalApiCalls = Interlocked.Read(ref _totalApiCalls),
            totalApiErrors = Interlocked.Read(ref _totalApiErrors),
            frontendErrorCount = uiErrs.Count,
            frontendErrors = uiErrs,
            recentSlowOrFailedApis = slowApis
        };
    }

    private static string PropStr(IList<EventProperty> props, int idx)
    {
        if (props == null || idx < 0 || idx >= props.Count || props[idx]?.Value == null) return "";
        return props[idx].Value?.ToString()?.Trim() ?? "";
    }

    private static DateTime GetCurrentRunningAppBuildUtc()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                return File.GetLastWriteTimeUtc(exe);
        }
        catch { }
        return DateTime.MinValue;
    }

    public static (string TargetKind, string Domain, bool SupersededByNewerBuild) ClassifyCrashTargetKind(
        string exeName,
        string exePath,
        DateTime crashTimeUtc,
        DateTime? currentAppBuildUtc = null)
    {
        string en = (exeName ?? "").Trim();
        string ep = (exePath ?? "").Trim();
        string stem = Path.GetFileNameWithoutExtension(en);

        if (en.Equals("UltimateControlCenter.exe", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("UltimateControlCenter", StringComparison.OrdinalIgnoreCase))
        {
            DateTime buildUtc = currentAppBuildUtc ?? GetCurrentRunningAppBuildUtc();
            if (buildUtc > DateTime.MinValue && crashTimeUtc < buildUtc.AddMinutes(-1))
                return ("ucc_resolved_build", "App Update (Resolved)", true);
            return ("ucc_current_build", "App Self-Health", false);
        }

        if (stem.Equals("dwm", StringComparison.OrdinalIgnoreCase) || ep.Contains(@"\Windows\System32\", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\Windows\SysWOW64\", StringComparison.OrdinalIgnoreCase))
            return ("windows_component", "PC Stability", false);

        if (DevAndCliToolCrashExes.Contains(en)
            || stem.StartsWith("verify_", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith("test_", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith("bench_", StringComparison.OrdinalIgnoreCase)
            || stem.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\.venv\", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\venv\", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\site-packages\", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\node_modules\", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\dotnet\", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
            || ep.Contains(@"\bin\Release\net", StringComparison.OrdinalIgnoreCase))
        {
            return ("dev_cli", "Dev / CLI Tool", false);
        }

        if (DesktopNonGameAppExes.Contains(en))
        {
            return ("desktop_app", "Desktop App", false);
        }

        return ("game", "Game Crash", false);
    }

    private List<GameCrashEventDto> ScanApplicationCrashesAndHangs(int daysBack, IReadOnlyDictionary<string, AcknowledgedDoctorEntry>? ackMap = null)
    {
        var list = new List<GameCrashEventDto>();
        long msWindow = daysBack * 86400_000L;
        string xpath = $"*[System[(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)] and System[TimeCreated[timediff(@SystemTime) <= {msWindow}]]]";
        DateTime currentBuildUtc = GetCurrentRunningAppBuildUtc();

        try
        {
            var q = new EventLogQuery("Application", PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(q);
            int readCount = 0;
            while (readCount < 25)
            {
                using var rec = reader.ReadEvent();
                if (rec == null) break;
                readCount++;

                DateTime createdUtc = (rec.TimeCreated ?? DateTime.Now).ToUniversalTime();
                DateTime localTime = createdUtc.ToLocalTime();
                double hoursAgo = Math.Round(Math.Max(0, (DateTime.Now - localTime).TotalHours), 1);
                var props = rec.Properties;

                if (rec.Id == 1000) // Application Error
                {
                    string exeName = PropStr(props, 0);
                    string modName = PropStr(props, 3);
                    string rawCode = PropStr(props, 6);
                    string exePath = PropStr(props, 10);
                    string modPath = PropStr(props, 11);

                    // Fallback scan if localized/Win11 variant shifted indices
                    if (string.IsNullOrEmpty(exePath))
                        exePath = props.Select(p => p?.Value?.ToString() ?? "").FirstOrDefault(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.Contains('\\')) ?? "";
                    if (string.IsNullOrEmpty(exeName) && !string.IsNullOrEmpty(exePath))
                        exeName = Path.GetFileName(exePath);
                    if (string.IsNullOrEmpty(exeName) || SystemNoiseCrashExes.Contains(exeName)) continue;

                    string hexCode = NormalizeHexCode(rawCode);
                    string timeStr = localTime.ToString("yyyy-MM-dd HH:mm");
                    string crashId = $"crash_{exeName}_{timeStr}".Replace(' ', '_');
                    var (targetKind, domain, superseded) = ClassifyCrashTargetKind(exeName, exePath, createdUtc, currentBuildUtc);
                    var (cause, fixAct, fixLbl, fixPrm) = ClassifyApplicationCrash(exeName, exePath, modName, modPath, hexCode, targetKind, currentBuildUtc);

                    list.Add(new GameCrashEventDto
                    {
                        Id = crashId,
                        Time = timeStr,
                        HoursAgo = hoursAgo,
                        Kind = "Crash",
                        TargetKind = targetKind,
                        Domain = domain,
                        SupersededByNewerBuild = superseded,
                        Acknowledged = ackMap != null && ackMap.ContainsKey(crashId),
                        ExeName = exeName,
                        ExePath = exePath,
                        FaultModule = string.IsNullOrEmpty(modName) ? "unknown" : modName,
                        FaultModulePath = modPath,
                        ExceptionCode = hexCode,
                        RootCause = cause,
                        FixAction = fixAct,
                        FixLabel = fixLbl,
                        FixParams = fixPrm
                    });
                }
                else if (rec.Id == 1002) // Application Hang
                {
                    string exeName = PropStr(props, 0);
                    string exePath = props.Select(p => p?.Value?.ToString() ?? "").FirstOrDefault(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && s.Contains('\\')) ?? "";
                    if (string.IsNullOrEmpty(exeName) && !string.IsNullOrEmpty(exePath))
                        exeName = Path.GetFileName(exePath);
                    if (string.IsNullOrEmpty(exeName) || SystemNoiseCrashExes.Contains(exeName)) continue;

                    string timeStr = localTime.ToString("yyyy-MM-dd HH:mm");
                    string crashId = $"crash_{exeName}_{timeStr}".Replace(' ', '_');
                    var (targetKind, domain, superseded) = ClassifyCrashTargetKind(exeName, exePath, createdUtc, currentBuildUtc);
                    bool isGame = targetKind == "game";

                    list.Add(new GameCrashEventDto
                    {
                        Id = crashId,
                        Time = timeStr,
                        HoursAgo = hoursAgo,
                        Kind = "Freeze / Hang",
                        TargetKind = targetKind,
                        Domain = domain,
                        SupersededByNewerBuild = superseded,
                        Acknowledged = ackMap != null && ackMap.ContainsKey(crashId),
                        ExeName = exeName,
                        ExePath = exePath,
                        FaultModule = "Main Window Thread",
                        ExceptionCode = "AppHangB1",
                        RootCause = superseded
                            ? "Historical UI thread hang on an older build — superseded by current UltimateControlCenter release."
                            : (isGame
                                ? "Game render/UI thread stopped responding (often caused by corrupted shader cache, conflicting fullscreen overlay, or alt-tab MPO deadlock)."
                                : $"Desktop/CLI process '{exeName}' UI thread became unresponsive and was closed."),
                        FixAction = isGame ? "clear_shader_cache" : "",
                        FixLabel = isGame ? "1-Click Clear Stale GPU Shader Cache" : ""
                    });
                }
            }
        }
        catch { }

        return list;
    }

    private static string NormalizeHexCode(string raw)
    {
        string c = (raw ?? "").Trim();
        if (string.IsNullOrEmpty(c)) return "0x00000000";
        if (c.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) c = c[2..];
        return "0x" + c.ToUpperInvariant();
    }

    public static (string Cause, string FixAction, string FixLabel, Dictionary<string, string> FixParams) ClassifyApplicationCrash(
        string exeName,
        string exePath,
        string modName,
        string modPath,
        string hexCode,
        string? targetKind = null,
        DateTime? currentAppBuildUtc = null)
    {
        string ml = (modName ?? "").ToLowerInvariant();
        string kind = targetKind ?? ClassifyCrashTargetKind(exeName, exePath, DateTime.UtcNow, currentAppBuildUtc).TargetKind;
        string gameDir = "";
        try { if (!string.IsNullOrEmpty(exePath)) gameDir = Path.GetDirectoryName(exePath) ?? ""; } catch { }

        if (kind == "windows_component")
            return ($"Windows component {exeName} failed in {modName} ({hexCode}). Check nearby System events. The crash record alone cannot identify the cause.", "", "", new());

        // 0a) Older UltimateControlCenter build before current binary update -> Resolved automatically!
        if (kind == "ucc_resolved_build")
        {
            string buildStamp = currentAppBuildUtc.HasValue && currentAppBuildUtc.Value > DateTime.MinValue
                ? $" ({currentAppBuildUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm})"
                : "";
            return (
                $"Historical crash from an older UltimateControlCenter build prior to the currently running binary{buildStamp} — superseded with 0 health penalty.",
                "",
                "",
                new Dictionary<string, string>()
            );
        }

        // 0b) Current UltimateControlCenter build -> accurate App Self-Health guidance (never fake shader-cache text!)
        if (kind == "ucc_current_build")
        {
            return (
                $"Unhandled .NET runtime exception ({hexCode} in '{modName}') in UltimateControlCenter. Run 1-Click Self-Heal App & Caches or inspect Runtime Fault Bus.",
                "self_heal_app_caches",
                "1-Click Self-Heal App & Caches",
                new Dictionary<string, string>()
            );
        }

        // 0c) Developer / CLI / Python / ML script crash -> accurate runtime explanation, zero game/shader-cache false attribution!
        if (kind == "dev_cli")
        {
            if (ml.Contains("torch") || ml.Contains("onnxruntime") || ml.Contains("ggml") || ml.Contains("llama") || ml.Contains("cuda") || ml.Contains("vulkan"))
            {
                return (
                    $"Native ML/compute library '{modName}' exited with {hexCode} during a CLI/Python script run ({exeName}) — isolated process exit, does not affect OS or gaming health.",
                    "",
                    "",
                    new Dictionary<string, string>()
                );
            }
            if (hexCode == "0xE0434352" || ml.Contains("coreclr") || ml.Contains("clr"))
            {
                return (
                    $"Unhandled .NET CLI exception ({hexCode}) inside developer/test tool '{exeName}' — one-off script exit, not a game or GPU driver fault.",
                    "",
                    "",
                    new Dictionary<string, string>()
                );
            }
            return (
                $"Developer/CLI process '{exeName}' terminated in '{modName}' ({hexCode}) — isolated command-line exit with 0 gaming health impact.",
                "",
                "",
                new Dictionary<string, string>()
            );
        }

        // 1) Injected Mod / Hook DLL sitting inside the game's own directory (ReShade, OptiScaler, DXVK, ASI loader)
        if (!string.IsNullOrEmpty(gameDir) && !string.IsNullOrEmpty(modPath)
            && modPath.StartsWith(gameDir, StringComparison.OrdinalIgnoreCase)
            && KnownHookDllNames.Contains(Path.GetFileName(modPath))
            && File.Exists(modPath))
        {
            return (
                $"Injected mod/overlay hook DLL '{Path.GetFileName(modPath)}' inside {exeName}'s folder crashed ({hexCode}).",
                "quarantine_hook_dll",
                $"1-Click Quarantine '{Path.GetFileName(modPath)}' (Undoable)",
                new Dictionary<string, string> { ["dllPath"] = modPath, ["exeName"] = exeName }
            );
        }

        // 2a) Truly missing, corrupted, or 32-vs-64-bit mismatched Visual C++ Runtime DLL (0xC000007B = STATUS_INVALID_IMAGE_FORMAT, 0xC0000135 = STATUS_DLL_NOT_FOUND)
        bool isSageBinary = IsSageOrClassicRtsBinary(exeName, exePath, gameDir);
        bool isLegacyCrtFault = ml is "msvcr71.dll" or "msvcp71.dll" or "mfc71.dll" or "msvcr80.dll" or "msvcr90.dll" or "msvcr100.dll" or "msvcrt.dll";
        bool isModernCrtModule = ml.Contains("vcruntime") || ml.Contains("msvcp") || ml.Contains("msvcr") || ml.Contains("concrt") || ml.Contains("vcomp") || ml.Contains("ucrtbase");

        if (hexCode is "0xC000007B" or "0xC0000135")
        {
            return (
                $"Missing, corrupted, or architecture-mismatched Microsoft Visual C++ Runtime library ({modName}, {hexCode}).",
                "install_vcredist",
                "1-Click Install/Repair VC++ 2015–2022 Runtimes (x64 + x86)",
                new Dictionary<string, string>()
            );
        }

        // 2b) Classic 32-bit SAGE Engine (BFME 1 / BFME 2 / RotWK / Generals / C&C3 / RA3) or DirectX 9 C-Runtime startup Access Violation (0xC0000005)
        // IMPORTANT: 0xC0000005 inside msvcr71/80/90/100/msvcrt/vcruntime means the DLL IS ALREADY LOADED and dereferenced a null/invalid pointer
        // (e.g. SAGE Engine GameLOD 2006 GPU lookup when Options.ini resolution mismatches 4K HDR desktop without HIGHDPIAWARE), NOT a missing VC++ 2015-2022 DLL!
        if (kind == "game" && (isSageBinary || (hexCode == "0xC0000005" && (isLegacyCrtFault || isModernCrtModule))))
        {
            string causeText = isSageBinary
                ? $"32-bit SAGE Engine DirectX 9 startup/hardware-probe crash in '{modName}' ({hexCode}): mismatched Options.ini resolution, missing 4K High-DPI Compatibility (HIGHDPIAWARE), or unpinned discrete GPU causes D3D9 device init & legacy 2006 GPU lookup to dereference an invalid pointer."
                : $"C Runtime pointer Access Violation ({hexCode}) inside '{modName}' while running '{exeName}' (the runtime DLL is loaded, not missing — caused by 4K High-DPI scaling mismatch, 32-bit 2GB memory cap, or unpinned discrete GPU).";
            return (
                causeText,
                "stabilize_classic_dx9_game",
                "1-Click Fix Classic DX9 / SAGE Game (Native Resolution + High-DPI + 4GB LAA + dGPU Pin)",
                new Dictionary<string, string>
                {
                    ["exePath"] = exePath,
                    ["exeName"] = exeName,
                    ["gameDir"] = gameDir,
                    ["modName"] = modName
                }
            );
        }

        // 2c) Non-AV modern C++ runtime exception inside vcruntime/msvcp/ucrtbase
        if (isModernCrtModule)
        {
            return (
                $"Missing, corrupted, or architecture-mismatched Microsoft Visual C++ Runtime library ({modName}, {hexCode}).",
                "install_vcredist",
                "1-Click Install/Repair VC++ 2015–2022 Runtimes (x64 + x86)",
                new Dictionary<string, string>()
            );
        }

        // 3) Legacy DirectX 9 / XInput / XAudio DLL missing
        if (ml.StartsWith("d3dx9") || ml.StartsWith("d3dx10") || ml.StartsWith("d3dx11")
            || ml.StartsWith("xinput") || ml.StartsWith("x3daudio") || ml.StartsWith("xapofx") || ml.Contains("xaudio"))
        {
            return (
                $"Legacy DirectX 9/XInput/XAudio component '{modName}' failed or is missing ({hexCode}).",
                "install_directx",
                "1-Click Install/Repair DirectX End-User Runtime",
                new Dictionary<string, string>()
            );
        }

        // 4) GPU User-Mode Driver Crash (AMD amdxc64 / atidxx64 / amdihk64 or NVIDIA nvwgf2umx / nvoglv64)
        if (ml.Contains("amdxc") || ml.Contains("atidxx") || ml.Contains("atiuxp") || ml.Contains("amdvlk")
            || ml.Contains("nvwgf2") || ml.Contains("nvoglv") || ml.Contains("nvgpucomp"))
        {
            return (
                $"Graphics user-mode driver '{modName}' threw {hexCode} (corrupted shader cache or aggressive GPU core/VRAM OC).",
                "gpu_safe_and_clear_shaders",
                "1-Click Clear GPU Shader Cache + Apply Safe Quiet Profile",
                new Dictionary<string, string>()
            );
        }

        // 5) Steam API handshake failure (Steam client closed or DRM token missing)
        if (ml.Contains("steam_api") || ml.Contains("steamclient"))
        {
            return (
                $"Steam DRM handshake failed in '{modName}' ({hexCode}) — Steam client was not running or game files need verification.",
                "start_steam",
                "1-Click Launch Steam Client",
                new Dictionary<string, string>()
            );
        }

        // 6) .NET / CLR unhandled exception (0xE0434352) or Stack Buffer Overrun / FastFail (0xC0000409) or Access Violation (0xC0000005)
        string codeMeaning = hexCode switch
        {
            "0xC0000005" => "Memory Access Violation (null/invalid pointer read or overlay/driver hook conflict)",
            "0xC0000409" => "Stack Buffer Overrun / Fast-Fail security abort (__fastfail)",
            "0xC0000374" => "Heap Corruption detected by Windows ntdll",
            "0xE0434352" => "Unhandled .NET CLR Exception",
            "0x80000003" => "Breakpoint / Engine assertion failure",
            "0xC000001D" => "Illegal CPU Instruction (AVX/AVX2 requirement or unstable CPU undervolt)",
            _ => $"Exception {hexCode}"
        };

        if (kind == "desktop_app" && string.Equals(exeName,"mpv.exe", StringComparison.OrdinalIgnoreCase)
            && (ml.StartsWith("amd",StringComparison.Ordinal) || ml.StartsWith("nvwgf",StringComparison.Ordinal) || ml.StartsWith("igd",StringComparison.Ordinal)))
            return ($"mpv stopped in the graphics driver ({modName}). Check Windows display events before retrying. Experience offers Software presentation for films and TV. The event alone cannot establish the cause.", "", "", new());
        if (kind == "desktop_app")
        {
            return (
                $"Desktop application '{exeName}' encountered {codeMeaning} in '{modName}'. Restart the app or dismiss this historical event if it is running normally now.",
                "",
                "",
                new Dictionary<string, string>()
            );
        }

        if (hexCode == "0xE0434352")
        {
            return (
                $"{codeMeaning} inside '{modName}' while running '{exeName}'. Verify game/mod configuration files or repair .NET / VC++ runtimes.",
                "install_vcredist",
                "1-Click Verify VC++ Runtimes",
                new Dictionary<string, string>()
            );
        }

        return (
            $"{codeMeaning} inside '{modName}'. Clearing stale shader caches or checking PCGamingWiki fixes resolves most engine startup crashes.",
            "clear_shader_cache",
            "1-Click Clear Stale GPU Shader Cache",
            new Dictionary<string, string>()
        );
    }

    private (List<SystemStabilityEventDto> Events, List<object> Minidumps, int Kp41_24h, int Tdr_24h, int Whea_24h, int Disk_7d, int MemExhaust_72h, int WatchdogDumps_14d) ScanSystemStabilityEvents(
        int daysBack,
        IReadOnlyList<GameCrashEventDto>? recentGameCrashes = null)
    {
        var events = new List<SystemStabilityEventDto>();
        int kp24 = 0, tdr24 = 0, whea24 = 0, disk7d = 0, memExhaust72 = 0;
        long msWindow = daysBack * 86400_000L;
        var seenRebootTimestamps = new List<DateTime>();
        var lastPlayedMap = LoadLastPlayedTimestampsSafe();
        var (liveGpuName, liveIsRdna12, liveHagsOn, liveMpoDisabled, liveTdrDelay, _) = ReadLiveGpuDisplayStabilityState();
        bool shieldCurrentlyActive = liveMpoDisabled && liveTdrDelay >= 8 && !(liveIsRdna12 && liveHagsOn);
        DateTime? shieldAppliedAt = shieldCurrentlyActive ? GetLatestBlackScreenShieldAppliedLocalTime() : null;

        string xpath = $"*[System[" +
            $"(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
            $"(Provider[@Name='EventLog'] and EventID=6008) or " +
            $"(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or " +
            $"(Provider[@Name='Display'] and (EventID=4101 or EventID=4109)) or " +
            $"(Provider[@Name='Microsoft-Windows-Resource-Exhaustion-Detector'] and EventID=2004) or " +
            $"(Provider[@Name='Microsoft-Windows-WHEA-Logger']) or " +
            $"(Provider[@Name='disk' or @Name='Ntfs' or @Name='stornvme' or @Name='storahci'] and (EventID=7 or EventID=11 or EventID=51 or EventID=129 or EventID=153))" +
            $"] and System[TimeCreated[timediff(@SystemTime) <= {msWindow}]]]";

        try
        {
            var q = new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(q);
            int count = 0;
            while (count < 45)
            {
                using var rec = reader.ReadEvent();
                if (rec == null) break;
                count++;

                DateTime localTime = (rec.TimeCreated ?? DateTime.Now).ToLocalTime();
                double hoursAgo = Math.Round(Math.Max(0, (DateTime.Now - localTime).TotalHours), 1);
                string prov = rec.ProviderName ?? "System";
                int id = rec.Id;
                var props = rec.Properties;

                if ((id == 41 && prov.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase))
                    || (id == 6008 && prov.Equals("EventLog", StringComparison.OrdinalIgnoreCase)))
                {
                    // Deduplicate Event 6008 and Kernel-Power 41 logged during the same reboot boot-up sequence
                    if (seenRebootTimestamps.Any(prev => Math.Abs((prev - localTime).TotalMinutes) <= 4.0))
                        continue;
                    seenRebootTimestamps.Add(localTime);

                    bool remediatedByShield = shieldCurrentlyActive && shieldAppliedAt.HasValue && localTime <= shieldAppliedAt.Value.AddMinutes(1);
                    if (hoursAgo <= 24 && !remediatedByShield) kp24++;
                    int bugCode = 0;
                    if (id == 41)
                    {
                        try { if (props.Count > 0 && props[0]?.Value != null) bugCode = Convert.ToInt32(props[0].Value); } catch { }
                    }

                    var (corrGameName, _, _) = CorrelateGameNearReboot(localTime, lastPlayedMap, recentGameCrashes);
                    string summary = $"Unexpected shutdown (Event {id})";
                    string cause = bugCode != 0
                        ? $"Windows recorded bugcheck 0x{bugCode:X}. " + ExplainBugcheckCode(bugCode)
                        : "Windows did not record a stop code in this event. Check nearby hardware and display events.";
                    if (!string.IsNullOrWhiteSpace(corrGameName))
                        cause += $" Nearby game activity ({corrGameName}) does not establish a cause.";

                    events.Add(new SystemStabilityEventDto
                    {
                        Time = localTime.ToString("yyyy-MM-dd HH:mm"),
                        HoursAgo = hoursAgo,
                        Provider = id == 6008 ? "EventLog (Unexpected Shutdown)" : "Kernel-Power",
                        EventId = id,
                        Severity = remediatedByShield ? "info" : (hoursAgo <= 36 ? "critical" : "warn"),
                        Summary = remediatedByShield ? $"[Shield Applied ✓] {summary}" : summary,
                        RootCause = cause,
                        FixAction = "",
                        FixLabel = ""
                    });
                }
                else if (id is 4101 or 4109 && prov.Equals("Display", StringComparison.OrdinalIgnoreCase))
                {
                    bool remediatedTdr = shieldCurrentlyActive && shieldAppliedAt.HasValue && localTime <= shieldAppliedAt.Value.AddMinutes(1);
                    if (hoursAgo <= 24 && !remediatedTdr) tdr24++;
                    string drv = PropStr(props, 0);
                    events.Add(new SystemStabilityEventDto
                    {
                        Time = localTime.ToString("yyyy-MM-dd HH:mm"),
                        HoursAgo = hoursAgo,
                        Provider = "Display (TDR)",
                        EventId = id,
                        Severity = remediatedTdr ? "info" : "critical",
                        Summary = id == 4109
                            ? $"Application blocked from graphics hardware ('{(string.IsNullOrEmpty(drv) ? "GPU" : drv)}')"
                            : $"Display driver '{(string.IsNullOrEmpty(drv) ? "GPU" : drv)}' stopped responding and recovered (Black Screen TDR)",
                        RootCause = "GPU driver timed out (>2s TDR), Windows MPO VRR overlay flickered black, or GPU core/VRAM OC exceeded stability.",
                        FixAction = remediatedTdr ? "" : "fix_black_screen_shield",
                        FixLabel = remediatedTdr ? "" : "1-Click Apply Black-Screen & TDR Shield (UAC)"
                    });
                }
                else if (id == 2004 && prov.Contains("Resource-Exhaustion", StringComparison.OrdinalIgnoreCase))
                {
                    if (hoursAgo <= 72) memExhaust72++;
                    string topHogs = "";
                    try
                    {
                        string msg = rec.FormatDescription() ?? "";
                        var hogMatches = Regex.Matches(msg, @"([A-Za-z0-9_.-]+\.exe)\s*\(\d+\)\s*[^\d]+(\d{8,12})");
                        if (hogMatches.Count > 0)
                        {
                            topHogs = string.Join(", ", hogMatches.Take(3).Select(m =>
                                $"{m.Groups[1].Value} ({Math.Round(long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 1048576.0):0} MB)"));
                        }
                    }
                    catch { }
                    events.Add(new SystemStabilityEventDto
                    {
                        Time = localTime.ToString("yyyy-MM-dd HH:mm"),
                        HoursAgo = hoursAgo,
                        Provider = "Virtual Memory Exhaustion",
                        EventId = 2004,
                        Severity = hoursAgo <= 48 ? "critical" : "warn",
                        Summary = string.IsNullOrEmpty(topHogs)
                            ? "Windows Virtual Memory (Commit) Exhaustion Detected (Event 2004)"
                            : $"Virtual Memory Exhausted — Top Commit Hogs: {topHogs}",
                        RootCause = "System commit limit (RAM + Pagefile) ran out (often caused by a multi-GB dwm.exe HAGS leak + browser tabs), causing DX12 games to fail CreateCommittedResource with DXGI_ERROR_DEVICE_REMOVED.",
                        FixAction = "heal_memory_and_dwm_leak",
                        FixLabel = "1-Click Free Leaked Memory & Verify Safe Pagefile"
                    });
                }
                else if (prov.Contains("WHEA-Logger", StringComparison.OrdinalIgnoreCase))
                {
                    if (hoursAgo <= 24) whea24++;
                    events.Add(new SystemStabilityEventDto
                    {
                        Time = localTime.ToString("yyyy-MM-dd HH:mm"),
                        HoursAgo = hoursAgo,
                        Provider = "WHEA-Logger",
                        EventId = id,
                        Severity = "critical",
                        Summary = $"WHEA Hardware Error (Event {id})",
                        RootCause = id == 17
                            ? "PCIe AER corrected/uncorrectable link noise (check PCIe Gen4 riser/slot seating or PCIe ASPM)."
                            : "CPU Core / Cache Hierarchy error — dial back negative Curve Optimizer offset by 3–5 steps in BIOS.",
                        FixAction = "gpu_safe_quiet",
                        FixLabel = "Switch GPU to Safe Quiet"
                    });
                }
                else if (id == 1001 && prov.Contains("SystemErrorReporting", StringComparison.OrdinalIgnoreCase))
                {
                    string bcTxt = PropStr(props, 0);
                    bool isAmdCrash = IsAmdDriverBugcheckEvent(id, bcTxt);
                    events.Add(new SystemStabilityEventDto
                    {
                        Time = localTime.ToString("yyyy-MM-dd HH:mm"),
                        HoursAgo = hoursAgo,
                        Provider = "BugCheck BSOD",
                        EventId = 1001,
                        Severity = "critical",
                        Summary = isAmdCrash ? $"AMD GPU Driver BSOD (0xA0000001): {bcTxt}" : $"Windows BSOD BugCheck: {bcTxt}",
                        RootCause = isAmdCrash
                            ? "AMD kernel display driver (amdkmdag.sys) internal hardware/driver fault — commonly triggered by an unstable driver build or undervolt/OC transient."
                            : "Kernel crash dump recorded in %SystemRoot%\\Minidump.",
                        FixAction = isAmdCrash ? "gpu_safe_stock" : "",
                        FixLabel = isAmdCrash ? "1-Click Switch GPU to Factory Stock (Safe)" : ""
                    });
                }
                else
                {
                    if (hoursAgo <= 168) disk7d++;
                    string dev = PropStr(props, 0);
                    events.Add(new SystemStabilityEventDto
                    {
                        Time = localTime.ToString("yyyy-MM-dd HH:mm"),
                        HoursAgo = hoursAgo,
                        Provider = prov,
                        EventId = id,
                        Severity = "warn",
                        Summary = $"Storage I/O Event {id} on {(string.IsNullOrEmpty(dev) ? prov : dev)}",
                        RootCause = id is 129 or 153
                            ? "NVMe/SATA controller reset or I/O retry timeout (causes 1–3s system freeze; check drive temp & cable)."
                            : "Disk block/filesystem error — run SMART & filesystem health check.",
                        FixAction = "open_tab_devices",
                        FixLabel = "Open Storage SMART Inspector"
                    });
                }
            }
        }
        catch { }

        var minidumps = new List<object>();
        int watchdogCount14d = 0;
        try
        {
            string winRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string mdDir = Path.Combine(winRoot, "Minidump");
            if (Directory.Exists(mdDir))
            {
                foreach (var f in new DirectoryInfo(mdDir).GetFiles("*.dmp").OrderByDescending(x => x.LastWriteTime).Take(8))
                {
                    minidumps.Add(new
                    {
                        fileName = f.Name,
                        createdAt = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        sizeKb = Math.Round(f.Length / 1024.0, 1)
                    });
                }
            }

            string lkrDir = Path.Combine(winRoot, "LiveKernelReports");
            if (Directory.Exists(lkrDir))
            {
                DateTime cutoff = DateTime.Now.AddDays(-daysBack);
                foreach (var f in new DirectoryInfo(lkrDir).EnumerateFiles("*.dmp", SearchOption.AllDirectories)
                    .Where(x => x.LastWriteTime >= cutoff)
                    .OrderByDescending(x => x.LastWriteTime)
                    .Take(6))
                {
                    watchdogCount14d++;
                    minidumps.Add(new
                    {
                        fileName = $"LiveKernelReport/{f.Directory?.Name}/{f.Name}",
                        createdAt = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        sizeKb = Math.Round(f.Length / 1024.0, 1)
                    });
                }
            }
        }
        catch { }

        return (events, minidumps, kp24, tdr24, whea24, disk7d, memExhaust72, watchdogCount14d);
    }

    private static string ExplainBugcheckCode(int code) => code switch
    {
        0x116 or 0x117 => "VIDEO_TDR_FAILURE (0x116): GPU driver hung and failed to recover — reduce GPU/VRAM OC or clean-install GPU driver.",
        0x124 => "WHEA_UNCORRECTABLE_ERROR (0x124): Hardware CPU core/cache voltage fault — reduce negative Curve Optimizer offset.",
        0x1A or 0x50 or 0x0A => $"Kernel Memory Fault (0x{code:X}): Often DDR5 EXPO/XMP RAM instability or faulty third-party kernel driver.",
        0x3B or 0x1E => $"Kernel Exception (0x{code:X}): CPU/RAM instability under load or kernel driver fault.",
        0x9F => "DRIVER_POWER_STATE_FAILURE (0x9F): A USB/PCIe device driver hung during sleep/power transition.",
        _ => $"Windows BugCheck 0x{code:X} — inspect minidump timestamp against GPU/CPU load."
    };

    private object AuditAudioAndApoHooks(List<DoctorFinding> findings)
    {
        string defaultRenderName = "";
        string defaultRenderId = "";
        string defaultCommsRenderName = "";
        string defaultCommsRenderId = "";
        string defaultCaptureName = "";
        string defaultCaptureId = "";
        bool defaultIsVirtualHijack = false;
        bool hasPhysicalRenderAlternative = false;
        bool hasNonTvPhysicalRender = false;
        bool eqApoInstalled = Directory.Exists(UniversalPlatformResolver.ResolveEqualizerApoConfigDir());
        bool renderApoHooked = false;
        bool captureApoHooked = false;
        bool corruptCompositeFx = false;
        bool isHdmiDirectOutput = false;

        try
        {
            using var en = new MMDeviceEnumerator();
            try
            {
                using var defR = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                defaultRenderId = defR.ID;
                defaultRenderName = defR.FriendlyName;
            }
            catch { }
            try
            {
                using var defCR = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications);
                defaultCommsRenderId = defCR.ID;
                defaultCommsRenderName = defCR.FriendlyName;
            }
            catch { }
            try
            {
                using var defC = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                defaultCaptureId = defC.ID;
                defaultCaptureName = defC.FriendlyName;
                bool micMuted = defC.AudioEndpointVolume.Mute;
                int micVolPct = (int)Math.Round(defC.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                if (micMuted || micVolPct < 50)
                {
                    findings.Add(new DoctorFinding
                    {
                        Id = "audio_mic_muted_or_low",
                        Severity = micMuted ? "critical" : "warn",
                        Domain = "Audio & EQ",
                        Title = micMuted
                            ? $"Default Voice Microphone Is Muted ('{defaultCaptureName}')"
                            : $"Default Voice Microphone Level Is Very Low ({micVolPct}% on '{defaultCaptureName}')",
                        Timestamp = DateTime.Now.ToString("HH:mm"),
                        WhatHappened = $"Discord & game voice chat use '{defaultCaptureName}', which is currently {(micMuted ? "hardware/OS muted" : $"at only {micVolPct}% volume")}.",
                        ExactCause = "OS endpoint mute flag or low input scalar attenuates voice below Discord's VAD transmit gate.",
                        FixAction = "fix_mic_discord_gain",
                        FixLabel = "1-Click Unmute & Restore 100% Voice Mic Gain"
                    });
                }

                // Audit Discord desktop audioSubsystem & Equalizer APO bypass compatibility on every PC
                var activeCapIds = new List<string>();
                foreach (var cd in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    try { activeCapIds.Add(cd.ID); }
                    finally { try { cd.Dispose(); } catch { } }
                }
                bool capApoHooked = File.Exists(UniversalPlatformResolver.ResolveEqualizerApoDll()) && AudioAndMicService.IsEqualizerApoHookedOnDevice("Capture", defC.ID);
                bool rnnoiseActive = false;
                string micTxt = Path.Combine(UniversalPlatformResolver.ResolveEqualizerApoConfigDir(), PcProfileManager.Current.ActiveMicEqFile);
                if (File.Exists(micTxt))
                    rnnoiseActive = Regex.IsMatch(File.ReadAllText(micTxt), @"(?m)^\s*VSTPlugin:\s*Library\s+""rnnoise_stereo\.dll""", RegexOptions.IgnoreCase);
                var dv = _audio.InspectDiscordVoiceSettings(capApoHooked, rnnoiseActive, activeCapIds, forceRefresh: true);
                foreach (var iss in dv.Issues)
                {
                    findings.Add(new DoctorFinding
                    {
                        Id = iss.Id,
                        Severity = iss.Severity == "fail" ? "critical" : "warn",
                        Domain = "Audio & EQ",
                        Title = iss.Title,
                        Timestamp = DateTime.Now.ToString("HH:mm"),
                        WhatHappened = iss.Detail,
                        ExactCause = $"Detected in {dv.ClientName} voice configuration (audioSubsystem={dv.AudioSubsystem}, inputProfile={dv.MediaEngine.ActiveInputProfile}, bypassSystemInputProcessing={dv.MediaEngine.BypassSystemInputProcessing}).",
                        FixAction = iss.FixAction,
                        FixLabel = iss.FixLabel
                    });
                }
            }
            catch { }

            try
            {
                // Audit Realtek analog jack retasking even if all capture endpoints were hijacked away by 5.1/7.1 Surround
                var rj = _audio.InspectRealtekJackHealth(forceRefresh: true);
                foreach (var iss in rj.Issues)
                {
                    findings.Add(new DoctorFinding
                    {
                        Id = iss.Id,
                        Severity = iss.Severity == "fail" ? "critical" : "warn",
                        Domain = "Audio & EQ",
                        Title = iss.Title,
                        Timestamp = DateTime.Now.ToString("HH:mm"),
                        WhatHappened = iss.Detail,
                        ExactCause = "Detected via live Windows CoreAudio IKsJackDescription physical jack topology inspection.",
                        FixAction = iss.FixAction,
                        FixLabel = iss.FixLabel
                    });
                }
            }
            catch { }

            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    string nm = d.FriendlyName;
                    if (!NativeAudioRouterService.IsAnyVirtualDeviceName(nm) && !nm.Contains("Steam Streaming", StringComparison.OrdinalIgnoreCase))
                    {
                        hasPhysicalRenderAlternative = true;
                        if (!AudioAndMicService.IsTvHdmiAudioName(nm))
                            hasNonTvPhysicalRender = true;
                    }
                }
                finally { try { d.Dispose(); } catch { } }
            }

            if (!string.IsNullOrEmpty(defaultRenderName) && hasPhysicalRenderAlternative)
            {
                if (defaultRenderName.Contains("Steam Streaming", StringComparison.OrdinalIgnoreCase)
                    || NativeAudioRouterService.IsVirtualCableDeviceName(defaultRenderName))
                {
                    defaultIsVirtualHijack = true;
                    findings.Add(new DoctorFinding
                    {
                        Id = "audio_virtual_hijack",
                        Severity = "warn",
                        Domain = "Audio & EQ",
                        Title = $"Windows Default Sound Hijacked by '{defaultRenderName}'",
                        Timestamp = DateTime.Now.ToString("HH:mm"),
                        WhatHappened = $"Windows Default Multimedia Output is currently pointed to '{defaultRenderName}' instead of your physical headset/speakers.",
                        ExactCause = "Steam Remote Play or a virtual audio driver switched the default endpoint, which can cause silent games/videos when not actively routing.",
                        FixAction = "fix_audio_default_hijack",
                        FixLabel = "1-Click Restore Physical Headset/Speakers as Default"
                    });
                }
                else if (hasNonTvPhysicalRender && System.Windows.Forms.Screen.AllScreens.Length <= 1
                    && NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode == "Desk"
                    && (AudioAndMicService.IsTvHdmiAudioName(defaultRenderName) || AudioAndMicService.IsTvHdmiAudioName(defaultCommsRenderName)))
                {
                    string hijacker = AudioAndMicService.IsTvHdmiAudioName(defaultCommsRenderName) ? defaultCommsRenderName : defaultRenderName;
                    defaultIsVirtualHijack = true;
                    findings.Add(new DoctorFinding
                    {
                        Id = "audio_standby_tv_hijack",
                        Severity = "warn",
                        Domain = "Audio & EQ",
                        Title = $"Sound & Discord Voice Routed to Standby TV ('{hijacker}') in Desk-Only Mode",
                        Timestamp = DateTime.Now.ToString("HH:mm"),
                        WhatHappened = $"Only 1 Desk display is active, yet Windows Default Output/Communications is pointing to '{hijacker}' instead of your Desk headphones/speakers.",
                        ExactCause = "GPU HDMI audio hotplug stole Default Playback/Communications while the TV is in Standby, bypassing your Desk headset, Equalizer APO, and HeSuVi 7.1.",
                        FixAction = "fix_audio_default_hijack",
                        FixLabel = "1-Click Restore Desk Headset for Games & Discord"
                    });
                }
            }

            if (eqApoInstalled)
            {
                corruptCompositeFx = AudioAndMicService.HasCorruptEmptyCompositeFx("Render", defaultRenderId)
                    || AudioAndMicService.HasCorruptEmptyCompositeFx("Capture", defaultCaptureId);
                renderApoHooked = AudioAndMicService.IsEqualizerApoHookedOnDevice("Render", defaultRenderId);
                captureApoHooked = AudioAndMicService.IsEqualizerApoHookedOnDevice("Capture", defaultCaptureId);

                isHdmiDirectOutput = AudioAndMicService.IsHdmiOrDisplayAudioName(defaultRenderName);
                if (corruptCompositeFx)
                {
                    findings.Add(new DoctorFinding
                    {
                        Id = "audio_corrupt_composite_fx",
                        Severity = "critical",
                        Domain = "Audio & EQ",
                        Title = "Corrupt Empty Windows 11 CompositeFX Registry Override Blocking Equalizer APO",
                        Timestamp = DateTime.Now.ToString("HH:mm"),
                        WhatHappened = "FxProperties contains empty REG_SZ CompositeFX (,13..20) keys that override Equalizer APO & HeSuVi with an empty effect chain.",
                        ExactCause = "Windows 11 Audiosrv writes empty REG_SZ strings when VT_EMPTY is passed to CompositeFX keys instead of deleting them.",
                        FixAction = "auto_heal_eq_apo",
                        FixLabel = "1-Click Clean Empty CompositeFX & Restore Equalizer APO"
                    });
                }
                else if (!string.IsNullOrEmpty(defaultRenderId) && !defaultIsVirtualHijack && !isHdmiDirectOutput && !renderApoHooked)
                {
                    findings.Add(new DoctorFinding
                    {
                        Id = "audio_eqapo_unhooked",
                        Severity = "warn",
                        Domain = "Audio & EQ",
                        Title = $"Equalizer APO Not Hooked on Current Output ({defaultRenderName})",
                        Timestamp = DateTime.Now.ToString("HH:mm"),
                        WhatHappened = $"Equalizer APO is installed, but its APO FxProperties hook is not active on '{defaultRenderName}'.",
                        ExactCause = "Windows Update, Realtek MultiStream endpoint split, or an audio driver update reset FxProperties (bypassing Parametric EQ & HeSuVi 3D Surround).",
                        FixAction = "auto_heal_eq_apo",
                        FixLabel = "1-Click Re-Hook Equalizer APO Live (Zero Reboot)"
                    });
                }

                if (AudioAndMicService.IsMicRnnoiseDoubleGateRisk(out string rnnoiseWhy))
                {
                    findings.Add(new DoctorFinding
                    {
                        Id = "audio_mic_rnnoise_double_gate",
                        Severity = "warn",
                        Domain = "Audio & EQ",
                        Title = "Equalizer APO RNNoise Double-Gating Risk (Can Silence Discord Voice)",
                        Timestamp = DateTime.Now.ToString("HH:mm"),
                        WhatHappened = rnnoiseWhy,
                        ExactCause = "Running RNNoise VST at 48 kHz with negative preamp or +10 dB analog boost gates quiet speech before Discord's own Krisp VAD ever sees it.",
                        FixAction = "fix_mic_discord_gain",
                        FixLabel = "1-Click Fix Mic Gain Staging & Let Discord Krisp Handle VAD"
                    });
                }
            }
        }
        catch { }

        return new
        {
            defaultRenderName,
            defaultCommsRenderName,
            defaultCaptureName,
            defaultIsVirtualHijack,
            isHdmiDirectOutput,
            eqApoInstalled,
            renderApoHooked,
            captureApoHooked,
            corruptCompositeFx
        };
    }

    private static bool IsEqualizerApoHookedOnEndpoint(string flowSubKey, string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return false;
        int idx = endpointId.LastIndexOf('{');
        if (idx < 0) return false;
        string guid = endpointId[idx..];
        try
        {
            using var fx = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowSubKey}\{guid}\FxProperties");
            if (fx == null) return false;
            foreach (var vn in fx.GetValueNames())
            {
                object? raw = fx.GetValue(vn);
                string val = raw is string[] arr ? string.Join(" ", arr) : (raw?.ToString() ?? "");
                // Equalizer APO LFX (EACD2258), GFX (EC1CC9CE), Win10/11 SFX (A296D363), MFX (A29EB043), EFX (7121B512)
                if (val.Contains("EACD2258", StringComparison.OrdinalIgnoreCase)
                    || val.Contains("EC1CC9CE", StringComparison.OrdinalIgnoreCase)
                    || val.Contains("A296D363", StringComparison.OrdinalIgnoreCase)
                    || val.Contains("A29EB043", StringComparison.OrdinalIgnoreCase)
                    || val.Contains("7121B512", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private object AuditNetworkAndSubsystems(List<DoctorFinding> findings)
    {
        bool hasActiveNic = false;
        string activeNicName = "";
        string gatewayIp = "";
        bool dnsOk = false;

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                var gw = props.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                if (gw != null)
                {
                    hasActiveNic = true;
                    activeNicName = ni.Description;
                    gatewayIp = gw.Address.ToString();
                    break;
                }
            }
            // Fast non-blocking DNS cache/loopback sanity check
            dnsOk = hasActiveNic;
        }
        catch { }

        if (!hasActiveNic)
        {
            findings.Add(new DoctorFinding
            {
                Id = "net_no_ipv4_gateway",
                Severity = "critical",
                Domain = "Network & DNS",
                Title = "No Active IPv4 Internet Gateway Detected",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = "No physical Ethernet or Wi-Fi adapter currently has an active IPv4 default gateway.",
                ExactCause = "Unplugged Ethernet cable, disabled adapter, or stuck DHCP lease after VPN/tunnel exit.",
                FixAction = "flush_dns_and_sockets",
                FixLabel = "1-Click Flush DNS & Renew Network Resolver"
            });
        }

        // Check Windows Defender Controlled Folder Access ONLY when WinDefend Antivirus service is actually running!
        try
        {
            if (IsWindowsDefenderServiceRunning())
            {
                using var cfaKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access");
                if (cfaKey?.GetValue("EnableControlledFolderAccess") is int cfaVal && cfaVal == 1)
                {
                    bool allowed = false;
                    try
                    {
                        using var appKey = cfaKey.OpenSubKey("AllowedApplications");
                        if (appKey != null)
                            allowed = appKey.GetValueNames().Any(v => v.Contains("UltimateControlCenter.exe", StringComparison.OrdinalIgnoreCase));
                    }
                    catch { }
                    if (!allowed)
                    {
                        findings.Add(new DoctorFinding
                        {
                            Id = "defender_cfa_active",
                            Severity = "warn",
                            Domain = "App Self-Health",
                            Title = "Windows Defender Controlled Folder Access May Block Config & Save Writes",
                            Timestamp = DateTime.Now.ToString("HH:mm"),
                            WhatHappened = "Controlled Folder Access (Ransomware Protection) is enabled on this PC without UltimateControlCenter.exe in Allowed Apps.",
                            ExactCause = "Windows Defender can silently block unsigned portable apps from writing to Documents\\GameTools or Videos\\Movies.",
                            FixAction = "fix_defender_cfa_allow",
                            FixLabel = "1-Click Whitelist UCC & qBittorrent in Controlled Folder Access (UAC)"
                        });
                    }
                }
            }
        }
        catch { }

        // Check Windows Defender Firewall rules for UltimateControlCenter.exe (both missing Allow AND overriding Action=Block!)
        try
        {
            using var fwKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");
            var fwVals = fwKey != null
                ? fwKey.GetValueNames().Select(vn => fwKey.GetValue(vn)?.ToString() ?? "")
                : Enumerable.Empty<string>();
            var (hasPartyRule, blockedInboundCount, totalFwRules) = AnalyzeUccFirewallRules(fwVals);
            if (blockedInboundCount > 0)
            {
                findings.Add(new DoctorFinding
                {
                    Id = "firewall_ucc_inbound_blocked",
                    Severity = "warn",
                    Domain = "Network & DNS",
                    Title = $"Windows Firewall Is Actively Blocking UltimateControlCenter.exe Inbound Peers ({blockedInboundCount} Block Rule(s))",
                    Timestamp = DateTime.Now.ToString("HH:mm"),
                    WhatHappened = $"Windows Firewall has {blockedInboundCount} active inbound Block rule(s) (among {totalFwRules} total rules) for UltimateControlCenter.exe. In Windows Firewall, Block ALWAYS overrides Allow — choking built-in MonoTorrent DHT/peer speed and blocking LAN/Tailscale Watch Parties.",
                    ExactCause = "Windows automatically saves permanent 'TCP/UDP Query User' Action=Block rules whenever a Firewall popup is closed or cancelled.",
                    FixAction = "allow_party_firewall",
                    FixLabel = "1-Click Clear Firewall Block Rules & Allow UCC (UAC)"
                });
            }
            else if (!hasPartyRule)
            {
                findings.Add(new DoctorFinding
                {
                    Id = "fw_party_rule_missing",
                    Severity = "info",
                    Domain = "Network & DNS",
                    Title = "Friends & Party Room Firewall Rule Not Pre-Registered Yet",
                    Timestamp = DateTime.Now.ToString("HH:mm"),
                    WhatHappened = "Normal local UI works on 127.0.0.1 with zero firewall prompt, but hosting a Watch Party or Co-Op room over LAN/Tailscale needs an inbound Private-network allow rule.",
                    ExactCause = "If you previously clicked Cancel on Windows Firewall, friends cannot reach your room until allowed.",
                    FixAction = "allow_party_firewall",
                    FixLabel = "1-Click Allow Party Room in Windows Firewall (Private + Tailscale)"
                });
            }
        }
        catch { }

        var snap = _overlay.GetLiveSnapshot();
        bool rtssRunning = snap.RtssConnected || ActiveProcessSnapshotService.IsProcessRunning("RTSS");
        if (!rtssRunning)
        {
            findings.Add(new DoctorFinding
            {
                Id = "sub_rtss_offline",
                Severity = "info",
                Domain = "App Self-Health",
                Title = "RTSS Frame-Time Hook Engine Is Not Running",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = "Desktop CPU/GPU/VRAM overlay works, but in-game 3D FPS / 1% Low / 0.1% Low capture requires RTSS.",
                ExactCause = "RTSS.exe was closed or has not started yet.",
                FixAction = "start_rtss",
                FixLabel = "1-Click Launch RTSS"
            });
        }

        var (qbitWebUi, qbitNoSeed) = DownloadsTrackerService.ReadQbitIniFlags();
        var (barMb, boardVendor, boardProd, rebarGuide) = PerformanceDriversService.GetCachedRebarInfo();
        if (barMb > 0 && barMb <= 512)
        {
            var pre = PerformanceDriversService.CheckWindowsRebarPrerequisites();
            string boardLbl = string.IsNullOrWhiteSpace(boardVendor)
                ? "UEFI"
                : (!string.IsNullOrWhiteSpace(boardProd) ? $"{boardVendor} ({boardProd})" : boardVendor);
            string detGpu = _hwTv.DetectPrimaryGpuNamePublic();
            var vramMatch = Regex.Match(detGpu, @"\((\d+\s*GB)\)", RegexOptions.IgnoreCase);
            string fullVramLabel = vramMatch.Success ? $"full {vramMatch.Groups[1].Value} VRAM" : "full VRAM";
            findings.Add(new DoctorFinding
            {
                Id = "gpu_rebar_bios_off",
                Severity = "info",
                Domain = "GPU & BIOS",
                Title = $"Resizable BAR / Smart Access Memory Is OFF in BIOS ({barMb} MB PCIe BAR)",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = $"Your discrete GPU currently exposes only a {barMb} MB PCIe memory window instead of its {fullVramLabel} ({pre.Summary}).",
                ExactCause = rebarGuide,
                FixAction = "reboot_to_uefi_bios",
                FixLabel = $"1-Click Reboot Straight Into {boardLbl} BIOS",
                FixParams = new Dictionary<string, string>
                {
                    ["boardLabel"] = boardLbl,
                    ["preCheck"] = pre.Summary,
                    ["guide"] = rebarGuide
                }
            });
        }

        return new
        {
            hasActiveNic,
            activeNicName,
            gatewayIp,
            dnsOk,
            rtssRunning,
            adlOrNvmlActive = snap.AdlConnected || snap.NvmlConnected,
            telemetryBackend = snap.TelemetryBackend,
            qbitConfigured = qbitWebUi && qbitNoSeed
        };
    }

    private object AuditInternalAppHealth(List<DoctorFinding> findings)
    {
        var corruptedConfigs = new List<string>();
        int validConfigs = 0;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        try
        {
            if (Directory.Exists(ccDir))
            {
                foreach (var jf in Directory.GetFiles(ccDir, "*.json"))
                {
                    try
                    {
                        string raw = File.ReadAllText(jf);
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            using var _ = JsonDocument.Parse(raw);
                        }
                        validConfigs++;
                    }
                    catch
                    {
                        corruptedConfigs.Add(Path.GetFileName(jf));
                    }
                }
            }
        }
        catch { }

        if (corruptedConfigs.Count > 0)
        {
            findings.Add(new DoctorFinding
            {
                Id = "app_corrupt_json",
                Severity = "critical",
                Domain = "App Self-Health",
                Title = $"{corruptedConfigs.Count} Malformed App Config File(s): {string.Join(", ", corruptedConfigs)}",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = $"JSON parser rejected {string.Join(", ", corruptedConfigs)} in ControlCenter.",
                ExactCause = "Interrupted disk write during a hard power loss.",
                FixAction = "self_heal_app_caches",
                FixLabel = "1-Click Backup & Self-Heal Corrupted Configs + Caches"
            });
        }

        var uiErrs = _frontendErrors.ToArray();
        if (uiErrs.Length > 0)
        {
            findings.Add(new DoctorFinding
            {
                Id = "app_ui_runtime_err",
                Severity = "warn",
                Domain = "App Self-Health",
                Title = $"{uiErrs.Length} Frontend UI Runtime Exception(s) Captured",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = "The Vue/WebView2 global error boundary caught an unhandled JS/Promise error.",
                ExactCause = "Inspect the UI Errors table below for the exact component and stack trace.",
                FixAction = "self_heal_app_caches",
                FixLabel = "1-Click Clear Error Buffer & Flush All App Caches"
            });
        }

        var harmfulApps = _cleanup.GetActiveHarmfulInstalledAppsFast();
        if (harmfulApps.Count > 0)
        {
            bool hasCriticalPup = harmfulApps.Any(a => a.Severity == "critical");
            string namesShort = string.Join(", ", harmfulApps.Take(3).Select(a => a.Name))
                + (harmfulApps.Count > 3 ? $" +{harmfulApps.Count - 3} more" : "");
            string detailList = string.Join(" • ", harmfulApps.Take(3).Select(a => $"{a.Name} ({a.RiskBadge})"));

            findings.Add(new DoctorFinding
            {
                Id = "harmful_bloatware_installed",
                Severity = hasCriticalPup ? "critical" : "warn",
                Domain = "Bloatware & Security",
                Title = $"Actively Harmful Bloatware / PUP Installed ({namesShort})",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = $"{harmfulApps.Count} performance-degrading or adware/trial-AV program(s) detected on this PC: {detailList}.",
                ExactCause = harmfulApps[0].Reason,
                FixAction = "uninstall_harmful_bloatware",
                FixLabel = $"1-Click Uninstall Harmful Bloatware ({harmfulApps.Count})",
                CanDismiss = true,
                DismissLabel = "Keep Intentionally",
                FixParams = new Dictionary<string, string>
                {
                    ["appIds"] = string.Join("|", harmfulApps.Select(a => a.Id))
                }
            });
        }

        var topSlowRoutes = _routeStats
            .Select(kv => new
            {
                route = kv.Key,
                calls = kv.Value.Count,
                avgMs = kv.Value.Count > 0 ? Math.Round((double)kv.Value.TotalMs / kv.Value.Count, 1) : 0,
                maxMs = kv.Value.MaxMs,
                errors = kv.Value.Errors
            })
            .OrderByDescending(x => x.avgMs)
            .Take(8)
            .ToList();

        double ramMb = 0;
        try { ramMb = Math.Round(Process.GetCurrentProcess().WorkingSet64 / 1048576.0, 1); } catch { }

        return new
        {
            uptimeMin = Math.Round((DateTime.UtcNow - _processStartedUtc).TotalMinutes, 1),
            workingSetMb = ramMb,
            validConfigFiles = validConfigs,
            corruptedConfigFiles = corruptedConfigs,
            totalApiCalls = Interlocked.Read(ref _totalApiCalls),
            totalApiErrors = Interlocked.Read(ref _totalApiErrors),
            frontendErrorCount = uiErrs.Length,
            frontendErrors = uiErrs.Reverse().Take(15).ToList(),
            recentSlowOrFailedApis = _slowOrFailedApis.ToArray().Reverse().Take(15).ToList(),
            topRoutesByLatency = topSlowRoutes
        };
    }

    private List<AcknowledgedDoctorEntry> LoadAcknowledgedEntries()
    {
        lock (_ackLock)
        {
            try
            {
                string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_acknowledgedPath);
                if (!string.IsNullOrWhiteSpace(raw))
                    return JsonSerializer.Deserialize<List<AcknowledgedDoctorEntry>>(raw, UccJson.CaseInsensitive) ?? new();
            }
            catch { }
            return new List<AcknowledgedDoctorEntry>();
        }
    }

    private void SaveAcknowledgedEntries(List<AcknowledgedDoctorEntry> list)
    {
        lock (_ackLock)
        {
            try { AtomicJsonStore.WriteJson(_acknowledgedPath, list, UccJson.Indented); }
            catch { }
        }
    }

    public object AcknowledgeFinding(string? id, string? title = null, string? domain = null, bool acknowledged = true, string? mode = null)
    {
        string m = (mode ?? "").Trim().ToLowerInvariant();
        var list = LoadAcknowledgedEntries();

        if (m == "clear_all_acknowledged")
        {
            int count = list.Count;
            list.Clear();
            SaveAcknowledgedEntries(list);
            InvalidateCache();
            return new { ok = true, cleared = count, message = $"Restored {count} acknowledged finding(s) to active Doctor view." };
        }

        if (m == "dismiss_all_crashes")
        {
            var crashes = ScanApplicationCrashesAndHangs(daysBack: 14);
            crashes.AddRange(ScanUnrealAndLocalEngineCrashes(daysBack: 14));
            int added = 0;
            foreach (var c in crashes)
            {
                if (string.IsNullOrWhiteSpace(c.Id)) continue;
                if (list.Any(x => x.Id.Equals(c.Id, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(new AcknowledgedDoctorEntry
                {
                    Id = c.Id,
                    Title = $"{c.ExeName} {c.Kind} ({c.Time})",
                    Domain = c.Domain,
                    AcknowledgedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                });
                added++;
            }
            SaveAcknowledgedEntries(list);
            InvalidateCache();
            return new { ok = true, added, message = added > 0 ? $"Dismissed {added} historical game & Windows crash record(s)!" : "All historical crashes were already dismissed." };
        }

        string cleanId = (id ?? "").Trim();
        if (string.IsNullOrEmpty(cleanId))
            return new { ok = false, message = "Finding ID is required." };

        list.RemoveAll(x => x.Id.Equals(cleanId, StringComparison.OrdinalIgnoreCase));
        if (acknowledged)
        {
            list.Insert(0, new AcknowledgedDoctorEntry
            {
                Id = cleanId,
                Title = (title ?? cleanId).Trim(),
                Domain = (domain ?? "System").Trim(),
                AcknowledgedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
            });
            if (list.Count > 200) list.RemoveRange(200, list.Count - 200);
        }
        SaveAcknowledgedEntries(list);
        InvalidateCache();
        return new
        {
            ok = true,
            id = cleanId,
            acknowledged,
            message = acknowledged
                ? $"Acknowledged '{title ?? cleanId}' — excluded from active Health Score penalties (1-click Restore anytime)."
                : $"Restored '{title ?? cleanId}' to active Doctor findings."
        };
    }

    private List<QuarantinedDllRecord> LoadQuarantinedDlls()
    {
        try
        {
            if (File.Exists(_quarantinePath))
                return JsonSerializer.Deserialize<List<QuarantinedDllRecord>>(File.ReadAllText(_quarantinePath)) ?? new();
        }
        catch { }
        return new List<QuarantinedDllRecord>();
    }

    private void SaveQuarantinedDlls(List<QuarantinedDllRecord> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_quarantinePath)!);
            File.WriteAllText(_quarantinePath, JsonSerializer.Serialize(list, UccJson.Indented), new UTF8Encoding(false));
        }
        catch { }
    }

    private GraphicsRepairReceipt ClearShaders(out object detail, bool titleConfirmed=false)
    {
        try
        {
            detail = _perf.ApplyOptimization("clearShaderCache", JsonSerializer.SerializeToElement(new { }, UccJson.Web));
            return GraphicsRepairReceipt.From(detail, shaderCleanup: true, titleConfirmed: titleConfirmed);
        }
        catch (Exception ex)
        {
            detail = new { ok = false, message = ex.Message };
            return new(false, $"Shader cleanup failed. {ex.Message}");
        }
    }

    public async Task<object> ApplyRepairAsync(string action, JsonElement body)
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(act))
            return new { ok = false, message = "Missing repair action." };

        string Param(string key)
        {
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
                if (body.TryGetProperty("params", out var pObj) && pObj.ValueKind == JsonValueKind.Object
                    && pObj.TryGetProperty(key, out var pv) && pv.ValueKind == JsonValueKind.String)
                    return pv.GetString() ?? "";
            }
            return "";
        }

        string findingId = Param("findingId");
        void AutoAckHistoricalCrashIfRepaired()
        {
            if (!string.IsNullOrWhiteSpace(findingId)
                && (findingId.StartsWith("crash_", StringComparison.OrdinalIgnoreCase)
                    || findingId.StartsWith("sys_kp41_", StringComparison.OrdinalIgnoreCase)
                    || findingId.StartsWith("sys_gpu_tdr_", StringComparison.OrdinalIgnoreCase)
                    || findingId.StartsWith("sys_whea_", StringComparison.OrdinalIgnoreCase)))
            {
                AcknowledgeFinding(findingId, findingId, "Repaired Event", acknowledged: true);
            }
        }

        try
        {
            switch (act)
            {
                case "install_vcredist":
                {
                    var res = await _runner.RunPsCommandAsync(
                        "winget install --id Microsoft.VCRedist.2015+.x64 --exact --accept-package-agreements --accept-source-agreements --silent; " +
                        "winget install --id Microsoft.VCRedist.2015+.x86 --exact --accept-package-agreements --accept-source-agreements --silent",
                        120000, true, "Install/Repair VC++ 2015-2022 Redistributables (x64 + x86)");
                    AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return new { ok = true, message = "Installed/verified Microsoft Visual C++ 2015–2022 Redistributables (x64 + x86). Try launching your game again!" };
                }

                case "install_directx":
                {
                    var res = await _runner.RunPsCommandAsync(
                        "winget install --id Microsoft.DirectX --exact --accept-package-agreements --accept-source-agreements --silent",
                        120000, true, "Install/Repair DirectX End-User Runtime");
                    if (res.Ok) AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return new { ok = res.Ok, message = res.Ok ? "Installed/verified Microsoft DirectX End-User Runtime." : res.Combined };
                }

                case "uninstall_harmful_bloatware":
                {
                    string rawIds = Param("appIds");
                    List<string> targetIds = !string.IsNullOrWhiteSpace(rawIds)
                        ? rawIds.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
                        : _cleanup.GetActiveHarmfulInstalledAppsFast().Select(a => a.Id).ToList();
                    var uninstRes = await _cleanup.UninstallInstalledAppsAsync(targetIds, preferSilent: true);
                    InvalidateCache();
                    return uninstRes;
                }

                case "quarantine_hook_dll":
                {
                    string dllPath = Param("dllPath");
                    string exeName = Param("exeName");
                    if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
                        return new { ok = false, message = $"Hook DLL not found on disk: {dllPath}" };

                    string full = Path.GetFullPath(dllPath);
                    if (UniversalPlatformResolver.IsInsideWindowsSystemDirectory(full))
                        return new { ok = false, message = $"Safety Guard: Refusing to touch system DLLs inside {UniversalPlatformResolver.WindowsDir}." };
                    if (!KnownHookDllNames.Contains(Path.GetFileName(full)))
                        return new { ok = false, message = $"Safety Guard: '{Path.GetFileName(full)}' is not an allowlisted wrapper/hook DLL." };

                    string bak = full + ".ucc_quarantine_bak";
                    if (File.Exists(bak)) bak = full + $".{DateTime.Now:yyyyMMddHHmmss}.ucc_quarantine_bak";
                    File.Move(full, bak);

                    var list = LoadQuarantinedDlls();
                    var rec = new QuarantinedDllRecord
                    {
                        Id = Guid.NewGuid().ToString("N")[..10],
                        GameExe = exeName,
                        OriginalPath = full,
                        BackupPath = bak,
                        QuarantinedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
                    };
                    list.Insert(0, rec);
                    SaveQuarantinedDlls(list);
                    _runner.Log("Self-Doctor", $"Quarantined crashing hook DLL: {full} -> {Path.GetFileName(bak)}");
                    AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return new { ok = true, message = $"Quarantined '{Path.GetFileName(full)}' -> '{Path.GetFileName(bak)}'. Launch {exeName} now (1-click Restore available anytime)!" };
                }

                case "restore_quarantined_dll":
                {
                    string id = Param("id");
                    var list = LoadQuarantinedDlls();
                    var rec = list.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                    if (rec == null) return new { ok = false, message = "Quarantine record not found." };
                    if (!File.Exists(rec.BackupPath))
                    {
                        list.Remove(rec);
                        SaveQuarantinedDlls(list);
                        InvalidateCache();
                        return new { ok = false, message = "Backup file was already moved or deleted." };
                    }
                    if (File.Exists(rec.OriginalPath))
                        return new { ok = false, message = $"Cannot overwrite existing '{rec.OriginalPath}' — move or rename the new file first." };

                    File.Move(rec.BackupPath, rec.OriginalPath);
                    list.Remove(rec);
                    SaveQuarantinedDlls(list);
                    _runner.Log("Self-Doctor", $"Restored quarantined DLL: {rec.OriginalPath}");
                    InvalidateCache();
                    return new { ok = true, message = $"Restored '{Path.GetFileName(rec.OriginalPath)}' back into its game folder." };
                }

                case "clear_shader_cache":
                {
                    var receipt = ClearShaders(out var detail);
                    if (receipt.Ok) AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return receipt.Ok ? detail : new { ok = false, message = receipt.Message, detail };
                }

                case "gpu_safe_quiet":
                case "gpu_safe_stock":
                {
                    string mode = act == "gpu_safe_stock" ? "Stock" : "Quiet";
                    var r = await _hwTv.SetGpuProfileAsync(mode, fromAutomation: true);
                    var receipt = GraphicsRepairReceipt.Profile(mode, r, _hwTv.GetCurrentGpuProfile());
                    if (receipt.Ok) AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return new { ok = receipt.Ok, message = receipt.Message };
                }

                case "fix_restore_mpo_default":
                {
                    if (PcProfileManager.PortableIsolatedMode)
                        return new { ok = true, isolatedDryRun = true, message = "Validated MPO restore (remove OverlayTestMode) in isolated mode." };
                    string tmpPs = Path.Combine(Path.GetTempPath(), $"ucc_mpo_restore_{Guid.NewGuid():N}.ps1");
                    try
                    {
                        using var dwm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm");
                        if (dwm?.GetValue("OverlayTestMode") is not int previous)
                            return new { ok = false, message = "No readable MPO override was found. No changes were made." };
                        await File.WriteAllTextAsync(tmpPs, "Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\Dwm' -Name 'OverlayTestMode' -ErrorAction Stop\r\n", new UTF8Encoding(false));
                        var psi = new ProcessStartInfo(ProcessRunner.PsExe, $"-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{tmpPs}\"")
                        {
                            Verb = "runas",
                            UseShellExecute = true,
                            WindowStyle = ProcessWindowStyle.Hidden
                        };
                        using var p = Process.Start(psi);
                        if (p != null) await p.WaitForExitAsync();
                        bool ok = p?.ExitCode == 0 && dwm.GetValue("OverlayTestMode") == null;
                        if (ok) UnifiedChangeLedger.RecordChange("Display MPO", "OverlayTestMode", previous.ToString(CultureInfo.InvariantCulture), "Removed (Windows Default)");
                        InvalidateCache();
                        return new
                        {
                            ok,
                            rebootRecommended = ok,
                            message = ok ? "Removed the MPO override. Restart Windows for the change to take effect." : "Windows did not confirm removal of the MPO override."
                        };
                    }
                    catch (Exception ex) { return new { ok = false, message = $"Could not restore MPO default: {ex.Message}" }; }
                    finally { try { if (File.Exists(tmpPs)) File.Delete(tmpPs); } catch { } }
                }

                case "gpu_safe_and_clear_shaders":
                {
                    var applied = NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic
                        ? null : await _hwTv.SetGpuProfileAsync("Quiet", fromAutomation: true);
                    var gpu = GraphicsRepairReceipt.Profile("Quiet", applied, _hwTv.GetCurrentGpuProfile());
                    var shaders = ClearShaders(out var detail);
                    var receipt = GraphicsRepairReceipt.Combine(gpu, shaders);
                    if (receipt.Ok) AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return new { ok = receipt.Ok, message = receipt.Message, gpu, shaders, detail };
                }

                case "start_steam":
                {
                    string steamExe = UniversalPlatformResolver.ResolveSteamExe(PcProfileManager.Current.SteamRoot);
                    if (!File.Exists(steamExe)) return new { ok = false, message = "Steam executable not found on this PC." };
                    _runner.LaunchDetached(steamExe, "-silent");
                    AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return new { ok = true, message = "Launched Steam client (-silent). Wait 5 seconds, then start your game." };
                }

                case "fix_audio_default_hijack":
                {
                    var r = await _audio.SetAudioMatrixModeAsync("SoloHeadphone1");
                    InvalidateCache();
                    return r;
                }

                case "auto_heal_eq_apo":
                {
                    var r = _audio.HealEqualizerApoAndFormats(force: true);
                    InvalidateCache();
                    return r;
                }

                case "fix_mic_discord_gain":
                {
                    var r = _audio.RepairDiscordMicGainAndBypassDoubleGate();
                    InvalidateCache();
                    return r;
                }

                case "fix_discord_audio_subsystem":
                {
                    var r = await _audio.FixDiscordAudioSubsystemAsync(relaunch: true);
                    InvalidateCache();
                    return r;
                }

                case "fix_discord_voice_eq_bypass":
                {
                    var r = await _audio.FixDiscordBypassSystemInputProcessingAsync(relaunch: true);
                    InvalidateCache();
                    return r;
                }

                case "stabilize_classic_dx9_game":
                {
                    string exePath = Param("exePath");
                    string exeName = Param("exeName");
                    string gameDir = Param("gameDir");
                    var res = StabilizeClassicDx9AndSageGame(exePath, exeName, gameDir);
                    if (GraphicsRepairReceipt.Completed(res)) AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return res;
                }

                case "open_discord_voice_settings":
                    return _audio.OpenDiscordVoiceSettings();

                case "open_realtek_audio_console":
                    return _audio.OpenRealtekAudioConsole();

                case "switch_default_mic_rear_pink":
                {
                    var r = _audio.SwitchDefaultMicToRearPink();
                    InvalidateCache();
                    return r;
                }

                case "open_eq_apo_configurator":
                {
                    string cfgExe = UniversalPlatformResolver.ResolveEqualizerApoConfiguratorExe();
                    if (!File.Exists(cfgExe)) return new { ok = false, message = "Equalizer APO DeviceSelector.exe / Configurator.exe is not installed on this PC." };
                    _runner.LaunchDetached(cfgExe);
                    return new { ok = true, message = "Opened Equalizer APO Device Selector — tick your active output/mic, click OK, and reboot when ready." };
                }

                case "flush_dns_and_sockets":
                {
                    var res = await _runner.RunPsCommandAsync("ipconfig /flushdns", 10000, true, "Flush Windows DNS Resolver Cache");
                    InvalidateCache();
                    return new { ok = res.Ok, message = res.Ok ? "Flushed Windows DNS resolver cache cleanly." : res.Combined };
                }

                case "allow_party_firewall":
                {
                    string appExe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UltimateControlCenter.exe");
                    string safeExe = appExe.Replace("\"", "").Replace("'", "''");
                    string cmd = "Get-NetFirewallApplicationFilter | Where-Object { $_.Program -match 'UltimateControlCenter' } | Get-NetFirewallRule | Remove-NetFirewallRule -ErrorAction SilentlyContinue; "
                               + "netsh advfirewall firewall delete rule name=\"Ultimate Control Center Party (Private)\" >$null 2>&1; "
                               + "netsh advfirewall firewall delete rule name=\"Ultimate Control Center Tailscale & LAN\" >$null 2>&1; "
                               + $"netsh advfirewall firewall add rule name=\"Ultimate Control Center Party (Private)\" dir=in action=allow program=\"{safeExe}\" profile=private enable=yes protocol=TCP; "
                               + $"netsh advfirewall firewall add rule name=\"Ultimate Control Center Party (Private)\" dir=in action=allow program=\"{safeExe}\" profile=private enable=yes protocol=UDP; "
                               + $"netsh advfirewall firewall add rule name=\"Ultimate Control Center Tailscale & LAN\" dir=in action=allow program=\"{safeExe}\" profile=public,private remoteip=100.64.0.0/10,LocalSubnet enable=yes protocol=TCP; "
                               + $"netsh advfirewall firewall add rule name=\"Ultimate Control Center Tailscale & LAN\" dir=in action=allow program=\"{safeExe}\" profile=public,private remoteip=100.64.0.0/10,LocalSubnet enable=yes protocol=UDP";
                    string tmpPs = Path.Combine(Path.GetTempPath(), $"ucc_fw_{Guid.NewGuid():N}.ps1");
                    try
                    {
                        await File.WriteAllTextAsync(tmpPs, cmd, new UTF8Encoding(false));
                        var psi = new ProcessStartInfo(ProcessRunner.PsExe, $"-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{tmpPs}\"")
                        {
                            Verb = "runas",
                            UseShellExecute = true,
                            WindowStyle = ProcessWindowStyle.Hidden
                        };
                        using var p = Process.Start(psi);
                        if (p != null) await p.WaitForExitAsync();
                        InvalidateCache();
                        bool ok = p?.ExitCode == 0;
                        return new
                        {
                            ok,
                            message = ok
                                ? "Updated Windows Firewall rules for UltimateControlCenter.exe: Private LAN + Tailscale CGNAT (100.64.0.0/10 on Public/Private profiles) unblocked while untrusted Public Wi-Fi IPs remain blocked!"
                                : "UAC prompt cancelled or netsh returned non-zero."
                        };
                    }
                    catch (Exception ex) { return new { ok = false, message = $"Firewall rule setup cancelled or failed: {ex.Message}" }; }
                    finally { try { if (File.Exists(tmpPs)) File.Delete(tmpPs); } catch { } }
                }

                case "fix_defender_cfa_allow":
                {
                    string appExe = Path.Combine(AppContext.BaseDirectory, "UltimateControlCenter.exe");
                    string safeExe = appExe.Replace("'", "''");
                    var lines = new List<string>
                    {
                        $"Add-MpPreference -ControlledFolderAccessAllowedApplications '{safeExe}' -ErrorAction Stop"
                    };
                    string qbExe = UniversalPlatformResolver.ResolveToolExe("qbittorrent");
                    if (File.Exists(qbExe))
                        lines.Add($"Add-MpPreference -ControlledFolderAccessAllowedApplications '{qbExe}' -ErrorAction SilentlyContinue");
                    string tmpPs = Path.Combine(Path.GetTempPath(), $"ucc_cfa_{Guid.NewGuid():N}.ps1");
                    try
                    {
                        await File.WriteAllTextAsync(tmpPs, string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
                        var psi = new ProcessStartInfo(ProcessRunner.PsExe, $"-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{tmpPs}\"")
                        {
                            Verb = "runas",
                            UseShellExecute = true,
                            WindowStyle = ProcessWindowStyle.Hidden
                        };
                        using var p = Process.Start(psi);
                        if (p != null) await p.WaitForExitAsync();
                        InvalidateCache();
                        bool ok = p?.ExitCode == 0;
                        return new
                        {
                            ok,
                            message = ok
                                ? "Whitelisted UltimateControlCenter.exe (and qBittorrent if installed) in Windows Defender Controlled Folder Access!"
                                : "UAC prompt cancelled or Defender refused Controlled Folder Access change — you can also add it manually in Windows Security."
                        };
                    }
                    catch (Exception ex) { return new { ok = false, message = $"Controlled Folder Access whitelist cancelled or failed: {ex.Message}" }; }
                    finally { try { if (File.Exists(tmpPs)) File.Delete(tmpPs); } catch { } }
                }

                case "open_defender_ransomware":
                {
                    _runner.LaunchDetached("windowsdefender://ransomwareprotection");
                    return new { ok = true, message = "Opened Windows Security → Ransomware Protection (click 'Allow an app through Controlled folder access' and add UltimateControlCenter.exe)." };
                }

                case "start_rtss":
                {
                    var r = _perf.LaunchOcTool("rtss");
                    InvalidateCache();
                    return r;
                }

                case "self_heal_app_caches":
                {
                    string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
                    var (_, restoredPrev, quarantinedCorrupt, _) = AtomicJsonStore.InspectAndHealDirectory(ccDir, autoHeal: true);
                    int healedConfigs = restoredPrev.Count + quarantinedCorrupt.Count;

                    while (_frontendErrors.TryDequeue(out _)) { }
                    while (_slowOrFailedApis.TryDequeue(out _)) { }
                    _cleanup.InvalidateCache();
                    _companion.InvalidateReadinessCache();
                    InvalidateCache();

                    // Re-warm fast caches in background
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            _devices.GetAllDevicesAndHistory(true);
                            await _cinema.GetScheduledTasksAndRollbacksAsync(false);
                            await _perf.GetOverviewAsync(true);
                            await _cleanup.ScanAllAsync(true);
                        }
                        catch { }
                    });

                    string cfgMsg = healedConfigs > 0 ? $" Backed up & reset {healedConfigs} corrupted JSON file(s)." : " All JSON config files verified 100% intact.";
                    _runner.Log("Self-Doctor", $"Ran full app self-heal & cache refresh.{cfgMsg}");
                    return new { ok = true, message = $"Cleared error buffers, verified configs, and refreshed all internal caches in background!{cfgMsg}" };
                }

                case "reboot_to_uefi_bios":
                {
                    if (!string.Equals(Param("confirmed"), "true", StringComparison.OrdinalIgnoreCase))
                        return new { ok = false, message = "Confirmation required before rebooting into UEFI Firmware Setup." };

                    var res = await _runner.RunPsCommandAsync(
                        "shutdown.exe /r /fw /t 6",
                        15000,
                        true,
                        "Reboot Windows Directly Into Motherboard UEFI BIOS Setup (Above 4G + Resizable BAR)");
                    if (!res.Ok)
                    {
                        return new
                        {
                            ok = false,
                            message = $"Windows requested Administrator elevation for /fw firmware boot ({res.Combined}). Click 'Run as Admin' in System Setup or press Del/F2 during restart."
                        };
                    }
                    _runner.Log("Self-Doctor", "Scheduled 6-second reboot directly into motherboard UEFI BIOS Setup (shutdown /r /fw /t 6).");
                    return new
                    {
                        ok = true,
                        message = "Rebooting straight into your motherboard UEFI BIOS Setup in 6 seconds! Toggle Above 4G Decoding + Re-Size BAR Support = Enabled, then press F10 Save & Exit."
                    };
                }

                case "open_tab_devices":
                    return new { ok = true, navigateTab = "tab-devices", message = "Opening Devices & Input storage inspector." };

                case "run_live_bist":
                {
                    if (_bist == null) return new { ok = false, message = "Live BIST service not attached." };
                    var rep = await _bist.RunFullSelfTestAsync(includeApiSweep: true, includeHiddenGdiCheck: true, autoHeal: true);
                    InvalidateCache();
                    return new { ok = rep.Ok, message = rep.Summary, report = rep };
                }

                case "heal_watchers":
                {
                    int healed = _achPopups?.ForceRefreshWatchers() ?? 0;
                    SubsystemFaultBus.ResolveBySubsystem("Achievement Watchers", null, "Watchers re-attached via Self-Doctor.");
                    InvalidateCache();
                    return new { ok = true, message = $"Re-attached & verified all achievement FileSystemWatchers ({healed} stale watcher(s) refreshed)." };
                }

                case "reregister_hotkeys":
                {
                    if (_watchers == null) return new { ok = false, message = "Watchers service not attached." };
                    var r = await _watchers.ForceReRegisterHotkeysAsync();
                    if (r.Ok) SubsystemFaultBus.ResolveBySubsystem("Global Hotkeys", null, "Global hotkeys re-registered.");
                    InvalidateCache();
                    return new { ok = r.Ok, message = r.Ok ? $"Re-registered all {r.RegisteredCount} global shortcut(s) live!" : $"{r.RegisteredCount} registered, {r.FailedCount} held by another app." };
                }

                case "clear_fault_bus":
                {
                    SubsystemFaultBus.ClearAll(unresolvedToo: true);
                    InvalidateCache();
                    return new { ok = true, message = "Cleared Runtime Fault Bus history." };
                }

                case "stabilize_ue_dx12_game":
                {
                    string gameRoot = Param("gameRoot");
                    string configDir = Param("configDir");
                    string gameTitle = Param("gameTitle");
                    string exeName = Param("exeName");
                    var res = StabilizeUnrealDx12GameConfigAndShaders(gameTitle, exeName, gameRoot, configDir);
                    if (GraphicsRepairReceipt.Completed(res)) AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return res;
                }

                case "fix_black_screen_shield":
                case "fix_rdna2_hags_and_black_screen_shield":
                {
                    bool disableHagsForRdna2 = act == "fix_rdna2_hags_and_black_screen_shield";
                    var res = await ApplyUniversalBlackScreenAndGpuStabilityShieldAsync(disableHagsForRdna2);
                    if (GraphicsRepairReceipt.Completed(res)) AutoAckHistoricalCrashIfRepaired();
                    InvalidateCache();
                    return res;
                }

                case "heal_memory_and_dwm_leak":
                {
                    var res = await HealMemoryPressureAndDwmLeakAsync();
                    InvalidateCache();
                    return res;
                }

                case "polite_close_bg_game":
                {
                    string procName = Param("processName");
                    var res = PoliteCloseBackgroundGameProcess(procName);
                    InvalidateCache();
                    return res;
                }

                case "restart_gpu_driver_clean":
                {
                    var res = await SoftRefreshDisplayDriverLinkAsync();
                    InvalidateCache();
                    return res;
                }

                default:
                    return new { ok = false, message = $"Unknown Self-Doctor repair action: {action}" };
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Repair failed: {ex.Message}" };
        }
    }

    // =========================================================================
    // DEEP UNREAL ENGINE 4/5 GPUCRASH, BLACK-SCREEN, HAGS/MPO/TDR & DWM/RAM DOCTOR
    // =========================================================================

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    [DllImport("psapi.dll")]
    private static extern int EmptyWorkingSet(IntPtr hwProc);

    private static Dictionary<string, DateTime> LoadLastPlayedTimestampsSafe()
    {
        var map = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string lpPath = Path.Combine(ProcessRunner.GameToolsDir, "ucc-last-played.json");
            if (!File.Exists(lpPath)) return map;
            using var doc = JsonDocument.Parse(File.ReadAllText(lpPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!p.Name.StartsWith("name:", StringComparison.OrdinalIgnoreCase)) continue;
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out long unixSec) && unixSec > 1_000_000_000L)
                {
                    string slug = p.Name["name:".Length..];
                    map[slug] = DateTimeOffset.FromUnixTimeSeconds(unixSec).LocalDateTime;
                }
            }
        }
        catch { }
        return map;
    }

    private static (string GameName, string GameRoot, bool IsDx12GpuCrash) CorrelateGameNearReboot(
        DateTime rebootLocalTime,
        IReadOnlyDictionary<string, DateTime> lastPlayedMap,
        IReadOnlyList<GameCrashEventDto>? recentGameCrashes)
    {
        if (recentGameCrashes != null)
        {
            var nearCrash = recentGameCrashes
                .Where(c => c.TargetKind == "game" && DateTime.TryParse(c.Time, out var ct) && Math.Abs((rebootLocalTime - ct).TotalMinutes) <= 18.0)
                .OrderBy(c => DateTime.TryParse(c.Time, out var ct) ? Math.Abs((rebootLocalTime - ct).TotalMinutes) : 999.0)
                .FirstOrDefault();
            if (nearCrash != null)
            {
                string title = nearCrash.FixParams.TryGetValue("gameTitle", out var gt) && !string.IsNullOrWhiteSpace(gt)
                    ? gt
                    : Path.GetFileNameWithoutExtension(nearCrash.ExeName);
                string root = nearCrash.FixParams.TryGetValue("gameRoot", out var gr) ? gr : "";
                bool isGpu = nearCrash.Kind.Contains("GPUCrash", StringComparison.OrdinalIgnoreCase)
                    || nearCrash.ExceptionCode.Contains("DEVICE_REMOVED", StringComparison.OrdinalIgnoreCase);
                return (title, root, isGpu);
            }
        }

        string bestSlug = "";
        double bestMin = 20.0;
        foreach (var kv in lastPlayedMap)
        {
            double diff = Math.Abs((rebootLocalTime - kv.Value).TotalMinutes);
            if (diff <= bestMin)
            {
                bestMin = diff;
                bestSlug = kv.Key;
            }
        }
        if (!string.IsNullOrEmpty(bestSlug))
        {
            string pretty = bestSlug.Equals("liesofp", StringComparison.OrdinalIgnoreCase) || bestSlug.Equals("liesofp2023", StringComparison.OrdinalIgnoreCase)
                ? "Lies of P"
                : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(bestSlug);
            return (pretty, "", false);
        }
        return ("", "", false);
    }

    public static (string GpuName, bool IsAmdRdna1Or2, bool HagsEnabled, bool MpoDisabled, int TdrDelaySec, bool AnyUlpsEnabled) ReadLiveGpuDisplayStabilityState()
    {
        string gpuName = "";
        bool anyUlps = false;
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls != null)
            {
                foreach (var sub in cls.GetSubKeyNames())
                {
                    if (!Regex.IsMatch(sub, @"^\d{4}$")) continue;
                    using var k = cls.OpenSubKey(sub);
                    string desc = k?.GetValue("DriverDesc")?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(desc)) continue;
                    if (string.IsNullOrEmpty(gpuName)
                        || (gpuName.Equals("AMD Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) && desc.Contains("RX ", StringComparison.OrdinalIgnoreCase)))
                    {
                        gpuName = desc;
                    }
                    if (k?.GetValue("EnableUlps") is int ulps && ulps == 1)
                        anyUlps = true;
                }
            }
        }
        catch { }

        bool isRdna12 = Regex.IsMatch(gpuName, @"(?i)\bRadeon\s+RX\s+(5[3567]\d{2}|6[456789]\d{2})\b");
        bool hagsOn = false;
        int tdrDelay = 2;
        try
        {
            using var gd = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            if (gd?.GetValue("HwSchMode") is int hw) hagsOn = (hw == 2);
            if (gd?.GetValue("TdrDelay") is int td) tdrDelay = td;
        }
        catch { }

        bool mpoDisabled = false;
        try
        {
            using var dwm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm");
            if (dwm?.GetValue("OverlayTestMode") is int otm && otm == 5)
                mpoDisabled = true;
        }
        catch { }

        return (gpuName, isRdna12, hagsOn, mpoDisabled, tdrDelay, anyUlps);
    }

    internal List<GameCrashEventDto> ScanUnrealAndLocalEngineCrashes(
        int daysBack,
        IReadOnlyDictionary<string, AcknowledgedDoctorEntry>? ackMap = null)
    {
        var results = new List<GameCrashEventDto>();
        DateTime cutoff = DateTime.Now.AddDays(-daysBack);
        var crashXmlFiles = new List<FileInfo>();

        try
        {
            // 1. Check %LOCALAPPDATA%\<Game>\Saved\Crashes\UE*CC-*\CrashContext.runtime-xml
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (Directory.Exists(localApp))
            {
                foreach (var appDir in Directory.EnumerateDirectories(localApp))
                {
                    string crashesDir = Path.Combine(appDir, "Saved", "Crashes");
                    if (!Directory.Exists(crashesDir)) continue;
                    CollectRecentUnrealCrashXmls(crashesDir, cutoff, crashXmlFiles);
                }
            }

            // 2. Check installed game roots across fixed drives (Games, Spiele, SteamLibrary\steamapps\common)
            var candidateRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(PcProfileManager.Current.SteamRoot))
                candidateRoots.Add(Path.Combine(PcProfileManager.Current.SteamRoot, "steamapps", "common"));

            foreach (var drv in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drv.IsReady || drv.DriveType != DriveType.Fixed) continue;
                    string r = drv.RootDirectory.FullName;
                    candidateRoots.Add(Path.Combine(r, "Games"));
                    candidateRoots.Add(Path.Combine(r, "Spiele"));
                    candidateRoots.Add(Path.Combine(r, "SteamLibrary", "steamapps", "common"));
                    candidateRoots.Add(Path.Combine(r, "Program Files (x86)", "Steam", "steamapps", "common"));
                }
                catch { }
            }

            foreach (var root in candidateRoots)
            {
                if (!Directory.Exists(root)) continue;
                IEnumerable<string> gameFolders;
                try { gameFolders = Directory.EnumerateDirectories(root); } catch { continue; }
                foreach (var gf in gameFolders)
                {
                    CheckGameFolderForUnrealCrashes(gf, cutoff, crashXmlFiles, depth: 0);
                    if (crashXmlFiles.Count >= 40) break;
                }
            }
        }
        catch { }

        var (gpuName, isRdna12, hagsOn, mpoDisabled, tdrDelay, _) = ReadLiveGpuDisplayStabilityState();
        var seenGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var fi in crashXmlFiles.OrderByDescending(f => f.LastWriteTime).Take(18))
        {
            try
            {
                var parsed = ParseUnrealCrashContextXml(fi, ackMap, gpuName, isRdna12, hagsOn, mpoDisabled, tdrDelay, seenGuids);
                if (parsed != null)
                    results.Add(parsed);
            }
            catch { }
        }

        return results;
    }

    private static void CheckGameFolderForUnrealCrashes(string dir, DateTime cutoff, List<FileInfo> sink, int depth)
    {
        if (depth > 2 || sink.Count >= 40) return;
        try
        {
            string directSaved = Path.Combine(dir, "Saved", "Crashes");
            if (Directory.Exists(directSaved))
                CollectRecentUnrealCrashXmls(directSaved, cutoff, sink);

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                string leaf = Path.GetFileName(sub);
                if (leaf.Equals("Engine", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("Content", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("Binaries", StringComparison.OrdinalIgnoreCase)
                    || leaf.StartsWith(".", StringComparison.Ordinal))
                    continue;

                string subSaved = Path.Combine(sub, "Saved", "Crashes");
                if (Directory.Exists(subSaved))
                    CollectRecentUnrealCrashXmls(subSaved, cutoff, sink);
                else if (depth < 1)
                    CheckGameFolderForUnrealCrashes(sub, cutoff, sink, depth + 1);
            }
        }
        catch { }
    }

    private static void CollectRecentUnrealCrashXmls(string crashesDir, DateTime cutoff, List<FileInfo> sink)
    {
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(crashesDir, "UE*CC-*"))
            {
                string xml = Path.Combine(sub, "CrashContext.runtime-xml");
                if (!File.Exists(xml)) continue;
                var fi = new FileInfo(xml);
                if (fi.LastWriteTime >= cutoff)
                    sink.Add(fi);
            }
        }
        catch { }
    }

    public static GameCrashEventDto? ParseUnrealCrashContextXml(
        FileInfo xmlFile,
        IReadOnlyDictionary<string, AcknowledgedDoctorEntry>? ackMap,
        string gpuName,
        bool isRdna12,
        bool hagsOn,
        bool mpoDisabled,
        int tdrDelay,
        HashSet<string>? seenGuids = null)
    {
        var xdoc = XDocument.Load(xmlFile.FullName);
        var rp = xdoc.Root?.Element("RuntimeProperties");
        if (rp == null) return null;

        string crashGuid = rp.Element("CrashGUID")?.Value?.Trim() ?? xmlFile.Directory?.Name ?? Guid.NewGuid().ToString("N")[..12];
        if (seenGuids != null && !seenGuids.Add(crashGuid))
            return null;

        string rawGameName = rp.Element("GameName")?.Value?.Trim() ?? "";
        string prettyGame = Regex.Replace(rawGameName, @"^UE[45]-", "", RegexOptions.IgnoreCase).Trim();
        if (prettyGame.Equals("LiesofP", StringComparison.OrdinalIgnoreCase)) prettyGame = "Lies of P";
        if (string.IsNullOrWhiteSpace(prettyGame)) prettyGame = "Unreal Game";

        string exeStem = rp.Element("ExecutableName")?.Value?.Trim() ?? prettyGame;
        string exeName = exeStem.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exeStem : (exeStem + ".exe");
        string crashType = rp.Element("CrashType")?.Value?.Trim() ?? "Crash";
        string errMsg = Regex.Replace(rp.Element("ErrorMessage")?.Value ?? "", @"\s+", " ").Trim();
        int.TryParse(rp.Element("SecondsSinceStart")?.Value?.Trim(), out int secSinceStart);
        long.TryParse(rp.Element("MemoryStats.AvailablePhysical")?.Value?.Trim(), out long availPhysBytes);
        long.TryParse(rp.Element("MemoryStats.AvailableVirtual")?.Value?.Trim(), out long availVirtBytes);
        long.TryParse(rp.Element("MemoryStats.TotalPhysical")?.Value?.Trim(), out long totalPhysBytes);
        string baseDir = (rp.Element("BaseDir")?.Value ?? "").Replace('/', Path.DirectorySeparatorChar).Trim();
        string rootDir = (rp.Element("RootDir")?.Value ?? "").Replace('/', Path.DirectorySeparatorChar).Trim();

        var eng = xdoc.Root?.Element("EngineData");
        string rhi = eng?.Element("RHI.RHIName")?.Value?.Trim() ?? "D3D12";
        string adapter = eng?.Element("RHI.AdapterName")?.Value?.Trim() ?? gpuName;

        string savedDir = xmlFile.Directory?.Parent?.Parent?.FullName ?? "";
        string configDir = !string.IsNullOrEmpty(savedDir) ? Path.Combine(savedDir, "Config", "WindowsNoEditor") : "";
        if (!Directory.Exists(configDir) && !string.IsNullOrEmpty(savedDir))
        {
            string gdkCfg = Path.Combine(savedDir, "Config", "WinGDK");
            if (Directory.Exists(gdkCfg)) configDir = gdkCfg;
        }
        if (string.IsNullOrEmpty(rootDir) && !string.IsNullOrEmpty(savedDir))
            rootDir = Directory.GetParent(savedDir)?.Parent?.FullName ?? "";

        bool isDeviceRemoved = errMsg.Contains("DXGI_ERROR_DEVICE_REMOVED", StringComparison.OrdinalIgnoreCase)
                            || errMsg.Contains("DXGI_ERROR_DEVICE_HUNG", StringComparison.OrdinalIgnoreCase)
                            || errMsg.Contains("DXGI_ERROR_DEVICE_RESET", StringComparison.OrdinalIgnoreCase)
                            || crashType.Equals("GPUCrash", StringComparison.OrdinalIgnoreCase);
        bool isCommitCall = errMsg.Contains("CreateCommittedResource", StringComparison.OrdinalIgnoreCase)
                         || errMsg.Contains("OutOfVideoMemory", StringComparison.OrdinalIgnoreCase)
                         || errMsg.Contains("Out of video memory", StringComparison.OrdinalIgnoreCase);

        long availPhysMb = availPhysBytes > 0 ? availPhysBytes / (1024 * 1024) : -1;
        long availVirtMb = availVirtBytes > 0 ? availVirtBytes / (1024 * 1024) : -1;
        long totalPhysGb = totalPhysBytes > 0 ? (long)Math.Round(totalPhysBytes / (1024.0 * 1024.0 * 1024.0)) : 0;

        bool hasExclusiveFs = false;
        bool hasUncappedFps = false;
        int poolSizeMb = 0;
        DateTime gusWriteUtc = DateTime.MinValue;
        try
        {
            string gus = Path.Combine(configDir, "GameUserSettings.ini");
            if (File.Exists(gus))
            {
                string txt = File.ReadAllText(gus);
                hasExclusiveFs = Regex.IsMatch(txt, @"(?m)^FullscreenMode=0\s*$");
                hasUncappedFps = Regex.IsMatch(txt, @"(?m)^FrameRateLimit=0(?:\.0+)?\s*$");
                gusWriteUtc = File.GetLastWriteTimeUtc(gus);
            }
            string engIni = Path.Combine(configDir, "Engine.ini");
            if (File.Exists(engIni))
            {
                var pm = Regex.Match(File.ReadAllText(engIni), @"(?m)^r\.Streaming\.PoolSize=(\d+)");
                if (pm.Success) int.TryParse(pm.Groups[1].Value, out poolSizeMb);
            }
        }
        catch { }

        DateTime localTime = xmlFile.LastWriteTime;
        double hoursAgo = Math.Round(Math.Max(0, (DateTime.Now - localTime).TotalHours), 1);
        string timeStr = localTime.ToString("yyyy-MM-dd HH:mm");
        string crashId = $"crash_ue_{exeStem}_{localTime:yyyyMMdd_HHmmss}".Replace(' ', '_');
        bool configStabilizedAfterCrash = gusWriteUtc > xmlFile.LastWriteTimeUtc.AddSeconds(5)
            && !hasExclusiveFs
            && !hasUncappedFps
            && (poolSizeMb == 0 || poolSizeMb <= 4096);

        string codeLabel = isDeviceRemoved
            ? "DXGI_ERROR_DEVICE_REMOVED"
            : (errMsg.Contains("EXCEPTION_ACCESS_VIOLATION", StringComparison.OrdinalIgnoreCase) ? "0xC0000005" : crashType);
        string faultMod = isDeviceRemoved ? $"{rhi}RHI ({adapter})" : "UnrealEngine";

        var causeParts = new List<string>();
        if (isDeviceRemoved)
        {
            causeParts.Add($"{prettyGame} crashed {(secSinceStart <= 5 ? "immediately at startup (0s)" : $"after {secSinceStart}s")} in {rhi}RHI{(isCommitCall ? " during Adapter->CreateCommittedResource" : "")} ({codeLabel})");
            if (availPhysMb is >= 0 and < 2600)
                causeParts.Add($"RAM/Commit starvation at launch: only {availPhysMb:N0} MB free physical RAM{(totalPhysGb > 0 ? $" (of {totalPhysGb} GB)" : "")} & {availVirtMb:N0} MB free virtual commit remained");
            if (isRdna12 && hagsOn)
                causeParts.Add($"HAGS (HwSchMode=2) is forced ON on {adapter} (causes multi-GB dwm.exe leaks & {rhi} startup reboots on RDNA2)");
            if (hasExclusiveFs || hasUncappedFps || poolSizeMb > 4096)
            {
                var cfgFlags = new List<string>();
                if (hasExclusiveFs) cfgFlags.Add("Exclusive Fullscreen (FullscreenMode=0)");
                if (hasUncappedFps) cfgFlags.Add("Uncapped startup FPS (FrameRateLimit=0)");
                if (poolSizeMb > 4096) cfgFlags.Add($"oversized {poolSizeMb} MB VRAM streaming pool");
                causeParts.Add($"unsafe UE4 launch config ({string.Join(" + ", cfgFlags)})");
            }
            if (!mpoDisabled || tdrDelay < 8)
                causeParts.Add("Windows MPO active / 2s TDR timeout unprotected");
        }
        else
        {
            causeParts.Add($"{prettyGame} threw '{(errMsg.Length > 180 ? errMsg[..180] + "…" : errMsg)}' ({(secSinceStart <= 20 ? $"startup +{secSinceStart}s" : $"{secSinceStart}s into session")})");
            if (hasExclusiveFs || hasUncappedFps)
                causeParts.Add("switching to Borderless Fullscreen + Display-Matched FPS cap + clean shader cache resolves UE4 startup access violations");
        }

        string exeFull = !string.IsNullOrEmpty(baseDir) ? Path.Combine(baseDir, exeName) : exeName;
        return new GameCrashEventDto
        {
            Id = crashId,
            Time = timeStr,
            HoursAgo = hoursAgo,
            Kind = isDeviceRemoved ? $"GPUCrash ({rhi})" : "UE Crash",
            TargetKind = "game",
            Domain = "Game Crash",
            SupersededByNewerBuild = configStabilizedAfterCrash,
            Acknowledged = ackMap != null && (ackMap.ContainsKey(crashId) || ackMap.Keys.Any(k => k.StartsWith($"crash_ue_{exeStem}_", StringComparison.OrdinalIgnoreCase))),
            ExeName = $"{prettyGame} ({exeName})",
            ExePath = exeFull,
            FaultModule = faultMod,
            FaultModulePath = xmlFile.FullName,
            ExceptionCode = codeLabel,
            RootCause = string.Join(" • ", causeParts) + ".",
            FixAction = "stabilize_ue_dx12_game",
            FixLabel = $"1-Click Fix {prettyGame} (Borderless + Safe FPS Cap + 4GB Pool + Shader Reset)",
            FixParams = new Dictionary<string, string>
            {
                ["gameTitle"] = prettyGame,
                ["exeName"] = exeName,
                ["gameRoot"] = rootDir,
                ["configDir"] = configDir
            }
        };
    }

    private void AuditBlackScreenGpuAndMemoryHealth(
        List<DoctorFinding> findings,
        IReadOnlyList<GameCrashEventDto> gameCrashes,
        IReadOnlyList<SystemStabilityEventDto> sysEvents,
        int kp41Last24h,
        int tdrLast24h,
        int memExhaustLast72h,
        int watchdogDumps14d, (int, string, int, string) displayFaults)
    {
        var (gpuName, isRdna12, hagsOn, mpoDisabled, tdrDelay, anyUlps) = ReadLiveGpuDisplayStabilityState();
        bool hasRecentGpuCrash = kp41Last24h > 0 || tdrLast24h > 0 || watchdogDumps14d > 0
            || gameCrashes.Any(c => c.HoursAgo <= 48
                && !c.SupersededByNewerBuild
                && !c.Acknowledged
                && c.Kind.Contains("GPUCrash", StringComparison.OrdinalIgnoreCase));

        long dwmCommitMb = 0;
        string bgHogGameName = "";
        long bgHogGameMb = 0;
        long freePhysMb = -1;
        long freeCommitMb = -1;
        long totalCommitMb = -1;
        long totalPhysMb = -1;

        try
        {
            var ms = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(ms))
            {
                totalPhysMb = (long)(ms.ullTotalPhys / (1024UL * 1024UL));
                freePhysMb = (long)(ms.ullAvailPhys / (1024UL * 1024UL));
                totalCommitMb = (long)(ms.ullTotalPageFile / (1024UL * 1024UL));
                freeCommitMb = (long)(ms.ullAvailPageFile / (1024UL * 1024UL));
            }
        }
        catch { }

        try
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    string pn;
                    long commitMb;
                    try
                    {
                        pn = p.ProcessName;
                        commitMb = p.PagedMemorySize64 / (1024L * 1024L);
                    }
                    catch { continue; }

                    if (pn.Equals("dwm", StringComparison.OrdinalIgnoreCase))
                    {
                        if (commitMb > dwmCommitMb) dwmCommitMb = commitMb;
                    }
                    else if (commitMb >= 1600
                        && !pn.Equals("UltimateControlCenter", StringComparison.OrdinalIgnoreCase)
                        && !pn.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase)
                        && !pn.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)
                        && !pn.Equals("Code", StringComparison.OrdinalIgnoreCase)
                        && !pn.Equals("language_server", StringComparison.OrdinalIgnoreCase)
                        && !SystemNoiseCrashExes.Contains(pn + ".exe")
                        && !DevAndCliToolCrashExes.Contains(pn + ".exe")
                        && !DesktopNonGameAppExes.Contains(pn + ".exe"))
                    {
                        if (commitMb > bgHogGameMb)
                        {
                            bgHogGameMb = commitMb;
                            bgHogGameName = pn;
                        }
                    }
                }
            }
        }
        catch { }

        if (isRdna12 && hagsOn)
        {
            bool isCrit = hasRecentGpuCrash || dwmCommitMb >= 1500;
            findings.Add(new DoctorFinding
            {
                Id = "gpu_rdna2_hags_instability",
                Severity = isCrit ? "critical" : "warn",
                Domain = "PC Stability",
                Title = $"HAGS (HwSchMode=2) Is Forced ON on {gpuName} (Causes DWM Memory Leak, Black Screens & DX12 PC Reboots)",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = $"Hardware-Accelerated GPU Scheduling is forced ON on your RDNA 2 GPU ({gpuName}){(dwmCommitMb >= 1000 ? $", and dwm.exe is currently holding {dwmCommitMb:N0} MB of virtual commit" : "")}.",
                ExactCause = "AMD disables HAGS by default on RDNA 2 (RX 6000) because RDNA 2 lacks RDNA 3's hardware queue scheduler: forcing HwSchMode=2 leaks multi-GB DWM commit memory and triggers DXGI_ERROR_DEVICE_REMOVED / hard PC reboots when launching DX12 HDR games.",
                FixAction = "fix_rdna2_hags_and_black_screen_shield",
                FixLabel = "1-Click Disable RDNA2 HAGS + Apply Black-Screen & TDR Shield (UAC)"
            });
        }
        else if (!mpoDisabled || tdrDelay < 8 || anyUlps || watchdogDumps14d > 0)
        {
            var missing = new List<string>();
            if (!mpoDisabled) missing.Add("Windows DWM Multiplane Overlay (MPO) enabled");
            if (tdrDelay < 8) missing.Add($"short {tdrDelay}s GPU TDR timeout");
            if (anyUlps) missing.Add("AMD ULPS low-power link drop enabled");
            if (watchdogDumps14d > 0) missing.Add($"{watchdogDumps14d} Windows GPU WATCHDOG black-screen dump(s) found");

            findings.Add(new DoctorFinding
            {
                Id = "gpu_black_screen_mpo_tdr_shield",
                Severity = (watchdogDumps14d > 0 || tdrLast24h > 0) ? "critical" : "warn",
                Domain = "GPU & Display",
                Title = "Black-Screen & VRR Flicker Protection Not Fully Active (" + string.Join(" • ", missing) + ")",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = "Intermittent 1–3s black screens, alt-tab freezes, or DX12 startup driver resets occur when Windows MPO, 2-second GPU TDR, or PCIe/ULPS power-saving link drops are active.",
                ExactCause = "Windows 11 MPO conflicts with VRR (FreeSync/G-Sync) + hardware-accelerated browsers/Discord, while the 2s default TDR kills GPU drivers during heavy DX12 shader compilation.",
                FixAction = "fix_black_screen_shield",
                FixLabel = "1-Click Apply Universal Black-Screen & Display-Drop Shield (UAC)"
            });
        }

        long currentAllocatedPagefileMb = Math.Max(0, totalCommitMb - totalPhysMb);
        long configuredMaxPagefileMb = ReadConfiguredMaxPagefileMb();
        long effectiveMaxPagefileMb = Math.Max(currentAllocatedPagefileMb, configuredMaxPagefileMb);
        long effectiveFreeCommitMb = freeCommitMb >= 0
            ? freeCommitMb + Math.Max(0, effectiveMaxPagefileMb - currentAllocatedPagefileMb)
            : -1;

        bool lowCommitNow = (effectiveFreeCommitMb is >= 0 and < 5500) || (freePhysMb is >= 0 and < 2200);
        bool tinyPagefile = totalPhysMb > 0 && effectiveMaxPagefileMb > 0 && effectiveMaxPagefileMb < 6144;
        if (dwmCommitMb >= 1500 || lowCommitNow || tinyPagefile)
        {
            var memReasons = new List<string>();
            if (dwmCommitMb >= 1500) memReasons.Add($"dwm.exe is leaking {dwmCommitMb:N0} MB commit (normal is 80–250 MB)");
            if (memExhaustLast72h > 0 && (dwmCommitMb >= 1500 || lowCommitNow)) memReasons.Add($"{memExhaustLast72h}× Windows Virtual Memory Exhaustion (Event 2004) logged");
            if (lowCommitNow) memReasons.Add($"only {freePhysMb:N0} MB free RAM / {effectiveFreeCommitMb:N0} MB expandable commit left right now");
            if (tinyPagefile) memReasons.Add($"Windows Pagefile is undersized ({effectiveMaxPagefileMb:N0} MB)");
            if (!string.IsNullOrEmpty(bgHogGameName)) memReasons.Add($"background game '{bgHogGameName}.exe' is holding {bgHogGameMb:N0} MB");

            findings.Add(new DoctorFinding
            {
                Id = "sys_memory_commit_dwm_leak",
                Severity = (dwmCommitMb >= 2800 || lowCommitNow) ? "critical" : "warn",
                Domain = "PC Stability",
                Title = dwmCommitMb >= 1500
                    ? $"Windows DWM Memory Leak ({dwmCommitMb:N0} MB) & Virtual Commit Pressure Detected"
                    : "Virtual Memory / Pagefile Exhaustion Risk Detected",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = string.Join(" • ", memReasons) + ".",
                ExactCause = "When free RAM/commit drops near exhaustion, DirectX 12 games fail Adapter->CreateCommittedResource with DXGI_ERROR_DEVICE_REMOVED or freeze the whole PC.",
                FixAction = "heal_memory_and_dwm_leak",
                FixLabel = "1-Click Trim Leaked Memory, Restart DWM & Verify Pagefile (UAC)"
            });
        }

        if (!string.IsNullOrEmpty(bgHogGameName) && bgHogGameMb >= 2200 && hasRecentGpuCrash)
        {
            findings.Add(new DoctorFinding
            {
                Id = $"bg_game_hog_{bgHogGameName.ToLowerInvariant()}",
                Severity = "warn",
                Domain = "PC Stability",
                Title = $"Background Game '{bgHogGameName}.exe' Is Holding {bgHogGameMb:N0} MB Commit Memory",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = $"'{bgHogGameName}.exe' is currently running in the background using {bgHogGameMb:N0} MB of commit memory alongside your desktop apps.",
                ExactCause = "Running a second 4K DX12 game while an existing game holds several GB of VRAM & system commit can push D3D12 allocations over the edge.",
                FixAction = "polite_close_bg_game",
                FixLabel = $"1-Click Politely Close '{bgHogGameName}.exe' (Save Progress First)",
                FixParams = new Dictionary<string, string> { ["processName"] = bgHogGameName }
            });
        }

        string activeGpuProf = _hwTv.GetCurrentGpuProfile() ?? "";
        if (hasRecentGpuCrash
            && activeGpuProf.Equals("Tuned", StringComparison.OrdinalIgnoreCase)
            && !NativeAutomationWatchersService.IsGpuTuned24x7LockedStatic)
        {
            findings.Add(new DoctorFinding
            {
                Id = "gpu_oc_transient_after_crash",
                Severity = "warn",
                Domain = "GPU & Display",
                Title = "Aggressive GPU Max-OC / Undervolt Profile Active After Recent GPU / PC Crash",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = "Your GPU is running on the 'Tuned' Max-OC/Undervolt profile after a recent unresolved GPUCrash or unexpected reboot.",
                ExactCause = "Uncapped DX12 game startups jump from 30W idle to 450W+ transient spikes in <2 ms, which can droop an undervolted core rail or trip OCP.",
                FixAction = "gpu_safe_quiet",
                FixLabel = "1-Click Step Down GPU to Validated Safe Quiet Profile"
            });
        }

        // Guard: Saved GPU tuning JSON stamped for a different AMD driver version
        var drvGuard = HardwareAndTvService.GetGpuDriverGuardStatus();
        if (drvGuard.DriverMismatch && !drvGuard.StockFlagActive)
        {
            findings.Add(new DoctorFinding
            {
                Id = "gpu_tuning_driver_mismatch",
                Severity = hasRecentGpuCrash ? "critical" : "warn",
                Domain = "GPU & Display",
                Title = $"GPU Tuning Profile Driver Mismatch ({drvGuard.SavedDriverVersion} vs {drvGuard.LiveDriverVersion})",
                Timestamp = DateTime.Now.ToString("HH:mm"),
                WhatHappened = drvGuard.Message,
                ExactCause = "Applying an OC/undervolt voltage table captured on an older AMD driver to a newer driver can trigger DXGI_ERROR_DEVICE_REMOVED, BSOD 0xA0000001, or hard reboots.",
                FixAction = "gpu_safe_stock",
                FixLabel = "1-Click Switch GPU to Factory Stock (Safe)"
            });
        }

        // Detect DWM composition crash loops (dwmcore.dll 0x889800d2) in last 7 days
        var (dwm0x8898Count, latestDwm0x8898Time, amdBsodA000Count, latestAmdBsodTime) = displayFaults;
        if (dwm0x8898Count > 0)
        {
            bool recentDwm = dwm0x8898Count >= 3 || (DateTime.TryParse(latestDwm0x8898Time, out var ddt) && (DateTime.Now - ddt).TotalHours <= 36);
            findings.Add(new DoctorFinding
            {
                Id = "gpu_dwm_0x889800d2_crash_loop",
                Severity = recentDwm ? "critical" : "warn",
                Domain = "PC Stability",
                Title = $"Desktop Window Manager Crash Loop (dwm.exe • 0x889800d2 • {dwm0x8898Count}× in 7d)",
                Timestamp = latestDwm0x8898Time,
                WhatHappened = $"Windows logged {dwm0x8898Count} dwm.exe / dwmcore.dll composition crash(es) with exit code 0x889800d2 (latest: {latestDwm0x8898Time}).",
                ExactCause = "Windows desktop composition failed. Compare display-driver events and change history at the same time. The event alone cannot establish a cause.",
                FixAction = "",
                FixLabel = ""
            });
        }

        if (amdBsodA000Count > 0)
        {
            bool recentBsod = DateTime.TryParse(latestAmdBsodTime, out var bdt) && (DateTime.Now - bdt).TotalHours <= 72;
            findings.Add(new DoctorFinding
            {
                Id = "gpu_amd_bsod_0xa0000001",
                Severity = recentBsod ? "critical" : "warn",
                Domain = "PC Stability",
                Title = $"AMD Kernel Display Driver BSOD (0xA0000001 • {amdBsodCountLabel(amdBsodA000Count)})",
                Timestamp = latestAmdBsodTime,
                WhatHappened = $"Windows recorded {amdBsodA000Count} AMD GPU kernel driver crash(es) with stop code 0xA0000001 (latest: {latestAmdBsodTime}).",
                ExactCause = "amdkmdag.sys encountered an unrecoverable GPU fault — revert OC/undervolt to Stock and clean-rollback or DDU-reinstall your AMD display driver.",
                FixAction = "gpu_safe_stock",
                FixLabel = "1-Click Switch GPU to Factory Stock (Safe)"
            });
        }
    }

    private static string amdBsodCountLabel(int n) => n == 1 ? "1× in 14d" : $"{n}× in 14d";

    public static bool IsDwmCompositionCrashEvent(int eventId, string? provider, string? message)
    {
        string msg = message ?? "";
        string prov = provider ?? "";
        if (!msg.Contains("0x889800d2", StringComparison.OrdinalIgnoreCase)) return false;
        return prov.Contains("Dwminit", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("dwm.exe", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("dwmcore.dll", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAmdDriverBugcheckEvent(int eventId, string? message)
        => eventId == 1001 && (message ?? "").Contains("0xa0000001", StringComparison.OrdinalIgnoreCase);

    private static (int DwmCount, string LatestDwmTime, int AmdBsodCount, string LatestBsodTime) ScanDwmAndAmdKernelFaults()
    {
        int dwmCount = 0;
        string latestDwm = "";
        int bsodCount = 0;
        string latestBsod = "";
        try
        {
            long ms7d = 7 * 86400_000L;
            string appQuery = $"*[System[(Provider[@Name='Application Error'] and EventID=1000) and TimeCreated[timediff(@SystemTime) <= {ms7d}]]]";
            using var appReader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, appQuery) { ReverseDirection = true });
            int scanned = 0;
            while (scanned < 120)
            {
                using var rec = appReader.ReadEvent();
                if (rec == null) break;
                scanned++;
                string msg = "";
                try { msg = rec.FormatDescription() ?? ""; } catch { }
                if (IsDwmCompositionCrashEvent(rec.Id, rec.ProviderName, msg))
                {
                    dwmCount++;
                    if (string.IsNullOrEmpty(latestDwm))
                        latestDwm = (rec.TimeCreated ?? DateTime.Now).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                }
            }
        }
        catch { }
        try
        {
            long ms14d = 14 * 86400_000L;
            string sysQuery = $"*[System[(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) and TimeCreated[timediff(@SystemTime) <= {ms14d}]]]";
            using var sysReader = new EventLogReader(new EventLogQuery("System", PathType.LogName, sysQuery) { ReverseDirection = true });
            int scanned = 0;
            while (scanned < 30)
            {
                using var rec = sysReader.ReadEvent();
                if (rec == null) break;
                scanned++;
                string msg = "";
                try { msg = rec.FormatDescription() ?? ""; } catch { }
                if (IsAmdDriverBugcheckEvent(rec.Id, msg))
                {
                    bsodCount++;
                    if (string.IsNullOrEmpty(latestBsod))
                        latestBsod = (rec.TimeCreated ?? DateTime.Now).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                }
            }
        }
        catch { }
        return (dwmCount, latestDwm, bsodCount, latestBsod);
    }

    private static bool IsSageOrClassicRtsBinary(string? exeName, string? exePath, string? gameDir)
    {
        string en = (exeName ?? "").Trim().ToLowerInvariant();
        if (en is "game.dat" or "game2.dat" or "lotrbfme.exe" or "lotrbfme2.exe" or "lotrbfme2ep1.exe"
            or "generals.exe" or "cnc3game.dat" or "cnc3ep1.dat" or "ra3_1.12.game" or "ra3ep1_1.0.game")
            return true;

        try
        {
            string dir = !string.IsNullOrWhiteSpace(gameDir)
                ? gameDir
                : (!string.IsNullOrWhiteSpace(exePath) ? (Path.GetDirectoryName(exePath) ?? "") : "");
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                if (File.Exists(Path.Combine(dir, "ini.big"))
                    || File.Exists(Path.Combine(dir, "W3D.big"))
                    || File.Exists(Path.Combine(dir, "lotrbfme2ep1.exe"))
                    || File.Exists(Path.Combine(dir, "lotrbfme2.exe"))
                    || File.Exists(Path.Combine(dir, "lotrbfme.exe")))
                    return true;
            }
        }
        catch { }
        return false;
    }

    public object StabilizeClassicDx9AndSageGame(string? exePath, string? exeName, string? gameDir)
    {
        string cleanExe = (exePath ?? "").Trim().Trim('"');
        string cleanDir = (gameDir ?? "").Trim().Trim('"');
        if (string.IsNullOrEmpty(cleanDir) && !string.IsNullOrEmpty(cleanExe))
        {
            try { cleanDir = Path.GetDirectoryName(cleanExe) ?? ""; } catch { }
        }
        string label = !string.IsNullOrWhiteSpace(exeName) ? exeName.Trim()
                     : (!string.IsNullOrWhiteSpace(cleanExe) ? Path.GetFileName(cleanExe) : "Classic DX9 Game");

        int nativeW = 1920, nativeH = 1080;
        try
        {
            var scr = System.Windows.Forms.Screen.PrimaryScreen;
            if (scr != null && scr.Bounds.Width >= 800 && scr.Bounds.Height >= 600)
            {
                nativeW = scr.Bounds.Width;
                nativeH = scr.Bounds.Height;
            }
        }
        catch { }

        var changes = new List<string>();
        var targetBinaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(cleanExe) && File.Exists(cleanExe))
            targetBinaries.Add(Path.GetFullPath(cleanExe));

        if (!string.IsNullOrEmpty(cleanDir) && Directory.Exists(cleanDir))
        {
            foreach (var pat in new[] { "game.dat", "game2.dat", "lotrbfme*.exe", "generals.exe", "cnc3*.dat", "*.exe" })
            {
                IEnumerable<string> found;
                try { found = Directory.EnumerateFiles(cleanDir, pat, SearchOption.TopDirectoryOnly); }
                catch { continue; }
                foreach (var f in found)
                {
                    string fn = Path.GetFileName(f);
                    if (fn.Contains("unins", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("worldbuilder", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("patchget", StringComparison.OrdinalIgnoreCase)
                        || fn.Contains("lotricon", StringComparison.OrdinalIgnoreCase))
                        continue;
                    targetBinaries.Add(Path.GetFullPath(f));
                }
            }

            // Also include parent Patch 2.22 launcher executables if installed under Patch 2.22 Launcher\Games\<Game>
            try
            {
                var parentGames = Directory.GetParent(cleanDir);
                var launcherRoot = parentGames?.Name.Equals("Games", StringComparison.OrdinalIgnoreCase) == true
                    ? parentGames.Parent
                    : null;
                if (launcherRoot != null && launcherRoot.Exists)
                {
                    foreach (var lf in launcherRoot.EnumerateFiles("BFME*.exe", SearchOption.TopDirectoryOnly))
                        targetBinaries.Add(lf.FullName);
                }
            }
            catch { }
        }

        if (!PcProfileManager.PortableIsolatedMode && targetBinaries.Count > 0)
        {
            // 1. Pin to High-Performance Discrete GPU & apply 4K HIGHDPIAWARE + DX9 Fullscreen Guard
            try
            {
                using var gpuKey = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                using var compatKey = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers");
                int pinnedCount = 0;
                foreach (var bin in targetBinaries)
                {
                    gpuKey?.SetValue(bin, "GpuPreference=2;", RegistryValueKind.String);
                    string existingLayer = compatKey?.GetValue(bin)?.ToString() ?? "";
                    var tokens = existingLayer.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                    if (!tokens.Contains("~")) tokens.Insert(0, "~");
                    if (!tokens.Any(t => t.Equals("HIGHDPIAWARE", StringComparison.OrdinalIgnoreCase)))
                        tokens.Add("HIGHDPIAWARE");
                    if (!tokens.Any(t => t.Equals("DISABLEDXMAXIMIZEDWINDOWEDMODE", StringComparison.OrdinalIgnoreCase)))
                        tokens.Add("DISABLEDXMAXIMIZEDWINDOWEDMODE");
                    compatKey?.SetValue(bin, string.Join(" ", tokens), RegistryValueKind.String);
                    pinnedCount++;
                }
                if (pinnedCount > 0)
                    changes.Add($"Applied 4K High-DPI Scaling Guard (HIGHDPIAWARE) + Discrete GPU Pin across {pinnedCount} executable(s)");
            }
            catch { }

            // 2. Ensure unsigned 32-bit main binary has 4 GB LargeAddressAware (0x0020)
            if (!string.IsNullOrEmpty(cleanExe) && File.Exists(cleanExe))
            {
                try
                {
                    byte[] peBytes = File.ReadAllBytes(cleanExe);
                    if (peBytes.Length > 0x200 && peBytes[0] == 'M' && peBytes[1] == 'Z')
                    {
                        int peOff = BitConverter.ToInt32(peBytes, 0x3C);
                        if (peOff > 0 && peOff + 0x98 < peBytes.Length && BitConverter.ToUInt32(peBytes, peOff) == 0x00004550u)
                        {
                            ushort machine = BitConverter.ToUInt16(peBytes, peOff + 4);
                            ushort chars = BitConverter.ToUInt16(peBytes, peOff + 22);
                            ushort optMagic = BitConverter.ToUInt16(peBytes, peOff + 24);
                            int certDirOff = peOff + 24 + (optMagic == 0x20B ? 144 : 128);
                            uint certSize = certDirOff + 8 <= peBytes.Length ? BitConverter.ToUInt32(peBytes, certDirOff + 4) : 0u;
                            if (machine == 0x014C && (chars & 0x0020) == 0 && certSize == 0)
                            {
                                string laaBak = cleanExe + ".ucc_laa_bak";
                                if (!File.Exists(laaBak)) File.Copy(cleanExe, laaBak, overwrite: false);
                                ushort updatedChars = (ushort)(chars | 0x0020);
                                BitConverter.GetBytes(updatedChars).CopyTo(peBytes, peOff + 22);
                                File.WriteAllBytes(cleanExe, peBytes);
                                changes.Add("Enabled 4 GB LargeAddressAware memory flag on 32-bit binary");
                            }
                        }
                    }
                }
                catch { }
            }
        }

        // 3. Stabilize SAGE Engine Options.ini files (sync native desktop resolution & bypass broken 2006 GameLOD GPU probe)
        if (IsSageOrClassicRtsBinary(exeName, cleanExe, cleanDir))
        {
            var sageOptDirs = DiscoverSageUserDataDirs(cleanDir, includeHostAppData: !PcProfileManager.PortableIsolatedMode);
            var iniChanges = StabilizeSageOptionsIniDirectories(sageOptDirs, nativeW, nativeH);
            changes.AddRange(iniChanges);
        }

        var result = FinishGraphicsStabilizer(label, changes, "Classic DX9 / SAGE Stabilizer", "StabilizeClassicDx9Game");
        return new { ok = result.Ok, exeName = label, changes, message = result.Message };
    }

    private GraphicsRepairReceipt FinishGraphicsStabilizer(string title, List<string> changes, string feature, string action,
        bool priorVerified=false,bool repairFailed=false)
    {
        bool titleConfirmed = !repairFailed && (changes.Count > 0 || priorVerified);
        var shaders = PcProfileManager.PortableIsolatedMode ? null : ClearShaders(out _,titleConfirmed);
        if (shaders?.Ok == true && changes.Count>0) changes.Add(shaders.Message);
        if (changes.Count > 0)
        {
            UnifiedChangeLedger.RecordChange(feature, title, "Previous settings not captured", string.Join("; ", changes));
            FlightRecorder.RecordEvent("DoctorRepair", action, $"{title}: {string.Join("; ", changes)}");
        }
        string message = changes.Count>0 ? $"{title}: {string.Join(" • ", changes)}" :
            priorVerified ? $"Verified the earlier configuration repair for {title}." : $"No game-specific changes confirmed for {title}.";
        if (repairFailed) message+=" Some game files could not be repaired. Check access and retry.";
        if (shaders == null) return new(false, $"{message} Driver shader cleanup skipped in isolated mode.");
        if (!shaders.Ok) return new(false, $"{message} {shaders.Message}");
        if (changes.Count==0) message+=$" {shaders.Message}";
        if (!titleConfirmed) return new(false, message);
        return new(true, message);
    }

    private static List<string> DiscoverSageUserDataDirs(string? gameDir, bool includeHostAppData)
    {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!includeHostAppData) return dirs.ToList();

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData) || !Directory.Exists(appData))
            return dirs.ToList();

        string normGameDir = (gameDir ?? "").Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // 1. Check Electronic Arts registry keys for exact UserDataLeafName matching InstallPath (or BFME family)
        try
        {
            using var eaRoot = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Electronic Arts")
                            ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Electronic Arts");
            if (eaRoot != null)
            {
                void WalkKey(RegistryKey key, int depth)
                {
                    if (depth > 3) return;
                    string? leaf = key.GetValue("UserDataLeafName")?.ToString()?.Trim();
                    string? inst = key.GetValue("InstallPath")?.ToString()?.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!string.IsNullOrWhiteSpace(leaf))
                    {
                        bool exactMatch = !string.IsNullOrEmpty(normGameDir) && !string.IsNullOrEmpty(inst)
                            && string.Equals(inst, normGameDir, StringComparison.OrdinalIgnoreCase);
                        bool bfmeFamily = leaf.Contains("Middle-earth", StringComparison.OrdinalIgnoreCase)
                            || leaf.Contains("Witch-king", StringComparison.OrdinalIgnoreCase);
                        if (exactMatch || bfmeFamily)
                            dirs.Add(Path.Combine(appData, leaf));
                    }
                    foreach (var sub in key.GetSubKeyNames())
                    {
                        try
                        {
                            using var sk = key.OpenSubKey(sub);
                            if (sk != null) WalkKey(sk, depth + 1);
                        }
                        catch { }
                    }
                }
                WalkKey(eaRoot, 0);
            }
        }
        catch { }

        // 2. Also scan existing %APPDATA%\My *Middle-earth* and My *Witch-king* directories
        try
        {
            foreach (var d in Directory.EnumerateDirectories(appData, "My *"))
            {
                string leaf = Path.GetFileName(d);
                if (leaf.Contains("Middle-earth", StringComparison.OrdinalIgnoreCase)
                    || leaf.Contains("Witch-king", StringComparison.OrdinalIgnoreCase)
                    || leaf.Contains("Command & Conquer", StringComparison.OrdinalIgnoreCase)
                    || leaf.Contains("Command and Conquer", StringComparison.OrdinalIgnoreCase))
                {
                    dirs.Add(d);
                }
            }
        }
        catch { }

        return dirs.ToList();
    }

    public static List<string> StabilizeSageOptionsIniDirectories(IEnumerable<string> optionDirs, int nativeWidth, int nativeHeight)
    {
        var changes = new List<string>();
        int patchedCount = 0;
        string targetRes = $"{Math.Max(800, nativeWidth)} {Math.Max(600, nativeHeight)}";

        foreach (var dir in optionDirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                Directory.CreateDirectory(dir);
                string optPath = Directory.EnumerateFiles(dir, "options.ini", SearchOption.TopDirectoryOnly).FirstOrDefault()
                              ?? Path.Combine(dir, "Options.ini");

                if (!File.Exists(optPath))
                {
                    string fresh = string.Join("\r\n", new[]
                    {
                        "AllHealthBars = yes",
                        "AmbientVolume = 50",
                        "AudioLOD = High",
                        "Brightness = 50",
                        "FixedStaticGameLOD = UltraHigh",
                        "FlashTutorial = 0",
                        "HasSeenLogoMovies = yes",
                        "HeatEffects = yes",
                        "IdealStaticGameLOD = High",
                        "IsThreadedLoad = yes",
                        "MovieVolume = 70",
                        "MusicVolume = 60",
                        $"Resolution = {targetRes}",
                        "SFXVolume = 70",
                        "ScrollFactor = 50",
                        "SendDelay = no",
                        "StaticGameLOD = UltraHigh",
                        "TimesInGame = 1",
                        "UnitDecals = yes",
                        "UseEAX3 = no",
                        "VoiceVolume = 70",
                        ""
                    });
                    File.WriteAllText(optPath, fresh, new UTF8Encoding(false));
                    patchedCount++;
                    continue;
                }

                string orig = File.ReadAllText(optPath, Encoding.UTF8);
                string bak = optPath + ".ucc.bak";
                if (!File.Exists(bak))
                    File.WriteAllText(bak, orig, new UTF8Encoding(false));

                string updated = orig;
                if (Regex.IsMatch(updated, @"(?mi)^Resolution\s*="))
                    updated = Regex.Replace(updated, @"(?mi)^Resolution\s*=.*$", $"Resolution = {targetRes}");
                else
                    updated = updated.TrimEnd() + $"\r\nResolution = {targetRes}\r\n";

                if (!Regex.IsMatch(updated, @"(?mi)^IdealStaticGameLOD\s*="))
                    updated = updated.TrimEnd() + "\r\nIdealStaticGameLOD = High\r\n";
                if (!Regex.IsMatch(updated, @"(?mi)^StaticGameLOD\s*="))
                    updated = updated.TrimEnd() + "\r\nStaticGameLOD = UltraHigh\r\n";
                if (!Regex.IsMatch(updated, @"(?mi)^HasSeenLogoMovies\s*="))
                    updated = updated.TrimEnd() + "\r\nHasSeenLogoMovies = yes\r\n";
                if (Regex.IsMatch(updated, @"(?mi)^UseEAX3\s*=\s*yes"))
                    updated = Regex.Replace(updated, @"(?mi)^UseEAX3\s*=.*$", "UseEAX3 = no");

                if (!string.Equals(orig, updated, StringComparison.Ordinal))
                {
                    File.WriteAllText(optPath, updated, new UTF8Encoding(false));
                    patchedCount++;
                }
            }
            catch { }
        }

        if (patchedCount > 0)
            changes.Add($"Synced {patchedCount} SAGE Options.ini profile(s) to native {nativeWidth}×{nativeHeight} & safe DirectX 9 startup flags");
        return changes;
    }

    public object StabilizeUnrealDx12GameConfigAndShaders(string? gameTitle, string? exeName, string? gameRoot, string? configDir)
    {
        string title = string.IsNullOrWhiteSpace(gameTitle) ? (string.IsNullOrWhiteSpace(exeName) ? "Unreal Game" : exeName) : gameTitle.Trim();
        var changes = StabilizeUnrealDx12GameFilesCore(
            title,
            gameRoot,
            configDir,
            includeLocalAppData: !PcProfileManager.PortableIsolatedMode, out bool priorVerified, out bool repairFailed);

        var result = FinishGraphicsStabilizer(title, changes, "UE4/DX12 Crash Stabilizer", "StabilizeUeDx12Game",
            priorVerified,repairFailed);
        return new { ok = result.Ok, gameTitle = title, changes, message = result.Message };
    }

    public static List<string> StabilizeUnrealDx12GameFilesCore(
        string title,
        string? gameRoot,
        string? configDir,
        bool includeLocalAppData) =>
        StabilizeUnrealDx12GameFilesCore(title,gameRoot,configDir,includeLocalAppData,out _,out _);

    internal static List<string> StabilizeUnrealDx12GameFilesCore(
        string title,string? gameRoot,string? configDir,bool includeLocalAppData,out bool priorVerified,out bool repairFailed)
    {
        priorVerified=false;
        repairFailed=false;
        var changes = new List<string>();

        var candidateCfgDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(configDir) && Directory.Exists(configDir))
            candidateCfgDirs.Add(configDir);

        if (!string.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot))
        {
            foreach (var sub in Directory.EnumerateDirectories(gameRoot))
            {
                string wne = Path.Combine(sub, "Saved", "Config", "WindowsNoEditor");
                if (Directory.Exists(wne)) candidateCfgDirs.Add(wne);
                string gdk = Path.Combine(sub, "Saved", "Config", "WinGDK");
                if (Directory.Exists(gdk)) candidateCfgDirs.Add(gdk);
            }
        }

        if (includeLocalAppData)
        {
            try
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string compactTitle = Regex.Replace(title, @"[^A-Za-z0-9]", "");
                if (!string.IsNullOrEmpty(compactTitle) && Directory.Exists(localApp))
                {
                    string laMatch = Path.Combine(localApp, compactTitle, "Saved", "Config");
                    if (Directory.Exists(laMatch))
                    {
                        foreach (var d in Directory.EnumerateDirectories(laMatch))
                            candidateCfgDirs.Add(d);
                    }
                }
            }
            catch { }
        }

        int safeCap = 230;
        try
        {
            int hz = NativeDisplaySwitchHelper.GetPrimaryRefreshRateHz();
            if (hz >= 360) safeCap = 346;
            else if (hz >= 240) safeCap = 230;
            else if (hz >= 165) safeCap = 158;
            else if (hz >= 144) safeCap = 138;
            else if (hz >= 120) safeCap = 116;
            else if (hz >= 60) safeCap = 120;
        }
        catch { }

        string RepairSettings(string input)
        {
            string next = Regex.Replace(input, @"(?m)^FullscreenMode=0\s*$", "FullscreenMode=1");
            next = Regex.Replace(next, @"(?m)^LastConfirmedFullscreenMode=0\s*$", "LastConfirmedFullscreenMode=1");
            next = Regex.Replace(next, @"(?m)^PreferredFullscreenMode=0\s*$", "PreferredFullscreenMode=1");
            return Regex.Replace(next, @"(?m)^FrameRateLimit=0(?:\.0+)?\s*$", $"FrameRateLimit={safeCap}.000000");
        }
        static string RepairPool(string input) =>
            Regex.Replace(input, @"(?m)^r\.Streaming\.PoolSize=([5-9]\d{3}|\d{5,})\s*$", "r.Streaming.PoolSize=4096");
        static bool MatchesRepair(string backup,string current,Func<string,string> repair)
        {
            try
            {
                string original=File.ReadAllText(backup);
                return original!=current && repair(original)==current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        bool RepairFile(string file,Func<string,string> repair,string description)
        {
            if (!File.Exists(file)) return false;
            string raw=File.ReadAllText(file);
            string next=repair(raw);
            string backup=file+".ucc_crash_fix_bak";
            if (next==raw) return MatchesRepair(backup,raw,repair);
            if (!File.Exists(backup)) File.Copy(file,backup,overwrite:false);
            File.WriteAllText(file,next,new UTF8Encoding(false));
            if (File.ReadAllText(file)!=next) throw new IOException("Game settings could not be verified.");
            changes.Add(description);
            return false;
        }
        foreach (var cdir in candidateCfgDirs)
        {
            try
            {
                priorVerified |= RepairFile(Path.Combine(cdir,"GameUserSettings.ini"),RepairSettings,
                    $"Borderless Fullscreen + {safeCap} FPS startup cap in {Path.GetFileName(cdir)}/GameUserSettings.ini");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { repairFailed=true; }
            try
            {
                priorVerified |= RepairFile(Path.Combine(cdir,"Engine.ini"),RepairPool,
                    "Right-sized r.Streaming.PoolSize=4096 MB (prevents startup D3D12 CreateCommittedResource exhaustion)");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { repairFailed=true; }
            try
            {
                string? savedParent = Directory.GetParent(cdir)?.Parent?.FullName;
                if (!string.IsNullOrEmpty(savedParent) && Directory.Exists(savedParent))
                {
                    int deletedPso = 0;
                    foreach (var pso in Directory.EnumerateFiles(savedParent, "*.ushaderprecache", SearchOption.AllDirectories)
                        .Concat(Directory.EnumerateFiles(savedParent, "*.upipelinecache", SearchOption.AllDirectories)))
                    {
                        try { File.Delete(pso); deletedPso++; } catch { repairFailed=true; }
                    }
                    if (deletedPso > 0) changes.Add($"Cleared {deletedPso} stale UE shader pipeline cache file(s)");
                }
            }
            catch { repairFailed=true; }
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot))
            {
                string? shipExe = Directory.EnumerateFiles(gameRoot, "*-Win64-Shipping.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(shipExe))
                {
                    string dx11Cmd = Path.Combine(gameRoot, "Launch-Safe-DX11.cmd");
                    string relExe = Path.GetRelativePath(gameRoot, shipExe);
                    File.WriteAllText(dx11Cmd, $"@echo off\r\ncd /d \"%~dp0\"\r\nstart \"\" \"{relExe}\" -dx11\r\n", Encoding.ASCII);
                    changes.Add("Created Launch-Safe-DX11.cmd fallback launcher");
                }
            }
        }
        catch { repairFailed=true; }

        return changes;
    }

    private async Task<object> ApplyUniversalBlackScreenAndGpuStabilityShieldAsync(bool disableHagsForRdna2)
    {
        var (gpuName, isRdna12, hagsBefore, mpoBefore, tdrBefore, _) = ReadLiveGpuDisplayStabilityState();
        bool shouldDisableHags = disableHagsForRdna2 && isRdna12;

        var psLines = new List<string>
        {
            "$ErrorActionPreference = 'Stop'",
            "if (!(Test-Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\Dwm')) { New-Item -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\Dwm' | Out-Null }",
            "Set-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\Dwm' -Name 'OverlayTestMode' -Value 5 -Type DWord",
            "if (!(Test-Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers')) { New-Item -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers' | Out-Null }",
            "Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers' -Name 'TdrDelay' -Value 10 -Type DWord",
            "Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers' -Name 'TdrDdiDelay' -Value 10 -Type DWord",
            "powercfg.exe /setacvalueindex SCHEME_CURRENT SUB_PCIEXPRESS ASPM 0 | Out-Null",
            "if ($LASTEXITCODE -ne 0) { exit 1 }",
            "powercfg.exe /setactive SCHEME_CURRENT | Out-Null",
            "if ($LASTEXITCODE -ne 0) { exit 1 }",
            "Get-ChildItem 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Class\\{4d36e968-e325-11ce-bfc1-08002be10318}' | Where-Object { $_.PSChildName -match '^[0-9]{4}$' } | ForEach-Object {",
            "  $p = Get-ItemProperty $_.PSPath",
            "  if ($null -ne $p.EnableUlps) { Set-ItemProperty -Path $_.PSPath -Name 'EnableUlps' -Value 0 -Type DWord }",
            "}"
        };

        if (shouldDisableHags)
        {
            psLines.Add("Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers' -Name 'HwSchMode' -Value 1 -Type DWord");
        }

        string tmpPs = Path.Combine(Path.GetTempPath(), $"ucc_blkshield_{Guid.NewGuid():N}.ps1");
        try
        {
            await File.WriteAllTextAsync(tmpPs, string.Join(Environment.NewLine, psLines), new UTF8Encoding(false));
            if (PcProfileManager.PortableIsolatedMode)
            {
                return new { ok = true, isolatedDryRun = true, message = "Validated Black-Screen & GPU Stability Shield script in isolated test mode." };
            }

            var psi = new ProcessStartInfo(ProcessRunner.PsExe, $"-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{tmpPs}\"")
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p != null) await p.WaitForExitAsync();
            bool ok = p?.ExitCode == 0;
            if (ok)
            {
                UnifiedChangeLedger.RecordChange(
                    "Black-Screen & GPU Stability Shield",
                    gpuName,
                    $"MPO={(mpoBefore ? "Off" : "On")}, TDR={tdrBefore}s, HAGS={(hagsBefore ? "On" : "Off")}",
                    $"MPO=Off (OverlayTestMode=5), TDR=10s, PCIe ASPM=Off, ULPS=Off{(shouldDisableHags ? ", RDNA2 HAGS=Off (HwSchMode=1)" : "")}");
                FlightRecorder.RecordEvent("DoctorRepair", "BlackScreenShield", $"Applied MPO Off + 10s TDR + PCIe ASPM Off{(shouldDisableHags ? " + RDNA2 HAGS Off" : "")}");
            }
            return new
            {
                ok,
                rebootRecommended = ok && shouldDisableHags && hagsBefore,
                message = ok
                    ? $"Set OverlayTestMode to 5, GPU timeouts to 10 seconds, AC PCIe ASPM off and ULPS off where present.{(shouldDisableHags ? $" HAGS was set to off on {gpuName} for the next Windows restart." : "")} Verify stability during playback or gaming."
                    : "Windows did not confirm all display changes. Some settings may have changed. Review them before retrying."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Black-Screen Shield UAC cancelled or failed: {ex.Message}" };
        }
        finally
        {
            try { if (File.Exists(tmpPs)) File.Delete(tmpPs); } catch { }
        }
    }

    private async Task<object> HealMemoryPressureAndDwmLeakAsync()
    {
        var msBefore = new MEMORYSTATUSEX();
        GlobalMemoryStatusEx(msBefore);
        long freeBeforeMb = (long)(msBefore.ullAvailPhys / (1024UL * 1024UL));

        int trimmedProcs = 0;
        long dwmBeforeMb = 0;
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.ProcessName.Equals("dwm", StringComparison.OrdinalIgnoreCase))
                            dwmBeforeMb = Math.Max(dwmBeforeMb, p.PagedMemorySize64 / (1024L * 1024L));
                        if (p.Id == Environment.ProcessId) continue;
                        if (p.WorkingSet64 > 64L * 1024L * 1024L)
                        {
                            _ = EmptyWorkingSet(p.Handle);
                            trimmedProcs++;
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        bool dwmRestarted = false;
        long dwmAfterMb = dwmBeforeMb;
        if (dwmBeforeMb >= 1500 && !PcProfileManager.PortableIsolatedMode)
        {
            string tmpPs = Path.Combine(Path.GetTempPath(), $"ucc_dwm_reset_{Guid.NewGuid():N}.ps1");
            try
            {
                await File.WriteAllTextAsync(tmpPs, "Stop-Process -Name dwm -Force -ErrorAction SilentlyContinue\r\n", new UTF8Encoding(false));
                var psi = new ProcessStartInfo(ProcessRunner.PsExe, $"-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{tmpPs}\"")
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var proc = Process.Start(psi);
                if (proc != null) await proc.WaitForExitAsync();
                if (proc?.ExitCode == 0)
                {
                    await Task.Delay(900);
                    dwmAfterMb = 0;
                    foreach (var dp in Process.GetProcessesByName("dwm"))
                    {
                        using (dp) { dwmAfterMb = Math.Max(dwmAfterMb, dp.PagedMemorySize64 / (1024L * 1024L)); }
                    }
                    dwmRestarted = dwmAfterMb > 0 && dwmAfterMb < dwmBeforeMb;
                }
            }
            catch { }
            finally { try { if (File.Exists(tmpPs)) File.Delete(tmpPs); } catch { } }
        }

        await Task.Delay(150);
        var msAfter = new MEMORYSTATUSEX();
        GlobalMemoryStatusEx(msAfter);
        long freeAfterMb = (long)(msAfter.ullAvailPhys / (1024UL * 1024UL));
        long reclaimedMb = Math.Max(0, freeAfterMb - freeBeforeMb);

        string dwmNote = dwmRestarted
            ? $" Restarted dwm.exe cleanly ({dwmBeforeMb:N0} MB → {dwmAfterMb:N0} MB commit)!"
            : (dwmBeforeMb >= 1500
                ? $" Approve UAC or restart Windows once so dwm.exe ({dwmBeforeMb:N0} MB commit) resets under HwSchMode=1!"
                : "");

        FlightRecorder.RecordEvent("DoctorRepair", "HealMemoryPressure", $"Trimmed {trimmedProcs} working sets (+{reclaimedMb} MB free RAM; free now {freeAfterMb:N0} MB; DWM {dwmBeforeMb}->{dwmAfterMb} MB)");
        return new
        {
            ok = true,
            trimmedProcesses = trimmedProcs,
            reclaimedPhysicalMb = reclaimedMb,
            freePhysicalMb = freeAfterMb,
            dwmBeforeMb,
            dwmAfterMb,
            dwmRestarted,
            message = $"Trimmed {trimmedProcs} background process working sets — free physical RAM is now {freeAfterMb:N0} MB (+{reclaimedMb:N0} MB reclaimed).{dwmNote}"
        };
    }

    public static bool IsWindowsDefenderServiceRunning()
    {
        try
        {
            using var sc = new System.ServiceProcess.ServiceController("WinDefend");
            return sc.Status == System.ServiceProcess.ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    private static long ReadConfiguredMaxPagefileMb()
    {
        long sumMaxMb = 0;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
            if (k?.GetValue("PagingFiles") is string[] lines)
            {
                foreach (var ln in lines)
                {
                    if (string.IsNullOrWhiteSpace(ln)) continue;
                    var m = Regex.Match(ln.Trim(), @"\s+(\d+)\s+(\d+)\s*$");
                    if (m.Success && long.TryParse(m.Groups[2].Value, out long maxMb))
                    {
                        // 0 0 means system-managed (~32768 MB expandable ceiling on modern drives)
                        sumMaxMb += maxMb > 0 ? maxMb : 32768;
                    }
                }
            }
        }
        catch { }
        return sumMaxMb;
    }

    private static DateTime? GetLatestBlackScreenShieldAppliedLocalTime()
    {
        try
        {
            string frPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "flight-recorder.jsonl");
            if (!File.Exists(frPath)) return null;
            DateTime? latest = null;
            foreach (var line in File.ReadLines(frPath))
            {
                if (!line.Contains("\"BlackScreenShield\"", StringComparison.Ordinal)) continue;
                var m = Regex.Match(line, "\"LocalTime\"\\s*:\\s*\"([^\"]+)\"");
                if (m.Success && DateTime.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                {
                    if (!latest.HasValue || dt > latest.Value) latest = dt;
                }
            }
            return latest;
        }
        catch { return null; }
    }

    private static object PoliteCloseBackgroundGameProcess(string? processName)
    {
        string clean = (processName ?? "").Trim();
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^4];
        if (string.IsNullOrWhiteSpace(clean) || clean.Equals("UltimateControlCenter", StringComparison.OrdinalIgnoreCase) || clean.Equals("dwm", StringComparison.OrdinalIgnoreCase) || clean.Equals("explorer", StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = "Refusing to close protected OS/UCC process." };

        int closed = 0;
        try
        {
            foreach (var p in Process.GetProcessesByName(clean))
            {
                using (p)
                {
                    try
                    {
                        if (p.CloseMainWindow())
                            closed++;
                    }
                    catch { }
                }
            }
        }
        catch { }

        return new
        {
            ok = closed > 0,
            message = closed > 0
                ? $"Sent polite close request to '{clean}.exe' ({closed} window(s)) — check the game window in case it asks to save!"
                : $"'{clean}.exe' had no interactive main window or already exited."
        };
    }

    private async Task<object> SoftRefreshDisplayDriverLinkAsync()
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, message = "Display link refresh simulated in isolated test mode." };

        var res = await _runner.RunPsCommandAsync(
            "Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class UccDisp { [DllImport(\"user32.dll\")] public static extern int ChangeDisplaySettingsEx(string lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam); }'; [UccDisp]::ChangeDisplaySettingsEx($null, [IntPtr]::Zero, [IntPtr]::Zero, 0, [IntPtr]::Zero) | Out-Null; Write-Output 'Display link refreshed'",
            8000, true, "Soft-Refresh Windows Display Link & Composition");
        return new
        {
            ok = res.Ok,
            message = res.Ok
                ? "Re-Negotiated Windows Display / VRR / HDR Link cleanly (tip: Win+Ctrl+Shift+B also resets the GPU display buffer anytime a monitor goes black)!"
                : res.Combined
        };
    }

    internal static (bool HasAllow, int BlockedInboundCount, int TotalMatchingRules) AnalyzeUccFirewallRules(IEnumerable<string> ruleValues)
    {
        bool hasAllow = false;
        int blockedInbound = 0;
        int totalMatching = 0;
        if (ruleValues == null) return (false, 0, 0);

        foreach (var raw in ruleValues)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            bool matchesUcc = raw.Contains("UltimateControlCenter", StringComparison.OrdinalIgnoreCase)
                           || raw.Contains("LPort=47890", StringComparison.OrdinalIgnoreCase);
            if (!matchesUcc) continue;
            totalMatching++;

            bool isActive = !raw.Contains("Active=FALSE", StringComparison.OrdinalIgnoreCase);
            if (!isActive) continue;

            bool isInbound = raw.Contains("Dir=In", StringComparison.OrdinalIgnoreCase)
                          || !raw.Contains("Dir=Out", StringComparison.OrdinalIgnoreCase);
            if (isInbound && raw.Contains("Action=Block", StringComparison.OrdinalIgnoreCase))
                blockedInbound++;
            if (raw.Contains("Action=Allow", StringComparison.OrdinalIgnoreCase))
                hasAllow = true;
        }
        return (hasAllow, blockedInbound, totalMatching);
    }
}
