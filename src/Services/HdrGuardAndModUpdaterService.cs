using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class HdrNitsConfig
{
    public int StartupChoicesVersion { get; set; }
    public bool AutoSyncOnDisplaySwitch { get; set; }
    public int Desk32PeakNits { get; set; } = 1200;
    public int Desk480PeakNits { get; set; } = 500;
    public int Tv48PeakNits { get; set; } = 800;
    public bool AutoHdrGuardOnBoot { get; set; }
    public string LastSyncedTarget { get; set; } = "";
    public string LastSyncedAt { get; set; } = "";
    public int LastSyncedFileCount { get; set; }
}

public sealed record CloudCoopModHint(string ModName, string Players, string SourceUrl, string Summary);

public sealed class HdrGuardAndModUpdaterService
{
    private readonly ProcessRunner _runner;
    private static readonly HttpClient Http = CreateHttp();

    private static readonly string HdrInstallsPath = Path.Combine(ProcessRunner.GameToolsDir, "hdr-installs.json");
    private static readonly string SpecialKInstallsPath = Path.Combine(ProcessRunner.GameToolsDir, "specialk-hdr-installs.json");
    private static readonly string NitsConfigPath = Path.Combine(ProcessRunner.GameToolsDir, "hdr-nits-config.json");
    private static readonly string VaultRootDir = Path.Combine(ProcessRunner.GameToolsDir, "CoopSaveVault");
    private const string DirectXPrefsKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string VkImplicitKey = @"SOFTWARE\Khronos\Vulkan\ImplicitLayers";

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UltimateControlCenter", AppVersionInfo.Version));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public HdrGuardAndModUpdaterService(ProcessRunner runner)
    {
        _runner = runner;
    }

    public void SetAutoHdrGuardOnBoot(bool enabled)
    {
        var cfg = LoadNitsConfig();
        if (cfg.AutoHdrGuardOnBoot == enabled) return;
        cfg.AutoHdrGuardOnBoot = enabled;
        SaveNitsConfig(cfg);
    }

