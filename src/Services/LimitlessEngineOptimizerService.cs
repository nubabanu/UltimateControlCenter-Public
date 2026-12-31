using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class EngineTuneRequest
{
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string GameDir { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string EngineType { get; set; } = "auto"; // auto | ue | creation | re | red
    public bool DryRun { get; set; } = true;
    public string? OverrideConfigPath { get; set; }
}

/// <summary>
/// v6.3 Limitless Engine &amp; System Optimization Suite:
///   1. Engine-Specific Performance Modules (UE4/5, Creation Engine, RE Engine, REDengine) with ms backup + 1-click Undo
///   2. Portable Upscaler DLL Scanner &amp; Backup-Protected Updater (DLSS, FSR, XeSS, OptiScaler, DXVK) with Anti-Cheat Guard
///   3. Official GitHub OptiScaler Release Checker/Stager + Spatial FSR1/CAS Preset Generator for non-FSR games
///   4. System-Level Frame-Pacing Inspector (HAGS, Game Mode, Shader Cache MB, ReBAR/SAM, Power Plan, CPU Topology + Affinity)
///   5. Automated Before/After CapFrameX Benchmark Comparator (flags regressions with shouldRevert verdict)
/// </summary>
public sealed class LimitlessEngineOptimizerService
{
    private readonly ProcessRunner _runner;
    private readonly HardwareAndTvService _hwTv;
    private readonly GameOptimizationEngineService _optEng;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppVersionInfo.UserAgent);
        return c;
    }

    private static readonly Regex AntiCheatGamesRx = new(
        @"(?i)\b(counter-strike|cs2|csgo|dota\s*2|team\s*fortress|valorant|rainbow\s*six|apex\s*legends|fortnite|pubg|battlefield|warzone|helldivers|rust|destiny\s*2|overwatch|rocket\s*league|nightreign|elden\s*ring.*nightreign)\b",
        RegexOptions.Compiled);

    private static string EngineBackupRoot => Path.Combine(ProcessRunner.GameToolsDir, @"backups\ucc-engine-tune");
    private static string DllBackupRoot => Path.Combine(ProcessRunner.GameToolsDir, @"backups\ucc-dll-updates");
    private static string SpatialPresetDir => Path.Combine(ProcessRunner.GameToolsDir, @"ReShadeAddons\SpatialUpscale");
    private static string OptiStagingDir => Path.Combine(ProcessRunner.GameToolsDir, @"tools\OptiScaler");

    public LimitlessEngineOptimizerService(ProcessRunner runner, HardwareAndTvService hwTv, GameOptimizationEngineService optEng)
    {
        _runner = runner;
        _hwTv = hwTv;
        _optEng = optEng;
    }

    // =========================================================================
    // 1. ENGINE-SPECIFIC PERFORMANCE MODULES (UE4/5, CREATION, RE, REDENGINE)
    // =========================================================================
    public object ApplyEnginePerformanceProfile(EngineTuneRequest req)
    {
        var hw = _hwTv.GetHardwareTierProfile();
        string exeBase = Path.GetFileNameWithoutExtension(req.ExeName ?? "").ToLowerInvariant();
        if (!req.DryRun && !string.IsNullOrEmpty(exeBase) && IsProcessRunning(exeBase))
            return new { ok = false, message = $"Skipped because '{req.GameName}' is currently running. Close the game first." };

        var (engine, targetPath) = ResolveEngineTarget(req);
        if (string.IsNullOrEmpty(targetPath) || !File.Exists(targetPath))
            return new { ok = false, engine, message = $"No supported UE/Creation/RE/REDengine config found for '{req.GameName}'." };
        if ((File.GetAttributes(targetPath) & FileAttributes.ReadOnly) != 0)
            return new { ok = false, engine, message = $"{Path.GetFileName(targetPath)} is ReadOnly (e.g., HDR-locked) — skipped safely." };

        string raw = File.ReadAllText(targetPath);
        string nxt = raw;
        var changes = new List<string>();

        int streamPoolMb = hw.VramGb >= 16 ? 6144 : hw.VramGb >= 12 ? 4096 : hw.VramGb >= 8 ? 3072 : 2048;

        switch (engine)
        {
            case "ue":
            {
                (nxt, changes) = UpsertIni(nxt, "SystemSettings", new[]
                {
                    ("r.Streaming.PoolSize", streamPoolMb.ToString()),
                    ("r.ShaderPipelineCache.Enabled", "1"),
                    ("r.ShaderPipelineCache.PrecompileBatchTime", "50"),
                    ("r.CreateShadersOnLoad", "1"),
                    ("r.VolumetricFog.GridPixelSize", "16"),
                    ("r.Shadow.CSM.MaxCascades", "3"),
                    ("r.Shadow.CSM.TransitionScale", "1.0")
                });
                break;
            }
            case "creation":
            {
                int shadowRes = hw.VramGb >= 16 ? 4096 : 2048;
                (nxt, var c1) = UpsertIni(nxt, "Display", new[]
                {
                    ("bFull Screen", "1"),
                    ("iVSyncPresentInterval", "0"),
                    ("iShadowMapResolution", shadowRes.ToString()),
                    ("fShadowDistance", "3000.0000")
                });
                changes.AddRange(c1);
                double maxTime = hw.ActiveHz >= 200 ? 0.0042 : hw.ActiveHz >= 144 ? 0.0069 : hw.ActiveHz >= 110 ? 0.0083 : 0.0166;
                (nxt, var c2) = UpsertIni(nxt, "HAVOK", new[] { ("fMaxTime", maxTime.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)) });
                changes.AddRange(c2);
                break;
            }
            case "re":
            {
                string texTier = hw.VramGb >= 12 ? "High (8GB)" : hw.VramGb >= 8 ? "High (4GB)" : "Mid (2GB)";
                (nxt, changes) = UpsertIni(nxt, "RenderConfig", new[]
                {
                    ("VSync", "Disable"),
                    ("ScreenMode", "FullScreen"),
                    ("ContactShadow", "OFF"),
                    ("VolumetricLighting", hw.GpuTier == "Ultra" ? "Medium" : "Low"),
                    ("HairStrands", "OFF"),
                    ("TextureQuality", texTier)
                });
                break;
            }
            case "red":
            {
                if (targetPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    // Cyberpunk 2077 UserSettings.json safe partial tune
                    try
                    {
                        var root = JsonNode.Parse(raw)?.AsObject();
                        if (root != null)
                        {
                            string crowd = hw.GpuTier == "Ultra" ? "High" : "Medium";
                            changes.AddRange(PatchCyberpunkJson(root, "CrowdDensity", crowd));
                            changes.AddRange(PatchCyberpunkJson(root, "ScreenSpaceReflectionsQuality", "High"));
                            changes.AddRange(PatchCyberpunkJson(root, "CascadedShadowsRange", "Medium"));
                            changes.AddRange(PatchCyberpunkJson(root, "CascadedShadowsResolution", "Medium"));
                            changes.AddRange(PatchCyberpunkJson(root, "VolumetricFogResolution", "Medium"));
                            changes.AddRange(PatchCyberpunkJson(root, "VolumetricCloudsQuality", "Medium"));
                            if (changes.Count > 0) nxt = root.ToJsonString(JsonOpts);
                        }
                    }
                    catch { }
                }
                else
                {
                    // Witcher 3 user.settings
                    (nxt, changes) = UpsertIni(nxt, "Rendering", new[]
                    {
                        ("CascadeShadowDistanceScale0", "1"),
                        ("CascadeShadowDistanceScale1", "1"),
                        ("MaxTextureAnisotropy", "16"),
                        ("AllowMotionBlur", "false"),
                        ("AllowChromaticAberration", "false"),
                        ("AllowVignette", "false"),
                        ("HairWorksLevel", "0")
                    });
                }
                break;
            }
            default:
                return new { ok = false, engine, message = $"Unsupported engine type '{engine}'." };
        }

        string slug = Slug(string.IsNullOrWhiteSpace(req.GameId) ? req.GameName : req.GameId);
        string? bkDir = null;
        if (!req.DryRun && changes.Count > 0 && nxt != raw)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            bkDir = Path.Combine(EngineBackupRoot, slug, stamp);
            Directory.CreateDirectory(bkDir);
            string bakPath = Path.Combine(bkDir, $"{ShortHash(targetPath)}_{Path.GetFileName(targetPath)}");
            File.Copy(targetPath, bakPath, overwrite: true);
            var manifest = new TuneBackupManifest
            {
                GameId = slug,
                GameName = req.GameName,
                CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Files = new List<BackupFileEntry> { new(targetPath, bakPath) }
            };
            File.WriteAllText(Path.Combine(bkDir, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOpts), new UTF8Encoding(false));
            File.WriteAllText(targetPath, nxt, new UTF8Encoding(false));
            _runner.Log("Engine Tune", $"Applied {engine.ToUpperInvariant()} profile ({changes.Count} keys) to {req.GameName}");
        }

        return new
        {
            ok = true,
            dryRun = req.DryRun,
            engine,
            targetPath,
            hardware = hw,
            changedCount = changes.Count,
            changes,
            backupDir = bkDir,
            message = changes.Count == 0
                ? $"Already tuned for {engine.ToUpperInvariant()} on {hw.GpuName}!"
                : req.DryRun
                    ? $"Preview ({engine.ToUpperInvariant()}): {changes.Count} key(s) would update in {Path.GetFileName(targetPath)}."
                    : $"Applied {engine.ToUpperInvariant()} performance module ({changes.Count} keys) to {Path.GetFileName(targetPath)} with 1-click Undo!"
        };
    }

    public object RevertEngineProfile(string gameId) => RevertFromRoot(EngineBackupRoot, gameId, "Engine Tune");

    private static (string Engine, string? Path) ResolveEngineTarget(EngineTuneRequest req)
    {
        if (!string.IsNullOrWhiteSpace(req.OverrideConfigPath) && File.Exists(req.OverrideConfigPath))
        {
            string eng = req.EngineType != "auto" ? req.EngineType.ToLowerInvariant() : DetectEngineFromFile(req.OverrideConfigPath);
            return (eng, req.OverrideConfigPath);
        }

        string name = req.GameName ?? "";
        string dir = req.GameDir ?? "";
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        // 1. Creation Engine
        if (Regex.IsMatch(name, @"(?i)(skyrim|fallout\s*4|starfield)"))
        {
            string[] cands =
            {
                Path.Combine(docs, @"My Games\Skyrim Special Edition\SkyrimPrefs.ini"),
                Path.Combine(docs, @"My Games\Skyrim Special Edition MS\SkyrimPrefs.ini"),
                Path.Combine(docs, @"My Games\Fallout4\Fallout4Prefs.ini"),
                Path.Combine(docs, @"My Games\Starfield\StarfieldPrefs.ini")
            };
            var hit = cands.FirstOrDefault(p => File.Exists(p) && (
                (name.Contains("Skyrim", StringComparison.OrdinalIgnoreCase) && p.Contains("Skyrim", StringComparison.OrdinalIgnoreCase)) ||
                (name.Contains("Fallout", StringComparison.OrdinalIgnoreCase) && p.Contains("Fallout", StringComparison.OrdinalIgnoreCase)) ||
                (name.Contains("Starfield", StringComparison.OrdinalIgnoreCase) && p.Contains("Starfield", StringComparison.OrdinalIgnoreCase))));
            if (hit != null) return ("creation", hit);
        }

        // 2. REDengine
        if (name.Contains("Cyberpunk", StringComparison.OrdinalIgnoreCase))
        {
            string cp = Path.Combine(local, @"CD Projekt Red\Cyberpunk 2077\UserSettings.json");
            if (File.Exists(cp)) return ("red", cp);
        }
        if (name.Contains("Witcher 3", StringComparison.OrdinalIgnoreCase))
        {
            string w3 = Path.Combine(docs, @"The Witcher 3\user.settings");
            if (File.Exists(w3)) return ("red", w3);
        }

        // 3. RE Engine
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            foreach (var cfg in new[] { "local_config.ini", "config.ini" })
            {
                string p = Path.Combine(dir, cfg);
                if (File.Exists(p))
                {
                    string head = "";
                    try { head = File.ReadAllText(p); } catch { }
                    if (head.Contains("[RenderConfig]", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(name, @"(?i)(resident evil|monster hunter|devil may cry|street fighter 6)"))
                        return ("re", p);
                }
            }
        }

        // 4. Unreal Engine Engine.ini
        string normGame = Normalize(name);
        if (Directory.Exists(local) && normGame.Length >= 4)
        {
            foreach (var sub in Directory.EnumerateDirectories(local))
            {
                string sn = Normalize(Path.GetFileName(sub));
                if (sn.Length < 4 || (!sn.Contains(normGame) && !normGame.Contains(sn))) continue;
                foreach (var rc in new[] { Path.Combine(sub, @"Saved\Config"), Path.Combine(sub, @"Steam\Saved\Config") })
                {
                    if (!Directory.Exists(rc)) continue;
                    var engIni = Directory.EnumerateFiles(rc, "Engine.ini", SearchOption.AllDirectories).FirstOrDefault();
                    if (engIni != null) return ("ue", engIni);
                }
            }
        }
        return (req.EngineType, null);
    }

    private static string DetectEngineFromFile(string path)
    {
        string fn = Path.GetFileName(path).ToLowerInvariant();
        if (fn.Contains("skyrim") || fn.Contains("fallout") || fn.Contains("starfield")) return "creation";
        if (fn == "usersettings.json" || fn == "user.settings") return "red";
        if (fn == "local_config.ini" || fn == "config.ini") return "re";
        return "ue";
    }

    // =========================================================================
    // 2. ONE-CLICK UPSCALER DLL SCANNER & BACKUP-PROTECTED UPDATER (ANY PC)
    // =========================================================================
    public object ScanUpscalerDlls(string? overrideScanRoot = null)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(overrideScanRoot))
        {
            roots.Add(overrideScanRoot);
        }
        else if (!PcProfileManager.PortableIsolatedMode)
        {
            foreach (var v in PcProfileManager.Current.AllGameVaults())
            {
                if (Directory.Exists(v) && !v.EndsWith(@":\", StringComparison.Ordinal)) roots.Add(v);
                string sc = Path.Combine(v, @"SteamLibrary\steamapps\common");
                if (Directory.Exists(sc)) roots.Add(sc);
            }
            string sRoot = Path.Combine(PcProfileManager.Current.SteamRoot, @"steamapps\common");
            if (Directory.Exists(sRoot)) roots.Add(sRoot);
        }

        var findings = new List<object>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dllPatterns = new Regex(@"^(nvngx_dlss\.dll|ffx_fsr2.*\.dll|ffx_fsr3upscaler.*\.dll|amd_fidelityfx_upscaler_.*\.dll|libxess\.dll|d3d9\.dll|dxgi\.dll)$", RegexOptions.IgnoreCase);

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            foreach (var file in EnumerateLimitedFiles(root, maxDepth: 4))
            {
                string fn = Path.GetFileName(file);
                if (!dllPatterns.IsMatch(fn) || !seen.Add(Path.GetFullPath(file))) continue;
                try
                {
                    var fi = new FileInfo(file);
                    var fvi = FileVersionInfo.GetVersionInfo(file);
                    string prod = fvi.ProductName ?? "";
                    string desc = fvi.FileDescription ?? "";
                    string ver = fvi.FileVersion ?? fvi.ProductVersion ?? "";

                    string kind = fn.ToLowerInvariant() switch
                    {
                        "nvngx_dlss.dll" => "DLSS",
                        "libxess.dll" => "XeSS",
                        var s when s.Contains("fsr") || s.Contains("fidelityfx") => "FSR",
                        "dxgi.dll" when prod.Contains("OptiScaler", StringComparison.OrdinalIgnoreCase) || desc.Contains("OptiScaler", StringComparison.OrdinalIgnoreCase) => "OptiScaler",
                        "dxgi.dll" when prod.Contains("DXVK", StringComparison.OrdinalIgnoreCase) || desc.Contains("DXVK", StringComparison.OrdinalIgnoreCase) => "DXVK",
                        "d3d9.dll" when prod.Contains("DXVK", StringComparison.OrdinalIgnoreCase) || desc.Contains("DXVK", StringComparison.OrdinalIgnoreCase) => "DXVK",
                        _ => ""
                    };
                    if (string.IsNullOrEmpty(kind)) continue;

                    string rel = Path.GetRelativePath(root, file);
                    string gameLabel = rel.Split(Path.DirectorySeparatorChar)[0];
                    bool isAntiCheat = AntiCheatGamesRx.IsMatch(gameLabel);

                    string status = isAntiCheat ? "Blocked (Anti-Cheat Safe)"
                        : kind == "DLSS" && IsOlderVersion(ver, 3, 7) ? "Update Recommended"
                        : kind == "XeSS" && IsOlderVersion(ver, 1, 3) ? "Update Recommended"
                        : kind == "FSR" && fi.LastWriteTimeUtc < new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc) ? "Update Recommended"
                        : "Current";

                    findings.Add(new
                    {
                        game = gameLabel,
                        kind,
                        fileName = fn,
                        fullPath = file,
                        version = string.IsNullOrWhiteSpace(ver) ? "unknown" : ver.Trim(),
                        sizeKb = Math.Round(fi.Length / 1024.0, 1),
                        modified = fi.LastWriteTime.ToString("yyyy-MM-dd"),
                        antiCheatBlocked = isAntiCheat,
                        status
                    });
                }
                catch { }
                if (findings.Count >= 250) break;
            }
            if (findings.Count >= 250) break;
        }

        return new
        {
            ok = true,
            scannedRoots = roots,
            totalFound = findings.Count,
            updateRecommendedCount = findings.Count(f => ((dynamic)f).status == "Update Recommended"),
            items = findings.OrderByDescending(f => ((dynamic)f).status == "Update Recommended").ThenBy(f => ((dynamic)f).game).ToList()
        };
    }

    public object ReplaceDllWithBackup(string targetDllPath, string replacementDllPath, string gameLabel = "")
    {
        if (!File.Exists(targetDllPath)) return new { ok = false, message = $"Target DLL not found: {targetDllPath}" };
        if (!File.Exists(replacementDllPath)) return new { ok = false, message = $"Replacement DLL not found: {replacementDllPath}" };
        if (!string.IsNullOrEmpty(gameLabel) && AntiCheatGamesRx.IsMatch(gameLabel))
            return new { ok = false, message = $"Blocked: '{gameLabel}' uses anti-cheat. Never replace DLLs in anti-cheat games." };

        // Validate PE 'MZ' magic header before touching target
        byte[] hdr = new byte[2];
        using (var fs = File.OpenRead(replacementDllPath)) { _ = fs.Read(hdr, 0, 2); }
        if (hdr[0] != (byte)'M' || hdr[1] != (byte)'Z')
            return new { ok = false, message = "Rejected replacement file: invalid Windows PE/DLL header." };

        string slug = Slug(string.IsNullOrWhiteSpace(gameLabel) ? Path.GetFileName(Path.GetDirectoryName(targetDllPath) ?? "dll") : gameLabel);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        string bkDir = Path.Combine(DllBackupRoot, slug, stamp);
        Directory.CreateDirectory(bkDir);
        string bakPath = Path.Combine(bkDir, Path.GetFileName(targetDllPath) + ".bak");
        File.Copy(targetDllPath, bakPath, overwrite: true);
        var manifest = new TuneBackupManifest
        {
            GameId = slug,
            GameName = gameLabel,
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Files = new List<BackupFileEntry> { new(targetDllPath, bakPath) }
        };
        File.WriteAllText(Path.Combine(bkDir, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOpts), new UTF8Encoding(false));
        File.Copy(replacementDllPath, targetDllPath, overwrite: true);
        return new { ok = true, backupDir = bkDir, message = $"Updated {Path.GetFileName(targetDllPath)} safely (backup saved for 1-click Undo)." };
    }

    public object RevertDllUpdate(string gameId) => RevertFromRoot(DllBackupRoot, gameId, "DLL Update");

    // =========================================================================
    // 3. PORTABLE OPTISCALER GITHUB RELEASE CHECK + SPATIAL FSR1 / CAS PRESET
    // =========================================================================
    public async Task<object> GetLatestOptiScalerReleaseAsync()
    {
        var hw = _hwTv.GetHardwareTierProfile();
        bool staged = Directory.Exists(OptiStagingDir) && Directory.EnumerateFiles(OptiStagingDir).Any();
        try
        {
            string? raw = await GitHubReleasesClient.GetJsonWithEtagAsync("https://api.github.com/repos/optiscaler/OptiScaler/releases/latest");
            var j = !string.IsNullOrWhiteSpace(raw) ? JsonNode.Parse(raw) : null;
            string tag = j?["tag_name"]?.GetValue<string>() ?? "";
            string htmlUrl = j?["html_url"]?.GetValue<string>() ?? "https://github.com/optiscaler/OptiScaler/releases/latest";
            string assetName = "";
            string assetUrl = "";
            long assetBytes = 0;
            if (j?["assets"] is JsonArray assets)
            {
                foreach (var a in assets)
                {
                    string an = a?["name"]?.GetValue<string>() ?? "";
                    if (an.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) || an.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        assetName = an;
                        assetUrl = a?["browser_download_url"]?.GetValue<string>() ?? "";
                        assetBytes = a?["size"]?.GetValue<long>() ?? 0;
                        break;
                    }
                }
            }
            return new
            {
                ok = true,
                online = true,
                tag,
                htmlUrl,
                assetName,
                assetUrl,
                assetSizeMb = Math.Round(assetBytes / (1024.0 * 1024), 1),
                staged,
                stagingDir = OptiStagingDir,
                recommendedBackend = hw.GpuVendor == "NVIDIA" ? "dlss" : hw.GpuVendor == "Intel" ? "xess" : "fsr31",
                frameGenLockedOff = true
            };
        }
        catch (Exception ex)
        {
            return new
            {
                ok = true,
                online = false,
                tag = "offline",
                htmlUrl = "https://github.com/optiscaler/OptiScaler/releases/latest",
                staged,
                stagingDir = OptiStagingDir,
                recommendedBackend = hw.GpuVendor == "NVIDIA" ? "dlss" : hw.GpuVendor == "Intel" ? "xess" : "fsr31",
                note = $"GitHub API unreachable ({ex.Message})."
            };
        }
    }

    public async Task<object> DownloadAndStageOptiScalerAsync(string? overrideTargetDir = null, bool skipIfProxyExists = true)
    {
        var hw = _hwTv.GetHardwareTierProfile();
        var relNode = JsonSerializer.SerializeToNode(await GetLatestOptiScalerReleaseAsync());
        bool online = relNode?["online"]?.GetValue<bool>() ?? false;
        string assetUrl = relNode?["assetUrl"]?.GetValue<string>() ?? "";
        string assetName = relNode?["assetName"]?.GetValue<string>() ?? "";
        string tag = relNode?["tag"]?.GetValue<string>() ?? "";

        if (!online || string.IsNullOrWhiteSpace(assetUrl))
            return new { ok = false, message = "Could not fetch official OptiScaler release URL from GitHub." };

        // Strict official-origin guard!
        if (!assetUrl.StartsWith("https://github.com/optiscaler/OptiScaler/releases/download/", StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = "Blocked non-official OptiScaler download URL." };

        string dlDir = Path.Combine(OptiStagingDir, "downloads");
        string stageDir = Path.Combine(OptiStagingDir, "staged");
        Directory.CreateDirectory(dlDir);
        Directory.CreateDirectory(stageDir);
        string archivePath = Path.Combine(dlDir, Path.GetFileName(assetName));

        try
        {
            if (!File.Exists(archivePath) || new FileInfo(archivePath).Length < 500_000)
            {
                using var stream = await Http.GetStreamAsync(assetUrl);
                using var fs = File.Create(archivePath);
                await stream.CopyToAsync(fs);
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Download failed: {ex.Message}" };
        }

        // Extract safely into staged/ (using 7z.exe for .7z, Expand-Archive for .zip)
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            try { System.IO.Compression.ZipFile.ExtractToDirectory(archivePath, stageDir, overwriteFiles: true); }
            catch (Exception ex) { return new { ok = false, message = $"ZIP extract failed: {ex.Message}" }; }
        }
        else
        {
            string sevenZip = PcProfileManager.Current.HydraSevenZipExe;
            if (!File.Exists(sevenZip))
                return new { ok = false, message = "7z.exe not found (install 7-Zip via Setup-NewPC.ps1 -InstallTools to extract .7z)." };
            var exRes = await _runner.RunProcessAsync(sevenZip, new[] { "x", archivePath, $"-o{stageDir}", "-y" }, 120000, stageDir, true, $"Extract OptiScaler {tag}");
            if (!exRes.Ok)
                return new { ok = false, message = $"7-Zip extract failed: {exRes.Combined}" };
        }

        // Pre-seed vendor-appropriate backend with Frame Generation strictly OFF
        string stagedIni = Path.Combine(stageDir, "OptiScaler.ini");
        if (File.Exists(stagedIni))
        {
            string raw = File.ReadAllText(stagedIni);
            string backend = hw.GpuVendor == "NVIDIA" ? "dlss" : hw.GpuVendor == "Intel" ? "xess" : "fsr31";
            string backend11 = hw.GpuVendor == "AMD" ? "fsr31_12" : backend;
            (raw, _) = UpsertIni(raw, "Upscalers", new[] { ("Dx12Upscaler", backend), ("Dx11Upscaler", backend11), ("VulkanUpscaler", backend) });
            (raw, _) = UpsertIni(raw, "FrameGen", new[] { ("Enabled", "false"), ("FGInput", "nofg"), ("FGOutput", "nofg") });
            (raw, _) = UpsertIni(raw, "FSR", new[] { ("Fsr4Update", "false") });
            File.WriteAllText(stagedIni, raw, new UTF8Encoding(false));
        }

        // Optional safe copy into a specific game folder (never clobbers existing dxgi.dll / ReShade / RenoDX!)
        if (!string.IsNullOrWhiteSpace(overrideTargetDir) && Directory.Exists(overrideTargetDir))
        {
            string targetDxgi = Path.Combine(overrideTargetDir, "dxgi.dll");
            if (skipIfProxyExists && File.Exists(targetDxgi))
                return new { ok = true, tag, archivePath, stageDir, copiedToGame = false, message = $"Staged OptiScaler {tag} cleanly! Skipped copying into '{overrideTargetDir}' because dxgi.dll already exists (protects ReShade/RenoDX chains)." };
            int copied = 0;
            foreach (var f in Directory.EnumerateFiles(stageDir, "*", SearchOption.TopDirectoryOnly))
            {
                string fn = Path.GetFileName(f);
                if (fn.Equals("OptiScaler.dll", StringComparison.OrdinalIgnoreCase)) continue;
                File.Copy(f, Path.Combine(overrideTargetDir, fn), overwrite: false);
                copied++;
            }
            string optiDll = Path.Combine(stageDir, "OptiScaler.dll");
            if (File.Exists(optiDll) && !File.Exists(targetDxgi))
            {
                File.Copy(optiDll, targetDxgi, overwrite: false);
                copied++;
            }
            return new { ok = true, tag, archivePath, stageDir, copiedToGame = true, copied, message = $"Downloaded, staged & installed OptiScaler {tag} into '{overrideTargetDir}' ({copied} files, Frame Gen OFF)." };
        }

        int stagedFiles = Directory.EnumerateFiles(stageDir, "*", SearchOption.AllDirectories).Count();
        _runner.Log("OptiScaler", $"Downloaded & staged official OptiScaler {tag} ({stagedFiles} files, Zero FG) -> {stageDir}");
        return new
        {
            ok = true,
            tag,
            archivePath,
            stageDir,
            stagedFiles,
            recommendedBackend = hw.GpuVendor == "NVIDIA" ? "dlss" : hw.GpuVendor == "Intel" ? "xess" : "fsr31",
            frameGenLockedOff = true,
            message = $"Downloaded & staged official OptiScaler {tag} ({stagedFiles} files, Frame Gen locked OFF) -> {stageDir}"
        };
    }

    public object StageSpatialCasPreset(string? targetGameDir = null)
    {
        string dstDir = string.IsNullOrWhiteSpace(targetGameDir) ? SpatialPresetDir : targetGameDir;
        Directory.CreateDirectory(dstDir);
        string presetPath = Path.Combine(dstDir, "UltimateCAS-SpatialUpscale.ini");
        string content = """
            ; Ultimate Control Center v6.3 — Zero-FG Spatial Sharpening & Upscale Fallback
            ; For non-FSR / non-DLSS games (no motion vectors). Pair with Magpie (FSR1/Anime4K) or ReShade CAS.fx.
            Techniques=CAS@CAS.fx
            TechniqueSorting=CAS@CAS.fx

            [CAS.fx]
            Contrast=0.250000
            Sharpening=0.650000
            """;
        File.WriteAllText(presetPath, content, new UTF8Encoding(false));
        return new
        {
            ok = true,
            presetPath,
            magpieUrl = "https://github.com/Blinue/Magpie/releases/latest",
            message = $"Staged spatial CAS preset -> {presetPath} (pair with Magpie FSR 1.0 for non-FSR games, zero Frame Gen!)."
        };
    }

    // =========================================================================
    // 4. SYSTEM-LEVEL FRAME-PACING INSPECTOR & CPU AFFINITY PINNING
    // =========================================================================
    public object GetSystemFramePacingState()
    {
        var hw = _hwTv.GetHardwareTierProfile();

        // HAGS
        int hagsVal = ReadLmDword(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 0);
        string hagsStatus = hagsVal == 2 ? "Enabled (ON)" : hagsVal == 1 ? "Disabled (OFF)" : "Default (Windows Managed)";

        // Windows Game Mode
        int gmVal = ReadCuDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1);
        bool gameModeOn = gmVal != 0;

        // Shader Cache sizes
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        double amdCacheMb = DirSizeMb(Path.Combine(local, @"AMD\DxCache")) + DirSizeMb(Path.Combine(local, @"AMD\DxcCache")) + DirSizeMb(Path.Combine(local, @"AMD\GLCache"));
        double nvCacheMb = DirSizeMb(Path.Combine(local, @"NVIDIA\DXCache")) + DirSizeMb(Path.Combine(local, @"NVIDIA\GLCache"));
        double intelCacheMb = DirSizeMb(Path.Combine(local, @"Intel\ShaderCache"));

        // Resizable BAR / SAM indicator (scans all 0000..000N display adapters for KMD_RebarControlMode / ReBAR state)
        string rebarStatus = "BIOS-Managed (check GPU-Z / Adrenalin)";
        try
        {
            using var clsKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (clsKey != null)
            {
                foreach (var sub in clsKey.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
                {
                    using var k = clsKey.OpenSubKey(sub);
                    var rb = k?.GetValue("KMD_RebarControlMode") ?? k?.GetValue("KMD_RebarControl");
                    if (rb != null)
                    {
                        rebarStatus = Convert.ToInt32(rb) > 0 ? "AMD SAM / ReBAR Active" : "Disabled in Driver / BIOS";
                        if (Convert.ToInt32(rb) > 0) break;
                    }
                }
            }
        }
        catch { }

        // Active Power Plan
        string powerPlan = "Unknown";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg", "/getactivescheme") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            if (p != null)
            {
                string outTxt = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2000);
                var m = Regex.Match(outTxt, @"\(([^)]+)\)");
                if (m.Success) powerPlan = m.Groups[1].Value;
            }
        }
        catch { }

        // CPU topology hints (single-CCD vs multi-CCD Ryzen vs hybrid Intel)
        string cpuTopology = Regex.IsMatch(hw.CpuName, @"(?i)(7900X|7950X|9900X|9950X|5900X|5950X)")
            ? "Multi-CCD Ryzen (pin games to CCD0 for best 1% lows)"
            : Regex.IsMatch(hw.CpuName, @"(?i)(i5-1[234]|i7-1[234]|i9-1[234]|Core Ultra)")
                ? "Hybrid Intel P+E Cores (pin games to P-cores if stutter occurs)"
                : "Single-CCD / Uniform Cores (all cores optimal — no pinning needed)";

        // Recommended first-half physical/CCD0 mask
        int logical = Environment.ProcessorCount;
        long halfMask = (1L << Math.Min(16, Math.Max(4, logical / 2))) - 1L;

        return new
        {
            ok = true,
            hardware = hw,
            hags = new { value = hagsVal, status = hagsStatus },
            gameModeEnabled = gameModeOn,
            rebarStatus,
            powerPlan,
            shaderCache = new
            {
                amdMb = Math.Round(amdCacheMb, 1),
                nvidiaMb = Math.Round(nvCacheMb, 1),
                intelMb = Math.Round(intelCacheMb, 1),
                totalMb = Math.Round(amdCacheMb + nvCacheMb + intelCacheMb, 1)
            },
            cpuTopology,
            recommendedAffinityMaskHex = $"0x{halfMask:X}"
        };
    }

    public object SetProcessCpuAffinity(string processName, string mode = "firstHalf")
    {
        if (string.IsNullOrWhiteSpace(processName)) return new { ok = false, message = "Enter a running process name." };
        string pn = Path.GetFileNameWithoutExtension(processName);
        if (AntiCheatGamesRx.IsMatch(pn))
            return new { ok = false, message = $"Blocked: '{pn}' uses anti-cheat — CPU affinity tweaks are disabled for safety." };

        var procs = Process.GetProcessesByName(pn);
        if (procs.Length == 0) return new { ok = false, message = $"Process '{pn}' is not running." };

        int logical = Environment.ProcessorCount;
        long fullMask = logical >= 63 ? long.MaxValue : ((1L << logical) - 1L);
        long mask = mode == "all" ? fullMask : ((1L << Math.Min(16, Math.Max(2, logical / 2))) - 1L);
        int applied = 0;
        foreach (var p in procs)
        {
            try { p.ProcessorAffinity = (IntPtr)mask; applied++; }
            catch { }
            finally { try { p.Dispose(); } catch { } }
        }
        return new
        {
            ok = applied > 0,
            applied,
            maskHex = $"0x{mask:X}",
            message = applied > 0 ? $"Pinned '{pn}' ({applied} proc) to affinity mask 0x{mask:X}." : $"Could not update affinity for '{pn}' (access denied / elevated)."
        };
    }

    // =========================================================================
    // 5. AUTOMATED BEFORE/AFTER CAPFRAMEX BENCHMARK COMPARATOR
    // =========================================================================
    public object CompareCapFrameXBenchmarks(string? gameName = null, string? beforeFile = null, string? afterFile = null, string? extraCaptureDir = null)
    {
        var telJson = JsonSerializer.SerializeToNode(_optEng.GetCapFrameXTelemetry(gameName, null, extraCaptureDir));
        var caps = telJson?["captures"] as JsonArray;
        if (caps == null || caps.Count < 2)
            return new { ok = true, hasComparison = false, captureCount = caps?.Count ?? 0, message = "Need at least 2 CapFrameX captures to run a before/after comparison." };

        JsonNode? before = !string.IsNullOrWhiteSpace(beforeFile)
            ? caps.FirstOrDefault(c => string.Equals(c?["file"]?.GetValue<string>(), beforeFile, StringComparison.OrdinalIgnoreCase))
            : caps[1]; // older capture = before
        JsonNode? after = !string.IsNullOrWhiteSpace(afterFile)
            ? caps.FirstOrDefault(c => string.Equals(c?["file"]?.GetValue<string>(), afterFile, StringComparison.OrdinalIgnoreCase))
            : caps[0]; // newest capture = after

        if (before == null || after == null)
            return new { ok = false, message = "Requested capture file(s) not found." };

        double bAvg = before["avgFps"]?.GetValue<double>() ?? 0;
        double aAvg = after["avgFps"]?.GetValue<double>() ?? 0;
        double b1 = before["onePctLow"]?.GetValue<double>() ?? 0;
        double a1 = after["onePctLow"]?.GetValue<double>() ?? 0;
        double b01 = before["pointOnePctLow"]?.GetValue<double>() ?? 0;
        double a01 = after["pointOnePctLow"]?.GetValue<double>() ?? 0;
        double bSt = before["stutterPct"]?.GetValue<double>() ?? 0;
        double aSt = after["stutterPct"]?.GetValue<double>() ?? 0;

        double avgDeltaPct = bAvg > 0 ? Math.Round((aAvg - bAvg) * 100.0 / bAvg, 1) : 0;
        double low1DeltaPct = b1 > 0 ? Math.Round((a1 - b1) * 100.0 / b1, 1) : 0;
        double low01DeltaPct = b01 > 0 ? Math.Round((a01 - b01) * 100.0 / b01, 1) : 0;
        double stutterDeltaPp = Math.Round(aSt - bSt, 2);

        bool regressed = avgDeltaPct < -3.0 || low1DeltaPct < -3.0 || stutterDeltaPp > 1.0;
        bool improved = !regressed && (avgDeltaPct >= 3.0 || low1DeltaPct >= 3.0 || stutterDeltaPp <= -0.5);
        string verdict = regressed ? "REGRESSED" : improved ? "IMPROVED" : "NEUTRAL";

        return new
        {
            ok = true,
            verdict,
            shouldRevert = regressed,
            before = new { file = before["file"]?.GetValue<string>(), gameName = before["gameName"]?.GetValue<string>(), avgFps = bAvg, onePctLow = b1, pointOnePctLow = b01, stutterPct = bSt },
            after = new { file = after["file"]?.GetValue<string>(), gameName = after["gameName"]?.GetValue<string>(), avgFps = aAvg, onePctLow = a1, pointOnePctLow = a01, stutterPct = aSt },
            deltas = new
            {
                avgFps = Math.Round(aAvg - bAvg, 1),
                avgPct = avgDeltaPct,
                onePctLow = Math.Round(a1 - b1, 1),
                onePctLowPct = low1DeltaPct,
                pointOnePctLow = Math.Round(a01 - b01, 1),
                pointOnePctLowPct = low01DeltaPct,
                stutterPp = stutterDeltaPp
            },
            message = verdict == "REGRESSED"
                ? $"Regression detected (Avg {avgDeltaPct:+0.0;-0.0}%, 1% Low {low1DeltaPct:+0.0;-0.0}%, Stutter {stutterDeltaPp:+0.00;-0.00}pp) — recommend Undo!"
                : verdict == "IMPROVED"
                    ? $"Improved frame pacing! Avg {avgDeltaPct:+0.0;-0.0}%, 1% Low {low1DeltaPct:+0.0;-0.0}%, Stutter {stutterDeltaPp:+0.00;-0.00}pp."
                    : $"Neutral within ±3% noise (Avg {avgDeltaPct:+0.0;-0.0}%, 1% Low {low1DeltaPct:+0.0;-0.0}%)."
        };
    }

    // =========================================================================
    // HELPERS
    // =========================================================================
    private object RevertFromRoot(string root, string gameId, string label)
    {
        string gRoot = Path.Combine(root, Slug(gameId));
        if (!Directory.Exists(gRoot)) return new { ok = false, message = $"No {label} backup found for '{gameId}'." };
        var latest = new DirectoryInfo(gRoot).GetDirectories().OrderByDescending(d => d.Name).FirstOrDefault();
        if (latest == null) return new { ok = false, message = $"No {label} snapshots found." };
        string mp = Path.Combine(latest.FullName, "manifest.json");
        if (!File.Exists(mp)) return new { ok = false, message = "Backup manifest missing." };
        var manifest = JsonSerializer.Deserialize<TuneBackupManifest>(File.ReadAllText(mp), JsonOpts);
        int n = 0;
        foreach (var f in manifest?.Files ?? new List<BackupFileEntry>())
        {
            if (!File.Exists(f.Backup)) continue;
            if (File.Exists(f.Original) && (File.GetAttributes(f.Original) & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(f.Original, FileAttributes.Normal);
            File.Copy(f.Backup, f.Original, overwrite: true);
            n++;
        }
        Directory.Delete(latest.FullName, recursive: true);
        _runner.Log(label, $"Reverted {n} file(s) for {manifest?.GameName ?? gameId}");
        return new { ok = true, restored = n, message = $"Reverted {n} file(s) from {manifest?.CreatedAt}!" };
    }

    private static List<string> PatchCyberpunkJson(JsonObject root, string optionName, string newValue)
    {
        var ch = new List<string>();
        if (root["data"] is not JsonArray groups) return ch;
        foreach (var grp in groups)
        {
            if (grp?["options"] is not JsonArray opts) continue;
            foreach (var opt in opts)
            {
                if (string.Equals(opt?["name"]?.GetValue<string>(), optionName, StringComparison.OrdinalIgnoreCase))
                {
                    string cur = opt?["value"]?.ToString() ?? "";
                    if (!cur.Equals(newValue, StringComparison.OrdinalIgnoreCase))
                    {
                        opt!["value"] = newValue;
                        ch.Add($"{optionName}={newValue}");
                    }
                }
            }
        }
        return ch;
    }

    private static (string Text, List<string> Changed) UpsertIni(string raw, string section, IEnumerable<(string Key, string Val)> kv)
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

    private static IEnumerable<string> EnumerateLimitedFiles(string root, int maxDepth)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (cur, d) = stack.Pop();
            string[] files = Array.Empty<string>();
            try { files = Directory.GetFiles(cur); } catch { }
            foreach (var f in files) yield return f;
            if (d >= maxDepth) continue;
            string[] subs = Array.Empty<string>();
            try { subs = Directory.GetDirectories(cur); } catch { }
            foreach (var s in subs)
            {
                string sn = Path.GetFileName(s).ToLowerInvariant();
                if (sn is "saves" or "backups" or "logs" or "node_modules" or ".git" or "shadercache") continue;
                stack.Push((s, d + 1));
            }
        }
    }

    private static bool IsOlderVersion(string ver, int minMaj, int minMin)
    {
        var m = Regex.Match(ver ?? "", @"(\d+)\.(\d+)");
        if (!m.Success) return false;
        int maj = int.Parse(m.Groups[1].Value);
        int min = int.Parse(m.Groups[2].Value);
        return maj < minMaj || (maj == minMaj && min < minMin);
    }

    private static double DirSizeMb(string path)
    {
        if (!Directory.Exists(path)) return 0;
        try
        {
            long b = 0;
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Take(2000))
                try { b += new FileInfo(f).Length; } catch { }
            return b / (1024.0 * 1024.0);
        }
        catch { return 0; }
    }

    private static int ReadLmDword(string path, string name, int def)
    {
        try { using var k = Registry.LocalMachine.OpenSubKey(path); return k?.GetValue(name) is int i ? i : def; } catch { return def; }
    }

    private static int ReadCuDword(string path, string name, int def)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(path); return k?.GetValue(name) is int i ? i : def; } catch { return def; }
    }

    private static bool IsProcessRunning(string baseName) =>
        ActiveProcessSnapshotService.IsProcessRunning(baseName);

    private static string Normalize(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]", "");
    private static string Slug(string s) => Regex.Replace((s ?? "game").ToLowerInvariant(), @"[^a-z0-9_-]", "-").Trim('-');
    private static string ShortHash(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s.ToLowerInvariant())))[..8].ToLowerInvariant();
}
