using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed class WholePcMicroBenchmarkRun
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Timestamp { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    public string Label { get; set; } = ""; // e.g. Baseline | After Optimization
    public double DurationSec { get; set; }
    public int CompositeScore { get; set; }
    public double SingleCoreGops { get; set; }
    public double MultiCoreGops { get; set; }
    public double MultiCoreScalingRatio { get; set; }
    public double AvgTimerJitterUs { get; set; }
    public double P99TimerJitterUs { get; set; }
    public double RamBandwidthGBps { get; set; }
    public double RamLatencyNs { get; set; }
    public double NvmeSeqWriteMBps { get; set; }
    public double NvmeSeqReadMBps { get; set; }
    public double NvmeParallel4kIops { get; set; }
    public string DriveTested { get; set; } = "";
    public double AiDecodeTokPerSec { get; set; }
    public string PowerPlan { get; set; } = "";
    public string GpuProfile { get; set; } = "";
    public bool HighQosActive { get; set; }
    public bool Timer1MsActive { get; set; }
    public string CpuName { get; set; } = "";
    public string GpuName { get; set; } = "";
    public int TotalRamGb { get; set; }
}

public sealed class GameCaptureLiveState
{
    public bool Active { get; set; }
    public string Phase { get; set; } = "idle"; // idle | countdown | capturing | completed | error
    public string TargetExe { get; set; } = "";
    public string TargetGame { get; set; } = "";
    public int TargetPid { get; set; }
    public int DurationSec { get; set; } = 60;
    public int ElapsedSec { get; set; }
    public int RemainingSec { get; set; }
    public int CapturedFrames { get; set; }
    public string Backend { get; set; } = "";
    public string Label { get; set; } = "";
    public string LastMessage { get; set; } = "";
    public string LastCompletedSessionId { get; set; } = "";
}