    // =========================================================================
    // 1. WINDOWS AUTO HDR DOUBLE-TONEMAP CONFLICT GUARD & VULKAN LAYER AUDIT
    // =========================================================================
    private List<JsonObject> ReadHdrInstalls()
    {
        var list = new List<JsonObject>();
        if (!File.Exists(HdrInstallsPath)) return list;
        foreach (var line in File.ReadLines(HdrInstallsPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonNode.Parse(line) is JsonObject o) list.Add(o);
            }
            catch { }
        }
        return list;
    }

    private List<JsonObject> ReadSpecialKInstalls()
    {
        var list = new List<JsonObject>();
        if (!File.Exists(SpecialKInstallsPath)) return list;
        foreach (var line in File.ReadLines(SpecialKInstallsPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonNode.Parse(line) is JsonObject o) list.Add(o);
            }
            catch { }
        }
        return list;
    }

    public object GetHdrAudit()
    {
        var entries = ReadHdrInstalls();
        var conflicts = new List<object>();
        int installedCount = 0;

        using var dxKey = Registry.CurrentUser.OpenSubKey(DirectXPrefsKey, false);
        var dxVals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (dxKey != null)
        {
            foreach (var vn in dxKey.GetValueNames())
            {
                if (dxKey.GetValue(vn) is string sv) dxVals[vn] = sv;
            }
        }

        foreach (var o in entries)
        {
            if (!(o["installed"]?.GetValue<bool>() ?? false)) continue;
            installedCount++;
            string dir = o["exe_dir"]?.GetValue<string>() ?? "";
            string exe = o["exe"]?.GetValue<string>() ?? "";
            string game = o["game"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(exe)) continue;
            string full = Path.Combine(dir, exe);

            if (dxVals.TryGetValue(full, out var regVal) && Regex.IsMatch(regVal, @"AutoHDREnable=(2097|1)(\D|$)"))
            {
                conflicts.Add(new { game, exePath = full, currentValue = regVal });
            }
        }

        // Check Vulkan Global ReShade Layer
        bool vkLayerEnabled = false;
        string vkManifestPath = "";
        try
        {
            using var vk = Registry.CurrentUser.OpenSubKey(VkImplicitKey, false);
            if (vk != null)
            {
                foreach (var vn in vk.GetValueNames())
                {
                    if (vn.Contains("ReShade", StringComparison.OrdinalIgnoreCase) && Equals(vk.GetValue(vn), 0) && File.Exists(vn))
                    {
                        vkLayerEnabled = true;
                        vkManifestPath = vn;
                        break;
                    }
                }
            }
            if (!vkLayerEnabled)
            {
                using var vkLm = Registry.LocalMachine.OpenSubKey(VkImplicitKey, false);
                if (vkLm != null)
                {
                    foreach (var vn in vkLm.GetValueNames())
                    {
                        if (vn.Contains("ReShade", StringComparison.OrdinalIgnoreCase) && Equals(vkLm.GetValue(vn), 0) && File.Exists(vn))
                        {
                            vkLayerEnabled = true;
                            vkManifestPath = vn;
                            break;
                        }
                    }
                }
            }
        }
        catch { }

        var nCfg = LoadNitsConfig();
        var tierInfo = ResolveDisplayTierPresetInfo();
        return new
        {
            installedHdrGames = installedCount,
            conflictCount = conflicts.Count,
            conflicts,
            vulkanLayerEnabled = vkLayerEnabled,
            vulkanManifestPath = vkManifestPath,
            displayTierPreset = tierInfo.TierPreset,
            displayTierLabel = tierInfo.Label,
            isHdrTier = tierInfo.IsHdrCapable,
            isOledTier = tierInfo.IsOledTier,
            effectiveDeskPeakNits = tierInfo.PresetPeakNits ?? nCfg.Desk32PeakNits,
            nitsConfig = nCfg
        };
    }

    public static (string TierPreset, string Label, bool IsHdrCapable, bool IsOledTier, int? PresetPeakNits) ResolveDisplayTierPresetInfo()
    {
        string raw = (PcProfileManager.Current.DisplayTierPreset ?? "auto_edid").Trim().ToLowerInvariant();
        return raw switch
        {
            "oled_1200" => ("oled_1200", "OLED TrueBlack / Peak 1200+ nits", true, true, 1200),
            "oled_1000" => ("oled_1000", "OLED HDR 1000 nits", true, true, 1000),
            "hdr_600" => ("hdr_600", "Mini-LED / IPS HDR 600 nits", true, false, 600),
            "sdr" => ("sdr", "SDR Display (400 nits ceiling)", false, false, 400),
            _ => ("auto_edid", "Auto-Detect via EDID", true, PcProfileManager.Current.HasDedicatedOwnerHeadsetEq, null)
        };
    }

    public object FixAllAutoHdrConflicts(bool quiet = false, string? onlyExePath = null, bool restoreAutoHdr = false)
    {
        var entries = ReadHdrInstalls();
        var fixedGames = new List<string>();
        bool singleMode = !string.IsNullOrWhiteSpace(onlyExePath);
        try
        {
            using var dxKey = Registry.CurrentUser.CreateSubKey(DirectXPrefsKey, true);
            if (dxKey == null) return new { ok = false, message = "Could not open DirectX UserGpuPreferences registry key." };
            var existingNames = dxKey.GetValueNames().ToDictionary(n => n, n => n, StringComparer.OrdinalIgnoreCase);

            if (singleMode)
            {
                string full = onlyExePath!.Trim().Trim('"');
                string gName = Path.GetFileNameWithoutExtension(full);
                if (existingNames.TryGetValue(full, out var actualName))
                {
                    string cur = dxKey.GetValue(actualName)?.ToString() ?? "";
                    string next = restoreAutoHdr
                        ? Regex.Replace(cur, @"AutoHDREnable=\d+;?", "")
                        : (Regex.IsMatch(cur, @"AutoHDREnable=\d+")
                            ? Regex.Replace(cur, @"AutoHDREnable=\d+", "AutoHDREnable=2096")
                            : (cur.TrimEnd(';') + (string.IsNullOrEmpty(cur) ? "" : ";") + "AutoHDREnable=2096;"));
                    dxKey.SetValue(actualName, next, RegistryValueKind.String);
                    fixedGames.Add(gName);
                }
                else if (!restoreAutoHdr)
                {
                    dxKey.SetValue(full, "AutoHDREnable=2096;", RegistryValueKind.String);
                    fixedGames.Add(gName);
                }
                string smsg = restoreAutoHdr
                    ? $"Restored Windows Auto HDR on '{gName}'."
                    : $"Disabled Windows Auto HDR on '{gName}' (prevents double tone-mapping).";
                _runner.Log("HDR Guard", smsg);
                return new { ok = true, single = true, restored = restoreAutoHdr, fixedCount = fixedGames.Count, fixedGames, message = smsg };
            }

            foreach (var o in entries)
            {
                if (!(o["installed"]?.GetValue<bool>() ?? false)) continue;
                string dir = o["exe_dir"]?.GetValue<string>() ?? "";
                string exe = o["exe"]?.GetValue<string>() ?? "";
                string game = o["game"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(exe)) continue;
                string full = Path.Combine(dir, exe);

                if (existingNames.TryGetValue(full, out var actualName))
                {
                    string cur = dxKey.GetValue(actualName)?.ToString() ?? "";
                    if (restoreAutoHdr && Regex.IsMatch(cur, @"AutoHDREnable=2096"))
                    {
                        string next = Regex.Replace(cur, @"AutoHDREnable=2096;?", "");
                        dxKey.SetValue(actualName, next, RegistryValueKind.String);
                        fixedGames.Add(game);
                    }
                    else if (!restoreAutoHdr && Regex.IsMatch(cur, @"AutoHDREnable=(2097|1)(\D|$)"))
                    {
                        string next = Regex.Replace(cur, @"AutoHDREnable=(2097|1)", "AutoHDREnable=2096");
                        dxKey.SetValue(actualName, next, RegistryValueKind.String);
                        fixedGames.Add(game);
                    }
                }
                else if (!restoreAutoHdr && File.Exists(full))
                {
                    dxKey.SetValue(full, "AutoHDREnable=2096;", RegistryValueKind.String);
                    fixedGames.Add(game);
                }
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }

        if (!quiet || fixedGames.Count > 0)
            _runner.Log("HDR Guard", fixedGames.Count > 0
                ? $"{(restoreAutoHdr ? "Restored" : "Fixed")} {fixedGames.Count} Auto HDR game(s): {string.Join(", ", fixedGames)}"
                : "HDR Conflict Auto-Guard verified: 0 conflicts across all RenoDX/Luma games.");

        return new
        {
            ok = true,
            fixedCount = fixedGames.Count,
            fixedGames,
            message = fixedGames.Count > 0
                ? $"{(restoreAutoHdr ? "Restored" : "Disabled")} Windows Auto HDR on {fixedGames.Count} RenoDX/Luma game(s): {string.Join(", ", fixedGames)}"
                : "All RenoDX/Luma HDR games are clean (0 Windows Auto HDR conflicts)."
        };
    }

    // =========================================================================
    // 2. DISPLAY-AWARE HDR PEAK-NITS AUTO-SYNC (32" OLED <-> 48" LG C1)
    // =========================================================================
    public HdrNitsConfig LoadNitsConfig()
    {
        try
        {
            if (File.Exists(NitsConfigPath))
            {
                var c = JsonSerializer.Deserialize<HdrNitsConfig>(File.ReadAllText(NitsConfigPath),UccJson.Web);
                if(c!=null && c.StartupChoicesVersion<11)
                    c.AutoSyncOnDisplaySwitch=c.AutoHdrGuardOnBoot=false;
                if (c != null) return c;
            }
        }
        catch { }
        return new HdrNitsConfig();
    }

    public HdrNitsConfig SaveNitsConfig(HdrNitsConfig cfg)
    {
        cfg.StartupChoicesVersion=11;
        cfg.Desk32PeakNits = Math.Clamp(cfg.Desk32PeakNits, 400, 2000);
        cfg.Desk480PeakNits = Math.Clamp(cfg.Desk480PeakNits, 400, 2000);
        cfg.Tv48PeakNits = Math.Clamp(cfg.Tv48PeakNits, 400, 1500);
        Directory.CreateDirectory(ProcessRunner.GameToolsDir);
        AtomicJsonStore.WriteJson(NitsConfigPath,cfg,UccJson.Indented);
        // Keep PcProfile peak nits in lockstep with canonical hdr-nits-config.json!
        try
        {
            PcProfileManager.Current.PeakNitsDesk4k = cfg.Desk32PeakNits;
            PcProfileManager.Current.PeakNitsDesk480 = cfg.Desk480PeakNits;
            PcProfileManager.Current.PeakNitsTv = cfg.Tv48PeakNits;
            PcProfileManager.Save(PcProfileManager.Current);
        }
        catch { }
        return cfg;
    }

    public object SyncPeakNitsForDisplay(string targetDisplay, int? overrideNits = null)
    {
        var cfg = LoadNitsConfig();
        var tierInfo = ResolveDisplayTierPresetInfo();
        string tvHint = (PcProfileManager.Current.CouchTvDisplayMatch ?? "").Trim();
        // Check 480Hz FIRST because "480" contains "48"!
        bool is480 = targetDisplay.Contains("480", StringComparison.OrdinalIgnoreCase);
        bool isTv = !is480 && (
            (!string.IsNullOrEmpty(tvHint) && NativeDisplaySwitchHelper.MatchesDisplayHint(targetDisplay, tvHint))
            || targetDisplay.Contains("TV", StringComparison.OrdinalIgnoreCase)
            || targetDisplay.Contains("48", StringComparison.OrdinalIgnoreCase)
            || targetDisplay.Contains("LG", StringComparison.OrdinalIgnoreCase));
        int deskDefaultNits = tierInfo.PresetPeakNits ?? cfg.Desk32PeakNits;
        int targetNits = overrideNits.HasValue
            ? Math.Clamp(overrideNits.Value, 400, 2000)
            : (is480 ? cfg.Desk480PeakNits : (isTv ? cfg.Tv48PeakNits : deskDefaultNits));
        string label = is480
            ? "High refresh display"
            : (isTv
                ? (string.IsNullOrWhiteSpace(PcProfileManager.Current.TvDisplayLabel) ? "TV display" : PcProfileManager.Current.TvDisplayLabel)
                : (tierInfo.PresetPeakNits.HasValue
                    ? $"{(string.IsNullOrWhiteSpace(PcProfileManager.Current.DeskDisplayLabel) ? "Desk Display" : PcProfileManager.Current.DeskDisplayLabel)} ({tierInfo.Label})"
                    : "Desk display"));

        var updatedFiles = new List<string>();
        var skippedRunning = new List<string>();
        int ueUpdated = 0, renodxUpdated = 0, lumaUpdated = 0, alreadySynced = 0;

        // Snapshot running process names so we NEVER modify configs of an open game (e.g. Lies of P)
        var runningProcs = ActiveProcessSnapshotService.Shared.GetSnapshot(1000).Stems;

        bool liesOfPRunning = runningProcs.Contains("LOP-Win64-Shipping") || runningProcs.Contains("LOP");
        if (liesOfPRunning) skippedRunning.Add("Lies of P (running)");

        // A) Lies of P + all Unreal Engine GameUserSettings.ini with HDRDisplayOutputNits
        //    Strictly updates HDRDisplayOutputNits — NEVER flips bUseHDRDisplayOutput on SDR games or touches Frame Gen flags.
        var ueInis = new List<string>();
        if (!liesOfPRunning)
        {
            ueInis.Add(PcProfileManager.Current.ResolveGameSubPath(@"Lies Of P (2023)\Lies of P\LiesofP\Saved\Config\WindowsNoEditor\GameUserSettings.ini"));
            ueInis.Add(PcProfileManager.Current.ResolveGameSubPath(@"Lies Of P (2023)\Lies of P\LiesofP\Saved\Config\WinGDK\GameUserSettings.ini"));
        }

        // Also scan %LOCALAPPDATA% Saved\Config\*\GameUserSettings.ini that specify HDRDisplayOutputNits
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(localApp))
            {
                string folderName = Path.GetFileName(sub);
                if (liesOfPRunning && folderName.Equals("LiesofP", StringComparison.OrdinalIgnoreCase))
                    continue;

                var savedRoots = new[] { Path.Combine(sub, "Saved"), Path.Combine(sub, "Steam", "Saved") }
                    .Where(Directory.Exists)
                    .ToList();
                if (savedRoots.Count == 0) continue;

                // Skip if a matching running Shipping process is open
                if (runningProcs.Contains(folderName) || runningProcs.Contains($"{folderName}-Win64-Shipping"))
                {
                    skippedRunning.Add($"{folderName} (running)");
                    continue;
                }
                foreach (var savedRoot in savedRoots)
                {
                    try
                    {
                        foreach (var ini in Directory.EnumerateFiles(savedRoot, "GameUserSettings.ini", SearchOption.AllDirectories))
                            ueInis.Add(ini);
                    }
                    catch { }
                }
            }
        }
        catch { }

        foreach (var iniPath in ueInis.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(iniPath)) continue;
            try
            {
                if ((File.GetAttributes(iniPath) & FileAttributes.ReadOnly) != 0) continue;
                string raw = File.ReadAllText(iniPath);
                if (!Regex.IsMatch(raw, @"(?m)^HDRDisplayOutputNits\s*=")) continue;
                string next = Regex.Replace(raw, @"(?m)^(HDRDisplayOutputNits\s*=)\s*\d+", $"${{1}}{targetNits}");
                if (next != raw)
                {
                    File.WriteAllText(iniPath, next, new UTF8Encoding(false));
                    updatedFiles.Add(iniPath);
                    ueUpdated++;
                }
                else
                {
                    alreadySynced++;
                }
            }
            catch { }
        }

        // B) Sync & seed RenoDX (ToneMapPeakNits / toneMapPeakNits in [renodx-preset1]) & Luma (ScenePeakWhite in [Luma])
        var camelCaseAddons = new[]
        {
            "renodx-unityengine",
            "renodx-bulletstormfullclip",
            "renodx-p5r",
            "renodx-teardown",
            "renodx-lanoire"
        };
        string targetFloat = $"{targetNits}.000000";

        foreach (var o in ReadHdrInstalls())
        {
            if (!(o["installed"]?.GetValue<bool>() ?? false)) continue;
            string gameName = o["game"]?.GetValue<string>() ?? "Unknown";
            string dir = o["exe_dir"]?.GetValue<string>() ?? "";
            string exeName = Path.GetFileNameWithoutExtension(o["exe"]?.GetValue<string>() ?? "");
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;

            if (!string.IsNullOrWhiteSpace(exeName) && runningProcs.Contains(exeName))
            {
                skippedRunning.Add($"{gameName} (running)");
                continue;
            }

            try
            {
                // Detect active addon file (ignore .off-* backup copies)
                var activeAddons = Directory.EnumerateFiles(dir, "*.addon*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(fn => fn != null && !fn.Contains(".off", StringComparison.OrdinalIgnoreCase))
                    .Cast<string>()
                    .ToList();

                string modName = o["mod"]?.GetValue<string>() ?? "";
                bool isLuma = activeAddons.Any(a => a.StartsWith("Luma", StringComparison.OrdinalIgnoreCase))
                           || modName.Contains("Luma", StringComparison.OrdinalIgnoreCase);
                bool isRenoDx = activeAddons.Any(a => a.StartsWith("renodx", StringComparison.OrdinalIgnoreCase))
                             || (!isLuma && modName.Contains("RenoDX", StringComparison.OrdinalIgnoreCase));

                string reShadeIni = Path.Combine(dir, "ReShade.ini");
                if (isLuma || isRenoDx)
                {
                    string raw;
                    bool existed = File.Exists(reShadeIni);
                    if (existed)
                    {
                        if ((File.GetAttributes(reShadeIni) & FileAttributes.ReadOnly) != 0) continue;
                        raw = File.ReadAllText(reShadeIni);
                    }
                    else
                    {
                        raw = "[GENERAL]\r\nPresetPath=.\\ReShadePreset.ini\r\n\r\n[INPUT]\r\nKeyOverlay=36,0,0,0\r\n\r\n[OVERLAY]\r\nTutorialProgress=4\r\n";
                    }

                    // First update any existing peak-nits keys anywhere in ReShade.ini
                    string next = Regex.Replace(raw,
                        @"(?mi)^((?:toneMapPeakNits|ToneMapPeakNits|PeakNits|peak_nits|DisplayMaxNits|max_nits|ScenePeakWhite)\s*=\s*)\d+(?:\.\d+)?",
                        m => m.Value.Contains('.') ? $"{m.Groups[1].Value}{targetFloat}" : $"{m.Groups[1].Value}{targetNits}");

                    if (isLuma)
                    {
                        next = UpsertIniKey(next, "Luma", "ScenePeakWhite", targetFloat);
                    }
                    else
                    {
                        string primaryAddon = activeAddons.FirstOrDefault(a => a.StartsWith("renodx", StringComparison.OrdinalIgnoreCase)) ?? "";
                        bool useCamel = camelCaseAddons.Any(c => primaryAddon.StartsWith(c, StringComparison.OrdinalIgnoreCase));
                        string exactKey = useCamel ? "toneMapPeakNits" : "ToneMapPeakNits";
                        next = UpsertIniKey(next, "renodx-preset1", exactKey, targetFloat);
                    }

                    if (!existed || next != raw)
                    {
                        File.WriteAllText(reShadeIni, next, new UTF8Encoding(false));
                        updatedFiles.Add(reShadeIni);
                        if (isLuma) lumaUpdated++; else renodxUpdated++;
                    }
                    else
                    {
                        alreadySynced++;
                    }
                }

                // Also update any other reshade/renodx/luma .ini files in the folder that already declare peak-nits keys
                foreach (var ini in Directory.EnumerateFiles(dir, "*.ini", SearchOption.TopDirectoryOnly))
                {
                    if (ini.Equals(reShadeIni, StringComparison.OrdinalIgnoreCase)) continue;
                    string fn = Path.GetFileName(ini);
                    if (!fn.Contains("reshade", StringComparison.OrdinalIgnoreCase) &&
                        !fn.Contains("renodx", StringComparison.OrdinalIgnoreCase) &&
                        !fn.Contains("luma", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if ((File.GetAttributes(ini) & FileAttributes.ReadOnly) != 0) continue;
                    string raw = File.ReadAllText(ini);
                    string next = Regex.Replace(raw,
                        @"(?mi)^((?:toneMapPeakNits|ToneMapPeakNits|PeakNits|peak_nits|DisplayMaxNits|max_nits|ScenePeakWhite)\s*=\s*)\d+(?:\.\d+)?",
                        m => m.Value.Contains('.') ? $"{m.Groups[1].Value}{targetFloat}" : $"{m.Groups[1].Value}{targetNits}");
                    if (next != raw)
                    {
                        File.WriteAllText(ini, next, new UTF8Encoding(false));
                        updatedFiles.Add(ini);
                        if (isLuma) lumaUpdated++; else renodxUpdated++;
                    }
                }
            }
            catch { }
        }

        // B2) Sync Special K scRGBLuminance_[0] across installed Special K default_dxgi.ini / dxgi.ini / SpecialK.ini files
        int specialKUpdated = 0;
        double targetScRgbLum = Math.Round(Math.Clamp(targetNits, 200, 4000) / 80.0, 3);
        string targetScRgbStr = targetScRgbLum.ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var skObj in ReadSpecialKInstalls())
        {
            if (!(skObj["installed"]?.GetValue<bool>() ?? false)) continue;
            string skGame = skObj["game"]?.GetValue<string>() ?? "Unknown";
            string skDir = skObj["exe_dir"]?.GetValue<string>() ?? "";
            string skExeName = Path.GetFileNameWithoutExtension(skObj["exe"]?.GetValue<string>() ?? "");
            if (string.IsNullOrWhiteSpace(skDir) || !Directory.Exists(skDir)) continue;

            if (!string.IsNullOrWhiteSpace(skExeName) && runningProcs.Contains(skExeName))
            {
                skippedRunning.Add($"{skGame} (running)");
                continue;
            }

            foreach (var iniName in new[] { "default_dxgi.ini", "dxgi.ini", "SpecialK.ini" })
            {
                string skIni = Path.Combine(skDir, iniName);
                if (!File.Exists(skIni)) continue;
                try
                {
                    if ((File.GetAttributes(skIni) & FileAttributes.ReadOnly) != 0) continue;
                    string raw = File.ReadAllText(skIni);
                    if (!Regex.IsMatch(raw, @"(?mi)^scRGBLuminance_\[0\]\s*=")) continue;
                    string next = Regex.Replace(
                        raw,
                        @"(?mi)^(scRGBLuminance_\[0\]\s*=\s*)[0-9]+(?:\.[0-9]+)?",
                        $"${{1}}{targetScRgbStr}");
                    if (next != raw)
                    {
                        File.WriteAllText(skIni, next, new UTF8Encoding(false));
                        updatedFiles.Add(skIni);
                        specialKUpdated++;
                    }
                    else
                    {
                        alreadySynced++;
                    }
                }
                catch { }
            }
        }

        // C) Sync MPC-VR HdrDisplayNits for Cinema / MPC-HC64 (fallback / internal tone-map target on both OLED panels)
        int mpcVrUpdated = 0;
        try
        {
            using var vrKey = Registry.CurrentUser.OpenSubKey(@"Software\MPC-BE Filters\MPC Video Renderer", writable: true);
            if (vrKey != null)
            {
                int prevNits = -1;
                var cur = vrKey.GetValue("HdrDisplayNits");
                if (cur != null) prevNits = Convert.ToInt32(cur);
                if (prevNits != targetNits)
                {
                    vrKey.SetValue("HdrDisplayNits", targetNits, RegistryValueKind.DWord);
                    updatedFiles.Add(@"HKCU:\Software\MPC-BE Filters\MPC Video Renderer\HdrDisplayNits");
                    mpcVrUpdated = 1;
                }
                else
                {
                    alreadySynced++;
                }
            }
        }
        catch { }

        // D) Sync mpv v0.42 Neural 4K target-peak in %APPDATA%\mpv\mpv.conf
        int mpvUpdated = 0;
        try
        {
            string mpvConf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mpv", "mpv.conf");
            if (File.Exists(mpvConf))
            {
                string raw = File.ReadAllText(mpvConf);
                string next = Regex.Replace(raw, @"(?m)^target-peak=\d+", $"target-peak={targetNits}");
                if (next != raw)
                {
                    File.WriteAllText(mpvConf, next, new UTF8Encoding(false));
                    updatedFiles.Add(mpvConf);
                    mpvUpdated = 1;
                }
                else if (raw.Contains($"target-peak={targetNits}"))
                {
                    alreadySynced++;
                }
            }
        }
        catch { }

        cfg.LastSyncedTarget = $"{label} ({targetNits} nits)";
        cfg.LastSyncedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        cfg.LastSyncedFileCount = updatedFiles.Count;
        SaveNitsConfig(cfg);

        string skipMsg = skippedRunning.Count > 0 ? $" Skipped running: {string.Join(", ", skippedRunning.Distinct())}." : "";
        string summary = $"Synced {targetNits} nits ({label}) across {updatedFiles.Count} target(s) (UE: {ueUpdated}, RenoDX: {renodxUpdated}, Luma: {lumaUpdated}, SpecialK: {specialKUpdated}, MPC-VR: {mpcVrUpdated}, mpv: {mpvUpdated}; {alreadySynced} already matched).{skipMsg}";
        _runner.Log("HDR Nits Sync", summary);
        return new
        {
            ok = true,
            targetDisplay = label,
            peakNits = targetNits,
            scRgbLuminance = targetScRgbLum,
            updatedCount = updatedFiles.Count,
            ueUpdated,
            renodxUpdated,
            lumaUpdated,
            specialKUpdated,
            mpcVrUpdated,
            mpvUpdated,
            alreadySynced,
            skippedRunning = skippedRunning.Distinct().ToList(),
            updatedFiles,
            config = cfg,
            message = summary
        };
    }

    private static string UpsertIniKey(string text, string section, string key, string value)
    {
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        string secHeader = $"[{section}]";
        int secStart = -1;
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();

        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Trim().Equals(secHeader, StringComparison.OrdinalIgnoreCase))
            {
                secStart = i;
                break;
            }
        }

        if (secStart < 0)
        {
            while (lines.Count > 0 && string.IsNullOrEmpty(lines[^1]))
                lines.RemoveAt(lines.Count - 1);
            if (lines.Count > 0)
                lines.Add("");
            lines.Add(secHeader);
            lines.Add($"{key}={value}");
            lines.Add("");
            return string.Join(nl, lines);
        }

        int secEnd = lines.Count;
        for (int i = secStart + 1; i < lines.Count; i++)
        {
            string t = lines[i].Trim();
            if (t.StartsWith("[") && t.EndsWith("]"))
            {
                secEnd = i;
                break;
            }
        }

        for (int i = secStart + 1; i < secEnd; i++)
        {
            string t = lines[i].TrimStart();
            if (t.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(t, $@"^{Regex.Escape(key)}\s*=", RegexOptions.IgnoreCase))
            {
                lines[i] = $"{key}={value}";
                return string.Join(nl, lines);
            }
        }

        // Insert right before trailing blank lines of the section
        int insertAt = secEnd;
        while (insertAt > secStart + 1 && string.IsNullOrWhiteSpace(lines[insertAt - 1]))
            insertAt--;
        lines.Insert(insertAt, $"{key}={value}");
        return string.Join(nl, lines);
    }

    // =========================================================================
    // 3. CO-OP SAVE VAULT (PRE-LAUNCH VERSIONED SNAPSHOTS FOR CO-OP & SOLO)
    // =========================================================================
    private sealed record VaultTarget(string Key, string Name, string SavePath, string Notes);

    private static List<VaultTarget> GetVaultTargets()
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return new List<VaultTarget>
        {
            new("dsr", "DARK SOULS: REMASTERED", Path.Combine(docs, @"NBGI\DARK SOULS REMASTERED"), "Protects .co2 Seamless Co-op & .sl2 Solo saves"),
            new("hollow-knight", "Hollow Knight", Path.Combine(user, @"AppData\LocalLow\Team Cherry\Hollow Knight"), "Protects Solo & Powback Couch Co-op slots"),
            new("silksong", "Hollow Knight: Silksong", Path.Combine(user, @"AppData\LocalLow\Team Cherry\Hollow Knight Silksong"), "Protects Solo & Legacy of the Abyss co-op saves"),
            new("celeste", "Celeste", PcProfileManager.Current.ResolveGameSubPath(@"Celeste\Saves"), "Protects Solo & Everest LocalCoop saves"),
            new("hades2", "Hades II", Path.Combine(user, @"Saved Games\Hades II"), "Protects Solo & Normalnij Co-op saves"),
            new("dead-cells", "Dead Cells", PcProfileManager.Current.ResolveGameSubPath(@"Dead Cells\save"), "Protects Solo & DeadCellsLocalCoop runs"),
            new("sonic-adventure-2", "Sonic Adventure 2", PcProfileManager.Current.ResolveGameSubPath(@"Sonic Adventure 2 - Battle\Sonic Adventure 2 - Battle\resource\gd_PC\SAVEDATA"), "Protects SA2 2P Co-op Stage Select saves"),
            new("sonic-mania", "Sonic Mania", PcProfileManager.Current.ResolveGameSubPath(@"SonicMania\RSDKv5_Decomp"), "Protects RSDKv5U Competition Plus saves")
        };
    }

    public object GetVaultStatus()
    {
        Directory.CreateDirectory(VaultRootDir);
        var targets = GetVaultTargets();
        var items = new List<object>();

        foreach (var t in targets)
        {
            bool exists = Directory.Exists(t.SavePath);
            string gameVault = Path.Combine(VaultRootDir, t.Key);
            var backups = new List<object>();
            if (Directory.Exists(gameVault))
            {
                foreach (var z in Directory.EnumerateFiles(gameVault, "*.zip").OrderByDescending(File.GetLastWriteTimeUtc).Take(12))
                {
                    var fi = new FileInfo(z);
                    backups.Add(new
                    {
                        id = fi.Name,
                        createdAt = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                        sizeKb = Math.Round(fi.Length / 1024.0, 1)
                    });
                }
            }
            items.Add(new
            {
                key = t.Key,
                name = t.Name,
                savePath = t.SavePath,
                saveExists = exists,
                notes = t.Notes,
                backupCount = backups.Count,
                latestBackup = backups.FirstOrDefault(),
                backups
            });
        }

        return new { ok = true, vaultRoot = VaultRootDir, targets = items };
    }

    public object BackupGameSaves(string gameKey, string label = "manual")
    {
        var target = GetVaultTargets().FirstOrDefault(t =>
            t.Key.Equals(gameKey, StringComparison.OrdinalIgnoreCase) ||
            t.Name.Contains(gameKey, StringComparison.OrdinalIgnoreCase));
        if (target == null)
            return new { ok = false, message = $"Unknown Co-Op Save Vault target: {gameKey}" };
        if (!Directory.Exists(target.SavePath))
            return new { ok = false, message = $"Save folder not found yet for {target.Name}: {target.SavePath}" };

        try
        {
            string gameVault = Path.Combine(VaultRootDir, target.Key);
            Directory.CreateDirectory(gameVault);
            string cleanLabel = Regex.Replace(label, @"[^a-zA-Z0-9_-]", "");
            if (string.IsNullOrWhiteSpace(cleanLabel)) cleanLabel = "snap";
            string zipName = $"{DateTime.Now:yyyyMMdd_HHmmss}_{cleanLabel}.zip";
            string zipPath = Path.Combine(gameVault, zipName);

            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var f in Directory.EnumerateFiles(target.SavePath, "*", SearchOption.AllDirectories))
                {
                    string fn = Path.GetFileName(f);
                    if (fn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                        fn.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                        fn.EndsWith(".rsdk", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (new FileInfo(f).Length > 25 * 1024 * 1024) continue;
                    string rel = Path.GetRelativePath(target.SavePath, f);
                    zip.CreateEntryFromFile(f, rel, CompressionLevel.Fastest);
                }
            }

            // Keep last 15 snapshots per game
            foreach (var old in Directory.EnumerateFiles(gameVault, "*.zip").OrderByDescending(File.GetLastWriteTimeUtc).Skip(15))
            {
                try { File.Delete(old); } catch { }
            }

            _runner.Log("Save Vault", $"Backed up {target.Name} saves -> {zipName}");
            return new { ok = true, key = target.Key, backupId = zipName, message = $"Backed up {target.Name} saves ({zipName})." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Backup failed for {target.Name}: {ex.Message}" };
        }
    }

    public void AutoBackupBeforeCoopLaunch(string? gameNameOrModId, string label = "pre-coop")
    {
        if (string.IsNullOrWhiteSpace(gameNameOrModId)) return;
        string q = gameNameOrModId.ToLowerInvariant();
        string? key = q.Contains("dark souls") || q == "dsr" ? "dsr"
            : q.Contains("silksong") ? "silksong"
            : q.Contains("hollow") ? "hollow-knight"
            : q.Contains("celeste") ? "celeste"
            : q.Contains("hades") ? "hades2"
            : q.Contains("dead") ? "dead-cells"
            : q.Contains("adventure") ? "sonic-adventure-2"
            : q.Contains("mania") ? "sonic-mania"
            : null;
        if (key != null) BackupGameSaves(key, label);
    }

    public object RestoreBackup(string gameKey, string backupId)
    {
        var target = GetVaultTargets().FirstOrDefault(t => t.Key.Equals(gameKey, StringComparison.OrdinalIgnoreCase));
        if (target == null) return new { ok = false, message = "Unknown vault target." };
        string safeId = Path.GetFileName(backupId);
        string zipPath = Path.Combine(VaultRootDir, target.Key, safeId);
        if (!File.Exists(zipPath)) return new { ok = false, message = $"Backup not found: {safeId}" };

        try
        {
            // Safety snapshot current state before overwriting!
            if (Directory.Exists(target.SavePath))
                BackupGameSaves(target.Key, "pre-restore");

            Directory.CreateDirectory(target.SavePath);
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string dest = Path.GetFullPath(Path.Combine(target.SavePath, entry.FullName));
                if (!dest.StartsWith(Path.GetFullPath(target.SavePath), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }
            _runner.Log("Save Vault", $"Restored {target.Name} saves from {safeId} (safety backup created first).");
            return new { ok = true, message = $"Restored {target.Name} from {safeId} (previous state safely backed up first)." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Restore failed: {ex.Message}" };
        }
    }

    public object BackupAllVaultTargets()
    {
        int okCount = 0;
        foreach (var t in GetVaultTargets())
        {
            if (!Directory.Exists(t.SavePath)) continue;
            var res = BackupGameSaves(t.Key, "bulk");
            if (JsonSerializer.Serialize(res).Contains("\"ok\":true")) okCount++;
        }
        return new { ok = true, count = okCount, message = $"Backed up {okCount} co-op game save folders into Co-Op Save Vault." };
    }

    // =========================================================================
    // 4. IN-APP CO-OP & HDR MOD UPDATER (GITHUB / RENODX RELEASE CHECKER + BACKUP)
    // =========================================================================
    private sealed record TrackedCoopMod(string Id, string Game, string ModName, string CurrentVersion, string Repo, string ReleaseUrl);

    private static readonly List<TrackedCoopMod> TrackedCoopMods = new()
    {
        new("coop-hk", "Hollow Knight", "Powback Couch Co-Op (Unity 6)", "v0.9.0", "Powback/HollowKnight-couch-coop", "https://github.com/Powback/HollowKnight-couch-coop/releases"),
        new("coop-celeste", "Celeste", "CelesteNet Online & Co-Op", "v2.4.1-server", "0x0ade/CelesteNet", "https://github.com/0x0ade/CelesteNet/releases"),
        new("coop-hades2", "Hades II", "Hades2 Co-Op Project", "v0.1.6", "Hades2-coop-project/hades2-coop", "https://github.com/Hades2-coop-project/hades2-coop/releases"),
        new("coop-deadcells", "Dead Cells", "DeadCellsLocalCoop (DCCM)", "v0.8.0", "Osman-Mujic/DeadCellsLocalCoop", "https://github.com/Osman-Mujic/DeadCellsLocalCoop/releases"),
        new("coop-sonicmania", "Sonic Mania", "RSDKv5U Decompilation", "v1.1.1", "RSDKModding/RSDKv5-Decompilation", "https://github.com/RSDKModding/RSDKv5-Decompilation/releases")
    };

    private static readonly string ModUpdatesCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "coop-mod-updates-cache.json");
    private static readonly string CoopModStampedVersionsPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "coop-mod-versions.json");
    private object? _cachedModUpdates;
    private DateTime _lastModUpdatesUtc = DateTime.MinValue;

    public void InvalidateModUpdatesCache()
    {
        _cachedModUpdates = null;
        _lastModUpdatesUtc = DateTime.MinValue;
    }

    private static Dictionary<string, string> LoadStampedCoopModVersions()
    {
        try
        {
            if (File.Exists(CoopModStampedVersionsPath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CoopModStampedVersionsPath));
                if (d != null) return new Dictionary<string, string>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public object StampCoopModInstalledVersion(string modId, string version)
    {
        if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(version))
            return new { ok = false, message = "Missing modId or version." };
        var map = LoadStampedCoopModVersions();
        map[modId.Trim()] = version.Trim();
        Directory.CreateDirectory(Path.GetDirectoryName(CoopModStampedVersionsPath)!);
        AtomicJsonStore.WriteJson(CoopModStampedVersionsPath, map);
        InvalidateModUpdatesCache();
        return new { ok = true, modId, version, message = $"Marked {modId} as updated to {version}." };
    }

    public async Task<object> CheckModUpdatesAsync(bool forceRefresh = false)
    {
        if (!forceRefresh && _cachedModUpdates != null && (DateTime.UtcNow - _lastModUpdatesUtc).TotalMinutes < 30)
            return _cachedModUpdates;
        var stampedCoop = LoadStampedCoopModVersions();
        var coopTasks = TrackedCoopMods.Select(async m =>
        {
            string localCurrent = stampedCoop.TryGetValue(m.Id, out var sv) && !string.IsNullOrWhiteSpace(sv) ? sv : m.CurrentVersion;
            string latest = localCurrent;
            string status = "Up to date";
            string published = "";
            bool hasUpdate = false;
            try
            {
                using var cts = new CancellationTokenSource(4500);
                JsonNode? node = null;
                string? relBody = await GitHubReleasesClient.GetJsonWithEtagAsync($"https://api.github.com/repos/{m.Repo}/releases/latest", ct: cts.Token);
                if (!string.IsNullOrWhiteSpace(relBody))
                {
                    node = JsonNode.Parse(relBody);
                }
                else
                {
                    string? listBody = await GitHubReleasesClient.GetJsonWithEtagAsync($"https://api.github.com/repos/{m.Repo}/releases?per_page=1", ct: cts.Token);
                    if (!string.IsNullOrWhiteSpace(listBody) && JsonNode.Parse(listBody) is JsonArray arr && arr.Count > 0)
                        node = arr[0];
                }
                if (node != null)
                {
                    latest = node?["tag_name"]?.GetValue<string>() ?? localCurrent;
                    published = (node?["published_at"]?.GetValue<string>() ?? "");
                    if (published.Length >= 10) published = published[..10];
                    hasUpdate = !NormalizeVer(latest).Equals(NormalizeVer(localCurrent), StringComparison.OrdinalIgnoreCase);
                    status = hasUpdate ? "Update available" : "Up to date";
                }
                else status = "Manual / Checked";
            }
            catch { status = "Offline / Rate-limited"; }

            return (object)new
            {
                id = m.Id,
                kind = "coop",
                game = m.Game,
                modName = m.ModName,
                currentVersion = localCurrent,
                latestVersion = latest,
                published,
                hasUpdate,
                status,
                releaseUrl = m.ReleaseUrl
            };
        });
        var coopResults = (await Task.WhenAll(coopTasks)).ToList();

        // Check sample of RenoDX snapshot addons via HTTP HEAD Content-Length / Last-Modified against local file!
        var hdrResults = new List<object>();
        var hdrEntries = ReadHdrInstalls()
            .Where(o => (o["installed"]?.GetValue<bool>() ?? false)
                     && !string.IsNullOrWhiteSpace(o["source_url"]?.GetValue<string>())
                     && (o["source_url"]!.GetValue<string>().EndsWith(".addon64", StringComparison.OrdinalIgnoreCase)
                      || o["source_url"]!.GetValue<string>().EndsWith(".addon32", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        // Check ALL unique RenoDX snapshot addon URLs with bounded concurrency so every installed game is covered
        var uniqueUrls = hdrEntries
            .GroupBy(o => o["source_url"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase)
            .ToList();

        using var sem = new SemaphoreSlim(10, 10);
        var headTasks = uniqueUrls.Select(async grp =>
        {
            await sem.WaitAsync();
            try
            {
                string url = grp.Key;
                long remoteSize = -1;
                string remoteModified = "";
                try
                {
                    using var cts = new CancellationTokenSource(5000);
                    using var req = new HttpRequestMessage(HttpMethod.Head, url);
                    using var resp = await Http.SendAsync(req, cts.Token);
                    if (resp.IsSuccessStatusCode)
                    {
                        remoteSize = resp.Content.Headers.ContentLength ?? -1;
                        if (resp.Content.Headers.LastModified.HasValue)
                            remoteModified = resp.Content.Headers.LastModified.Value.LocalDateTime.ToString("yyyy-MM-dd");
                    }
                }
                catch { }
                return (url, remoteSize, remoteModified, items: grp.ToList());
            }
            finally { sem.Release(); }
        });

        var headDone = await Task.WhenAll(headTasks);
        var hdrRows = new List<(bool HasUpdate, string Game, object Payload)>();
        foreach (var (url, remoteSize, remoteModified, items) in headDone)
        {
            foreach (var o in items)
            {
                string game = o["game"]?.GetValue<string>() ?? "";
                string dir = o["exe_dir"]?.GetValue<string>() ?? "";
                string fileName = Path.GetFileName(new Uri(url).LocalPath);
                string localPath = Path.Combine(dir, fileName);
                long localSize = File.Exists(localPath) ? new FileInfo(localPath).Length : 0;
                bool hasUpdate = remoteSize > 0 && localSize > 0 && remoteSize != localSize;

                hdrRows.Add((hasUpdate, game, new
                {
                    id = "hdr:" + game,
                    kind = "hdr",
                    game,
                    modName = fileName,
                    localPath,
                    sourceUrl = url,
                    localSizeKb = Math.Round(localSize / 1024.0, 1),
                    remoteSizeKb = remoteSize > 0 ? Math.Round(remoteSize / 1024.0, 1) : 0,
                    remoteModified,
                    hasUpdate,
                    status = remoteSize <= 0 ? "Unreachable" : (hasUpdate ? "Newer build available" : "Up to date")
                }));
            }
        }

        var report = new
        {
            ok = true,
            checkedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            coopMods = coopResults,
            hdrAddons = hdrRows.OrderByDescending(x => x.HasUpdate).ThenBy(x => x.Game, StringComparer.OrdinalIgnoreCase).Select(x => x.Payload).ToList()
        };
        _cachedModUpdates = report;
        _lastModUpdatesUtc = DateTime.UtcNow;
        try { AtomicJsonStore.WriteJson(ModUpdatesCachePath, report); } catch { }
        return report;
    }

    public async Task<object> ApplyAllHdrAddonUpdatesDeduplicatedAsync()
    {
        var checkNode = JsonSerializer.SerializeToNode(await CheckModUpdatesAsync());
        var pending = checkNode?["hdrAddons"]?.AsArray()?.OfType<JsonObject>()
            .Where(a => a["hasUpdate"]?.GetValue<bool>() == true)
            .Select(a => new
            {
                Game = a["game"]?.ToString() ?? "Game",
                LocalPath = a["localPath"]?.ToString() ?? "",
                SourceUrl = a["sourceUrl"]?.ToString() ?? ""
            })
            .Where(a => !string.IsNullOrEmpty(a.LocalPath) && !string.IsNullOrEmpty(a.SourceUrl) && File.Exists(a.LocalPath)
                     && (a.LocalPath.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase) || a.LocalPath.EndsWith(".addon32", StringComparison.OrdinalIgnoreCase)))
            .ToList() ?? new();

        if (pending.Count == 0)
            return new { ok = true, uniqueShadersDownloaded = 0, gamesUpdated = 0, skippedRunning = Array.Empty<string>(), message = "All installed RenoDX HDR shaders are already up to date!" };

        // Snapshot running process paths so we never touch an open game's folder
        var runningExeDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                string? fn = p.MainModule?.FileName;
                if (!string.IsNullOrEmpty(fn))
                {
                    string? d = Path.GetDirectoryName(fn);
                    if (!string.IsNullOrEmpty(d)) runningExeDirs.Add(d.TrimEnd('\\', '/'));
                }
            }
            catch { }
            finally { try { p.Dispose(); } catch { } }
        }

        var groups = pending.GroupBy(x => x.SourceUrl, StringComparer.OrdinalIgnoreCase).ToList();
        int uniqueDownloaded = 0;
        int gamesUpdated = 0;
        var skippedGames = new List<string>();
        var errors = new List<string>();

        foreach (var grp in groups)
        {
            string url = grp.Key;
            byte[] bytes;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                bytes = await Http.GetByteArrayAsync(url, cts.Token);
                // Verify valid PE/ReShade addon header ('MZ') and minimum 10 KB payload
                if (bytes.Length < 10_000 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
                {
                    errors.Add($"{Path.GetFileName(new Uri(url).LocalPath)} (invalid payload)");
                    continue;
                }
                uniqueDownloaded++;
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(new Uri(url).LocalPath)} ({ex.Message})");
                continue;
            }

            foreach (var target in grp)
            {
                string dir = (Path.GetDirectoryName(target.LocalPath) ?? "").TrimEnd('\\', '/');
                if (runningExeDirs.Contains(dir))
                {
                    skippedGames.Add(target.Game);
                    continue;
                }
                try
                {
                    File.Copy(target.LocalPath, target.LocalPath + ".bak", overwrite: true);
                    await File.WriteAllBytesAsync(target.LocalPath, bytes);
                    gamesUpdated++;
                }
                catch
                {
                    skippedGames.Add(target.Game);
                }
            }
        }

        string skipNote = skippedGames.Count > 0 ? $" (skipped {skippedGames.Count} locked/running)" : "";
        string errNote = errors.Count > 0 ? $" [{errors.Count} URL error(s)]" : "";
        string msg = $"Downloaded {uniqueDownloaded} unique upstream RenoDX shader(s) once and updated {gamesUpdated} game folder(s) (with .bak backups){skipNote}{errNote}!";
        InvalidateModUpdatesCache();
        _runner.Log("Mod Updater", msg);
        return new
        {
            ok = errors.Count == 0 || gamesUpdated > 0,
            uniqueShadersDownloaded = uniqueDownloaded,
            gamesUpdated,
            skippedRunning = skippedGames,
            errors,
            message = msg
        };
    }

    public async Task<object> ApplyHdrAddonUpdateAsync(string localPath, string sourceUrl)
    {
        if (string.IsNullOrWhiteSpace(localPath) || string.IsNullOrWhiteSpace(sourceUrl))
            return new { ok = false, message = "Missing localPath or sourceUrl." };
        if (!File.Exists(localPath))
            return new { ok = false, message = $"Target file not found: {localPath}" };
        if (!localPath.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase) && !localPath.EndsWith(".addon32", StringComparison.OrdinalIgnoreCase))
            return new { ok = false, message = "Only .addon64 / .addon32 RenoDX updates can be auto-applied." };

        try
        {
            string bak = localPath + ".bak";
            File.Copy(localPath, bak, overwrite: true);
            byte[] bytes = await Http.GetByteArrayAsync(sourceUrl);
            if (bytes.Length < 10_000)
                return new { ok = false, message = "Downloaded payload too small; aborted & kept original." };
            await File.WriteAllBytesAsync(localPath, bytes);
            InvalidateModUpdatesCache();
            _runner.Log("Mod Updater", $"Updated {Path.GetFileName(localPath)} ({bytes.Length / 1024} KB). Backup saved as .bak.");
            return new { ok = true, sizeKb = Math.Round(bytes.Length / 1024.0, 1), message = $"Updated {Path.GetFileName(localPath)} (backup kept as .bak)." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Update failed: {ex.Message}" };
        }
    }

    public object RestoreHdrAddonBackups(string? singleLocalPath = null)
    {
        var restored = new List<string>();
        try
        {
            if (!string.IsNullOrWhiteSpace(singleLocalPath))
            {
                string p = singleLocalPath.Trim();
                string bak = p.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? p : p + ".bak";
                string dst = bak[..^4];
                if (!File.Exists(bak))
                    return new { ok = false, message = $"No .bak backup found for {Path.GetFileName(dst)}." };
                File.Copy(bak, dst, overwrite: true);
                InvalidateModUpdatesCache();
                restored.Add(Path.GetFileName(dst));
                _runner.Log("Mod Updater", $"Restored {Path.GetFileName(dst)} from .bak backup.");
                return new { ok = true, restoredCount = 1, restored, message = $"Restored {Path.GetFileName(dst)} from backup!" };
            }

            foreach (var o in ReadHdrInstalls())
            {
                string dir = o["exe_dir"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                foreach (var bak in Directory.EnumerateFiles(dir, "*.addon*.bak", SearchOption.TopDirectoryOnly))
                {
                    string dst = bak[..^4];
                    try
                    {
                        File.Copy(bak, dst, overwrite: true);
                        restored.Add(Path.GetFileName(dst));
                    }
                    catch { }
                }
            }
            string msg = restored.Count > 0
                ? $"Restored {restored.Count} RenoDX/Luma HDR addon(s) from .bak backups!"
                : "No .addon64.bak / .addon32.bak backups found to restore.";
            _runner.Log("Mod Updater", msg);
            return new { ok = true, restoredCount = restored.Count, restored, message = msg };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Restore failed: {ex.Message}" };
        }
    }

    private static string NormalizeVer(string v) => Regex.Replace(v.ToLowerInvariant(), @"^v", "").Trim();

    // =========================================================================
    // 5. CLOUD SINGLE-INSTANCE CO-OP MOD BADGES (FOR UNINSTALLED LIBRARY GAMES)
    // =========================================================================
    private static readonly (string Match, CloudCoopModHint Hint)[] CloudCoopCatalogue =
    {
        ("Halo: The Master Chief Collection", new("AlphaRing Split-Screen (Archived / Stable + Nucleus Handler)", "2–4P Single-Instance", "https://github.com/WinterSquire/AlphaRing", "True 1-process split-screen campaign & firefight (archived stable release; Nucleus Co-Op MCC handler also supported)")),
        ("Risk of Rain 2", new("XSplitScreen (BepInEx)", "2–4P Single-Instance", "https://thunderstore.io/package/dodad/XSplitScreen/", "Native-style 1-process split-screen on one PC with 2 controllers")),
        ("Enter the Gungeon", new("Co-op Anyone / Cultist Mod", "2P Built-In + Mod", "https://modworkshop.net/", "Unlock any gungeoneer for P2 in true single-instance couch co-op")),
        ("Grand Theft Auto: San Andreas", new("2-Player Co-Op Free Roam Mod", "2P Single-Instance", "https://www.mixmods.com.br/", "Restores & expands true 1-process 2P couch co-op across the whole map")),
        ("Skyrim Special Edition", new("ALYSLC Local Co-op (Steam Build)", "2–4P Single-Instance", "https://www.nexusmods.com/skyrimspecialedition/mods/101869", "Single-instance couch co-op (requires Steam 1.5.97/1.6.1170 binary)")),
        ("Dragon's Dogma: Dark Arisen", new("Dark Coop (Steam Build)", "2P Single-Instance", "https://www.nexusmods.com/dragonsdogma/mods/1177", "P2 controls Main Pawn in split-screen (requires Steam app 367500 binary)")),
        ("Elden Ring", new("Seamless Co-op (Yui)", "2P Dual-Instance / LAN", "https://www.nexusmods.com/eldenring/mods/510", "Full shared progression, Torrent, and zero fog walls")),
        ("Sekiro", new("Sekiro Online / Seamless", "2P Co-op Mod", "https://www.nexusmods.com/sekiro/mods/577", "Co-op PvE boss runs with custom matchmaking")),
        ("Stardew Valley", new("Native Split-Screen", "2–4P Native Built-In", "https://stardewvalleywiki.com/Multiplayer", "Zero-mod 1-process couch split-screen right out of the box")),
        ("It Takes Two", new("Native Split-Screen", "2P Native Built-In", "https://store.steampowered.com/app/1426210", "Masterpiece husband & wife couch co-op — native split-screen")),
        ("A Way Out", new("Native Split-Screen", "2P Native Built-In", "https://store.steampowered.com/app/1222700", "Cinematic 2-player couch split-screen prison break")),
        ("Portal 2", new("Native Split-Screen", "2P Native Built-In", "https://store.steampowered.com/app/620", "Built-in 2P controller split-screen campaign & workshop maps")),
        ("Baldur's Gate 3", new("Native Dynamic Split-Screen", "2P Native Built-In", "https://store.steampowered.com/app/1086940", "Seamless single-screen to split-screen 2P RPG campaign")),
        ("Divinity: Original Sin 2", new("Native Dynamic Split-Screen", "2P Native Built-In", "https://store.steampowered.com/app/435150", "Full 2P couch co-op campaign with dynamic split-screen")),
        ("Outward", new("Native Split-Screen", "2P Native Built-In", "https://store.steampowered.com/app/794260", "Built-in 2P survival RPG split-screen")),
        ("Cuphead", new("Native 2P Couch Co-Op", "2P Single-Screen", "https://store.steampowered.com/app/268910", "Instant 1-process 2P boss rush on one screen")),
        ("Cult of the Lamb", new("Native 2P Couch Co-Op", "2P Single-Screen", "https://store.steampowered.com/app/1313140", "Unholy Alliance update adds full 2P local co-op")),
        ("Overcooked! 2", new("Native 2–4P Couch Co-Op", "2–4P Single-Screen", "https://store.steampowered.com/app/728880", "Chaotic kitchen co-op built for 2 controllers")),
        ("Streets of Rage 4", new("Native 2–4P Couch Co-Op", "2–4P Single-Screen", "https://store.steampowered.com/app/985890", "Crisp 4K OLED 2P beat-'em-up")),
        ("The Binding of Isaac", new("Native True Co-Op (Repentance)", "2–4P Single-Screen", "https://store.steampowered.com/app/250900", "Full 2P simultaneous runs on one screen")),
        ("Terraria", new("Nucleus / TModLoader Split", "2P Co-Op", "https://store.steampowered.com/app/105600", "Lightweight 2D sandbox — effortless dual-OLED co-op")),
        ("Left 4 Dead 2", new("Built-in Split-Screen (ss_map)", "2P Single-Instance", "https://store.steampowered.com/app/550", "True 1-process 2P split-screen via console cfg"))
    };

    public CloudCoopModHint? MatchCloudCoopMod(string? gameName)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return null;
        foreach (var (match, hint) in CloudCoopCatalogue)
        {
            if (gameName.Contains(match, StringComparison.OrdinalIgnoreCase))
                return hint;
        }
        return null;
    }
}
