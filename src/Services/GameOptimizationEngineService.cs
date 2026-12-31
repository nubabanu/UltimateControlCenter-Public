using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class PerGameTuneRequest
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string GameDir { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string Engine { get; set; } = "";
    public bool ZeroBlur { get; set; } = true;
    public bool GraphicsByVram { get; set; } = true;
    public bool RawMouse { get; set; } = true;
    public bool ExclusiveFullscreenVsyncOff { get; set; } = true;
    public bool SkipIntros { get; set; } = true;
    public bool IncludeEnginePerf { get; set; } = true;
    public bool SyncHdrNits { get; set; } = true;
    public string QualityMode { get; set; } = "optimal"; // optimal | quality | balanced | high_fps
    public bool DryRun { get; set; }
    // Optional isolated override root for automated clean-PC tests (never touches real user folders when set)
    public string? OverrideLocalAppData { get; set; }
    public string? OverrideConfigDir { get; set; }
    public int? OverridePeakNits { get; set; }
    public int? OverrideFps { get; set; }
    public int? RenderPercent { get; set; }
}

public sealed record BackupFileEntry(string Original, string Backup);
public sealed record BackupRegEntry(string Path, string Name, object OldValue, int ValueKind);
public sealed class TuneBackupManifest
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public List<BackupFileEntry> Files { get; set; } = new();
    public List<BackupRegEntry> Registry { get; set; } = new();
}

/// <summary>
/// v6.1 Ultimate Per-Game Adaptive Tuning Engine:
///   1. Hardware-aware VRAM/Engine graphics writer (UE GameUserSettings/Engine/Input, Source autoexec.cfg, Unity/publisher registry)
///   2. Closed-loop CapFrameX 1% / 0.1% low & stutter telemetry analyzer with concrete tuning recommendations
///   3. Portable 1-click Global Zero-Blur sweep (MD5-unique backups, zero filename collisions) + 1-click Undo
///   4. Per-game PCGamingWiki-style QoL inspector & patcher (skip intros, raw mouse, Exclusive FS, Steam Input Co-Op hints)
/// Every write is backed up first, skips running games, respects ReadOnly HDR-locked files, and supports DryRun preview.
/// </summary>
public sealed partial class GameOptimizationEngineService
{
    private readonly ProcessRunner _runner;
    private readonly HardwareAndTvService _hwTv;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private static readonly (string Key, string Val)[] UeBlurKills =
    {
        ("r.MotionBlurQuality", "0"),
        ("r.MotionBlur.Max", "0"),
        ("r.DepthOfFieldQuality", "0"),
        ("r.SceneColorFringeQuality", "0"),
        ("r.SceneColorFringe.Max", "0"),
        ("r.Tonemapper.GrainQuantization", "0"),
        ("r.LensFlareQuality", "0")
    };

    private static readonly string[] SkipRegVendors =
    {
        "microsoft", "windows", "classes", "policies", "mozilla", "google", "brave", "adobe",
        "discord", "valve", "epic", "razer", "logitech", "amd", "nvidia", "intel", "qtproject",
        "python", "dotnet", "nodejs", "chromium", "electron", "spotify", "qobuz", "realtek",
        "mpc-", "k-lite", "vlc", "lgtv", "virtualbox", "7-zip", "bittorrent", "voidtools",
        "rivatuner", "capframex", "playnite", "nexus", "vortex", "nucleus", "shaderglass",
        "shaderbeam", "equalizer", "hesuvi", "obs", "bitwarden", "teams", "onedrive",
        "registeredapplications", "appdatalow", "wow6432node", "installshield", "clients",
        "speech", "syncengines", "typing", "themes"
    };

    private static string TuneBackupRoot => Path.Combine(ProcessRunner.GameToolsDir, @"backups\ucc-per-game-tune");
    private static string HighFpsBackupRoot => Path.Combine(ProcessRunner.GameToolsDir, @"backups\ucc-high-fps-global");
    private static string UpscalerBackupRoot => Path.Combine(ProcessRunner.GameToolsDir, @"backups\ucc-upscaler");
    private static string GlobalBlurBackupRoot => Path.Combine(ProcessRunner.GameToolsDir, @"backups\ucc-global-zero-blur");

    private readonly OptimizedGuideImportAndPcgwService _guideImport;

    public GameOptimizationEngineService(ProcessRunner runner, HardwareAndTvService hwTv, OptimizedGuideImportAndPcgwService guideImport)
    {
        _runner = runner;
        _hwTv = hwTv;
        _guideImport = guideImport;
    }

    public static bool IsGameProcessRunningFast(int pid) =>
        ProcessRunner.IsProcessRunningFast(pid);

