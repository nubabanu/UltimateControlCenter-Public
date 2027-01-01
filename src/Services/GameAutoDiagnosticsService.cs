using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class FixMetricsSnapshot
{
    public string Date { get; set; } = "";
    public double AvgFps { get; set; }
    public double Low1Fps { get; set; }
    public double Low01Fps { get; set; }
    public double P99Ms { get; set; }
    public double StuttersPerMin { get; set; }
    public int Score { get; set; }
}

public sealed class GameFixHistoryEntry
{
    public string Id { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string GameName { get; set; } = "";
    public string FixId { get; set; } = "";
    public string FixTitle { get; set; } = "";
    public string ActionType { get; set; } = "";
    public string AppliedAt { get; set; } = "";
    public string Status { get; set; } = "pending_verify"; // pending_verify | applied | partial | improved | neutral | regressed | reverted
    public string VerdictNote { get; set; } = "Play another run to verify before/after impact.";
    public Dictionary<string, string> PreviousState { get; set; } = new();
    public bool Undoable => Status != "reverted" && (ActionType switch
    {
        "setGpuProfile" => GameAutoDiagnosticsService.HasGpuReceipt(PreviousState),
        "setRtssCap" => PreviousState != null && PreviousState.ContainsKey("rtssId") &&
            PreviousState.ContainsKey("rtssPath") && PreviousState.ContainsKey("rtssStamp"),
        "applyOptimalOsPreset" or "applyIniTweak" or "offloadBgVram" => true,
        _ => false
    });
    public FixMetricsSnapshot? Baseline { get; set; }
    public FixMetricsSnapshot? After { get; set; }
    public double? AvgDeltaPct { get; set; }
    public double? Low1DeltaPct { get; set; }
    public double? StutterDelta { get; set; }
    public int? ScoreDelta { get; set; }
}

/// <summary>
/// v7.78 Auto-Diagnostics &amp; Fix Finder Engine:
/// Combines live/recorded game telemetry (RTSS + HWiNFO64 SM2), system health (Adrenalin, WHEA, EXPO, PCIe, Shader Cache),
/// safe background-culprit detection, official PCGamingWiki API fixes, anti-cheat safety guardrails,
/// 1-click Undoable fixes, and automatic Before/After session verification.
/// </summary>
public sealed class GameAutoDiagnosticsService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly HttpClient SharedLocalAiHttp = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(45) };

    private static readonly Regex OnlineAntiCheatRx = new(
        @"(?i)\b(counter-strike|cs2|csgo|dota\s*2|team\s*fortress|valorant|rainbow\s*six|apex\s*legends|fortnite|pubg|battlefield|call\s*of\s*duty.*warzone|helldivers|rust|destiny\s*2|overwatch|rocket\s*league|elden\s*ring\s*nightreign)\b",
        RegexOptions.Compiled);

    private static readonly HashSet<string> ClosableBgApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "firefox", "opera", "vivaldi", "zen",
        "discord", "spotify", "qobuz", "obs64", "twitchstudio", "telegram", "slack", "teams", "steamwebhelper"
    };

    private static readonly HashSet<string> ProtectedBgApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "dwm", "csrss", "smss", "wininit", "services", "lsass", "svchost",
        "explorer", "SearchHost", "StartMenuExperienceHost", "ultimatecontrolcenter", "msedgewebview2",
        "rtss", "hwinfo64", "qbittorrent", "steam", "Memory Compression", "MsMpEng", "WmiPrvSE", "audiodg", "spoolsv"
    };

    private readonly ProcessRunner _runner;
    private readonly GameMetricsOverlayService _overlay;
    private readonly HardwareAndTvService _hwTv;
    private readonly PerformanceDriversService _perf;
    private readonly GamesCoopAndOverlaysService _gamesCoop;
    private readonly OptimizedGuideImportAndPcgwService _pcgw;
    private readonly string _historyPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "game-fix-history.json");
    private readonly string _iniBackupDir = Path.Combine(ProcessRunner.GameToolsDir, "backups", "ucc-ini-tweaks");
    private const int LocalAiPort = 18080; // avoids qBittorrent WebUI on :8080!
    private readonly SemaphoreSlim _aiLock = new(1, 1);

    private readonly Lock _lock = new();
    private List<GameFixHistoryEntry> _history = new();

    public GameAutoDiagnosticsService(
        ProcessRunner runner,
        GameMetricsOverlayService overlay,
        HardwareAndTvService hwTv,
        PerformanceDriversService perf,
        GamesCoopAndOverlaysService gamesCoop,
        OptimizedGuideImportAndPcgwService pcgw)
    {
        _runner = runner;
        _overlay = overlay;
        _hwTv = hwTv;
        _perf = perf;
        _gamesCoop = gamesCoop;
        _pcgw = pcgw;
        Directory.CreateDirectory(Path.GetDirectoryName(_historyPath)!);
        LoadHistory();
        _overlay.OnSessionSaved += (exe, sess) =>
        {
            try { VerifyLatestRun(exe); } catch { }
        };
    }

    private static string F1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
    private static string F2(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private void LoadHistory()
    {
        try
        {
            if (File.Exists(_historyPath))
                _history = JsonSerializer.Deserialize<List<GameFixHistoryEntry>>(File.ReadAllText(_historyPath), JsonOpts) ?? new();
        }
        catch { _history = new(); }
    }

    private bool SaveHistory()
    {
        try
        {
            lock (_lock)
                AtomicJsonStore.WriteText(_historyPath,JsonSerializer.Serialize(_history.TakeLast(120).ToList(),JsonOpts));
            return true;
        }
        catch (Exception ex)
        {
            _runner.Log("Fix Finder","Could not save fix history.",ex.Message,true);
            return false;
        }
    }

    public async Task<object> DiagnoseAndFindFixesAsync(string? exeName, string? gameName, bool includePcgw = true)
    {
        string exe = (exeName ?? "").Trim();
        var rec = !string.IsNullOrEmpty(exe) ? _overlay.GetRecordSnapshot(exe) : null;
        string displayName = !string.IsNullOrWhiteSpace(gameName) ? gameName.Trim()
            : (rec != null && !string.IsNullOrWhiteSpace(rec.GameName) ? rec.GameName
                : (!string.IsNullOrEmpty(exe) ? Path.GetFileNameWithoutExtension(exe) : "System-Wide Check"));

        bool antiCheat = !string.IsNullOrEmpty(displayName) && OnlineAntiCheatRx.IsMatch(displayName + " " + exe);

        // 1. Live System Health Snapshot (reuses PerformanceDriversService + HardwareAndTvService)
        object? perfRaw = null;
        object? adrRaw = null;
        try { perfRaw = await _perf.GetOverviewAsync(false); } catch { }
        try { adrRaw = _perf.GetAdrenalinHealth(); } catch { }

        bool gameModeOn = true, gameDvrOff = true, belowReference = false, pcieHealthy = true, isAmd = true;
        int whea14d = 0, problemDevices = 0, disabledDevices = 0;
        double shaderMb = 0;
        string powerPlan = "Unknown", powerPlanGuid = "", hagsLabel = "Default", gpuProfile = _hwTv.GetCurrentGpuProfile();
        var adrWarnings = new List<object>();
        var liveSnap = _overlay.GetLiveSnapshot();

        try
        {
            if (perfRaw != null)
            {
                using var pd = JsonDocument.Parse(JsonSerializer.Serialize(perfRaw));
                var pr = pd.RootElement;
                if (pr.TryGetProperty("os", out var osEl))
                {
                    if (osEl.TryGetProperty("gameModeOn", out var gm)) gameModeOn = gm.GetBoolean();
                    if (osEl.TryGetProperty("gameDvrOff", out var gd)) gameDvrOff = gd.GetBoolean();
                    if (osEl.TryGetProperty("powerPlanName", out var pp)) powerPlan = pp.GetString() ?? "Unknown";
                    if (osEl.TryGetProperty("powerPlanGuid", out var ppg)) powerPlanGuid = ppg.GetString() ?? "";
                    if (osEl.TryGetProperty("hagsLabel", out var hg)) hagsLabel = hg.GetString() ?? "Default";
                }
                if (pr.TryGetProperty("ram", out var rEl) && rEl.TryGetProperty("belowReference", out var ex)) belowReference = ex.GetBoolean();
                if (pr.TryGetProperty("gpu", out var gEl))
                {
                    if (gEl.TryGetProperty("isAmd", out var amd)) isAmd = amd.GetBoolean();
                    if (gEl.TryGetProperty("pcie", out var pc) && pc.TryGetProperty("healthy", out var ph)) pcieHealthy = ph.GetBoolean();
                }
                if (pr.TryGetProperty("stability", out var stEl) && stEl.TryGetProperty("wheaCount14d", out var wc)) whea14d = wc.GetInt32();
                if (pr.TryGetProperty("drivers", out var drEl))
                {
                    if (drEl.TryGetProperty("problemCount", out var pc2)) problemDevices = pc2.GetInt32();
                    if (drEl.TryGetProperty("disabledCount", out var dc2)) disabledDevices = dc2.GetInt32();
                }
                if (pr.TryGetProperty("shaderCache", out var scEl) && scEl.TryGetProperty("totalMb", out var mb)) shaderMb = mb.GetDouble();
            }
            if (adrRaw != null)
            {
                using var ad = JsonDocument.Parse(JsonSerializer.Serialize(adrRaw));
                if (ad.RootElement.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var it in items.EnumerateArray())
                    {
                        string st = it.TryGetProperty("status", out var sEl) ? (sEl.GetString() ?? "ok") : "ok";
                        if (st != "ok")
                        {
                            adrWarnings.Add(new
                            {
                                label = it.TryGetProperty("label", out var l) ? l.GetString() : "",
                                current = it.TryGetProperty("current", out var c) ? c.GetString() : "",
                                recommended = it.TryGetProperty("recommended", out var rc) ? rc.GetString() : "",
                                note = it.TryGetProperty("note", out var n) ? n.GetString() : ""
                            });
                        }
                    }
                }
            }
        }
        catch { }

        // 2. Live Background Culprits (top RAM-heavy non-system processes)
        var bgCulprits = ScanBackgroundCulprits();

        // 3. Optional Official PCGamingWiki API Lookup (cached 30 min in OptimizedGuideImportAndPcgwService)
        object? pcgwInfo = null;
        if (includePcgw && !string.IsNullOrEmpty(exe) && !displayName.Equals("System-Wide Check", StringComparison.OrdinalIgnoreCase))
        {
            string lookupName = ResolvePrettyLookupName(displayName, exe);
            try { pcgwInfo = await _pcgw.FetchPcgwInfoAsync(lookupName); } catch { }
        }

        // 4. Root-Cause Fingerprints
        var causes = new List<object>();
        var fixes = new List<FixItem>();
        int score = rec != null ? _overlay.ComputeConsistencyScore(rec) : 100;
        string bottleneck = rec?.Bottleneck ?? "";

        if (rec != null)
        {
            double ratio = rec.AvgFps > 0 ? rec.Low1Fps / rec.AvgFps : 1.0;
            if (rec.WheaTotal > 0)
            {
                causes.Add(MakeCause("WHEA_UNSTABLE", "critical", "stability", "Hardware Faults During Gameplay", $"{rec.WheaTotal} WHEA error(s) logged while running {rec.ExeName}."));
                fixes.Add(MakeFix("hardware_baseline", "Review hardware stability", "Save custom settings and check one factory baseline at a time. Review Windows events before loading the GPU.", "High", "Manual", false, "", null, "Compare repeatable sessions after the problem is resolved."));
            }
            if (rec.MaxThermalLimitPct >= 98 || rec.PeakCpuTemp >= 88 || rec.PeakGpuTemp >= 90 || rec.PeakGpuHotSpot >= 95 || rec.PeakGpuMemTemp >= 94)
            {
                causes.Add(MakeCause("THERMAL_REVIEW", "critical", "thermal", "Check cooling before increasing load",
                    $"Recorded peaks in °C (zero means unavailable). CPU {F1(rec.PeakCpuTemp)} · GPU {F1(rec.PeakGpuTemp)} · Hotspot {F1(rec.PeakGpuHotSpot)} · Memory {F1(rec.PeakGpuMemTemp)}."));
                fixes.Add(MakeFix("cooling_review", "Check fan response and airflow", "Pause load tests. Check the driver settings and fan readings in Performance. Verify all fans with the card maker's diagnostics.", "High", "Manual", false, "", null, "If overheating continues at factory clocks, arrange a cooling inspection."));
            }
            if (rec.MaxPptLimitPct >= 99 || rec.MaxTdcLimitPct >= 99 || rec.MaxEdcLimitPct >= 99)
            {
                causes.Add(MakeCause("POWER_LIMIT_HIT", "warn", "thermal", "CPU Power/Current Cap Reached",
                    $"Hit PPT {rec.MaxPptLimitPct:0}% / TDC {rec.MaxTdcLimitPct:0}% / EDC {rec.MaxEdcLimitPct:0}% during gameplay (expected at safe stock caps)."));
            }
            if (rec.AvgGpuUtil >= 93)
            {
                causes.Add(MakeCause("GPU_BOUND", rec.AvgFps < 60 ? "warn" : "info", "bottleneck", "GPU-Bound Workload",
                    $"Average GPU utilization {F1(rec.AvgGpuUtil)}% at {F1(rec.AvgFps)} AVG FPS."));
                if (rec.WheaTotal==0 && rec.PeakGpuTemp is >0 and <90 && rec.PeakGpuHotSpot is >0 and <95 && rec.PeakGpuMemTemp<94)
                    fixes.Add(MakeFix("gpu_compare", "Compare two graphics settings", "Use Benchmark lab with the same gameplay route. Keep output resolution fixed and test one effect or quality upscaling.", "Medium", "Manual", false, "", null, "Check 1% lows, P99 frame time and temperature before choosing."));
            }
            else if (rec.AvgGpuUtil > 5 && rec.AvgGpuUtil < 84)
            {
                causes.Add(MakeCause("CPU_OR_ENGINE_BOUND", ratio < 0.72 ? "warn" : "info", "bottleneck", "CPU / Engine / Frame-Cap Bound",
                    $"GPU averaged only {F1(rec.AvgGpuUtil)}% load — CPU, RAM speed, shader queue, or an FPS cap is holding back frames."));
            }
            if (ratio < 0.55)
            {
                causes.Add(MakeCause("SEVERE_DIPS", "critical", "stutter", "Severe 1% Low Drops",
                    $"{F1(rec.Low1Fps)} FPS 1% Low vs {F1(rec.AvgFps)} AVG ({Math.Round(ratio * 100)}% consistency)."));
            }
            else if (ratio < 0.72)
            {
                causes.Add(MakeCause("FRAME_PACING_DIPS", "warn", "stutter", "Moderate Frame-Time Dips",
                    $"{F1(rec.Low1Fps)} FPS 1% Low vs {F1(rec.AvgFps)} AVG ({Math.Round(ratio * 100)}% consistency, P99 {F2(rec.P99Ms)} ms)."));
            }
            if (rec.StuttersPerMin >= 3.0 || rec.EarlySpikePct >= 60)
            {
                string stMsg = rec.EarlySpikePct >= 60
                    ? $"{F1(rec.EarlySpikePct)}% of stutters happened in the first 60s — classic shader compilation stutter."
                    : $"{F1(rec.StuttersPerMin)} stutter spikes/min (P99 {F2(rec.P99Ms)} ms).";
                causes.Add(MakeCause("SHADER_STUTTER", rec.StuttersPerMin >= 4 ? "critical" : "warn", "stutter",
                    rec.EarlySpikePct >= 60 ? "Shader Compilation Stutter Pattern" : "Frequent Frame-Time Stutters", stMsg));
            }
            if (rec.TopBgProcesses != null && rec.TopBgProcesses.Count > 0)
            {
                causes.Add(MakeCause("BG_SESSION_SNAPSHOT", "info", "background", "Background Apps Captured During Play",
                    $"Top RAM users during last live session: {string.Join(", ", rec.TopBgProcesses)}."));
            }

            // Smart RTSS Steady Frame-Time Cap recommendation (matches game's real FPS + monitor VRR range!)
            if (ratio < 0.78 || rec.StuttersPerMin >= 2.0)
            {
                int steadyCap = Math.Clamp((int)(Math.Floor((rec.AvgFps * 0.90) / 5.0) * 5.0), 60, 230);
                int cap480 = Math.Clamp(steadyCap * 2, steadyCap, 460);
                int cap120 = Math.Min(steadyCap, 116);
                fixes.Add(MakeFix("rtss_steady_cap", $"Lock Steady RTSS Cap ({steadyCap} / {cap480} / {cap120} FPS)",
                    $"Capping slightly below {F1(rec.AvgFps)} AVG smooths 1% Low ({F1(rec.Low1Fps)} FPS) and prevents CPU/GPU saturation spikes inside VRR.",
                    "High", "Undoable", true, "setRtssCap",
                    new { exeName = rec.ExeName, gameName = displayName, cap240 = steadyCap, cap480, cap120 },
                    "Tighter frame-pacing & much smoother 1% / 0.1% lows."));
            }
            fixes.Add(MakeFix("rtss_vrr_ceiling", "Apply OLED VRR Ceiling Cap (230 / 460 / 116 FPS)",
                "Keeps frames inside FreeSync/VRR range with minimum input lag (zero tearing, zero V-Sync stutter).",
                "Medium", "Undoable", true, "setRtssCap",
                new { exeName = rec.ExeName, gameName = displayName, cap240 = 230, cap480 = 460, cap120 = 116 },
                "Lowest latency across 4K 240 / 1080p 480 / TV 120."));
        }

        // 5. System-Wide Drift Checks & Auto-Fixes
        if (whea14d > 0)
            causes.Add(MakeCause("SYSTEM_WHEA_14D", "critical", "stability", "Recent Windows WHEA Errors (14d)", $"{whea14d} WHEA hardware error(s) in the last 14 days — dial back CO/RAM/GPU OC."));
        bool isBalancedPlan = powerPlanGuid.Equals("381b4222-f694-41f0-9685-ff5bb260df2e", StringComparison.OrdinalIgnoreCase)
            || powerPlan.Contains("Balanced", StringComparison.OrdinalIgnoreCase)
            || powerPlan.Contains("Ausbalanciert", StringComparison.OrdinalIgnoreCase);
        if (!gameModeOn || !gameDvrOff || isBalancedPlan)
        {
            causes.Add(MakeCause("OS_DRIFT", "warn", "system", "Windows Gaming Preset Suboptimal",
                $"Power: {powerPlan} • Game Mode: {(gameModeOn ? "ON" : "OFF")} • GameDVR Capture: {(gameDvrOff ? "OFF" : "ON")}."));
            fixes.Add(MakeFix("os_optimal_preset", "Apply Safe OS Gaming Preset",
                "Sets High Performance power plan, turns Windows Game Mode ON, and disables silent background GameDVR recording.",
                "Medium", "Undoable", true, "applyOptimalOsPreset", new { }, "Lower background CPU/GPU overhead (Undo backup saved)."));
        }
        if (liveSnap.TopVramStealers != null && liveSnap.TopVramStealers.Count > 0)
        {
            double stealerMbTotal = 0;
            foreach (var sv in liveSnap.TopVramStealers)
            {
                var mm = Regex.Match(sv, @"(\d+(?:\.\d+)?)\s*([MG])\b", RegexOptions.IgnoreCase);
                if (mm.Success && double.TryParse(mm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                    stealerMbTotal += mm.Groups[2].Value.Equals("G", StringComparison.OrdinalIgnoreCase) ? val * 1024.0 : val;
            }
            if (stealerMbTotal >= 450)
            {
                causes.Add(MakeCause("LIVE_VRAM_STEALERS", stealerMbTotal >= 1500 ? "warn" : "info", "background", "Background Processes Holding Dedicated GPU VRAM",
                    $"Live VRAM: {F2(liveSnap.VramUsedGb)} / {F1(liveSnap.VramTotalGb > 0 ? liveSnap.VramTotalGb : 16)} GB • Top VRAM holders: {string.Join(", ", liveSnap.TopVramStealers)}."));
                bool hasRazerStealer = liveSnap.TopVramStealers.Any(s => s.StartsWith("Razer", StringComparison.OrdinalIgnoreCase));
                if (liveSnap.HasHybridIgpu || hasRazerStealer)
                {
                    fixes.Add(MakeFix("offload_bg_vram",
                        hasRazerStealer ? "Offload Background Helpers to iGPU & Free Razer VRAM" : "Offload Background Helpers to Hybrid iGPU",
                        "Pins Razer Synapse/AppEngine, Discord, Spotify, Qobuz & launcher webhelpers to your CPU's integrated GPU (GpuPreference=1;) and disables Razer's 2.2 GB DirectML Ambient Awareness leak while keeping mouse/keyboard DPI working.",
                        stealerMbTotal >= 1500 ? "High" : "Medium", "Undoable", true, "offloadBgVram",
                        new { elevateRazer = hasRazerStealer },
                        hasRazerStealer ? "Reclaims ~1.8–2.4 GB of dedicated gaming/AI VRAM." : "Frees dedicated dGPU VRAM for 4K textures & local AI."));
                }
            }
        }
        if (shaderMb >= 2500)
        {
            causes.Add(MakeCause("SHADER_CACHE_LARGE", "warn", "driver", "Large GPU Shader Cache",
                $"{F1(shaderMb)} MB accumulated across AMD / D3DSCache folders. Only clear after a driver update or if seeing DX12 glitches."));
            fixes.Add(MakeFix("clear_shader_cache", $"Clear Stale Shader Cache ({F1(shaderMb)} MB)",
                "Forces games to rebuild clean shaders (first launch may briefly stutter). Only needed after driver updates or corruption.",
                "Low", "Safe", true, "clearShaderCache", new { }, "Fixes post-driver-update corruption; skip if games run cleanly."));
        }
        if (belowReference)
        {
            causes.Add(MakeCause("RAM_REFERENCE", "warn", "bios", "Memory below this kit's reference", "A lower configured rate does not identify a firmware reset or establish an FPS loss."));
            fixes.Add(MakeFix("bios_memory", "Review memory rate", "Check the comparison target in Performance. Review supported profiles in your board manual after the PC is stable.", "Medium", "Manual", false, "", null, "Check stability and compare the same gameplay route after a change."));
        }
        if (!pcieHealthy)
            causes.Add(MakeCause("PCIE_DOWNGRADED", "warn", "bios", "GPU PCIe Link Below Max Spec", "Check riser cable / slot seating / BIOS PCIe Gen setting."));
        if (problemDevices > 0)
            causes.Add(MakeCause("PROBLEM_DEVICES", "warn", "driver", "Flagged Windows Devices", $"{problemDevices} device(s) have active driver faults (Code 10/28/43 etc.) — review under Driver Inventory below."));
        if (disabledDevices > 0)
            causes.Add(MakeCause("DISABLED_DEVICES_INFO", "info", "driver", "Intentionally Disabled Devices", $"{disabledDevices} device(s) are manually disabled (Code 22, e.g. HPET / unused VPN) — not broken drivers."));
        if (adrWarnings.Count > 0)
        {
            causes.Add(MakeCause("ADRENALIN_DRIFT", "warn", "driver", "AMD Adrenalin Baseline Drift", $"{adrWarnings.Count} Adrenalin driver setting(s) differ from optimal OLED/VRR baseline."));
            fixes.Add(MakeFix("review_adrenalin", "Review AMD Adrenalin Registry Baseline", "Open AMD Adrenalin or scroll to the Baseline Health table to review flagged settings.", "Low", "Manual", false, "", null, "Ensures clean VRR/latency behavior."));
        }

        // Anti-cheat guardrail badge
        if (antiCheat)
        {
            causes.Add(MakeCause("ANTI_CHEAT_ACTIVE", "info", "safety", "Anti-Cheat Safe Guard Active",
                "Detected online anti-cheat title. DLL injectors (DXVK / OptiScaler / Special K) are blocked — only safe OS/RTSS/driver fixes are shown."));
            fixes.Add(MakeFix("blocked_injectors", "DLL Injectors Blocked (Anti-Cheat Safety)",
                "Never inject dxgi.dll / OptiScaler / DXVK into EAC, BattlEye, or Vanguard games.",
                "Low", "Blocked (Anti-Cheat)", false, "", null, "Protects your account from anti-cheat bans."));
        }
        else if (rec != null && rec.AvgFps > 0 && rec.AvgFps < 95)
        {
            fixes.Add(MakeFix("try_upscaler_or_dxvk", "Consider OptiScaler / FSR Upscaling or DXVK",
                "Single-player title: check the Games Hub Optimization Engine for safe upscaler / frame-gen or DXVK options.",
                "Medium", "Manual", false, "", null, "Extra headroom at 4K 240 Hz without touching kernel anti-cheat."));
        }

        // Offer polite Close App fixes for top heavy closable background apps
        if (bgCulprits.Count > 0)
        {
            var topNames = bgCulprits.Take(4).Select(x => $"{x.Name} ({x.Mb:0} MB)");
            causes.Add(MakeCause("LIVE_BG_HEAVY", "info", "background", "Active Background Apps Using RAM",
                $"Currently running: {string.Join(", ", topNames)}. Hardware-accelerated browsers/overlays can dip 1% Lows."));
            foreach (var bg in bgCulprits.Where(x => x.CanClose && x.Mb >= 250).Take(3))
            {
                fixes.Add(MakeFix($"close_bg_{bg.Name.ToLowerInvariant()}", $"Close {bg.Name} ({bg.Mb:0} MB RAM)",
                    "Politely asks the app window to close (no force-kill) to free RAM and stop background GPU/video decode.",
                    "Low", "Safe", true, "closeBackgroundApp", new { processName = bg.Name }, "Frees RAM & reduces background frame-time jitter."));
            }
        }

        // Safe PCGW / Local INI Tweak suggestions (only non-anti-cheat titles!)
        var iniTweaks = !string.IsNullOrEmpty(exe) && !antiCheat ? ScanGameIniTweaks(exe, displayName, null) : new List<IniTweakCandidate>();
        foreach (var tw in iniTweaks.Take(3))
        {
            fixes.Add(MakeFix($"ini_{tw.Key.ToLowerInvariant()}", $"INI Tweak: {tw.Label} ({tw.FileName})",
                $"Sets {tw.Key}={tw.NewValue} (was {tw.OldValue}) in {tw.Path}. Byte-exact backup saved first.",
                "Medium", "Undoable", true, "applyIniTweak",
                new { iniPath = tw.Path, key = tw.Key, newValue = tw.NewValue, label = tw.Label },
                tw.Benefit));
        }

        if (causes.Count == 0)
            causes.Add(MakeCause("HEALTHY", "ok", "system", "System & Frame Pacing Look Healthy", "No major bottlenecks, thermal limits, WHEA faults, or OS drift detected."));

        // Sort fixes: auto-applicable high impact first, then manual, then blocked
        var sortedFixes = fixes
            .OrderByDescending(f => f.AutoApplicable ? 1 : 0)
            .ThenBy(f => f.Impact == "High" ? 0 : (f.Impact == "Medium" ? 1 : 2))
            .Select(f => (object)new
            {
                id = f.Id, title = f.Title, why = f.Why, impact = f.Impact, safety = f.Safety,
                autoApplicable = f.AutoApplicable, actionType = f.ActionType, @params = f.Params, expectedGain = f.ExpectedGain
            })
            .ToList();

        var history = GetFixHistoryList(exe);
        return new
        {
            ok = true,
            exeName = exe,
            gameName = displayName,
            score,
            bottleneck,
            antiCheat,
            systemHealth = new
            {
                gpuProfile, isAmd, powerPlan, powerPlanGuid, gameModeOn, gameDvrOff, hagsLabel,
                belowReference, pcieHealthy, whea14d, problemDevices, disabledDevices, shaderMb,
                adlConnected = liveSnap.AdlConnected,
                gpuTemp = liveSnap.GpuTemp,
                gpuHotSpot = liveSnap.GpuHotSpot,
                gpuPower = liveSnap.GpuPower,
                vramUsedGb = liveSnap.VramUsedGb,
                vramTotalGb = liveSnap.VramTotalGb,
                topVramStealers = liveSnap.TopVramStealers,
                topRamStealers = liveSnap.TopRamStealers,
                adrenalinWarnings = adrWarnings
            },
            backgroundCulprits = bgCulprits,
            iniTweaks,
            pcgw = pcgwInfo,
            causes,
            fixes = sortedFixes,
            history
        };
    }

    private sealed record FixItem(string Id, string Title, string Why, string Impact, string Safety, bool AutoApplicable, string ActionType, object? Params, string ExpectedGain);

    private static string ResolvePrettyLookupName(string displayName, string exe)
    {
        if (exe.Equals("SOTTR.exe", StringComparison.OrdinalIgnoreCase)) return "Shadow of the Tomb Raider";
        if (exe.Equals("cs2.exe", StringComparison.OrdinalIgnoreCase)) return "Counter-Strike 2";
        if (exe.Equals("hl2.exe", StringComparison.OrdinalIgnoreCase)) return "Half-Life 2";
        return displayName;
    }

    private static object MakeCause(string code, string severity, string category, string title, string evidence)
        => new { code, severity, category, title, evidence };

    private static FixItem MakeFix(string id, string title, string why, string impact, string safety, bool autoApplicable, string actionType, object? @params, string expectedGain)
        => new(id, title, why, impact, safety, autoApplicable, actionType, @params, expectedGain);

    private static List<BgCulprit> ScanBackgroundCulprits()
    {
        try
        {
            var procs = Process.GetProcesses();
            try
            {
                return procs
                    .Where(p => { try { return !ProtectedBgApps.Contains(p.ProcessName) && p.WorkingSet64 > 140L * 1024 * 1024; } catch { return false; } })
                    .GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
                    .Select(g =>
                    {
                        double mb = Math.Round(g.Sum(p => { try { return p.WorkingSet64; } catch { return 0L; } }) / (1024.0 * 1024.0), 0);
                        int cnt = g.Count();
                        bool canClose = ClosableBgApps.Contains(g.Key);
                        return new BgCulprit(g.Key, mb, cnt, canClose);
                    })
                    .OrderByDescending(x => x.Mb)
                    .Take(6)
                    .ToList();
            }
            finally
            {
                foreach (var p in procs) { try { p.Dispose(); } catch { } }
            }
        }
        catch { return new List<BgCulprit>(); }
    }

    private sealed record BgCulprit(string Name, double Mb, int Procs, bool CanClose);

    internal readonly record struct FixResult(bool Ok,string Message,bool Partial=false);

    internal static bool HasGpuReceipt(IReadOnlyDictionary<string,string>? state) =>
        state != null && state.TryGetValue("gpuProfile",out var prior) && GraphicsRepairReceipt.KnownProfile(prior) &&
        state.TryGetValue("gpuProfileTarget",out var target) && GraphicsRepairReceipt.KnownProfile(target) && prior!=target;

    // A preference is not a readback of clocks, fan settings or voltage. The
    // hardware service repeats the comparison inside its profile-switch gate.
    internal static async Task<FixResult> SwitchPreferenceAsync(string previous,string target,
        Func<string> read,Func<string,string,Task<ExecResult>> change)
    {
        if (!GraphicsRepairReceipt.KnownProfile(target)) return new(false,"Select an explicit GPU preference in Performance.");
        if (!GraphicsRepairReceipt.KnownProfile(previous)) return new(false,"The prior GPU preference is unconfirmed. Review it in Performance before applying a reversible fix.");
        if (previous==target) return new(false,$"The GPU preference is already {target}. No change made.");
        if (read()!=previous) return new(false,"The GPU preference changed. Review it in Performance before retrying.");
        var result=await change(target,previous);
        var receipt=GraphicsRepairReceipt.Profile(target,result,result.Ok?read():null);
        if (!receipt.Ok) return new(false,receipt.Message,result.Ok);
        return new(true,$"GPU preference changed from {previous} to {target}. {result.Combined}".TrimEnd());
    }

    private Task<FixResult> SwitchPreferenceAsync(string previous,string target,bool captureUndo) =>
        SwitchPreferenceAsync(previous,target,_hwTv.GetCurrentGpuProfile,(mode,expected) =>
            _hwTv.SetGpuProfileAsync(mode,fromAutomation:false,captureUndo:captureUndo,expectedCurrent:expected));

    internal static FixResult ConfirmAction(object? response,bool shaderCleanup=false)
    {
        var reply=JsonSerializer.SerializeToElement(response,UccJson.Web);
        var receipt=GraphicsRepairReceipt.From(reply,shaderCleanup);
        bool partial=reply.ValueKind==JsonValueKind.Object && reply.TryGetProperty("partial",out var p) && p.ValueKind==JsonValueKind.True;
        if(shaderCleanup && !receipt.Ok && reply.ValueKind==JsonValueKind.Object &&
            reply.TryGetProperty("deleted",out var deleted) && deleted.ValueKind==JsonValueKind.Number &&
            deleted.TryGetInt32(out int count) && count>0) partial=true;
        return new(receipt.Ok,receipt.Message,partial);
    }

    internal static bool RecordPresetBackup(FixResult result,Dictionary<string,string> previous)
    {
        // A preset can report partial once the backup exists and a command has been attempted.
        if (!result.Ok && !result.Partial) return false;
        previous["osOptimizer"]="backup_saved";
        return true;
    }

    internal static FixResult CompleteRevert(GameFixHistoryEntry entry,FixResult result,Func<bool> save)
    {
        if (!result.Ok || result.Partial) return result with {Ok=false};
        string previous=entry.Status,note=entry.VerdictNote;
        entry.Status="reverted";
        entry.VerdictNote=$"Reverted at {DateTime.Now:yyyy-MM-dd HH:mm}. {result.Message}";
        bool saved=false;
        try { saved=save(); }
        finally
        {
            if (!saved) {entry.Status=previous; entry.VerdictNote=note;}
        }
        return saved?result:new(false,"The restore succeeded but its history could not be saved. Check the current settings before retrying.",true);
    }

    public async Task<object> ApplyFixAsync(JsonElement body)
    {
        string exe = body.TryGetProperty("exeName", out var ee) ? (ee.GetString() ?? "").Trim() : "";
        string gameName = body.TryGetProperty("gameName", out var gn) ? (gn.GetString() ?? exe).Trim() : exe;
        string fixId = body.TryGetProperty("fixId", out var fi) ? (fi.GetString() ?? "").Trim() : "";
        string fixTitle = body.TryGetProperty("title", out var ft) ? (ft.GetString() ?? fixId).Trim() : fixId;
        string actionType = body.TryGetProperty("actionType", out var at) ? (at.GetString() ?? "").Trim() : "";
        JsonElement p = body.TryGetProperty("params", out var pp) ? pp : default;

        var prev = new Dictionary<string, string>();
        string message = "";
        bool trackVerify = !string.IsNullOrEmpty(exe);
        bool partial = false;

        try
        {
            switch (actionType)
            {
                case "setGpuProfile":
                {
                    string mode=p.ValueKind==JsonValueKind.Object && p.TryGetProperty("mode",out var m) &&
                        m.ValueKind==JsonValueKind.String ? m.GetString()??"" : "";
                    string previous=_hwTv.GetCurrentGpuProfile();
                    var result=await SwitchPreferenceAsync(previous,mode,captureUndo:true);
                    if (!result.Ok) return new {ok=false,message=result.Message,partial=result.Partial,undoable=false};
                    prev["gpuProfile"]=previous;
                    prev["gpuProfileTarget"]=mode;
                    message=result.Message;
                    break;
                }
                case "setRtssCap":
                {
                    string targetExe = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("exeName", out var te) ? (te.GetString() ?? exe) : exe;
                    int cap240 = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("cap240", out var c1) ? c1.GetInt32() : 230;
                    int cap480 = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("cap480", out var c2) ? c2.GetInt32() : 460;
                    int cap120 = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("cap120", out var c3) ? c3.GetInt32() : 116;
                    if(!body.TryGetProperty("review",out var review) || review.ValueKind!=JsonValueKind.Object ||
                       !review.TryGetProperty("reviewed",out var consent) || consent.ValueKind!=JsonValueKind.True)
                        return new {ok=false,message="Review the game installation and limits before saving."};
                    string Field(string k)=>review.TryGetProperty(k,out var v)?v.ToString():"";
                    string id=Field("id"), path=Field("exe"), revision=Field("rtssTableStamp");
                    if(!string.Equals(Path.GetFileName(path),targetExe,StringComparison.OrdinalIgnoreCase) ||
                       !targetExe.Equals(exe,StringComparison.OrdinalIgnoreCase))
                        return new {ok=false,message="The selected game changed. Review the installation again."};
                    var payloadJson=JsonSerializer.SerializeToElement(new {id,exe=path,rtssTableStamp=revision,reviewed=true,cap240,cap480,cap120});
                    var response=await _gamesCoop.ExecuteGameActionAsync("setRtssCaps",payloadJson);
                    var result=JsonSerializer.SerializeToElement(response);
                    if(!result.TryGetProperty("ok",out var saved) || saved.ValueKind!=JsonValueKind.True ||
                       !result.TryGetProperty("changed",out var changed) || changed.ValueKind!=JsonValueKind.True)return response;
                    prev["rtssId"]=id;
                    prev["rtssPath"]=path;
                    prev["rtssStamp"]=result.GetProperty("rtssTableStamp").ToString();
                    message=result.GetProperty("message").ToString();
                    trackVerify=false;
                    break;
                }
                case "applyOptimalOsPreset":
                {
                    var empty = JsonSerializer.SerializeToElement(new { });
                    var result=ConfirmAction(_perf.ApplyOptimization("applyOptimalPreset",empty));
                    if (!RecordPresetBackup(result,prev)) return new {ok=false,message=result.Message,partial=false};
                    partial=result.Partial;
                    if (partial) trackVerify=false;
                    message=result.Message;
                    break;
                }
                case "offloadBgVram":
                {
                    bool elevateRazer = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("elevateRazer", out var er) && er.GetBoolean();
                    var result=ConfirmAction(_perf.OffloadBackgroundVramToIgpu(elevateRazer));
                    if (!result.Ok) return new {ok=false,message=result.Message,partial=result.Partial};
                    prev["vramOffload"] = "backup_saved";
                    message=result.Message;
                    break;
                }
                case "clearShaderCache":
                {
                    trackVerify = false;
                    var empty = JsonSerializer.SerializeToElement(new { });
                    var result=ConfirmAction(_perf.ApplyOptimization("clearShaderCache",empty),shaderCleanup:true);
                    return new {ok=result.Ok,message=result.Message,partial=result.Partial,undoable=false};
                }
                case "applyIniTweak":
                {
                    if (!string.IsNullOrEmpty(gameName) && OnlineAntiCheatRx.IsMatch(gameName + " " + exe))
                        return new { ok = false, message = "Blocked: INI tweak helper refuses online anti-cheat titles." };
                    string iniPath = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("iniPath", out var ip) ? (ip.GetString() ?? "") : "";
                    string key = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("key", out var ky) ? (ky.GetString() ?? "") : "";
                    string newVal = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("newValue", out var nv) ? (nv.GetString() ?? "") : "";
                    var res = ApplyIniTweakSafe(iniPath, key, newVal, out var backupPath, out var oldVal);
                    if (!res.ok) return new { ok = false, message = res.msg };
                    prev["iniPath"] = iniPath;
                    prev["backupPath"] = backupPath;
                    prev["key"] = key;
                    prev["oldValue"] = oldVal;
                    message = res.msg;
                    break;
                }
                case "closeBackgroundApp":
                {
                    trackVerify = false;
                    string procName = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("processName", out var pn) ? (pn.GetString() ?? "") : "";
                    if (!ClosableBgApps.Contains(procName))
                        return new { ok = false, message = $"Refused to close protected or unknown process: {procName}" };
                    int sent = 0;
                    ActiveProcessSnapshotService.ForEachProcessByName(procName, proc =>
                    {
                        if (proc.MainWindowHandle != IntPtr.Zero && proc.CloseMainWindow()) sent++;
                    });
                    message = sent > 0
                        ? $"Sent polite close request to {sent} {procName} window(s)."
                        : $"No main window responded for {procName} (nothing force-killed; close it from the tray if desired).";
                    return new { ok = sent > 0, message, undoable = false };
                }
                default:
                    return new { ok = false, message = $"Unsupported auto-fix action: {actionType}" };
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Fix failed: {ex.Message}" };
        }

        // Capture current baseline metrics for automatic before/after verification!
        var rec = !partial && !string.IsNullOrEmpty(exe) ? _overlay.GetRecordSnapshot(exe) : null;
        var entry = new GameFixHistoryEntry
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            ExeName = exe,
            GameName = gameName,
            FixId = fixId,
            FixTitle = string.IsNullOrWhiteSpace(fixTitle) ? actionType : fixTitle,
            ActionType = actionType,
            AppliedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            Status = partial ? "partial" : trackVerify && rec != null ? "pending_verify" : "applied",
            VerdictNote = partial ? message : trackVerify && rec != null
                ? "Play another session (or import a new CapFrameX run) to automatically verify before/after gains."
                : "Applied successfully.",
            PreviousState = prev,
            Baseline = rec != null ? new FixMetricsSnapshot
            {
                Date = rec.LastPlayed, AvgFps = rec.AvgFps, Low1Fps = rec.Low1Fps,
                Low01Fps = rec.Low01Fps, P99Ms = rec.P99Ms, StuttersPerMin = rec.StuttersPerMin,
                Score = _overlay.ComputeConsistencyScore(rec)
            } : null
        };
        lock (_lock)
        {
            _history.Add(entry);
            if (!SaveHistory())
                return new {ok=false,partial=true,message=$"{message} The change was applied but its history could not be saved.",entry};
        }
        _runner.Log("Fix Finder", $"{(partial ? "Partially applied" : "Applied")} '{entry.FixTitle}' for {gameName}", message);
        return new { ok = !partial, partial, message, entry, undoable=entry.Undoable, history = GetFixHistoryList(exe) };
    }

    private readonly SemaphoreSlim _revertGate=new(1,1);
    public async Task<object> RevertFixAsync(string recordId)
    {
        if (!await _revertGate.WaitAsync(0)) return new {ok=false,message="Another fix is being restored. Retry when it finishes."};
        try { return await RevertFixCoreAsync(recordId); }
        finally { _revertGate.Release(); }
    }

    private async Task<object> RevertFixCoreAsync(string recordId)
    {
        GameFixHistoryEntry? entry;
        lock (_lock) entry = _history.FirstOrDefault(x => x.Id == recordId);
        if (entry == null) return new { ok = false, message = "Fix history entry not found." };
        if (entry.Status == "reverted") return new { ok = false, message = "This fix was already reverted." };

        FixResult outcome;
        try
        {
            switch (entry.ActionType)
            {
                case "setGpuProfile":
                {
                    if (!HasGpuReceipt(entry.PreviousState))
                        return new {ok=false,undoable=false,message="This record lacks confirmed prior and target GPU preferences. Review them in Performance. Nothing was changed."};
                    outcome=await SwitchPreferenceAsync(entry.PreviousState["gpuProfileTarget"],
                        entry.PreviousState["gpuProfile"],captureUndo:false);
                    break;
                }
                case "setRtssCap":
                {
                    if(!entry.PreviousState.TryGetValue("rtssId",out var id) ||
                       !entry.PreviousState.TryGetValue("rtssPath",out var path) ||
                       !entry.PreviousState.TryGetValue("rtssStamp",out var revision))
                        return new {ok=false,message="This legacy change has no verified installation. Review the template in Game Studio."};
                    var undo=JsonSerializer.SerializeToElement(new {id,exe=path,reviewed=true,rtssTableStamp=revision});
                    var result=await _gamesCoop.ExecuteGameActionAsync("undoRtssCaps",undo);
                    outcome=ConfirmAction(result);
                    break;
                }
                case "applyOptimalOsPreset":
                {
                    var empty = JsonSerializer.SerializeToElement(new { });
                    outcome=ConfirmAction(_perf.ApplyOptimization("undoOptimizer",empty));
                    break;
                }
                case "offloadBgVram":
                {
                    outcome=ConfirmAction(_perf.UndoBackgroundVramOffload());
                    break;
                }
                case "applyIniTweak":
                {
                    string iniPath = entry.PreviousState.TryGetValue("iniPath", out var ip) ? ip : "";
                    string bakPath = entry.PreviousState.TryGetValue("backupPath", out var bp) ? bp : "";
                    if (string.IsNullOrEmpty(iniPath) || string.IsNullOrEmpty(bakPath) || !File.Exists(bakPath))
                        return new { ok = false, message = "INI backup file missing — cannot revert automatically." };
                    File.Copy(bakPath, iniPath, true);
                    outcome=new(true,$"Restored original INI file from backup ({Path.GetFileName(iniPath)}).");
                    break;
                }
                default:
                    return new { ok = false, message = $"Fix type '{entry.ActionType}' is not reversible." };
            }
        }
        catch (Exception ex) { return new { ok = false, message = $"Revert failed: {ex.Message}" }; }

        lock (_lock) outcome=CompleteRevert(entry,outcome,SaveHistory);
        if (!outcome.Ok) return new {ok=false,message=outcome.Message,partial=outcome.Partial};
        _runner.Log("Fix Finder", $"Reverted '{entry.FixTitle}'", outcome.Message);
        return new { ok = true, message=outcome.Message, history = GetFixHistoryList(entry.ExeName) };
    }

    public object VerifyLatestRun(string exeName)
    {
        var rec = _overlay.GetRecordSnapshot(exeName);
        if (rec == null || rec.Sessions.Count == 0)
            return new { ok = false, message = "No recorded sessions found to verify against." };
        var latest = rec.Sessions[^1];
        var latestSnap = new FixMetricsSnapshot
        {
            Date = latest.Date, AvgFps = latest.AvgFps, Low1Fps = latest.Low1Fps,
            Low01Fps = latest.Low01Fps, P99Ms = latest.P99Ms, StuttersPerMin = latest.StuttersPerMin,
            Score = _overlay.ComputeConsistencyScore(rec)
        };

        int verified = 0;
        lock (_lock)
        {
            foreach (var h in _history.Where(x => x.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase) && x.Status == "pending_verify" && x.Baseline != null))
            {
                if (string.CompareOrdinal(latest.Date, h.Baseline!.Date) <= 0 && rec.Sessions.Count <= 1) continue;
                h.After = latestSnap;
                h.AvgDeltaPct = h.Baseline.AvgFps > 0 ? Math.Round(((latestSnap.AvgFps - h.Baseline.AvgFps) / h.Baseline.AvgFps) * 100.0, 1) : 0;
                h.Low1DeltaPct = h.Baseline.Low1Fps > 0 ? Math.Round(((latestSnap.Low1Fps - h.Baseline.Low1Fps) / h.Baseline.Low1Fps) * 100.0, 1) : 0;
                h.StutterDelta = Math.Round(latestSnap.StuttersPerMin - h.Baseline.StuttersPerMin, 1);
                h.ScoreDelta = latestSnap.Score - h.Baseline.Score;

                bool improved = (h.Low1DeltaPct >= 5) || (h.AvgDeltaPct >= 4) || (h.ScoreDelta >= 5) || (h.StutterDelta <= -1.5);
                bool regressed = (h.Low1DeltaPct <= -6) || (h.AvgDeltaPct <= -5) || (h.ScoreDelta <= -6) || (h.StutterDelta >= 2.0);
                h.Status = improved && !regressed ? "improved" : (regressed ? "regressed" : "neutral");
                h.VerdictNote = $"Before {F1(h.Baseline.AvgFps)} AVG / {F1(h.Baseline.Low1Fps)} 1% → After {F1(latestSnap.AvgFps)} AVG / {F1(latestSnap.Low1Fps)} 1% ({(h.Low1DeltaPct >= 0 ? "+" : "")}{F1(h.Low1DeltaPct ?? 0)}% 1% Low).";
                verified++;
            }
        }
        if (verified > 0) SaveHistory();
        return new { ok = true, verified, message = verified > 0 ? $"Verified {verified} applied fix(es) against latest run." : "Play a newer session than the baseline to verify.", history = GetFixHistoryList(exeName) };
    }

    public object GetFixHistory(string? exeName = null)
        => new { ok = true, history = GetFixHistoryList(exeName) };

    private List<GameFixHistoryEntry> GetFixHistoryList(string? exeName)
    {
        lock (_lock)
        {
            var q = _history.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(exeName))
                q = q.Where(x => x.ExeName.Equals(exeName.Trim(), StringComparison.OrdinalIgnoreCase));
            return q.OrderByDescending(x => x.AppliedAt).Take(25).ToList();
        }
    }

    public object GetLocalAiStatus()
    {
        var (srvExe, modelPath, models) = LocateLocalAiAssets();
        bool gameActive = _overlay.IsGameCurrentlyActive();
        double modelGb = !string.IsNullOrEmpty(modelPath) && File.Exists(modelPath)
            ? Math.Round(new FileInfo(modelPath).Length / (1024.0 * 1024 * 1024), 2)
            : 0;
        return new
        {
            ok = true,
            ready = !string.IsNullOrEmpty(srvExe) && !string.IsNullOrEmpty(modelPath),
            runtime = "llama.cpp Vulkan (on-demand, 0 MB idle VRAM)",
            port = LocalAiPort,
            serverExe = srvExe,
            selectedModel = !string.IsNullOrEmpty(modelPath) ? Path.GetFileName(modelPath) : "",
            selectedModelPath = modelPath,
            modelSizeGb = modelGb,
            availableModels = models,
            gpuIdle = !gameActive,
            reason = string.IsNullOrEmpty(srvExe) ? "llama-server.exe not found."
                : (string.IsNullOrEmpty(modelPath) ? "No .gguf model found."
                    : (gameActive ? "A 3D game is currently active — AI paused to keep 100% VRAM/GPU free." : "Ready — spawns temporarily on :18080 and exits cleanly afterward."))
        };
    }

    public async Task<object> SummarizeFixesWithLocalAiAsync(string? exeName, string? gameName)
    {
        if (_overlay.IsGameCurrentlyActive())
            return new { ok = false, message = "A 3D game is currently running. Close the game first so local AI does not take GPU VRAM or cause stutter." };

        var (srvExe, modelPath, _) = LocateLocalAiAssets();
        if (string.IsNullOrEmpty(srvExe) || string.IsNullOrEmpty(modelPath))
            return new { ok = false, message = "llama-server.exe or a .gguf model was not found in GameTools\\LocalAI or configured ExtraAiModelDirs." };

        if (!await _aiLock.WaitAsync(0))
            return new { ok = false, message = "Another local AI summary is already running. Please wait a few seconds." };

        Process? spawned = null;
        var swTotal = Stopwatch.StartNew();
        try
        {
            // Gather grounded diagnostic report (PCGW + system health + recorded stats)
            var diagObj = await DiagnoseAndFindFixesAsync(exeName, gameName, true);
            string diagJson = JsonSerializer.Serialize(diagObj);
            using var doc = JsonDocument.Parse(diagJson);
            var r = doc.RootElement;

            string gName = r.TryGetProperty("gameName", out var gn) ? (gn.GetString() ?? "System") : "System";
            string bn = r.TryGetProperty("bottleneck", out var bnEl) ? (bnEl.GetString() ?? "") : "";
            int score = r.TryGetProperty("score", out var scEl) ? scEl.GetInt32() : 100;
            bool ac = r.TryGetProperty("antiCheat", out var acEl) && acEl.GetBoolean();

            var rec = !string.IsNullOrWhiteSpace(exeName) ? _overlay.GetRecordSnapshot(exeName) : null;
            string statsLine = rec != null
                ? $"AVG {F1(rec.AvgFps)} FPS, 1% Low {F1(rec.Low1Fps)}, 0.1% Low {F1(rec.Low01Fps)}, P99 {F2(rec.P99Ms)} ms, Stutters {F1(rec.StuttersPerMin)}/min, API {rec.Api}, Score {score}/100, Bottleneck: {bn}."
                : "No game capture yet (system-wide health summary).";

            var causeLines = new List<string>();
            if (r.TryGetProperty("causes", out var cs) && cs.ValueKind == JsonValueKind.Array)
                foreach (var c in cs.EnumerateArray().Take(6))
                    causeLines.Add($"- {c.GetProperty("title").GetString()}: {c.GetProperty("evidence").GetString()}");

            var fixLines = new List<string>();
            if (r.TryGetProperty("fixes", out var fx) && fx.ValueKind == JsonValueKind.Array)
                foreach (var f in fx.EnumerateArray().Take(6))
                    fixLines.Add($"- [{f.GetProperty("safety").GetString()}] {f.GetProperty("title").GetString()} ({f.GetProperty("impact").GetString()} impact)");

            string pcgwLine = "No PCGamingWiki data.";
            if (r.TryGetProperty("pcgw", out var pw) && pw.ValueKind == JsonValueKind.Object && pw.TryGetProperty("ok", out var pok) && pok.GetBoolean())
            {
                string eng = pw.TryGetProperty("engine", out var ee) ? (ee.GetString() ?? "") : "";
                string apis = pw.TryGetProperty("apis", out var ae) ? (ae.GetString() ?? "") : "";
                var secs = new List<string>();
                if (pw.TryGetProperty("sections", out var sa) && sa.ValueKind == JsonValueKind.Array)
                    foreach (var s in sa.EnumerateArray().Take(6)) secs.Add(s.GetString() ?? "");
                pcgwLine = $"Engine: {eng} | APIs: {apis} | PCGW Fix Sections: {string.Join(", ", secs)}";
            }

            // Dynamically report the user's real detected GPU, CPU threads & display (never hardcode owner rig on friend PCs!)
            var adapters = NativeGpuTelemetryReader.EnumerateAllAdapters()
                .Where(a => !a.Name.Contains("Microsoft Basic Render", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var primaryGpu = adapters.OrderByDescending(a => a.DedicatedVramBytes).FirstOrDefault();
            double primaryVramGb = Math.Round(primaryGpu.DedicatedVramBytes / (1024.0 * 1024.0 * 1024.0), 1);
            string gpuDesc = !string.IsNullOrWhiteSpace(primaryGpu.Name) ? $"{primaryGpu.Name} ({primaryVramGb:0.#} GB VRAM)" : "Windows Desktop GPU";
            var screenBounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            string hwLine = $"{Environment.ProcessorCount}-thread CPU, {gpuDesc}, {screenBounds.Width}x{screenBounds.Height} primary display";

            string prompt =
                $"Target: {gName} (Anti-Cheat: {(ac ? "YES — NO DLL injectors!" : "No")})\n" +
                $"Hardware: {hwLine}\n" +
                $"Measured: {statsLine}\n" +
                $"PCGamingWiki: {pcgwLine}\n" +
                $"Detected causes:\n{string.Join("\n", causeLines)}\n" +
                $"Available fixes:\n{string.Join("\n", fixLines)}\n\n" +
                "Write a crisp, practical action plan (4-6 short bullets, max 160 words). " +
                "Rank what to try first to maximize 1% Low smoothness without hurting performance or anti-cheat safety. " +
                "Do NOT invent benchmark numbers not listed above. Only recommend clearing shader cache if driver was just updated or glitches occur.";

            // Reuse existing server if listening on :18080, otherwise spawn temporarily and always stop in finally!
            var http = SharedLocalAiHttp;
            bool alreadyUp = false;
            try
            {
                using var hResp = await http.GetAsync($"http://127.0.0.1:{LocalAiPort}/health");
                alreadyUp = hResp.IsSuccessStatusCode;
            }
            catch { }

            var swLoad = Stopwatch.StartNew();
            if (!alreadyUp)
            {
                string vkDev = (adapters.Count >= 2 && adapters[0].DedicatedVramBytes < 2L * 1024 * 1024 * 1024 && adapters[1].DedicatedVramBytes >= 3L * 1024 * 1024 * 1024) ? "Vulkan1" : "Vulkan0";
                string args = $"-m \"{modelPath}\" --device {vkDev} --split-mode none -ngl all -c 4096 --host 127.0.0.1 --port {LocalAiPort} --reasoning off";
                var psi = new ProcessStartInfo
                {
                    FileName = srvExe,
                    Arguments = args,
                    WorkingDirectory = Path.GetDirectoryName(srvExe)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                spawned = Process.Start(psi);
                if (spawned == null) return new { ok = false, message = "Failed to start llama-server.exe." };
                spawned.OutputDataReceived += (_, _) => { };
                spawned.ErrorDataReceived += (_, _) => { };
                try { spawned.BeginOutputReadLine(); spawned.BeginErrorReadLine(); } catch { }

                bool ready = false;
                var deadline = DateTime.UtcNow.AddSeconds(25);
                while (DateTime.UtcNow < deadline && !spawned.HasExited)
                {
                    try
                    {
                        using var hr = await http.GetAsync($"http://127.0.0.1:{LocalAiPort}/health");
                        if (hr.IsSuccessStatusCode) { ready = true; break; }
                    }
                    catch { }
                    await Task.Delay(300);
                }
                if (!ready) return new { ok = false, message = "llama-server.exe did not become ready within 25s." };
            }
            swLoad.Stop();

            var reqObj = new
            {
                messages = new[]
                {
                    new { role = "system", content = "You are a concise PC gaming performance engineer. Give factual, hardware-specific stutter fixes in short bullet points." },
                    new { role = "user", content = prompt }
                },
                max_tokens = 380,
                temperature = 0.2,
                chat_template_kwargs = new { enable_thinking = false }
            };
            using var content = new StringContent(JsonSerializer.Serialize(reqObj), Encoding.UTF8, "application/json");
            using var resp = await http.PostAsync($"http://127.0.0.1:{LocalAiPort}/v1/chat/completions", content);
            if (!resp.IsSuccessStatusCode)
                return new { ok = false, message = $"llama-server returned HTTP {(int)resp.StatusCode}." };

            string rawResp = await resp.Content.ReadAsStringAsync();
            using var rDoc = JsonDocument.Parse(rawResp);
            string summary = rDoc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
            double tokPerSec = 0;
            if (rDoc.RootElement.TryGetProperty("timings", out var tim) && tim.TryGetProperty("predicted_per_second", out var pps))
                tokPerSec = Math.Round(pps.GetDouble(), 1);

            swTotal.Stop();
            _runner.Log("Local AI", $"Qwen3 summary for {gName} ({Path.GetFileName(modelPath)}, {tokPerSec} tok/s, {swTotal.ElapsedMilliseconds} ms)");
            return new
            {
                ok = true,
                model = Path.GetFileName(modelPath),
                runtime = "llama.cpp Vulkan0",
                port = LocalAiPort,
                tokPerSec,
                loadMs = swLoad.ElapsedMilliseconds,
                totalMs = swTotal.ElapsedMilliseconds,
                vramFreed = spawned != null,
                summary
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Local AI error: {ex.Message}" };
        }
        finally
        {
            if (spawned != null)
            {
                try { if (!spawned.HasExited) spawned.Kill(true); } catch { }
                try { spawned.Dispose(); } catch { }
            }
            _aiLock.Release();
        }
    }

    private static (string srvExe, string modelPath, List<string> models) LocateLocalAiAssets()
    {
        string docs = UniversalPlatformResolver.MyDocumentsDir;
        var srvCandidates = new List<string>
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\llama-vulkan\llama-server.exe"),
            Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\llama-cuda\llama-server.exe"),
            Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\llama-cpu\llama-server.exe"),
            Path.Combine(docs, @"LocalAI\llama-vulkan\llama-server.exe")
        };
        foreach (var extra in PcProfileManager.Current.ExtraAiModelDirs)
        {
            string? parent = Path.GetDirectoryName(UniversalPlatformResolver.ExpandPortableTokens(extra).TrimEnd('\\', '/'));
            if (!string.IsNullOrWhiteSpace(parent))
                srvCandidates.Add(Path.Combine(parent, @"llama\llama-server.exe"));
        }
        string? pmLlama = UniversalPlatformResolver.FindViaPackageManagersAndPath("llama-server.exe", "ggml.llamacpp*");
        if (!string.IsNullOrWhiteSpace(pmLlama)) srvCandidates.Add(pmLlama);

        string srv = srvCandidates.FirstOrDefault(File.Exists) ?? "";

        var modelDirs = new List<string>();
        foreach (var extra in PcProfileManager.Current.ExtraAiModelDirs)
        {
            string exp = UniversalPlatformResolver.ExpandPortableTokens(extra);
            if (!string.IsNullOrWhiteSpace(exp)) modelDirs.Add(exp);
        }
        modelDirs.Add(Path.Combine(ProcessRunner.GameToolsDir, @"LocalAI\models"));
        modelDirs.Add(Path.Combine(docs, @"LocalAI\models"));
        modelDirs.Add(Path.Combine(UniversalPlatformResolver.UserProfileDir, @".lmstudio\models"));
        modelDirs.Add(Path.Combine(UniversalPlatformResolver.LocalAppDataDir, @"llama.cpp\cache"));
        var found = new List<string>();
        foreach (var d in modelDirs)
        {
            if (!Directory.Exists(d)) continue;
            try { found.AddRange(Directory.EnumerateFiles(d, "*.gguf", SearchOption.TopDirectoryOnly)); } catch { }
        }
        found = found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Prefer Qwen3-8B > largest non-0.6B > fallback first
        string best = found.FirstOrDefault(f => Path.GetFileName(f).Contains("Qwen3-8B", StringComparison.OrdinalIgnoreCase))
            ?? found.FirstOrDefault(f => !Path.GetFileName(f).Contains("0.6B", StringComparison.OrdinalIgnoreCase))
            ?? found.FirstOrDefault() ?? "";
        var names = new List<string>();
        foreach (var f in found)
        {
            string? fn = Path.GetFileName(f);
            if (!string.IsNullOrEmpty(fn)) names.Add(fn);
        }
        return (srv, best, names);
    }

    public object GetIniTweaksReport(string exeName, string gameName, string? overrideIniPath)
    {
        bool ac = !string.IsNullOrEmpty(gameName + exeName) && OnlineAntiCheatRx.IsMatch(gameName + " " + exeName);
        if (ac) return new { ok = true, antiCheat = true, tweaks = Array.Empty<object>() };
        return new { ok = true, antiCheat = false, tweaks = ScanGameIniTweaks(exeName, gameName, overrideIniPath) };
    }

    private sealed record IniTweakCandidate(string Path, string FileName, string Key, string OldValue, string NewValue, string Label, string Benefit);

    private static List<IniTweakCandidate> ScanGameIniTweaks(string exeName, string gameName, string? overrideIniPath)
    {
        var results = new List<IniTweakCandidate>();
        var files = new List<string>();
        if (!string.IsNullOrWhiteSpace(overrideIniPath) && File.Exists(overrideIniPath))
        {
            files.Add(overrideIniPath);
        }
        else
        {
            string stem = Path.GetFileNameWithoutExtension(exeName);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidateDirs = new[]
            {
                Path.Combine(local, stem, "Saved", "Config", "Windows"),
                Path.Combine(local, stem, "Saved", "Config", "WindowsNoEditor"),
                Path.Combine(local, gameName, "Saved", "Config", "Windows"),
                Path.Combine(local, gameName, "Saved", "Config", "WindowsNoEditor"),
                Path.Combine(docs, "My Games", gameName),
                Path.Combine(docs, "My Games", stem),
                Path.Combine(docs, gameName)
            };
            foreach (var d in candidateDirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(d)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(d, "*.ini").Where(x => Path.GetFileName(x) is "GameUserSettings.ini" or "Engine.ini" or "settings.ini" or "user.ini").Take(4))
                        files.Add(f);
                }
                catch { }
            }
        }

        var rules = new (Regex Rx, string Key, string NewVal, string Label, string Benefit)[]
        {
            (new(@"^\s*(r\.MotionBlurQuality)\s*=\s*([1-9]\d*)", RegexOptions.Multiline | RegexOptions.IgnoreCase), "r.MotionBlurQuality", "0", "Disable Motion Blur", "Sharper camera panning & zero smear."),
            (new(@"^\s*(r\.DepthOfFieldQuality)\s*=\s*([1-9]\d*)", RegexOptions.Multiline | RegexOptions.IgnoreCase), "r.DepthOfFieldQuality", "0", "Disable Depth of Field", "Cleaner image & slight GPU savings."),
            (new(@"^\s*(r\.SceneColorFringeQuality)\s*=\s*([1-9]\d*)", RegexOptions.Multiline | RegexOptions.IgnoreCase), "r.SceneColorFringeQuality", "0", "Disable Chromatic Aberration", "Removes color fringing on OLED edges."),
            (new(@"^\s*(r\.Tonemapper\.GrainQuantization)\s*=\s*([1-9]\d*)", RegexOptions.Multiline | RegexOptions.IgnoreCase), "r.Tonemapper.GrainQuantization", "0", "Disable Film Grain", "Cleaner dark tones & less noise."),
            (new(@"^\s*(bMotionBlur)\s*=\s*(True|1)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase), "bMotionBlur", "False", "Disable Motion Blur", "Sharper motion clarity."),
            (new(@"^\s*(FrameRateLimit)\s*=\s*(0\.0+|0)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase), "FrameRateLimit", "230.000000", "Set UE VRR Frame Cap (230)", "Keeps frames inside 240 Hz VRR window.")
        };

        foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if ((File.GetAttributes(f) & FileAttributes.ReadOnly) != 0) continue;
                string txt = File.ReadAllText(f);
                foreach (var r in rules)
                {
                    var m = r.Rx.Match(txt);
                    if (m.Success)
                        results.Add(new IniTweakCandidate(f, Path.GetFileName(f), m.Groups[1].Value, m.Groups[2].Value, r.NewVal, r.Label, r.Benefit));
                }
            }
            catch { }
        }
        return results;
    }

    private (bool ok, string msg) ApplyIniTweakSafe(string iniPath, string key, string newValue, out string backupPath, out string oldValue)
    {
        backupPath = ""; oldValue = "";
        if (string.IsNullOrWhiteSpace(iniPath) || !File.Exists(iniPath))
            return (false, $"INI file not found: {iniPath}");
        if (!iniPath.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
            return (false, "Only plain-text .ini files may be edited safely.");
        if ((File.GetAttributes(iniPath) & FileAttributes.ReadOnly) != 0)
            return (false, $"INI file is Read-Only (HDR/protected): {Path.GetFileName(iniPath)}");
        if (string.IsNullOrWhiteSpace(key) || !Regex.IsMatch(key, @"^[A-Za-z0-9_.]+$"))
            return (false, "Invalid INI key name.");

        string txt = File.ReadAllText(iniPath);
        var rx = new Regex($@"^(\s*{Regex.Escape(key)}\s*=\s*)([^\r\n]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var m = rx.Match(txt);
        if (!m.Success) return (false, $"Key '{key}' not found in {Path.GetFileName(iniPath)}.");
        oldValue = m.Groups[2].Value.Trim();

        Directory.CreateDirectory(_iniBackupDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        backupPath = Path.Combine(_iniBackupDir, $"{Path.GetFileNameWithoutExtension(iniPath)}-{stamp}.bak");
        File.Copy(iniPath, backupPath, true);

        string updated = rx.Replace(txt, $"${{1}}{newValue}", 1);
        File.WriteAllText(iniPath, updated, new UTF8Encoding(false));
        return (true, $"Updated {key}: {oldValue} → {newValue} in {Path.GetFileName(iniPath)} (backup saved, Undoable).");
    }

    private static string? ReadExistingRtssCap(string exeName)
    {
        try
        {
            string cfgName = exeName.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase) ? exeName : exeName + ".cfg";
            string rtssFile = Path.Combine(ProcessRunner.GameToolsDir, "rtss-caps.json");
            if (!File.Exists(rtssFile)) return null;
            var root = JsonNode.Parse(File.ReadAllText(rtssFile))?.AsObject();
            var hit = root?["caps"]?.AsArray()?.OfType<JsonObject>()
                .FirstOrDefault(c => string.Equals(c["file"]?.GetValue<string>(), cfgName, StringComparison.OrdinalIgnoreCase));
            return hit?.ToJsonString();
        }
        catch { return null; }
    }

    private static void RestoreRtssCap(string exeName, string? oldEntryJson)
    {
        string cfgName = exeName.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase) ? exeName : exeName + ".cfg";
        string rtssFile = Path.Combine(ProcessRunner.GameToolsDir, "rtss-caps.json");
        if (!File.Exists(rtssFile)) return;
        var root = JsonNode.Parse(File.ReadAllText(rtssFile))!.AsObject();
        var caps = root["caps"]!.AsArray();
        var cur = caps.OfType<JsonObject>().FirstOrDefault(c => string.Equals(c["file"]?.GetValue<string>(), cfgName, StringComparison.OrdinalIgnoreCase));
        if (cur != null) caps.Remove(cur);
        if (!string.IsNullOrWhiteSpace(oldEntryJson))
        {
            var restored = JsonNode.Parse(oldEntryJson);
            if (restored != null) caps.Add(restored);
        }
        string serialized = root.ToJsonString(UccJson.Indented);
        var utf8NoBom = new UTF8Encoding(false);
        File.WriteAllText(rtssFile, serialized, utf8NoBom);
        try
        {
            string sysState = Path.Combine(ProcessRunner.GameToolsDir, "SystemState");
            string sysRtss = Path.Combine(sysState, "rtss");
            if (Directory.Exists(sysState)) File.WriteAllText(Path.Combine(sysState, "rtss-caps.json"), serialized, utf8NoBom);
            if (Directory.Exists(sysRtss)) File.WriteAllText(Path.Combine(sysRtss, "rtss-caps.json"), serialized, utf8NoBom);
        }
        catch { }
    }
}
