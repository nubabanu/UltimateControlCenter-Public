using System.Diagnostics;
using System.Management;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class BistProbeResult
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Status { get; set; } = "pass"; // pass | auto-healed | warn | fail
    public long DurationMs { get; set; }
    public string Detail { get; set; } = "";
    public string Error { get; set; } = "";
    public string FixAction { get; set; } = "";
    public string FixLabel { get; set; } = "";
}

public sealed class BistReport
{
    public bool Ok { get; set; }
    public string Timestamp { get; set; } = "";
    public long TotalDurationMs { get; set; }
    public int PassedCount { get; set; }
    public int AutoHealedCount { get; set; }
    public int WarnCount { get; set; }
    public int FailedCount { get; set; }
    public int TotalProbes { get; set; }
    public int UnresolvedFaults { get; set; }
    public string Summary { get; set; } = "";
    public List<BistProbeResult> Probes { get; set; } = new();
}

/// <summary>
/// Pillar 6: Built-In Live Hardware &amp; Subsystem Self-Test (BIST) + Zero-Touch Watchdog Auto-Healer
/// + 1-Click Sanitized Friend Debug Bundle Generator.
/// Actively probes WASAPI audio, WinForms GDI overlay, FileSystemWatchers, Global Hotkeys,
/// Display Topology, GPU/PSU Guard, Bundled GOG Emulators, JSON configs, Runtime Fault Bus,
/// and Internal Loopback API Contracts — catching failures before the user ever encounters them!
/// </summary>
public sealed class LiveSubsystemBistService : IDisposable
{
    private static readonly HttpClient LoopbackHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly HashSet<string> CodeLevelBistAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        "internal_api_contract_sweep",
        "json_config_and_storage_integrity"
    };

    public static event Action<BistProbeResult>? OnCodeLevelProbeFailed;

    internal static void NotifyCodeLevelFailuresForTest(IEnumerable<BistProbeResult> probes) =>
        NotifyCodeLevelFailures(probes);

    private static void NotifyCodeLevelFailures(IEnumerable<BistProbeResult> probes)
    {
        var handlers = OnCodeLevelProbeFailed;
        if (handlers == null) return;
        foreach (var probe in probes)
        {
            if (probe != null
                && string.Equals(probe.Status, "fail", StringComparison.OrdinalIgnoreCase)
                && CodeLevelBistAllowlist.Contains(probe.Id ?? ""))
            {
                try { handlers(probe); } catch { }
            }
        }
    }

    private static readonly string[] ContractSweepRoutes =
    {
        "/api/dashboard",
        "/api/diagnostics/faults",
        "/api/achievements/popup-config",
        "/api/audio/state",
        "/api/watchers/status",
        "/api/overlay/status",
        "/api/assistant/status",
        "/api/setup/companions",
        "/api/customization/dashboard",
        "/api/auto-optimizer/status",
        "/api/updates/inventory",
        "/api/multiplayer/dashboard",
        "/api/party/dashboard",
        "/api/games",
        "/api/music/overview",
        "/api/cinema/films",
        "/api/devices/all?rescan=0&includeHidden=0&includeGhosts=0"
    };

    private readonly ProcessRunner _runner;
    private readonly AchievementPopupOverlayService _achPopups;
    private readonly NativeAutomationWatchersService _watchers;
    private readonly HardwareAndTvService _hwTv;
    private readonly GameMetricsOverlayService _overlay;
    private readonly CompanionSetupService _companion;
    private readonly AiAssistantService _ai;

    private SystemCrashAndSelfDoctorService? _doctor;
    private int _loopbackPort;
    private string _sessionToken = "";
    private bool _isHeadless;

    private readonly Lock _lock = new();
    private BistReport? _lastReport;
    private System.Threading.Timer? _watchdogTimer;
    private bool _powerHooked;
    private int _watchdogRunning;
    private volatile bool _disposed;

    public LiveSubsystemBistService(
        ProcessRunner runner,
        AchievementPopupOverlayService achPopups,
        NativeAutomationWatchersService watchers,
        HardwareAndTvService hwTv,
        GameMetricsOverlayService overlay,
        CompanionSetupService companion,
        AiAssistantService ai)
    {
        _runner = runner;
        _achPopups = achPopups;
        _watchers = watchers;
        _hwTv = hwTv;
        _overlay = overlay;
        _companion = companion;
        _ai = ai;
    }

    public void AttachRuntimeContext(SystemCrashAndSelfDoctorService doctor, int loopbackPort, string sessionToken, bool isHeadless)
    {
        _doctor = doctor;
        _loopbackPort = loopbackPort;
        _sessionToken = sessionToken ?? "";
        _isHeadless = isHeadless;
    }

    public void StartAutoWatchdog(bool disabled)
    {
        if (disabled || _disposed) return;

        // Silent startup BIST after 12s (after background pre-warming settles), then every 10 minutes while idle
        _watchdogTimer = new System.Threading.Timer(
            _ => _ = RunWatchdogCycleAsync("Scheduled"),
            null,
            TimeSpan.FromSeconds(12),
            TimeSpan.FromMinutes(10));

        if (!_powerHooked)
        {
            _powerHooked = true;
            try
            {
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
            }
            catch (Exception ex)
            {
                SubsystemFaultBus.Record("Watchdog", "PowerModeHook", ex, "warn", "Could not subscribe to Windows sleep/resume events.");
            }
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && !_disposed)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(3500); // Wait for USB/Audio/Display drivers to finish waking up
                await RunWatchdogCycleAsync("ResumeFromSleep");
            });
        }
    }

    private async Task RunWatchdogCycleAsync(string trigger)
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _watchdogRunning, 1, 0) != 0) return;
        try
        {
            // Zero interference while a game is actively running fullscreen
            if (trigger == "Scheduled" && _overlay.GetLiveSnapshot().IsGameActive)
                return;

            var rep = await RunFullSelfTestAsync(includeApiSweep: false, includeHiddenGdiCheck: false, autoHeal: true);
            if (rep.FailedCount > 0 || rep.AutoHealedCount > 0)
            {
                _runner.Log("Self-Test BIST",
                    $"[{trigger}] {rep.PassedCount}/{rep.TotalProbes} pass, {rep.AutoHealedCount} auto-healed, {rep.FailedCount} failed ({rep.TotalDurationMs} ms)",
                    rep.Summary,
                    rep.FailedCount > 0);
                _doctor?.InvalidateCache();
            }
        }
        catch (Exception ex)
        {
            SubsystemFaultBus.Record("Self-Test BIST", $"WatchdogCycle({trigger})", ex, "warn");
        }
        finally
        {
            Interlocked.Exchange(ref _watchdogRunning, 0);
        }
    }

    public BistReport? GetLastReportSnapshot()
    {
        lock (_lock) return _lastReport;
    }

    public async Task<BistReport> RunFullSelfTestAsync(bool includeApiSweep = true, bool includeHiddenGdiCheck = true, bool autoHeal = true, string? singleProbeId = null)
    {
        var totalSw = Stopwatch.StartNew();
        var probes = new List<BistProbeResult>();
        string filterId = (singleProbeId ?? "").Trim();
        bool Want(string id) => string.IsNullOrEmpty(filterId) || filterId.Equals(id, StringComparison.OrdinalIgnoreCase);

        // 1. Live WASAPI Render & Trophy Chime Pipeline (15 ms zero-amplitude silence on native MixFormat)
        if (Want("audio_wasapi_chime"))
        probes.Add(RunProbe("audio_wasapi_chime", "WASAPI Render & Trophy Chime Pipeline", "Audio", () =>
        {
            var r = AchievementPopupOverlayService.RunSilentWasapiSelfTest();
            if (r.Ok)
            {
                SubsystemFaultBus.ResolveBySubsystem("Audio & Chime", null, "Verified healthy by live WASAPI MixFormat BIST.");
                return ("pass", r.Detail, "", "", "");
            }
            SubsystemFaultBus.RecordMessage("Audio & Chime", "BistWasapiProbe", r.Error, "critical",
                "Default Windows audio output rejected WASAPI Shared MixFormat stream.", "auto_heal_eq_apo");
            return ("fail", r.Detail, r.Error, "auto_heal_eq_apo", "1-Click Heal Audio & Equalizer APO");
        }));

        // 2. WinForms Click-Through Trophy Overlay & GDI Handle Leak Check
        if (Want("overlay_winforms_gdi") && (includeHiddenGdiCheck || !string.IsNullOrEmpty(filterId)))
        {
            probes.Add(RunProbe("overlay_winforms_gdi", "Click-Through Trophy Overlay & GDI Hygiene", "UI / Overlay", () =>
            {
                var r = _achPopups.RunHiddenOverlayGdiSelfTest();
                if (r.Ok)
                {
                    SubsystemFaultBus.ResolveBySubsystem("Trophy Overlay", null, "Verified clean STA overlay + GDI disposal.");
                    return ("pass", r.Detail, "", "", "");
                }
                SubsystemFaultBus.RecordMessage("Trophy Overlay", "BistGdiProbe", r.Error, "warn",
                    "WinForms overlay handle probe reported a warning or GDI leak.", "self_heal_app_caches");
                return ("fail", r.Detail, r.Error, "self_heal_app_caches", "Self-Heal App Caches");
            }));
        }

        // 3. Achievement FileSystemWatcher Live Round-Trip + Auto-Heal
        if (Want("achievement_watchers_roundtrip"))
        probes.Add(RunProbe("achievement_watchers_roundtrip", "Achievement Watchers Live Round-Trip", "Achievements", () =>
        {
            var r = _achPopups.RunWatcherRoundTripSelfTest();
            if (r.Ok)
            {
                if (r.AutoHealed)
                    SubsystemFaultBus.RecordAutoHeal("Achievement Watchers", "ForceRefreshWatchers", r.Detail);
                SubsystemFaultBus.ResolveBySubsystem("Achievement Watchers", null, "Verified live FileSystemWatcher delivery.");
                return (r.AutoHealed ? "auto-healed" : "pass", r.Detail, "", "", "");
            }
            SubsystemFaultBus.RecordMessage("Achievement Watchers", "BistWatcherProbe", r.Error, "warn",
                "Windows FileSystemWatcher did not deliver a synthetic unlock event within 600 ms.", "heal_watchers");
            return ("fail", r.Detail, r.Error, "heal_watchers", "1-Click Re-Attach All Watchers");
        }));

        // 4. Global Hotkeys & Media Hook Registration Check (+ Auto-Heal Re-Register)
        if (Want("global_hotkeys_and_media"))
        probes.Add(await RunProbeAsync("global_hotkeys_and_media", "Global Hotkeys & Keyboard Media Hook", "Input & Hotkeys", async () =>
        {
            var diag = _watchers.GetShortcutRuntimeDiagnostics();
            if (diag.IsHeadless)
                return ("pass", "Headless server mode — Win32 global hotkeys activate automatically in Desktop Session.", "", "", "");

            var enabled = diag.Statuses.Where(s => s.Enabled).ToList();
            var failed = enabled.Where(s => !s.Registered).ToList();
            if (failed.Count > 0 && autoHeal)
            {
                var re = await _watchers.ForceReRegisterHotkeysAsync();
                if (re.Ok)
                {
                    string healMsg = $"Auto-healed global hotkeys — {re.RegisteredCount}/{enabled.Count} enabled shortcut(s) registered live.";
                    SubsystemFaultBus.RecordAutoHeal("Global Hotkeys", "ForceReRegisterHotkeys", healMsg);
                    SubsystemFaultBus.ResolveBySubsystem("Global Hotkeys", null, healMsg);
                    return ("auto-healed", healMsg, "", "", "");
                }
                failed = re.Statuses.Where(s => s.Enabled && !s.Registered).ToList();
            }

            if (failed.Count == 0)
            {
                SubsystemFaultBus.ResolveBySubsystem("Global Hotkeys", null, "All enabled global hotkeys registered cleanly.");
                return ("pass", $"{enabled.Count}/{enabled.Count} enabled global shortcut(s) registered live (watcher loop alive={diag.LoopAlive}).", "", "", "");
            }

            string names = string.Join(", ", failed.Select(f => $"{f.Hotkey} ({f.Label}, err={f.ErrorCode})"));
            return ("warn", $"{enabled.Count - failed.Count}/{enabled.Count} registered; conflict on: {names}",
                $"Another app holds hotkey(s): {names}", "reregister_hotkeys", "Retry Register Global Hotkeys");
        }));

        // 5. Display Topology & Primary Screen Check
        if (Want("display_topology_and_hdr"))
        probes.Add(RunProbe("display_topology_and_hdr", "Display Topology & Monitor Geometry", "Display", () =>
        {
            var screens = Screen.AllScreens;
            if (screens == null || screens.Length == 0)
                return ("fail", "", "Windows reported 0 active display outputs.", "open_tab_devices", "Inspect Displays & Devices");
            var pri = Screen.PrimaryScreen ?? screens[0];
            string desc = $"{screens.Length} active display(s) • Primary {pri.Bounds.Width}×{pri.Bounds.Height} ({pri.DeviceName})";
            return ("pass", desc, "", "", "");
        }));

        // 6. GPU Profile & AI Batch/Power Policy Verification
        if (Want("gpu_telemetry_and_psu_guard"))
        probes.Add(RunProbe("gpu_telemetry_and_psu_guard", "GPU Profile & Local AI Batch Policy", "Hardware & AI", () =>
        {
            string gpuProf = _hwTv.GetCurrentGpuProfile() ?? "Unknown";
            var ovSnap = _overlay.GetLiveSnapshot();
            bool psuThrottleOn = false;
            try
            {
                string routerPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "ai-hybrid-router.json");
                if (File.Exists(routerPath))
                {
                    using var rDoc = JsonDocument.Parse(File.ReadAllText(routerPath));
                    if (rDoc.RootElement.TryGetProperty("autoPsuGuardMicroBatchThrottle", out var mb) && mb.ValueKind == JsonValueKind.True)
                        psuThrottleOn = true;
                }
            }
            catch { }
            string gameState = ovSnap.IsGameActive ? $"In-Game ({ovSnap.ActiveExe})" : "Desktop Idle";
            string batchNote = psuThrottleOn
                ? "PSU Transient Micro-Batch Guard active (-b 256 -ub 64)."
                : "Max Performance Uncapped AI Batch active (-b 2048 -ub 512, PSU Guard OFF).";
            return ("pass", $"GPU Profile: {gpuProf} • State: {gameState} • {batchNote}", "", "", "");
        }));

        // 7. Bundled Offline GOG Emulator DLLs (PE x64/x86 Verification) & Optimized DB
        if (Want("gog_emu_and_companions"))
        probes.Add(RunProbe("gog_emu_and_companions", "Bundled Offline Emulators & Game DB Integrity", "Compatibility", () =>
        {
            string? dll64 = AchievementsAndJournalService.FindNemirtingasGalaxyEmuDll(true);
            string? dll32 = AchievementsAndJournalService.FindNemirtingasGalaxyEmuDll(false);
            bool pe64 = !string.IsNullOrEmpty(dll64) && VerifyPeMachine(dll64, 0x8664);
            bool pe32 = !string.IsNullOrEmpty(dll32) && VerifyPeMachine(dll32, 0x014C);

            string dbPath = Path.Combine(AppContext.BaseDirectory, "Data", "optimized-settings-db.json");
            if (!File.Exists(dbPath))
                dbPath = Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\src\Data\optimized-settings-db.json");
            bool dbOk = File.Exists(dbPath) && new FileInfo(dbPath).Length > 1000;

            if (pe64 && pe32 && dbOk)
                return ("pass", "NemirtingasGalaxyEmu x64 (AMD64) + x86 (i386) PE headers verified • optimized-settings-db.json intact.", "", "", "");

            var missing = new List<string>();
            if (!pe64) missing.Add("x64 Galaxy64.dll");
            if (!pe32) missing.Add("x86 Galaxy.dll");
            if (!dbOk) missing.Add("optimized-settings-db.json");
            return ("warn", $"Missing or invalid portable asset(s): {string.Join(", ", missing)}",
                string.Join(", ", missing), "self_heal_app_caches", "Verify Portable Assets");
        }));

        // 8. App JSON Config & Writable Storage Integrity (+ Non-Destructive .prev Auto-Heal)
        if (Want("json_config_and_storage_integrity"))
        probes.Add(RunProbe("json_config_and_storage_integrity", "JSON Config & Storage Integrity", "App Storage", () =>
        {
            string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
            var (okFiles, restored, quarantined, unhealed) = AtomicJsonStore.InspectAndHealDirectory(ccDir, autoHeal);
            if (restored.Count == 0 && quarantined.Count == 0 && unhealed.Count == 0)
                return ("pass", $"All {okFiles} JSON config/state file(s) parsed cleanly with 0 corruption (shared-read & .prev protected).", "", "", "");
            if (autoHeal && unhealed.Count == 0)
            {
                var notes = new List<string>();
                if (restored.Count > 0) notes.Add($"auto-restored {restored.Count} file(s) from verified .prev backup ({string.Join(", ", restored)})");
                if (quarantined.Count > 0) notes.Add($"quarantined {quarantined.Count} unrecoverable file(s) ({string.Join(", ", quarantined)})");
                return ("auto-healed", $"Healed JSON storage: {string.Join("; ", notes)}.", "", "", "");
            }
            return ("fail", "", $"Corrupted JSON file(s): {string.Join(", ", unhealed)}", "self_heal_app_caches", "1-Click Restore / Repair JSON Configs");
        }));

        // 9. Optional Full Internal Read-Only API Contract Sweep (runs in parallel on 1-click Full BIST & Verify-Release!)
        if (Want("internal_api_contract_sweep") && (includeApiSweep || !string.IsNullOrEmpty(filterId)) && _loopbackPort > 0 && !string.IsNullOrEmpty(_sessionToken))
        {
            probes.Add(await RunProbeAsync("internal_api_contract_sweep", "Internal API Contract Sweep (17 Core Routes)", "Backend API", async () =>
            {
                int faultsBefore = SubsystemFaultBus.GetUnresolvedCount();
                var tasks = ContractSweepRoutes.Select(async route =>
                {
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_loopbackPort}{route}");
                        req.Headers.Add("X-UCC-Token", _sessionToken);
                        using var resp = await LoopbackHttp.SendAsync(req);
                        string body = await resp.Content.ReadAsStringAsync();
                        if (!resp.IsSuccessStatusCode)
                            return (Ok: false, Err: $"{route} (HTTP {(int)resp.StatusCode})");
                        using var _ = JsonDocument.Parse(body);
                        return (Ok: true, Err: "");
                    }
                    catch (Exception ex)
                    {
                        return (Ok: false, Err: $"{route} ({ex.GetType().Name})");
                    }
                });
                var results = await Task.WhenAll(tasks);
                int passed = results.Count(r => r.Ok);
                var failedRoutes = results.Where(r => !r.Ok).Select(r => r.Err).ToList();

                int newFaults = Math.Max(0, SubsystemFaultBus.GetUnresolvedCount() - faultsBefore);
                if (failedRoutes.Count == 0 && newFaults == 0)
                    return ("pass", $"{passed}/{ContractSweepRoutes.Length} core API endpoints returned HTTP 200 valid JSON with 0 background faults.", "", "", "");

                string err = failedRoutes.Count > 0
                    ? $"Failed routes: {string.Join(", ", failedRoutes)}"
                    : $"API sweep triggered {newFaults} background fault(s) in Fault Bus.";
                return ("fail", $"{passed}/{ContractSweepRoutes.Length} routes OK", err, "self_heal_app_caches", "Self-Heal & Clear Caches");
            }));
        }

        // 10. Runtime Fault Bus Audit (Zero Unresolved Background Exceptions)
        if (Want("runtime_fault_bus_audit"))
        probes.Add(RunProbe("runtime_fault_bus_audit", "Runtime Fault Bus & Background Exception Trap", "Runtime Safety", () =>
        {
            var unresolved = SubsystemFaultBus.GetUnresolvedSnapshot();
            if (unresolved.Count == 0)
                return ("pass", "Global exception traps active • 0 unresolved background faults recorded.", "", "", "");

            int crit = unresolved.Count(f => f.Severity == "critical");
            var top = unresolved[0];
            string detail = $"{unresolved.Count} unresolved fault(s) (latest: [{top.Subsystem}] {top.Operation} — {top.Message})";
            return (crit > 0 ? "fail" : "warn", detail, top.Message,
                string.IsNullOrEmpty(top.AutoFixAction) ? "clear_fault_bus" : top.AutoFixAction,
                string.IsNullOrEmpty(top.AutoFixAction) ? "Acknowledge & Clear Faults" : "Run Suggested Auto-Repair");
        }));

        totalSw.Stop();
        int passCount = probes.Count(p => p.Status == "pass");
        int healCount = probes.Count(p => p.Status == "auto-healed");
        int warnCount = probes.Count(p => p.Status == "warn");
        int failCount = probes.Count(p => p.Status == "fail");
        int unresolvedNow = SubsystemFaultBus.GetUnresolvedCount();

        string summary = failCount > 0
            ? $"{failCount} subsystem probe(s) failed — inspect exact root cause & click Auto-Repair below."
            : (warnCount > 0
                ? $"{passCount + healCount}/{probes.Count} probes healthy, {warnCount} warning(s) noted."
                : $"All {probes.Count}/{probes.Count} live hardware & software probes passed ({healCount} auto-healed, 0 faults) in {totalSw.ElapsedMilliseconds} ms!");

        var report = new BistReport
        {
            Ok = failCount == 0,
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            TotalDurationMs = totalSw.ElapsedMilliseconds,
            PassedCount = passCount,
            AutoHealedCount = healCount,
            WarnCount = warnCount,
            FailedCount = failCount,
            TotalProbes = probes.Count,
            UnresolvedFaults = unresolvedNow,
            Summary = summary,
            Probes = probes
        };

        if (string.IsNullOrEmpty(filterId))
            lock (_lock) _lastReport = report;
        NotifyCodeLevelFailures(probes);
        return report;
    }

    public async Task<object> BuildSanitizedDebugBundleAsync()
    {
        var bist = await RunFullSelfTestAsync(includeApiSweep: true, includeHiddenGdiCheck: !_isHeadless, autoHeal: false);
        var sanitizedProbes = bist.Probes.Select(p => new
        {
            p.Id,
            p.Name,
            p.Category,
            p.Status,
            p.DurationMs,
            detail = SubsystemFaultBus.SanitizeText(p.Detail),
            error = SubsystemFaultBus.SanitizeText(p.Error)
        }).ToList();

        string osDesc = Environment.OSVersion.VersionString;
        int cpuCores = Environment.ProcessorCount;
        string gpuSummary = ReadSanitizedGpuSummary();

        using var curProc = Process.GetCurrentProcess();
        double ramMb = Math.Round(curProc.WorkingSet64 / 1048576.0, 1);
        int handleCount = curProc.HandleCount;

        return new
        {
            ok = true,
            bundleSchema = "ucc-debug-bundle-v1",
            appVersion = SentryTelemetryAndUpdaterService.GetCurrentAppVersion(),
            generatedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            sanitized = true,
            privacyNote = "All Windows usernames, PC names, user profile paths, and local API tokens have been stripped automatically.",
            environment = new
            {
                os = osDesc,
                cpuLogicalCores = cpuCores,
                gpus = gpuSummary,
                processWorkingSetMb = ramMb,
                processHandleCount = handleCount,
                is64Bit = Environment.Is64BitProcess,
                activeDisplays = Screen.AllScreens.Select(s => $"{s.Bounds.Width}x{s.Bounds.Height}{(s.Primary ? " (Primary)" : "")}").ToList()
            },
            liveSelfTest = new
            {
                bist.Ok,
                bist.Timestamp,
                bist.TotalDurationMs,
                bist.PassedCount,
                bist.AutoHealedCount,
                bist.WarnCount,
                bist.FailedCount,
                bist.TotalProbes,
                summary = SubsystemFaultBus.SanitizeText(bist.Summary),
                probes = sanitizedProbes
            },
            runtimeFaultBus = SubsystemFaultBus.GetSnapshot(includeResolved: true, sanitize: true),
            recentFlightEvents = FlightRecorder.GetRecentEvents(25, sanitize: true),
            recentChanges = UnifiedChangeLedger.GetEntries(25, sanitize: true),
            doctorSummary = _doctor?.GetSanitizedSummaryForBundle()
        };
    }

    private static string ReadSanitizedGpuSummary()
    {
        try
        {
            var gpus = new List<string>();
            using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController");
            using var results = searcher.Get();
            foreach (ManagementObject mo in results)
            {
                using (mo)
                {
                    string name = mo["Name"]?.ToString()?.Trim() ?? "";
                    string drv = mo["DriverVersion"]?.ToString()?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(name))
                        gpus.Add(string.IsNullOrEmpty(drv) ? name : $"{name} (Driver {drv})");
                }
            }
            return gpus.Count > 0 ? string.Join(" | ", gpus) : "Unknown GPU";
        }
        catch
        {
            return "Unknown GPU";
        }
    }

    private static bool VerifyPeMachine(string path, ushort expectedMachine)
    {
        try
        {
            using var fs = File.OpenRead(path);
            if (fs.Length < 128) return false;
            using var br = new BinaryReader(fs);
            if (br.ReadUInt16() != 0x5A4D) return false; // MZ
            fs.Seek(0x3C, SeekOrigin.Begin);
            int peOff = br.ReadInt32();
            if (peOff <= 0 || peOff + 6 > fs.Length) return false;
            fs.Seek(peOff, SeekOrigin.Begin);
            if (br.ReadUInt32() != 0x00004550) return false; // PE\0\0
            ushort machine = br.ReadUInt16();
            return machine == expectedMachine;
        }
        catch { return false; }
    }

    private static BistProbeResult RunProbe(
        string id,
        string name,
        string category,
        Func<(string Status, string Detail, string Error, string FixAction, string FixLabel)> fn)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var r = fn();
            sw.Stop();
            return new BistProbeResult
            {
                Id = id, Name = name, Category = category, Status = r.Status,
                DurationMs = sw.ElapsedMilliseconds, Detail = r.Detail, Error = r.Error,
                FixAction = r.FixAction, FixLabel = r.FixLabel
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            SubsystemFaultBus.Record("Self-Test BIST", id, ex, "warn");
            return new BistProbeResult
            {
                Id = id, Name = name, Category = category, Status = "fail",
                DurationMs = sw.ElapsedMilliseconds, Error = $"{ex.GetType().Name}: {ex.Message}",
                FixAction = "self_heal_app_caches", FixLabel = "Self-Heal & Retry"
            };
        }
    }

    private static async Task<BistProbeResult> RunProbeAsync(
        string id,
        string name,
        string category,
        Func<Task<(string Status, string Detail, string Error, string FixAction, string FixLabel)>> fn)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var r = await fn();
            sw.Stop();
            return new BistProbeResult
            {
                Id = id, Name = name, Category = category, Status = r.Status,
                DurationMs = sw.ElapsedMilliseconds, Detail = r.Detail, Error = r.Error,
                FixAction = r.FixAction, FixLabel = r.FixLabel
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            SubsystemFaultBus.Record("Self-Test BIST", id, ex, "warn");
            return new BistProbeResult
            {
                Id = id, Name = name, Category = category, Status = "fail",
                DurationMs = sw.ElapsedMilliseconds, Error = $"{ex.GetType().Name}: {ex.Message}",
                FixAction = "self_heal_app_caches", FixLabel = "Self-Heal & Retry"
            };
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _watchdogTimer?.Dispose(); _watchdogTimer = null; } catch { }
        if (_powerHooked)
        {
            _powerHooked = false;
            try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        }
    }
}