    public static bool TryParseAffinityMask(string? rawMask, out nint mask)
    {
        mask = 0;
        if (string.IsNullOrWhiteSpace(rawMask))
            return false;

        string s = rawMask.Trim();
        long parsed;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out parsed))
                return false;
        }
        else if (!long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out parsed) &&
                 !long.TryParse(s, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out parsed))
        {
            return false;
        }

        if (parsed <= 0)
            return false;

        int logicalCores = Math.Clamp(Environment.ProcessorCount, 1, 63);
        long validAllCoresMask = logicalCores >= 63 ? long.MaxValue : ((1L << logicalCores) - 1L);
        long clamped = parsed & validAllCoresMask;
        if (clamped <= 0)
            return false;

        mask = (nint)clamped;
        return true;
    }

    public static ProcessPriorityClass ParseLaunchPriorityOrDefault(string? rawPriority, ProcessPriorityClass fallback = ProcessPriorityClass.Normal)
    {
        if (string.IsNullOrWhiteSpace(rawPriority))
            return fallback;

        return rawPriority.Trim().ToLowerInvariant() switch
        {
            "high" => ProcessPriorityClass.High,
            "abovenormal" or "above_normal" => ProcessPriorityClass.AboveNormal,
            "belownormal" or "below_normal" => ProcessPriorityClass.BelowNormal,
            "idle" or "low" => ProcessPriorityClass.Idle,
            "normal" => ProcessPriorityClass.Normal,
            _ => fallback
        };
    }

    public (nint? CpuAffinityMask, ProcessPriorityClass Priority) ResolvePreLaunchAffinityAndPriority(
        string? gameName,
        string? explicitAffinityMask = null,
        string? explicitPriority = null)
    {
        nint? affinity = TryParseAffinityMask(explicitAffinityMask, out nint parsedMask) ? parsedMask : null;
        var fallbackPriority = (!PcProfileManager.PortableIsolatedMode &&
                                !string.IsNullOrWhiteSpace(gameName) &&
                                (FastShooterRx().IsMatch(gameName) || HeavyAaaRx().IsMatch(gameName)))
            ? ProcessPriorityClass.AboveNormal
            : ProcessPriorityClass.Normal;

        var priority = ParseLaunchPriorityOrDefault(explicitPriority, fallbackPriority);
        return (affinity, priority);
    }

    public GameAffinityLaunchOutcome LaunchDirectGameWithPreInstructionAffinity(
        string exePath,
        string rawArgs = "",
        string? workingDir = null,
        string? gameName = null,
        string? explicitAffinityMask = null,
        string? explicitPriority = null)
    {
        var (affinity, priority) = ResolvePreLaunchAffinityAndPriority(gameName, explicitAffinityMask, explicitPriority);
        return _runner.LaunchDetachedWithPreInstructionAffinity(exePath, rawArgs, workingDir, affinity, priority);
    }

    // =========================================================================
    // 1. CAPFRAMEX CLOSED-LOOP TELEMETRY & 1% LOW RECOMMENDATION ENGINE
    // =========================================================================
    public object GetCapFrameXTelemetry(string? filterGameName = null, string? filterExe = null, string? extraCaptureDir = null)
    {
        var hw = _hwTv.GetHardwareTierProfile();
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(extraCaptureDir))
        {
            dirs.Add(extraCaptureDir);
        }
        else if (!PcProfileManager.PortableIsolatedMode)
        {
            dirs.Add(Path.Combine(ProcessRunner.GameToolsDir, @"CapFrameX\Captures"));
            dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"CapFrameX\Captures"));
        }

        var captures = new List<object>();
        var files = new List<FileInfo>();
        foreach (var d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(d)) continue;
            try
            {
                files.AddRange(new DirectoryInfo(d).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(60));
            }
            catch { }
        }

        string normFilterName = Normalize(filterGameName ?? "");
        string normFilterExe = Path.GetFileNameWithoutExtension(filterExe ?? "").ToLowerInvariant();

        foreach (var fi in files.OrderByDescending(f => f.LastWriteTimeUtc))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(fi.FullName));
                var root = doc.RootElement;
                if (!root.TryGetProperty("Info", out var info)) continue;
                string procName = info.TryGetProperty("ProcessName", out var pn) ? (pn.GetString() ?? "") : "";
                string gameName = info.TryGetProperty("GameName", out var gn) ? (gn.GetString() ?? Path.GetFileNameWithoutExtension(procName)) : Path.GetFileNameWithoutExtension(procName);
                string created = info.TryGetProperty("CreationDate", out var cd) ? (cd.GetString() ?? fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")) : fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm");
                string apiInfo = info.TryGetProperty("ApiInfo", out var ai) ? (ai.GetString() ?? "") : "";
                string gpuCap = info.TryGetProperty("GPU", out var gp) ? (gp.GetString() ?? "") : "";

                if (!string.IsNullOrEmpty(normFilterName) || !string.IsNullOrEmpty(normFilterExe))
                {
                    string ng = Normalize(gameName);
                    string np = Path.GetFileNameWithoutExtension(procName).ToLowerInvariant();
                    bool match = (!string.IsNullOrEmpty(normFilterExe) && np == normFilterExe)
                              || (!string.IsNullOrEmpty(normFilterName) && (ng.Contains(normFilterName) || normFilterName.Contains(ng) || (!string.IsNullOrEmpty(np) && normFilterName.Contains(np))));
                    if (!match) continue;
                }

                var frameTimes = new List<double>();
                var gpuLoads = new List<double>();
                if (root.TryGetProperty("Runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var run in runs.EnumerateArray())
                    {
                        if (!run.TryGetProperty("CaptureData", out var cdata)) continue;
                        if (cdata.TryGetProperty("MsBetweenPresents", out var mbp) && mbp.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var v in mbp.EnumerateArray())
                                if (v.ValueKind == JsonValueKind.Number)
                                {
                                    double ms = v.GetDouble();
                                    if (ms > 0.1 && ms < 2000) frameTimes.Add(ms);
                                }
                        }
                        if (cdata.TryGetProperty("GpuLoad", out var gl) && gl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var v in gl.EnumerateArray())
                                if (v.ValueKind == JsonValueKind.Number) gpuLoads.Add(v.GetDouble());
                        }
                    }
                }
                if (frameTimes.Count < 10) continue;

                frameTimes.Sort();
                double meanMs = frameTimes.Average();
                double medMs = Percentile(frameTimes, 0.50);
                double p99Ms = Percentile(frameTimes, 0.99);
                double p999Ms = Percentile(frameTimes, 0.999);
                double avgFps = Math.Round(1000.0 / meanMs, 1);
                double onePctLow = Math.Round(1000.0 / p99Ms, 1);
                double pointOnePctLow = Math.Round(1000.0 / p999Ms, 1);
                int stutterCount = frameTimes.Count(ms => ms > medMs * 2.0);
                double stutterPct = Math.Round(stutterCount * 100.0 / frameTimes.Count, 2);
                double? avgGpuLoad = gpuLoads.Count > 0 ? Math.Round(gpuLoads.Average(), 1) : null;

                var advice = BuildClosedLoopAdvice(avgFps, onePctLow, stutterPct, avgGpuLoad, hw);

                captures.Add(new
                {
                    file = fi.Name,
                    gameName,
                    processName = procName,
                    created,
                    apiInfo,
                    capturedGpu = gpuCap,
                    sampleCount = frameTimes.Count,
                    avgFps,
                    onePctLow,
                    pointOnePctLow,
                    medianMs = Math.Round(medMs, 2),
                    stutterPct,
                    avgGpuLoad,
                    recommendation = advice.Summary,
                    severity = advice.Severity,
                    actions = advice.Actions
                });
            }
            catch { }
        }

        return new
        {
            ok = true,
            hardware = hw,
            captureCount = captures.Count,
            searchedDirs = dirs,
            captures
        };
    }

    private static (string Severity, string Summary, List<string> Actions) BuildClosedLoopAdvice(
        double avgFps, double onePctLow, double stutterPct, double? gpuLoad, HardwareTierProfile hw)
    {
        var actions = new List<string>();
        int targetHz = hw.ActiveHz >= 60 ? hw.ActiveHz : 60;
        string severity = "ok";

        bool gpuPinned = gpuLoad.HasValue && gpuLoad.Value >= 96.0;
        bool belowTarget = avgFps < targetHz * 0.70;
        bool badLows = onePctLow < avgFps * 0.55 || stutterPct > 3.0;

        if (gpuPinned || belowTarget)
        {
            severity = "warn";
            actions.Add($"Enable {hw.RecommendedUpscaler} (Quality mode) or drop Volumetrics/Shadows to High.");
            if (gpuPinned) actions.Add($"GPU averaged {gpuLoad:F0}% (render-queue bloat risk) — apply {hw.RecommendedVrrCap} FPS cap.");
        }
        if (badLows)
        {
            severity = "warn";
            actions.Add($"1% lows ({onePctLow:F1} FPS) / stutter ({stutterPct:F1}%) indicate frame spikes — enable Exclusive Fullscreen, check DXVK/shader compile, or lower FPS cap ~10%.");
        }
        if (actions.Count == 0)
        {
            actions.Add($"Locked OLED-smooth vs {targetHz}Hz target! Keep Native resolution ({hw.TextureBudget} textures) or switch lightweight games to Quiet GPU mode.");
        }

        string summary = severity == "ok"
            ? $"Smooth: {avgFps:F1} avg / {onePctLow:F1} 1% low ({stutterPct:F1}% stutter)"
            : $"Tuning Opportunity: {avgFps:F1} avg / {onePctLow:F1} 1% low ({stutterPct:F1}% stutter)";
        return (severity, summary, actions);
    }

    // =========================================================================
    // 2. PCGAMINGWIKI-STYLE PER-GAME QOL INSPECTOR & CONFIG CANDIDATE DISCOVERY
    // =========================================================================
    public object InspectGameQol(string gameId, string gameName, string gameDir, string exeName, string engine, string? nucleusHandler = null, string? steamAppId = null, string? overrideLocalAppData = null)
    {
        var hw = _hwTv.GetHardwareTierProfile();
        var targets = FindPerGameConfigFiles(gameName, gameDir, exeName, overrideLocalAppData);
        string wikiSlug = Uri.EscapeDataString((gameName ?? "").Replace(' ', '_'));
        string pcgwUrl = !string.IsNullOrWhiteSpace(steamAppId)
            ? $"https://www.pcgamingwiki.com/api/appid.php?appid={Uri.EscapeDataString(steamAppId)}"
            : $"https://www.pcgamingwiki.com/wiki/{wikiSlug}";

        var qolTips = new List<object>();
        bool isUe = engine.Contains("Unreal", StringComparison.OrdinalIgnoreCase) || targets.Any(t => t.Kind is "ue-engine" or "ue-gus" or "ue-input");
        bool isSource = targets.Any(t => t.Kind == "source-autoexec");
        bool isDoom = targets.Any(t => t.Kind == "doom-local");

        qolTips.Add(new { id = "zeroBlur", label = "Zero-Blur Pack (Motion Blur / DOF / CA / Grain / Flare OFF)", supported = targets.Count > 0, detail = targets.Count > 0 ? $"Ready across {targets.Count} config file(s)" : "No plaintext INI/CFG matched yet — use ShaderToggler.addon64 if shader-locked" });
        qolTips.Add(new { id = "vramGraphics", label = $"Hardware-Matched VRAM & Quality ({hw.TextureBudget} Textures • High Shadows • {hw.RecommendedVrrCap} Cap)", supported = targets.Any(t => t.Kind is "ue-gus" or "source-autoexec"), detail = $"{hw.GpuName} • {hw.VramGb} GB VRAM • {hw.ActiveHz}Hz" });
        qolTips.Add(new { id = "rawMouse", label = "Raw 1:1 Mouse Input (Disable Smoothing / Accel)", supported = isUe || isSource, detail = isUe ? "Writes bEnableMouseSmoothing=False in Input.ini" : isSource ? "Writes m_rawinput 1 in autoexec.cfg" : "Engine uses native/menu raw input" });
        qolTips.Add(new { id = "exclusiveFs", label = "Exclusive Fullscreen + VSync OFF", supported = isUe || isSource || isDoom, detail = isDoom ? "r_fullscreen \"2\" + VSync OFF" : isUe ? "FullscreenMode=0 + bUseVSync=False" : isSource ? "mat_vsync 0" : "Verify in-game display mode" });
        qolTips.Add(new { id = "skipIntros", label = "Skip Intro Movies", supported = isUe || isSource, detail = isUe ? "bWaitForMoviesToComplete=False in Engine.ini" : isSource ? "Add -novid launch option in Steam" : "Check PCGamingWiki for game-specific flag" });
        if (!string.IsNullOrWhiteSpace(nucleusHandler))
            qolTips.Add(new { id = "coopSteamInput", label = "Co-Op Tip: Disable Steam Input for Nucleus Split-Screen", supported = true, detail = $"Handler '{nucleusHandler}' requires Steam Input OFF so gamepads restrict per player." });

        var backups = GetGameBackups(gameId);
        var tel = GetCapFrameXTelemetry(gameName, exeName);
        var telJson = JsonSerializer.SerializeToNode(tel);
        double? capAvg = (telJson?["captures"] is JsonArray ca && ca.Count > 0) ? ca[0]?["avgFps"]?.GetValue<double>() : null;
        var qRec = RecommendQualityMode(hw, gameName, capAvg);
        var optProfile = _guideImport.GetCustomOverride(gameName)
            ?? FindOptimizedProfile(gameName)
            ?? BuildFallbackOptimizedProfile(gameName, engine, targets, hw);

        bool hasSpecificProfile = optProfile != null && !(optProfile["isAutoBaseline"]?.GetValue<bool>() ?? false);
        string recMode = hasSpecificProfile ? "optimal" : qRec.Mode;
        string recReason = hasSpecificProfile
            ? $"{(optProfile?["isCustomImported"]?.GetValue<bool>() == true ? "Your imported guide" : $"Curated {optProfile?["source"]?.GetValue<string>()}")} is available — Optimal combines it with zero-blur, engine perf & {GetActivePeakNits(hw)}-nit HDR sync in 1 click."
            : qRec.Reason;
        int activePeakNits = GetActivePeakNits(hw);

        return new
        {
            ok = true,
            gameId,
            gameName,
            hardware = hw,
            activePeakNits,
            pcgwUrl,
            configTargets = targets.Select(t => new { t.Kind, t.Path, t.ReadOnly }).ToList(),
            qolTips,
            optimizedProfile = optProfile,
            recommendedQualityMode = recMode,
            recommendedQualityReason = recReason,
            qualityModes = new[]
            {
                new { id = "optimal", label = "Optimal (Curated / Baseline)", hint = "Uses curated DF/HUB (or imported / auto-baseline) settings + zero-blur + engine perf + HDR nits" },
                new { id = "quality", label = "Max Quality", hint = "Ultra/High visuals — best for games hitting target Hz easily" },
                new { id = "balanced", label = "Balanced", hint = "Ultra textures + High shadows/effects — sharp OLED sweet spot" },
                new { id = "high_fps", label = "High-FPS 200+", hint = "Keep Ultra textures/anisotropy; drop Atmosphere, Reflections, AO, Shadows & Effects to Medium + fog/CSM boost" }
            },
            hasBackup = backups.Count > 0,
            backups,
            telemetry = tel
        };
    }

    private static JsonArray? _optimizedDbCache;
    private static readonly Lock _optDbLock = new();

    public static JsonArray GetOptimizedDb()
    {
        lock (_optDbLock)
        {
            if (_optimizedDbCache != null) return _optimizedDbCache;
            string[] candidates =
            {
                Path.Combine(AppContext.BaseDirectory, "Data", "optimized-settings-db.json"),
                Path.Combine(ProcessRunner.GameToolsDir, @"ControlCenter\src\Data\optimized-settings-db.json")
            };
            foreach (var p in candidates)
            {
                if (!File.Exists(p)) continue;
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(p)) is JsonArray arr)
                    {
                        _optimizedDbCache = arr;
                        return arr;
                    }
                }
                catch { }
            }
            _optimizedDbCache = new JsonArray();
            return _optimizedDbCache;
        }
    }

    public static JsonObject? FindOptimizedProfile(string? gameName)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return null;
        foreach (var node in GetOptimizedDb())
        {
            if (node is not JsonObject obj) continue;
            string pat = obj["match"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(pat)) continue;
            try
            {
                if (Regex.IsMatch(gameName, pat))
                    return JsonNode.Parse(obj.ToJsonString())?.AsObject();
            }
            catch { }
        }
        return null;
    }

    public object ApplyOptimizedProfile(PerGameTuneRequest req)
    {
        var targets = FindPerGameConfigFiles(req.GameName, req.GameDir, req.ExeName, req.OverrideLocalAppData);
        var prof = _guideImport.GetCustomOverride(req.GameName)
            ?? FindOptimizedProfile(req.GameName)
            ?? BuildFallbackOptimizedProfile(req.GameName, req.Engine, targets, _hwTv.GetHardwareTierProfile());
        if (prof == null)
            return new { ok = false, message = $"No optimized profile found for '{req.GameName}'." };
        bool canApply = prof["canApplyIni"]?.GetValue<bool>() ?? false;
        if (!canApply || prof["iniConfig"] is not JsonObject iniCfg)
            return new { ok = false, message = $"'{req.GameName}' uses binary/menu settings — use the curated in-game checklist!" };

        var running = GetRunningProcessNames();
        string exeBase = Path.GetFileNameWithoutExtension(req.ExeName ?? "").ToLowerInvariant();
        if (!req.DryRun && !string.IsNullOrEmpty(exeBase) && running.Contains(exeBase))
            return new { ok = false, message = $"Close '{req.GameName}' before applying its curated settings (avoid overwriting live configs)." };

        var hw = _hwTv.GetHardwareTierProfile();
        int texQ = hw.TextureBudget switch { "Ultra" => 3, "High" => 2, "Medium" => 1, _ => 0 };
        int anisoQ = hw.VramGb >= 8 ? 3 : 2;

        if (targets.Count == 0)
            return new { ok = false, message = $"No UE config files found yet for '{req.GameName}' — launch the game once first." };

        var scalPairs = new List<(string, string)>
        {
            ("sg.TextureQuality", texQ.ToString())
        };
        if (iniCfg["scalability"] is JsonObject scObj)
        {
            foreach (var kv in scObj)
                if (kv.Value != null) scalPairs.Add((kv.Key, kv.Value.ToString()));
        }
        var engPairs = new List<(string, string)>();
        if (iniCfg["engine"] is JsonObject enObj)
        {
            foreach (var kv in enObj)
                if (kv.Value != null) engPairs.Add((kv.Key, kv.Value.ToString()));
        }

        var changes = new List<string>();
        var skippedRo = new List<string>();
        string gid = string.IsNullOrWhiteSpace(req.GameId) ? Slug(req.GameName) : req.GameId;
        var manifest = new TuneBackupManifest { GameId = gid, GameName = req.GameName, CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
        string bkDir = Path.Combine(TuneBackupRoot, Slug(gid), DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));

        foreach (var t in targets)
        {
            if (t.ReadOnly) { skippedRo.Add(Path.GetFileName(t.Path) + " (ReadOnly)"); continue; }
            if (t.Kind is not ("ue-gus" or "ue-engine")) continue;
            string raw;
            try { raw = File.ReadAllText(t.Path); } catch { continue; }
            string nxt = raw;
            var fileChanges = new List<string>();

            if (t.Kind == "ue-gus")
            {
                var pairs = new List<(string, string)>(scalPairs);
                if (SgAnisotropyKeyRx().IsMatch(raw)) pairs.Add(("sg.AnisotropyQuality", anisoQ.ToString()));
                var (u, ch) = UpsertIniKeys(nxt, "ScalabilityGroups", pairs);
                if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
            }
            else if (t.Kind == "ue-engine" && engPairs.Count > 0)
            {
                var (u, ch) = UpsertIniKeys(nxt, "SystemSettings", engPairs);
                if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
            }

            if (fileChanges.Count > 0 && nxt != raw)
            {
                changes.Add($"{Path.GetFileName(t.Path)}: {string.Join(", ", fileChanges)}");
                if (!req.DryRun)
                {
                    Directory.CreateDirectory(bkDir);
                    string bakPath = Path.Combine(bkDir, $"{ShortHash(t.Path)}_{Path.GetFileName(t.Path)}");
                    File.Copy(t.Path, bakPath, overwrite: true);
                    manifest.Files.Add(new BackupFileEntry(t.Path, bakPath));
                    File.WriteAllText(t.Path, nxt, new UTF8Encoding(false));
                }
            }
        }

        string title = prof["title"]?.GetValue<string>() ?? req.GameName;
        if (!req.DryRun && manifest.Files.Count > 0)
        {
            Directory.CreateDirectory(bkDir);
            AtomicJsonStore.WriteJson(Path.Combine(bkDir, "manifest.json"), manifest, JsonOpts);
            _runner.Log("Curated Tune", $"Applied DF/HUB curated profile to {req.GameName}");
            LiveEventBus.Emit(
                category: "action_applied",
                title: $"Curated Profile Applied: {title}",
                summary: $"Updated {changes.Count} config file(s) with 1-click Undo backup",
                severity: "success",
                beforeValue: "Default INI",
                afterValue: "Curated Optimal Profile",
                details: changes,
                refreshTargets: new[] { "games" },
                source: "Game Optimization Engine");
        }

        return new
        {
            ok = true,
            dryRun = req.DryRun,
            changedCount = changes.Count,
            changes,
            skippedReadOnly = skippedRo,
            backupDir = (!req.DryRun && manifest.Files.Count > 0) ? bkDir : null,
            message = changes.Count == 0
                ? $"'{title}' already matches its curated DF/HUB optimal settings!"
                : req.DryRun
                    ? $"Preview curated '{title}': {changes.Count} file(s) would be updated."
                    : $"Applied curated DF/HUB settings to '{title}' ({changes.Count} file(s), 1-click Undo saved!)."
        };
    }

    private static JsonObject BuildFallbackOptimizedProfile(
        string gameName,
        string engine,
        List<(string Kind, string Path, bool ReadOnly)> targets,
        HardwareTierProfile hw)
    {
        string eng = engine ?? "";
        string gn = gameName ?? "";
        bool isUe = eng.Contains("Unreal", StringComparison.OrdinalIgnoreCase) || targets.Any(t => t.Kind is "ue-engine" or "ue-gus");
        bool isSource = targets.Any(t => t.Kind == "source-autoexec") || SourceEngineGameRx().IsMatch(gn);
        bool isFast = isSource || FastShooterRx().IsMatch(gn);
        bool isUnity = eng.Contains("Unity", StringComparison.OrdinalIgnoreCase);
        bool isCreation = eng.Contains("Creation", StringComparison.OrdinalIgnoreCase) || CreationEngineGameRx().IsMatch(gn);
        bool isRe = eng.Contains("RE Engine", StringComparison.OrdinalIgnoreCase) || ReEngineGameRx().IsMatch(gn);
        bool isRed = eng.Contains("REDengine", StringComparison.OrdinalIgnoreCase);

        string badge = "Auto Engine Baseline";
        string detectedEngine;
        string summary;
        string upscalerTip;
        string estGain;
        bool canApply = false;
        JsonObject? iniCfg = null;
        var settings = new JsonArray();

        static JsonObject Row(string name, string value, string impact, string why, bool isFree = false, bool isBig = false)
            => new() { ["name"] = name, ["value"] = value, ["impact"] = impact, ["why"] = why, ["isFree"] = isFree, ["isBigWin"] = isBig };

        if (isUe)
        {
            detectedEngine = string.IsNullOrWhiteSpace(eng) ? "Unreal Engine 4/5" : eng;
            estGain = isFast ? "+25–40% FPS (Low Latency)" : "+15–30% FPS vs Epic";
            summary = "Auto-generated Unreal Engine sweet-spot baseline for your detected hardware (no hand-tested DF/HUB guide exists in DB yet — paste one via Import Guide to override!).";
            upscalerTip = isFast ? "Native 1080p/4K or FSR 3.1 Quality (zero Frame Gen)." : $"{hw.RecommendedUpscaler} (Frame Gen OFF).";
            canApply = true;
            string heavyVal = isFast ? "1" : "1";
            iniCfg = new JsonObject
            {
                ["scalability"] = new JsonObject
                {
                    ["sg.ViewDistanceQuality"] = "2",
                    ["sg.ShadowQuality"] = heavyVal,
                    ["sg.EffectsQuality"] = heavyVal,
                    ["sg.PostProcessQuality"] = "1",
                    ["sg.AtmosphereQuality"] = heavyVal,
                    ["sg.AmbientOcclusionQuality"] = heavyVal,
                    ["sg.ReflectionQuality"] = heavyVal
                },
                ["engine"] = new JsonObject
                {
                    ["r.VolumetricFog.GridPixelSize"] = "16",
                    ["r.Shadow.CSM.MaxCascades"] = "3"
                }
            };
            settings.Add(Row("Texture Quality", $"{hw.TextureBudget} ({(hw.VramGb >= 12 ? 3 : 2)})", "Free (VRAM)", $"Matched to {hw.VramGb} GB VRAM.", isFree: true));
            settings.Add(Row("Anisotropic Filtering", "16x", "Free", "Sharp ground/surfaces at near-zero cost.", isFree: true));
            settings.Add(Row("Atmosphere / Fog", "Medium (1) + Grid 16", "+6–12% FPS", "Biggest UE fog win with mood kept intact.", isBig: true));
            settings.Add(Row("Reflections & AO", "Medium (1)", "+8–14% FPS", "Saves Lumen/SSR overhead with low visual delta.", isBig: true));
            settings.Add(Row("Shadows & Effects", "Medium (1) + 3 CSM", "+6–12% FPS", "Keeps 1% lows stable during busy combat.", isBig: true));
            settings.Add(Row("Motion Blur / DoF / Grain", "OFF", "Clarity", "Killed cleanly in Engine.ini.", isFree: true));
        }
        else if (isFast)
        {
            detectedEngine = isSource ? "Source / Source 2" : (string.IsNullOrWhiteSpace(eng) ? "Fast Shooter" : eng);
            estGain = $"Targets {hw.Recommended480Cap} / {hw.RecommendedVrrCap} FPS";
            summary = "Auto-generated competitive high-Hz baseline: prioritize clarity, raw mouse input, and minimal frame-time spikes.";
            upscalerTip = "Native 1080p @ 480Hz (avoid FSR 4 INT8 overhead; FSR 3.1/CAS only if needed).";
            settings.Add(Row("Frame Rate Cap", $"{hw.Recommended480Cap} (480Hz) / {hw.RecommendedVrrCap} (240Hz)", "FreeSync Sweet Spot", "Inside VRR range with zero VSync latency.", isFree: true));
            settings.Add(Row("Raw Mouse Input", "ON (m_rawinput 1)", "Zero Smoothing", "1:1 aim response.", isFree: true));
            settings.Add(Row("Shadows / Volumetrics / Particles", "Low / Medium", "+20–40% FPS", "Cleaner sightlines & higher 1% lows.", isBig: true));
            settings.Add(Row("Textures / Anisotropy", "High / 16x", "Free (VRAM)", "Sharp edges for target acquisition.", isFree: true));
            settings.Add(Row("Motion Blur / DoF / VSync", "OFF", "Essential", "Zero smear & minimal input lag.", isFree: true));
        }
        else if (isUnity)
        {
            detectedEngine = "Unity";
            estGain = "+15–30% FPS (3D Unity)";
            summary = "Auto-generated Unity baseline (most 2D Unity games hit full Hz maxed natively; dial back Vegetation/Fog/Shadows only in heavy 3D titles).";
            upscalerTip = "Native 4K first; use Quality upscaling only if below target Hz.";
            settings.Add(Row("Textures", $"{hw.TextureBudget}", "Free (VRAM)", $"Fits cleanly in {hw.VramGb} GB VRAM.", isFree: true));
            settings.Add(Row("Vegetation / Grass", "Medium", "+10–20% FPS", "Biggest cost in 3D Unity open worlds.", isBig: true));
            settings.Add(Row("Fog / Volumetrics", "Low / Medium", "+8–14% FPS", "Big GPU win in lit outdoor scenes.", isBig: true));
            settings.Add(Row("Shadow Distance / Quality", "Medium / 80%", "+5–10% FPS", "Reduces CPU draw calls.", isBig: true));
            settings.Add(Row("Motion Blur / VSync", "OFF", "Clarity", "Use FreeSync cap instead.", isFree: true));
        }
        else if (isCreation)
        {
            detectedEngine = "Creation Engine";
            estGain = "+15–30% CPU/GPU FPS";
            summary = "Auto-generated Creation Engine baseline: Shadow Distance & Volumetrics dominate FPS, while Exclusive FS + VSync OFF smooth pacing.";
            upscalerTip = "Native 4K or FSR Quality; keep physics cap safe.";
            settings.Add(Row("Shadow Distance", "Medium", "+12–20% CPU/GPU", "Huge town & exterior win.", isBig: true));
            settings.Add(Row("Volumetric Lighting / Godrays", "Low / Medium", "+8–14% FPS", "Heavy cost in forests & sunrise.", isBig: true));
            settings.Add(Row("Textures", "Ultra / High", "Free (VRAM)", "Zero FPS hit on 12 GB+ VRAM.", isFree: true));
            settings.Add(Row("Display / VSync", "Exclusive FS, VSync OFF", "Low Latency", "Use FreeSync cap for smooth frametimes.", isFree: true));
        }
        else if (isRe)
        {
            detectedEngine = "RE Engine";
            estGain = "+20–35% FPS vs Max";
            summary = "Auto-generated RE Engine baseline: RT & Hair Strands cost huge frames; keep VRAM usage strictly below physical GPU memory.";
            upscalerTip = "Native 4K or FSR/XeSS Quality (avoid FSR 1).";
            settings.Add(Row("Ray Tracing & Hair Strands", "OFF", "+25–40% FPS", "High cost, minor visual return.", isBig: true));
            settings.Add(Row("Shadow Cache", "ON", "Smoother 1% Lows", "Prevents shadow re-render stutters.", isFree: true));
            settings.Add(Row("Textures", $"Stay below {hw.VramGb} GB VRAM", "No Stutter", "Prevents mipmap blur & hitches.", isFree: true));
            settings.Add(Row("Ambient Occlusion", "FidelityFX CACAO", "Balanced", "Crisp grounding shadows.", isFree: false));
        }
        else if (isRed)
        {
            detectedEngine = "REDengine";
            estGain = "+25–40% FPS (RT OFF)";
            summary = "Auto-generated REDengine baseline: Volumetric Clouds/Fog, SSR, and Crowd Density are the big knobs.";
            upscalerTip = $"{hw.RecommendedUpscaler} (RT OFF).";
            settings.Add(Row("Ray Tracing", "OFF", "+35–50% FPS", "Huge GPU + CPU frametime savings.", isBig: true));
            settings.Add(Row("Volumetric Clouds / Fog", "Medium", "+10–15% FPS", "Minimal visual loss.", isBig: true));
            settings.Add(Row("Crowd Density", "Medium", "CPU 1% Lows", "Eliminates city micro-dips.", isBig: true));
            settings.Add(Row("Textures / Anisotropy", "Ultra / 16x", "Free (VRAM)", "Crisp detail on 12 GB+ VRAM.", isFree: true));
        }
        else
        {
            detectedEngine = string.IsNullOrWhiteSpace(eng) ? "Standard / 2D / Indie" : eng;
            estGain = $"Max 4K @ {hw.ActiveHz}Hz Easily";
            summary = "No heavy DF/HUB tuning needed — this game should run at full Max natively on your GPU. Pull PCGW Specs or paste a guide anytime to customize.";
            upscalerTip = "Native resolution (NO upscaling needed for crisp artwork/text).";
            settings.Add(Row("All Graphics Settings", "Max / High", "Free", $"Runs smoothly natively on {hw.GpuName}.", isFree: true));
            settings.Add(Row("Upscaling", "OFF (Native)", "Sharpest Image", "Avoids blur on 2D art, UI, and cel-shaded graphics.", isFree: true));
            settings.Add(Row("Anisotropic Filtering", "16x", "Free", "Keeps angled textures sharp.", isFree: true));
            settings.Add(Row("Motion Blur / VSync", "OFF", "Clarity & Latency", $"Use FreeSync cap ({hw.RecommendedVrrCap} FPS).", isFree: true));
        }

        return new JsonObject
        {
            ["id"] = $"auto-{Slug(gameName)}",
            ["title"] = string.IsNullOrWhiteSpace(gameName) ? "This Game" : gameName,
            ["engine"] = detectedEngine,
            ["source"] = badge,
            ["estimatedGain"] = estGain,
            ["summary"] = summary,
            ["upscalerTip"] = upscalerTip,
            ["isAutoBaseline"] = true,
            ["canApplyIni"] = canApply,
            ["iniConfig"] = iniCfg,
            ["targets"] = new JsonObject
            {
                ["desk4k240"] = isFast ? $"Native/FSR Quality -> up to 230 FPS cap." : $"4K ({hw.TextureBudget} textures) -> target up to 230 FPS cap.",
                ["tv4k120"] = "4K HDR -> smooth 116 FPS lock on 48\" TV.",
                ["desk1080p480"] = isFast ? "Native 1080p -> 460 FPS cap, raw input, zero blur." : "Native 1080p -> effortless high refresh."
            },
            ["settings"] = settings
        };
    }

    // =========================================================================
    // 2B. ACTIVE-DISPLAY HDR PEAK-NITS SYNC (SAFE: NEVER ENABLES HDR ON SDR!)
    // =========================================================================
    public int GetActivePeakNits(HardwareTierProfile hw)
    {
        int desk240 = 1200, desk480 = 500, tv48 = 800;
        try
        {
            string cfgPath = Path.Combine(ProcessRunner.GameToolsDir, "hdr-nits-config.json");
            if (File.Exists(cfgPath))
            {
                var node = JsonNode.Parse(File.ReadAllText(cfgPath));
                desk240 = node?["Desk32PeakNits"]?.GetValue<int>() ?? desk240;
                desk480 = node?["Desk480PeakNits"]?.GetValue<int>() ?? desk480;
                tv48 = node?["Tv48PeakNits"]?.GetValue<int>() ?? tv48;
            }
            string dispPath = Path.Combine(ProcessRunner.GameToolsDir, "active-display-mode.txt");
            if (File.Exists(dispPath) && File.ReadAllText(dispPath).Trim().Equals("TV", StringComparison.OrdinalIgnoreCase))
                return tv48;
        }
        catch { }
        return hw.ActiveHz >= 360 ? desk480 : desk240;
    }

    public static string SyncHdrNitsInGusText(string raw, int peakNits, out bool changed)
    {
        changed = false;
        if (!HdrDisplayNitsLineRx().IsMatch(raw)) return raw;
        bool hdrActive = HdrOutputEnabledTrueRx().IsMatch(raw);
        if (!hdrActive) return raw; // Never alter SDR games!
        string next = HdrDisplayNitsReplaceRx().Replace(raw, $"${{1}}{peakNits}");
        changed = next != raw;
        return next;
    }

    public int EnsureGameHdrNitsBeforeLaunch(string gameName, string gameDir, string exeName, string? overrideLocalAppData = null, int? overridePeakNits = null)
    {
        try
        {
            var running = GetRunningProcessNames();
            string exeBase = Path.GetFileNameWithoutExtension(exeName ?? "").ToLowerInvariant();
            if (!string.IsNullOrEmpty(exeBase) && running.Contains(exeBase)) return 0;

            var hw = _hwTv.GetHardwareTierProfile();
            int peakNits = overridePeakNits ?? GetActivePeakNits(hw);
            int updated = 0;

            foreach (var t in FindPerGameConfigFiles(gameName, gameDir, exeName, overrideLocalAppData))
            {
                if (t.Kind != "ue-gus" || t.ReadOnly) continue;
                string raw;
                try { raw = File.ReadAllText(t.Path); } catch { continue; }
                string nxt = SyncHdrNitsInGusText(raw, peakNits, out bool changed);
                if (!changed) continue;
                try
                {
                    File.WriteAllText(t.Path, nxt, new UTF8Encoding(false));
                    updated++;
                    _runner.Log("HDR Pre-Launch", $"Synced {gameName} HDRDisplayOutputNits -> {peakNits}");
                }
                catch { }
            }
            return updated;
        }
        catch { return 0; }
    }

    public static (string Mode, string Reason) RecommendQualityMode(HardwareTierProfile hw, string gameName, double? capAvgFps)
    {
        bool isFast = FastShooterRx().IsMatch(gameName ?? "");
        bool isLight = LightHighFpsRx().IsMatch(gameName ?? "");
        bool isHeavyAction = HeavyAaaRx().IsMatch(gameName ?? "") || HeavyActionExtraRx().IsMatch(gameName ?? "");
        int targetHz = hw.ActiveHz >= 60 ? hw.ActiveHz : 60;

        if (isFast)
            return ("high_fps", "Fast shooter: High-FPS 200+ keeps Textures sharp while cutting heavy fog/reflections/shadows for lowest latency.");
        if (capAvgFps.HasValue && capAvgFps.Value > 0 && capAvgFps.Value < targetHz * 0.85)
            return ("high_fps", $"CapFrameX avg {capAvgFps.Value:F1} FPS is below your {targetHz}Hz target — High-FPS 200+ recovers +15–30% real frames.");
        if (isLight && !isHeavyAction)
            return ("quality", "Lightweight game: Max Quality holds high refresh effortlessly on your GPU.");
        if (isHeavyAction)
            return ("high_fps", $"Action/heavy AAA on {targetHz}Hz OLED: High-FPS 200+ keeps Ultra textures while dropping the 5 costliest settings to Medium.");
        return ("balanced", $"Balanced sweet spot: Ultra textures ({hw.TextureBudget}) + High shadows/effects for {hw.GpuName}.");
    }

    // =========================================================================
    // 3. APPLY & REVERT PER-GAME TUNE (100% REVERSIBLE, DRYRUN SUPPORTED)
    // =========================================================================
    public object ApplyPerGameTune(PerGameTuneRequest req)
    {
        var hw = _hwTv.GetHardwareTierProfile();
        var running = GetRunningProcessNames();
        string exeBase = Path.GetFileNameWithoutExtension(req.ExeName ?? "").ToLowerInvariant();
        if (!req.DryRun && !string.IsNullOrEmpty(exeBase) && running.Contains(exeBase))
            return new { ok = false, message = $"Skipped because '{req.GameName}' is currently running. Close the game first." };

        var targets = new List<(string Kind, string Path, bool ReadOnly)>();
        if (!string.IsNullOrWhiteSpace(req.OverrideConfigDir) && Directory.Exists(req.OverrideConfigDir))
        {
            targets.AddRange(ScanConfigDir(req.OverrideConfigDir));
        }
        else
        {
            targets.AddRange(FindPerGameConfigFiles(req.GameName, req.GameDir, req.ExeName, req.OverrideLocalAppData));
        }

        if (targets.Count == 0)
            return new { ok = false, message = $"No supported UE/Source/DOOM config files found for '{req.GameName}'. Use Global Zero-Blur or ShaderToggler.addon64." };

        int texQ = hw.TextureBudget switch { "Ultra" => 3, "High" => 2, "Medium" => 1, _ => 0 };
        string qMode = (req.QualityMode ?? "optimal").Trim().ToLowerInvariant();
        if (qMode is not ("optimal" or "quality" or "balanced" or "high_fps")) qMode = "optimal";
        bool isOptimal = qMode == "optimal";
        bool isHighFps = qMode == "high_fps";
        bool isMaxQ = qMode == "quality";
        int cap=req.OverrideFps is >0 and <=1000 ? req.OverrideFps.Value : hw.RecommendedVrrCap;
        int targetPeakNits = req.OverridePeakNits ?? GetActivePeakNits(hw);

        JsonObject? optProfile = isOptimal
            ? (_guideImport.GetCustomOverride(req.GameName) ?? FindOptimizedProfile(req.GameName) ?? BuildFallbackOptimizedProfile(req.GameName, req.Engine, targets, hw))
            : null;
        var optScal = new List<(string, string)>();
        var optEng = new List<(string, string)>();
        if (optProfile?["iniConfig"] is JsonObject optIni)
        {
            if (optIni["scalability"] is JsonObject scObj)
                foreach (var kv in scObj) if (kv.Value != null) optScal.Add((kv.Key, kv.Value.ToString()));
            if (optIni["engine"] is JsonObject enObj)
                foreach (var kv in enObj) if (kv.Value != null) optEng.Add((kv.Key, kv.Value.ToString()));
        }

        // Textures & Anisotropy stay max on 12GB+ VRAM even in High-FPS 200+ (virtually free on 16GB!).
        int fxQ = isHighFps ? 1 : isMaxQ ? 3 : hw.GpuTier switch { "Ultra" => 3, "High" => 3, "Mid" => 2, _ => 1 };
        int shadowQ = isHighFps ? 1 : isMaxQ ? 3 : hw.GpuTier switch { "Ultra" => 2, "High" => 2, "Mid" => 1, _ => 1 };
        int atmoQ = isHighFps ? 1 : isMaxQ ? 3 : 2;
        int reflQ = isHighFps ? 1 : isMaxQ ? 3 : 2;
        int aoQ = isHighFps ? 1 : isMaxQ ? 3 : 2;
        int anisoQ = hw.VramGb >= 8 ? 3 : 2;
        int streamPoolMb = hw.VramGb >= 16 ? 8192 : hw.VramGb >= 12 ? 6144 : hw.VramGb >= 8 ? 4096 : 2048;

        var changes = new List<string>();
        var skippedRo = new List<string>();
        var manifest = new TuneBackupManifest
        {
            GameId = string.IsNullOrWhiteSpace(req.GameId) ? Slug(req.GameName) : req.GameId,
            GameName = req.GameName,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string bkDir = Path.Combine(TuneBackupRoot, Slug(manifest.GameId), stamp);

        foreach (var t in targets)
        {
            if (t.ReadOnly)
            {
                skippedRo.Add(Path.GetFileName(t.Path) + " (ReadOnly HDR-locked)");
                continue;
            }
            string raw;
            try { raw = File.ReadAllText(t.Path); } catch { continue; }
            string nxt = raw;
            var fileChanges = new List<string>();

            if (t.Kind == "ue-engine")
            {
                if (req.ZeroBlur)
                {
                    var (u, ch) = UpsertIniKeys(nxt, "SystemSettings", UeBlurKills);
                    if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
                }
                if (req.SkipIntros)
                {
                    var (u, ch) = UpsertIniKeys(nxt, "/Script/MoviePlayer.MoviePlayerSettings", new[] { ("bWaitForMoviesToComplete", "False") });
                    if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
                }
                var engMerged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (req.IncludeEnginePerf)
                {
                    engMerged["r.Streaming.PoolSize"] = streamPoolMb.ToString();
                    engMerged["r.Streaming.LimitPoolSizeToVRAM"] = "1";
                    engMerged["r.ShaderPipelineCache.Enabled"] = "1";
                    engMerged["r.MaxAnisotropy"] = "16";
                }
                if (req.GraphicsByVram && isHighFps)
                {
                    engMerged["r.VolumetricFog.GridPixelSize"] = "16";
                    engMerged["r.Shadow.CSM.MaxCascades"] = "3";
                }
                else if (req.GraphicsByVram && isOptimal && optEng.Count > 0)
                {
                    foreach (var (k, v) in optEng) engMerged[k] = v;
                }
                if(req.RenderPercent is >=50 and <=100)engMerged["r.ScreenPercentage"]=req.RenderPercent.Value.ToString();
                if (engMerged.Count > 0)
                {
                    var (u, ch) = UpsertIniKeys(nxt, "SystemSettings", engMerged.Select(kv => (kv.Key, kv.Value)));
                    if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
                }
            }
            else if (t.Kind == "ue-gus")
            {
                if (req.ZeroBlur)
                {
                    string b = GusBlurBoolTrueRx().Replace(nxt, "$1False");
                    b = GusBlurNumericNonZeroRx().Replace(b, "$10");
                    if (b != nxt) { nxt = b; fileChanges.Add("GUS blur flags -> False/0"); }
                }
                if (req.GraphicsByVram)
                {
                    var gusMerged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["sg.TextureQuality"] = texQ.ToString(),
                        ["sg.ResolutionQuality"] = "100.000000"
                    };
                    if (isOptimal && optScal.Count > 0)
                    {
                        foreach (var (k, v) in optScal) gusMerged[k] = v;
                        if (SgAnisotropyKeyRx().IsMatch(nxt)) gusMerged["sg.AnisotropyQuality"] = anisoQ.ToString();
                    }
                    else
                    {
                        gusMerged["sg.ShadowQuality"] = shadowQ.ToString();
                        gusMerged["sg.EffectsQuality"] = fxQ.ToString();
                        gusMerged["sg.PostProcessQuality"] = isHighFps ? "1" : "2";
                        if (SgAtmosphereKeyRx().IsMatch(nxt)) gusMerged["sg.AtmosphereQuality"] = atmoQ.ToString();
                        if (SgReflectionKeyRx().IsMatch(nxt)) gusMerged["sg.ReflectionQuality"] = reflQ.ToString();
                        if (SgAmbientOcclusionKeyRx().IsMatch(nxt)) gusMerged["sg.AmbientOcclusionQuality"] = aoQ.ToString();
                        if (SgAnisotropyKeyRx().IsMatch(nxt)) gusMerged["sg.AnisotropyQuality"] = anisoQ.ToString();
                    }

                    var (u, ch) = UpsertIniKeys(nxt, "ScalabilityGroups", gusMerged.Select(kv => (kv.Key, kv.Value)));
                    if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
                }
                if(!req.ExclusiveFullscreenVsyncOff && req.OverrideFps is >0 and <=1000)
                {
                    var (capped, capChanges)=UpsertIniKeys(nxt,"/Script/Engine.GameUserSettings",new[]{("FrameRateLimit",$"{cap}.000000")});
                    if(capChanges.Count>0){nxt=capped;fileChanges.AddRange(capChanges);}
                }
                if (req.ExclusiveFullscreenVsyncOff)
                {
                    var (u, ch) = UpsertIniKeys(nxt, "/Script/Engine.GameUserSettings", new[]
                    {
                        ("bUseVSync", "False"),
                        ("FullscreenMode", "0"),
                        ("FrameRateLimit", $"{cap}.000000")
                    });
                    if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
                }
                if (req.SyncHdrNits)
                {
                    string h = SyncHdrNitsInGusText(nxt, targetPeakNits, out bool hCh);
                    if (hCh) { nxt = h; fileChanges.Add($"HDRDisplayOutputNits -> {targetPeakNits}"); }
                }
            }
            else if (t.Kind == "ue-input" && req.RawMouse)
            {
                var (u, ch) = UpsertIniKeys(nxt, "/Script/Engine.InputSettings", new[] { ("bEnableMouseSmoothing", "False") });
                if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
            }
            else if (t.Kind == "source-autoexec")
            {
                var pairs = new List<(string, string)>();
                if (req.ZeroBlur)
                {
                    pairs.Add(("mat_motion_blur_enabled", "0"));
                    pairs.Add(("mat_motion_blur_forward_enabled", "0"));
                    pairs.Add(("mat_dof_enabled", "0"));
                    pairs.Add(("mat_grain_scale_override", "0"));
                }
                if (req.ExclusiveFullscreenVsyncOff)
                {
                    pairs.Add(("mat_vsync", "0"));
                    pairs.Add(("fps_max", cap.ToString()));
                }
                else if(req.OverrideFps is >0 and <=1000)pairs.Add(("fps_max",cap.ToString()));
                if (req.RawMouse) pairs.Add(("m_rawinput", "1"));
                var (u, ch) = UpsertSpaceCfg(nxt, pairs);
                if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
            }
            else if (t.Kind == "doom-local")
            {
                var pairs = new List<(string, string)>();
                if (req.ZeroBlur)
                {
                    pairs.Add(("r_motionBlur", "0"));
                    pairs.Add(("r_motionBlurQuality", "0"));
                    pairs.Add(("r_blurRadialScale", "0"));
                    pairs.Add(("r_blurRadialQuality", "0"));
                    pairs.Add(("r_dof", "0"));
                    pairs.Add(("r_chromaticAberration", "0"));
                    pairs.Add(("r_filmGrain", "0"));
                }
                if (req.ExclusiveFullscreenVsyncOff) pairs.Add(("r_fullscreen", "2"));
                var (u, ch) = UpsertQuotedCfg(nxt, pairs);
                if (ch.Count > 0) { nxt = u; fileChanges.AddRange(ch); }
            }

            if (fileChanges.Count > 0 && nxt != raw)
            {
                changes.Add($"{Path.GetFileName(t.Path)}: {string.Join(", ", fileChanges)}");
                if (!req.DryRun)
                {
                    Directory.CreateDirectory(bkDir);
                    string bakName = $"{ShortHash(t.Path)}_{Path.GetFileName(t.Path)}";
                    string bakPath = Path.Combine(bkDir, bakName);
                    File.Copy(t.Path, bakPath, overwrite: true);
                    manifest.Files.Add(new BackupFileEntry(t.Path, bakPath));
                    // Journal every completed backup before its corresponding write, even on a partial apply.
                    AtomicJsonStore.WriteJson(Path.Combine(bkDir, "manifest.json"), manifest, JsonOpts);
                    File.WriteAllText(t.Path, nxt, new UTF8Encoding(false));
                }
            }
        }

        if (!req.DryRun && manifest.Files.Count > 0)
        {
            Directory.CreateDirectory(bkDir);
            AtomicJsonStore.WriteJson(Path.Combine(bkDir, "manifest.json"), manifest, JsonOpts);
            _runner.Log("Adaptive Tune", $"Applied {manifest.Files.Count} config tweak(s) to {req.GameName} (backup saved)");
            LiveEventBus.Emit(
                category: "action_applied",
                title: $"Adaptive Tune Applied ({qMode}): {req.GameName}",
                summary: $"Tuned {changes.Count} file(s) for {hw.GpuName} ({hw.TextureBudget} textures, {cap} FPS cap)",
                severity: "success",
                beforeValue: "Previous Config",
                afterValue: $"{qMode} • {cap} FPS Cap",
                details: changes,
                refreshTargets: new[] { "games" },
                source: "Game Optimization Engine");
        }

        return new
        {
            ok = true,
            dryRun = req.DryRun,
            qualityMode = qMode,
            hardware = hw,
            changedCount = changes.Count,
            changes,
            skippedReadOnly = skippedRo,
            backupDir = (!req.DryRun && manifest.Files.Count > 0) ? bkDir : null,
            message = changes.Count == 0
                ? $"No writable setting changes ({qMode}). Check skipped files and supported settings."
                : req.DryRun
                    ? $"Preview ({qMode}): {changes.Count} file(s) would be tuned for {hw.GpuName} ({hw.TextureBudget} textures, {cap} cap)."
                    : $"Tuned {changes.Count} file(s) [{qMode}] for {hw.GpuName} ({hw.TextureBudget} textures, {cap} cap) with 1-click Undo backup!"
        };
    }

    // Batch High-FPS 200+ Sweep across all UE games (LocalAppData + in-folder game vaults; skips running & ReadOnly HDR-locked files!)
    public object RunGlobalHighFpsSweep(bool dryRun = true, string? overrideLocalAppData = null)
    {
        var hw = _hwTv.GetHardwareTierProfile();
        int texQ = hw.TextureBudget switch { "Ultra" => 3, "High" => 2, "Medium" => 1, _ => 0 };
        int anisoQ = hw.VramGb >= 8 ? 3 : 2;
        var running = GetRunningProcessNames();
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string bkDir = Path.Combine(HighFpsBackupRoot, stamp);
        var manifest = new TuneBackupManifest { GameId = "_global_high_fps", GameName = "Global High-FPS 200+", CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
        int gusChanged = 0, engChanged = 0, skippedRo = 0, skippedRun = 0;

        var scanRoots = new List<string>();
        string localApp = overrideLocalAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (Directory.Exists(localApp)) scanRoots.Add(localApp);
        if (string.IsNullOrEmpty(overrideLocalAppData) && !PcProfileManager.PortableIsolatedMode)
        {
            foreach (var v in PcProfileManager.Current.AllGameVaults())
                if (Directory.Exists(v) && !v.EndsWith(@":\", StringComparison.Ordinal)) scanRoots.Add(v);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in scanRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(root); } catch { continue; }
            foreach (var sub in subs)
            {
                string sn = Path.GetFileName(sub).ToLowerInvariant();
                string snCompact = sn.Replace(" ", "").Replace("-", "").Replace("_", "");
                if (sn is "eosuserhelper" or "unrealengine" or "temp" or "microsoft" or "google" or "packages" or "programs" or "cache" or "pip" or "npm-cache" or "nuget" or "discord" or "steam" or "mozilla" or "nvidia" or "amd" or "intel" or "crashdumps" or "d3dscache") continue;
                bool isRunning = running.Contains(sn) || running.Contains(sn + "-win64-shipping")
                    || (snCompact.Contains("liesofp") && (running.Contains("lop-win64-shipping") || running.Contains("lop")));
                if (isRunning) { skippedRun++; continue; }

                foreach (var ini in FindSavedConfigInis(sub, maxDepth: 5))
                {
                    if (!seen.Add(Path.GetFullPath(ini))) continue;
                    string fn = Path.GetFileName(ini).ToLowerInvariant();
                    if ((File.GetAttributes(ini) & FileAttributes.ReadOnly) != 0) { skippedRo++; continue; }
                    string raw;
                    try { raw = File.ReadAllText(ini); } catch { continue; }
                    string nxt = raw;
                    List<string> ch;
                    if (fn == "gameusersettings.ini")
                    {
                        var pairs = new List<(string, string)>
                        {
                            ("sg.TextureQuality", texQ.ToString()),
                            ("sg.ShadowQuality", "1"),
                            ("sg.EffectsQuality", "1")
                        };
                        if (SgAtmosphereKeyRx().IsMatch(nxt)) pairs.Add(("sg.AtmosphereQuality", "1"));
                        if (SgReflectionKeyRx().IsMatch(nxt)) pairs.Add(("sg.ReflectionQuality", "1"));
                        if (SgAmbientOcclusionKeyRx().IsMatch(nxt)) pairs.Add(("sg.AmbientOcclusionQuality", "1"));
                        if (SgAnisotropyKeyRx().IsMatch(nxt)) pairs.Add(("sg.AnisotropyQuality", anisoQ.ToString()));
                        (nxt, ch) = UpsertIniKeys(nxt, "ScalabilityGroups", pairs);
                        if (ch.Count > 0 && nxt != raw) gusChanged++;
                    }
                    else
                    {
                        (nxt, ch) = UpsertIniKeys(nxt, "SystemSettings", new[]
                        {
                            ("r.VolumetricFog.GridPixelSize", "16"),
                            ("r.Shadow.CSM.MaxCascades", "3")
                        });
                        if (ch.Count > 0 && nxt != raw) engChanged++;
                    }
                    if (ch.Count > 0 && nxt != raw && !dryRun)
                    {
                        Directory.CreateDirectory(bkDir);
                        string bakPath = Path.Combine(bkDir, $"{ShortHash(ini)}_{Path.GetFileName(ini)}");
                        File.Copy(ini, bakPath, overwrite: true);
                        manifest.Files.Add(new BackupFileEntry(ini, bakPath));
                        File.WriteAllText(ini, nxt, new UTF8Encoding(false));
                    }
                }
            }
        }

        if (!dryRun && manifest.Files.Count > 0)
        {
            Directory.CreateDirectory(bkDir);
            AtomicJsonStore.WriteJson(Path.Combine(bkDir, "manifest.json"), manifest, JsonOpts);
            _runner.Log("High-FPS 200+", $"Applied global High-FPS sweep: GUS={gusChanged}, Engine={engChanged} (skipped running={skippedRun}, RO={skippedRo})");
            LiveEventBus.Emit(
                category: "action_applied",
                title: "Global High-FPS 200+ Sweep Applied",
                summary: $"Updated {gusChanged} GameUserSettings.ini & {engChanged} Engine.ini file(s) with Undo backup",
                severity: "success",
                afterValue: $"{gusChanged + engChanged} UE configs tuned",
                refreshTargets: new[] { "games" },
                source: "Game Optimization Engine");
        }
        return new
        {
            ok = true,
            dryRun,
            gusChanged,
            engChanged,
            skippedReadOnly = skippedRo,
            skippedRunning = skippedRun,
            backupDir = (!dryRun && manifest.Files.Count > 0) ? bkDir : null,
            message = dryRun
                ? $"Preview High-FPS 200+: {gusChanged} GameUserSettings.ini & {engChanged} Engine.ini would update (skipped {skippedRun} running, {skippedRo} ReadOnly)."
                : $"Applied High-FPS 200+ globally: {gusChanged} GameUserSettings.ini & {engChanged} Engine.ini updated (1-click Undo backup saved!)."
        };
    }

    public object UndoGlobalHighFpsSweep()
    {
        if (!Directory.Exists(HighFpsBackupRoot))
            return new { ok = false, message = "No Global High-FPS 200+ backup found yet." };
        var latest = new DirectoryInfo(HighFpsBackupRoot).GetDirectories().OrderByDescending(d => d.Name).FirstOrDefault();
        if (latest == null) return new { ok = false, message = "No High-FPS 200+ snapshots available." };
        string mp = Path.Combine(latest.FullName, "manifest.json");
        if (!File.Exists(mp)) return new { ok = false, message = "Backup manifest missing." };
        var manifest = JsonSerializer.Deserialize<TuneBackupManifest>(File.ReadAllText(mp), JsonOpts);
        int restored = RestoreManifest(manifest);
        Directory.Delete(latest.FullName, recursive: true);
        LiveEventBus.Emit(
            category: "action_applied",
            title: "Reverted Global High-FPS 200+ Sweep",
            summary: $"Restored {restored} config file(s) from backup",
            severity: "info",
            refreshTargets: new[] { "games" },
            source: "Game Optimization Engine");
        return new { ok = true, restored, message = $"Reverted Global High-FPS 200+ ({restored} file(s) restored)!" };
    }

    private static IEnumerable<string> FindSavedConfigInis(string root, int maxDepth)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (cur, d) = stack.Pop();
            if (cur.Contains(@"\Saved\Config\", StringComparison.OrdinalIgnoreCase)
                && !cur.Contains("CrashReportClient", StringComparison.OrdinalIgnoreCase))
            {
                string[] files = Array.Empty<string>();
                try { files = Directory.GetFiles(cur, "*.ini"); } catch { }
                foreach (var f in files)
                {
                    string fn = Path.GetFileName(f).ToLowerInvariant();
                    if (fn == "engine.ini" || fn == "gameusersettings.ini") yield return f;
                }
            }
            if (d >= maxDepth) continue;
            string[] subs = Array.Empty<string>();
            try { subs = Directory.GetDirectories(cur); } catch { }
            foreach (var s in subs)
            {
                string sn = Path.GetFileName(s).ToLowerInvariant();
                if (sn is "saves" or "backups" or "logs" or "node_modules" or "movies" or "paks" or "content") continue;
                stack.Push((s, d + 1));
            }
        }
    }

    public object RevertPerGameTune(string gameId)
    {
        string gRoot = Path.Combine(TuneBackupRoot, Slug(gameId));
        if (!Directory.Exists(gRoot))
            return new { ok = false, message = $"No backup found for '{gameId}'." };

        var latest = new DirectoryInfo(gRoot).GetDirectories().OrderByDescending(d => d.Name).FirstOrDefault();
        if (latest == null) return new { ok = false, message = "No backup snapshots available." };
        string mp = Path.Combine(latest.FullName, "manifest.json");
        if (!File.Exists(mp)) return new { ok = false, message = "Backup manifest missing." };

        var manifest = JsonSerializer.Deserialize<TuneBackupManifest>(File.ReadAllText(mp), JsonOpts);
        if(manifest==null || manifest.Files.Any(x=>!File.Exists(x.Backup)))
            return new {ok=false,message="Incomplete backup. Recovery files retained."};
        int restored = RestoreManifest(manifest);
        if(restored==0 || restored!=manifest.Files.Count+manifest.Registry.Count)
            return new {ok=false,restored,message="Partial restore. Recovery files retained."};
        Directory.Delete(latest.FullName, recursive: true);
        _runner.Log("Adaptive Tune", $"Reverted {restored} file(s) for {manifest?.GameName ?? gameId}");
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Reverted Per-Game Tune: {manifest?.GameName ?? gameId}",
            summary: $"Restored {restored} file(s) from {manifest?.CreatedAt}",
            severity: "info",
            refreshTargets: new[] { "games" },
            source: "Game Optimization Engine");
        return new { ok = true, restored, message = $"Restored {restored} file(s) from {manifest?.CreatedAt}!" };
    }

    public List<object> GetGameBackups(string gameId)
    {
        string gRoot = Path.Combine(TuneBackupRoot, Slug(gameId));
        if (!Directory.Exists(gRoot)) return new List<object>();
        var list = new List<object>();
        foreach (var d in new DirectoryInfo(gRoot).GetDirectories().OrderByDescending(x => x.Name).Take(5))
        {
            string mp = Path.Combine(d.FullName, "manifest.json");
            if (!File.Exists(mp)) continue;
            try
            {
                var m = JsonSerializer.Deserialize<TuneBackupManifest>(File.ReadAllText(mp), JsonOpts);
                list.Add(new { snapshot = d.Name, createdAt = m?.CreatedAt ?? d.Name, fileCount = m?.Files.Count ?? 0 });
            }
            catch { }
        }
        return list;
    }

    // =========================================================================
    // 4. PORTABLE GLOBAL ZERO-BLUR SWEEP & 1-CLICK UNDO (ZERO PYTHON REQUIRED!)
    // =========================================================================
    public object RunGlobalZeroBlur(bool dryRun = true, string? overrideLocalAppData = null, string? overrideRegSubKey = null)
    {
        string localApp = overrideLocalAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var running = GetRunningProcessNames();
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string bkDir = Path.Combine(GlobalBlurBackupRoot, stamp);
        var manifest = new TuneBackupManifest { GameId = "_global_zero_blur", GameName = "Global Zero-Blur", CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };

        int filesChanged = 0, regChanged = 0, skippedRo = 0;

        // A. UE Engine.ini & GameUserSettings.ini under LocalAppData
        if (Directory.Exists(localApp))
        {
            foreach (var sub in Directory.EnumerateDirectories(localApp))
            {
                string nm = Path.GetFileName(sub).ToLowerInvariant();
                if (nm is "eosuserhelper" or "unrealengine") continue;
                if (running.Contains(nm) || running.Contains(nm + "-win64-shipping")) continue;
                foreach (var rc in new[] { Path.Combine(sub, @"Saved\Config"), Path.Combine(sub, @"Steam\Saved\Config"), Path.Combine(sub, @"Saved\GDK\Config") })
                {
                    if (!Directory.Exists(rc)) continue;
                    foreach (var ini in Directory.EnumerateFiles(rc, "*.ini", SearchOption.AllDirectories))
                    {
                        string fn = Path.GetFileName(ini).ToLowerInvariant();
                        if (fn != "engine.ini" && fn != "gameusersettings.ini") continue;
                        if ((File.GetAttributes(ini) & FileAttributes.ReadOnly) != 0) { skippedRo++; continue; }
                        string raw;
                        try { raw = File.ReadAllText(ini); } catch { continue; }
                        string nxt = raw;
                        if (fn == "engine.ini")
                        {
                            (nxt, _) = UpsertIniKeys(raw, "SystemSettings", UeBlurKills);
                        }
                        else
                        {
                            nxt = GusBlurBoolTrueRx().Replace(nxt, "$1False");
                            nxt = GusBlurNumericNonZeroRx().Replace(nxt, "$10");
                        }
                        if (nxt != raw)
                        {
                            filesChanged++;
                            if (!dryRun)
                            {
                                Directory.CreateDirectory(bkDir);
                                string bakPath = Path.Combine(bkDir, $"{ShortHash(ini)}_{Path.GetFileName(ini)}");
                                File.Copy(ini, bakPath, overwrite: true);
                                manifest.Files.Add(new BackupFileEntry(ini, bakPath));
                                File.WriteAllText(ini, nxt, new UTF8Encoding(false));
                            }
                        }
                    }
                }
            }
        }

        // B. HKCU\Software blur registry sweep (skipping Windows/apps/browsers)
        string regRoot = string.IsNullOrWhiteSpace(overrideRegSubKey) ? "Software" : overrideRegSubKey;
        WalkBlurRegistry(regRoot, 0, dryRun, manifest, ref regChanged);

        if (!dryRun && (manifest.Files.Count > 0 || manifest.Registry.Count > 0))
        {
            Directory.CreateDirectory(bkDir);
            AtomicJsonStore.WriteJson(Path.Combine(bkDir, "manifest.json"), manifest, JsonOpts);
            _runner.Log("Zero-Blur", $"Global Zero-Blur applied: {manifest.Files.Count} file(s), {manifest.Registry.Count} registry key(s)");
            LiveEventBus.Emit(
                category: "action_applied",
                title: "Global Zero-Blur Sweep Applied",
                summary: $"Disabled blur across {manifest.Files.Count} config file(s) & {manifest.Registry.Count} registry key(s)",
                severity: "success",
                afterValue: "Motion Blur / DoF / Grain / CA OFF",
                refreshTargets: new[] { "games" },
                source: "Game Optimization Engine");
        }

        return new
        {
            ok = true,
            dryRun,
            filesChanged,
            regChanged,
            skippedReadOnly = skippedRo,
            backupDir = (!dryRun && (manifest.Files.Count > 0 || manifest.Registry.Count > 0)) ? bkDir : null,
            message = dryRun
                ? $"Preview: {filesChanged} config file(s) & {regChanged} registry blur key(s) would be turned OFF ({skippedRo} ReadOnly HDR-locked skipped)."
                : $"Global Zero-Blur complete: {filesChanged} file(s) & {regChanged} registry key(s) disabled (unique MD5 backups saved for 1-click Undo!)."
        };
    }

    public object UndoGlobalZeroBlur()
    {
        if (!Directory.Exists(GlobalBlurBackupRoot))
            return new { ok = false, message = "No in-app Global Zero-Blur backup found yet." };
        var latest = new DirectoryInfo(GlobalBlurBackupRoot).GetDirectories().OrderByDescending(d => d.Name).FirstOrDefault();
        if (latest == null) return new { ok = false, message = "No Global Zero-Blur snapshots available." };
        string mp = Path.Combine(latest.FullName, "manifest.json");
        if (!File.Exists(mp)) return new { ok = false, message = "Backup manifest missing." };
        var manifest = JsonSerializer.Deserialize<TuneBackupManifest>(File.ReadAllText(mp), JsonOpts);
        int restored = RestoreManifest(manifest);
        Directory.Delete(latest.FullName, recursive: true);
        LiveEventBus.Emit(
            category: "action_applied",
            title: "Reverted Global Zero-Blur Sweep",
            summary: $"Restored {restored} item(s) from backup",
            severity: "info",
            refreshTargets: new[] { "games" },
            source: "Game Optimization Engine");
        return new { ok = true, restored, message = $"Reverted Global Zero-Blur snapshot ({restored} item(s) restored)!" };
    }

    // =========================================================================
    // 5. v6.2 OPTISCALER 0.9.5 SMART RECOMMENDATION & 1-CLICK LIVE SWITCHER (ZERO FG)
    // =========================================================================
    public static (string RecMode, string RecLabel, string RunnerUpMode, string RunnerUpLabel, string Reason) RecommendUpscalerForGame(
        HardwareTierProfile hw, string gameName, bool isEsports480, double? capFrameXAvgFps)
    {
        bool isFast = isEsports480 || FastShooterRx().IsMatch(gameName ?? "");
        bool isLight = LightHighFpsRx().IsMatch(gameName ?? "") || (capFrameXAvgFps.HasValue && capFrameXAvgFps.Value >= 100.0);
        bool isHeavy = HeavyAaaRx().IsMatch(gameName ?? "") || (capFrameXAvgFps.HasValue && capFrameXAvgFps.Value > 0 && capFrameXAvgFps.Value < 95.0);

        if (hw.GpuVendor == "NVIDIA")
        {
            if (isFast || (isLight && !isHeavy))
                return ("native", "Native (Zero Upscale)", "dlss", "DLSS Quality",
                    $"{hw.GpuName}: holds high refresh cleanly native — DLSS Quality available as zero-FG runner-up.");
            return ("dlss", "DLSS Quality (Zero FG)", "native", "Native",
                $"{hw.GpuName} Tensor cores: DLSS Quality gives best sharpness/cost ratio with Frame Gen strictly OFF.");
        }
        if (hw.GpuVendor == "Intel")
        {
            if (isFast || (isLight && !isHeavy))
                return ("native", "Native (Zero Upscale)", "xess", "XeSS Quality",
                    $"{hw.GpuName}: holds target FPS native — XeSS (XMX/DP4a) ready if needed.");
            return ("xess", "XeSS Quality (Zero FG)", "fsr31", "FSR 3.1 Quality",
                $"{hw.GpuName}: XeSS leverages Intel hardware cleanly with Frame Gen strictly OFF.");
        }

        // AMD (incl. RDNA 2 RX 6950 XT where FSR 4 INT8 costs ~3-4.5 ms vs ~1.2 ms for FSR 3.1)
        if (isFast)
            return ("native", "Native (Zero Upscale)", "fsr31", "FSR 3.1 Quality (~1.2 ms)",
                $"High-FPS / 480 Hz shooter: stay Native (or FSR 3.1 fallback) to avoid FSR 4 INT8's ~3–4.5 ms ML pass.");
        if (isLight && !isHeavy)
            return ("native", "Native 4K (Zero Upscale)", "fsr31", "FSR 3.1 Quality (~1.2 ms)",
                capFrameXAvgFps.HasValue && capFrameXAvgFps.Value >= 100.0
                    ? $"CapFrameX avg {capFrameXAvgFps.Value:F1} FPS: runs smoothly native — sharpest OLED image with zero upscaler cost."
                    : "Lightweight title: Native 4K delivers maximum OLED clarity with zero upscaler cost.");
        if (isHeavy)
            return ("fsr4_int8", "FSR 4 INT8 (Quality)", "xess", "XeSS (DP4a • Lighter Clean)",
                capFrameXAvgFps.HasValue && capFrameXAvgFps.Value < 95.0
                    ? $"Heavy AAA (CapFrameX avg {capFrameXAvgFps.Value:F1} FPS): FSR 4 INT8 gives sharp ML stability over shimmering FSR 3.1; XeSS (DP4a) is lighter."
                    : "Heavy 55–90 FPS AAA: FSR 4 INT8 gives sharp ML reconstruction over FSR 3.1; XeSS (DP4a) is the lighter clean runner-up.");

        return hw.GpuTier == "Ultra"
            ? ("native", "Native 4K (Zero Upscale)", "xess", "XeSS (DP4a)", $"{hw.GpuName}: try Native 4K first, or drop to XeSS / FSR 4 INT8 if FPS dips under 90.")
            : ("xess", "XeSS (DP4a)", "fsr31", "FSR 3.1 Quality (~1.2 ms)", $"{hw.GpuName}: XeSS balances stability & cost cleanly; FSR 3.1 if you need extra FPS.");
    }

    public object GetUpscalerState(
        string gameId, string gameName, string gameDir, string exeName,
        bool isEsports480 = false, string? overrideIniPath = null, string? overrideVendor = null, double? overrideAvgFps = null)
    {
        var hw = _hwTv.GetHardwareTierProfile();
        if (!string.IsNullOrWhiteSpace(overrideVendor))
            hw = hw with { GpuVendor = overrideVendor };

        double? avgFps = overrideAvgFps;
        if (!avgFps.HasValue && !PcProfileManager.PortableIsolatedMode)
        {
            var telJson = JsonSerializer.SerializeToNode(GetCapFrameXTelemetry(gameName, exeName));
            if (telJson?["captures"] is JsonArray capArr && capArr.Count > 0)
                avgFps = capArr[0]?["avgFps"]?.GetValue<double>();
        }

        var rec = RecommendUpscalerForGame(hw, gameName, isEsports480, avgFps);
        string? iniPath = FindOptiScalerIni(gameName, gameDir, overrideIniPath);
        bool hasOpti = !string.IsNullOrEmpty(iniPath) && File.Exists(iniPath);

        string dx12 = "", dx11 = "", vk = "", fsr4Up = "", fgEnabled = "", fgIn = "", fgOut = "", ratioEn = "", ratioVal = "";
        string currentMode = "none";
        string currentLabel = "No OptiScaler.ini";

        if (hasOpti)
        {
            string raw = File.ReadAllText(iniPath!);
            dx12 = ReadIniKey(raw, "Upscalers", "Dx12Upscaler");
            dx11 = ReadIniKey(raw, "Upscalers", "Dx11Upscaler");
            vk = ReadIniKey(raw, "Upscalers", "VulkanUpscaler");
            fsr4Up = ReadIniKey(raw, "FSR", "Fsr4Update");
            fgEnabled = ReadIniKey(raw, "FrameGen", "Enabled");
            fgIn = ReadIniKey(raw, "FrameGen", "FGInput");
            fgOut = ReadIniKey(raw, "FrameGen", "FGOutput");
            ratioEn = ReadIniKey(raw, "UpscaleRatio", "UpscaleRatioOverrideEnabled");
            ratioVal = ReadIniKey(raw, "UpscaleRatio", "UpscaleRatioOverrideValue");

            (currentMode, currentLabel) = ClassifyLiveOptiScalerMode(dx12, fsr4Up, ratioEn, ratioVal);
        }

        var options = new List<object>
        {
            new { id = "native", label = "Native (1.0×)", hint = "Zero upscale • sharpest OLED image" },
            new { id = "fsr31", label = "FSR 3.1", hint = "Lightest (~1.2 ms) • max FPS" },
            new { id = "xess", label = "XeSS (DP4a)", hint = "Clean stability • balanced cost" },
            new { id = "fsr4_int8", label = "FSR 4 INT8", hint = "ML sharpness • ~3–4.5 ms on RDNA 2" }
        };
        if (hw.GpuVendor == "NVIDIA")
            options.Add(new { id = "dlss", label = "DLSS (RTX)", hint = "Best quality & speed on NVIDIA" });

        bool hasBackup = HasUpscalerBackup(gameId);
        return new
        {
            ok = true,
            gameId,
            gameName,
            hasOptiScaler = hasOpti,
            iniPath,
            hardware = hw,
            capFrameXAvgFps = avgFps,
            currentMode,
            currentLabel,
            currentRaw = new { dx12, dx11, vk, fsr4Update = fsr4Up, fgEnabled, fgInput = fgIn, fgOutput = fgOut, ratioOverride = ratioEn, ratioValue = ratioVal },
            frameGenLockedOff = !hasOpti || (fgEnabled.Equals("false", StringComparison.OrdinalIgnoreCase) && fgIn.Equals("nofg", StringComparison.OrdinalIgnoreCase) && fgOut.Equals("nofg", StringComparison.OrdinalIgnoreCase)),
            recommendedMode = rec.RecMode,
            recommendedLabel = rec.RecLabel,
            runnerUpMode = rec.RunnerUpMode,
            runnerUpLabel = rec.RunnerUpLabel,
            rationale = rec.Reason,
            hasBackup,
            options
        };
    }

    public object ApplyUpscalerMode(string gameId, string gameName, string gameDir, string exeName, string mode, string? overrideIniPath = null)
    {
        string normMode = (mode ?? "").Trim().ToLowerInvariant();
        if (normMode is not ("native" or "fsr31" or "xess" or "fsr4_int8" or "dlss"))
            return new { ok = false, message = $"Unsupported upscaler mode: '{mode}'. Use native, fsr31, xess, fsr4_int8, or dlss." };

        string exeBase = Path.GetFileNameWithoutExtension(exeName ?? "").ToLowerInvariant();
        if (!string.IsNullOrEmpty(exeBase) && GetRunningProcessNames().Contains(exeBase))
            return new { ok = false, message = $"Skipped because '{gameName}' is currently running. Close the game first." };

        string? iniPath = FindOptiScalerIni(gameName, gameDir, overrideIniPath);
        if (string.IsNullOrEmpty(iniPath) || !File.Exists(iniPath))
            return new { ok = false, message = $"No OptiScaler.ini found for '{gameName}'." };
        if ((File.GetAttributes(iniPath) & FileAttributes.ReadOnly) != 0)
            return new { ok = false, message = $"OptiScaler.ini is ReadOnly — unlock it before changing upscaler." };

        string raw = File.ReadAllText(iniPath);
        string nxt = raw;

        // Frame Generation STRICTLY OFF on every mode!
        (nxt, _) = UpsertIniKeys(nxt, "FrameGen", new[]
        {
            ("Enabled", "false"),
            ("FGInput", "nofg"),
            ("FGOutput", "nofg")
        });

        switch (normMode)
        {
            case "native":
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "false") });
                (nxt, _) = UpsertIniKeys(nxt, "UpscaleRatio", new[]
                {
                    ("UpscaleRatioOverrideEnabled", "true"),
                    ("UpscaleRatioOverrideValue", "1.0")
                });
                break;
            case "fsr31":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "fsr31"),
                    ("Dx11Upscaler", "fsr31_12"),
                    ("VulkanUpscaler", "fsr31")
                });
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "false") });
                (nxt, _) = UpsertIniKeys(nxt, "UpscaleRatio", new[]
                {
                    ("UpscaleRatioOverrideEnabled", "false"),
                    ("UpscaleRatioOverrideValue", "auto")
                });
                break;
            case "xess":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "xess"),
                    ("Dx11Upscaler", "xess"),
                    ("VulkanUpscaler", "xess")
                });
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "false") });
                (nxt, _) = UpsertIniKeys(nxt, "UpscaleRatio", new[]
                {
                    ("UpscaleRatioOverrideEnabled", "false"),
                    ("UpscaleRatioOverrideValue", "auto")
                });
                break;
            case "fsr4_int8":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "fsr31"),
                    ("Dx11Upscaler", "fsr31_12"),
                    ("VulkanUpscaler", "fsr31")
                });
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "true") });
                (nxt, _) = UpsertIniKeys(nxt, "UpscaleRatio", new[]
                {
                    ("UpscaleRatioOverrideEnabled", "false"),
                    ("UpscaleRatioOverrideValue", "auto")
                });
                break;
            case "dlss":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "dlss"),
                    ("Dx11Upscaler", "dlss"),
                    ("VulkanUpscaler", "dlss")
                });
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "false") });
                (nxt, _) = UpsertIniKeys(nxt, "UpscaleRatio", new[]
                {
                    ("UpscaleRatioOverrideEnabled", "false"),
                    ("UpscaleRatioOverrideValue", "auto")
                });
                break;
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string bkDir = Path.Combine(UpscalerBackupRoot, Slug(string.IsNullOrWhiteSpace(gameId) ? gameName : gameId), stamp);
        Directory.CreateDirectory(bkDir);
        string bakPath = Path.Combine(bkDir, "OptiScaler.ini.bak");
        File.Copy(iniPath, bakPath, overwrite: true);
        var manifest = new TuneBackupManifest
        {
            GameId = string.IsNullOrWhiteSpace(gameId) ? Slug(gameName) : gameId,
            GameName = gameName,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Files = new List<BackupFileEntry> { new(iniPath, bakPath) }
        };
        AtomicJsonStore.WriteJson(Path.Combine(bkDir, "manifest.json"), manifest, JsonOpts);
        File.WriteAllText(iniPath, nxt, new UTF8Encoding(false));

        string modePretty = ModeLabel(normMode);
        _runner.Log("Upscaler", $"Switched '{gameName}' OptiScaler.ini -> {modePretty} (Frame Gen OFF, .bak saved)");
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"OptiScaler Mode: {gameName} -> {modePretty}",
            summary: $"Updated {Path.GetFileName(iniPath)} (Frame Generation locked OFF • Undo backup saved)",
            severity: "success",
            afterValue: modePretty,
            refreshTargets: new[] { "games" },
            source: "OptiScaler Studio");
        return new
        {
            ok = true,
            mode = normMode,
            label = modePretty,
            iniPath,
            backupDir = bkDir,
            message = $"Switched '{gameName}' -> {modePretty} (Frame Generation locked OFF • 1-click Undo saved)!"
        };
    }

    public object RevertUpscalerMode(string gameId)
    {
        string gRoot = Path.Combine(UpscalerBackupRoot, Slug(gameId));
        if (!Directory.Exists(gRoot))
            return new { ok = false, message = $"No upscaler backup found for '{gameId}'." };
        var latest = new DirectoryInfo(gRoot).GetDirectories().OrderByDescending(d => d.Name).FirstOrDefault();
        if (latest == null) return new { ok = false, message = "No upscaler backup snapshots available." };
        string mp = Path.Combine(latest.FullName, "manifest.json");
        if (!File.Exists(mp)) return new { ok = false, message = "Upscaler backup manifest missing." };
        var manifest = JsonSerializer.Deserialize<TuneBackupManifest>(File.ReadAllText(mp), JsonOpts);
        int restored = RestoreManifest(manifest);
        Directory.Delete(latest.FullName, recursive: true);
        _runner.Log("Upscaler", $"Reverted OptiScaler.ini for {manifest?.GameName ?? gameId}");
        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Reverted OptiScaler Config: {manifest?.GameName ?? gameId}",
            summary: $"Restored {restored} file(s) from {manifest?.CreatedAt}",
            severity: "info",
            refreshTargets: new[] { "games" },
            source: "OptiScaler Studio");
        return new { ok = true, restored, message = $"Restored previous OptiScaler.ini from {manifest?.CreatedAt}!" };
    }

    private static readonly string[] AllowedOptiProxyDlls =
    {
        "dxgi.dll", "winmm.dll", "version.dll", "d3d12.dll", "dbghelp.dll"
    };

    private static readonly string[] AllowedOptiRatios =
    {
        "auto", "1.0", "1.3", "1.5", "1.7", "2.0", "3.0"
    };

    private static bool IsOptiScalerBinary(string dllPath)
    {
        if (!File.Exists(dllPath)) return false;
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(dllPath);
            string blob = $"{fvi.ProductName} {fvi.FileDescription} {fvi.OriginalFilename} {fvi.InternalName}";
            return blob.Contains("OptiScaler", StringComparison.OrdinalIgnoreCase)
                || blob.Contains("CyberFSR", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static (string GameId, string GameName, string GameDir, string ExeName) ResolveGameTargetForOptiScaler(
        string gameId, string? gameDirOverride, string? gameNameOverride, string? exeNameOverride)
    {
        string cleanId = (gameId ?? "").Trim();
        string gDir = (gameDirOverride ?? "").Trim();
        string gName = (gameNameOverride ?? "").Trim();
        string gExe = (exeNameOverride ?? "").Trim();

        if (string.IsNullOrEmpty(gDir) && !string.IsNullOrEmpty(cleanId) && Directory.Exists(cleanId))
        {
            gDir = cleanId;
            if (string.IsNullOrEmpty(gName)) gName = Path.GetFileName(gDir.TrimEnd('\\', '/'));
        }

        string wantSlug = Slug(cleanId);
        string wantNorm = Normalize(cleanId);

        // 1) Check custom-games.json & ucc-migrated-library-snapshot.json
        if (string.IsNullOrEmpty(gDir) && !string.IsNullOrEmpty(cleanId))
        {
            foreach (var cacheFile in new[]
            {
                Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "custom-games.json"),
                Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "ucc-migrated-library-snapshot.json")
            })
            {
                try
                {
                    string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(cacheFile);
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var node = JsonNode.Parse(raw);
                    JsonArray? arr = node as JsonArray ?? (node?["games"] as JsonArray);
                    if (arr == null) continue;
                    foreach (var item in arr.OfType<JsonObject>())
                    {
                        string id = item["id"]?.ToString() ?? "";
                        string nm = item["name"]?.ToString() ?? item["title"]?.ToString() ?? "";
                        string dir = item["dir"]?.ToString() ?? item["installDir"]?.ToString() ?? "";
                        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                        if (id.Equals(cleanId, StringComparison.OrdinalIgnoreCase)
                            || (!string.IsNullOrEmpty(wantSlug) && Slug(id) == wantSlug)
                            || (!string.IsNullOrEmpty(wantNorm) && Normalize(nm) == wantNorm))
                        {
                            gDir = dir;
                            if (string.IsNullOrEmpty(gName)) gName = nm;
                            if (string.IsNullOrEmpty(gExe)) gExe = item["exe"]?.ToString() ?? "";
                            break;
                        }
                    }
                    if (!string.IsNullOrEmpty(gDir)) break;
                }
                catch { }
            }
        }

        // 2) Check optiscaler-installs.json
        if (string.IsNullOrEmpty(gDir) && !string.IsNullOrEmpty(cleanId))
        {
            string ndjson = Path.Combine(ProcessRunner.GameToolsDir, "optiscaler-installs.json");
            if (File.Exists(ndjson))
            {
                try
                {
                    foreach (var line in File.ReadLines(ndjson))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var j = JsonNode.Parse(line);
                        string jg = j?["game"]?.GetValue<string>() ?? "";
                        string ji = j?["ini_file"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrEmpty(ji) && File.Exists(ji))
                        {
                            if (Slug(jg) == wantSlug || (wantNorm.Length >= 3 && Normalize(jg) == wantNorm))
                            {
                                gDir = Path.GetDirectoryName(ji) ?? "";
                                if (string.IsNullOrEmpty(gName)) gName = jg;
                                break;
                            }
                        }
                    }
                }
                catch { }
            }
        }

        // 3) Scan configured PcProfile game vaults + Steam common directory
        if (string.IsNullOrEmpty(gDir) && !string.IsNullOrEmpty(cleanId))
        {
            var roots = PcProfileManager.Current.AllGameVaults().ToList();
            string steamCommon = Path.Combine(UniversalPlatformResolver.ResolveSteamRoot(PcProfileManager.Current.SteamRoot), @"steamapps\common");
            if (Directory.Exists(steamCommon)) roots.Add(steamCommon);

            foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(root) || root.Trim().Length <= 3 || UniversalPlatformResolver.ShouldSkipSleepingStorage(root)) continue;
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly))
                    {
                        string leaf = Path.GetFileName(sub);
                        if (leaf.Equals(cleanId, StringComparison.OrdinalIgnoreCase)
                            || Slug(leaf) == wantSlug
                            || (wantNorm.Length >= 3 && Normalize(leaf) == wantNorm))
                        {
                            gDir = sub;
                            if (string.IsNullOrEmpty(gName)) gName = leaf;
                            break;
                        }
                    }
                    if (!string.IsNullOrEmpty(gDir)) break;
                }
                catch { }
            }
        }

        if (string.IsNullOrEmpty(gName))
            gName = !string.IsNullOrEmpty(gDir) ? Path.GetFileName(gDir.TrimEnd('\\', '/')) : cleanId;

        return (string.IsNullOrEmpty(cleanId) ? Slug(gName) : cleanId, gName, gDir, gExe);
    }

    private static string ResolvePrimaryGameBinaryDir(string gameDir, string? existingIniPath)
    {
        if (!string.IsNullOrEmpty(existingIniPath) && File.Exists(existingIniPath))
            return Path.GetDirectoryName(existingIniPath)!;

        // Prefer Binaries\Win64 for Unreal Engine games or folder containing nvngx_dlss.dll / main Shipping.exe
        try
        {
            var dlssDll = Directory.EnumerateFiles(gameDir, "nvngx_dlss.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (!string.IsNullOrEmpty(dlssDll))
            {
                var win64Exe = Directory.EnumerateFiles(gameDir, "*-Win64-Shipping.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(win64Exe))
                    return Path.GetDirectoryName(win64Exe)!;
                return Path.GetDirectoryName(dlssDll)!;
            }
            var shipExe = Directory.EnumerateFiles(gameDir, "*-Win64-Shipping.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (!string.IsNullOrEmpty(shipExe))
                return Path.GetDirectoryName(shipExe)!;
        }
        catch { }

        return gameDir;
    }

    private static (string StagedOptiDll, string StagedDir) FindStagedOptiScalerPayload(string targetBinDir)
    {
        string[] candidateDirs =
        {
            Path.Combine(ProcessRunner.GameToolsDir, @"tools\OptiScaler\staged"),
            Path.Combine(ProcessRunner.GameToolsDir, @"tools\OptiScaler")
        };

        foreach (var d in candidateDirs)
        {
            if (!Directory.Exists(d)) continue;
            string direct = Path.Combine(d, "OptiScaler.dll");
            if (File.Exists(direct)) return (direct, d);
            try
            {
                var found = Directory.EnumerateFiles(d, "OptiScaler.dll", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(found)) return (found, Path.GetDirectoryName(found)!);
            }
            catch { }
        }

        // Also check if OptiScaler is already installed under one of the proxy DLL names in targetBinDir
        foreach (var proxy in AllowedOptiProxyDlls)
        {
            string cand = Path.Combine(targetBinDir, proxy);
            if (IsOptiScalerBinary(cand))
                return (cand, targetBinDir);
        }

        // Fallback: check backups folder if an OptiScaler bundle was previously staged there
        string backupsDir = Path.Combine(ProcessRunner.GameToolsDir, "backups");
        if (Directory.Exists(backupsDir))
        {
            try
            {
                var bakDll = Directory.EnumerateFiles(backupsDir, "OptiScaler.dll", SearchOption.AllDirectories).FirstOrDefault();
                if (!string.IsNullOrEmpty(bakDll))
                    return (bakDll, Path.GetDirectoryName(bakDll)!);
            }
            catch { }
        }

        return ("", "");
    }

    public object ConfigureAdvancedOptiScalerForGame(
        string gameId,
        string upscalerMode,
        string proxyDll,
        string qualityRatio,
        double sharpness,
        string inputApi,
        bool dxgiSpoofNvidia)
        => ConfigureAdvancedOptiScalerForGame(gameId, upscalerMode, proxyDll, qualityRatio, sharpness, inputApi, dxgiSpoofNvidia, null, null, null);

    public object ConfigureAdvancedOptiScalerForGame(
        string gameId,
        string upscalerMode,
        string proxyDll,
        string qualityRatio,
        double sharpness,
        string inputApi,
        bool dxgiSpoofNvidia,
        string? gameDirOverride,
        string? gameNameOverride = null,
        string? exeNameOverride = null)
    {
        var (resolvedId, gameName, gameDir, exeName) = ResolveGameTargetForOptiScaler(gameId, gameDirOverride, gameNameOverride, exeNameOverride);
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return new { ok = false, message = $"Could not locate installation directory for game '{gameId}'. Provide a valid installed gameId or gameDir." };

        var (acProtected, acReason) = Wave4SemanticMediaAndHardwareService.DetectAntiCheatProtection(gameName, gameDir);
        if (acProtected)
            return new { ok = false, antiCheatBlocked = true, message = acReason };

        string exeBase = Path.GetFileNameWithoutExtension(exeName ?? "").ToLowerInvariant();
        if (!string.IsNullOrEmpty(exeBase) && GetRunningProcessNames().Contains(exeBase))
            return new { ok = false, message = $"Close '{gameName}' before reconfiguring OptiScaler proxy DLLs & settings." };

        // Normalize & validate parameters
        string normMode = string.IsNullOrWhiteSpace(upscalerMode) ? "fsr31" : upscalerMode.Trim().ToLowerInvariant();
        if (normMode is not ("native" or "fsr31" or "xess" or "fsr4_int8" or "dlss" or "auto"))
            return new { ok = false, message = $"Unsupported upscalerMode '{upscalerMode}'. Expected native, fsr31, xess, fsr4_int8, dlss, or auto." };

        string cleanProxy = string.IsNullOrWhiteSpace(proxyDll) ? "dxgi.dll" : proxyDll.Trim().ToLowerInvariant();
        if (!cleanProxy.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            cleanProxy += ".dll";
        if (!AllowedOptiProxyDlls.Contains(cleanProxy, StringComparer.OrdinalIgnoreCase))
            return new { ok = false, message = $"Unsupported proxyDll '{proxyDll}'. Allowed hooks: {string.Join(", ", AllowedOptiProxyDlls)}." };

        string normRatio = string.IsNullOrWhiteSpace(qualityRatio) ? "auto" : qualityRatio.Trim().ToLowerInvariant();
        double parsedRatio = 0;
        bool validCustomRatio = normRatio != "auto" && double.TryParse(normRatio, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out parsedRatio) && parsedRatio >= 1.0 && parsedRatio <= 3.0;
        if (normRatio != "auto" && !AllowedOptiRatios.Contains(normRatio, StringComparer.OrdinalIgnoreCase) && !validCustomRatio)
            return new { ok = false, message = $"Unsupported qualityRatio '{qualityRatio}'. Allowed: auto, 1.3, 1.5, 1.7, 2.0, 3.0." };

        double clampedSharpness = Math.Round(Math.Clamp(sharpness, 0.0, 1.0), 2);

        string normInput = string.IsNullOrWhiteSpace(inputApi) ? "auto" : inputApi.Trim().ToLowerInvariant();
        if (normInput is not ("auto" or "dlss" or "fsr" or "xess"))
            return new { ok = false, message = $"Unsupported inputApi '{inputApi}'. Allowed: auto, dlss, fsr, xess." };

        string? existingIni = FindOptiScalerIni(gameName, gameDir, null);
        string binDir = ResolvePrimaryGameBinaryDir(gameDir, existingIni);
        Directory.CreateDirectory(binDir);

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string bkDir = Path.Combine(UpscalerBackupRoot, Slug(resolvedId), stamp);
        Directory.CreateDirectory(bkDir);
        var manifest = new TuneBackupManifest
        {
            GameId = resolvedId,
            GameName = gameName,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };

        // 1) Proxy Hook DLL Installation / Renaming from Staged OptiScaler.dll (or existing OptiScaler proxy)
        var (stagedDll, stagedDir) = FindStagedOptiScalerPayload(binDir);
        string targetProxyPath = Path.Combine(binDir, cleanProxy);
        bool proxyInstalledOrRenamed = false;
        string proxyStatusNote;

        if (!string.IsNullOrEmpty(stagedDll) && File.Exists(stagedDll))
        {
            // Cleanly relocate/remove any OTHER OptiScaler proxy DLL in binDir so two hooks do not double-inject
            foreach (var otherProxy in AllowedOptiProxyDlls)
            {
                if (otherProxy.Equals(cleanProxy, StringComparison.OrdinalIgnoreCase)) continue;
                string otherPath = Path.Combine(binDir, otherProxy);
                if (File.Exists(otherPath) && (IsOptiScalerBinary(otherPath) || Path.GetFullPath(otherPath).Equals(Path.GetFullPath(stagedDll), StringComparison.OrdinalIgnoreCase)))
                {
                    string otherBak = Path.Combine(bkDir, otherProxy + ".prev_hook");
                    File.Copy(otherPath, otherBak, overwrite: true);
                    manifest.Files.Add(new BackupFileEntry(otherPath, otherBak));
                    if (Path.GetFullPath(otherPath).Equals(Path.GetFullPath(stagedDll), StringComparison.OrdinalIgnoreCase))
                        stagedDll = otherBak;
                    try { File.Delete(otherPath); } catch { }
                }
            }

            // Preserve any non-OptiScaler existing DLL (e.g. ReShade/RenoDX) before installing proxy hook
            if (File.Exists(targetProxyPath) && !IsOptiScalerBinary(targetProxyPath))
            {
                string origBak = Path.Combine(bkDir, cleanProxy + ".orig_bak");
                File.Copy(targetProxyPath, origBak, overwrite: true);
                manifest.Files.Add(new BackupFileEntry(targetProxyPath, origBak));
                string sideBak = targetProxyPath + ".ucc_opti_bak";
                if (!File.Exists(sideBak)) File.Copy(targetProxyPath, sideBak, overwrite: false);
            }

            if (!Path.GetFullPath(stagedDll).Equals(Path.GetFullPath(targetProxyPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(stagedDll, targetProxyPath, overwrite: true);
            }
            proxyInstalledOrRenamed = true;
            proxyStatusNote = $"Installed OptiScaler proxy hook as {cleanProxy}";

            // Copy missing companion libraries (libxess.dll, amd_fidelityfx_*.dll, OptiScaler.ini) from stagedDir if available
            if (!string.IsNullOrEmpty(stagedDir) && Directory.Exists(stagedDir)
                && !Path.GetFullPath(stagedDir).Equals(Path.GetFullPath(binDir), StringComparison.OrdinalIgnoreCase))
            {
                foreach (var compFile in Directory.EnumerateFiles(stagedDir, "*", SearchOption.TopDirectoryOnly))
                {
                    string fn = Path.GetFileName(compFile);
                    if (fn.Equals("OptiScaler.dll", StringComparison.OrdinalIgnoreCase)) continue;
                    if (AllowedOptiProxyDlls.Contains(fn, StringComparer.OrdinalIgnoreCase)) continue;
                    string destComp = Path.Combine(binDir, fn);
                    if (!File.Exists(destComp))
                    {
                        try { File.Copy(compFile, destComp, overwrite: false); } catch { }
                    }
                }
            }
        }
        else
        {
            // Check if an existing proxy DLL exists next to OptiScaler.ini that can be renamed safely
            string? existingHook = existingIni != null
                ? AllowedOptiProxyDlls.Select(p => Path.Combine(binDir, p)).FirstOrDefault(File.Exists)
                : null;
            if (!string.IsNullOrEmpty(existingHook) && !Path.GetFullPath(existingHook).Equals(Path.GetFullPath(targetProxyPath), StringComparison.OrdinalIgnoreCase)
                && !File.Exists(targetProxyPath))
            {
                string hookBak = Path.Combine(bkDir, Path.GetFileName(existingHook) + ".prev_hook");
                File.Copy(existingHook, hookBak, overwrite: true);
                manifest.Files.Add(new BackupFileEntry(existingHook, hookBak));
                File.Move(existingHook, targetProxyPath);
                proxyInstalledOrRenamed = true;
                proxyStatusNote = $"Renamed proxy hook {Path.GetFileName(existingHook)} -> {cleanProxy}";
            }
            else
            {
                proxyStatusNote = File.Exists(targetProxyPath)
                    ? $"Using existing {cleanProxy} in game directory"
                    : $"Configured OptiScaler.ini (stage OptiScaler in Batch Tweaks to deploy {cleanProxy} binary)";
            }
        }

        // 2) Patch OptiScaler.ini with Upscaler, Ratio Override, CAS/RCAS Sharpness, Input Source & DXGI Spoofing
        string iniPath = !string.IsNullOrEmpty(existingIni) && File.Exists(existingIni)
            ? existingIni
            : Path.Combine(binDir, "OptiScaler.ini");

        if (File.Exists(iniPath))
        {
            if ((File.GetAttributes(iniPath) & FileAttributes.ReadOnly) != 0)
                return new { ok = false, message = "OptiScaler.ini is marked ReadOnly — unlock it before applying advanced tuning." };

            string iniBak = Path.Combine(bkDir, "OptiScaler.ini.bak");
            File.Copy(iniPath, iniBak, overwrite: true);
            manifest.Files.Add(new BackupFileEntry(iniPath, iniBak));
        }

        string raw = File.Exists(iniPath) ? File.ReadAllText(iniPath) : "";
        string nxt = raw;

        // Frame Generation STRICTLY OFF for pure low-latency pacing
        (nxt, _) = UpsertIniKeys(nxt, "FrameGen", new[]
        {
            ("Enabled", "false"),
            ("FGInput", "nofg"),
            ("FGOutput", "nofg")
        });

        // Upscaler backend selection
        switch (normMode)
        {
            case "native":
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "false") });
                break;
            case "fsr31":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "fsr31"),
                    ("Dx11Upscaler", "fsr31_12"),
                    ("VulkanUpscaler", "fsr31")
                });
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "false") });
                break;
            case "fsr4_int8":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "fsr31"),
                    ("Dx11Upscaler", "fsr31_12"),
                    ("VulkanUpscaler", "fsr31")
                });
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "true") });
                break;
            case "xess":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "xess"),
                    ("Dx11Upscaler", "xess"),
                    ("VulkanUpscaler", "xess")
                });
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "false") });
                break;
            case "dlss":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "dlss"),
                    ("Dx11Upscaler", "dlss"),
                    ("VulkanUpscaler", "dlss")
                });
                (nxt, _) = UpsertIniKeys(nxt, "FSR", new[] { ("Fsr4Update", "false") });
                break;
            case "auto":
                (nxt, _) = UpsertIniKeys(nxt, "Upscalers", new[]
                {
                    ("Dx12Upscaler", "auto"),
                    ("Dx11Upscaler", "auto"),
                    ("VulkanUpscaler", "auto")
                });
                break;
        }

        // Upscale Ratio Override (auto | 1.0 | 1.3 | 1.5 | 1.7 | 2.0 | 3.0)
        if (normMode == "native" && normRatio == "auto")
        {
            (nxt, _) = UpsertIniKeys(nxt, "UpscaleRatio", new[]
            {
                ("UpscaleRatioOverrideEnabled", "true"),
                ("UpscaleRatioOverrideValue", "1.0")
            });
        }
        else if (normRatio == "auto")
        {
            (nxt, _) = UpsertIniKeys(nxt, "UpscaleRatio", new[]
            {
                ("UpscaleRatioOverrideEnabled", "false"),
                ("UpscaleRatioOverrideValue", "auto")
            });
        }
        else
        {
            string fmtRatio = validCustomRatio
                ? parsedRatio.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture)
                : normRatio;
            (nxt, _) = UpsertIniKeys(nxt, "UpscaleRatio", new[]
            {
                ("UpscaleRatioOverrideEnabled", "true"),
                ("UpscaleRatioOverrideValue", fmtRatio)
            });
        }

        // CAS / RCAS Sharpness (0.0 - 1.0)
        string sharpStr = clampedSharpness.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        bool casOn = clampedSharpness > 0.001;
        (nxt, _) = UpsertIniKeys(nxt, "Sharpness", new[]
        {
            ("OverrideSharpness", "true"),
            ("Sharpness", sharpStr)
        });
        (nxt, _) = UpsertIniKeys(nxt, "CAS", new[]
        {
            ("Enabled", casOn ? "true" : "false")
        });

        // Input Source (auto | dlss | fsr | xess)
        (string dlssIn, string xessIn, string fsr2In, string fsr3In) = normInput switch
        {
            "dlss" => ("true", "false", "false", "false"),
            "fsr"  => ("false", "false", "true", "true"),
            "xess" => ("false", "true", "false", "false"),
            _      => ("auto", "auto", "auto", "auto")
        };
        (nxt, _) = UpsertIniKeys(nxt, "Inputs", new[]
        {
            ("EnableDlssInputs", dlssIn),
            ("EnableXeSSInputs", xessIn),
            ("EnableFsr2Inputs", fsr2In),
            ("EnableFsr3Inputs", fsr3In)
        });

        // DXGI NVIDIA GPU Spoofing ([Spoofing] Dxgi=true/false)
        (nxt, _) = UpsertIniKeys(nxt, "Spoofing", new[]
        {
            ("Dxgi", dxgiSpoofNvidia ? "true" : "false")
        });

        File.WriteAllText(iniPath, nxt, new UTF8Encoding(false));
        if (manifest.Files.Count > 0)
            AtomicJsonStore.WriteJson(Path.Combine(bkDir, "manifest.json"), manifest, JsonOpts);

        string summaryLabel = $"{ModeLabel(normMode)} • Proxy {cleanProxy} • Ratio {normRatio} • RCAS {sharpStr} • Input {normInput.ToUpperInvariant()} • DXGI Spoof {(dxgiSpoofNvidia ? "ON" : "OFF")}";
        _runner.Log("OptiScaler Advanced", $"Configured '{gameName}': {summaryLabel} ({proxyStatusNote})");

        LiveEventBus.Emit(
            category: "action_applied",
            title: $"Advanced OptiScaler Configured: {gameName}",
            summary: $"{summaryLabel} ({proxyStatusNote})",
            severity: "success",
            afterValue: $"{ModeLabel(normMode)} ({cleanProxy})",
            details: new[]
            {
                $"Upscaler: {ModeLabel(normMode)}",
                $"Proxy Hook: {cleanProxy} ({proxyStatusNote})",
                $"Upscale Ratio: {normRatio} • RCAS Sharpness: {sharpStr}",
                $"Input API: {normInput.ToUpperInvariant()} • DXGI Spoof: {(dxgiSpoofNvidia ? "true" : "false")}"
            },
            refreshTargets: new[] { "games" },
            source: "OptiScaler Studio");

        return new
        {
            ok = true,
            gameId = resolvedId,
            gameName,
            gameDir,
            binaryDir = binDir,
            iniPath,
            proxyDll = cleanProxy,
            proxyPath = targetProxyPath,
            proxyInstalledOrRenamed,
            proxyStatus = proxyStatusNote,
            upscalerMode = normMode,
            qualityRatio = normRatio,
            sharpness = clampedSharpness,
            inputApi = normInput,
            dxgiSpoofNvidia,
            backupDir = manifest.Files.Count > 0 ? bkDir : null,
            message = $"Configured OptiScaler for '{gameName}' ({summaryLabel})!"
        };
    }

    public static string ReadLiveUpscalerLabelQuick(string gameName, string gameDir)
    {
        string? ini = FindOptiScalerIni(gameName, gameDir, null);
        if (string.IsNullOrEmpty(ini) || !File.Exists(ini)) return "";
        try
        {
            string raw = File.ReadAllText(ini);
            string dx12 = ReadIniKey(raw, "Upscalers", "Dx12Upscaler");
            string fsr4 = ReadIniKey(raw, "FSR", "Fsr4Update");
            string rEn = ReadIniKey(raw, "UpscaleRatio", "UpscaleRatioOverrideEnabled");
            string rVal = ReadIniKey(raw, "UpscaleRatio", "UpscaleRatioOverrideValue");
            return ClassifyLiveOptiScalerMode(dx12, fsr4, rEn, rVal).Label;
        }
        catch { return ""; }
    }

    private static (string Mode, string Label) ClassifyLiveOptiScalerMode(string dx12, string fsr4Up, string ratioEn, string ratioVal)
    {
        if (ratioEn.Equals("true", StringComparison.OrdinalIgnoreCase) && (ratioVal.StartsWith("1.0") || ratioVal == "1"))
            return ("native", "Native (1.0× • Zero FG)");
        if (fsr4Up.Equals("true", StringComparison.OrdinalIgnoreCase))
            return ("fsr4_int8", "FSR 4 INT8 (Zero FG)");
        if (dx12.Equals("xess", StringComparison.OrdinalIgnoreCase))
            return ("xess", "XeSS (DP4a • Zero FG)");
        if (dx12.Equals("dlss", StringComparison.OrdinalIgnoreCase))
            return ("dlss", "DLSS (RTX • Zero FG)");
        return ("fsr31", "FSR 3.1 (~1.2 ms • Zero FG)");
    }

    private static string ModeLabel(string m) => m switch
    {
        "native" => "Native (1.0× • Zero FG)",
        "fsr31" => "FSR 3.1 (~1.2 ms • Zero FG)",
        "xess" => "XeSS (DP4a • Zero FG)",
        "fsr4_int8" => "FSR 4 INT8 (Zero FG)",
        "dlss" => "DLSS (RTX • Zero FG)",
        _ => m
    };

    private static bool HasUpscalerBackup(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId)) return false;
        string gRoot = Path.Combine(UpscalerBackupRoot, Slug(gameId));
        return Directory.Exists(gRoot) && new DirectoryInfo(gRoot).GetDirectories().Any(d => File.Exists(Path.Combine(d.FullName, "manifest.json")));
    }

    private static string? FindOptiScalerIni(string gameName, string gameDir, string? overrideIniPath)
    {
        if (!string.IsNullOrWhiteSpace(overrideIniPath))
            return File.Exists(overrideIniPath) ? overrideIniPath : null;

        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            string direct = Path.Combine(gameDir, "OptiScaler.ini");
            if (File.Exists(direct)) return direct;
            try
            {
                var found = Directory.EnumerateFiles(gameDir, "OptiScaler.ini", SearchOption.AllDirectories).FirstOrDefault();
                if (found != null) return found;
            }
            catch { }
        }

        if (!PcProfileManager.PortableIsolatedMode)
        {
            string ndjson = Path.Combine(ProcessRunner.GameToolsDir, "optiscaler-installs.json");
            if (File.Exists(ndjson))
            {
                string normTarget = Normalize(gameName ?? "");
                try
                {
                    foreach (var line in File.ReadLines(ndjson))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var j = JsonNode.Parse(line);
                        string jg = j?["game"]?.GetValue<string>() ?? "";
                        string ji = j?["ini_file"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrEmpty(ji) && File.Exists(ji))
                        {
                            string nj = Normalize(jg);
                            if (normTarget.Length >= 3 && (nj == normTarget || nj.Contains(normTarget) || normTarget.Contains(nj)))
                                return ji;
                        }
                    }
                }
                catch { }
            }
        }
        return null;
    }

    private static string ReadIniKey(string raw, string section, string key)
    {
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        string hdr = $"[{section}]";
        int idx = Array.FindIndex(lines, l => l.Trim().Equals(hdr, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return "";
        var rx = new Regex($@"^\s*{Regex.Escape(key)}\s*=\s*(.*)$", RegexOptions.IgnoreCase);
        for (int i = idx + 1; i < lines.Length; i++)
        {
            string t = lines[i].Trim();
            if (t.StartsWith("[") && t.EndsWith("]")) break;
            var m = rx.Match(lines[i]);
            if (m.Success) return m.Groups[1].Value.Trim();
        }
        return "";
    }

    // =========================================================================
    // HELPERS
    // =========================================================================
    private static int RestoreManifest(TuneBackupManifest? manifest)
    {
        if (manifest == null) return 0;
        int n = 0;
        foreach (var f in manifest.Files)
        {
            if (!File.Exists(f.Backup)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(f.Original)!);
            if (File.Exists(f.Original) && (File.GetAttributes(f.Original) & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(f.Original, FileAttributes.Normal);
            File.Copy(f.Backup, f.Original, overwrite: true);
            n++;
        }
        foreach (var r in manifest.Registry)
        {
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(r.Path);
                k.SetValue(r.Name, r.OldValue is JsonElement je ? (r.ValueKind == 4 ? (object)je.GetInt32() : je.GetString() ?? "") : r.OldValue, (RegistryValueKind)r.ValueKind);
                n++;
            }
            catch { }
        }
        return n;
    }

    private static void WalkBlurRegistry(string subPath, int depth, bool dryRun, TuneBackupManifest manifest, ref int changed)
    {
        if (depth > 5) return;
        if (depth >= 1 && subPath.StartsWith("Software\\", StringComparison.OrdinalIgnoreCase))
        {
            string top = subPath.Split('\\')[1].ToLowerInvariant();
            if (SkipRegVendors.Any(s => top.Contains(s))) return;
        }
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(subPath, writable: !dryRun);
            if (k == null) return;
            foreach (var name in k.GetValueNames())
            {
                if (string.IsNullOrEmpty(name) || !BlurRegistryValueNameRx().IsMatch(name)) continue;
                var kind = k.GetValueKind(name);
                object? val = k.GetValue(name);
                if (kind == RegistryValueKind.DWord && val is int iv && iv > 0)
                {
                    if (BlurRegistryNonToggleNameRx().IsMatch(name) && !BlurRegistryToggleWordRx().IsMatch(name)) continue;
                    changed++;
                    if (!dryRun)
                    {
                        manifest.Registry.Add(new BackupRegEntry(subPath, name, iv, (int)kind));
                        k.SetValue(name, 0, RegistryValueKind.DWord);
                    }
                }
                else if (kind == RegistryValueKind.String && val is string sv && RegistryTruthyStringRx().IsMatch(sv.Trim()))
                {
                    changed++;
                    if (!dryRun)
                    {
                        manifest.Registry.Add(new BackupRegEntry(subPath, name, sv, (int)kind));
                        k.SetValue(name, sv.Trim() == "1" ? "0" : "False", RegistryValueKind.String);
                    }
                }
            }
            foreach (var child in k.GetSubKeyNames())
                WalkBlurRegistry($"{subPath}\\{child}", depth + 1, dryRun, manifest, ref changed);
        }
        catch { }
    }

    private static List<(string Kind, string Path, bool ReadOnly)> FindPerGameConfigFiles(string gameName, string gameDir, string exeName, string? overrideLocalAppData)
    {
        var list = new List<(string, string, bool)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string kind, string p)
        {
            if (!File.Exists(p) || !seen.Add(Path.GetFullPath(p))) return;
            bool ro = (File.GetAttributes(p) & FileAttributes.ReadOnly) != 0;
            list.Add((kind, p, ro));
        }

        // 1. Check in-game Saved\Config and Source autoexec.cfg inside gameDir
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            foreach (var hit in ScanConfigDir(gameDir))
                if (seen.Add(Path.GetFullPath(hit.Path))) list.Add(hit);
        }

        // 2. Match LocalAppData UE folders unambiguously by game name / exe token
        string local = overrideLocalAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (Directory.Exists(local))
        {
            string normGame = Normalize(gameName);
            string exeBase = Normalize(Path.GetFileNameWithoutExtension(exeName ?? "").Replace("-Win64-Shipping", "", StringComparison.OrdinalIgnoreCase));
            foreach (var sub in Directory.EnumerateDirectories(local))
            {
                string sn = Normalize(Path.GetFileName(sub));
                if (sn.Length < 2) continue;
                bool hit = (!string.IsNullOrEmpty(normGame) && normGame.Length >= 4 && (sn == normGame || (normGame.Length >= 5 && sn.Contains(normGame))))
                        || (!string.IsNullOrEmpty(exeBase) && exeBase.Length >= 2 && sn == exeBase);
                if (!hit) continue;
                foreach (var rc in new[] { Path.Combine(sub, @"Saved\Config"), Path.Combine(sub, @"Steam\Saved\Config"), Path.Combine(sub, @"Saved\GDK\Config") })
                {
                    if (!Directory.Exists(rc)) continue;
                    foreach (var ini in Directory.EnumerateFiles(rc, "*.ini", SearchOption.AllDirectories))
                    {
                        if (ini.Contains("CrashReportClient", StringComparison.OrdinalIgnoreCase)) continue;
                        string fn = Path.GetFileName(ini).ToLowerInvariant();
                        if (fn == "engine.ini") Add("ue-engine", ini);
                        else if (fn == "gameusersettings.ini") Add("ue-gus", ini);
                        else if (fn == "input.ini") Add("ue-input", ini);
                    }
                }
            }
        }

        // 3. DOOM Eternal special path
        if (gameName.Contains("DOOM Eternal", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(overrideLocalAppData))
        {
            string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"Saved Games\id Software\DOOMEternal\base\DOOMEternalConfig.local");
            Add("doom-local", dl);
        }
        return list;
    }

    private static List<(string Kind, string Path, bool ReadOnly)> ScanConfigDir(string dir)
    {
        var list = new List<(string, string, bool)>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                string fn = Path.GetFileName(f).ToLowerInvariant();
                bool ro = (File.GetAttributes(f) & FileAttributes.ReadOnly) != 0;
                if (fn == "engine.ini") list.Add(("ue-engine", f, ro));
                else if (fn == "gameusersettings.ini") list.Add(("ue-gus", f, ro));
                else if (fn == "input.ini") list.Add(("ue-input", f, ro));
                else if (fn == "autoexec.cfg") list.Add(("source-autoexec", f, ro));
                else if (fn == "doometernalconfig.local") list.Add(("doom-local", f, ro));
            }
        }
        catch { }
        return list;
    }

    private static (string Text, List<string> Changed) UpsertIniKeys(string raw, string section, IEnumerable<(string Key, string Val)> kv)
    {
        string nl = raw.Contains("\r\n") ? "\r\n" : "\n";
        var lines = raw.Replace("\r\n", "\n").Split('\n').ToList();
        string hdr = $"[{section}]";
        int idx = lines.FindIndex(l => l.Trim().Equals(hdr, StringComparison.OrdinalIgnoreCase));
        var changed = new List<string>();
        if (idx < 0)
        {
            while (lines.Count > 0 && lines[^1] == "") lines.RemoveAt(lines.Count - 1);
            if (lines.Count > 0) lines.Add("");
            lines.Add(hdr);
            foreach (var (k, v) in kv) { lines.Add($"{k}={v}"); changed.Add($"{k}={v}"); }
            lines.Add("");
            return (string.Join(nl, lines), changed);
        }
        int end = lines.Count;
        for (int i = idx + 1; i < lines.Count; i++)
        {
            string t = lines[i].Trim();
            if (t.StartsWith("[") && t.EndsWith("]")) { end = i; break; }
        }
        foreach (var (k, v) in kv)
        {
            var rx = new Regex($@"^\s*{Regex.Escape(k)}\s*=\s*(.*)$", RegexOptions.IgnoreCase);
            bool found = false;
            for (int i = idx + 1; i < end; i++)
            {
                var m = rx.Match(lines[i]);
                if (m.Success)
                {
                    found = true;
                    if (m.Groups[1].Value.Trim() != v) { lines[i] = $"{k}={v}"; changed.Add($"{k}={v}"); }
                    break;
                }
            }
            if (!found)
            {
                int ins = end;
                while (ins > idx + 1 && string.IsNullOrWhiteSpace(lines[ins - 1])) ins--;
                lines.Insert(ins, $"{k}={v}");
                end++;
                changed.Add($"{k}={v}");
            }
        }
        string outTxt = string.Join(nl, lines);
        if (raw.EndsWith("\n") && !outTxt.EndsWith(nl)) outTxt += nl;
        return (outTxt, changed);
    }

    private static (string Text, List<string> Changed) UpsertSpaceCfg(string raw, IEnumerable<(string Key, string Val)> kv)
    {
        string nl = raw.Contains("\r\n") ? "\r\n" : "\n";
        string nxt = raw;
        var changed = new List<string>();
        foreach (var (k, v) in kv)
        {
            var rx = new Regex($@"(?mi)^(\s*{Regex.Escape(k)}\s+)(\S+)(.*)$");
            var m = rx.Match(nxt);
            if (m.Success)
            {
                if (m.Groups[2].Value != v) { nxt = rx.Replace(nxt, $"${{1}}{v}${{3}}", 1); changed.Add($"{k} {v}"); }
            }
            else
            {
                if (nxt.Length > 0 && !nxt.EndsWith("\n")) nxt += nl;
                nxt += $"{k} {v}{nl}";
                changed.Add($"{k} {v}");
            }
        }
        return (nxt, changed);
    }

    private static (string Text, List<string> Changed) UpsertQuotedCfg(string raw, IEnumerable<(string Key, string Val)> kv)
    {
        string nl = raw.Contains("\r\n") ? "\r\n" : "\n";
        string nxt = raw;
        var changed = new List<string>();
        foreach (var (k, v) in kv)
        {
            var rx = new Regex($@"(?mi)^(\s*{Regex.Escape(k)}\s+"")([^""]*)("")");
            var m = rx.Match(nxt);
            if (m.Success)
            {
                if (m.Groups[2].Value != v) { nxt = rx.Replace(nxt, $"${{1}}{v}${{3}}", 1); changed.Add($"{k} \"{v}\""); }
            }
            else
            {
                if (nxt.Length > 0 && !nxt.EndsWith("\n")) nxt += nl;
                nxt += $"{k} \"{v}\"{nl}";
                changed.Add($"{k} \"{v}\"");
            }
        }
        return (nxt, changed);
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        double idx = p * (sorted.Count - 1);
        int lo = (int)Math.Floor(idx);
        int hi = Math.Min(sorted.Count - 1, lo + 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
    }

    private static HashSet<string> GetRunningProcessNames() =>
        ActiveProcessSnapshotService.Shared.GetSnapshot(1000).Stems.ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string Normalize(string s) => NonLowerAlnumRx().Replace(s.ToLowerInvariant(), "");
    private static string Slug(string s) => NonSlugCharRx().Replace((s ?? "game").ToLowerInvariant(), "-").Trim('-');
    private static string ShortHash(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..8].ToLowerInvariant();

    [GeneratedRegex(@"(?i)(doom\s*eternal|amid\s*evil|severed\s*steel|ultrakill|\bdusk\b|prodeus|straftat|turbo\s*overkill|counter-strike|\bcs2\b|quake|wolfenstein|titanfall|apex|valorant|overwatch|team\s*fortress)")]
    private static partial Regex FastShooterRx();

    [GeneratedRegex(@"(?i)(hi-fi\s*rush|supraland|indika|achilles|hollow\s*knight|silksong|celeste|dead\s*cells|hades|balatro|sonic|portal|disco\s*elysium|stardew|terraria|slay\s*the\s*spire|baba\s*is\s*you|vampire\s*survivors|ufo\s*50|into\s*the\s*breach)")]
    private static partial Regex LightHighFpsRx();

    [GeneratedRegex(@"(?i)(atomic\s*heart|tainted\s*grail|hitman|bannerlord|mount\s*&\s*blade|cyberpunk|black\s*myth|wukong|lies\s*of\s*p|resident\s*evil|alan\s*wake|silent\s*hill|witcher|elden\s*ring|red\s*dead|starfield|stalker|metro|ghost\s*of\s*tsushima|last\s*of\s*us|spider-man|god\s*of\s*war|shadow\s*of\s*the\s*tomb\s*raider|death\s*stranding|control\b)")]
    private static partial Regex HeavyAaaRx();

    [GeneratedRegex(@"(?i)(counter-?strike|\bcs2\b|\bcs:?s\b|team\s*fortress|\btf2\b|left\s*4\s*dead|half-?life|portal|black\s*mesa)")]
    private static partial Regex SourceEngineGameRx();

    [GeneratedRegex(@"(?i)(skyrim|fallout\s*4|starfield)")]
    private static partial Regex CreationEngineGameRx();

    [GeneratedRegex(@"(?i)(resident\s*evil|devil\s*may\s*cry\s*5|monster\s*hunter\s*rise)")]
    private static partial Regex ReEngineGameRx();

    [GeneratedRegex(@"(?i)(sekiro|nioh|wo\s*long|khazan|wuchang|stellar\s*blade|armored\s*core)")]
    private static partial Regex HeavyActionExtraRx();

    [GeneratedRegex(@"(?im)^\s*HDRDisplayOutputNits\s*=\s*\d+")]
    private static partial Regex HdrDisplayNitsLineRx();

    [GeneratedRegex(@"(?im)^\s*(?:bUseHDRDisplayOutput|HDROutputEnabled)\s*=\s*True\s*$")]
    private static partial Regex HdrOutputEnabledTrueRx();

    [GeneratedRegex(@"(?im)^(\s*HDRDisplayOutputNits\s*=\s*)\d+")]
    private static partial Regex HdrDisplayNitsReplaceRx();

    [GeneratedRegex(@"(?im)^(\s*(?:bMotionBlur|MotionBlur|MotionBlurEnabled|bDepthOfField|DepthOfField|bChromaticAberration|ChromaticAberration|bFilmGrain|FilmGrain|bLensFlare|bVignette)\s*=\s*)(true)\s*$")]
    private static partial Regex GusBlurBoolTrueRx();

    [GeneratedRegex(@"(?im)^(\s*(?:MotionBlurOption|MotionBlurQuality|MotionBlurAmount|DepthOfFieldQuality|ChromaticAberrationQuality|FilmGrainQuality|FilmGrainIntensity|LensFlareQuality)\s*=\s*)([1-9]\d*(?:\.\d+)?)\s*$")]
    private static partial Regex GusBlurNumericNonZeroRx();

    [GeneratedRegex(@"(?im)^\s*sg\.AnisotropyQuality\s*=")]
    private static partial Regex SgAnisotropyKeyRx();

    [GeneratedRegex(@"(?im)^\s*sg\.AtmosphereQuality\s*=")]
    private static partial Regex SgAtmosphereKeyRx();

    [GeneratedRegex(@"(?im)^\s*sg\.ReflectionQuality\s*=")]
    private static partial Regex SgReflectionKeyRx();

    [GeneratedRegex(@"(?im)^\s*sg\.AmbientOcclusionQuality\s*=")]
    private static partial Regex SgAmbientOcclusionKeyRx();

    [GeneratedRegex(@"(?i)(motion.?blur|chromatic.?aberration|film.?grain|depth.?of.?field|vignette|lens.?flare|radial.?blur)")]
    private static partial Regex BlurRegistryValueNameRx();

    [GeneratedRegex(@"(?i)(quality|menu|mode|count|version|preset|type|unlocked|allowed|available|hash|path|dir|url)")]
    private static partial Regex BlurRegistryNonToggleNameRx();

    [GeneratedRegex(@"(?i)(scale|amount|strength|option|enable|enabled)")]
    private static partial Regex BlurRegistryToggleWordRx();

    [GeneratedRegex(@"^(?i)(true|1|on|yes)$")]
    private static partial Regex RegistryTruthyStringRx();

    [GeneratedRegex(@"[^a-z0-9]")]
    private static partial Regex NonLowerAlnumRx();

    [GeneratedRegex(@"[^a-z0-9_-]")]
    private static partial Regex NonSlugCharRx();
}