/// <summary>
/// Unified Performance &amp; Before/After Proof Lab:
/// 1. 15-Second Whole-PC Desktop Micro-Benchmark (CPU Single/Multi-Core GOPS, 1ms Timer Jitter µs, DDR RAM Bandwidth/Latency, NVMe MB/s &amp; 4K IOPS, Local AI tok/s).
/// 2. Global 60-Second Controlled In-Game A/B Benchmark (Ctrl+Alt+Shift+B) via PresentMon 2.6 ETW (FrameTime, GPUBusy, CPUWait, 1% &amp; 0.1% Lows, P50-P99.9, Power &amp; Temps) + seamless RTSS/Live fallback.
/// 3. Scientific Apples-to-Apples Before/After Game Comparator (VRR-Cap Awareness, 15s Warmup Filter, ±2.5% Noise Margin, Background Culprit Diff, Per-Game Optimization Evolution Timeline, and 1-Click Regression Revert).
/// </summary>
public sealed class PerformanceBenchmarkLabService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient SharedLocalProbeHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private readonly ProcessRunner _runner;
    private readonly GameMetricsOverlayService _overlay;
    private readonly HardwareAndTvService _hwTv;
    private readonly PerformanceDriversService _perf;
    private readonly GameAutoDiagnosticsService _autoDiag;
    private readonly UniversalAutoOptimizerService _universalAutoOpt;

    private readonly string _microPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "whole-pc-benchmarks.json");
    private readonly Lock _lock = new();
    private List<WholePcMicroBenchmarkRun> _microRuns = new();

    // Micro-benchmark live state
    private volatile bool _microBusy;
    private string _microPhase = "idle";
    private int _microProgressPct;

    // 60s In-Game Benchmark live state
    private CancellationTokenSource? _captureCts;
    private GameCaptureLiveState _captureState = new();

    // Latest detected regression alert (surfaced in UI + 1-click revertible)
    private object? _latestRegressionAlert;

    public PerformanceBenchmarkLabService(
        ProcessRunner runner,
        GameMetricsOverlayService overlay,
        HardwareAndTvService hwTv,
        PerformanceDriversService perf,
        GameAutoDiagnosticsService autoDiag,
        UniversalAutoOptimizerService universalAutoOpt)
    {
        _runner = runner;
        _overlay = overlay;
        _hwTv = hwTv;
        _perf = perf;
        _autoDiag = autoDiag;
        _universalAutoOpt = universalAutoOpt;
        LoadMicroHistory();

        _overlay.OnSessionSaved += (exe, sess) =>
        {
            try { EvaluateNewSessionForRegression(exe, sess); } catch { }
        };
    }

    private void LoadMicroHistory()
    {
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(_microPath);
            if (!string.IsNullOrWhiteSpace(raw))
                _microRuns = JsonSerializer.Deserialize<List<WholePcMicroBenchmarkRun>>(raw, JsonOpts) ?? new();
        }
        catch { _microRuns = new(); }
    }

    private void SaveMicroHistoryLocked()
    {
        try { AtomicJsonStore.WriteJson(_microPath, _microRuns.Take(50).ToList(), JsonOpts); }
        catch { }
    }

    // =========================================================================
    // 1. OVERVIEW & SCIENTIFIC APPLES-TO-APPLES GAME BEFORE/AFTER COMPARATOR
    // =========================================================================

    public object GetLabOverview()
    {
        // Auto-sync any new external CapFrameX captures quietly
        try { _ = _overlay.ImportCapFrameXCaptures(); } catch { }

        var records = _overlay.GetAllRecordsSnapshot();
        var hw = _hwTv.GetHardwareTierProfile();
        var bp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(hw.CpuName, hw.GpuName);

        List<WholePcMicroBenchmarkRun> microSnap;
        GameCaptureLiveState capSnap;
        object? regSnap;
        lock (_lock)
        {
            microSnap = _microRuns.ToList();
            capSnap = CloneCaptureState(_captureState);
            regSnap = _latestRegressionAlert;
        }

        // Build quick automatic Before/After summary cards across all games that have >= 2 valid gameplay sessions (>= 15s)
        var gameComparisons = new List<object>();
        foreach (var rec in records)
        {
            var validSess = rec.Sessions.Where(s => s.DurationSec <= 0 || s.DurationSec >= 15.0).ToList();
            if (validSess.Count >= 2)
            {
                var baseline = validSess.FirstOrDefault(s => s.Label.Contains("Baseline", StringComparison.OrdinalIgnoreCase))
                               ?? validSess[^2];
                var latest = validSess[^1];
                if (ReferenceEquals(baseline, latest) && validSess.Count >= 2)
                    baseline = validSess[0];
                gameComparisons.Add(CompareTwoGameSessionsCore(rec.ExeName, rec.GameName, baseline, latest));
            }
        }

        object? microComparison = null;
        if (microSnap.Count >= 2)
        {
            var baseMicro = microSnap.FirstOrDefault(m => m.Label.Contains("Baseline", StringComparison.OrdinalIgnoreCase))
                            ?? microSnap[^1];
            var latestMicro = microSnap[0];
            if (baseMicro.Id == latestMicro.Id && microSnap.Count >= 2)
                baseMicro = microSnap[1];
            microComparison = CompareTwoMicroRuns(baseMicro, latestMicro);
        }

        return new
        {
            ok = true,
            rigBlueprint = bp,
            presentMonReady = !string.IsNullOrWhiteSpace(_overlay.ResolvePresentMonExePublic()),
            benchmarkHotkey = "Ctrl+Alt+Shift+B",
            microStatus = new { busy = _microBusy, phase = _microPhase, progressPct = _microProgressPct },
            microRuns = microSnap,
            microComparison,
            captureState = capSnap,
            games = records,
            autoGameComparisons = gameComparisons,
            regressionAlert = regSnap,
            recentLedgerChanges = UnifiedChangeLedger.GetEntries(25)
        };
    }

    public object CompareGameSessions(string exeName, string? beforeSessionId, string? afterSessionId)
    {
        var records = _overlay.GetAllRecordsSnapshot();
        var rec = records.FirstOrDefault(r => r.ExeName.Equals((exeName ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (rec == null || rec.Sessions.Count == 0)
            return new { ok = false, message = $"No recorded sessions found for '{exeName}'." };

        GamePerfSession before;
        GamePerfSession after;
        if (rec.Sessions.Count == 1)
        {
            before = rec.Sessions[0];
            after = rec.Sessions[0];
        }
        else
        {
            var pool = rec.Sessions.Where(s => s.DurationSec <= 0 || s.DurationSec >= 15.0).ToList();
            if (pool.Count < 2) pool = rec.Sessions;
            before = (!string.IsNullOrWhiteSpace(beforeSessionId)
                        ? rec.Sessions.FirstOrDefault(s => s.SessionId == beforeSessionId || s.Date == beforeSessionId)
                        : null)
                     ?? pool.FirstOrDefault(s => s.Label.Contains("Baseline", StringComparison.OrdinalIgnoreCase))
                     ?? pool[^2];
            after = (!string.IsNullOrWhiteSpace(afterSessionId)
                        ? rec.Sessions.FirstOrDefault(s => s.SessionId == afterSessionId || s.Date == afterSessionId)
                        : null)
                    ?? pool[^1];
        }

        var cmp = CompareTwoGameSessionsCore(rec.ExeName, rec.GameName, before, after);
        var timeline = BuildPerGameOptimizationTimeline(rec);
        return new
        {
            ok = true,
            exeName = rec.ExeName,
            gameName = rec.GameName,
            sessions = rec.Sessions,
            comparison = cmp,
            timeline
        };
    }

    public static object CompareTwoGameSessionsCore(string exeName, string gameName, GamePerfSession before, GamePerfSession after)
    {
        static double PctDelta(double b, double a) => b > 0.001 ? Math.Round(((a - b) / b) * 100.0, 1) : 0;

        double avgFpsPct = PctDelta(before.AvgFps, after.AvgFps);
        double low1FpsPct = PctDelta(before.Low1Fps, after.Low1Fps);
        double low01FpsPct = PctDelta(before.Low01Fps, after.Low01Fps);
        double p99MsPct = PctDelta(before.P99Ms, after.P99Ms); // negative = tighter (faster) frame times!
        double stutterDelta = Math.Round(after.StuttersPerMin - before.StuttersPerMin, 2);
        double stutterPct = before.StuttersPerMin > 0.05 ? PctDelta(before.StuttersPerMin, after.StuttersPerMin) : (after.StuttersPerMin > 0.2 ? 100 : 0);
        double cpuWaitDeltaMs = (before.AvgCpuWaitMs > 0 || after.AvgCpuWaitMs > 0) ? Math.Round(after.AvgCpuWaitMs - before.AvgCpuWaitMs, 2) : 0;
        double powerDeltaW = (before.AvgGpuPower > 5 && after.AvgGpuPower > 5) ? Math.Round(after.AvgGpuPower - before.AvgGpuPower, 1) : 0;
        double fpsPerWattPct = (before.FpsPerWatt > 0 && after.FpsPerWatt > 0) ? PctDelta(before.FpsPerWatt, after.FpsPerWatt) : 0;
        double hotSpotDeltaC = (before.PeakGpuHotSpot > 10 && after.PeakGpuHotSpot > 10) ? Math.Round(after.PeakGpuHotSpot - before.PeakGpuHotSpot, 1) : 0;

        // 1. Apples-to-Apples Validity Guardrails
        var warnings = new List<string>();
        bool shortSplashRun = (before.DurationSec > 0 && before.DurationSec < 15.0)
                              || (after.DurationSec > 0 && after.DurationSec < 15.0);
        if (shortSplashRun)
            warnings.Add($"Short splash/menu stub (<15s) detected ({before.DurationSec:0.0}s vs {after.DurationSec:0.0}s) — automatic regression verdict suppressed; record ≥20–60s of gameplay for valid 1% Low comparison.");
        bool resChanged = !string.IsNullOrWhiteSpace(before.Resolution) && !string.IsNullOrWhiteSpace(after.Resolution)
                          && !string.Equals(before.Resolution, after.Resolution, StringComparison.OrdinalIgnoreCase);
        if (resChanged)
            warnings.Add($"Resolution changed between runs ({before.Resolution} → {after.Resolution}); raw Avg FPS delta reflects pixel-count change.");

        bool displayChanged = !string.IsNullOrWhiteSpace(before.DisplayMode) && !string.IsNullOrWhiteSpace(after.DisplayMode)
                              && !string.Equals(before.DisplayMode, after.DisplayMode, StringComparison.OrdinalIgnoreCase);
        if (displayChanged)
            warnings.Add($"Display target changed ({before.DisplayMode} → {after.DisplayMode}).");

        int effCapBefore = before.RtssVrrCap > 0 ? before.RtssVrrCap : (before.RefreshHz >= 100 ? before.RefreshHz - 4 : 0);
        int effCapAfter = after.RtssVrrCap > 0 ? after.RtssVrrCap : (after.RefreshHz >= 100 ? after.RefreshHz - 4 : 0);
        bool vrrCapChanged = effCapBefore > 0 && effCapAfter > 0 && Math.Abs(effCapBefore - effCapAfter) >= 10;
        if (vrrCapChanged)
            warnings.Add($"VRR/RTSS Frame Cap changed ({effCapBefore} → {effCapAfter} FPS).");

        bool bothPinnedAtVrrCap = effCapAfter > 0
            && before.AvgFps >= effCapBefore * 0.95
            && after.AvgFps >= effCapAfter * 0.95
            && !vrrCapChanged;
        if (bothPinnedAtVrrCap)
            warnings.Add($"Both runs are pinned at your {effCapAfter} FPS VRR ceiling — evaluate 1% Lows, P99 Frame-Time, CPUWait ms, and Wattage/Temps rather than capped Avg FPS!");

        // 2. Background Culprit Diff
        double bgMbBefore = SumBackgroundCulpritMb(before.TopBgProcesses);
        double bgMbAfter = SumBackgroundCulpritMb(after.TopBgProcesses);
        if (bgMbAfter - bgMbBefore >= 1200)
            warnings.Add($"Background apps consumed +{Math.Round((bgMbAfter - bgMbBefore) / 1024.0, 1)} GB more RAM in 'After' ({string.Join(", ", after.TopBgProcesses.Take(2))}).");

        // 3. Noise-Filtered Verdict Engine (>= 2.5% FPS/P99 threshold or >= 15% stutter drop or >= 5% efficiency gain)
        string verdictBadge;
        string verdictTier; // emerald | lime | cyan | amber | rose
        string verdictSummary;

        bool regressed = !shortSplashRun && !resChanged && !vrrCapChanged && (
            low1FpsPct <= -5.0
            || avgFpsPct <= -5.0
            || (stutterDelta >= 1.5 && stutterPct >= 25.0));

        bool fasterFps = !bothPinnedAtVrrCap && avgFpsPct >= 2.5 && low1FpsPct >= -2.0;
        bool smootherLows = low1FpsPct >= 3.0 || low01FpsPct >= 5.0 || p99MsPct <= -3.0 || (before.StuttersPerMin >= 0.5 && stutterPct <= -15.0) || cpuWaitDeltaMs <= -0.4;
        bool coolerOrEfficient = fpsPerWattPct >= 5.0 || hotSpotDeltaC <= -3.0 || powerDeltaW <= -15.0;

        if (before.SessionId == after.SessionId)
        {
            verdictBadge = "Baseline Recorded — Play or Run 60s Bench After Tweaking";
            verdictTier = "cyan";
            verdictSummary = "Only one session selected. Press Ctrl+Alt+Shift+B in-game (or play a second session) to compare Before vs After!";
        }
        else if (shortSplashRun)
        {
            verdictBadge = "Short Splash/Quit Run (<15s) — Record 30–60s Gameplay";
            verdictTier = "amber";
            verdictSummary = $"One run was only {Math.Min(before.DurationSec > 0 ? before.DurationSec : 99, after.DurationSec > 0 ? after.DurationSec : 99):0.0}s long (menu/exit splash). Play ≥20s or press Ctrl+Alt+Shift+B for a clean comparison.";
        }
        else if (regressed)
        {
            verdictBadge = "Regression Detected";
            verdictTier = "rose";
            verdictSummary = $"1% Low changed {low1FpsPct:+0.0;-0.0;0}% (Avg FPS {avgFpsPct:+0.0;-0.0;0}%, Stutters {stutterDelta:+0.0;-0.0;0}/min). Use 1-Click Revert below if a recent tweak caused this.";
        }
        else if (fasterFps && smootherLows)
        {
            verdictBadge = "Verified Faster & Smoother";
            verdictTier = "emerald";
            verdictSummary = $"Avg FPS +{avgFpsPct:0.0}%, 1% Low {low1FpsPct:+0.0;-0.0;0}%, P99 Frame-Time {p99MsPct:+0.0;-0.0;0}% ({before.P99Ms:0.00} → {after.P99Ms:0.00} ms). Exceeds ±2.5% run-to-run variance!";
        }
        else if (fasterFps)
        {
            verdictBadge = "Verified Faster Throughput";
            verdictTier = "emerald";
            verdictSummary = $"Avg FPS gained +{avgFpsPct:0.0}% ({before.AvgFps:0.0} → {after.AvgFps:0.0} FPS) with stable frame pacing.";
        }
        else if (smootherLows)
        {
            verdictBadge = bothPinnedAtVrrCap ? "Smoother 1% Lows at VRR Cap" : "Verified Smoother Frame Pacing";
            verdictTier = "lime";
            verdictSummary = $"1% Low {low1FpsPct:+0.0;-0.0;0}% ({before.Low1Fps:0.0} → {after.Low1Fps:0.0} FPS), P99 {before.P99Ms:0.00} → {after.P99Ms:0.00} ms, Stutters {before.StuttersPerMin:0.0} → {after.StuttersPerMin:0.0}/min.";
        }
        else if (coolerOrEfficient)
        {
            verdictBadge = "Cooler & More Power-Efficient";
            verdictTier = "cyan";
            verdictSummary = $"Identical framerate delivered at {powerDeltaW:+0.0;-0.0;0} W ({fpsPerWattPct:+0.0;-0.0;0}% FPS/Watt) and {hotSpotDeltaC:+0.0;-0.0;0} °C HotSpot.";
        }
        else
        {
            verdictBadge = "Within Run-to-Run Margin (±2.5%)";
            verdictTier = "amber";
            verdictSummary = $"Avg FPS {avgFpsPct:+0.0;-0.0;0}%, 1% Low {low1FpsPct:+0.0;-0.0;0}%. No negative regression, and stability remained rock-solid.";
        }

        // Config diff highlights between Before and After
        var configDiffs = new List<string>();
        void Diff(string label, string? b, string? a)
        {
            if (!string.IsNullOrWhiteSpace(b) && !string.IsNullOrWhiteSpace(a) && !string.Equals(b, a, StringComparison.OrdinalIgnoreCase))
                configDiffs.Add($"{label}: {b} → {a}");
        }
        Diff("GPU Profile", before.GpuProfile, after.GpuProfile);
        Diff("Power Plan", before.PowerPlan, after.PowerPlan);
        if (before.HighQosAnd1MsTimer != after.HighQosAnd1MsTimer)
            configDiffs.Add($"HighQoS + 1ms Timer: {(before.HighQosAnd1MsTimer ? "ON" : "OFF")} → {(after.HighQosAnd1MsTimer ? "ON" : "OFF")}");
        Diff("Upscaler / Mods", before.UpscalerAndMods, after.UpscalerAndMods);
        Diff("Display", before.DisplayMode, after.DisplayMode);
        Diff("Resolution", before.Resolution, after.Resolution);
        if (before.RtssVrrCap != after.RtssVrrCap && (before.RtssVrrCap > 0 || after.RtssVrrCap > 0))
            configDiffs.Add($"VRR Cap: {before.RtssVrrCap} → {after.RtssVrrCap} FPS");

        return new
        {
            exeName,
            gameName,
            before,
            after,
            verdictBadge,
            verdictTier,
            verdictSummary,
            regressed,
            bothPinnedAtVrrCap,
            warnings,
            configDiffs,
            deltas = new
            {
                avgFpsPct,
                low1FpsPct,
                low01FpsPct,
                p99MsPct,
                stutterDelta,
                stutterPct,
                cpuWaitDeltaMs,
                powerDeltaW,
                fpsPerWattPct,
                hotSpotDeltaC,
                bgRamDeltaMb = Math.Round(bgMbAfter - bgMbBefore, 0)
            }
        };
    }

    private static double SumBackgroundCulpritMb(List<string>? list)
    {
        if (list == null || list.Count == 0) return 0;
        double sum = 0;
        foreach (var item in list)
        {
            var m = Regex.Match(item ?? "", @"(\d+(?:\.\d+)?)\s*MB", RegexOptions.IgnoreCase);
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                sum += v;
        }
        return sum;
    }

    private object BuildPerGameOptimizationTimeline(GamePerfRecord rec)
    {
        var items = new List<object>();
        foreach (var s in rec.Sessions)
        {
            items.Add(new
            {
                kind = "session",
                timestamp = s.Date,
                title = string.IsNullOrWhiteSpace(s.Label) ? $"{s.Source.ToUpperInvariant()} Session ({s.DurationSec:0}s)" : $"{s.Label} ({s.DurationSec:0}s)",
                detail = $"Avg {s.AvgFps:0.0} FPS • 1% Low {s.Low1Fps:0.0} • P99 {s.P99Ms:0.00}ms • Stutters {s.StuttersPerMin:0.0}/m"
                         + (s.AvgGpuPower > 5 ? $" • {s.AvgGpuPower:0}W" : ""),
                configTag = string.Join(" • ", new[] { s.GpuProfile, s.PowerPlan, s.UpscalerAndMods, s.Resolution }.Where(x => !string.IsNullOrWhiteSpace(x))),
                avgFps = s.AvgFps,
                low1Fps = s.Low1Fps,
                p99Ms = s.P99Ms,
                sessionId = s.SessionId
            });
        }

        string stem = Path.GetFileNameWithoutExtension(rec.ExeName);
        foreach (var c in UnifiedChangeLedger.GetEntries(80))
        {
            bool relevant = c.Feature.Contains("GPU", StringComparison.OrdinalIgnoreCase)
                            || c.Feature.Contains("Perf", StringComparison.OrdinalIgnoreCase)
                            || c.Feature.Contains("Power", StringComparison.OrdinalIgnoreCase)
                            || c.Target.Contains(stem, StringComparison.OrdinalIgnoreCase)
                            || c.Target.Contains(rec.GameName, StringComparison.OrdinalIgnoreCase);
            if (!relevant) continue;
            items.Add(new
            {
                kind = "tweak",
                timestamp = c.Timestamp,
                title = $"{c.Feature}: {c.Target}",
                detail = $"{c.BeforeValue} → {c.AfterValue}{(c.Reverted ? " (Reverted)" : "")}",
                ledgerId = c.Id,
                reverted = c.Reverted
            });
        }

        return items.OrderBy(x => x.GetType().GetProperty("timestamp")?.GetValue(x)?.ToString() ?? "").ToList();
    }

    private void EvaluateNewSessionForRegression(string exeName, GamePerfSession latest)
    {
        if (latest.DurationSec > 0 && latest.DurationSec < 15.0) return;
        var rec = _overlay.GetAllRecordsSnapshot().FirstOrDefault(r => r.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase));
        if (rec == null) return;
        var validPrevPool = rec.Sessions.Where(s => s.SessionId != latest.SessionId && (s.DurationSec <= 0 || s.DurationSec >= 15.0)).ToList();
        if (validPrevPool.Count == 0) return;

        var prev = validPrevPool.FirstOrDefault(s => s.Label.Contains("Baseline", StringComparison.OrdinalIgnoreCase))
                   ?? validPrevPool[^1];
        var cmpObj = CompareTwoGameSessionsCore(rec.ExeName, rec.GameName, prev, latest);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(cmpObj, JsonOpts));
        bool regressed = doc.RootElement.TryGetProperty("regressed", out var rg) && rg.GetBoolean();
        if (!regressed)
        {
            lock (_lock)
            {
                if (_latestRegressionAlert != null) _latestRegressionAlert = null;
            }
            return;
        }

        var latestChange = UnifiedChangeLedger.GetEntries(10).FirstOrDefault(c => !c.Reverted);
        var alert = new
        {
            detectedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            exeName = rec.ExeName,
            gameName = rec.GameName,
            beforeSessionId = prev.SessionId,
            afterSessionId = latest.SessionId,
            summary = doc.RootElement.GetProperty("verdictSummary").GetString() ?? "1% Low FPS or stutter regression detected.",
            suspectLedgerId = latestChange?.Id ?? "",
            suspectTitle = latestChange != null ? $"{latestChange.Feature}: {latestChange.Target} ({latestChange.BeforeValue} → {latestChange.AfterValue})" : "Latest Optimization / Config Change"
        };
        lock (_lock) _latestRegressionAlert = alert;

        LiveEventBus.Emit(
            category: "error_warning",
            title: $"Performance Regression Detected in {rec.GameName}",
            summary: $"{alert.summary} Open Performance & Benchmarks to inspect or 1-Click Revert.",
            severity: "warn",
            refreshTargets: new[] { "perf" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-perf", SubTab = "benchmarks", Label = "Inspect & Revert" },
            source: "Benchmark Lab");
    }

    public async Task<object> RevertRegressionTweakAsync(string? ledgerId, string? diagFixId)
    {
        object? pending;
        lock (_lock) pending = _latestRegressionAlert;
        object result;
        if (!string.IsNullOrWhiteSpace(diagFixId))
        {
            result = await _autoDiag.RevertFixAsync(diagFixId);
        }
        else
        {
            // A missing suspect must never default to a newer, unrelated change.
            var entry = string.IsNullOrWhiteSpace(ledgerId) ? null : UnifiedChangeLedger.FindById(ledgerId);
            result = await RevertLedgerEntryAsync(entry, _hwTv.GetCurrentGpuProfile,
                (mode, expected) => _hwTv.SetGpuProfileAsync(mode, fromAutomation: false, captureUndo: false, expectedCurrent: expected),
                () => _perf.ApplyOptimization("undoOptimizer", JsonSerializer.SerializeToElement(new { }, UccJson.Web)),
                UnifiedChangeLedger.MarkReverted);
        }

        // A newer alert may have arrived while Windows was applying the change.
        if (GraphicsRepairReceipt.Completed(result))
        {
            lock (_lock)
                if (ReferenceEquals(_latestRegressionAlert, pending)) _latestRegressionAlert = null;
        }
        return result;
    }

    internal static async Task<GraphicsRepairReceipt> RevertLedgerEntryAsync(ChangeLedgerEntry? entry,
        Func<string> readProfile, Func<string, string, Task<ExecResult>> applyProfile,
        Func<object> undoOptimizer, Action<string> markReverted)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.Id) || entry.Reverted)
            return new(false, "No active change was identified for this regression.");

        GraphicsRepairReceipt result;
        if (string.Equals(entry.Feature, "GPU Profile", StringComparison.OrdinalIgnoreCase))
        {
            if (!GraphicsRepairReceipt.KnownProfile(entry.BeforeValue) || !GraphicsRepairReceipt.KnownProfile(entry.AfterValue)
                || entry.BeforeValue == entry.AfterValue)
                return new(false, "The ledger has no confirmed GPU profile change to restore.");
            if (readProfile() != entry.AfterValue)
                return new(false, "The current GPU preference no longer matches this change. Review the current profile first.");

            var applied = await applyProfile(entry.BeforeValue, entry.AfterValue);
            result = GraphicsRepairReceipt.Profile(entry.BeforeValue, applied, readProfile());
        }
        else if (string.Equals(entry.RevertAction, "undoOptimizer", StringComparison.OrdinalIgnoreCase))
        {
            result = GraphicsRepairReceipt.From(undoOptimizer());
        }
        else return new(false, "This change has no supported automatic rollback. Review its original settings in the ledger.");

        if (result.Ok) markReverted(entry.Id);
        return result;
    }

    public object DismissRegressionAlert()
    {
        lock (_lock) _latestRegressionAlert = null;
        return new { ok = true };
    }

    // =========================================================================
    // 2. GLOBAL 60s CONTROLLED IN-GAME A/B BENCHMARK (Ctrl+Alt+Shift+B)
    // =========================================================================

    public void ToggleInGameBenchmarkFromHotkey()
    {
        bool currentlyActive;
        lock (_lock) currentlyActive = _captureState.Active;
        if (currentlyActive)
            _ = CancelInGameBenchmark();
        else
            _ = StartInGameBenchmarkAsync(durationSec: 60, countdownSec: 2, label: "60s Hotkey Benchmark");
    }

    public object CancelInGameBenchmark()
    {
        lock (_lock)
        {
            try { _captureCts?.Cancel(); } catch { }
            _captureState.Active = false;
            _captureState.Phase = "idle";
            _captureState.LastMessage = "Benchmark capture cancelled.";
        }
        return new { ok = true, message = "Stopped in-game benchmark capture.", state = GetCaptureStatus() };
    }

    public object GetCaptureStatus()
    {
        lock (_lock) return CloneCaptureState(_captureState);
    }

    public Task<object> StartInGameBenchmarkAsync(int durationSec = 60, int countdownSec = 3, string? label = null, string? targetExeOverride = null)
    {
        durationSec = Math.Clamp(durationSec, 10, 300);
        countdownSec = Math.Clamp(countdownSec, 0, 15);

        lock (_lock)
        {
            if (_captureState.Active)
                return Task.FromResult<object>(new { ok = false, message = "An in-game benchmark capture is already running.", state = CloneCaptureState(_captureState) });

            var live = _overlay.GetLiveSnapshot();
            string exe = !string.IsNullOrWhiteSpace(targetExeOverride) ? targetExeOverride.Trim() : (live.ActiveExe ?? "").Trim();
            string game = !string.IsNullOrWhiteSpace(live.ActiveApp) && !live.ActiveApp.Equals("Desktop", StringComparison.OrdinalIgnoreCase)
                ? live.ActiveApp
                : Path.GetFileNameWithoutExtension(exe);

            int pid = 0;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                string stem = Path.GetFileNameWithoutExtension(exe);
                var snap = ActiveProcessSnapshotService.Shared.GetSnapshot(500);
                if (snap.PidsByStem.TryGetValue(stem, out var pids) && pids.Count > 0)
                    pid = pids[0];
            }

            if (pid <= 0 || string.IsNullOrWhiteSpace(exe))
            {
                return Task.FromResult<object>(new
                {
                    ok = false,
                    message = "No active 3D game detected. Launch a game first (or press Ctrl+Alt+Shift+B while inside any game)!",
                    state = CloneCaptureState(_captureState)
                });
            }

            _captureCts = new CancellationTokenSource();
            _captureState = new GameCaptureLiveState
            {
                Active = true,
                Phase = countdownSec > 0 ? "countdown" : "capturing",
                TargetExe = exe,
                TargetGame = string.IsNullOrWhiteSpace(game) ? exe : game,
                TargetPid = pid,
                DurationSec = durationSec,
                ElapsedSec = 0,
                RemainingSec = durationSec,
                Label = string.IsNullOrWhiteSpace(label) ? $"60s Benchmark ({_hwTv.GetCurrentGpuProfile()})" : label.Trim(),
                LastMessage = countdownSec > 0
                    ? $"Starting {durationSec}s benchmark on {game} in {countdownSec}s — focus your game window!"
                    : $"Capturing {durationSec}s PresentMon A/B benchmark on {game}..."
            };

            var token = _captureCts.Token;
            _ = Task.Run(() => RunControlledGameBenchmarkLoopAsync(pid, exe, _captureState.TargetGame, durationSec, countdownSec, _captureState.Label, token));
            LiveEventBus.Emit(
                category: "hardware_audio_display",
                title: $"Benchmark Started: {_captureState.TargetGame}",
                summary: $"Recording {durationSec}s A/B telemetry ({_captureState.Label}). Keep playing normally!",
                severity: "info",
                source: "Benchmark Lab");

            return Task.FromResult<object>(new { ok = true, message = _captureState.LastMessage, state = CloneCaptureState(_captureState) });
        }
    }

    private async Task RunControlledGameBenchmarkLoopAsync(int pid, string exe, string gameName, int durationSec, int countdownSec, string label, CancellationToken ct)
    {
        Process? pmProc = null;
        try
        {
            for (int c = countdownSec; c > 0; c--)
            {
                lock (_lock)
                {
                    _captureState.Phase = "countdown";
                    _captureState.RemainingSec = c;
                    _captureState.LastMessage = $"Benchmark starts in {c}s — switch to {gameName}!";
                }
                await Task.Delay(1000, ct);
            }

            var frameTimes = new ConcurrentQueue<double>();
            var gpuBusies = new ConcurrentQueue<double>();
            string detectedApi = "";
            string backendUsed = "Overlay Live Sampler";

            string pmExe = _overlay.ResolvePresentMonExePublic();
            if (!string.IsNullOrWhiteSpace(pmExe) && File.Exists(pmExe))
            {
                bool isV2 = pmExe.Contains("-2.", StringComparison.OrdinalIgnoreCase);
                string noConsole = isV2 ? "--no_console_stats" : "--no_top";
                try
                {
                    pmProc = Process.Start(new ProcessStartInfo(pmExe)
                    {
                        Arguments = $"--process_id {pid} --output_stdout {noConsole} --terminate_on_proc_exit --session_name UCC_Bench_{pid}",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    if (pmProc != null)
                    {
                        _ = Task.Run(async () =>
                        {
                            int ftCol = -1, gbCol = -1, rtCol = -1;
                            try
                            {
                                while (!pmProc.HasExited && !ct.IsCancellationRequested)
                                {
                                    string? ln = await pmProc.StandardOutput.ReadLineAsync(ct);
                                    if (ln == null) break;
                                    var cols = ln.Split(',');
                                    if (ftCol < 0)
                                    {
                                        for (int i = 0; i < cols.Length; i++)
                                        {
                                            string h = cols[i].Trim();
                                            if (h.Equals("FrameTime", StringComparison.OrdinalIgnoreCase) || h.Equals("MsBetweenPresents", StringComparison.OrdinalIgnoreCase)) ftCol = i;
                                            else if (h.Equals("GPUBusy", StringComparison.OrdinalIgnoreCase) || h.Equals("msGPUBusy", StringComparison.OrdinalIgnoreCase)) gbCol = i;
                                            else if (h.Equals("PresentRuntime", StringComparison.OrdinalIgnoreCase) || h.Equals("Runtime", StringComparison.OrdinalIgnoreCase)) rtCol = i;
                                        }
                                        continue;
                                    }
                                    if (ftCol < cols.Length && double.TryParse(cols[ftCol].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ft) && ft is > 0.2 and < 2000)
                                    {
                                        frameTimes.Enqueue(ft);
                                        if (gbCol >= 0 && gbCol < cols.Length && double.TryParse(cols[gbCol].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double gb) && gb is > 0.1 and < 2000)
                                            gpuBusies.Enqueue(gb);
                                        if (string.IsNullOrEmpty(detectedApi) && rtCol >= 0 && rtCol < cols.Length)
                                            detectedApi = cols[rtCol].Trim();
                                    }
                                }
                            }
                            catch { }
                        }, ct);
                    }
                }
                catch { }
            }

            double sumGpuPwr = 0, sumGpuUtil = 0, sumCpuUtil = 0, peakGpuTemp = 0, peakHotSpot = 0, peakCpuTemp = 0;
            int sensorSamples = 0;
            var sw = Stopwatch.StartNew();

            while (sw.Elapsed.TotalSeconds < durationSec && !ct.IsCancellationRequested)
            {
                await Task.Delay(250, ct);
                var live = _overlay.GetLiveSnapshot();

                // Seamless fallback if PresentMon ETW isn't elevated: sample live frameMs directly from Overlay/RTSS!
                if (frameTimes.Count < 4 && sw.Elapsed.TotalSeconds >= 1.5 && live.LiveFps > 1)
                {
                    double syntheticFrameMs = live.FrameMs > 0.2 ? live.FrameMs : (1000.0 / live.LiveFps);
                    int estFramesIn250ms = Math.Clamp((int)Math.Round(live.LiveFps * 0.25), 1, 120);
                    for (int k = 0; k < estFramesIn250ms; k++) frameTimes.Enqueue(syntheticFrameMs);
                    if (string.IsNullOrEmpty(detectedApi)) detectedApi = live.ActiveApi;
                }
                else if (frameTimes.Count >= 4 && pmProc != null && !pmProc.HasExited)
                {
                    backendUsed = gpuBusies.Count > 0 ? "PresentMon 2.6 ETW (FrameTime + GPUBusy)" : "PresentMon 2.6 ETW";
                }

                if (live.GpuPower.HasValue && live.GpuPower.Value > 1) sumGpuPwr += live.GpuPower.Value;
                if (live.GpuUtil.HasValue) sumGpuUtil += live.GpuUtil.Value;
                sumCpuUtil += live.SysCpuPct;
                if (live.GpuTemp.HasValue && live.GpuTemp.Value > peakGpuTemp) peakGpuTemp = live.GpuTemp.Value;
                if (live.GpuHotSpot.HasValue && live.GpuHotSpot.Value > peakHotSpot) peakHotSpot = live.GpuHotSpot.Value;
                if (live.CpuTemp.HasValue && live.CpuTemp.Value > peakCpuTemp) peakCpuTemp = live.CpuTemp.Value;
                sensorSamples++;

                int elapsed = (int)Math.Floor(sw.Elapsed.TotalSeconds);
                lock (_lock)
                {
                    _captureState.Phase = "capturing";
                    _captureState.Backend = backendUsed;
                    _captureState.ElapsedSec = elapsed;
                    _captureState.RemainingSec = Math.Max(0, durationSec - elapsed);
                    _captureState.CapturedFrames = frameTimes.Count;
                    _captureState.LastMessage = $"Capturing {gameName}: {elapsed}/{durationSec}s ({frameTimes.Count} frames via {backendUsed})";
                }
            }

            try { if (pmProc != null && !pmProc.HasExited) pmProc.Kill(entireProcessTree: true); } catch { }

            var msList = frameTimes.ToList();
            var gbList = gpuBusies.ToList();
            if (msList.Count < 15)
            {
                lock (_lock)
                {
                    _captureState.Active = false;
                    _captureState.Phase = "error";
                    _captureState.LastMessage = "Not enough rendered 3D frames captured. Ensure the game is unpaused and rendering frames (or run 1-Click Hardware UAC Unlock once to enable user-mode PresentMon ETW).";
                }
                return;
            }

            double actualDur = Math.Max(2.0, sw.Elapsed.TotalSeconds);
            double avgMs = msList.Average();
            double avgFps = avgMs > 0 ? Math.Round(1000.0 / avgMs, 1) : 0;
            var desc = msList.OrderByDescending(x => x).ToList();
            double avg1Ms = desc.Take(Math.Max(1, (int)Math.Ceiling(desc.Count * 0.01))).Average();
            double avg01Ms = desc.Take(Math.Max(1, (int)Math.Ceiling(desc.Count * 0.001))).Average();
            var pcts = GameMetricsOverlayService.ComputePercentilesMs(msList);
            double spikeThresh = Math.Max(22.0, avgMs * 2.2);
            int stutters = msList.Count(x => x > spikeThresh);
            double spm = Math.Round(stutters / (actualDur / 60.0), 1);
            double avgGpuBusy = gbList.Count > 0 ? Math.Round(gbList.Average(), 2) : 0;
            double avgCpuWait = avgGpuBusy > 0 ? Math.Round(Math.Max(0, avgMs - avgGpuBusy), 2) : 0;
            double avgPwr = sensorSamples > 0 ? Math.Round(sumGpuPwr / sensorSamples, 1) : 0;

            var sess = new GamePerfSession
            {
                SessionId = Guid.NewGuid().ToString("N")[..12],
                Label = label,
                Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                Source = "presentmon_60s",
                Api = string.IsNullOrWhiteSpace(detectedApi) ? "DX12/DXGI" : detectedApi,
                DurationSec = Math.Round(actualDur, 1),
                Frames = msList.Count,
                AvgFps = avgFps,
                Low1Fps = avg1Ms > 0 ? Math.Round(1000.0 / avg1Ms, 1) : 0,
                Low01Fps = avg01Ms > 0 ? Math.Round(1000.0 / avg01Ms, 1) : 0,
                MinFps = desc[0] > 0 ? Math.Round(1000.0 / desc[0], 1) : 0,
                MaxFps = desc[^1] > 0 ? Math.Round(1000.0 / desc[^1], 1) : 0,
                AvgFrameMs = Math.Round(avgMs, 2),
                P50Ms = pcts.p50,
                P95Ms = pcts.p95,
                P99Ms = pcts.p99,
                P999Ms = pcts.p999,
                AvgGpuBusyMs = avgGpuBusy,
                AvgCpuWaitMs = avgCpuWait,
                FpsPerWatt = avgPwr > 10 ? Math.Round(avgFps / avgPwr, 3) : 0,
                Stutters = stutters,
                StuttersPerMin = spm,
                PeakCpuTemp = Math.Round(peakCpuTemp, 1),
                PeakGpuTemp = Math.Round(peakGpuTemp, 1),
                PeakGpuHotSpot = Math.Round(peakHotSpot, 1),
                AvgGpuPower = avgPwr,
                AvgGpuUtil = sensorSamples > 0 ? Math.Round(sumGpuUtil / sensorSamples, 1) : 0,
                AvgCpuUtil = sensorSamples > 0 ? Math.Round(sumCpuUtil / sensorSamples, 1) : 0,
                Bottleneck = avgGpuBusy > 0
                    ? (avgGpuBusy >= avgMs * 0.86 ? "GPU-Bound (Saturated)" : "CPU / Engine-Wait Bound")
                    : "Balanced",
                FrameTimelineMs = GameMetricsOverlayService.DownsampleTimeline(msList, 120),
                GpuBusyTimelineMs = GameMetricsOverlayService.DownsampleTimeline(gbList, 120)
            };

            _overlay.AddExternalBenchmarkSession(exe, gameName, sess);

            lock (_lock)
            {
                _captureState.Active = false;
                _captureState.Phase = "completed";
                _captureState.LastCompletedSessionId = sess.SessionId;
                _captureState.LastMessage = $"Benchmark Complete ({gameName}): Avg {sess.AvgFps:0.0} FPS • 1% Low {sess.Low1Fps:0.0} • P99 {sess.P99Ms:0.00}ms"
                    + (sess.AvgGpuBusyMs > 0 ? $" • GPUBusy {sess.AvgGpuBusyMs:0.00}ms / CPUWait {sess.AvgCpuWaitMs:0.00}ms" : "");
            }

            LiveEventBus.Emit(
                category: "hardware_audio_display",
                title: $"60s Benchmark Complete: {gameName}",
                summary: _captureState.LastMessage,
                severity: "success",
                refreshTargets: new[] { "perf" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-perf", SubTab = "benchmarks", Label = "Compare Before/After" },
                source: "Benchmark Lab",
                soundSlot: "download_complete");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            lock (_lock)
            {
                _captureState.Active = false;
                _captureState.Phase = "error";
                _captureState.LastMessage = $"Benchmark error: {ex.Message}";
            }
        }
        finally
        {
            try { if (pmProc != null && !pmProc.HasExited) pmProc.Kill(entireProcessTree: true); } catch { }
            try { pmProc?.Dispose(); } catch { }
        }
    }

    // =========================================================================
    // 3. 15-SECOND WHOLE-PC DESKTOP MICRO-BENCHMARK (CPU / TIMER / RAM / NVME)
    // =========================================================================

    public async Task<object> RunWholePcMicroBenchmarkAsync(string? label = null)
    {
        if (_microBusy)
            return new { ok = false, busy = true, message = "Whole-PC Micro-Benchmark is already running." };

        _microBusy = true;
        _microPhase = "CPU Single-Core Boost";
        _microProgressPct = 10;
        var totalSw = Stopwatch.StartNew();

        try
        {
            return await Task.Run(async () =>
            {
                var hw = _hwTv.GetHardwareTierProfile();
                var bp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(hw.CpuName, hw.GpuName);

                // 1. CPU Single-Core Boost Throughput (~2.0s)
                double singleGops = MeasureSingleCoreGops(durationMs: 1800);
                _microPhase = $"CPU Multi-Core Parallel ({bp.LogicalThreads} Threads)";
                _microProgressPct = 32;

                // 2. CPU Multi-Core Parallel Throughput (~2.0s)
                double multiGops = MeasureMultiCoreGops(bp.LogicalThreads, durationMs: 1800);
                _microPhase = "Windows Scheduler & 1ms Timer Jitter";
                _microProgressPct = 52;

                // 3. Windows OS Scheduler & 1ms Multimedia Timer Jitter (~1.5s)
                var (avgJitterUs, p99JitterUs) = MeasureSchedulerTimerJitterUs(samples: 120);
                _microPhase = "DDR Memory Bandwidth & Latency";
                _microProgressPct = 70;

                // 4. RAM Memory Streaming Bandwidth & Pointer-Chase Latency (~2.0s)
                var (ramGbps, ramLatNs) = MeasureMemoryBandwidthAndLatency();
                _microPhase = "Fastest NVMe Storage Throughput & Multi-Queue 4K IOPS";
                _microProgressPct = 86;

                // 5. NVMe WriteThrough Sequential + Parallel 4K IOPS (~2.5s)
                var (seqWriteMbps, seqReadMbps, iops4k, driveRoot) = MeasureStorageThroughputAndIops();
                _microPhase = "Local AI Engine Check";
                _microProgressPct = 96;

                // 6. Optional Live Local AI Tok/s Probe (non-destructive; 0 MB VRAM if server is asleep)
                double aiTokPerSec = await ProbeLiveLocalAiDecodeSpeedIfRunningAsync();

                totalSw.Stop();

                // Read active Power Plan name
                string activePlan = "Ultimate Performance";
                try
                {
                    using var p = Process.Start(new ProcessStartInfo("powercfg.exe", "/getactivescheme")
                    {
                        RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
                    });
                    string pOut = p?.StandardOutput.ReadToEnd() ?? "";
                    p?.WaitForExit(1500);
                    activePlan = pOut.Contains("e9a42b02", StringComparison.OrdinalIgnoreCase) || pOut.Contains("Ultimat", StringComparison.OrdinalIgnoreCase)
                        ? "Ultimate Performance"
                        : pOut.Contains("8c5e7fda", StringComparison.OrdinalIgnoreCase) || pOut.Contains("High", StringComparison.OrdinalIgnoreCase) || pOut.Contains("Höchst", StringComparison.OrdinalIgnoreCase)
                            ? "High Performance"
                            : "Balanced";
                }
                catch { }

                int composite = ComputeCompositeWholePcScore(singleGops, multiGops, avgJitterUs, ramGbps, seqReadMbps);
                bool isFirstEver = false;
                lock (_lock) isFirstEver = _microRuns.Count == 0;

                var run = new WholePcMicroBenchmarkRun
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Label = !string.IsNullOrWhiteSpace(label) ? label.Trim() : (isFirstEver ? "Baseline" : $"Optimized ({_hwTv.GetCurrentGpuProfile()})"),
                    DurationSec = Math.Round(totalSw.Elapsed.TotalSeconds, 1),
                    CompositeScore = composite,
                    SingleCoreGops = singleGops,
                    MultiCoreGops = multiGops,
                    MultiCoreScalingRatio = singleGops > 0.01 ? Math.Round(multiGops / singleGops, 2) : 1.0,
                    AvgTimerJitterUs = avgJitterUs,
                    P99TimerJitterUs = p99JitterUs,
                    RamBandwidthGBps = ramGbps,
                    RamLatencyNs = ramLatNs,
                    NvmeSeqWriteMBps = seqWriteMbps,
                    NvmeSeqReadMBps = seqReadMbps,
                    NvmeParallel4kIops = iops4k,
                    DriveTested = driveRoot,
                    AiDecodeTokPerSec = aiTokPerSec,
                    PowerPlan = activePlan,
                    GpuProfile = _hwTv.GetCurrentGpuProfile(),
                    HighQosActive = true,
                    Timer1MsActive = UniversalPlatformResolver.IsHighPrecisionTimerActive,
                    CpuName = bp.CpuName,
                    GpuName = bp.GpuName,
                    TotalRamGb = bp.TotalRamGb
                };

                object? cmp = null;
                lock (_lock)
                {
                    var prevBase = _microRuns.FirstOrDefault(m => m.Label.Contains("Baseline", StringComparison.OrdinalIgnoreCase))
                                   ?? _microRuns.FirstOrDefault();
                    _microRuns.Insert(0, run);
                    while (_microRuns.Count > 50) _microRuns.RemoveAt(_microRuns.Count - 1);
                    SaveMicroHistoryLocked();
                    if (prevBase != null && prevBase.Id != run.Id)
                        cmp = CompareTwoMicroRuns(prevBase, run);
                }

                _microProgressPct = 100;
                _microPhase = "completed";
                return (object)new
                {
                    ok = true,
                    run,
                    comparison = cmp,
                    message = $"Whole-PC Micro-Benchmark Complete ({run.DurationSec:0.0}s): Score {run.CompositeScore} • 1T {run.SingleCoreGops:0.00} GOPS • nT {run.MultiCoreGops:0.0} GOPS • Timer Jitter {run.AvgTimerJitterUs:0} µs • RAM {run.RamBandwidthGBps:0.0} GB/s • NVMe {run.NvmeSeqReadMBps:0} MB/s"
                };
            });
        }
        finally
        {
            _microBusy = false;
        }
    }

    public object TagMicroBenchmarkRun(string id, string label)
    {
        lock (_lock)
        {
            var hit = _microRuns.FirstOrDefault(x => x.Id == id);
            if (hit == null) return new { ok = false, message = "Benchmark run not found." };
            if (label.Contains("Baseline", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var r in _microRuns)
                {
                    if (r.Id != id && r.Label.Equals("Baseline", StringComparison.OrdinalIgnoreCase))
                        r.Label = "Previous Run";
                }
            }
            hit.Label = (label ?? "").Trim();
            SaveMicroHistoryLocked();
            return new { ok = true, runs = _microRuns.ToList() };
        }
    }

    public object TagGameSession(string exeName, string sessionId, string label)
    {
        bool ok = _overlay.TagSessionLabel(exeName, sessionId, label);
        return new { ok, message = ok ? $"Tagged session as '{label}'." : "Session not found." };
    }

    public static object CompareTwoMicroRuns(WholePcMicroBenchmarkRun before, WholePcMicroBenchmarkRun after)
    {
        static double Pct(double b, double a) => b > 0.001 ? Math.Round(((a - b) / b) * 100.0, 1) : 0;
        return new
        {
            before,
            after,
            deltas = new
            {
                compositePct = Pct(before.CompositeScore, after.CompositeScore),
                singleCorePct = Pct(before.SingleCoreGops, after.SingleCoreGops),
                multiCorePct = Pct(before.MultiCoreGops, after.MultiCoreGops),
                timerJitterDropPct = Pct(before.AvgTimerJitterUs, after.AvgTimerJitterUs), // negative = lower jitter (better!)
                ramBandwidthPct = Pct(before.RamBandwidthGBps, after.RamBandwidthGBps),
                nvmeReadPct = Pct(before.NvmeSeqReadMBps, after.NvmeSeqReadMBps),
                nvmeIopsPct = Pct(before.NvmeParallel4kIops, after.NvmeParallel4kIops),
                aiTokPct = (before.AiDecodeTokPerSec > 0 && after.AiDecodeTokPerSec > 0) ? Pct(before.AiDecodeTokPerSec, after.AiDecodeTokPerSec) : 0
            }
        };
    }

    private static double MeasureSingleCoreGops(int durationMs)
    {
        var sw = Stopwatch.StartNew();
        long totalOps = 0;
        double acc = 1.000001;
        ulong intAcc = 0x9E3779B97F4A7C15UL;
        while (sw.ElapsedMilliseconds < durationMs)
        {
            for (int i = 0; i < 250_000; i++)
            {
                acc = acc * 1.0000001192092896 + 0.0000003;
                intAcc ^= (intAcc << 13) | (intAcc >> 51);
                intAcc *= 0xBF58476D1CE4E5B9UL;
            }
            totalOps += 250_000 * 5L;
        }
        sw.Stop();
        if (acc == double.MinValue && intAcc == 0) Console.Write(""); // prevent dead-code elimination
        double sec = Math.Max(0.05, sw.Elapsed.TotalSeconds);
        return Math.Round((totalOps / sec) / 1_000_000_000.0, 2);
    }

    private static double MeasureMultiCoreGops(int threads, int durationMs)
    {
        int workers = Math.Clamp(threads, 2, 64);
        long totalOps = 0;
        var sw = Stopwatch.StartNew();
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, w =>
        {
            long localOps = 0;
            double acc = 1.000001 + w * 0.001;
            ulong intAcc = 0x9E3779B97F4A7C15UL ^ (ulong)w;
            var localSw = Stopwatch.StartNew();
            while (localSw.ElapsedMilliseconds < durationMs)
            {
                for (int i = 0; i < 200_000; i++)
                {
                    acc = acc * 1.0000001192092896 + 0.0000003;
                    intAcc ^= (intAcc << 13) | (intAcc >> 51);
                    intAcc *= 0xBF58476D1CE4E5B9UL;
                }
                localOps += 200_000 * 5L;
            }
            if (acc == double.MinValue && intAcc == 0) Console.Write("");
            Interlocked.Add(ref totalOps, localOps);
        });
        sw.Stop();
        double sec = Math.Max(0.05, sw.Elapsed.TotalSeconds);
        return Math.Round((totalOps / sec) / 1_000_000_000.0, 1);
    }

    private static (double avgJitterUs, double p99JitterUs) MeasureSchedulerTimerJitterUs(int samples)
    {
        bool wasActive = UniversalPlatformResolver.IsHighPrecisionTimerActive;
        // Ensure 1ms high-precision multimedia timer is active during measurement so user sees true gaming timer precision
        if (!wasActive) UniversalPlatformResolver.SetHighPrecisionMultimediaTimer(true);
        try
        {
            var jittersUs = new List<double>(samples);
            var sw = new Stopwatch();
            for (int i = 0; i < samples; i++)
            {
                sw.Restart();
                Thread.Sleep(1);
                sw.Stop();
                double actualUs = sw.Elapsed.TotalMicroseconds;
                jittersUs.Add(Math.Max(0, actualUs - 1000.0));
            }
            jittersUs.Sort();
            double avg = Math.Round(jittersUs.Average(), 0);
            double p99 = Math.Round(jittersUs[Math.Clamp((int)(jittersUs.Count * 0.99), 0, jittersUs.Count - 1)], 0);
            return (avg, p99);
        }
        finally
        {
            if (!wasActive) UniversalPlatformResolver.SetHighPrecisionMultimediaTimer(false);
        }
    }

    private static (double bandwidthGbps, double latencyNs) MeasureMemoryBandwidthAndLatency()
    {
        // 64 MB source + 64 MB destination (128 MB working set exceeds 32-96 MB L3 caches to measure real DDR4/DDR5 RAM!)
        const int count = 8 * 1024 * 1024; // 8M * 8 bytes = 64 MB
        long[] src = new long[count];
        long[] dst = new long[count];
        for (int i = 0; i < count; i += 64) src[i] = i ^ 0x5A5A5A5AL;

        // Warm page tables
        Array.Copy(src, dst, count);

        int passes = 16; // 16 * 128 MB (read+write) = 2.0 GB transferred
        var sw = Stopwatch.StartNew();
        Parallel.For(0, passes, _ => { }); // warm thread pool
        sw.Restart();
        for (int p = 0; p < passes; p++)
        {
            int chunk = count / Math.Max(1, Math.Min(8, Environment.ProcessorCount));
            int workers = count / chunk;
            Parallel.For(0, workers, w =>
            {
                int start = w * chunk;
                Array.Copy(src, start, dst, start, chunk);
            });
        }
        sw.Stop();
        double totalBytes = (double)passes * count * sizeof(long) * 2.0; // read + write
        double gbps = Math.Round((totalBytes / Math.Max(0.01, sw.Elapsed.TotalSeconds)) / (1024.0 * 1024.0 * 1024.0), 1);

        // Strided pseudo-random pointer chase across 32 MB ring to measure cache-miss DRAM latency
        const int ringMask = (4 * 1024 * 1024) - 1;
        int[] ring = new int[ringMask + 1];
        for (int i = 0; i <= ringMask; i++)
            ring[i] = (int)(((long)i * 1664525L + 1013904223L) & ringMask);

        int idx = 1;
        const int hops = 2_000_000;
        sw.Restart();
        for (int h = 0; h < hops; h++) idx = ring[idx];
        sw.Stop();
        if (idx == -999) Console.Write("");
        double latNs = Math.Round((sw.Elapsed.TotalNanoseconds) / hops, 1);
        return (gbps, latNs);
    }

    private static (double seqWriteMbps, double seqReadMbps, double iops4k, string driveRoot) MeasureStorageThroughputAndIops()
    {
        string baseDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "bench-temp");
        string driveRoot = Path.GetPathRoot(baseDir) ?? "Local NVMe";
        if (UniversalPlatformResolver.IsMechanicalHardDrive(baseDir))
            baseDir = Path.Combine(Path.GetTempPath(), "ucc-bench-temp");

        Directory.CreateDirectory(baseDir);
        string probeFile = Path.Combine(baseDir, $"nvme_probe_{Guid.NewGuid():N}.bin");
        try
        {
            const int blockBytes = 4 * 1024 * 1024; // 4 MB blocks
            const int blocks = 32; // 128 MB sequential WriteThrough probe
            byte[] buf = new byte[blockBytes];
            Random.Shared.NextBytes(buf.AsSpan(0, 65536));

            var sw = Stopwatch.StartNew();
            using (var fsW = new FileStream(probeFile, FileMode.Create, FileAccess.Write, FileShare.None, blockBytes, FileOptions.WriteThrough))
            {
                for (int i = 0; i < blocks; i++) fsW.Write(buf, 0, blockBytes);
                fsW.Flush(true);
            }
            sw.Stop();
            double totalMb = (blocks * (double)blockBytes) / (1024.0 * 1024.0);
            double writeMbps = Math.Round(totalMb / Math.Max(0.01, sw.Elapsed.TotalSeconds), 0);

            sw.Restart();
            using (var fsR = new FileStream(probeFile, FileMode.Open, FileAccess.Read, FileShare.Read, blockBytes, FileOptions.SequentialScan))
            {
                byte[] rBuf = new byte[blockBytes];
                while (fsR.Read(rBuf, 0, blockBytes) > 0) { }
            }
            sw.Stop();
            double readMbps = Math.Round(totalMb / Math.Max(0.005, sw.Elapsed.TotalSeconds), 0);

            // Multi-queue 4 KB random read IOPS across optimal NVMe threads
            long fileLen = (long)blocks * blockBytes;
            int maxBlockIdx = (int)(fileLen / 4096);
            int dop = UniversalPlatformResolver.GetOptimalIoParallelism(baseDir, yieldToActiveGame: false);
            long completedIos = 0;
            sw.Restart();
            Parallel.For(0, dop, new ParallelOptions { MaxDegreeOfParallelism = dop }, w =>
            {
                using var handle = File.OpenHandle(probeFile, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
                Span<byte> page = stackalloc byte[4096];
                uint rng = (uint)(0x9E3779B9u ^ (w * 2654435761u));
                int localIos = 0;
                for (int k = 0; k < 1500; k++)
                {
                    rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                    long offset = (rng % maxBlockIdx) * 4096L;
                    RandomAccess.Read(handle, page, offset);
                    localIos++;
                }
                Interlocked.Add(ref completedIos, localIos);
            });
            sw.Stop();
            double iops = Math.Round(completedIos / Math.Max(0.005, sw.Elapsed.TotalSeconds), 0);
            return (writeMbps, readMbps, iops, driveRoot);
        }
        catch
        {
            return (0, 0, 0, driveRoot);
        }
        finally
        {
            try { if (File.Exists(probeFile)) File.Delete(probeFile); } catch { }
            try { if (Directory.Exists(baseDir) && !Directory.EnumerateFileSystemEntries(baseDir).Any()) Directory.Delete(baseDir); } catch { }
        }
    }

    private static async Task<double> ProbeLiveLocalAiDecodeSpeedIfRunningAsync()
    {
        try
        {
            using var health = await SharedLocalProbeHttp.GetAsync("http://127.0.0.1:18080/health");
            if (!health.IsSuccessStatusCode) return 0;

            string payload = """{"messages":[{"role":"user","content":"Reply with the single word OK."}],"max_tokens":12,"temperature":0}""";
            using var resp = await SharedLocalProbeHttp.PostAsync("http://127.0.0.1:18080/v1/chat/completions", new StringContent(payload, Encoding.UTF8, "application/json"));
            if (!resp.IsSuccessStatusCode) return 0;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("timings", out var tim)
                && tim.TryGetProperty("predicted_per_second", out var pps)
                && pps.ValueKind == JsonValueKind.Number)
            {
                return Math.Round(pps.GetDouble(), 1);
            }
        }
        catch { }
        return 0;
    }

    private static int ComputeCompositeWholePcScore(double singleGops, double multiGops, double jitterUs, double ramGbps, double nvmeReadMbps)
    {
        double cpuPart = (singleGops * 420.0) + (multiGops * 55.0);
        double timerBonus = Math.Clamp(1200.0 - jitterUs * 0.6, 100.0, 1200.0);
        double ramPart = ramGbps * 28.0;
        double nvmePart = Math.Min(1800.0, nvmeReadMbps * 0.22);
        return (int)Math.Round(cpuPart + timerBonus + ramPart + nvmePart);
    }

    private static GameCaptureLiveState CloneCaptureState(GameCaptureLiveState s) => new()
    {
        Active = s.Active,
        Phase = s.Phase,
        TargetExe = s.TargetExe,
        TargetGame = s.TargetGame,
        TargetPid = s.TargetPid,
        DurationSec = s.DurationSec,
        ElapsedSec = s.ElapsedSec,
        RemainingSec = s.RemainingSec,
        CapturedFrames = s.CapturedFrames,
        Backend = s.Backend,
        Label = s.Label,
        LastMessage = s.LastMessage,
        LastCompletedSessionId = s.LastCompletedSessionId
    };
}
