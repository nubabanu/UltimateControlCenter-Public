using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace UltimateControlCenter.Services;

#region Models

public sealed class GameUpdateCustomOverride
{
    public string GameId { get; set; } = "";
    public string? CustomInstalledVersion { get; set; }
    public string? GitHubRepo { get; set; }        // e.g. "HarbourMasters/Shipwright"
    public string? CustomFeedOrPageUrl { get; set; }
    public string? PinnedSteamAppId { get; set; }
    public string? PinnedGogProductId { get; set; }
    public bool IgnoreUpdates { get; set; }
}

public sealed class GameUpdateHistoryRecord
{
    public string Id { get; set; } = "upd_" + Guid.NewGuid().ToString("N")[..10];
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string PreviousVersion { get; set; } = "";
    public string NewVersion { get; set; } = "";
    public string SourceLabel { get; set; } = "";
    public string ShieldBackupDir { get; set; } = "";
    public int FilesUpdated { get; set; }
    public int ProtectedModsRestored { get; set; }
    public int ProtectedUpscalersPreserved { get; set; }
    public int ProtectedConfigsPreserved { get; set; }
    public int ProtectedSavesPreserved { get; set; }
    public string ShieldSummaryNote { get; set; } = "";
    public string UpdatedAtIso { get; set; } = "";
    public bool CanRollback { get; set; }
}

public sealed class ShieldedUpscalerEntry
{
    public string RelPath { get; set; } = "";
    public string PreVersion { get; set; } = "";
    public int[] PreTuple { get; set; } = Array.Empty<int>();
}

public sealed class GameUpdateAutomationConfig
{
    public bool AutoWatchDropFolder { get; set; } = false;
    public string DropFolderPath { get; set; } = "";
    public bool IdleAutoScanEnabled { get; set; } = false;
    public bool IdleAutoPatchDeltasEnabled { get; set; } = false;
    public int IdleScanIntervalHours { get; set; } = 6;
    public double MaxAutoPatchSizeGb { get; set; } = 12.0; // 0 = unlimited (include full builds)
    public string LastAutoScanIso { get; set; } = "";
    public string LastDropAppliedNote { get; set; } = "";
}

public sealed class GameUpdatesLedgerStore
{
    public Dictionary<string, string> StampedVersions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, GameUpdateCustomOverride> CustomOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<GameUpdateHistoryRecord> History { get; set; } = new();
    public GameUpdateAutomationConfig Automation { get; set; } = new();
}

public sealed class ResolvedUpstreamIdEntry
{
    public string? SteamAppId { get; set; }
    public string? GogProductId { get; set; }
    public string ResolvedAtIso { get; set; } = "";
}

public sealed class UpstreamUpdateCandidate
{
    public string SourceName { get; set; } = "";
    public string Kind { get; set; } = "hydra"; // gog-official | legendary-epic | steam-official | github-release | hydra-patch | hydra-full | custom-json
    public string ReleaseTitle { get; set; } = "";
    public string DetectedVersion { get; set; } = "";
    public string PublishedDate { get; set; } = "";
    public string FileSize { get; set; } = "";
    public bool IsPatchOnly { get; set; }
    public bool SupportsSmartDelta { get; set; }
    public string SmartDeltaMode { get; set; } = ""; // "" | "zip-range" | "torrent-seed"
    public bool IsNewerThanLocal { get; set; }
    public string NewerReason { get; set; } = "";
    public string? Password { get; set; }
    public List<UpstreamLinkOption> Links { get; set; } = new();
}

public sealed class UpstreamLinkOption
{
    public string Uri { get; set; } = "";
    public string Label { get; set; } = "";
    public bool IsMagnet { get; set; }
    public bool IsDirectInApp { get; set; }
    public bool DebridCached { get; set; }
}

public sealed class CachedUpstreamCheckResult
{
    public string GameId { get; set; } = "";
    public string CheckedAtIso { get; set; } = "";
    public bool UpdateAvailable { get; set; }
    public string UpdateConfidence { get; set; } = "up-to-date"; // update-ready | patch-announced | up-to-date | unknown
    public string LatestVersion { get; set; } = "";
    public string LatestDate { get; set; } = "";
    public string LatestSource { get; set; } = "";
    public string SummaryNote { get; set; } = "";
    public string? OfficialPatchTitle { get; set; }
    public string? OfficialPatchDate { get; set; }
    public string? OfficialPatchUrl { get; set; }
    public string? ResolvedSteamAppId { get; set; }
    public string? ResolvedGogId { get; set; }
    public string? ResolvedGogBuildId { get; set; }
    public List<UpstreamUpdateCandidate> Candidates { get; set; } = new();
}

public sealed class InPlaceUpgradeJobStatus
{
    public string Id { get; set; } = "upg_" + Guid.NewGuid().ToString("N")[..10];
    public string GameId { get; set; } = "";
    public string GameName { get; set; } = "";
    public string InstallDir { get; set; } = "";
    public string TargetVersion { get; set; } = "";
    public string SourceLabel { get; set; } = "";
    public string Phase { get; set; } = "Queued"; // Queued | Downloading | BackingUpShield | Extracting | AligningAndMerging | RestoringModsAndSaves | ReadyForPatchInstaller | Completed | Error
    public string? LinkedHydraJobId { get; set; }
    public string? PatchInstallerExe { get; set; }
    public double ProgressPct { get; set; }
    public string Detail { get; set; } = "";
    public string? ShieldDir { get; set; }
    public string StartedAt { get; set; } = DateTime.Now.ToString("HH:mm:ss");
    public string? FinishedAt { get; set; }
    public bool IsError { get; set; }
}

#endregion

/// <summary>
/// v8.09 Universal Game &amp; DRM-Free Update Engine:
/// 1) Local Installed-Version &amp; Build-Date Fingerprinter across ALL 481+ installed games (Steam, DRM-Free Standalone folders, GOG Galaxy DB + goggame-*.info, Epic .item + Legendary, Unity globalgamemanagers, Unreal Build.version, PE FileVersionInfo &amp; COFF timestamps).
/// 2) Multi-Feed Upstream Update Scanner (GOG Content-System Public Builds API, Hydra 24-Source Catalog + Custom JSON Feeds, Steam Official Patchnotes API, Legendary Headless Epic Updates &amp; GitHub Releases).
/// 3) 6-Stage Atomic Save &amp; HDR Mod Shield In-Place DRM-Free Patcher with Smart Root-Alignment &amp; 1-Click Rollback.
/// 4) Unified Native Multi-Launcher "Update All Games &amp; Mods" Orchestrator (replaces retired Update-All-Games-Now.ps1).
/// </summary>
public sealed class UniversalGameUpdaterService : IDisposable
{
    private readonly ProcessRunner _runner;
    private readonly TasteDiscoveryAndSpaceService _tasteSpace;
    private readonly GamesCoopAndOverlaysService _gamesCoop;
    private readonly HydraAndSteamService _hydraSteam;
    private readonly HydraParityService _hydraParity;
    private readonly HdrGuardAndModUpdaterService _hdrGuard;
    private readonly PlayniteParityService _playniteParity;
    private readonly GameMetricsOverlayService _overlay;
    private readonly GameOptimizationEngineService _optEngine;
    private readonly CancellationTokenSource _autoCts = new();
    private readonly SemaphoreSlim _dropGate = new(1, 1);
    private DateTime _lastIdleScanUtc = DateTime.MinValue;

    private readonly string _ccDir;
    private readonly string _ledgerPath;
    private readonly string _idCachePath;
    private readonly string _scanCachePath;
    private readonly string _inventoryDiskCachePath;

    private readonly Lock _lock = new();
    private GameUpdatesLedgerStore _ledger = new();
    private Dictionary<string, ResolvedUpstreamIdEntry> _idCache = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, CachedUpstreamCheckResult> _scanCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, InPlaceUpgradeJobStatus> _upgradeJobs = new(StringComparer.OrdinalIgnoreCase);
    private volatile object? _cachedInventoryAll;
    private DateTime _cachedInventoryUtc = DateTime.MinValue;
    private int _inventoryBgRefreshInFlight;

    private static readonly HttpClient Http = CreateHttp();
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private static readonly string[] ProtectedModFiles =
    {
        // Proxy / Wrapper / HDR / OptiScaler / Special K / DXVK / Spatial CAS
        "dxgi.dll", "d3d11.dll", "d3d9.dll", "d3d12.dll", "opengl32.dll", "winmm.dll", "version.dll",
        "dinput8.dll", "xinput1_3.dll", "xinput1_4.dll", "nvngx.dll", "_nvngx.dll",
        "dlssg_to_fsr3_amd_is_better.dll", "fakenvapi.dll", "fakenvapi.ini", "nvapi64.dll", "nvapi64.ini",
        "ReShade.ini", "ReShadePreset.ini", "OptiScaler.ini", "OptiScaler.dll", "OptiScaler.asi",
        "nvngx.ini", "SpecialK.ini", "SpecialK64.dll", "SpecialK32.dll", "dxgi.ini", "default_dxgi.ini",
        "dxvk.conf", "reshade.log", "UltimateCAS-SpatialUpscale.ini",
        // Unity BepInEx / Doorstop & ASI / Single-Instance Co-Op Loaders / DRM-Free Multiplayer & DLC Emulators
        "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "dwmapi.dll", "dsound.dll",
        "msacm32.dll", "msvfw32.dll", "vorbisFile.dll", "bink2w64Hooked.dll",
        "OnlineFix.ini", "OnlineFix64.dll", "OnlineFix.dll", "dlllist.txt",
        "steam_emu.ini", "rune.ini", "tenoke.ini", "codex.ini", "flt.ini", "cream_api.ini",
        "uplay_r1.ini", "uplay_r2.ini", "Custom.dll"
    };

    private static readonly string[] ProtectedModSubDirs =
    {
        "reshade-shaders", "D3D12_OptiScaler", "DlssOverrides",
        @"BepInEx\config", @"BepInEx\plugins", @"BepInEx\patchers", @"BepInEx\core",
        "reframework", "red4ext", @"r6\scripts", @"Data\SKSE"
    };

    private static readonly Regex UpscalerDllNameRx = new(
        @"^(nvngx_dlss[dg]?\.dll|amd_fidelityfx_.*\.dll|ffx_fsr.*\.dll|libxess(_dx11|_fg)?\.dll|libxell\.dll)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex StockEngineAudioAsiRx = new(
        @"^(vaudio_.*|mss.*|mp3|bink.*|miles.*)\.asi(\.disabled)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool IsUserModAsiFile(string filePath)
    {
        string fn = Path.GetFileName(filePath);
        if (!fn.EndsWith(".asi", StringComparison.OrdinalIgnoreCase) && !fn.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase))
            return false;
        return !StockEngineAudioAsiRx.IsMatch(fn);
    }

    private static bool ClearReadOnlyIfPresent(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var attr = File.GetAttributes(path);
            if ((attr & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                return true;
            }
        }
        catch { }
        return false;
    }

    private static readonly HashSet<string> SkipBinaryScanDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Engine", "Redist", "_CommonRedist", "DirectX", "MonoBleedingEdge", "Content", "Paks",
        "Movies", "Soundtrack", "Bonus", "Artbook", "reshade-shaders", "D3D12_OptiScaler",
        "DlssOverrides", "BepInEx", "Saves", "Save", "SaveGames", "Saved", "logs", "shadercache"
    };

    private static List<string> EnumerateCandidateBinaryAndModDirs(string? gameDir)
    {
        var dirs = new List<string>();
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return dirs;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddDir(string d)
        {
            if (Directory.Exists(d) && seen.Add(Path.GetFullPath(d).TrimEnd('\\', '/')))
                dirs.Add(d);
        }

        AddDir(gameDir);
        string[] commonSubs = { @"Binaries\Win64", @"Binaries\WinGDK", @"bin\x64", @"Game\Bin", @"x64", @"Win64", @"x86", @"Ship", @"x64.steam" };
        foreach (string commonSub in commonSubs)
            AddDir(Path.Combine(gameDir, commonSub));

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(gameDir, "*", SearchOption.TopDirectoryOnly))
            {
                string leaf = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(leaf)
                    || leaf.StartsWith("_", StringComparison.Ordinal)
                    || leaf.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase)
                    || leaf.Equals("Engine", StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (string commonSub in commonSubs)
                    AddDir(Path.Combine(sub, commonSub));
            }

            // Dynamic discovery up to depth 3: include any folder containing game .exe or active mod/loader markers
            // (covers custom layouts like Ship\Hades2.exe, Absolum\x64.steam\, Game\x64\, etc.)
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((gameDir, 0));
            while (stack.Count > 0)
            {
                var (cur, depth) = stack.Pop();
                if (depth > 0)
                {
                    bool hasMarker = false;
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(cur, "*.*", SearchOption.TopDirectoryOnly))
                        {
                            string fn = Path.GetFileName(f);
                            string ext = Path.GetExtension(fn);
                            if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                                || ext.Equals(".addon64", StringComparison.OrdinalIgnoreCase)
                                || ext.Equals(".addon32", StringComparison.OrdinalIgnoreCase)
                                || IsUserModAsiFile(fn)
                                || fn.Equals("OptiScaler.ini", StringComparison.OrdinalIgnoreCase)
                                || fn.Equals("ReShade.ini", StringComparison.OrdinalIgnoreCase)
                                || fn.Equals("doorstop_config.ini", StringComparison.OrdinalIgnoreCase)
                                || fn.Equals("default_dxgi.ini", StringComparison.OrdinalIgnoreCase)
                                || fn.Equals("SpecialK.ini", StringComparison.OrdinalIgnoreCase)
                                || fn.Equals("UltimateCAS-SpatialUpscale.ini", StringComparison.OrdinalIgnoreCase)
                                || fn.Equals("dxvk.conf", StringComparison.OrdinalIgnoreCase))
                            {
                                hasMarker = true;
                                break;
                            }
                        }
                    }
                    catch { }
                    if (hasMarker) AddDir(cur);
                }

                if (depth >= 3) continue;
                IEnumerable<string> children;
                try { children = Directory.EnumerateDirectories(cur, "*", SearchOption.TopDirectoryOnly); }
                catch { continue; }
                foreach (var child in children)
                {
                    string leaf = Path.GetFileName(child);
                    if (string.IsNullOrEmpty(leaf)
                        || leaf.StartsWith("_", StringComparison.Ordinal)
                        || leaf.StartsWith(".", StringComparison.Ordinal)
                        || leaf.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)
                        || SkipBinaryScanDirNames.Contains(leaf))
                        continue;
                    stack.Push((child, depth + 1));
                }
            }
        }
        catch { }
        return dirs;
    }

    private static int[] ParsePeVersionTuple(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return Array.Empty<int>();
            var fvi = FileVersionInfo.GetVersionInfo(filePath);
            if (fvi.FileMajorPart > 0 || fvi.FileMinorPart > 0 || fvi.FileBuildPart > 0 || fvi.FilePrivatePart > 0)
                return new[] { fvi.FileMajorPart, fvi.FileMinorPart, fvi.FileBuildPart, fvi.FilePrivatePart };

            string raw = !string.IsNullOrWhiteSpace(fvi.FileVersion) ? fvi.FileVersion : (fvi.ProductVersion ?? "");
            var nums = Regex.Matches(raw, @"\d+")
                .Take(4)
                .Select(m => int.TryParse(m.Value, out int v) ? v : 0)
                .ToArray();
            return nums.Any(x => x > 0) ? nums : Array.Empty<int>();
        }
        catch { return Array.Empty<int>(); }
    }

    private static string FormatPeVersionTuple(int[] tuple, string? fallback = null)
        => tuple.Length > 0 ? string.Join(".", tuple) : (string.IsNullOrWhiteSpace(fallback) ? "custom" : fallback!);

    private static int ComparePeVersionArrays(int[] a, int[] b)
    {
        int len = Math.Max(a.Length, b.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < a.Length ? a[i] : 0;
            int vb = i < b.Length ? b[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }

    private static IEnumerable<string> EnumerateUpscalerDllFiles(string installDir)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((installDir, 0));
        while (stack.Count > 0)
        {
            var (cur, depth) = stack.Pop();
            IEnumerable<string> files = Array.Empty<string>();
            try { files = Directory.EnumerateFiles(cur, "*.dll", SearchOption.TopDirectoryOnly); } catch { }
            foreach (var f in files)
            {
                if (UpscalerDllNameRx.IsMatch(Path.GetFileName(f)) && seen.Add(Path.GetFullPath(f)))
                    yield return f;
            }
            if (depth >= 8) continue;
            IEnumerable<string> subs = Array.Empty<string>();
            try { subs = Directory.EnumerateDirectories(cur, "*", SearchOption.TopDirectoryOnly); } catch { }
            foreach (var s in subs)
            {
                string leaf = Path.GetFileName(s);
                if (string.IsNullOrEmpty(leaf)
                    || leaf.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase)
                    || leaf.StartsWith("_", StringComparison.Ordinal))
                    continue;
                stack.Push((s, depth + 1));
            }
        }
    }

    private static List<string> EnumerateInFolderTunedConfigFiles(string installDir)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir)) return results;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddIfReasonable(string p, long maxBytes = 2L * 1024 * 1024)
        {
            try
            {
                if (!File.Exists(p)) return;
                var fi = new FileInfo(p);
                if (fi.Length > maxBytes) return;
                if (seen.Add(fi.FullName)) results.Add(fi.FullName);
            }
            catch { }
        }

        // 1. Root RE Engine / Capcom / CryEngine / idTech / Stalker user configs
        foreach (string rootCfg in new[] { "config.ini", "local_config.ini", "user.cfg", "autoexec.cfg" })
            AddIfReasonable(Path.Combine(installDir, rootCfg));

        // 2. Co-Op & Mod Manager toggle configs (Everest Celeste, SA2, Sonic Mania)
        foreach (string modCfg in new[] { @"Mods\blacklist.txt", @"Mods\modconfig.ini", @"mods\SA2ModLoader.ini", @"mods\mod.cfg" })
            AddIfReasonable(Path.Combine(installDir, modCfg));

        // 3. Source Engine <mod>\cfg\autoexec.cfg & userconfig.cfg + Unreal portable **\Saved\Config\**\*.ini
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(installDir, "*", SearchOption.TopDirectoryOnly))
            {
                string leaf = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(leaf) || leaf.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith("_", StringComparison.Ordinal))
                    continue;
                AddIfReasonable(Path.Combine(sub, @"cfg\autoexec.cfg"));
                AddIfReasonable(Path.Combine(sub, @"cfg\userconfig.cfg"));
            }

            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((installDir, 0));
            while (stack.Count > 0)
            {
                var (cur, depth) = stack.Pop();
                string relCur = Path.GetRelativePath(installDir, cur);
                if ((relCur.Contains(@"Saved\Config", StringComparison.OrdinalIgnoreCase) || relCur.Contains("Saved/Config", StringComparison.OrdinalIgnoreCase))
                    && !relCur.Contains("CrashReportClient", StringComparison.OrdinalIgnoreCase)
                    && !relCur.Contains("CleanSourceConfigs", StringComparison.OrdinalIgnoreCase))
                {
                    IEnumerable<string> inis = Array.Empty<string>();
                    try { inis = Directory.EnumerateFiles(cur, "*.ini", SearchOption.TopDirectoryOnly); } catch { }
                    foreach (var ini in inis)
                    {
                        string fn = Path.GetFileName(ini);
                        if (fn.Equals("Engine.ini", StringComparison.OrdinalIgnoreCase)
                            || fn.Equals("GameUserSettings.ini", StringComparison.OrdinalIgnoreCase)
                            || fn.Equals("Input.ini", StringComparison.OrdinalIgnoreCase)
                            || fn.Equals("Scalability.ini", StringComparison.OrdinalIgnoreCase))
                            AddIfReasonable(ini);
                    }
                }
                if (depth >= 5) continue;
                IEnumerable<string> subs = Array.Empty<string>();
                try { subs = Directory.EnumerateDirectories(cur, "*", SearchOption.TopDirectoryOnly); } catch { }
                foreach (var s in subs)
                {
                    string leaf = Path.GetFileName(s);
                    if (string.IsNullOrEmpty(leaf)
                        || leaf.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase)
                        || leaf.StartsWith("_", StringComparison.Ordinal)
                        || leaf.Equals("Paks", StringComparison.OrdinalIgnoreCase)
                        || leaf.Equals("Content", StringComparison.OrdinalIgnoreCase)
                        || leaf.Equals("Movies", StringComparison.OrdinalIgnoreCase)
                        || leaf.EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
                        continue;
                    stack.Push((s, depth + 1));
                }
            }
        }
        catch { }
        return results;
    }

    /// <summary>
    /// Preserves 100% of the user's tuned INI sections and key=value pairs while appending any brand-new
    /// settings keys introduced by a new game patch template that did not exist in the user's INI yet.
    /// </summary>
    public static string MergeUserIniOverPatchTemplate(string patchTemplateText, string userTunedText)
    {
        if (string.IsNullOrWhiteSpace(patchTemplateText)) return userTunedText;
        if (string.IsNullOrWhiteSpace(userTunedText)) return patchTemplateText;

        static Dictionary<string, HashSet<string>> IndexIniKeys(string text)
        {
            var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            string curSec = "";
            map[curSec] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
            {
                string t = rawLine.Trim();
                if (string.IsNullOrEmpty(t) || t.StartsWith(";") || t.StartsWith("#")) continue;
                if (t.StartsWith("[") && t.EndsWith("]"))
                {
                    curSec = t[1..^1].Trim();
                    if (!map.ContainsKey(curSec))
                        map[curSec] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    continue;
                }
                int eq = t.IndexOf('=');
                if (eq > 0)
                {
                    string key = t[..eq].Trim();
                    if (!key.StartsWith("+") && !key.StartsWith("-") && !key.StartsWith("!"))
                        map[curSec].Add(key);
                }
            }
            return map;
        }

        var userKeys = IndexIniKeys(userTunedText);
        var missingBySection = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string pSec = "";
        foreach (var rawLine in patchTemplateText.Replace("\r\n", "\n").Split('\n'))
        {
            string t = rawLine.Trim();
            if (string.IsNullOrEmpty(t) || t.StartsWith(";") || t.StartsWith("#")) continue;
            if (t.StartsWith("[") && t.EndsWith("]"))
            {
                pSec = t[1..^1].Trim();
                continue;
            }
            int eq = t.IndexOf('=');
            if (eq > 0)
            {
                string key = t[..eq].Trim();
                if (key.StartsWith("+") || key.StartsWith("-") || key.StartsWith("!")) continue;
                bool userHas = userKeys.TryGetValue(pSec, out var ks) && ks.Contains(key);
                if (!userHas)
                {
                    if (!missingBySection.TryGetValue(pSec, out var list))
                    {
                        list = new List<string>();
                        missingBySection[pSec] = list;
                    }
                    list.Add(rawLine.Trim());
                    if (!userKeys.ContainsKey(pSec))
                        userKeys[pSec] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    userKeys[pSec].Add(key);
                }
            }
        }

        if (missingBySection.Count == 0) return userTunedText;

        string nl = userTunedText.Contains("\r\n") ? "\r\n" : "\n";
        var outLines = userTunedText.Replace("\r\n", "\n").Split('\n').ToList();
        foreach (var (sec, newKvLines) in missingBySection)
        {
            if (string.IsNullOrEmpty(sec))
            {
                int firstSecIdx = outLines.FindIndex(l => l.Trim().StartsWith("[") && l.Trim().EndsWith("]"));
                int insAt = firstSecIdx >= 0 ? firstSecIdx : outLines.Count;
                outLines.InsertRange(insAt, newKvLines);
                continue;
            }
            string hdr = $"[{sec}]";
            int secIdx = outLines.FindIndex(l => l.Trim().Equals(hdr, StringComparison.OrdinalIgnoreCase));
            if (secIdx < 0)
            {
                if (outLines.Count > 0 && !string.IsNullOrWhiteSpace(outLines[^1])) outLines.Add("");
                outLines.Add(hdr);
                outLines.AddRange(newKvLines);
            }
            else
            {
                int nextSec = outLines.Count;
                for (int i = secIdx + 1; i < outLines.Count; i++)
                {
                    string lt = outLines[i].Trim();
                    if (lt.StartsWith("[") && lt.EndsWith("]")) { nextSec = i; break; }
                }
                int ins = nextSec;
                while (ins > secIdx + 1 && string.IsNullOrWhiteSpace(outLines[ins - 1])) ins--;
                outLines.InsertRange(ins, newKvLines);
            }
        }
        return string.Join(nl, outLines);
    }

    private static readonly string[] ProtectedInFolderSaveDirPatterns =
    {
        "Save", "Saves", "SaveData", "Saved", "SaveGames", "userdata", "Profile", "Profiles",
        "steam_settings", "Goldberg", "UserData"
    };

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(14) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"HydraNeo/5.0.2 (Windows NT 10.0; Win64; x64) {AppVersionInfo.UserAgent}");
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return c;
    }

    public UniversalGameUpdaterService(
        ProcessRunner runner,
        TasteDiscoveryAndSpaceService tasteSpace,
        GamesCoopAndOverlaysService gamesCoop,
        HydraAndSteamService hydraSteam,
        HydraParityService hydraParity,
        HdrGuardAndModUpdaterService hdrGuard,
        PlayniteParityService playniteParity,
        GameMetricsOverlayService overlay,
        GameOptimizationEngineService optEngine)
    {
        _runner = runner;
        _tasteSpace = tasteSpace;
        _gamesCoop = gamesCoop;
        _hydraSteam = hydraSteam;
        _hydraParity = hydraParity;
        _hdrGuard = hdrGuard;
        _playniteParity = playniteParity;
        _overlay = overlay;
        _optEngine = optEngine;

        _ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(_ccDir);
        _ledgerPath = Path.Combine(_ccDir, "game-updates-ledger.json");
        _idCachePath = Path.Combine(_ccDir, "game-update-ids-cache.json");
        _scanCachePath = Path.Combine(_ccDir, "game-updates-scan-cache.json");
        _inventoryDiskCachePath = Path.Combine(_ccDir, "updates-inventory-cache.json");

        LoadStateFromDisk();
        _ = Task.Run(() => BackgroundAutoLoopAsync(_autoCts.Token));
    }

    public void Dispose()
    {
        try { _autoCts.Cancel(); } catch { }
        try { _autoCts.Dispose(); } catch { }
    }

    private void LoadStateFromDisk()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_ledgerPath))
                    _ledger = JsonSerializer.Deserialize<GameUpdatesLedgerStore>(File.ReadAllText(_ledgerPath), JsonOpts) ?? new();
            }
            catch { _ledger = new(); }

            try
            {
                if (File.Exists(_idCachePath))
                    _idCache = JsonSerializer.Deserialize<Dictionary<string, ResolvedUpstreamIdEntry>>(File.ReadAllText(_idCachePath), JsonOpts)
                               ?? new(StringComparer.OrdinalIgnoreCase);
            }
            catch { _idCache = new(StringComparer.OrdinalIgnoreCase); }

            try
            {
                if (File.Exists(_scanCachePath))
                    _scanCache = JsonSerializer.Deserialize<Dictionary<string, CachedUpstreamCheckResult>>(File.ReadAllText(_scanCachePath), JsonOpts)
                                 ?? new(StringComparer.OrdinalIgnoreCase);
            }
            catch { _scanCache = new(StringComparer.OrdinalIgnoreCase); }
        }
    }

    private void SaveLedgerLocked()
    {
        _cachedInventoryAll = null;
        try { File.WriteAllText(_ledgerPath, JsonSerializer.Serialize(_ledger, JsonOpts), new UTF8Encoding(false)); } catch { }
    }

    private void SaveIdCacheLocked()
    {
        try { File.WriteAllText(_idCachePath, JsonSerializer.Serialize(_idCache, JsonOpts), new UTF8Encoding(false)); } catch { }
    }

    private void SaveScanCacheLocked()
    {
        _cachedInventoryAll = null;
        try { File.WriteAllText(_scanCachePath, JsonSerializer.Serialize(_scanCache, JsonOpts), new UTF8Encoding(false)); } catch { }
    }

    // =========================================================================
    // 1. UNIVERSAL INSTALLED-VERSION & BUILD-DATE FINGERPRINTER (ALL 481+ GAMES)
    // =========================================================================
    private sealed record GogDbEntry(string ProductId, string BuildId, string VersionName, string InstallDate);
    private sealed record EpicManifestEntry(string AppName, string DisplayName, string Version, string InstallDir);

    private Dictionary<string, GogDbEntry>? _gogDbCache;
    private Dictionary<string, string> _gogBuildVerCache = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _gogDbLoadedUtc = DateTime.MinValue;

    public static (string ProductId, string BuildId, string Version, bool HasOfflineGalaxyEmu) ReadStandaloneGogDiskMetadata(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return ("", "", "", false);

        string prodId = "";
        string buildId = "";
        string ver = "";
        bool hasOfflineEmu = Directory.Exists(Path.Combine(dir, "ngalaxye_settings"))
                          || File.Exists(Path.Combine(dir, "Galaxy.dll.ucc_orig"))
                          || File.Exists(Path.Combine(dir, "Galaxy64.dll.ucc_orig"));
        try
        {
            var gInfo = Directory.EnumerateFiles(dir, "goggame-*.info", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (gInfo != null)
            {
                var gNode = JsonNode.Parse(File.ReadAllText(gInfo));
                prodId = (gNode?["rootGameId"]?.ToString() ?? gNode?["gameId"]?.ToString() ?? "").Trim();
                string gv = (gNode?["version"]?.ToString() ?? "").Trim();
                if (!string.IsNullOrEmpty(gv) && gv != "1") ver = gv;
            }
        }
        catch { }

        try
        {
            string? idFile = !string.IsNullOrEmpty(prodId) && File.Exists(Path.Combine(dir, $"goggame-{prodId}.id"))
                ? Path.Combine(dir, $"goggame-{prodId}.id")
                : Directory.EnumerateFiles(dir, "goggame-*.id", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (idFile != null)
            {
                var idNode = JsonNode.Parse(File.ReadAllText(idFile));
                buildId = (idNode?["buildId"]?.ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(prodId))
                {
                    var m = Regex.Match(Path.GetFileNameWithoutExtension(idFile), @"goggame-(\d+)");
                    if (m.Success) prodId = m.Groups[1].Value;
                }
            }
        }
        catch { }

        return (prodId, buildId, ver, hasOfflineEmu);
    }

    public static bool TryClassifyLauncherProtocolUri(string? uri, out string scheme)
    {
        scheme = "";
        if (string.IsNullOrWhiteSpace(uri)) return false;
        string trimmed = uri.Trim();
        if (trimmed.StartsWith("legendary://", StringComparison.OrdinalIgnoreCase)) { scheme = "legendary"; return true; }
        if (trimmed.StartsWith("goggalaxy://", StringComparison.OrdinalIgnoreCase)) { scheme = "goggalaxy"; return true; }
        if (trimmed.StartsWith("steam://", StringComparison.OrdinalIgnoreCase)) { scheme = "steam"; return true; }
        return false;
    }

    private Dictionary<string, GogDbEntry> ReadGogGalaxyInstalledBuilds()
    {
        if (_gogDbCache != null && (DateTime.UtcNow - _gogDbLoadedUtc).TotalSeconds < 60)
            return _gogDbCache;

        var map = new Dictionary<string, GogDbEntry>(StringComparer.OrdinalIgnoreCase);
        string dbPath = UniversalPlatformResolver.ResolveGogGalaxyDbPath();
        if (!File.Exists(dbPath))
        {
            _gogDbCache = map;
            _gogDbLoadedUtc = DateTime.UtcNow;
            return map;
        }

        string tempCopy = "";
        try
        {
            string openPath = dbPath;
            try
            {
                using var testFs = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            catch
            {
                tempCopy = Path.Combine(Path.GetTempPath(), $"ucc-gog-{Guid.NewGuid():N}.db");
                File.Copy(dbPath, tempCopy, overwrite: true);
                openPath = tempCopy;
            }

            var buildVerByProdAndBuild = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var con = new SqliteConnection($"Data Source={openPath};Mode=ReadOnly;Pooling=False");
            con.Open();

            using (var bCmd = con.CreateCommand())
            {
                bCmd.CommandText = "SELECT productId, manifest FROM Builds";
                using var br = bCmd.ExecuteReader();
                while (br.Read())
                {
                    string pid = br.GetValue(0)?.ToString() ?? "";
                    string manifest = br.IsDBNull(1) ? "" : br.GetString(1);
                    if (string.IsNullOrEmpty(pid) || string.IsNullOrEmpty(manifest)) continue;
                    try
                    {
                        var items = JsonNode.Parse(manifest)?["items"]?.AsArray();
                        if (items != null)
                        {
                            foreach (var it in items.OfType<JsonObject>())
                            {
                                string bid = it["build_id"]?.ToString() ?? "";
                                string vName = it["version_name"]?.ToString() ?? "";
                                if (!string.IsNullOrEmpty(bid) && !string.IsNullOrEmpty(vName))
                                    buildVerByProdAndBuild[$"{pid}:{bid}"] = vName;
                            }
                        }
                    }
                    catch { }
                }
            }

            using (var iCmd = con.CreateCommand())
            {
                iCmd.CommandText = "SELECT productId, installationPath, buildId, installationDate FROM InstalledBaseProducts";
                using var ir = iCmd.ExecuteReader();
                while (ir.Read())
                {
                    string pid = ir.GetValue(0)?.ToString() ?? "";
                    string instPath = (ir.IsDBNull(1) ? "" : ir.GetString(1)).Trim().TrimEnd('\\', '/');
                    string bid = ir.IsDBNull(2) ? "" : (ir.GetValue(2)?.ToString() ?? "");
                    string dt = ir.IsDBNull(3) ? "" : ir.GetString(3);
                    if (string.IsNullOrEmpty(instPath)) continue;
                    buildVerByProdAndBuild.TryGetValue($"{pid}:{bid}", out string? vName);
                    map[instPath] = new GogDbEntry(pid, bid, vName ?? "", dt.Length >= 10 ? dt[..10] : dt);
                }
            }
            _gogBuildVerCache = buildVerByProdAndBuild;
        }
        catch { }
        finally
        {
            if (!string.IsNullOrEmpty(tempCopy))
            {
                try { File.Delete(tempCopy); } catch { }
            }
        }

        _gogDbCache = map;
        _gogDbLoadedUtc = DateTime.UtcNow;
        return map;
    }

    private static Dictionary<string, EpicManifestEntry> ReadEpicInstalledManifests()
    {
        var map = new Dictionary<string, EpicManifestEntry>(StringComparer.OrdinalIgnoreCase);
        string epicDir = UniversalPlatformResolver.ResolveEpicManifestsDir();
        if (Directory.Exists(epicDir))
        {
            try
            {
                foreach (var itemFile in Directory.EnumerateFiles(epicDir, "*.item"))
                {
                    try
                    {
                        var node = JsonNode.Parse(File.ReadAllText(itemFile));
                        string inst = (node?["InstallLocation"]?.ToString() ?? "").Trim().TrimEnd('\\', '/');
                        string appName = node?["AppName"]?.ToString() ?? "";
                        string disp = node?["DisplayName"]?.ToString() ?? "";
                        string ver = (node?["AppVersionString"]?.ToString() ?? "").Trim();
                        if (!string.IsNullOrEmpty(inst))
                            map[inst] = new EpicManifestEntry(appName, disp, ver, inst);
                    }
                    catch { }
                }
            }
            catch { }
        }

        string[] legCandidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".config\legendary\installed.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"heroic\legendaryConfig\legendary\installed.json")
        };
        foreach (string legInstalled in legCandidates)
        {
            if (!File.Exists(legInstalled)) continue;
            try
            {
                if (JsonNode.Parse(File.ReadAllText(legInstalled)) is JsonObject obj)
                {
                    foreach (var kv in obj)
                    {
                        if (kv.Value is not JsonObject g) continue;
                        string inst = (g["install_path"]?.ToString() ?? "").Trim().TrimEnd('\\', '/');
                        string ver = (g["version"]?.ToString() ?? "").Trim();
                        string title = g["title"]?.ToString() ?? kv.Key;
                        if (!string.IsNullOrEmpty(inst))
                            map.TryAdd(inst, new EpicManifestEntry(kv.Key, title, ver, inst));
                    }
                }
            }
            catch { }
        }
        return map;
    }

    public static string ExtractVersionFromText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        // 1. Explicit date version e.g. v2023.06.17 or v10.04.2022
        var dateYmd = Regex.Match(raw, @"(?i)(?:^|[\s._\[\(\-])v?((?:201\d|202\d)[._\-](?:0[1-9]|1[0-2])[._\-](?:0[1-9]|[12]\d|3[01]))(?:$|[\s._\]\)\-])");
        if (dateYmd.Success) return dateYmd.Groups[1].Value.Replace('_', '.').Replace('-', '.');

        var dateDmy = Regex.Match(raw, @"(?i)(?:^|[\s._\[\(\-])v?((?:0[1-9]|[12]\d|3[01])[._\-](?:0[1-9]|1[0-2])[._\-](?:201\d|202\d))(?:$|[\s._\]\)\-])");
        if (dateDmy.Success)
        {
            var p = dateDmy.Groups[1].Value.Split('.', '_', '-');
            if (p.Length == 3) return $"{p[2]}.{p[1]}.{p[0]}";
        }

        // 2. Explicit Build ID e.g. Build 16204912, Build-21393610, or Build.17783606s
        var bld = Regex.Match(raw, @"(?i)\bbuild[\s._\-:#]*(\d{6,10})[a-z]?(?=$|[^0-9])");

        // 2B. Space-separated Scene Update versions e.g. "Update v1 5 9 0-RUNE", "Update v2 0 5-RUNE", "Update v20241204-TENOKE"
        var sceneCompactDate = Regex.Match(raw, @"(?i)\b(?:update|patch|hotfix)\s+v?(20[1-3]\d)(0[1-9]|1[0-2])(0[1-9]|[12]\d|3[01])\b");
        if (sceneCompactDate.Success)
            return $"{sceneCompactDate.Groups[1].Value}.{sceneCompactDate.Groups[2].Value}.{sceneCompactDate.Groups[3].Value}";

        var sceneSpaced = Regex.Match(raw, @"(?i)\b(?:update|patch|hotfix)\s+v?(\d{1,4}(?:\s+\d{1,5}){1,3})[a-z]?(?=$|[\s\-_\[\]\(\)])");
        if (sceneSpaced.Success)
        {
            string joined = Regex.Replace(sceneSpaced.Groups[1].Value.Trim(), @"\s+", ".");
            if (!IsYearOnlyNoise(joined)) return joined;
        }

        // 3. Explicit v-prefixed or bracketed semantic version e.g. v1.4.0, [v1.0.21/Build-21393610], V 1.0.21.23831, v.1.0.21.23831, Patch 1.5.2
        var semPref = Regex.Match(raw, @"(?i)(?:\bv[\s.]?|\bver\.?\s*|\bversion\s*|\bpatch\s+|\bupdate\s+|\bhotfix\s+|\[v[\s.]?)(\d{1,4}(?:\.\d{1,5}){1,3}[a-z]?)(?=$|[\s/_+\]\)\-,;]|(?:\.(?!\d)))");
        if (semPref.Success)
        {
            string cand = semPref.Groups[1].Value;
            if (!IsYearOnlyNoise(cand)) return cand;
        }

        // 4. Parenthesized version e.g. (1.6.1) or (1.0.21.23831 + 1 DLC)
        var parenSem = Regex.Match(raw, @"[\[\(]v?[\s.]?(\d{1,3}\.\d{1,5}(?:\.\d{1,6}){0,2}[a-z]?)(?=[\]\),;\s/_+])");
        if (parenSem.Success && !IsYearOnlyNoise(parenSem.Groups[1].Value))
            return parenSem.Groups[1].Value;

        if (bld.Success) return $"Build {bld.Groups[1].Value}";
        return "";
    }

    private static bool IsYearOnlyNoise(string ver)
        => Regex.IsMatch(ver, @"^(19\d\d|20[0-3]\d)$");

    private static string TryReadUnityBundleVersion(string gameDir)
    {
        try
        {
            var dataDirs = Directory.GetDirectories(gameDir, "*_Data", SearchOption.TopDirectoryOnly);
            if (dataDirs.Length == 0) return "";
            string ggm = Path.Combine(dataDirs[0], "globalgamemanagers");
            if (!File.Exists(ggm)) ggm = Path.Combine(dataDirs[0], "data.unity3d");
            if (!File.Exists(ggm)) return "";

            using var fs = new FileStream(ggm, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buf = new byte[(int)Math.Min(262_144, fs.Length)];
            int read = fs.Read(buf, 0, buf.Length);
            string ascii = Encoding.ASCII.GetString(buf, 0, read);

            static bool IsPlaceholderOrEngineVer(string v)
                => Regex.IsMatch(v, @"^(201\d|202\d|6000)\.")
                   || v is "1.0" or "0.0" or "0.1" or "0.01" or "0.0.1" or "1.0.0" or "1.0.0.0";

            static bool HasLengthPrefix(byte[] b, int idx, int len)
                => idx >= 4 && b[idx - 4] == len && b[idx - 3] == 0 && b[idx - 2] == 0 && b[idx - 1] == 0;

            // Anchor near PlayerSettings ProductName from app.info when present (bundleVersion sits ~400-800 bytes after ProductName)
            int searchStart = 0;
            int searchEnd = read;
            string appInfoPath = Path.Combine(dataDirs[0], "app.info");
            if (File.Exists(appInfoPath))
            {
                string prod = File.ReadAllLines(appInfoPath).LastOrDefault()?.Trim() ?? "";
                if (prod.Length >= 3)
                {
                    int pIdx = ascii.IndexOf(prod, StringComparison.Ordinal);
                    if (pIdx >= 0)
                    {
                        searchStart = pIdx + prod.Length;
                        searchEnd = Math.Min(read, searchStart + 1200);
                    }
                }
            }

            foreach (var (start, end) in new[] { (searchStart, searchEnd), (0, read) })
            {
                if (end <= start) continue;
                string slice = ascii.Substring(start, end - start);
                foreach (Match m in Regex.Matches(slice, @"(?<![0-9A-Za-z\.])(\d{1,2}\.\d{1,3}(?:\.\d{1,4}){0,2}[a-z]?)(?![0-9A-Za-z\.])"))
                {
                    string v = m.Groups[1].Value;
                    if (IsPlaceholderOrEngineVer(v)) continue;
                    int absIdx = start + m.Index;
                    if (HasLengthPrefix(buf, absIdx, v.Length))
                        return v;
                }
            }
        }
        catch { }
        return "";
    }

    private static string TryReadUnrealOrTextVersion(string gameDir)
    {
        try
        {
            foreach (string fn in new[] { "version.txt", "VERSION", ".version", "build.info" })
            {
                string p = Path.Combine(gameDir, fn);
                if (File.Exists(p) && new FileInfo(p).Length < 4096)
                {
                    string txt = File.ReadAllText(p).Trim();
                    string extracted = ExtractVersionFromText("v" + txt.Split('\r', '\n')[0].Trim());
                    if (!string.IsNullOrEmpty(extracted)) return extracted;
                }
            }

            foreach (var bv in Directory.EnumerateFiles(gameDir, "Build.version", SearchOption.AllDirectories).Take(2))
            {
                var node = JsonNode.Parse(File.ReadAllText(bv));
                int maj = node?["MajorVersion"]?.GetValue<int>() ?? 0;
                int min = node?["MinorVersion"]?.GetValue<int>() ?? 0;
                int pat = node?["PatchVersion"]?.GetValue<int>() ?? 0;
                int cl = node?["Changelist"]?.GetValue<int>() ?? 0;
                // Skip stock Unreal Engine version (4.27.x / 5.3.x) unless custom changelist
                if (maj is 4 or 5 && cl == 0) continue;
                if (cl > 0 && maj is 4 or 5) return $"CL-{cl}";
                if (maj > 0) return $"{maj}.{min}.{pat}";
            }
        }
        catch { }
        return "";
    }

    private static string TryDiscoverLocalSteamAppId(string gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return "";
        try
        {
            string[] candidates =
            {
                Path.Combine(gameDir, "steam_appid.txt"),
                Path.Combine(gameDir, @"steam_settings\steam_appid.txt")
            };
            foreach (var c in candidates)
            {
                if (File.Exists(c))
                {
                    string v = File.ReadAllText(c).Trim();
                    var m = Regex.Match(v, @"^\d{2,9}$");
                    if (m.Success) return m.Value;
                }
            }

            foreach (var ini in Directory.EnumerateFiles(gameDir, "*.ini", SearchOption.AllDirectories).Take(16))
            {
                string leaf = Path.GetFileName(ini);
                if (!Regex.IsMatch(leaf, @"(?i)(steam_emu|tenoke|codex|hlm|flt|ali213| cream_api|OnlineFix)\.ini$")) continue;
                string txt = File.ReadAllText(ini);
                var m = Regex.Match(txt, @"(?im)^\s*AppId\s*=\s*(\d{3,9})\b");
                if (m.Success && m.Groups[1].Value != "480") return m.Groups[1].Value;
            }
        }
        catch { }
        return "";
    }

    private static (string ExeVersion, DateTime? BuildDateUtc) ReadExeVersionAndTimestamp(string? exePath, string? gameDir)
    {
        string targetExe = exePath ?? "";
        if ((string.IsNullOrWhiteSpace(targetExe) || !File.Exists(targetExe)) && !string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
            targetExe = HydraParityService.DetectPrimaryGameExecutable(gameDir).ExePath;

        if (string.IsNullOrWhiteSpace(targetExe) || !File.Exists(targetExe))
            return ("", null);

        string cleanVer = "";
        DateTime? buildDt = null;
        try
        {
            var fvi = FileVersionInfo.GetVersionInfo(targetExe);
            bool isGodotRunner = (fvi.ProductName ?? "").Contains("Godot Engine", StringComparison.OrdinalIgnoreCase)
                              || (fvi.FileDescription ?? "").Contains("Godot Engine", StringComparison.OrdinalIgnoreCase)
                              || (fvi.CompanyName ?? "").Contains("Godot Engine", StringComparison.OrdinalIgnoreCase);
            if (!isGodotRunner)
            {
                foreach (string? rawV in new[] { fvi.ProductVersion, fvi.FileVersion })
                {
                    if (string.IsNullOrWhiteSpace(rawV)) continue;
                    string trimmed = rawV.Split('+', ' ')[0].Trim().Replace(',', '.');
                    // Skip generic placeholder or Unity/Unreal engine player versions
                    if (trimmed is "1.0.0.0" or "0.0.0.0" or "1.0.0" or "1.0" or "0.01" or "4.27.2.0") continue;
                    if (Regex.IsMatch(trimmed, @"^(201[7-9]|202[0-9]|6000)\.\d+\.\d+")) continue;
                    if (Regex.IsMatch(trimmed, @"^5\.[0-6]\.\d+\.0$")) continue;
                    if (Regex.IsMatch(trimmed, @"^\d+(\.\d+){1,3}[a-z]?$"))
                    {
                        // Trim trailing .0.0 on 4-part PE versions like 1.4.0.0 -> 1.4.0
                        var parts = trimmed.Split('.');
                        if (parts.Length == 4 && parts[3] == "0") trimmed = $"{parts[0]}.{parts[1]}.{parts[2]}";
                        cleanVer = trimmed;
                        break;
                    }
                }
            }
        }
        catch { }

        try
        {
            using var fs = new FileStream(targetExe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var br = new BinaryReader(fs);
            if (fs.Length > 256 && br.ReadUInt16() == 0x5A4D)
            {
                fs.Seek(0x3C, SeekOrigin.Begin);
                int peOff = br.ReadInt32();
                if (peOff > 0 && peOff + 12 < fs.Length)
                {
                    fs.Seek(peOff, SeekOrigin.Begin);
                    if (br.ReadUInt32() == 0x00004550)
                    {
                        fs.Seek(4, SeekOrigin.Current); // Machine + NumberOfSections
                        uint ts = br.ReadUInt32();
                        // Guard against deterministic builds (0 or 0xFFFFFFFF or > current year + 1)
                        if (ts > 946684800u && ts < 2145916800u)
                        {
                            var dt = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime;
                            if (dt.Year >= 2000 && dt <= DateTime.UtcNow.AddDays(2))
                                buildDt = dt;
                        }
                    }
                }
            }
        }
        catch { }

        if (buildDt == null)
        {
            try { buildDt = File.GetLastWriteTimeUtc(targetExe); } catch { }
        }
        return (cleanVer, buildDt);
    }

    private static List<string> DetectInstalledModAndSaveBadges(string? gameDir)
    {
        var badges = new List<string>();
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir)) return badges;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddBadge(string b) { if (seen.Add(b)) badges.Add(b); }
        try
        {
            foreach (var modDir in EnumerateCandidateBinaryAndModDirs(gameDir))
            {
                if (Directory.EnumerateFiles(modDir, "*.addon64", SearchOption.TopDirectoryOnly).Any()
                    || Directory.EnumerateFiles(modDir, "*.addon32", SearchOption.TopDirectoryOnly).Any())
                    AddBadge("RenoDX/Luma HDR");
                else if (File.Exists(Path.Combine(modDir, "ReShade.ini")))
                    AddBadge("ReShade");

                if (File.Exists(Path.Combine(modDir, "OptiScaler.ini")) || File.Exists(Path.Combine(modDir, "nvngx.ini")) || Directory.Exists(Path.Combine(modDir, "D3D12_OptiScaler")))
                    AddBadge("OptiScaler");
                if (File.Exists(Path.Combine(modDir, "SpecialK.ini")) || File.Exists(Path.Combine(modDir, "default_dxgi.ini")))
                    AddBadge("Special K");
                if (File.Exists(Path.Combine(modDir, "dxvk.conf")))
                    AddBadge("DXVK");
                if (File.Exists(Path.Combine(modDir, "UltimateCAS-SpatialUpscale.ini")))
                    AddBadge("Spatial CAS");
                if (File.Exists(Path.Combine(modDir, "doorstop_config.ini")) || Directory.Exists(Path.Combine(modDir, "BepInEx")))
                    AddBadge("BepInEx / Co-Op");
                if (Directory.EnumerateFiles(modDir, "*.asi*", SearchOption.TopDirectoryOnly).Any(IsUserModAsiFile)
                    || (Directory.Exists(Path.Combine(modDir, "plugins")) && Directory.EnumerateFiles(Path.Combine(modDir, "plugins"), "*.asi*", SearchOption.TopDirectoryOnly).Any(IsUserModAsiFile)))
                    AddBadge("ASI Loader / Co-Op");
            }

            if (File.Exists(Path.Combine(gameDir, @"orig\Celeste.exe")) || File.Exists(Path.Combine(gameDir, @"Mods\blacklist.txt")))
                AddBadge("Everest Mods");
            if (EnumerateInFolderTunedConfigFiles(gameDir).Count > 0)
                AddBadge("Tuned Configs");

            foreach (var pat in ProtectedInFolderSaveDirPatterns)
            {
                if (Directory.Exists(Path.Combine(gameDir, pat)))
                {
                    AddBadge($"Local {pat}");
                    break;
                }
            }
        }
        catch { }
        return badges;
    }

    public object GetInstalledGamesUpdateInventory(string? filterChannel = null, bool forceRefresh = false)
    {
        bool isAllFilter = string.IsNullOrWhiteSpace(filterChannel) || filterChannel.Equals("all", StringComparison.OrdinalIgnoreCase);
        var fastInv = _cachedInventoryAll;
        if (isAllFilter && !forceRefresh && fastInv != null && (DateTime.UtcNow - _cachedInventoryUtc).TotalSeconds < 60)
            return fastInv;

        // Stale-while-revalidate disk cache: makes cold boots & BIST contract sweeps return in <15 ms!
        if (isAllFilter && !forceRefresh && fastInv == null && File.Exists(_inventoryDiskCachePath))
        {
            try
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(_inventoryDiskCachePath);
                if (age.TotalHours < 24)
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(_inventoryDiskCachePath));
                    if (doc.RootElement.TryGetProperty("counts", out var cntEl) && cntEl.TryGetProperty("deltaPatchesReady", out _))
                    {
                        var cloned = doc.RootElement.Clone();
                        _cachedInventoryAll = cloned;
                        _cachedInventoryUtc = DateTime.UtcNow;
                        if (Interlocked.CompareExchange(ref _inventoryBgRefreshInFlight, 1, 0) == 0)
                        {
                            _ = Task.Run(() =>
                            {
                                try { GetInstalledGamesUpdateInventory("all", forceRefresh: true); }
                                catch { }
                                finally { Interlocked.Exchange(ref _inventoryBgRefreshInFlight, 0); }
                            });
                        }
                        return cloned;
                    }
                }
            }
            catch { }
        }

        var allGames = _tasteSpace.GetEnrichedGames(false);
        var (steamByApp, steamByDir) = _hydraSteam.GetSteamLibraryData(force: forceRefresh);
        var gogByDir = ReadGogGalaxyInstalledBuilds();
        var epicByDir = ReadEpicInstalledManifests();

        Dictionary<string, string> stamped;
        Dictionary<string, GameUpdateCustomOverride> customOvs;
        Dictionary<string, CachedUpstreamCheckResult> cachedChecks;
        HashSet<string> rollbackGameIds;
        lock (_lock)
        {
            stamped = new Dictionary<string, string>(_ledger.StampedVersions, StringComparer.OrdinalIgnoreCase);
            customOvs = new Dictionary<string, GameUpdateCustomOverride>(_ledger.CustomOverrides, StringComparer.OrdinalIgnoreCase);
            cachedChecks = new Dictionary<string, CachedUpstreamCheckResult>(_scanCache, StringComparer.OrdinalIgnoreCase);
            rollbackGameIds = new HashSet<string>(
                _ledger.History.Where(h => !string.IsNullOrEmpty(h.ShieldBackupDir) && Directory.Exists(h.ShieldBackupDir)).Select(h => h.GameId),
                StringComparer.OrdinalIgnoreCase);
        }

        var rows = new List<(bool HasUpdate, int ChannelRank, string Name, object Payload)>();
        int steamCnt = 0, drmFreeCnt = 0, gogCnt = 0, epicCnt = 0, otherCnt = 0, updatesReadyCnt = 0, unscannedNonSteamCnt = 0;
        int deltaPatchesReadyCnt = 0, fullRedownloadsReadyCnt = 0, patchesAnnouncedOnlyCnt = 0;

        foreach (var g in allGames)
        {
            if (!(g["isInstalled"]?.GetValue<bool>() ?? false)) continue;

            string id = g["id"]?.GetValue<string>() ?? "";
            string name = g["name"]?.GetValue<string>() ?? "";
            string rawSource = (g["source"]?.GetValue<string>() ?? "").Trim();
            string dir = (g["dir"]?.GetValue<string>() ?? "").Trim().TrimEnd('\\', '/');
            string exe = g["exe"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(exe)
                && exe.StartsWith(dir, StringComparison.OrdinalIgnoreCase)
                && exe[dir.Length..].TrimStart('\\', '/').Split('\\', '/').SkipLast(1).Any(seg => seg.StartsWith("_", StringComparison.Ordinal)))
            {
                string resolvedActiveExe = HydraParityService.DetectPrimaryGameExecutable(dir).ExePath;
                if (!string.IsNullOrEmpty(resolvedActiveExe)) exe = resolvedActiveExe;
            }
            string steamAppId = g["steamAppId"]?.GetValue<string>() ?? "";
            string storeGameId = g["storeGameId"]?.GetValue<string>() ?? "";

            customOvs.TryGetValue(id, out var ov);
            if (!string.IsNullOrWhiteSpace(ov?.PinnedSteamAppId)) steamAppId = ov.PinnedSteamAppId!;

            // Determine true channel (Steam | GOG | Epic | Ubisoft | DRM-Free)
            SteamAppStats? stmStat = null;
            if (!string.IsNullOrEmpty(steamAppId) && steamByApp.TryGetValue(steamAppId, out var s1)) stmStat = s1;
            else if (!string.IsNullOrEmpty(dir) && steamByDir.TryGetValue(dir, out var s2)) stmStat = s2;

            GogDbEntry? gogEntry = null;
            if (!string.IsNullOrEmpty(dir) && gogByDir.TryGetValue(dir, out var ge)) gogEntry = ge;
            var diskGog = ReadStandaloneGogDiskMetadata(dir);
            string localGogId = !string.IsNullOrWhiteSpace(ov?.PinnedGogProductId)
                ? ov!.PinnedGogProductId!
                : (!string.IsNullOrEmpty(gogEntry?.ProductId) ? gogEntry!.ProductId : diskGog.ProductId);
            string localGogBuildId = !string.IsNullOrEmpty(gogEntry?.BuildId) ? gogEntry!.BuildId : diskGog.BuildId;
            string localGogVer = !string.IsNullOrEmpty(gogEntry?.VersionName) ? gogEntry!.VersionName : diskGog.Version;
            if (string.IsNullOrEmpty(localGogVer) && !string.IsNullOrEmpty(localGogId) && !string.IsNullOrEmpty(localGogBuildId)
                && _gogBuildVerCache.TryGetValue($"{localGogId}:{localGogBuildId}", out string? cachedBuildVer)
                && !string.IsNullOrEmpty(cachedBuildVer))
            {
                localGogVer = cachedBuildVer;
            }
            bool gogGalaxyManaged = gogEntry != null && !diskGog.HasOfflineGalaxyEmu;

            EpicManifestEntry? epicEntry = null;
            if (!string.IsNullOrEmpty(dir) && epicByDir.TryGetValue(dir, out var ee)) epicEntry = ee;

            string channel;
            if (stmStat != null || rawSource.Equals("Steam", StringComparison.OrdinalIgnoreCase))
            {
                // Verify it actually lives inside a Steam library (some DRM-free games carry steam_appid.txt)
                if (stmStat != null || dir.Contains("steamapps", StringComparison.OrdinalIgnoreCase))
                    channel = "Steam";
                else
                    channel = "DRM-Free";
            }
            else if (gogEntry != null || !string.IsNullOrEmpty(localGogId) || rawSource.Equals("GOG", StringComparison.OrdinalIgnoreCase))
                channel = "GOG";
            else if (epicEntry != null || rawSource.Equals("Epic", StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrEmpty(dir) && Directory.Exists(Path.Combine(dir, ".egstore"))))
                channel = "Epic";
            else if (rawSource.Contains("Ubisoft", StringComparison.OrdinalIgnoreCase))
                channel = "Ubisoft";
            else
                channel = "DRM-Free";

            if (channel == "Steam") steamCnt++;
            else if (channel == "DRM-Free") drmFreeCnt++;
            else if (channel == "GOG") gogCnt++;
            else if (channel == "Epic") epicCnt++;
            else otherCnt++;

            if (!string.IsNullOrWhiteSpace(filterChannel)
                && !filterChannel.Equals("all", StringComparison.OrdinalIgnoreCase)
                && !channel.Equals(filterChannel, StringComparison.OrdinalIgnoreCase))
                continue;

            // Fingerprint Local Installed Version + Build Date
            string localVer = "";
            string versionSource = "";
            string buildDate = "";

            if (!string.IsNullOrWhiteSpace(ov?.CustomInstalledVersion))
            {
                localVer = ov.CustomInstalledVersion!;
                versionSource = "User Pinned";
            }
            else if (stamped.TryGetValue(id, out var stampedVer) && !string.IsNullOrWhiteSpace(stampedVer))
            {
                localVer = stampedVer;
                versionSource = "UCC Update Ledger";
            }
            else if (channel == "GOG" && !string.IsNullOrWhiteSpace(localGogVer))
            {
                localVer = localGogVer;
                versionSource = "GOG Build Manifest";
                buildDate = gogEntry?.InstallDate ?? "";
            }
            else if (channel == "Epic" && !string.IsNullOrWhiteSpace(epicEntry?.Version))
            {
                localVer = epicEntry.Version;
                versionSource = "Epic Manifest";
            }

            // Check folder/parent folder version tag (super common on DRM-Free folders!)
            if (string.IsNullOrEmpty(localVer) && !string.IsNullOrEmpty(dir))
            {
                string leaf = Path.GetFileName(dir);
                string parentLeaf = Path.GetFileName(Path.GetDirectoryName(dir) ?? "");
                string folderVer = ExtractVersionFromText(leaf);
                if (string.IsNullOrEmpty(folderVer)) folderVer = ExtractVersionFromText(parentLeaf);
                if (!string.IsNullOrEmpty(folderVer))
                {
                    localVer = folderVer;
                    versionSource = "Folder Version Tag";
                }
            }

            // Check Unreal / version.txt / Unity globalgamemanagers / PE Exe FileVersionInfo
            if (string.IsNullOrEmpty(localVer) && !string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                string txtVer = TryReadUnrealOrTextVersion(dir);
                if (!string.IsNullOrEmpty(txtVer))
                {
                    localVer = txtVer;
                    versionSource = "Engine Build File";
                }
                else
                {
                    string unityVer = TryReadUnityBundleVersion(dir);
                    if (!string.IsNullOrEmpty(unityVer))
                    {
                        localVer = unityVer;
                        versionSource = "Unity BundleVersion";
                    }
                }
            }

            var (exeVer, exeDtUtc) = ReadExeVersionAndTimestamp(exe, dir);
            if (string.IsNullOrEmpty(localVer) && !string.IsNullOrEmpty(exeVer))
            {
                localVer = exeVer;
                versionSource = "PE Executable Version";
            }
            if (string.IsNullOrEmpty(buildDate) && exeDtUtc.HasValue)
                buildDate = exeDtUtc.Value.ToString("yyyy-MM-dd");

            // Steam appmanifest fallback if Steam channel
            bool steamQueuedUpdate = false;
            if (stmStat != null)
            {
                steamQueuedUpdate = (stmStat.StateFlags & 2) != 0 && stmStat.BytesToDownload > 0 && stmStat.BytesDownloaded < stmStat.BytesToDownload;
                if (string.IsNullOrEmpty(localVer) && !string.IsNullOrEmpty(dir))
                {
                    string acf = Path.Combine(stmStat.LibraryRoot, "steamapps", $"appmanifest_{stmStat.AppId}.acf");
                    if (File.Exists(acf))
                    {
                        try
                        {
                            string rawAcf = File.ReadAllText(acf);
                            var bm = Regex.Match(rawAcf, @"""buildid""\s+""(\d+)""");
                            if (bm.Success) { localVer = $"Build {bm.Groups[1].Value}"; versionSource = "Steam ACF Manifest"; }
                            var lm = Regex.Match(rawAcf, @"""LastUpdated""\s+""(\d+)""");
                            if (lm.Success && long.TryParse(lm.Groups[1].Value, out long lu) && lu > 946684800)
                                buildDate = DateTimeOffset.FromUnixTimeSeconds(lu).UtcDateTime.ToString("yyyy-MM-dd");
                        }
                        catch { }
                    }
                }
            }

            if (string.IsNullOrEmpty(steamAppId) && !string.IsNullOrEmpty(dir))
                steamAppId = TryDiscoverLocalSteamAppId(dir);

            if (string.IsNullOrEmpty(localVer))
            {
                localVer = !string.IsNullOrEmpty(buildDate) ? $"Build ({buildDate})" : "Installed";
                versionSource = !string.IsNullOrEmpty(buildDate) ? "PE Link Timestamp" : "Directory Present";
            }

            var protectedBadges = DetectInstalledModAndSaveBadges(dir);
            bool isSteamApiDrmFree = channel == "DRM-Free" && !string.IsNullOrEmpty(dir) && Directory.Exists(dir) &&
                (Directory.Exists(Path.Combine(dir, "steam_settings"))
                 || File.Exists(Path.Combine(dir, "steam_api64.dll"))
                 || File.Exists(Path.Combine(dir, "steam_api.dll"))
                 || Directory.EnumerateFiles(dir, "steam_api*.dll", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).Any());

            cachedChecks.TryGetValue(id, out var cachedUpd);
            if (cachedUpd?.Candidates != null && cachedUpd.Candidates.Count > 0)
            {
                bool anyFalsePositiveCleared = false;
                var siblingVers = cachedUpd.Candidates
                    .Select(c => c.DetectedVersion ?? "")
                    .Where(v => !string.IsNullOrEmpty(v))
                    .ToList();

                foreach (var cand in cachedUpd.Candidates)
                {
                    var sm = ClassifySmartDeltaCapability(cand);
                    cand.SupportsSmartDelta = sm.Supported;
                    cand.SmartDeltaMode = sm.Mode;

                    if (cand.IsNewerThanLocal && IsFalsePositiveCandidateForGame(name, localVer, isSteamApiDrmFree, cand.SourceName, cand.ReleaseTitle, cand.DetectedVersion, siblingVers))
                    {
                        cand.IsNewerThanLocal = false;
                        cand.NewerReason = "";
                        anyFalsePositiveCleared = true;
                    }
                }

                if (anyFalsePositiveCleared)
                {
                    var stillNewer = cachedUpd.Candidates.Where(c => c.IsNewerThanLocal).ToList();
                    if (stillNewer.Count == 0 && (string.IsNullOrEmpty(cachedUpd.OfficialPatchTitle) || CompareGameVersions(ExtractVersionFromText(cachedUpd.OfficialPatchTitle), localVer) != 1))
                    {
                        cachedUpd.UpdateAvailable = false;
                        cachedUpd.UpdateConfidence = "up-to-date";
                        cachedUpd.LatestVersion = localVer;
                        cachedUpd.SummaryNote = $"Up to date ({localVer}).";
                    }
                    else if (stillNewer.Count > 0)
                    {
                        var top = stillNewer[0];
                        cachedUpd.LatestVersion = !string.IsNullOrEmpty(top.DetectedVersion) ? top.DetectedVersion : cachedUpd.LatestVersion;
                        cachedUpd.LatestSource = top.SourceName;
                    }
                }
            }
            if (channel == "GOG" && cachedUpd != null)
            {
                // Self-heal standalone GOG folders whose on-disk goggame-*.id buildId already matches upstream GOG build_id
                if (!string.IsNullOrEmpty(localGogBuildId)
                    && !string.IsNullOrEmpty(cachedUpd.ResolvedGogBuildId)
                    && string.Equals(localGogBuildId, cachedUpd.ResolvedGogBuildId, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(cachedUpd.LatestVersion) && versionSource != "User Pinned" && versionSource != "UCC Update Ledger")
                    {
                        localVer = cachedUpd.LatestVersion;
                        versionSource = "GOG Build ID (.id)";
                    }
                    cachedUpd.UpdateAvailable = false;
                    cachedUpd.UpdateConfidence = "up-to-date";
                    cachedUpd.SummaryNote = $"Up to date (GOG Build {localGogBuildId} / {localVer}).";
                }
                // Downgrade stale gog-official candidates on standalone offline GOG copies not registered in GOG Galaxy
                if (!gogGalaxyManaged && cachedUpd.Candidates != null)
                {
                    foreach (var cand in cachedUpd.Candidates)
                    {
                        if (string.Equals(cand.Kind, "gog-official", StringComparison.OrdinalIgnoreCase))
                        {
                            cand.Kind = "gog-client-unmanaged";
                            foreach (var lk in cand.Links)
                                if (lk.Uri.StartsWith("goggalaxy://", StringComparison.OrdinalIgnoreCase))
                                    lk.Label = "Open GOG Galaxy (Account Ownership Required)";
                        }
                    }
                }
            }
            if (cachedUpd?.UpdateAvailable == true &&
                !string.IsNullOrWhiteSpace(localVer) &&
                !string.IsNullOrWhiteSpace(cachedUpd.LatestVersion) &&
                string.Equals(localVer.Trim().TrimStart('v', 'V'), cachedUpd.LatestVersion.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase))
            {
                cachedUpd.UpdateAvailable = false;
                cachedUpd.UpdateConfidence = "up-to-date";
                cachedUpd.SummaryNote = $"Up to date ({localVer}).";
            }
            if (channel == "Steam" && !steamQueuedUpdate && string.IsNullOrWhiteSpace(ov?.GitHubRepo) && cachedUpd?.UpdateAvailable == true)
            {
                cachedUpd.UpdateAvailable = false;
                cachedUpd.UpdateConfidence = "up-to-date";
                cachedUpd.LatestVersion = localVer;
                cachedUpd.SummaryNote = $"Up to date ({localVer} via Steam).";
            }
            if (channel != "Steam" && cachedUpd == null && !(ov?.IgnoreUpdates ?? false))
                unscannedNonSteamCnt++;
            bool hasUpdate = steamQueuedUpdate || (cachedUpd?.UpdateAvailable == true && !(ov?.IgnoreUpdates ?? false));
            var delivery = ClassifyUpdateDelivery(channel, steamQueuedUpdate, hasUpdate, cachedUpd);
            var smartBest = hasUpdate && !delivery.HasDeltaPatch
                ? (cachedUpd?.Candidates ?? new())
                    .Where(c => c.IsNewerThanLocal && c.Links.Count > 0)
                    .Select(c => (Cand: c, Smart: ClassifySmartDeltaCapability(c)))
                    .FirstOrDefault(x => x.Smart.Supported)
                : default;
            bool hasSmartDelta = smartBest.Cand != null && smartBest.Smart.Supported;
            string smartDeltaMode = hasSmartDelta ? smartBest.Smart.Mode : "";
            string smartDeltaSize = hasSmartDelta ? (smartBest.Cand!.FileSize ?? "") : "";
            if (hasUpdate)
            {
                updatesReadyCnt++;
                if (delivery.Type == "delta_patch") deltaPatchesReadyCnt++;
                else if (delivery.Type == "full_redownload") fullRedownloadsReadyCnt++;
                else if (delivery.Type == "patch_announced") patchesAnnouncedOnlyCnt++;
            }

            double stmPendingMb = stmStat is { BytesToDownload: > 0 } ? Math.Round(stmStat.BytesToDownload / (1024.0 * 1024.0), 1) : 0;
            double stmPct = stmStat is { BytesToDownload: > 0 } ? Math.Round((double)stmStat.BytesDownloaded / stmStat.BytesToDownload * 100.0, 1) : 0;

            int channelRank = channel == "DRM-Free" ? 0 : (channel == "GOG" ? 1 : (channel == "Epic" ? 2 : 3));
            rows.Add((hasUpdate, channelRank, name, new
            {
                id,
                name,
                channel,
                rawSource,
                installDir = dir,
                exePath = exe,
                steamAppId = !string.IsNullOrEmpty(steamAppId) ? steamAppId : (cachedUpd?.ResolvedSteamAppId ?? ""),
                gogProductId = !string.IsNullOrEmpty(localGogId) ? localGogId : (cachedUpd?.ResolvedGogId ?? ""),
                gogBuildId = localGogBuildId,
                gogGalaxyManaged,
                epicAppName = epicEntry?.AppName ?? storeGameId,
                localVersion = localVer,
                versionSource,
                localBuildDate = buildDate,
                protectedBadges,
                canRollback = rollbackGameIds.Contains(id),
                gitHubRepo = ov?.GitHubRepo ?? "",
                ignoreUpdates = ov?.IgnoreUpdates ?? false,
                steamQueuedUpdate,
                steamPendingMb = stmPendingMb,
                steamPct = stmPct,
                hasUpdate,
                updateDeliveryType = delivery.Type,
                hasDeltaPatch = delivery.HasDeltaPatch,
                hasSmartDelta,
                smartDeltaMode,
                smartDeltaCandidateSize = smartDeltaSize,
                hasFullRedownload = delivery.HasFullRedownload,
                deltaPatchCandidateSize = delivery.DeltaPatchSize,
                fullBuildCandidateSize = delivery.FullBuildSize,
                upstream = cachedUpd
            }));
        }

        var resultPayload = new
        {
            ok = true,
            totalInstalled = steamCnt + drmFreeCnt + gogCnt + epicCnt + otherCnt,
            counts = new
            {
                steam = steamCnt,
                drmFree = drmFreeCnt,
                gog = gogCnt,
                epic = epicCnt,
                other = otherCnt,
                updatesAvailable = updatesReadyCnt,
                deltaPatchesReady = deltaPatchesReadyCnt,
                fullRedownloadsReady = fullRedownloadsReadyCnt,
                patchesAnnouncedOnly = patchesAnnouncedOnlyCnt,
                unscannedNonSteam = unscannedNonSteamCnt
            },
            games = rows
                .OrderByDescending(r => r.HasUpdate)
                .ThenBy(r => r.ChannelRank)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .Select(r => r.Payload)
                .ToList()
        };
        if (isAllFilter)
        {
            _cachedInventoryAll = resultPayload;
            _cachedInventoryUtc = DateTime.UtcNow;
            try
            {
                string tmp = _inventoryDiskCachePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(resultPayload), new UTF8Encoding(false));
                File.Move(tmp, _inventoryDiskCachePath, overwrite: true);
            }
            catch { }
        }
        return resultPayload;
    }

    // =========================================================================
    // 2. SEMANTIC VERSION COMPARATOR & MULTI-SOURCE UPSTREAM UPDATE SCANNER
    // =========================================================================
    private enum VerFamily { None, Semantic, DecimalTwoPart, CalendarDate, BuildNumber }

    private static (VerFamily Family, List<int> Parts, int LetterRank, bool IsWildcardMinor) ParseTypedVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (VerFamily.None, new(), 0, false);
        string s = raw.Trim();

        // Check compact 8-digit YYYYMMDD calendar dates (e.g. GOG "20260403") BEFORE BuildNumber!
        var ymdCompact = Regex.Match(s, @"^(20[1-3]\d)(0[1-9]|1[0-2])(0[1-9]|[12]\d|3[01])$");
        if (ymdCompact.Success)
        {
            return (VerFamily.CalendarDate, new List<int>
            {
                int.Parse(ymdCompact.Groups[1].Value),
                int.Parse(ymdCompact.Groups[2].Value),
                int.Parse(ymdCompact.Groups[3].Value)
            }, 0, false);
        }

        var bld = Regex.Match(s, @"(?i)^(?:build[\s._\-:#]*)?(\d{6,10})$");
        if (bld.Success && int.TryParse(bld.Groups[1].Value, out int bNum))
            return (VerFamily.BuildNumber, new List<int> { bNum }, 0, false);

        string ex = ExtractVersionFromText("v" + s.TrimStart('v', 'V'));
        if (string.IsNullOrEmpty(ex)) ex = s.TrimStart('v', 'V');

        if (ex.StartsWith("Build ", StringComparison.OrdinalIgnoreCase) && int.TryParse(ex[6..].Trim(), out int b2))
            return (VerFamily.BuildNumber, new List<int> { b2 }, 0, false);

        var m = Regex.Match(ex, @"^(\d{1,4}(?:\.\d{1,5}){1,3})([a-zA-Z])?$");
        if (!m.Success) return (VerFamily.None, new(), 0, false);

        var rawSegs = m.Groups[1].Value.Split('.');
        var parts = rawSegs.Select(p => int.TryParse(p, out int n) ? n : 0).ToList();
        char suffixChar = m.Groups[2].Success ? char.ToLowerInvariant(m.Groups[2].Value[0]) : '\0';
        bool isWildcard = suffixChar == 'x'; // e.g. "1.7x" means wildcard 1.7.*, not hotfix letter 'x'!
        int letter = (!isWildcard && suffixChar >= 'a' && suffixChar <= 'z') ? (suffixChar - 'a' + 1) : 0;

        VerFamily fam;
        if (parts.Count == 3 && parts[0] >= 2015 && parts[0] <= 2035 && parts[1] is >= 1 and <= 12)
        {
            fam = VerFamily.CalendarDate;
        }
        else if (rawSegs.Length == 2 && rawSegs[1].Length >= 2 && rawSegs[1][0] == '0' && parts[1] > 0)
        {
            // Leading-zero 2-part decimal version like "1.07" (= 1.07, NOT SemVer 1.7!)
            fam = VerFamily.DecimalTwoPart;
        }
        else
        {
            fam = VerFamily.Semantic;
        }

        // Trim trailing insignificant zeros on Semantic versions (1.4.0 == 1.4)
        if (fam == VerFamily.Semantic && !isWildcard)
        {
            while (parts.Count > 2 && parts[^1] == 0) parts.RemoveAt(parts.Count - 1);
        }
        return (fam, parts, letter, isWildcard);
    }

    public static int? CompareGameVersions(string? remoteVer, string? localVer)
    {
        var r = ParseTypedVersion(remoteVer);
        var l = ParseTypedVersion(localVer);
        if (r.Family == VerFamily.None || l.Family == VerFamily.None) return null;
        if (r.Family != l.Family) return null; // Never compare Steam Build 12897353 against YYYYMMDD 20260403 or Decimal 1.07 against SemVer 1.3.93!

        // If either version is a wildcard prefix like "1.7x", compare only up to the wildcard's segment count!
        int max = (l.IsWildcardMinor || r.IsWildcardMinor)
            ? Math.Min(r.Parts.Count, l.Parts.Count)
            : Math.Max(r.Parts.Count, l.Parts.Count);

        for (int i = 0; i < max; i++)
        {
            int rv = i < r.Parts.Count ? r.Parts[i] : 0;
            int lv = i < l.Parts.Count ? l.Parts[i] : 0;
            if (rv != lv) return rv > lv ? 1 : -1;
        }
        if (l.IsWildcardMinor || r.IsWildcardMinor) return 0;
        if (r.LetterRank != l.LetterRank) return r.LetterRank > l.LetterRank ? 1 : -1;
        return 0;
    }

    private static string NormalizeTitleKey(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        string clean = Regex.Replace(s, @"(?i)\b(digital\s+deluxe|deluxe\s+edition|ultimate\s+edition|goty|game\s+of\s+the\s+year|complete\s+edition|definitive\s+edition|director'?s\s+cut)\b", "");
        clean = Regex.Replace(clean, @"\(\d{4}(?:-\d{4})?\)", "");
        return Regex.Replace(clean.ToLowerInvariant(), @"[^a-z0-9]+", "");
    }

    private static async Task<string> HttpGetFastAsync(string url, int timeoutMs = 5500)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        using var resp = await Http.GetAsync(url, cts.Token);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cts.Token);
    }

    private async Task<(string SteamAppId, string GogProductId)> ResolveStoreIdsForTitleAsync(
        string gameId,
        string title,
        string existingSteamId,
        string existingGogId,
        bool needSteam = true,
        bool needGog = true,
        bool persistImmediately = true)
    {
        string stm = existingSteamId ?? "";
        string gog = existingGogId ?? "";
        if ((!needSteam || !string.IsNullOrEmpty(stm)) && (!needGog || !string.IsNullOrEmpty(gog)))
            return (stm, gog);

        bool hadCachedEntry = false;
        lock (_lock)
        {
            if (_idCache.TryGetValue(gameId, out var cached))
            {
                hadCachedEntry = true;
                if (string.IsNullOrEmpty(stm) && !string.IsNullOrEmpty(cached.SteamAppId)) stm = cached.SteamAppId!;
                if (string.IsNullOrEmpty(gog) && !string.IsNullOrEmpty(cached.GogProductId)) gog = cached.GogProductId!;
            }
        }
        if (hadCachedEntry && (!persistImmediately))
            return (stm, gog);
        if ((!needSteam || !string.IsNullOrEmpty(stm)) && (!needGog || !string.IsNullOrEmpty(gog)))
            return (stm, gog);

        string cleanSearchTitle = Regex.Replace(title, @"\s*\([^)]*\)\s*", " ").Trim();
        string wantKey = NormalizeTitleKey(cleanSearchTitle);
        if (string.IsNullOrEmpty(wantKey)) return (stm, gog);

        bool attempted = false;
        var stmTask = (needSteam && string.IsNullOrEmpty(stm))
            ? Task.Run(async () =>
            {
                attempted = true;
                try
                {
                    string json = await HttpGetFastAsync($"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(cleanSearchTitle)}&l=english&cc=US", 5000);
                    var items = JsonNode.Parse(json)?["items"]?.AsArray();
                    if (items != null)
                    {
                        foreach (var it in items.OfType<JsonObject>())
                        {
                            string nm = it["name"]?.ToString() ?? "";
                            string nk = NormalizeTitleKey(nm);
                            if (nk == wantKey || (wantKey.Length >= 6 && (nk.StartsWith(wantKey) || wantKey.StartsWith(nk))))
                                return it["id"]?.ToString() ?? "";
                        }
                    }
                }
                catch { }
                return "";
            })
            : Task.FromResult(stm);

        var gogTask = (needGog && string.IsNullOrEmpty(gog))
            ? Task.Run(async () =>
            {
                attempted = true;
                try
                {
                    string json = await HttpGetFastAsync($"https://catalog.gog.com/v1/catalog?query={Uri.EscapeDataString(cleanSearchTitle)}&limit=5&productType=in:game", 5000);
                    var prods = JsonNode.Parse(json)?["products"]?.AsArray();
                    if (prods != null)
                    {
                        foreach (var p in prods.OfType<JsonObject>())
                        {
                            string nm = p["title"]?.ToString() ?? "";
                            if (NormalizeTitleKey(nm) == wantKey)
                                return p["id"]?.ToString() ?? "";
                        }
                    }
                }
                catch { }
                return "";
            })
            : Task.FromResult(gog);

        await Task.WhenAll(stmTask, gogTask);
        if (string.IsNullOrEmpty(stm)) stm = stmTask.Result;
        if (string.IsNullOrEmpty(gog)) gog = gogTask.Result;

        if (attempted)
        {
            lock (_lock)
            {
                _idCache[gameId] = new ResolvedUpstreamIdEntry
                {
                    SteamAppId = stm,
                    GogProductId = gog,
                    ResolvedAtIso = DateTime.Now.ToString("s")
                };
                if (persistImmediately) SaveIdCacheLocked();
            }
        }
        return (stm, gog);
    }

    public async Task<CachedUpstreamCheckResult> CheckSingleGameUpdateAsync(string gameId, bool includeHydraSources = true)
    {
        var invNode = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all"));
        var gamesArr = invNode?["games"]?.AsArray();
        var g = gamesArr?.OfType<JsonObject>().FirstOrDefault(x => string.Equals(x["id"]?.ToString(), gameId, StringComparison.OrdinalIgnoreCase));
        if (g == null)
            return new CachedUpstreamCheckResult { GameId = gameId, CheckedAtIso = DateTime.Now.ToString("s"), SummaryNote = "Game not found in installed library." };

        return await CheckGameRowInternalAsync(g, includeHydraSources, null, isBatchScan: false);
    }

    public async Task<object> ScanLibraryUpdatesAsync(string scope = "drmfree-and-gog", int maxGames = 80)
    {
        // scope: all | drmfree | gog | epic | drmfree-and-gog
        var invNode = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all"));
        var allRows = invNode?["games"]?.AsArray()?.OfType<JsonObject>().ToList() ?? new();

        var targets = allRows
            .Where(r =>
            {
                if (r["ignoreUpdates"]?.GetValue<bool>() == true) return false;
                string ch = r["channel"]?.ToString() ?? "";
                return scope.ToLowerInvariant() switch
                {
                    "drmfree" => ch == "DRM-Free",
                    "gog" => ch == "GOG",
                    "epic" => ch == "Epic",
                    "steam" => ch == "Steam",
                    "all" => true,
                    _ => ch is "DRM-Free" or "GOG" or "Epic"
                };
            })
            .OrderBy(r => r["upstream"] != null ? 1 : 0) // Unscanned titles first so successive scans sweep 100% of the library!
            .ThenByDescending(r =>
            {
                string ch = r["channel"]?.ToString() ?? "";
                string lv = r["localVersion"]?.ToString() ?? "";
                bool typedVer = ParseTypedVersion(lv).Family != VerFamily.None;
                if (ch == "GOG" && !string.IsNullOrEmpty(r["gogProductId"]?.ToString())) return 4;
                if (ch == "DRM-Free" && typedVer) return 4;
                if (ch == "Epic") return 3;
                if (typedVer) return 2;
                return 1;
            })
            .Take(Math.Clamp(maxGames, 1, 500))
            .ToList();

        // Pre-check Legendary Epic updates once in batch
        var legendaryMap = new Dictionary<string, (string OldVer, string NewVer)>(StringComparer.OrdinalIgnoreCase);
        if (scope.ToLowerInvariant() is "all" or "epic" or "drmfree-and-gog")
        {
            var legUpds = await _hydraParity.CheckLegendaryUpdatesListAsync();
            foreach (var lu in legUpds)
                legendaryMap[lu.AppName] = (lu.OldVersion, lu.NewVersion);
        }

        using var sem = new SemaphoreSlim(14, 14);
        var tasks = targets.Select(async row =>
        {
            await sem.WaitAsync();
            try { return await CheckGameRowInternalAsync(row, includeHydraSources: true, legendaryMap, isBatchScan: true); }
            finally { sem.Release(); }
        });

        var results = await Task.WhenAll(tasks);
        lock (_lock)
        {
            SaveIdCacheLocked();
            SaveScanCacheLocked();
        }
        int updatesFound = results.Count(r => r.UpdateAvailable);

        _runner.Log("Game Updater", $"Scanned {results.Length} installed game(s) ({scope}) -> {updatesFound} update(s) available.");
        return new
        {
            ok = true,
            scannedCount = results.Length,
            updatesFoundCount = updatesFound,
            scope,
            inventory = GetInstalledGamesUpdateInventory("all"),
            message = updatesFound > 0
                ? $"Found {updatesFound} game(s) with newer upstream builds/patches across {results.Length} scanned titles!"
                : $"Checked {results.Length} installed game(s) — all scanned builds match latest upstream releases!"
        };
    }

    private async Task<CachedUpstreamCheckResult> CheckGameRowInternalAsync(
        JsonObject g,
        bool includeHydraSources,
        Dictionary<string, (string OldVer, string NewVer)>? legendaryUpdates,
        bool isBatchScan = false)
    {
        string id = g["id"]?.ToString() ?? "";
        string name = g["name"]?.ToString() ?? "";
        string channel = g["channel"]?.ToString() ?? "DRM-Free";
        string installDir = g["installDir"]?.ToString() ?? "";
        string localVer = g["localVersion"]?.ToString() ?? "";
        string localDateStr = g["localBuildDate"]?.ToString() ?? "";
        DateTime.TryParse(localDateStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTime localBuildDt);
        bool hasLocalDt = !string.IsNullOrEmpty(localDateStr) && localBuildDt.Year >= 2005;
        bool isModernReEngineInstall = !string.IsNullOrEmpty(installDir) && Directory.Exists(installDir)
            && Directory.EnumerateFiles(installDir, "re_chunk_*.pak", SearchOption.TopDirectoryOnly).Any();
        bool isSteamApiDrmFree = channel == "DRM-Free" && !string.IsNullOrEmpty(installDir) && Directory.Exists(installDir) &&
            (Directory.Exists(Path.Combine(installDir, "steam_settings"))
             || File.Exists(Path.Combine(installDir, "steam_api64.dll"))
             || File.Exists(Path.Combine(installDir, "steam_api.dll"))
             || Directory.EnumerateFiles(installDir, "steam_api*.dll", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).Any());

        string existingStm = g["steamAppId"]?.ToString() ?? "";
        string existingGog = g["gogProductId"]?.ToString() ?? "";
        string gogBuildId = g["gogBuildId"]?.ToString() ?? "";
        bool gogGalaxyManaged = g["gogGalaxyManaged"]?.GetValue<bool>()
            ?? (!string.IsNullOrEmpty(gogBuildId) && (string.IsNullOrEmpty(installDir) || !ReadStandaloneGogDiskMetadata(installDir).HasOfflineGalaxyEmu));
        string epicAppName = g["epicAppName"]?.ToString() ?? "";
        string gitHubRepo = g["gitHubRepo"]?.ToString() ?? "";
        bool steamQueued = g["steamQueuedUpdate"]?.GetValue<bool>() ?? false;

        // Fast-path for Steam & Epic during batch scans (manifest & Legendary batch already authoritative)
        if (isBatchScan && string.IsNullOrWhiteSpace(gitHubRepo))
        {
            if (channel == "Steam")
            {
                var stmRes = new CachedUpstreamCheckResult
                {
                    GameId = id,
                    CheckedAtIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                    ResolvedSteamAppId = existingStm,
                    UpdateAvailable = steamQueued,
                    UpdateConfidence = steamQueued ? "update-ready" : "up-to-date",
                    LatestSource = "Steam CDN",
                    LatestVersion = steamQueued ? "Queued in Steam" : localVer,
                    SummaryNote = steamQueued ? "Steam appmanifest flags a pending download/update." : $"Up to date ({localVer} via Steam)."
                };
                lock (_lock) { _scanCache[id] = stmRes; }
                return stmRes;
            }
            if (channel == "Epic" && legendaryUpdates != null)
            {
                bool hasLeg = !string.IsNullOrEmpty(epicAppName) && legendaryUpdates.TryGetValue(epicAppName, out var lh);
                var epRes = new CachedUpstreamCheckResult
                {
                    GameId = id,
                    CheckedAtIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                    UpdateAvailable = hasLeg,
                    UpdateConfidence = hasLeg ? "update-ready" : "up-to-date",
                    LatestSource = "Epic / Legendary CDN",
                    LatestVersion = hasLeg ? legendaryUpdates[epicAppName].NewVer : localVer,
                    SummaryNote = hasLeg
                        ? $"Epic update available ({legendaryUpdates[epicAppName].OldVer} -> {legendaryUpdates[epicAppName].NewVer}) via headless Legendary."
                        : $"Up to date ({localVer} via Epic)."
                };
                if (hasLeg)
                {
                    epRes.Candidates.Add(new UpstreamUpdateCandidate
                    {
                        SourceName = "Legendary (Headless Epic CDN)",
                        Kind = "legendary-epic",
                        ReleaseTitle = $"{name} ({epRes.LatestVersion})",
                        DetectedVersion = epRes.LatestVersion,
                        IsNewerThanLocal = true,
                        NewerReason = epRes.SummaryNote,
                        Links = new List<UpstreamLinkOption> { new() { Uri = $"legendary://update/{epicAppName}", Label = "1-Click Headless Legendary Update", IsDirectInApp = true } }
                    });
                }
                lock (_lock) { _scanCache[id] = epRes; }
                return epRes;
            }
        }

        bool needStmLookup = !isBatchScan || ((channel is "DRM-Free" or "GOG") && string.IsNullOrEmpty(existingStm));
        bool needGogLookup = !isBatchScan || (channel == "GOG" && string.IsNullOrEmpty(existingGog)) || (channel == "DRM-Free" && string.IsNullOrEmpty(existingStm) && string.IsNullOrEmpty(existingGog));
        var (steamId, gogId) = await ResolveStoreIdsForTitleAsync(id, name, existingStm, existingGog, needStmLookup, needGogLookup, persistImmediately: !isBatchScan);

        var res = new CachedUpstreamCheckResult
        {
            GameId = id,
            CheckedAtIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            ResolvedSteamAppId = steamId,
            ResolvedGogId = gogId
        };

        var candidates = new List<UpstreamUpdateCandidate>();

        // 0. Steam manifest already flagged Update Queued
        if (channel == "Steam" && steamQueued)
        {
            res.UpdateAvailable = true;
            res.UpdateConfidence = "update-ready";
            res.LatestSource = "Steam CDN";
            res.LatestVersion = "Queued in Steam";
            res.SummaryNote = "Steam appmanifest flags a pending download/update.";
        }

        // 1. Legendary Headless Epic Update Check
        if (channel == "Epic" && !string.IsNullOrEmpty(epicAppName) && legendaryUpdates != null && legendaryUpdates.TryGetValue(epicAppName, out var legHit))
        {
            res.UpdateAvailable = true;
            res.UpdateConfidence = "update-ready";
            res.LatestVersion = legHit.NewVer;
            res.LatestSource = "Epic / Legendary CDN";
            res.SummaryNote = $"Epic update available ({legHit.OldVer} -> {legHit.NewVer}) via headless Legendary.";
            candidates.Add(new UpstreamUpdateCandidate
            {
                SourceName = "Legendary (Headless Epic CDN)",
                Kind = "legendary-epic",
                ReleaseTitle = $"{name} ({legHit.NewVer})",
                DetectedVersion = legHit.NewVer,
                IsNewerThanLocal = true,
                NewerReason = $"Installed {legHit.OldVer} < Epic CDN {legHit.NewVer}",
                Links = new List<UpstreamLinkOption> { new() { Uri = $"legendary://update/{epicAppName}", Label = "1-Click Headless Legendary Update", IsDirectInApp = true } }
            });
        }

        // 2. GitHub Releases Official API (if open-source / custom repo linked)
        if (!string.IsNullOrWhiteSpace(gitHubRepo) && gitHubRepo.Contains('/'))
        {
            try
            {
                string? ghJson = await GitHubReleasesClient.GetJsonWithEtagAsync($"https://api.github.com/repos/{gitHubRepo.Trim().Trim('/')}/releases/latest");
                var gh = !string.IsNullOrWhiteSpace(ghJson) ? JsonNode.Parse(ghJson) : null;
                string tag = (gh?["tag_name"]?.ToString() ?? "").Trim();
                string pub = gh?["published_at"]?.ToString() ?? "";
                if (pub.Length >= 10) pub = pub[..10];
                string cleanTag = tag.TrimStart('v', 'V');
                int? cmp = CompareGameVersions(cleanTag, localVer);
                bool newer = cmp == 1 || (cmp == null && !string.IsNullOrEmpty(cleanTag) && !string.Equals(cleanTag, localVer.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase));

                var ghLinks = new List<UpstreamLinkOption>();
                if (gh?["assets"] is JsonArray assets)
                {
                    foreach (var a in assets.OfType<JsonObject>())
                    {
                        string an = a["name"]?.ToString() ?? "";
                        string dl = a["browser_download_url"]?.ToString() ?? "";
                        if (!string.IsNullOrEmpty(dl) && !Regex.IsMatch(an, @"(?i)(linux|macos|darwin|arm64|\.AppImage|\.dmg|\.tar\.gz)"))
                            ghLinks.Add(new UpstreamLinkOption { Uri = dl, Label = $"GitHub Asset: {an}", IsDirectInApp = true });
                    }
                }
                if (ghLinks.Count > 0 || !string.IsNullOrEmpty(tag))
                {
                    candidates.Add(new UpstreamUpdateCandidate
                    {
                        SourceName = $"GitHub ({gitHubRepo})",
                        Kind = "github-release",
                        ReleaseTitle = gh?["name"]?.ToString() ?? tag,
                        DetectedVersion = cleanTag,
                        PublishedDate = pub,
                        IsNewerThanLocal = newer,
                        NewerReason = newer ? $"GitHub latest {cleanTag} > local {localVer}" : "Matches local version",
                        Links = ghLinks
                    });
                    if (newer)
                    {
                        res.UpdateAvailable = true;
                        res.UpdateConfidence = "update-ready";
                        res.LatestVersion = cleanTag;
                        res.LatestDate = pub;
                        res.LatestSource = $"GitHub ({gitHubRepo})";
                        res.SummaryNote = $"New GitHub release v{cleanTag} ({pub}) ready for 1-click in-place update.";
                    }
                }
            }
            catch { }
        }

        // 3. GOG Official Public Content-System Builds API (works for ALL GOG games + DRM-free titles on GOG!)
        if (!string.IsNullOrEmpty(gogId))
        {
            try
            {
                string gogJson = await HttpGetFastAsync($"https://content-system.gog.com/products/{gogId}/os/windows/builds?generation=2", 5500);
                var gogRoot = JsonNode.Parse(gogJson);
                var mainBuilds = gogRoot?["items"]?.AsArray()?.OfType<JsonObject>()
                    .Where(b => b["branch"] == null || string.IsNullOrEmpty(b["branch"]?.ToString()))
                    .OrderByDescending(b => b["date_published"]?.ToString() ?? "", StringComparer.Ordinal)
                    .ToList();
                var latestB = mainBuilds?.FirstOrDefault();
                if (latestB != null)
                {
                    string remBuildId = latestB["build_id"]?.ToString() ?? "";
                    string remVer = (latestB["version_name"]?.ToString() ?? "").Trim();
                    string remDate = latestB["date_published"]?.ToString() ?? "";
                    if (remDate.Length >= 10) remDate = remDate[..10];
                    if (!string.IsNullOrEmpty(remBuildId)) res.ResolvedGogBuildId = remBuildId;

                    bool newerGog = false;
                    string reason = "";
                    if (channel == "GOG" && !string.IsNullOrEmpty(gogBuildId) && !string.IsNullOrEmpty(remBuildId))
                    {
                        if (!string.Equals(gogBuildId, remBuildId, StringComparison.OrdinalIgnoreCase))
                        {
                            newerGog = true;
                            reason = $"Installed GOG build {gogBuildId} -> Latest build {remBuildId} ({remVer})";
                        }
                        else if (!string.IsNullOrEmpty(remVer))
                        {
                            localVer = remVer;
                            res.SummaryNote = $"Up to date (GOG Build {gogBuildId} matches latest {remVer}).";
                        }
                    }
                    else if (!string.IsNullOrEmpty(remVer))
                    {
                        int? cmp = CompareGameVersions(remVer, localVer);
                        if (cmp == 1)
                        {
                            newerGog = true;
                            reason = $"GOG Windows build v{remVer} > Installed {localVer}";
                        }
                    }

                    if (!string.IsNullOrEmpty(remVer) && string.IsNullOrEmpty(res.LatestVersion))
                    {
                        res.LatestVersion = remVer;
                        res.LatestDate = remDate;
                        res.LatestSource = "GOG Official Builds API";
                    }

                    if (newerGog)
                    {
                        res.UpdateAvailable = true;
                        res.UpdateConfidence = (channel == "GOG" && gogGalaxyManaged) ? "update-ready" : "patch-announced";
                        res.LatestVersion = string.IsNullOrEmpty(remVer) ? $"Build {remBuildId}" : remVer;
                        res.LatestDate = remDate;
                        res.LatestSource = "GOG Official Builds API";
                        res.SummaryNote = (channel == "GOG" && !gogGalaxyManaged)
                            ? $"{reason} (Standalone DRM-Free GOG install — select a 1-Click Hydra archive below or apply a local GOG patch)."
                            : reason;
                        if (channel == "GOG")
                        {
                            candidates.Add(new UpstreamUpdateCandidate
                            {
                                SourceName = gogGalaxyManaged ? "GOG Galaxy Official Updater" : "GOG Galaxy Client (If Owned on Account)",
                                Kind = gogGalaxyManaged ? "gog-official" : "gog-client-unmanaged",
                                ReleaseTitle = $"{name} GOG Build {remVer} ({remDate})",
                                DetectedVersion = remVer,
                                PublishedDate = remDate,
                                IsNewerThanLocal = true,
                                NewerReason = reason,
                                Links = new List<UpstreamLinkOption>
                                {
                                    new()
                                    {
                                        Uri = $"goggalaxy://openGameView/{gogId}",
                                        Label = gogGalaxyManaged ? "Open in GOG Galaxy to Patch" : "Open GOG Galaxy (Account Ownership Required)",
                                        IsDirectInApp = false
                                    }
                                }
                            });
                        }
                    }
                }
            }
            catch { }
        }

        // 4. Steam Official Developer Patchnotes Feed (ISteamNews/GetNewsForApp — filtered to official steam_community_announcements so blog noise never evicts real patch notes)
        if (!string.IsNullOrEmpty(steamId) && channel != "Steam")
        {
            try
            {
                string newsJson = await HttpGetFastAsync($"https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid={steamId}&feeds=steam_community_announcements&count=12&maxlength=240", 5000);
                var newsArr = JsonNode.Parse(newsJson)?["appnews"]?["newsitems"]?.AsArray();
                if (newsArr != null)
                {
                    foreach (var ni in newsArr.OfType<JsonObject>())
                    {
                        int feedType = ni["feed_type"]?.GetValue<int>() ?? 0;
                        if (feedType != 1) continue; // Official developer announcements only
                        string nTitle = ni["title"]?.ToString() ?? "";
                        bool hasPatchTag = ni["tags"] is JsonArray ta && ta.Any(t => string.Equals(t?.ToString(), "patchnotes", StringComparison.OrdinalIgnoreCase));
                        bool looksLikePatch = hasPatchTag || Regex.IsMatch(nTitle, @"(?i)\b(patch|update|hotfix|changelog|release\s*notes|bugfix|v\d+\.\d+)\b");
                        if (!looksLikePatch) continue;

                        long unix = ni["date"]?.GetValue<long>() ?? 0;
                        if (unix <= 0) continue;
                        var patchDt = DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
                        res.OfficialPatchTitle = nTitle;
                        res.OfficialPatchDate = patchDt.ToString("yyyy-MM-dd");
                        res.OfficialPatchUrl = ni["url"]?.ToString() ?? $"https://store.steampowered.com/news/app/{steamId}";

                        string patchVer = ExtractVersionFromText(nTitle);
                        int? cmp = !string.IsNullOrEmpty(patchVer) ? CompareGameVersions(patchVer, localVer) : null;
                        if (cmp == 1)
                        {
                            res.UpdateAvailable = true;
                            if (res.UpdateConfidence != "update-ready") res.UpdateConfidence = "patch-announced";
                            res.LatestVersion = patchVer;
                            res.LatestDate = res.OfficialPatchDate;
                            res.LatestSource = "Official Developer Patch Notes";
                            res.SummaryNote = $"Developer released '{nTitle}' (v{patchVer} on {res.OfficialPatchDate}) > local {localVer}.";
                        }
                        else if (cmp == null && hasLocalDt && patchDt > localBuildDt.AddDays(10) && !localVer.StartsWith("v", StringComparison.OrdinalIgnoreCase) && ParseTypedVersion(localVer).Family == VerFamily.None)
                        {
                            res.UpdateAvailable = true;
                            if (res.UpdateConfidence != "update-ready") res.UpdateConfidence = "patch-announced";
                            if (string.IsNullOrEmpty(res.LatestVersion)) res.LatestVersion = string.IsNullOrEmpty(patchVer) ? nTitle : patchVer;
                            res.LatestDate = res.OfficialPatchDate;
                            res.LatestSource = "Official Developer Patch Notes";
                            res.SummaryNote = $"Official patch '{nTitle}' ({res.OfficialPatchDate}) is newer than your local build ({localDateStr}).";
                        }
                        break;
                    }
                }
            }
            catch { }
        }

        // 5. Hydra 24-Source Cloud Catalog + Custom JSON Feeds (Actionable 1-Click DRM-Free Download & In-Place Patch Candidates!)
        bool shouldQueryHydra = includeHydraSources && (!isBatchScan || channel == "DRM-Free" || (channel == "GOG" && res.UpdateAvailable));
        if (shouldQueryHydra && (channel is "DRM-Free" or "GOG" || !string.IsNullOrEmpty(steamId)))
        {
            try
            {
                object hydraRes;
                if (!string.IsNullOrEmpty(steamId))
                {
                    var hTask = _hydraSteam.GetHydraGameDownloadSourcesAsync("steam", steamId, name);
                    var completed = await Task.WhenAny(hTask, Task.Delay(isBatchScan ? 6000 : 12000));
                    hydraRes = completed == hTask ? await hTask : new { ok = true, options = _hydraParity.MatchCustomJsonSourcesForGame(name, 30) };
                }
                else
                {
                    hydraRes = new { ok = true, options = _hydraParity.MatchCustomJsonSourcesForGame(name, 30) };
                }

                var hNode = JsonSerializer.SerializeToNode(hydraRes);
                var opts = hNode?["options"]?.AsArray();
                if (opts != null)
                {
                    foreach (var opt in opts.OfType<JsonObject>())
                    {
                        string dlTitle = opt["title"]?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(dlTitle)) continue;

                        // Guard against cross-generation remake vs. classic title collisions (e.g. Resident Evil 4 (2023) RE Engine vs Resident Evil 4 (2005) Ultimate HD)
                        var yearTagMatch = Regex.Match(dlTitle, @"\((19[89]\d|20[0-2]\d)(?:\s*[,/]\s*[^)\d][^)]*)?\)");
                        if (yearTagMatch.Success && int.TryParse(yearTagMatch.Groups[1].Value, out int candReleaseYear))
                        {
                            if (hasLocalDt && localBuildDt.Year >= 2019 && (localBuildDt.Year - candReleaseYear) >= 6)
                                continue;
                            if (isModernReEngineInstall && candReleaseYear <= 2016)
                                continue;
                            if (hasLocalDt && localBuildDt.Year <= 2014 && (candReleaseYear - localBuildDt.Year) >= 6)
                                continue;
                        }
                        if (isModernReEngineInstall && Regex.IsMatch(dlTitle, @"(?i)\b(ultimate\s+hd\s+edition|hd\s+project|biohazard\s+4.*2005)\b"))
                            continue;

                        string srcName = opt["sourceName"]?.ToString() ?? "Hydra Source";
                        string fileSize = opt["fileSize"]?.ToString() ?? "";
                        string uploadDate = opt["uploadDate"]?.ToString() ?? "";
                        string? pwd = opt["password"]?.ToString();
                        string candVer = ExtractVersionFromText(dlTitle);
                        bool isPatchOnly = IsDeltaPatchCandidate("hydra", dlTitle, false);

                        int? cmp = !string.IsNullOrEmpty(candVer) ? CompareGameVersions(candVer, localVer) : null;
                        bool isNewer = false;
                        string reason = "";

                        if (cmp == 1)
                        {
                            isNewer = true;
                            reason = $"v{candVer} > Installed {localVer}";
                        }
                        else if (cmp == null && !string.IsNullOrEmpty(candVer) && !string.IsNullOrEmpty(res.OfficialPatchDate)
                                 && ParseTypedVersion(localVer).Family == VerFamily.None
                                 && DateTime.TryParse(uploadDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var upDt)
                                 && hasLocalDt && upDt > localBuildDt.AddDays(14))
                        {
                            isNewer = true;
                            reason = $"Uploaded {uploadDate} ({candVer}) > Local build ({localDateStr})";
                        }

                        var linkOpts = new List<UpstreamLinkOption>();
                        if (opt["links"] is JsonArray la)
                        {
                            foreach (var lk in la.OfType<JsonObject>())
                            {
                                string u = lk["uri"]?.ToString() ?? "";
                                if (string.IsNullOrEmpty(u)) continue;
                                bool isMag = lk["isMagnet"]?.GetValue<bool>() ?? u.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);
                                bool isPix = lk["isPixeldrain"]?.GetValue<bool>() ?? u.Contains("pixeldrain", StringComparison.OrdinalIgnoreCase);
                                bool isGof = lk["isGofile"]?.GetValue<bool>() ?? u.Contains("gofile", StringComparison.OrdinalIgnoreCase);
                                bool isFf = u.Contains("fuckingfast", StringComparison.OrdinalIgnoreCase);
                                bool isBuzz = Regex.IsMatch(u, @"(?i)(buzzheavier\.com|bzzhr\.|bhvr\.cc)");
                                bool isMf = u.Contains("mediafire.com", StringComparison.OrdinalIgnoreCase);
                                bool debCached = lk["debridCached"]?.GetValue<bool>() ?? false;
                                string lbl = lk["label"]?.ToString() ?? (isMag ? "Magnet / Torrent" : "Direct Hoster");
                                linkOpts.Add(new UpstreamLinkOption
                                {
                                    Uri = u,
                                    Label = lbl,
                                    IsMagnet = isMag,
                                    DebridCached = debCached,
                                    IsDirectInApp = isMag || isPix || isGof || isFf || isBuzz || isMf || debCached || u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || u.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) || u.EndsWith(".rar", StringComparison.OrdinalIgnoreCase)
                                });
                            }
                        }
                        if (linkOpts.Count == 0) continue;

                        var candObj = new UpstreamUpdateCandidate
                        {
                            SourceName = srcName,
                            Kind = isPatchOnly ? "hydra-patch" : "hydra-full",
                            ReleaseTitle = dlTitle,
                            DetectedVersion = candVer,
                            PublishedDate = uploadDate,
                            FileSize = fileSize,
                            IsPatchOnly = isPatchOnly,
                            IsNewerThanLocal = isNewer,
                            NewerReason = isNewer ? reason : (cmp == 0 ? "Same as installed version" : ""),
                            Password = pwd,
                            Links = linkOpts
                        };
                        var smCap = ClassifySmartDeltaCapability(candObj);
                        candObj.SupportsSmartDelta = smCap.Supported;
                        candObj.SmartDeltaMode = smCap.Mode;
                        candidates.Add(candObj);
                    }
                }
            }
            catch { }
        }

        // 5B. Live Standalone Scene & GOG Delta-Patch Torrent Indexer (RUNE / TENOKE / ElAmigos / CODEX / GOG Patch < 12 GB!)
        if (shouldQueryHydra && (channel == "DRM-Free" || (channel == "GOG" && !gogGalaxyManaged)))
        {
            try
            {
                var scenePatches = await QueryStandaloneDeltaPatchTorrentsAsync(name, localVer, isBatchScan);
                foreach (var sp in scenePatches)
                    candidates.Add(sp);
            }
            catch { }
        }

        // 5C. Filter multi-game anthology & cross-store wrapper false positives and derive clean verdict
        var allDetectedVers = candidates.Select(c => c.DetectedVersion ?? "").Where(v => !string.IsNullOrEmpty(v)).ToList();
        foreach (var cand in candidates)
        {
            if (cand.IsNewerThanLocal && IsFalsePositiveCandidateForGame(name, localVer, isSteamApiDrmFree, cand.SourceName, cand.ReleaseTitle, cand.DetectedVersion, allDetectedVers))
            {
                cand.IsNewerThanLocal = false;
                cand.NewerReason = "";
            }
        }

        if (channel is "DRM-Free" or "GOG")
        {
            foreach (var cand in candidates.Where(c => c.IsNewerThanLocal && !string.Equals(c.Kind, "gog-client-unmanaged", StringComparison.OrdinalIgnoreCase)))
            {
                res.UpdateAvailable = true;
                res.UpdateConfidence = "update-ready";
                if (string.IsNullOrEmpty(res.LatestVersion)
                    || (cand.IsPatchOnly && !Regex.IsMatch(res.SummaryNote ?? "", @"(?i)Delta Patch"))
                    || CompareGameVersions(cand.DetectedVersion, res.LatestVersion) == 1)
                {
                    if (!string.IsNullOrEmpty(cand.DetectedVersion)) res.LatestVersion = cand.DetectedVersion;
                    if (!string.IsNullOrEmpty(cand.PublishedDate)) res.LatestDate = cand.PublishedDate;
                    res.LatestSource = cand.SourceName;
                    res.SummaryNote = cand.IsPatchOnly
                        ? $"{cand.SourceName} has Delta Patch v{cand.DetectedVersion} ({cand.FileSize}) ready for 1-click in-place patching (Installed: {localVer})."
                        : (cand.SupportsSmartDelta
                            ? $"{cand.SourceName} has v{cand.DetectedVersion} ({cand.FileSize}) — Smart Changed-Files-Only Delta Sync ready (Installed: {localVer})."
                            : $"{cand.SourceName} has Full Build v{cand.DetectedVersion} ({cand.FileSize}) — full re-download required (not a delta patch; Installed: {localVer}).");
                }
            }
        }

        res.Candidates = candidates
            .OrderByDescending(c => c.IsNewerThanLocal)
            .ThenByDescending(c => !string.Equals(c.Kind, "gog-client-unmanaged", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(c => c.IsPatchOnly)
            .ThenByDescending(c => c.SupportsSmartDelta)
            .ThenByDescending(c => c.Links.Any(l => l.DebridCached || (!l.IsMagnet && l.IsDirectInApp)))
            .ThenByDescending(c => c.PublishedDate)
            .Take(25)
            .ToList();

        if (!res.UpdateAvailable && string.IsNullOrEmpty(res.SummaryNote))
        {
            res.SummaryNote = !string.IsNullOrEmpty(res.LatestVersion)
                ? $"Up to date ({localVer} matches upstream {res.LatestVersion})."
                : $"Installed ({localVer}) — no newer upstream patch flagged.";
        }

        lock (_lock)
        {
            _scanCache[id] = res;
            if (!isBatchScan) SaveScanCacheLocked();
        }
        return res;
    }

    // =========================================================================
    // 3. 6-STAGE ATOMIC SAVE & HDR MOD SHIELD IN-PLACE DRM-FREE PATCHER
    // =========================================================================
    private static bool IsSafeGameDirectoryForInPlaceUpgrade(string? dir, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            reason = "Target game directory does not exist on disk.";
            return false;
        }
        string full = Path.GetFullPath(dir).TrimEnd('\\', '/');
        string root = Path.GetPathRoot(full)?.TrimEnd('\\', '/') ?? "";
        if (full.Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Safety Guard: Refusing in-place extraction into a drive root.";
            return false;
        }
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (full.StartsWith(winDir, StringComparison.OrdinalIgnoreCase)
            || full.Equals(pf, StringComparison.OrdinalIgnoreCase)
            || full.Equals(pf86, StringComparison.OrdinalIgnoreCase)
            || full.Equals(ProcessRunner.GameToolsDir.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            reason = $"Safety Guard: Refusing in-place modification of protected system directory '{full}'.";
            return false;
        }
        return true;
    }

    private static bool IsAnyProcessRunningInsideDirectory(string installDir, out string runningExe)
    {
        runningExe = "";
        string prefix = Path.GetFullPath(installDir).TrimEnd('\\', '/') + "\\";
        var allProcs = Process.GetProcesses();
        try
        {
            foreach (var p in allProcs)
            {
                try
                {
                    string? fn = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(fn) && fn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        runningExe = Path.GetFileName(fn);
                        return true;
                    }
                }
                catch { }
            }
        }
        finally
        {
            foreach (var p in allProcs) { try { p.Dispose(); } catch { } }
        }
        return false;
    }

    public async Task<object> StartRemoteInPlaceUpdateAsync(
        string gameId,
        string downloadUri,
        string? targetVersion = null,
        string? sourceLabel = null)
    {
        var invNode = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all"));
        var g = invNode?["games"]?.AsArray()?.OfType<JsonObject>()
            .FirstOrDefault(x => string.Equals(x["id"]?.ToString(), gameId, StringComparison.OrdinalIgnoreCase));
        if (g == null) return new { ok = false, message = "Installed game not found." };

        string gameName = g["name"]?.ToString() ?? "Game";
        string installDir = g["installDir"]?.ToString() ?? "";
        string prevVer = g["localVersion"]?.ToString() ?? "";
        string newVer = !string.IsNullOrWhiteSpace(targetVersion) ? targetVersion! : "Updated";

        if (!IsSafeGameDirectoryForInPlaceUpgrade(installDir, out string dirErr))
            return new { ok = false, message = dirErr };
        if (IsAnyProcessRunningInsideDirectory(installDir, out string runningExe))
            return new { ok = false, message = $"Close '{runningExe}' first before updating '{gameName}' in-place." };

        if (TryClassifyLauncherProtocolUri(downloadUri, out string protoScheme))
        {
            // Clean up any empty leftover staging folder if one was created previously
            string staleStage = Path.Combine(installDir, ".ucc-update-dl");
            try
            {
                if (Directory.Exists(staleStage) && !Directory.EnumerateFileSystemEntries(staleStage).Any())
                    Directory.Delete(staleStage, false);
            }
            catch { }

            if (protoScheme == "legendary" && downloadUri.StartsWith("legendary://update/", StringComparison.OrdinalIgnoreCase))
            {
                string appName = downloadUri["legendary://update/".Length..];
                return _hydraParity.EnqueueLegendaryUpdate(appName, gameName);
            }

            bool hasShieldable = (g["protectedBadges"] as JsonArray)?.Count > 0;
            if (protoScheme == "goggalaxy")
            {
                string galaxyExe = UniversalPlatformResolver.ResolveGogGalaxyExe();
                if (string.IsNullOrEmpty(galaxyExe) || !File.Exists(galaxyExe))
                {
                    return new
                    {
                        ok = false,
                        message = $"GOG Galaxy is not installed on this PC. Click 'Check Upstream Builds & Sources Now' on '{gameName}' to use a 1-Click Hydra DRM-Free archive, or apply a local GOG patch installer below."
                    };
                }
                if (hasShieldable)
                {
                    try { await CreateStandaloneModAndConfigShieldAsync(gameId); } catch { }
                }
                _runner.LaunchDetached(downloadUri);
                bool gogManaged = g["gogGalaxyManaged"]?.GetValue<bool>() ?? false;
                return new
                {
                    ok = true,
                    launchedExternalUpdater = true,
                    gogGalaxyManaged = gogManaged,
                    message = gogManaged
                        ? $"Opened '{gameName}' in GOG Galaxy to install v{newVer} (Save & HDR Mod Shield armed)."
                        : $"Opened GOG Galaxy for '{gameName}'. Note: '{installDir}' is a standalone offline DRM-Free GOG copy — if your GOG account doesn't manage this folder, pick a 1-Click Hydra DRM-Free archive in Patcher instead!"
                };
            }

            if (protoScheme == "steam")
            {
                string steamExe = UniversalPlatformResolver.ResolveSteamExe();
                if (string.IsNullOrEmpty(steamExe) || !File.Exists(steamExe))
                    return new { ok = false, message = $"Steam client is not installed on this PC — cannot open '{downloadUri}'." };
                if (hasShieldable)
                {
                    try { await CreateStandaloneModAndConfigShieldAsync(gameId); } catch { }
                }
                _runner.LaunchDetached(downloadUri);
                return new
                {
                    ok = true,
                    launchedExternalUpdater = true,
                    message = $"Opened Steam updater for '{gameName}' (Save & HDR Mod Shield armed)."
                };
            }
        }

        if (!downloadUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !downloadUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && !downloadUri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            return new
            {
                ok = false,
                message = $"Unsupported update URI scheme in '{downloadUri}'. Expected direct HTTP/HTTPS, magnet, legendary://, goggalaxy://, or steam://."
            };
        }

        string downloadStageRoot = Path.Combine(installDir, ".ucc-update-dl");
        Directory.CreateDirectory(downloadStageRoot);

        var upgJob = new InPlaceUpgradeJobStatus
        {
            GameId = gameId,
            GameName = gameName,
            InstallDir = installDir,
            TargetVersion = newVer,
            SourceLabel = sourceLabel ?? "Hydra / Upstream",
            Phase = "Downloading",
            Detail = "Resolving & downloading update package..."
        };
        _upgradeJobs[upgJob.Id] = upgJob;

        object dlResult;
        if (downloadUri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) || downloadUri.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        {
            upgJob.Detail = "Smart BitTorrent Piece-Hash Delta Sync (reusing unchanged local files)...";
            dlResult = await _hydraParity.StartSmartTorrentOrDebridAsync(downloadUri, $"{gameName} ({newVer})", downloadStageRoot, null, autoInstall: true, forceMode: null, localSeedSourceDir: installDir);
        }
        else
        {
            // Try HTTP Range .ZIP Central-Directory Smart Delta FIRST (downloads ONLY changed files verified by CRC-32!)
            var smartZip = await _hydraParity.TryStartSmartZipRangeDeltaDownloadAsync(downloadUri, $"{gameName} ({newVer})", installDir, downloadStageRoot);
            if (smartZip.Supported && smartZip.AlreadyIdentical)
            {
                upgJob.Phase = "Completed";
                upgJob.ProgressPct = 100;
                upgJob.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
                upgJob.Detail = smartZip.Reason;
                lock (_lock)
                {
                    if (!string.IsNullOrWhiteSpace(newVer) && newVer != "Updated")
                        _ledger.StampedVersions[gameId] = newVer;
                    if (_scanCache.TryGetValue(gameId, out var sc))
                    {
                        sc.UpdateAvailable = false;
                        sc.UpdateConfidence = "up-to-date";
                        sc.SummaryNote = $"Verified identical via ZIP CRC-32 ({newVer}).";
                    }
                    SaveLedgerLocked();
                    SaveScanCacheLocked();
                }
                try { if (Directory.Exists(downloadStageRoot) && !Directory.EnumerateFileSystemEntries(downloadStageRoot).Any()) Directory.Delete(downloadStageRoot, false); } catch { }
                return new
                {
                    ok = true,
                    alreadyIdentical = true,
                    smartZipDelta = true,
                    upgradeJob = upgJob,
                    message = $"CRC-32 Smart Check: All {smartZip.TotalFiles} files in '{gameName}' already match v{newVer} byte-for-byte — 0 MB downloaded, marked Up-to-Date!"
                };
            }

            if (smartZip.Supported && smartZip.Job != null)
            {
                double dlMb = Math.Round(smartZip.ChangedCompBytes / (1024.0 * 1024.0), 1);
                double fullMb = Math.Round(smartZip.FullArchiveBytes / (1024.0 * 1024.0), 1);
                int savedPct = smartZip.FullArchiveBytes > 0 ? (int)Math.Round((1.0 - (double)smartZip.ChangedCompBytes / smartZip.FullArchiveBytes) * 100.0) : 0;
                upgJob.Detail = $"Smart ZIP Delta: fetching only {smartZip.ChangedFiles}/{smartZip.TotalFiles} changed files ({dlMb} MB vs {fullMb} MB — {savedPct}% saved)!";
                upgJob.LinkedHydraJobId = smartZip.Job.Id;
                _hydraParity.AttachInPlaceUpgradeCallback(smartZip.Job.Id, async (hydraJob, completedPath) =>
                {
                    hydraJob.Status = "Extracting";
                    var res = await ApplyLocalArchiveOrFolderInPlaceInternalAsync(upgJob, prevVer, completedPath, cleanupDownloadedSource: true);
                    var rNode = JsonSerializer.SerializeToNode(res);
                    bool ok = rNode?["ok"]?.GetValue<bool>() ?? false;
                    hydraJob.Status = ok ? (upgJob.Phase == "ReadyForPatchInstaller" ? "ReadyToInstallSetup" : "Completed") : "Error";
                    if (!ok) hydraJob.Error = rNode?["message"]?.ToString() ?? "In-place patch failed.";
                    hydraJob.CompletedUtc = DateTime.UtcNow;
                });
                return new
                {
                    ok = true,
                    smartZipDelta = true,
                    upgradeJob = upgJob,
                    message = $"Smart ZIP Delta Patch started for '{gameName}': downloading ONLY {smartZip.ChangedFiles}/{smartZip.TotalFiles} changed files ({dlMb} MB instead of {fullMb} MB — saved {savedPct}%!) with Save + HDR Mod Shield!"
                };
            }

            dlResult = await _hydraParity.ResolveAndStartDirectOrHosterDownloadAsync(downloadUri, $"{gameName} ({newVer})", downloadStageRoot, autoInstall: true);
        }

        var dlNode = JsonSerializer.SerializeToNode(dlResult);
        if (dlNode?["ok"]?.GetValue<bool>() != true)
        {
            upgJob.Phase = "Error";
            upgJob.IsError = true;
            upgJob.Detail = dlNode?["message"]?.ToString() ?? "Download could not be started automatically.";
            return dlResult;
        }

        var jobIds = new List<string>();
        if (dlNode["job"]?["id"] != null) jobIds.Add(dlNode["job"]!["id"]!.ToString());
        if (dlNode["jobs"] is JsonArray ja)
        {
            foreach (var jEl in ja.OfType<JsonObject>())
                if (jEl["id"] != null) jobIds.Add(jEl["id"]!.ToString());
        }

        if (jobIds.Count > 0)
        {
            string primaryJobId = jobIds[0];
            upgJob.LinkedHydraJobId = primaryJobId;
            _hydraParity.AttachInPlaceUpgradeCallback(primaryJobId, async (hydraJob, completedPath) =>
            {
                hydraJob.Status = "Extracting";
                var res = await ApplyLocalArchiveOrFolderInPlaceInternalAsync(upgJob, prevVer, completedPath, cleanupDownloadedSource: true);
                var rNode = JsonSerializer.SerializeToNode(res);
                bool ok = rNode?["ok"]?.GetValue<bool>() ?? false;
                hydraJob.Status = ok ? (upgJob.Phase == "ReadyForPatchInstaller" ? "ReadyToInstallSetup" : "Completed") : "Error";
                if (!ok) hydraJob.Error = rNode?["message"]?.ToString() ?? "In-place patch failed.";
                hydraJob.CompletedUtc = DateTime.UtcNow;
            });
        }

        return new
        {
            ok = true,
            upgradeJob = upgJob,
            download = dlResult,
            message = $"Started safe in-place update for '{gameName}' -> v{newVer} (Save + HDR Mod Shield armed)!"
        };
    }

    public async Task<object> ApplyLocalArchiveOrFolderInPlaceAsync(
        string gameId,
        string archiveOrFolderPath,
        string? targetVersion = null)
    {
        var invNode = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all"));
        var g = invNode?["games"]?.AsArray()?.OfType<JsonObject>()
            .FirstOrDefault(x => string.Equals(x["id"]?.ToString(), gameId, StringComparison.OrdinalIgnoreCase));
        if (g == null) return new { ok = false, message = "Installed game not found." };

        string gameName = g["name"]?.ToString() ?? "Game";
        string installDir = g["installDir"]?.ToString() ?? "";
        string prevVer = g["localVersion"]?.ToString() ?? "";
        string detectedVer = !string.IsNullOrWhiteSpace(targetVersion)
            ? targetVersion!
            : ExtractVersionFromText(Path.GetFileName(archiveOrFolderPath));
        if (string.IsNullOrWhiteSpace(detectedVer)) detectedVer = "Patched";

        var upgJob = new InPlaceUpgradeJobStatus
        {
            GameId = gameId,
            GameName = gameName,
            InstallDir = installDir,
            TargetVersion = detectedVer,
            SourceLabel = "Local Patch / Archive",
            Phase = "BackingUpShield"
        };
        _upgradeJobs[upgJob.Id] = upgJob;

        return await ApplyLocalArchiveOrFolderInPlaceInternalAsync(upgJob, prevVer, archiveOrFolderPath, cleanupDownloadedSource: false);
    }

    private sealed class ShieldCaptureSummary
    {
        public string ShieldDir { get; init; } = "";
        public List<string> ProtectedModRelPaths { get; } = new();
        public List<ShieldedUpscalerEntry> ProtectedUpscalers { get; } = new();
        public List<string> ProtectedConfigRelPaths { get; } = new();
        public List<string> ProtectedSaveRelPaths { get; } = new();
        public List<string> RollbackBinRelPaths { get; } = new();
        public bool HasEverestOrigExe { get; set; }
    }

    private ShieldCaptureSummary CaptureModUpscalerConfigSaveShield(
        string gameId,
        string gameName,
        string installDir,
        string shieldDir,
        string previousVersion,
        string targetVersion,
        bool includeRollbackBinaries)
    {
        Directory.CreateDirectory(shieldDir);
        var summary = new ShieldCaptureSummary
        {
            ShieldDir = shieldDir,
            HasEverestOrigExe = File.Exists(Path.Combine(installDir, @"orig\Celeste.exe"))
        };

        var seenMod = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenSave = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenCfg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenBin = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void BackupRelFile(string fullSrc, List<string> tracker, HashSet<string> dedup)
        {
            string rel = Path.GetRelativePath(installDir, fullSrc);
            if (rel.StartsWith(".ucc-update-", StringComparison.OrdinalIgnoreCase)) return;
            if (!dedup.Add(rel)) return;
            string dst = Path.Combine(shieldDir, "files", rel);
            if (!File.Exists(dst))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(fullSrc, dst, overwrite: true);
            }
            tracker.Add(rel);
        }

        // 2a. Protect HDR / OptiScaler / SpecialK / DXVK / Spatial CAS / BepInEx Doorstop / ASI Co-Op mod files
        foreach (var modDir in EnumerateCandidateBinaryAndModDirs(installDir))
        {
            foreach (var mf in ProtectedModFiles)
            {
                string p = Path.Combine(modDir, mf);
                if (File.Exists(p)) BackupRelFile(p, summary.ProtectedModRelPaths, seenMod);
            }
            foreach (var addon in Directory.EnumerateFiles(modDir, "*.addon*", SearchOption.TopDirectoryOnly))
                BackupRelFile(addon, summary.ProtectedModRelPaths, seenMod);
            foreach (var asi in Directory.EnumerateFiles(modDir, "*.asi*", SearchOption.TopDirectoryOnly))
            {
                if (IsUserModAsiFile(asi))
                    BackupRelFile(asi, summary.ProtectedModRelPaths, seenMod);
            }

            foreach (var subModName in ProtectedModSubDirs)
            {
                string subModDir = Path.Combine(modDir, subModName);
                if (Directory.Exists(subModDir))
                {
                    foreach (var sf in Directory.EnumerateFiles(subModDir, "*", SearchOption.AllDirectories).Take(600))
                        BackupRelFile(sf, summary.ProtectedModRelPaths, seenMod);
                }
            }

            // ASI / native mod plugin subfolders (e.g., Hades II Ship\plugins\HadesModNativeExtension.asi & Ultimate-ASI-Loader scripts\*.asi)
            string pluginsDir = Path.Combine(modDir, "plugins");
            if (Directory.Exists(pluginsDir))
            {
                foreach (var pf in Directory.EnumerateFiles(pluginsDir, "*.*", SearchOption.AllDirectories).Take(300))
                {
                    string fn = Path.GetFileName(pf);
                    string ext = Path.GetExtension(fn);
                    if (fn.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)
                        || fn.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".ini", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".toml", StringComparison.OrdinalIgnoreCase))
                        BackupRelFile(pf, summary.ProtectedModRelPaths, seenMod);
                }
            }

            string scriptsDir = Path.Combine(modDir, "scripts");
            if (Directory.Exists(scriptsDir))
            {
                bool hasAsiInScripts = Directory.EnumerateFiles(scriptsDir, "*.asi*", SearchOption.TopDirectoryOnly).Any();
                if (hasAsiInScripts)
                {
                    foreach (var sf in Directory.EnumerateFiles(scriptsDir, "*.*", SearchOption.TopDirectoryOnly).Take(200))
                    {
                        string fn = Path.GetFileName(sf);
                        string ext = Path.GetExtension(fn);
                        if (fn.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)
                            || fn.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".ini", StringComparison.OrdinalIgnoreCase)
                            || ext.Equals(".cfg", StringComparison.OrdinalIgnoreCase))
                            BackupRelFile(sf, summary.ProtectedModRelPaths, seenMod);
                    }
                }
            }
        }

        // 2a-Upscalers. Version-aware shield for stock & upgraded DLSS / FSR / XeSS DLLs anywhere in game tree
        foreach (var dllPath in EnumerateUpscalerDllFiles(installDir))
        {
            string rel = Path.GetRelativePath(installDir, dllPath);
            if (rel.StartsWith(".ucc-update-", StringComparison.OrdinalIgnoreCase) || seenMod.Contains(rel)) continue;
            string dstUp = Path.Combine(shieldDir, "upscalers", rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dstUp)!);
            File.Copy(dllPath, dstUp, overwrite: true);

            int[] tuple = ParsePeVersionTuple(dllPath);
            summary.ProtectedUpscalers.Add(new ShieldedUpscalerEntry
            {
                RelPath = rel,
                PreTuple = tuple,
                PreVersion = FormatPeVersionTuple(tuple)
            });
        }

        // 2b. Protect in-folder Saves, Profiles & steam_settings
        foreach (var pat in ProtectedInFolderSaveDirPatterns)
        {
            string sp = Path.Combine(installDir, pat);
            if (Directory.Exists(sp))
            {
                foreach (var sf in Directory.EnumerateFiles(sp, "*", SearchOption.AllDirectories).Take(1000))
                    BackupRelFile(sf, summary.ProtectedSaveRelPaths, seenSave);
            }
        }
        foreach (var rootSav in Directory.EnumerateFiles(installDir, "*.*", SearchOption.TopDirectoryOnly))
        {
            string ext = Path.GetExtension(rootSav);
            if (ext.Equals(".sav", StringComparison.OrdinalIgnoreCase) || ext.Equals(".save", StringComparison.OrdinalIgnoreCase))
                BackupRelFile(rootSav, summary.ProtectedSaveRelPaths, seenSave);
        }

        // 2b-Configs. Protect in-folder tuned game configs (RE Engine config.ini, Source autoexec.cfg, **\Saved\Config\*.ini, Co-Op blacklist.txt)
        foreach (var cfgFull in EnumerateInFolderTunedConfigFiles(installDir))
        {
            string rel = Path.GetRelativePath(installDir, cfgFull);
            if (seenMod.Contains(rel) || seenSave.Contains(rel)) continue;
            BackupRelFile(cfgFull, summary.ProtectedConfigRelPaths, seenCfg);
        }

        // 2c. Backup primary .exe & steam_api*.dll / goggame-*.info binaries (up to 180 MB total) for 1-Click Rollback
        if (includeRollbackBinaries)
        {
            long backedBytes = 0;
            foreach (var bin in Directory.EnumerateFiles(installDir, "*.*", SearchOption.AllDirectories)
                .Where(f =>
                {
                    string rel = Path.GetRelativePath(installDir, f);
                    if (rel.StartsWith(".ucc-update-", StringComparison.OrdinalIgnoreCase)) return false;
                    if (rel.Split('\\', '/').SkipLast(1).Any(seg => seg.StartsWith("_", StringComparison.Ordinal))) return false;
                    return f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        || Path.GetFileName(f).StartsWith("steam_api", StringComparison.OrdinalIgnoreCase)
                        || Path.GetFileName(f).StartsWith("goggame-", StringComparison.OrdinalIgnoreCase);
                }))
            {
                long len = new FileInfo(bin).Length;
                if (backedBytes + len > 180L * 1024 * 1024) continue;
                BackupRelFile(bin, summary.RollbackBinRelPaths, seenBin);
                backedBytes += len;
            }
        }

        WriteShieldManifestJson(
            shieldDir,
            gameId,
            gameName,
            previousVersion,
            targetVersion,
            summary,
            newlyAddedRelPaths: null);

        return summary;
    }

    private void WriteShieldManifestJson(
        string shieldDir,
        string gameId,
        string gameName,
        string previousVersion,
        string targetVersion,
        ShieldCaptureSummary summary,
        List<string>? newlyAddedRelPaths)
    {
        var manifestObj = new
        {
            gameId,
            gameName,
            previousVersion,
            targetVersion,
            createdAt = DateTime.Now.ToString("s"),
            hasEverestOrigExe = summary.HasEverestOrigExe,
            protectedModRelPaths = summary.ProtectedModRelPaths,
            protectedUpscalers = summary.ProtectedUpscalers,
            protectedConfigRelPaths = summary.ProtectedConfigRelPaths,
            protectedSaveRelPaths = summary.ProtectedSaveRelPaths,
            rollbackBinRelPaths = summary.RollbackBinRelPaths,
            newlyAddedRelPaths = newlyAddedRelPaths ?? new List<string>()
        };
        File.WriteAllText(Path.Combine(shieldDir, "shield-manifest.json"), JsonSerializer.Serialize(manifestObj, JsonOpts), new UTF8Encoding(false));
    }

    private static bool FilesByteEqual(string pathA, string pathB)
    {
        try
        {
            var fa = new FileInfo(pathA);
            var fb = new FileInfo(pathB);
            if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
            using var sa = File.OpenRead(pathA);
            using var sb = File.OpenRead(pathB);
            byte[] ba = new byte[16384];
            byte[] bb = new byte[16384];
            while (true)
            {
                int ra = sa.Read(ba, 0, ba.Length);
                int rb = sb.Read(bb, 0, bb.Length);
                if (ra != rb) return false;
                if (ra == 0) return true;
                if (!ba.AsSpan(0, ra).SequenceEqual(bb.AsSpan(0, rb))) return false;
            }
        }
        catch { return false; }
    }

    private (int ModsRestored, int UpscalersPreserved, int ConfigsPreserved, int SavesRestored, string ShieldNote) RestoreModUpscalerConfigSaveShield(
        string gameName,
        string installDir,
        string shieldDir,
        bool celesteExeUpdated = false)
    {
        int modsRestored = 0;
        int upscalersPreserved = 0;
        int upscalersPreventedDowngrade = 0;
        int upscalersAcceptedNewerPatch = 0;
        int configsPreserved = 0;
        int configsMerged = 0;
        int savesRestored = 0;
        var notes = new List<string>();

        string manifestPath = Path.Combine(shieldDir, "shield-manifest.json");
        var modRels = new List<string>();
        var upscalers = new List<ShieldedUpscalerEntry>();
        var cfgRels = new List<string>();
        var savRels = new List<string>();
        bool hasEverestOrig = File.Exists(Path.Combine(installDir, @"orig\Celeste.exe"));

        if (File.Exists(manifestPath))
        {
            try
            {
                var mNode = JsonNode.Parse(File.ReadAllText(manifestPath));
                if (mNode?["hasEverestOrigExe"]?.GetValue<bool>() == true) hasEverestOrig = true;
                if (mNode?["protectedModRelPaths"] is JsonArray ma)
                    foreach (var x in ma) if (!string.IsNullOrWhiteSpace(x?.ToString())) modRels.Add(x!.ToString());
                if (mNode?["protectedUpscalers"] is JsonArray ua)
                {
                    foreach (var x in ua)
                    {
                        var ent = x.Deserialize<ShieldedUpscalerEntry>(JsonOpts);
                        if (ent != null && !string.IsNullOrWhiteSpace(ent.RelPath)) upscalers.Add(ent);
                    }
                }
                if (mNode?["protectedConfigRelPaths"] is JsonArray ca)
                    foreach (var x in ca) if (!string.IsNullOrWhiteSpace(x?.ToString())) cfgRels.Add(x!.ToString());
                if (mNode?["protectedSaveRelPaths"] is JsonArray sa)
                    foreach (var x in sa) if (!string.IsNullOrWhiteSpace(x?.ToString())) savRels.Add(x!.ToString());
            }
            catch { }
        }

        // 1. Restore all shielded proxy/HDR/OptiScaler/SpecialK/BepInEx/ASI mod files
        foreach (var modRel in modRels)
        {
            string savedMod = Path.Combine(shieldDir, "files", modRel);
            string dstMod = Path.Combine(installDir, modRel);
            if (File.Exists(savedMod))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dstMod)!);
                ClearReadOnlyIfPresent(dstMod);
                File.Copy(savedMod, dstMod, overwrite: true);
                modsRestored++;
            }
        }

        // 2. Smart PE Version-Comparison Guard for DLSS / FSR / XeSS DLLs
        foreach (var up in upscalers)
        {
            string savedUp = Path.Combine(shieldDir, "upscalers", up.RelPath);
            if (!File.Exists(savedUp)) savedUp = Path.Combine(shieldDir, "files", up.RelPath);
            if (!File.Exists(savedUp)) continue;

            string dstUp = Path.Combine(installDir, up.RelPath);
            if (!File.Exists(dstUp))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dstUp)!);
                File.Copy(savedUp, dstUp, overwrite: true);
                upscalersPreserved++;
                continue;
            }

            if (FilesByteEqual(savedUp, dstUp))
            {
                upscalersPreserved++;
                continue;
            }

            int[] preTuple = up.PreTuple.Length > 0 ? up.PreTuple : ParsePeVersionTuple(savedUp);
            int[] postTuple = ParsePeVersionTuple(dstUp);
            bool patchIsStrictlyNewer = preTuple.Length > 0 && postTuple.Length > 0 && ComparePeVersionArrays(postTuple, preTuple) > 0;

            if (patchIsStrictlyNewer)
            {
                upscalersAcceptedNewerPatch++;
                notes.Add($"Kept newer patch {Path.GetFileName(dstUp)} (v{FormatPeVersionTuple(postTuple)} > prior v{FormatPeVersionTuple(preTuple, up.PreVersion)})");
            }
            else
            {
                string patchOverwrittenCopy = Path.Combine(shieldDir, "patch-defaults", up.RelPath);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(patchOverwrittenCopy)!);
                    File.Copy(dstUp, patchOverwrittenCopy, overwrite: true);
                }
                catch { }

                ClearReadOnlyIfPresent(dstUp);
                File.Copy(savedUp, dstUp, overwrite: true);
                upscalersPreserved++;
                upscalersPreventedDowngrade++;
                notes.Add($"Blocked downgrade of {Path.GetFileName(dstUp)} (kept v{FormatPeVersionTuple(preTuple, up.PreVersion)} over patch v{FormatPeVersionTuple(postTuple, "unversioned")})");
            }
        }

        // 3. Restore & Smart-Merge in-folder tuned game configs (RE Engine config.ini, Source autoexec.cfg, Saved\Config\*.ini, blacklist.txt)
        foreach (var cfgRel in cfgRels)
        {
            string savedCfg = Path.Combine(shieldDir, "files", cfgRel);
            if (!File.Exists(savedCfg)) continue;
            string dstCfg = Path.Combine(installDir, cfgRel);
            if (!File.Exists(dstCfg))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dstCfg)!);
                File.Copy(savedCfg, dstCfg, overwrite: true);
                configsPreserved++;
                continue;
            }

            if (FilesByteEqual(savedCfg, dstCfg))
            {
                configsPreserved++;
                continue;
            }

            try
            {
                bool savedWasReadOnly = (File.GetAttributes(savedCfg) & FileAttributes.ReadOnly) != 0;
                bool dstWasReadOnly = ClearReadOnlyIfPresent(dstCfg);
                string patchDefaultCopy = Path.Combine(shieldDir, "patch-defaults", cfgRel);
                Directory.CreateDirectory(Path.GetDirectoryName(patchDefaultCopy)!);
                ClearReadOnlyIfPresent(patchDefaultCopy);
                File.Copy(dstCfg, patchDefaultCopy, overwrite: true);

                if (cfgRel.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                {
                    string patchTxt = File.ReadAllText(dstCfg);
                    string userTxt = File.ReadAllText(savedCfg);
                    string merged = MergeUserIniOverPatchTemplate(patchTxt, userTxt);
                    File.WriteAllText(dstCfg, merged, new UTF8Encoding(false));
                }
                else
                {
                    File.Copy(savedCfg, dstCfg, overwrite: true);
                }
                if (savedWasReadOnly || dstWasReadOnly)
                {
                    try { File.SetAttributes(dstCfg, File.GetAttributes(dstCfg) | FileAttributes.ReadOnly); } catch { }
                }
                configsPreserved++;
                configsMerged++;
                notes.Add($"Preserved tuned {Path.GetFileName(cfgRel)}");
            }
            catch
            {
                ClearReadOnlyIfPresent(dstCfg);
                File.Copy(savedCfg, dstCfg, overwrite: true);
                configsPreserved++;
            }
        }

        // 4. Ensure in-folder saves remain present
        foreach (var savRel in savRels)
        {
            string savedSav = Path.Combine(shieldDir, "files", savRel);
            string dstSav = Path.Combine(installDir, savRel);
            if (File.Exists(savedSav) && !File.Exists(dstSav))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dstSav)!);
                File.Copy(savedSav, dstSav, overwrite: false);
                savesRestored++;
            }
        }

        // 5. Re-sync OLED Peak HDR Nits (both RenoDX/SpecialK display nits & UE GameUserSettings.ini HDRDisplayOutputNits)
        try
        {
            if ((modsRestored > 0 || configsPreserved > 0) && _hdrGuard.LoadNitsConfig().AutoSyncOnDisplaySwitch)
                _hdrGuard.SyncPeakNitsForDisplay("Desk");
        }
        catch { }
        try
        {
            string mainExe = Path.GetFileName(HydraParityService.DetectPrimaryGameExecutable(installDir).ExePath);
            _optEngine.EnsureGameHdrNitsBeforeLaunch(gameName, installDir, mainExe);
        }
        catch { }

        if (hasEverestOrig && (celesteExeUpdated || File.Exists(Path.Combine(installDir, "Celeste.exe"))))
        {
            if (celesteExeUpdated)
                notes.Add("Everest detected (orig\\Celeste.exe): re-apply Everest in Olympus if Celeste.exe was replaced (Mods\\localcoop.zip & blacklist.txt preserved)");
        }

        string summaryNote = notes.Count > 0 ? string.Join(" • ", notes.Take(5)) : "";
        return (modsRestored, upscalersPreserved, configsPreserved, savRels.Count, summaryNote);
    }

    private async Task<object> ApplyLocalArchiveOrFolderInPlaceInternalAsync(
        InPlaceUpgradeJobStatus upgJob,
        string previousVersion,
        string archiveOrFolderPath,
        bool cleanupDownloadedSource)
    {
        string installDir = upgJob.InstallDir;
        if (!IsSafeGameDirectoryForInPlaceUpgrade(installDir, out string dirErr))
        {
            upgJob.Phase = "Error"; upgJob.IsError = true; upgJob.Detail = dirErr;
            return new { ok = false, message = dirErr };
        }
        if (!File.Exists(archiveOrFolderPath) && !Directory.Exists(archiveOrFolderPath))
        {
            string msg = $"Update source path not found: {archiveOrFolderPath}";
            upgJob.Phase = "Error"; upgJob.IsError = true; upgJob.Detail = msg;
            return new { ok = false, message = msg };
        }
        if (IsAnyProcessRunningInsideDirectory(installDir, out string runningExe))
        {
            string msg = $"Close '{runningExe}' first before applying update to '{upgJob.GameName}'.";
            upgJob.Phase = "Error"; upgJob.IsError = true; upgJob.Detail = msg;
            return new { ok = false, message = msg };
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string shieldDir = Path.Combine(installDir, ".ucc-update-shield", stamp);
        string stageDir = Path.Combine(installDir, ".ucc-update-stage");
        var newlyAddedRelPaths = new List<string>();
        var rollbackBinRelPaths = new List<string>();

        try
        {
            // STAGE 1: External Save Vault Snapshot (AppData / Documents / Saved Games)
            upgJob.Phase = "BackingUpShield";
            upgJob.ProgressPct = 10;
            upgJob.Detail = "Snapshotting saves + HDR/OptiScaler/BepInEx/ASI mods + upscaler DLL versions + tuned configs...";
            try { await _hydraParity.CreateSaveSnapshotAsync(upgJob.GameId, upgJob.GameName, "DRM-Free", installDir, "pre-update"); } catch { }

            // STAGE 2: 5-Layer In-Folder Save, Tuned Config, Upscaler PE-Version, HDR/Co-Op Mod & Rollback Binary Shield
            upgJob.ShieldDir = shieldDir;
            var shieldSummary = CaptureModUpscalerConfigSaveShield(
                upgJob.GameId,
                upgJob.GameName,
                installDir,
                shieldDir,
                previousVersion,
                upgJob.TargetVersion,
                includeRollbackBinaries: true);
            var protectedModRelPaths = shieldSummary.ProtectedModRelPaths;
            var protectedSaveRelPaths = shieldSummary.ProtectedSaveRelPaths;
            rollbackBinRelPaths = shieldSummary.RollbackBinRelPaths;

            // STAGE 3: Extract Update Archive into Same-Volume Staging Directory
            upgJob.Phase = "Extracting";
            upgJob.ProgressPct = 35;
            upgJob.Detail = "Extracting update package into staging folder...";
            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true);
            Directory.CreateDirectory(stageDir);

            string sourceRootToMerge = stageDir;
            if (File.Exists(archiveOrFolderPath))
            {
                string ext = Path.GetExtension(archiveOrFolderPath).ToLowerInvariant();
                if (ext == ".exe")
                {
                    // Standalone GOG/ElAmigos/InnoSetup patch installer .exe!
                    upgJob.Phase = "ReadyForPatchInstaller";
                    upgJob.PatchInstallerExe = archiveOrFolderPath;
                    upgJob.ProgressPct = 80;
                    upgJob.Detail = $"Save & Mod Shield backup saved! Run patcher '{Path.GetFileName(archiveOrFolderPath)}' targeting '{installDir}', then click Restore Mods if needed.";
                    return new
                    {
                        ok = true,
                        requiresInteractivePatcher = true,
                        patchInstallerExe = archiveOrFolderPath,
                        installDir,
                        shieldDir,
                        upgradeJob = upgJob,
                        message = $"Save & HDR Mod Shield ready! Patch executable '{Path.GetFileName(archiveOrFolderPath)}' is ready to run targeting '{installDir}'."
                    };
                }

                bool extracted = false;
                if (ext == ".zip")
                {
                    try
                    {
                        ZipFile.ExtractToDirectory(archiveOrFolderPath, stageDir, overwriteFiles: true);
                        extracted = true;
                    }
                    catch { }
                }

                if (!extracted)
                {
                    string sevenZip = HydraParityService.Get7ZipPath();
                    if (string.IsNullOrEmpty(sevenZip))
                        throw new InvalidOperationException("7z.exe is required to unpack .7z/.rar archives (install 7-Zip from Companion Setup Hub).");

                    using var p = Process.Start(new ProcessStartInfo
                    {
                        FileName = sevenZip,
                        Arguments = $"x \"{archiveOrFolderPath}\" -o\"{stageDir}\" -y",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    })!;
                    await p.WaitForExitAsync();
                    if (p.ExitCode != 0 && !Directory.EnumerateFileSystemEntries(stageDir).Any())
                        throw new InvalidOperationException($"7z extraction failed with exit code {p.ExitCode} (check if archive requires a password).");
                }
            }
            else if (Directory.Exists(archiveOrFolderPath))
            {
                var nestedArch = Directory.EnumerateFiles(archiveOrFolderPath, "*.*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".rar", StringComparison.OrdinalIgnoreCase));
                bool hasLooseExes = Directory.EnumerateFiles(archiveOrFolderPath, "*.exe", SearchOption.AllDirectories).Any();
                if (nestedArch != null && !hasLooseExes)
                {
                    if (nestedArch.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        ZipFile.ExtractToDirectory(nestedArch, stageDir, overwriteFiles: true);
                    else
                    {
                        string sevenZip = HydraParityService.Get7ZipPath();
                        using var p = Process.Start(new ProcessStartInfo
                        {
                            FileName = sevenZip,
                            Arguments = $"x \"{nestedArch}\" -o\"{stageDir}\" -y",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        })!;
                        await p.WaitForExitAsync();
                    }
                }
                else
                {
                    sourceRootToMerge = archiveOrFolderPath;
                }
            }

            // Check if extracted folder is a repack/patch installer (setup.exe + .bin/.doi or patch_*.exe)
            var (detectedExe, isSetup) = HydraParityService.DetectPrimaryGameExecutable(sourceRootToMerge);
            string detLeaf = Path.GetFileName(detectedExe);
            if (isSetup || Regex.IsMatch(detLeaf, @"^(?i)(patch.*|update.*|setup.*)\.exe$"))
            {
                // Check if there are actual loose game files alongside or if it's purely an installer
                var nonInstallerFiles = Directory.EnumerateFiles(sourceRootToMerge, "*", SearchOption.AllDirectories)
                    .Where(f => !Regex.IsMatch(Path.GetExtension(f), @"^\.(exe|bin|doi|txt|nfo|url|sfv|md5)$", RegexOptions.IgnoreCase))
                    .ToList();
                if (isSetup || nonInstallerFiles.Count < 3)
                {
                    upgJob.Phase = "ReadyForPatchInstaller";
                    upgJob.PatchInstallerExe = detectedExe;
                    upgJob.ProgressPct = 85;
                    upgJob.Detail = $"Save & Mod Shield armed! Installer '{detLeaf}' extracted — launch targeting '{installDir}'.";
                    return new
                    {
                        ok = true,
                        requiresInteractivePatcher = true,
                        patchInstallerExe = detectedExe,
                        installDir,
                        shieldDir,
                        upgradeJob = upgJob,
                        message = $"Save & HDR Mod Shield armed! Extracted installer '{detLeaf}' — point it to '{installDir}'."
                    };
                }
            }

            // STAGE 4: Smart Root-Alignment & Atomic Overlay Merge into installDir (supports root & subfolder-targeted patches!)
            upgJob.Phase = "AligningAndMerging";
            upgJob.ProgressPct = 65;
            upgJob.Detail = "Aligning directory structure & merging updated files in-place...";
            var (alignedSourceRoot, targetInstallSubRoot) = AlignStagingToExistingGameDir(sourceRootToMerge, installDir);
            string effectiveDestRoot = string.IsNullOrEmpty(targetInstallSubRoot)
                ? installDir
                : Path.Combine(installDir, targetInstallSubRoot);

            bool celesteExeTouched = false;
            int filesUpdated = 0;
            newlyAddedRelPaths.Clear();
            var protectedSaveSet = new HashSet<string>(protectedSaveRelPaths, StringComparer.OrdinalIgnoreCase);
            bool stageIsOwnedTemp = alignedSourceRoot.StartsWith(stageDir, StringComparison.OrdinalIgnoreCase);
            foreach (var srcFile in Directory.EnumerateFiles(alignedSourceRoot, "*", SearchOption.AllDirectories).ToList())
            {
                string subRel = Path.GetRelativePath(alignedSourceRoot, srcFile);
                if (subRel.StartsWith(".ucc-update-", StringComparison.OrdinalIgnoreCase)) continue;

                string dstFile = Path.Combine(effectiveDestRoot, subRel);
                string rel = Path.GetRelativePath(installDir, dstFile);
                if (Path.GetFileName(rel).Equals("Celeste.exe", StringComparison.OrdinalIgnoreCase))
                    celesteExeTouched = true;

                // Never overwrite existing user in-folder saves/steam_settings with blank template files from archive!
                if (protectedSaveSet.Contains(rel) && File.Exists(dstFile)) continue;

                if (File.Exists(dstFile))
                {
                    ClearReadOnlyIfPresent(dstFile);
                    string shieldFile = Path.Combine(shieldDir, "files", rel);
                    if (!File.Exists(shieldFile))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(shieldFile)!);
                        File.Move(dstFile, shieldFile);
                        rollbackBinRelPaths.Add(rel);
                    }
                }
                else
                {
                    newlyAddedRelPaths.Add(rel);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
                if (stageIsOwnedTemp)
                    File.Move(srcFile, dstFile, overwrite: true);
                else
                    File.Copy(srcFile, dstFile, overwrite: true);
                filesUpdated++;
            }

            WriteShieldManifestJson(
                shieldDir,
                upgJob.GameId,
                upgJob.GameName,
                previousVersion,
                upgJob.TargetVersion,
                shieldSummary,
                newlyAddedRelPaths);

            // STAGE 5: Restore Protected HDR / Co-Op Mods, Version-Check Upscaler DLLs, Merge Tuned Configs & Re-Sync Peak Nits
            upgJob.Phase = "RestoringModsAndSaves";
            upgJob.ProgressPct = 88;
            upgJob.Detail = "Restoring RenoDX/OptiScaler/SpecialK/BepInEx/ASI mods, checking upscaler DLL versions & preserving tuned configs...";
            var (modsRestored, upscalersPreserved, configsPreserved, _, shieldNote) =
                RestoreModUpscalerConfigSaveShield(upgJob.GameName, installDir, shieldDir, celesteExeTouched);

            // Cleanup temporary staging & download folder (keep .ucc-update-shield for 1-Click Rollback!)
            try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }
            if (cleanupDownloadedSource)
            {
                string dlRoot = Path.Combine(installDir, ".ucc-update-dl");
                try { if (Directory.Exists(dlRoot)) Directory.Delete(dlRoot, recursive: true); } catch { }
            }

            // STAGE 6: Stamp New Version in Ledger & Refresh Library Cache
            var hist = new GameUpdateHistoryRecord
            {
                GameId = upgJob.GameId,
                GameName = upgJob.GameName,
                InstallDir = installDir,
                PreviousVersion = previousVersion,
                NewVersion = upgJob.TargetVersion,
                SourceLabel = upgJob.SourceLabel,
                ShieldBackupDir = shieldDir,
                FilesUpdated = filesUpdated,
                ProtectedModsRestored = modsRestored,
                ProtectedUpscalersPreserved = upscalersPreserved,
                ProtectedConfigsPreserved = configsPreserved,
                ProtectedSavesPreserved = protectedSaveRelPaths.Count,
                ShieldSummaryNote = shieldNote,
                UpdatedAtIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                CanRollback = true
            };

            lock (_lock)
            {
                _ledger.StampedVersions[upgJob.GameId] = upgJob.TargetVersion;
                _ledger.History.Insert(0, hist);
                if (_ledger.History.Count > 100) _ledger.History.RemoveRange(100, _ledger.History.Count - 100);
                if (_scanCache.TryGetValue(upgJob.GameId, out var sc))
                {
                    sc.UpdateAvailable = false;
                    sc.UpdateConfidence = "up-to-date";
                    sc.SummaryNote = $"Updated in-place to {upgJob.TargetVersion} on {hist.UpdatedAtIso}.";
                    SaveScanCacheLocked();
                }
                SaveLedgerLocked();
            }

            _playniteParity.InvalidateAllGameCaches();
            _gamesCoop.InvalidateGamesCache();

            string extraCounts = $"{modsRestored} mod(s), {upscalersPreserved} upscaler DLL(s), {configsPreserved} tuned config(s), {protectedSaveRelPaths.Count} save(s) preserved";
            upgJob.Phase = "Completed";
            upgJob.ProgressPct = 100;
            upgJob.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
            upgJob.Detail = string.IsNullOrEmpty(shieldNote)
                ? $"Updated {filesUpdated} file(s) -> {upgJob.TargetVersion} ({extraCounts})."
                : $"Updated {filesUpdated} file(s) -> {upgJob.TargetVersion} ({extraCounts} • {shieldNote}).";
            _runner.Log("Game Updater", $"In-place updated '{upgJob.GameName}' ({previousVersion} -> {upgJob.TargetVersion}): {filesUpdated} files merged ({extraCounts}).");

            return new
            {
                ok = true,
                history = hist,
                upgradeJob = upgJob,
                message = $"Updated '{upgJob.GameName}' in-place to {upgJob.TargetVersion} ({filesUpdated} files updated • {extraCounts} • 1-click rollback ready)!"
            };
        }
        catch (Exception ex)
        {
            // Transactional mid-merge auto-rollback: undo any partial writes & restore every backed-up original file!
            int rolledBack = 0;
            try
            {
                foreach (var rel in newlyAddedRelPaths)
                {
                    try
                    {
                        string p = Path.Combine(installDir, rel);
                        if (File.Exists(p)) { ClearReadOnlyIfPresent(p); File.Delete(p); }
                    }
                    catch { }
                }
                foreach (var rel in rollbackBinRelPaths)
                {
                    try
                    {
                        string srcShield = Path.Combine(shieldDir, "files", rel);
                        string dstOrig = Path.Combine(installDir, rel);
                        if (File.Exists(srcShield))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(dstOrig)!);
                            if (File.Exists(dstOrig)) ClearReadOnlyIfPresent(dstOrig);
                            File.Move(srcShield, dstOrig, overwrite: true);
                            rolledBack++;
                        }
                    }
                    catch { }
                }
            }
            catch { }
            try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }
            upgJob.Phase = "Error";
            upgJob.IsError = true;
            upgJob.Detail = ex.Message;
            _runner.Log("Game Updater", $"In-place update failed for '{upgJob.GameName}' (auto-rolled back {rolledBack} file(s)): {ex.Message}", isError: true);
            return new { ok = false, upgradeJob = upgJob, rolledBack, message = $"In-place update failed — auto-rolled back {rolledBack} file(s) so your game folder remains intact: {ex.Message}" };
        }
    }

    private static (string AlignedSourceRoot, string TargetInstallSubRoot) AlignStagingToExistingGameDir(string stageRoot, string existingInstallDir)
    {
        string existingMainExePath = HydraParityService.DetectPrimaryGameExecutable(existingInstallDir).ExePath;
        string existingMainExe = Path.GetFileName(existingMainExePath);
        var existingTopDirs = new HashSet<string>(
            Directory.GetDirectories(existingInstallDir)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n) && !n.StartsWith(".ucc-", StringComparison.OrdinalIgnoreCase) && !n.StartsWith("_", StringComparison.Ordinal))!,
            StringComparer.OrdinalIgnoreCase);

        // 1. Match primary game executable (works for both root exes AND Unreal <Project>\Binaries\Win64\*-Shipping.exe!)
        if (!string.IsNullOrEmpty(existingMainExe) && File.Exists(existingMainExePath))
        {
            var matchingExeInStage = Directory.EnumerateFiles(stageRoot, existingMainExe, SearchOption.AllDirectories).FirstOrDefault();
            if (matchingExeInStage != null)
            {
                string stageCur = Path.GetDirectoryName(matchingExeInStage)!;
                string existCur = Path.GetDirectoryName(existingMainExePath)!;
                string stageRootClean = Path.GetFullPath(stageRoot).TrimEnd('\\', '/');
                string existRootClean = Path.GetFullPath(existingInstallDir).TrimEnd('\\', '/');

                while (!Path.GetFullPath(stageCur).TrimEnd('\\', '/').Equals(stageRootClean, StringComparison.OrdinalIgnoreCase)
                       && !Path.GetFullPath(existCur).TrimEnd('\\', '/').Equals(existRootClean, StringComparison.OrdinalIgnoreCase))
                {
                    if (!Path.GetFileName(stageCur).Equals(Path.GetFileName(existCur), StringComparison.OrdinalIgnoreCase))
                        break;
                    stageCur = Path.GetDirectoryName(stageCur)!;
                    existCur = Path.GetDirectoryName(existCur)!;
                }

                string subTarget = Path.GetFullPath(existCur).TrimEnd('\\', '/').Equals(existRootClean, StringComparison.OrdinalIgnoreCase)
                    ? ""
                    : Path.GetRelativePath(existingInstallDir, existCur);
                return (stageCur, subTarget == "." ? "" : subTarget);
            }
        }

        // 2. Unwrap single-directory archive wrappers & align by matching top-level folders (e.g. b1 / Engine / *_Data)
        string cur = stageRoot;
        for (int depth = 0; depth < 3; depth++)
        {
            var topFiles = Directory.GetFiles(cur);
            var topDirs = Directory.GetDirectories(cur);
            if (topDirs.Any(d => existingTopDirs.Contains(Path.GetFileName(d))))
                return (cur, "");
            // Check if stageRoot starts directly at Binaries\Win64 for an Unreal game whose subproject is <proj>\Binaries\Win64
            if (topDirs.Any(d => Path.GetFileName(d).Equals("Binaries", StringComparison.OrdinalIgnoreCase)))
            {
                var matchingSubProj = Directory.GetDirectories(existingInstallDir)
                    .FirstOrDefault(sd => !Path.GetFileName(sd).StartsWith("_", StringComparison.Ordinal)
                                       && !Path.GetFileName(sd).StartsWith(".", StringComparison.Ordinal)
                                       && !Path.GetFileName(sd).Equals("Engine", StringComparison.OrdinalIgnoreCase)
                                       && Directory.Exists(Path.Combine(sd, "Binaries")));
                if (matchingSubProj != null)
                    return (cur, Path.GetFileName(matchingSubProj));
            }
            if (topFiles.Length <= 2 && topDirs.Length == 1)
            {
                cur = topDirs[0];
                continue;
            }
            break;
        }
        return (cur, "");
    }

    public object RollbackInPlaceUpdate(string historyIdOrGameId)
    {
        GameUpdateHistoryRecord? rec;
        lock (_lock)
        {
            rec = _ledger.History.FirstOrDefault(h =>
                h.Id.Equals(historyIdOrGameId, StringComparison.OrdinalIgnoreCase)
                || h.GameId.Equals(historyIdOrGameId, StringComparison.OrdinalIgnoreCase));
        }
        if (rec == null) return new { ok = false, message = "No rollback snapshot found for this game." };
        if (string.IsNullOrEmpty(rec.ShieldBackupDir) || !Directory.Exists(rec.ShieldBackupDir))
            return new { ok = false, message = "Shield backup folder was already cleaned up." };
        if (IsAnyProcessRunningInsideDirectory(rec.InstallDir, out string runningExe))
            return new { ok = false, message = $"Close '{runningExe}' before rolling back '{rec.GameName}'." };

        string filesRoot = Path.Combine(rec.ShieldBackupDir, "files");
        string upscalersRoot = Path.Combine(rec.ShieldBackupDir, "upscalers");
        if (!Directory.Exists(filesRoot) && !Directory.Exists(upscalersRoot))
            return new { ok = false, message = "Shield backup files subfolder missing." };

        int restored = 0;
        if (Directory.Exists(upscalersRoot))
        {
            foreach (var uf in Directory.EnumerateFiles(upscalersRoot, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(upscalersRoot, uf);
                string dst = Path.Combine(rec.InstallDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                ClearReadOnlyIfPresent(dst);
                File.Copy(uf, dst, overwrite: true);
                restored++;
            }
        }
        if (Directory.Exists(filesRoot))
        {
            foreach (var f in Directory.EnumerateFiles(filesRoot, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(filesRoot, f);
                string dst = Path.Combine(rec.InstallDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                ClearReadOnlyIfPresent(dst);
                File.Copy(f, dst, overwrite: true);
                restored++;
            }
        }

        // Remove patch-introduced files recorded in shield-manifest.json so directory returns bit-for-bit to pre-patch state
        string manifestFile = Path.Combine(rec.ShieldBackupDir, "shield-manifest.json");
        if (File.Exists(manifestFile))
        {
            try
            {
                string fullInstallPrefix = Path.GetFullPath(rec.InstallDir).TrimEnd('\\', '/') + "\\";
                var mNode = JsonNode.Parse(File.ReadAllText(manifestFile));
                var addedArr = mNode?["newlyAddedRelPaths"]?.AsArray();
                if (addedArr != null)
                {
                    foreach (var item in addedArr)
                    {
                        string? rel = item?.ToString();
                        if (string.IsNullOrWhiteSpace(rel)) continue;
                        string candidate = Path.GetFullPath(Path.Combine(rec.InstallDir, rel));
                        if (candidate.StartsWith(fullInstallPrefix, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
                        {
                            try { File.Delete(candidate); } catch { }
                        }
                    }
                }
            }
            catch { }
        }

        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(rec.PreviousVersion))
                _ledger.StampedVersions[rec.GameId] = rec.PreviousVersion;
            else
                _ledger.StampedVersions.Remove(rec.GameId);
            SaveLedgerLocked();
        }
        _playniteParity.InvalidateAllGameCaches();
        _gamesCoop.InvalidateGamesCache();
        _runner.Log("Game Updater", $"Rolled back '{rec.GameName}' to '{rec.PreviousVersion}' ({restored} binary/mod/save files restored).");
        return new { ok = true, restoredFiles = restored, previousVersion = rec.PreviousVersion, message = $"Rolled back '{rec.GameName}' to {rec.PreviousVersion} ({restored} files restored from Shield backup)!" };
    }

    public object LaunchExtractedPatchInstaller(string jobId)
    {
        if (!_upgradeJobs.TryGetValue(jobId, out var job) || string.IsNullOrWhiteSpace(job.PatchInstallerExe) || !File.Exists(job.PatchInstallerExe))
            return new { ok = false, message = "Extracted patch installer executable not found." };

        Process? proc = null;
        try
        {
            proc = Process.Start(new ProcessStartInfo
            {
                FileName = job.PatchInstallerExe,
                WorkingDirectory = Path.GetDirectoryName(job.PatchInstallerExe) ?? job.InstallDir,
                UseShellExecute = true
            });
        }
        catch
        {
            _runner.LaunchDetached(job.PatchInstallerExe, "", Path.GetDirectoryName(job.PatchInstallerExe));
        }

        string exeLeaf = Path.GetFileName(job.PatchInstallerExe);
        job.Detail = $"Running patch installer ({exeLeaf})... Mods, upscaler DLLs & tuned configs will auto-restore from Shield as soon as the installer closes!";

        if (proc != null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(_autoCts.Token);
                    cts.CancelAfter(TimeSpan.FromMinutes(45));
                    await proc.WaitForExitAsync(cts.Token);
                    // Wait briefly for any spawned child .tmp setup processes inside installDir/stageDir to exit
                    for (int i = 0; i < 15; i++)
                    {
                        await Task.Delay(1500, cts.Token);
                        if (!IsAnyProcessRunningInsideDirectory(job.InstallDir, out _)) break;
                    }
                    if (job.Phase == "ReadyForPatchInstaller")
                        RestoreShieldedModsAndConfigs(jobId);
                }
                catch { }
                finally
                {
                    try { proc.Dispose(); } catch { }
                }
            });
        }

        return new
        {
            ok = true,
            autoRestoreArmed = proc != null,
            message = proc != null
                ? $"Launched '{exeLeaf}' — automatic Post-Patch Mod/Upscaler/Config Shield restore is armed for when the installer closes!"
                : $"Launched '{exeLeaf}'! Click 'Restore Shielded Mods & Complete' once the installer finishes."
        };
    }

    public async Task<object> CreateStandaloneModAndConfigShieldAsync(string gameId)
    {
        var inv = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all"));
        var g = inv?["games"]?.AsArray()
            .FirstOrDefault(x => string.Equals(x?["id"]?.ToString(), gameId, StringComparison.OrdinalIgnoreCase));
        if (g == null) return new { ok = false, message = "Installed game not found." };

        string gameName = g["name"]?.ToString() ?? "Game";
        string installDir = g["installDir"]?.ToString() ?? "";
        string curVer = g["localVersion"]?.ToString() ?? "";
        if (!IsSafeGameDirectoryForInPlaceUpgrade(installDir, out string dirErr))
            return new { ok = false, message = dirErr };

        try { await _hydraParity.CreateSaveSnapshotAsync(gameId, gameName, g["channel"]?.ToString() ?? "Game", installDir, "pre-verify-shield"); } catch { }

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string shieldDir = Path.Combine(installDir, ".ucc-update-shield", stamp);
        var cap = CaptureModUpscalerConfigSaveShield(
            gameId,
            gameName,
            installDir,
            shieldDir,
            curVer,
            curVer,
            includeRollbackBinaries: false);

        _cachedInventoryAll = null;
        string summary = $"Snapshotted {cap.ProtectedModRelPaths.Count} mod file(s), {cap.ProtectedUpscalers.Count} upscaler DLL(s), {cap.ProtectedConfigRelPaths.Count} tuned config(s) & {cap.ProtectedSaveRelPaths.Count} local save(s) for '{gameName}'!";
        _runner.Log("Mod Shield", summary);
        return new
        {
            ok = true,
            gameId,
            gameName,
            shieldDir,
            modsShielded = cap.ProtectedModRelPaths.Count,
            upscalersShielded = cap.ProtectedUpscalers.Count,
            configsShielded = cap.ProtectedConfigRelPaths.Count,
            savesShielded = cap.ProtectedSaveRelPaths.Count,
            message = summary + " Safe to run Steam/Epic/GOG Verify or external patcher — click 'Restore Shielded Mods & Configs' afterwards!"
        };
    }

    public object RestoreShieldedModsAndConfigs(string targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId))
            return new { ok = false, message = "Target jobId, historyId, or gameId is required." };

        InPlaceUpgradeJobStatus? matchingJob = null;
        GameUpdateHistoryRecord? matchingHist = null;
        string gameId = "";
        string gameName = "";
        string installDir = "";
        string shieldDir = "";
        string prevVer = "";
        string targetVer = "";
        string sourceLabel = "Post-Patch Shield Restore";

        if (_upgradeJobs.TryGetValue(targetId, out var job))
        {
            matchingJob = job;
            gameId = job.GameId;
            gameName = job.GameName;
            installDir = job.InstallDir;
            shieldDir = job.ShieldDir ?? "";
            targetVer = job.TargetVersion;
            sourceLabel = job.SourceLabel;
        }
        else
        {
            lock (_lock)
            {
                // Match explicit history record ID (upd_...) directly; if targetId is a gameId, always prefer the newest on-disk shield snapshot!
                matchingHist = _ledger.History.FirstOrDefault(h =>
                    h.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase));
            }
            if (matchingHist != null)
            {
                gameId = matchingHist.GameId;
                gameName = matchingHist.GameName;
                installDir = matchingHist.InstallDir;
                shieldDir = matchingHist.ShieldBackupDir;
                prevVer = matchingHist.PreviousVersion;
                targetVer = matchingHist.NewVersion;
            }
        }

        if (string.IsNullOrEmpty(installDir))
        {
            var inv = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all"));
            var g = inv?["games"]?.AsArray()
                .FirstOrDefault(x => string.Equals(x?["id"]?.ToString(), targetId, StringComparison.OrdinalIgnoreCase));
            if (g != null)
            {
                gameId = g["id"]?.ToString() ?? targetId;
                gameName = g["name"]?.ToString() ?? "Game";
                installDir = g["installDir"]?.ToString() ?? "";
                prevVer = g["localVersion"]?.ToString() ?? "";
                targetVer = prevVer;
            }
            else
            {
                lock (_lock)
                {
                    var byGameHist = _ledger.History.FirstOrDefault(h => h.GameId.Equals(targetId, StringComparison.OrdinalIgnoreCase));
                    if (byGameHist != null)
                    {
                        gameId = byGameHist.GameId;
                        gameName = byGameHist.GameName;
                        installDir = byGameHist.InstallDir;
                        prevVer = byGameHist.NewVersion;
                        targetVer = prevVer;
                    }
                }
            }
        }

        if (string.IsNullOrEmpty(installDir) || !Directory.Exists(installDir))
            return new { ok = false, message = "Target game install directory not found." };

        if (string.IsNullOrEmpty(shieldDir) || !Directory.Exists(shieldDir))
        {
            string shieldRoot = Path.Combine(installDir, ".ucc-update-shield");
            if (Directory.Exists(shieldRoot))
            {
                shieldDir = Directory.GetDirectories(shieldRoot)
                    .OrderByDescending(Path.GetFileName)
                    .FirstOrDefault() ?? "";
            }
        }

        if (string.IsNullOrEmpty(shieldDir) || !Directory.Exists(shieldDir))
            return new { ok = false, message = $"No Mod & Config Shield snapshot found for '{gameName}' yet. Click 'Snapshot Mod & Config Shield' before running external patchers/Verify." };

        // Ignore staging installer processes if checking only game dir, while guarding running game binaries
        string stageDir = Path.Combine(installDir, ".ucc-update-stage");
        if (IsAnyProcessRunningInsideDirectory(installDir, out string runningExe))
            return new { ok = false, message = $"Close '{runningExe}' first before restoring shielded mods & configs to '{gameName}'." };

        string manifestPath = Path.Combine(shieldDir, "shield-manifest.json");
        if (File.Exists(manifestPath) && string.IsNullOrEmpty(prevVer))
        {
            try
            {
                var mn = JsonNode.Parse(File.ReadAllText(manifestPath));
                prevVer = mn?["previousVersion"]?.ToString() ?? prevVer;
                if (string.IsNullOrEmpty(targetVer)) targetVer = mn?["targetVersion"]?.ToString() ?? prevVer;
            }
            catch { }
        }

        var (modsRestored, upscalersPreserved, configsPreserved, savesPreserved, shieldNote) =
            RestoreModUpscalerConfigSaveShield(gameName, installDir, shieldDir);

        try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }

        if (matchingJob != null && matchingJob.Phase == "ReadyForPatchInstaller")
        {
            var hist = new GameUpdateHistoryRecord
            {
                GameId = gameId,
                GameName = gameName,
                InstallDir = installDir,
                PreviousVersion = prevVer,
                NewVersion = string.IsNullOrWhiteSpace(targetVer) ? "Patched" : targetVer,
                SourceLabel = sourceLabel,
                ShieldBackupDir = shieldDir,
                FilesUpdated = 1,
                ProtectedModsRestored = modsRestored,
                ProtectedUpscalersPreserved = upscalersPreserved,
                ProtectedConfigsPreserved = configsPreserved,
                ProtectedSavesPreserved = savesPreserved,
                ShieldSummaryNote = shieldNote,
                UpdatedAtIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                CanRollback = true
            };
            lock (_lock)
            {
                if (!string.IsNullOrWhiteSpace(targetVer))
                    _ledger.StampedVersions[gameId] = targetVer;
                _ledger.History.Insert(0, hist);
                if (_ledger.History.Count > 100) _ledger.History.RemoveRange(100, _ledger.History.Count - 100);
                if (_scanCache.TryGetValue(gameId, out var sc))
                {
                    sc.UpdateAvailable = false;
                    sc.UpdateConfidence = "up-to-date";
                    sc.SummaryNote = $"Updated to {targetVer} on {hist.UpdatedAtIso}.";
                    SaveScanCacheLocked();
                }
                SaveLedgerLocked();
            }
            matchingJob.Phase = "Completed";
            matchingJob.ProgressPct = 100;
            matchingJob.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
            matchingJob.Detail = $"Installer finished & Shield restored: {modsRestored} mod(s), {upscalersPreserved} upscaler DLL(s), {configsPreserved} tuned config(s)!"
                                 + (string.IsNullOrEmpty(shieldNote) ? "" : $" ({shieldNote})");
        }
        else if (matchingHist != null)
        {
            lock (_lock)
            {
                matchingHist.ProtectedModsRestored = modsRestored;
                matchingHist.ProtectedUpscalersPreserved = upscalersPreserved;
                matchingHist.ProtectedConfigsPreserved = configsPreserved;
                if (!string.IsNullOrEmpty(shieldNote)) matchingHist.ShieldSummaryNote = shieldNote;
                SaveLedgerLocked();
            }
        }

        _cachedInventoryAll = null;
        _playniteParity.InvalidateAllGameCaches();
        _gamesCoop.InvalidateGamesCache();

        string msg = $"Restored Shield for '{gameName}': {modsRestored} mod file(s), {upscalersPreserved} upscaler DLL(s), {configsPreserved} tuned config(s)!"
                     + (string.IsNullOrEmpty(shieldNote) ? "" : $" ({shieldNote})");
        _runner.Log("Mod Shield", msg);
        return new
        {
            ok = true,
            gameId,
            gameName,
            shieldDir,
            modsRestored,
            upscalersPreserved,
            configsPreserved,
            savesPreserved,
            shieldSummaryNote = shieldNote,
            message = msg
        };
    }

    public object DeleteShieldBackup(string historyId)
    {
        lock (_lock)
        {
            var rec = _ledger.History.FirstOrDefault(h => h.Id.Equals(historyId, StringComparison.OrdinalIgnoreCase));
            if (rec == null) return new { ok = false, message = "History record not found." };
            if (!string.IsNullOrEmpty(rec.ShieldBackupDir) && Directory.Exists(rec.ShieldBackupDir) && rec.ShieldBackupDir.Contains(".ucc-update-shield", StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.Delete(rec.ShieldBackupDir, recursive: true); } catch { }
            }
            rec.CanRollback = false;
            SaveLedgerLocked();
            return new { ok = true, message = $"Cleaned rollback shield backup for '{rec.GameName}'." };
        }
    }

    public object DeleteAllVerifiedShieldBackups()
    {
        int cleaned = 0;
        lock (_lock)
        {
            foreach (var rec in _ledger.History.Where(h => h.CanRollback && !string.IsNullOrEmpty(h.ShieldBackupDir)))
            {
                if (Directory.Exists(rec.ShieldBackupDir) && rec.ShieldBackupDir.Contains(".ucc-update-shield", StringComparison.OrdinalIgnoreCase))
                {
                    try { Directory.Delete(rec.ShieldBackupDir, recursive: true); } catch { }
                }
                rec.CanRollback = false;
                cleaned++;
            }
            SaveLedgerLocked();
        }
        return new { ok = true, cleaned, message = cleaned > 0 ? $"Cleaned {cleaned} verified update shield backup(s)!" : "No active update shield backups to clean." };
    }

    public object SaveCustomGameUpdateOverride(JsonElement body)
    {
        string gameId = body.TryGetProperty("gameId", out var g) ? (g.GetString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(gameId)) return new { ok = false, message = "gameId is required." };

        lock (_lock)
        {
            if (!_ledger.CustomOverrides.TryGetValue(gameId, out var ov))
            {
                ov = new GameUpdateCustomOverride { GameId = gameId };
                _ledger.CustomOverrides[gameId] = ov;
            }
            if (body.TryGetProperty("customInstalledVersion", out var cv)) ov.CustomInstalledVersion = cv.GetString()?.Trim();
            if (body.TryGetProperty("gitHubRepo", out var gh)) ov.GitHubRepo = gh.GetString()?.Trim();
            if (body.TryGetProperty("pinnedSteamAppId", out var ps)) ov.PinnedSteamAppId = ps.GetString()?.Trim();
            if (body.TryGetProperty("pinnedGogProductId", out var pg)) ov.PinnedGogProductId = pg.GetString()?.Trim();
            if (body.TryGetProperty("ignoreUpdates", out var ig) && (ig.ValueKind == JsonValueKind.True || ig.ValueKind == JsonValueKind.False))
                ov.IgnoreUpdates = ig.GetBoolean();

            SaveLedgerLocked();
        }
        return new { ok = true, message = "Saved per-game update tracking settings!" };
    }

    public object GetUpdaterDashboardState()
    {
        List<GameUpdateHistoryRecord> hist;
        lock (_lock)
        {
            hist = _ledger.History.Select(h =>
            {
                h.CanRollback = !string.IsNullOrEmpty(h.ShieldBackupDir) && Directory.Exists(h.ShieldBackupDir);
                return h;
            }).ToList();
        }

        return new
        {
            ok = true,
            activeUpgradeJobs = _upgradeJobs.Values.OrderByDescending(j => j.StartedAt).ToList(),
            history = hist,
            legendary = _hydraParity.GetLegendaryState(),
            automation = GetAutomationState()
        };
    }

    // =========================================================================
    // 5. ZERO-CLICK BATCH AUTO-PATCHER, DROP-FOLDER WATCHER & IDLE SCHEDULER
    // =========================================================================
    private string GetEffectiveDropFolderPath()
    {
        string custom;
        lock (_lock)
        {
            _ledger.Automation ??= new();
            custom = (_ledger.Automation.DropFolderPath ?? "").Trim();
        }
        if (!string.IsNullOrEmpty(custom) && Path.IsPathRooted(custom))
            return custom;
        string baseDl = PcProfileManager.Current.DownloadsDir;
        if (string.IsNullOrWhiteSpace(baseDl))
            baseDl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Path.Combine(baseDl, "UCC-AutoPatches");
    }

    public object GetAutomationState()
    {
        GameUpdateAutomationConfig cfg;
        lock (_lock)
        {
            _ledger.Automation ??= new();
            cfg = _ledger.Automation;
        }
        string dropDir = GetEffectiveDropFolderPath();
        int pendingArchives = 0;
        if (Directory.Exists(dropDir))
        {
            try
            {
                pendingArchives = Directory.EnumerateFiles(dropDir, "*.*", SearchOption.TopDirectoryOnly)
                    .Count(f => Regex.IsMatch(Path.GetExtension(f), @"^\.(zip|7z|rar)$", RegexOptions.IgnoreCase));
            }
            catch { }
        }
        return new
        {
            ok = true,
            autoWatchDropFolder = cfg.AutoWatchDropFolder,
            dropFolderPath = dropDir,
            customDropFolderPath = cfg.DropFolderPath,
            pendingDropArchives = pendingArchives,
            idleAutoScanEnabled = cfg.IdleAutoScanEnabled,
            idleAutoPatchDeltasEnabled = cfg.IdleAutoPatchDeltasEnabled,
            idleScanIntervalHours = Math.Clamp(cfg.IdleScanIntervalHours, 1, 72),
            maxAutoPatchSizeGb = cfg.MaxAutoPatchSizeGb,
            lastAutoScanIso = cfg.LastAutoScanIso,
            lastDropAppliedNote = cfg.LastDropAppliedNote,
            gameCurrentlyActive = _overlay.IsGameCurrentlyActive()
        };
    }

    public object SaveAutomationConfig(JsonElement body)
    {
        bool ensureFolder = false;
        lock (_lock)
        {
            _ledger.Automation ??= new();
            var a = _ledger.Automation;
            if (body.TryGetProperty("autoWatchDropFolder", out var aw) && (aw.ValueKind == JsonValueKind.True || aw.ValueKind == JsonValueKind.False))
            {
                a.AutoWatchDropFolder = aw.GetBoolean();
                if (a.AutoWatchDropFolder) ensureFolder = true;
            }
            if (body.TryGetProperty("dropFolderPath", out var df) && df.ValueKind == JsonValueKind.String)
                a.DropFolderPath = df.GetString()?.Trim() ?? "";
            if (body.TryGetProperty("idleAutoScanEnabled", out var ia) && (ia.ValueKind == JsonValueKind.True || ia.ValueKind == JsonValueKind.False))
                a.IdleAutoScanEnabled = ia.GetBoolean();
            if (body.TryGetProperty("idleAutoPatchDeltasEnabled", out var ip) && (ip.ValueKind == JsonValueKind.True || ip.ValueKind == JsonValueKind.False))
                a.IdleAutoPatchDeltasEnabled = ip.GetBoolean();
            if (body.TryGetProperty("idleScanIntervalHours", out var ih) && ih.TryGetInt32(out int hrs))
                a.IdleScanIntervalHours = Math.Clamp(hrs, 1, 72);
            if (body.TryGetProperty("maxAutoPatchSizeGb", out var ms) && ms.TryGetDouble(out double capGb))
                a.MaxAutoPatchSizeGb = Math.Max(0, Math.Round(capGb, 1));
            SaveLedgerLocked();
        }
        if (ensureFolder)
        {
            try
            {
                string dir = GetEffectiveDropFolderPath();
                Directory.CreateDirectory(dir);
                Directory.CreateDirectory(Path.Combine(dir, "Applied"));
            }
            catch { }
        }
        return new { ok = true, automation = GetAutomationState(), message = "Saved Automatic Game Updater settings!" };
    }

    public object OpenDropFolder()
    {
        try
        {
            string dir = GetEffectiveDropFolderPath();
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(Path.Combine(dir, "Applied"));
            _runner.LaunchDetached("explorer.exe", $"\"{dir}\"");
            return new { ok = true, dropFolderPath = dir, message = $"Opened Auto-Patch Drop Folder: {dir}" };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not open drop folder: {ex.Message}" };
        }
    }

    private static double ParseApproxSizeGb(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        string clean = raw.Replace('\u00A0', ' ').Replace(',', '.');
        var m = Regex.Match(clean, @"(\d+(?:\.\d+)?)\s*(KiB|MiB|GiB|KB|MB|GB)\b", RegexOptions.IgnoreCase);
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return 0;
        string unit = m.Groups[2].Value.ToUpperInvariant();
        if (unit.StartsWith("G")) return val;
        if (unit.StartsWith("M")) return val / 1024.0;
        if (unit.StartsWith("K")) return val / (1024.0 * 1024.0);
        return 0;
    }

    private static readonly Regex ExplicitDeltaPatchRx = new(
        @"(?i)(?:\b(?:update\s+only|patch\s+only|hotfix\s+only|fix\s+only|crack\s*fix|update\s+v?\d|patch\s+v?\d|hotfix\s+v?\d|aio\s+update|elamigos\s+update|rune\s+update|tenoke\s+update|gog\s+patch|delta\s+patch)\b|\bv?\d[\d.]*\s*(?:to|->)\s*v?\d[\d.]*)",
        RegexOptions.Compiled);

    private static readonly Regex FullBuildReleaseRx = new(
        @"(?i)\b(full\s+game|repack|portable|pre-?installed|incl\.?\s*all\s*dlcs?|complete\s+edition|goty\s+edition|definitive\s+edition|gog\s+rip)\b",
        RegexOptions.Compiled);

    public static (bool Supported, string Mode) ClassifySmartDeltaCapability(UpstreamUpdateCandidate? c)
    {
        if (c == null || c.Links == null || c.Links.Count == 0) return (false, "");
        string k = (c.Kind ?? "").Trim().ToLowerInvariant();
        if (k == "gog-client-unmanaged") return (false, "");
        if (IsDeltaPatchCandidate(c.Kind, c.ReleaseTitle, c.IsPatchOnly)) return (true, "native-delta");

        string title = c.ReleaseTitle ?? "";
        bool titleForcesSolidArchive = Regex.IsMatch(title, @"(?i)\.(rar|7z)\b");

        // 1. HTTP Range ZIP Central-Directory Delta (Pixeldrain, Gofile, Buzzheavier, MediaFire, Direct .zip, Debrid)
        bool hasRangeCapableHttpZip = !titleForcesSolidArchive && c.Links.Any(l =>
            !l.IsMagnet &&
            (l.IsDirectInApp
             || l.DebridCached
             || Regex.IsMatch(l.Uri ?? "", @"(?i)(pixeldrain\.com|gofile\.io|buzzheavier\.com|bzzhr\.|bhvr\.cc|mediafire\.com|\.zip(\?|$|#))")) &&
            !Regex.IsMatch(l.Uri ?? "", @"(?i)\.(rar|7z|exe|iso)(\?|$|#)"));
        if (hasRangeCapableHttpZip)
            return (true, "zip-range");

        // 2. BitTorrent Local-File Pre-Seed Piece-Hash Delta (Unpacked Portable / Pre-Installed / Steam-Rip magnet torrents)
        bool isUnpackedFolderTorrent = c.Links.Any(l => l.IsMagnet)
            && Regex.IsMatch(title, @"(?i)\b(portable|pre-?instalado|pre-?installed|steam-?rip|папка\s+игры)\b")
            && !Regex.IsMatch(title, @"(?i)\b(fitgirl|dodi|repack|elamigos)\b");
        if (isUnpackedFolderTorrent)
            return (true, "torrent-seed");

        return (false, "");
    }

    public static bool IsFalsePositiveCandidateForGame(
        string gameName,
        string localVer,
        bool isSteamApiDrmFree,
        string? sourceName,
        string? releaseTitle,
        string? candVer,
        IReadOnlyCollection<string>? siblingCandidateVersions = null)
    {
        string title = (releaseTitle ?? "").Trim();
        if (string.IsNullOrEmpty(title)) return false;

        // 1. Multi-game anthology / bundle guard (e.g. "Detention + Devotion (1.4.0 / 1.0.5)" or "Railroad Tycoon Deluxe / 2 / 3 (2.0 / 1.56 / 1.05)")
        if (Regex.IsMatch(title, @"\(\s*v?\d[\d.a-z]*[^)]*\s/\s*v?\d[\d.a-z]*[^)]*\)", RegexOptions.IgnoreCase)
            && (title.Contains(" + ") || Regex.IsMatch(title, @"[A-Za-z0-9]\s+/\s+[A-Za-z]")))
        {
            return true;
        }

        // 2. Leading-zero decimal typo guard (e.g. Persona 5 Royal local 1.0.3 vs SteamGG typo "1.3B" when sibling has "1.03B")
        if (!string.IsNullOrEmpty(candVer) && !string.IsNullOrEmpty(localVer))
        {
            var lv = ParseTypedVersion(localVer);
            var cv = ParseTypedVersion(candVer);
            if (lv.Family == VerFamily.Semantic && lv.Parts.Count >= 3 && lv.Parts[1] == 0 && lv.Parts[2] > 0
                && cv.Family == VerFamily.Semantic && cv.Parts.Count == 2 && cv.Parts[0] == lv.Parts[0] && cv.Parts[1] == lv.Parts[2])
            {
                string zeroPadded = $"{lv.Parts[0]}.0{lv.Parts[2]}";
                if (siblingCandidateVersions != null && siblingCandidateVersions.Any(sv => sv.StartsWith(zeroPadded, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }

            // 3. GOG internal build-counter / wrapper mismatch on Steam-API DRM-Free installs
            //    (e.g. Kingdom Come: Deliverance II Steam 1.5.6 vs GOG 1.5.58; Skyrim SE Steam 1.5.97 / 1.6.1170 vs GOG wrapper 2.11.1)
            bool isGogRelease = string.Equals(sourceName, "GOG", StringComparison.OrdinalIgnoreCase)
                             || Regex.IsMatch(title, @"(?i)(\[GOG\]|\bLicense\s+GOG\b|\bGOG\s+rip\b)");
            if (isSteamApiDrmFree && isGogRelease && lv.Family == VerFamily.Semantic && cv.Family == VerFamily.Semantic)
            {
                if (lv.Parts.Count >= 3 && cv.Parts.Count >= 3
                    && lv.Parts[0] == cv.Parts[0] && lv.Parts[1] == cv.Parts[1]
                    && lv.Parts[2] < 15 && cv.Parts[2] >= 25)
                {
                    return true;
                }
            }

            // Skyrim Special Edition GOG wrapper v2.11.1 vs real Skyrim EXE version 1.5.x / 1.6.x
            if (NormalizeTitleKey(gameName).Contains("skyrimspecialedition", StringComparison.Ordinal)
                && lv.Family == VerFamily.Semantic && lv.Parts.Count >= 2 && lv.Parts[0] == 1
                && cv.Family == VerFamily.Semantic && cv.Parts.Count >= 1 && cv.Parts[0] >= 2)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsMatchingStandalonePatchTitle(string gameName, string? torrentName)
    {
        if (string.IsNullOrWhiteSpace(gameName) || string.IsNullOrWhiteSpace(torrentName))
            return false;

        var splitMatch = Regex.Match(torrentName, @"(?i)\b(update|patch|hotfix|crack\s*fix)\b");
        if (!splitMatch.Success) return false;

        string prefix = torrentName[..splitMatch.Index].Trim();
        string wantKey = NormalizeTitleKey(gameName);
        string gotKey = NormalizeTitleKey(prefix);
        if (string.IsNullOrEmpty(wantKey) || string.IsNullOrEmpty(gotKey)) return false;

        if (gotKey.Equals(wantKey, StringComparison.Ordinal)) return true;
        if (!gotKey.StartsWith(wantKey, StringComparison.Ordinal)) return false;

        // If torrent prefix adds extra tokens after gameName (e.g. "Gold Edition", "Relics of Barkuna", "Royalty and Legacy"),
        // allow subtitle/edition words ONLY if the first extra character is NOT a digit or Roman numeral sequel marker!
        string remainder = gotKey[wantKey.Length..];
        if (char.IsDigit(remainder[0])) return false;
        if (Regex.IsMatch(remainder, @"^(ii|iii|iv|vi|vii|viii|ix|remake|rebirth|reloaded|2|3|4)")) return false;
        // Guard numbered series collision e.g. "Resident Evil" vs "Resident Evil Village"
        if (!Regex.IsMatch(wantKey, @"\d$") && remainder.StartsWith("village", StringComparison.Ordinal)) return false;
        return true;
    }

    private async Task<List<UpstreamUpdateCandidate>> QueryStandaloneDeltaPatchTorrentsAsync(
        string gameName,
        string localVer,
        bool isBatchScan)
    {
        var results = new List<UpstreamUpdateCandidate>();
        string cleanSearch = Regex.Replace(gameName ?? "", @"[:™®©\-–—]+", " ");
        cleanSearch = Regex.Replace(cleanSearch, @"\s+", " ").Trim();
        if (cleanSearch.Length < 3) return results;

        string apiUrl = $"https://apibay.org/q.php?q={Uri.EscapeDataString(cleanSearch + " Update")}&cat=400";
        string json = await HttpGetFastAsync(apiUrl, isBatchScan ? 3200 : 5000);
        if (string.IsNullOrWhiteSpace(json)) return results;

        var arr = JsonNode.Parse(json)?.AsArray();
        if (arr == null) return results;

        foreach (var item in arr.OfType<JsonObject>())
        {
            string id = item["id"]?.ToString() ?? "0";
            if (id == "0") continue;
            string tName = (item["name"]?.ToString() ?? "").Trim();
            string infoHash = (item["info_hash"]?.ToString() ?? "").Trim();
            if (string.IsNullOrEmpty(tName) || infoHash.Length != 40) continue;

            int.TryParse(item["seeders"]?.ToString(), out int seeds);
            long.TryParse(item["size"]?.ToString(), out long sizeBytes);
            long.TryParse(item["added"]?.ToString(), out long addedUnix);

            // Must be seeded, between 1 MB and 12 GB, and strictly match target game title as a delta patch!
            if (seeds < 1 || sizeBytes < 1024L * 1024 || sizeBytes > 12L * 1024 * 1024 * 1024) continue;
            if (!IsMatchingStandalonePatchTitle(gameName!, tName)) continue;
            if (!IsDeltaPatchCandidate("hydra", tName, false)) continue;

            string candVer = ExtractVersionFromText(tName);
            if (string.IsNullOrEmpty(candVer)) continue;

            int? cmp = CompareGameVersions(candVer, localVer);
            bool isNewer = cmp == 1;
            string pubDate = addedUnix > 946684800
                ? DateTimeOffset.FromUnixTimeSeconds(addedUnix).UtcDateTime.ToString("yyyy-MM-dd")
                : "";
            double mb = sizeBytes / (1024.0 * 1024.0);
            string szStr = mb >= 1024.0 ? $"{Math.Round(mb / 1024.0, 2)} GB" : $"{Math.Round(mb, 1)} MB";
            string magnet = DownloadsTrackerService.BoostMagnetTrackers($"magnet:?xt=urn:btih:{infoHash}&dn={Uri.EscapeDataString(tName)}");

            results.Add(new UpstreamUpdateCandidate
            {
                SourceName = $"Scene Delta Patch ({seeds} seeds)",
                Kind = "hydra-patch",
                ReleaseTitle = tName,
                DetectedVersion = candVer,
                PublishedDate = pubDate,
                FileSize = szStr,
                IsPatchOnly = true,
                SupportsSmartDelta = true,
                SmartDeltaMode = "native-delta",
                IsNewerThanLocal = isNewer,
                NewerReason = isNewer ? $"Delta Patch v{candVer} > Installed {localVer}" : (cmp == 0 ? "Same as installed version" : ""),
                Links = new List<UpstreamLinkOption>
                {
                    new()
                    {
                        Uri = magnet,
                        Label = $"Delta Patch Magnet ({szStr}, {seeds} seeds)",
                        IsMagnet = true,
                        IsDirectInApp = true
                    }
                }
            });
        }

        return results
            .OrderByDescending(r => r.IsNewerThanLocal)
            .ThenByDescending(r => r.DetectedVersion)
            .Take(6)
            .ToList();
    }

    public static bool IsDeltaPatchCandidate(string? kind, string? releaseTitle, bool flaggedPatchOnly)
    {
        string k = (kind ?? "").Trim().ToLowerInvariant();
        if (k == "gog-client-unmanaged") return false;
        if (k is "steam-official" or "legendary-epic" or "gog-official" or "github-release" or "hydra-patch")
            return true;
        if (flaggedPatchOnly) return true;
        string t = (releaseTitle ?? "").Trim();
        if (string.IsNullOrEmpty(t)) return false;
        if (!ExplicitDeltaPatchRx.IsMatch(t)) return false;
        // Guard against full repacks whose title happens to contain a version string without explicit patch/update-only markers
        if (FullBuildReleaseRx.IsMatch(t) && !Regex.IsMatch(t, @"(?i)\b(update\s+only|patch\s+only|hotfix\s+only|fix\s+only|crack\s*fix|elamigos\s+update|rune\s+update|tenoke\s+update|delta\s+patch)\b|\bv?\d[\d.]*\s*(?:to|->)\s*v?\d[\d.]*"))
            return false;
        return true;
    }

    public static (string Type, bool HasDeltaPatch, bool HasFullRedownload, string DeltaPatchSize, string FullBuildSize) ClassifyUpdateDelivery(
        string channel,
        bool steamQueuedUpdate,
        bool hasUpdate,
        CachedUpstreamCheckResult? upstream)
    {
        if (!hasUpdate) return ("none", false, false, "", "");
        if (steamQueuedUpdate || channel.Equals("Steam", StringComparison.OrdinalIgnoreCase))
            return ("delta_patch", true, false, "", "");
        if (channel.Equals("Epic", StringComparison.OrdinalIgnoreCase))
            return ("delta_patch", true, false, "", "");

        var cands = upstream?.Candidates ?? new List<UpstreamUpdateCandidate>();
        // STRICTLY consider candidates that are actually NEWER than the installed build!
        // Never classify an older/same-version archive as a downloadable update!
        var relevant = cands.Where(c => c.IsNewerThanLocal && c.Links.Count > 0).ToList();

        UpstreamUpdateCandidate? bestDelta = null;
        UpstreamUpdateCandidate? bestFull = null;
        foreach (var c in relevant)
        {
            if (string.Equals(c.Kind, "gog-client-unmanaged", StringComparison.OrdinalIgnoreCase))
                continue;
            bool isDelta = IsDeltaPatchCandidate(c.Kind, c.ReleaseTitle, c.IsPatchOnly);
            if (isDelta && bestDelta == null) bestDelta = c;
            else if (!isDelta && bestFull == null) bestFull = c;
        }

        if (bestDelta != null)
            return ("delta_patch", true, bestFull != null, bestDelta.FileSize ?? "", bestFull?.FileSize ?? "");
        if (bestFull != null)
            return ("full_redownload", false, true, "", bestFull.FileSize ?? "");
        return ("patch_announced", false, false, "", "");
    }

    public async Task<object> BatchAutoPatchReadyGamesAsync(double? maxSizeGbOverride = null, bool includeFullBuilds = false, bool patchesOnly = true)
    {
        double capGb;
        lock (_lock)
        {
            _ledger.Automation ??= new();
            capGb = includeFullBuilds ? 0 : (maxSizeGbOverride ?? _ledger.Automation.MaxAutoPatchSizeGb);
        }
        bool strictPatchesOnly = patchesOnly && !includeFullBuilds;

        var invNode = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all"));
        var rows = invNode?["games"]?.AsArray()?.OfType<JsonObject>().ToList() ?? new();

        int startedCount = 0;
        int steamWokenCount = 0;
        int gogWokenCount = 0;
        var startedGames = new List<string>();
        var skippedFullBuilds = new List<string>();
        var skippedLarge = new List<string>();
        var skippedManual = new List<string>();

        bool wokeSteamOnce = false;

        foreach (var g in rows)
        {
            if (g["ignoreUpdates"]?.GetValue<bool>() == true) continue;
            bool hasUpd = g["hasUpdate"]?.GetValue<bool>() ?? false;
            if (!hasUpd) continue;

            string gid = g["id"]?.ToString() ?? "";
            string name = g["name"]?.ToString() ?? "Game";
            string channel = g["channel"]?.ToString() ?? "DRM-Free";
            string installDir = g["installDir"]?.ToString() ?? "";

            // Skip if an active in-place job is already running for this game
            if (_upgradeJobs.Values.Any(j => j.GameId.Equals(gid, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(j.FinishedAt) && !j.IsError))
                continue;

            if (channel == "Steam")
            {
                string stmAppId = g["steamAppId"]?.ToString() ?? "";
                bool hasShieldableItems = (g["protectedBadges"] as JsonArray)?.Count > 0;
                if (hasShieldableItems && !string.IsNullOrEmpty(gid))
                {
                    try { await CreateStandaloneModAndConfigShieldAsync(gid); } catch { }
                }
                if (TriggerSilentSteamAppUpdate(stmAppId))
                {
                    steamWokenCount++;
                    startedGames.Add($"{name} (Steam +{stmAppId})");
                }
                else if (!wokeSteamOnce)
                {
                    wokeSteamOnce = true;
                    steamWokenCount++;
                    _runner.LaunchDetached("steam://open/downloads");
                }
                continue;
            }

            if (!string.IsNullOrEmpty(installDir) && IsAnyProcessRunningInsideDirectory(installDir, out string runExe))
            {
                skippedManual.Add($"{name} (currently running: {runExe})");
                continue;
            }

            if (channel == "Epic")
            {
                string epicApp = g["epicAppName"]?.ToString() ?? "";
                if (!string.IsNullOrEmpty(epicApp))
                {
                    _hydraParity.EnqueueLegendaryUpdate(epicApp, name);
                    startedCount++;
                    startedGames.Add($"{name} (Epic Legendary)");
                    continue;
                }
            }

            var cands = g["upstream"]?["candidates"]?.AsArray()?.OfType<JsonObject>().ToList() ?? new();
            // Strictly consider ONLY candidates verified newer than the locally installed build!
            var newerCands = cands.Where(c => c["isNewerThanLocal"]?.GetValue<bool>() == true).ToList();
            if (newerCands.Count == 0)
            {
                skippedManual.Add($"{name} (patch announced — no newer build archive uploaded yet)");
                continue;
            }

            // Rank candidates: GitHub / Patch-Only / Smaller delta first, with direct in-app or magnet links
            JsonObject? chosenCand = null;
            JsonObject? chosenLink = null;
            double chosenSizeGb = 0;
            bool sawOversizedCandidate = false;
            string oversizedLabel = "";
            bool sawFullBuildOnly = false;
            string fullBuildLabel = "";

            var orderedCands = newerCands
                .Select(c =>
                {
                    bool isPatch = IsDeltaPatchCandidate(
                        c["kind"]?.ToString(),
                        c["releaseTitle"]?.ToString(),
                        c["isPatchOnly"]?.GetValue<bool>() == true);
                    double sz = ParseApproxSizeGb(c["fileSize"]?.ToString());
                    return (Cand: c, IsPatch: isPatch, SizeGb: sz);
                })
                .OrderByDescending(x => x.IsPatch)
                .ThenBy(x => x.SizeGb <= 0 ? 50.0 : x.SizeGb)
                .ToList();

            foreach (var entry in orderedCands)
            {
                var links = entry.Cand["links"]?.AsArray()?.OfType<JsonObject>().ToList() ?? new();
                if (links.Count == 0) continue;

                // Handle official GOG Galaxy updater candidate cleanly (native delta updater!)
                if (string.Equals(entry.Cand["kind"]?.ToString(), "gog-official", StringComparison.OrdinalIgnoreCase))
                {
                    string gogUri = links[0]["uri"]?.ToString() ?? "";
                    if (gogUri.StartsWith("goggalaxy://", StringComparison.OrdinalIgnoreCase))
                    {
                        _runner.LaunchDetached(gogUri);
                        gogWokenCount++;
                        chosenCand = null;
                        sawOversizedCandidate = false;
                        sawFullBuildOnly = false;
                        break;
                    }
                }

                // In strict Delta Patches Only mode, NEVER trigger a full-game re-download archive!
                if (strictPatchesOnly && !entry.IsPatch)
                {
                    if (!sawFullBuildOnly)
                    {
                        sawFullBuildOnly = true;
                        string szTxt = entry.Cand["fileSize"]?.ToString() ?? (entry.SizeGb > 0 ? $"{Math.Round(entry.SizeGb, 1)} GB" : "Full Build");
                        fullBuildLabel = $"{name} ({szTxt} full re-download)";
                    }
                    continue;
                }

                var directOrTorrent = links.FirstOrDefault(l => l["debridCached"]?.GetValue<bool>() == true)
                    ?? links.FirstOrDefault(l => l["isDirectInApp"]?.GetValue<bool>() == true && l["isMagnet"]?.GetValue<bool>() != true)
                    ?? links.FirstOrDefault(l => l["isDirectInApp"]?.GetValue<bool>() == true);

                if (directOrTorrent == null) continue;

                if (capGb > 0 && entry.SizeGb > capGb)
                {
                    if (!sawOversizedCandidate)
                    {
                        sawOversizedCandidate = true;
                        oversizedLabel = $"{name} ({Math.Round(entry.SizeGb, 1)} GB > {capGb} GB cap)";
                    }
                    continue;
                }

                chosenCand = entry.Cand;
                chosenLink = directOrTorrent;
                chosenSizeGb = entry.SizeGb;
                break;
            }

            if (chosenCand != null && chosenLink != null)
            {
                string uri = chosenLink["uri"]?.ToString() ?? "";
                string ver = chosenCand["detectedVersion"]?.ToString() ?? g["upstream"]?["latestVersion"]?.ToString() ?? "Updated";
                string srcName = chosenCand["sourceName"]?.ToString() ?? "Auto-Patch";
                bool isDelta = IsDeltaPatchCandidate(chosenCand["kind"]?.ToString(), chosenCand["releaseTitle"]?.ToString(), chosenCand["isPatchOnly"]?.GetValue<bool>() == true);
                var stRes = await StartRemoteInPlaceUpdateAsync(gid, uri, ver, $"{srcName} ({(isDelta ? "Delta Patch" : "Full Build")})");
                var stNode = JsonSerializer.SerializeToNode(stRes);
                if (stNode?["ok"]?.GetValue<bool>() == true)
                {
                    startedCount++;
                    startedGames.Add($"{name} -> {ver}");
                }
                else
                {
                    skippedManual.Add($"{name} (requires browser hoster click)");
                }
            }
            else if (sawFullBuildOnly)
            {
                skippedFullBuilds.Add(fullBuildLabel);
            }
            else if (sawOversizedCandidate)
            {
                skippedLarge.Add(oversizedLabel);
            }
            else if (gogWokenCount == 0)
            {
                skippedManual.Add($"{name} (patch announced — no direct in-app archive yet)");
            }
        }

        var msgParts = new List<string>();
        if (startedCount > 0) msgParts.Add($"Started {startedCount} {(strictPatchesOnly ? "delta patch(es)" : "in-place upgrade(s)")}: {string.Join(", ", startedGames.Take(5))}");
        if (steamWokenCount > 0) msgParts.Add($"Woke Steam for {steamWokenCount} delta update(s)");
        if (gogWokenCount > 0) msgParts.Add($"Opened GOG Galaxy for {gogWokenCount} GOG delta update(s)");
        if (skippedFullBuilds.Count > 0) msgParts.Add($"Skipped {skippedFullBuilds.Count} full re-download(s) (not delta patches: {string.Join(", ", skippedFullBuilds.Take(3))})");
        if (skippedLarge.Count > 0) msgParts.Add($"Skipped {skippedLarge.Count} large build(s) > {capGb} GB cap ({string.Join(", ", skippedLarge.Take(3))})");
        if (msgParts.Count == 0)
            msgParts.Add(skippedManual.Count > 0
                ? $"No direct delta patches ready to auto-start ({skippedManual.Count} item(s) have no delta patch archive yet)."
                : "No pending delta patches to run!");

        string finalMsg = string.Join(" • ", msgParts);
        _runner.Log("Auto-Patch Batch", finalMsg);
        LiveEventBus.Emit(
            category: startedCount > 0 || steamWokenCount > 0 || gogWokenCount > 0 ? "download_started" : "action_applied",
            title: strictPatchesOnly ? "Batch Delta Patches Check Complete" : "Batch Game Upgrades Started",
            summary: finalMsg,
            severity: startedCount > 0 || steamWokenCount > 0 || gogWokenCount > 0 ? "success" : "info",
            details: msgParts,
            refreshTargets: new[] { "downloads", "updates", "games" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "Downloads Queue" },
            source: "Game Updater");
        return new
        {
            ok = true,
            patchesOnly = strictPatchesOnly,
            startedCount,
            steamWokenCount,
            gogWokenCount,
            skippedFullBuildsCount = skippedFullBuilds.Count,
            skippedLargeCount = skippedLarge.Count,
            skippedManualCount = skippedManual.Count,
            startedGames,
            skippedFullBuilds,
            skippedLarge,
            skippedManual,
            message = finalMsg
        };
    }

    private bool TriggerSilentSteamAppUpdate(string? steamAppId)
    {
        if (string.IsNullOrWhiteSpace(steamAppId) || !Regex.IsMatch(steamAppId.Trim(), @"^\d+$"))
            return false;
        string cleanId = steamAppId.Trim();
        string steamExe = UniversalPlatformResolver.ResolveSteamExe(PcProfileManager.Current.SteamRoot);
        if (!string.IsNullOrEmpty(steamExe) && File.Exists(steamExe))
        {
            _runner.LaunchDetached(steamExe, $"+app_install {cleanId}", Path.GetDirectoryName(steamExe));
            return true;
        }
        _runner.LaunchDetached($"steam://install/{cleanId}");
        return true;
    }

    public async Task<object> PollDropFolderOnceAsync(bool forceEvenIfToggleOff = false)
    {
        if (!forceEvenIfToggleOff)
        {
            bool enabled;
            lock (_lock)
            {
                _ledger.Automation ??= new();
                enabled = _ledger.Automation.AutoWatchDropFolder;
            }
            if (!enabled) return new { ok = true, appliedCount = 0, message = "Auto-Watch Drop Folder is currently OFF." };
        }

        if (!await _dropGate.WaitAsync(0))
            return new { ok = true, appliedCount = 0, message = "Drop-folder scan already in progress." };

        try
        {
            string dropDir = GetEffectiveDropFolderPath();
            if (!Directory.Exists(dropDir))
            {
                if (forceEvenIfToggleOff) Directory.CreateDirectory(dropDir);
                return new { ok = true, appliedCount = 0, dropFolderPath = dropDir, message = $"No patch archives waiting in {dropDir}." };
            }

            var archives = Directory.EnumerateFiles(dropDir, "*.*", SearchOption.TopDirectoryOnly)
                .Where(f => Regex.IsMatch(Path.GetExtension(f), @"^\.(zip|7z|rar)$", RegexOptions.IgnoreCase))
                .OrderBy(File.GetLastWriteTimeUtc)
                .ToList();

            if (archives.Count == 0)
                return new { ok = true, appliedCount = 0, dropFolderPath = dropDir, message = $"No .zip / .7z / .rar patch archives waiting in {dropDir}." };

            var invNode = JsonSerializer.SerializeToNode(GetInstalledGamesUpdateInventory("all"));
            var installedGames = (invNode?["games"]?.AsArray()?.OfType<JsonObject>().ToList() ?? new())
                .Select(g => (
                    Id: g["id"]?.ToString() ?? "",
                    Name: g["name"]?.ToString() ?? "",
                    Key: NormalizeTitleKey(g["name"]?.ToString()),
                    DirKey: NormalizeTitleKey(Path.GetFileName(g["installDir"]?.ToString() ?? ""))
                ))
                .Where(x => !string.IsNullOrEmpty(x.Id) && x.Key.Length >= 3)
                .OrderByDescending(x => x.Key.Length)
                .ToList();

            int appliedCount = 0;
            var appliedNotes = new List<string>();
            var unmatchedFiles = new List<string>();
            string appliedDir = Path.Combine(dropDir, "Applied");

            foreach (var arch in archives)
            {
                // Ensure file finished writing and is not locked by browser/downloader
                try
                {
                    var fi = new FileInfo(arch);
                    if (fi.Length < 16 || (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds < 1.5)
                        continue;
                    using var lockProbe = new FileStream(arch, FileMode.Open, FileAccess.Read, FileShare.None);
                }
                catch
                {
                    continue; // Still being written by browser/downloader
                }

                string stem = Path.GetFileNameWithoutExtension(arch);
                string cleanedStem = Regex.Replace(stem, @"(?i)\b(patch|update|hotfix|aio|elamigos|gog|setup|only|to|from|v?\d+(?:\.\d+)+[a-z]?)\b", " ");
                string archKey = NormalizeTitleKey(cleanedStem);
                if (string.IsNullOrEmpty(archKey)) archKey = NormalizeTitleKey(stem);

                var match = installedGames.FirstOrDefault(g =>
                    archKey.Equals(g.Key, StringComparison.OrdinalIgnoreCase)
                    || (g.Key.Length >= 4 && archKey.Contains(g.Key, StringComparison.OrdinalIgnoreCase))
                    || (g.DirKey.Length >= 5 && archKey.Contains(g.DirKey, StringComparison.OrdinalIgnoreCase)));

                if (string.IsNullOrEmpty(match.Id))
                {
                    unmatchedFiles.Add(Path.GetFileName(arch));
                    continue;
                }

                string detVer = ExtractVersionFromText(stem);
                var patchRes = await ApplyLocalArchiveOrFolderInPlaceAsync(match.Id, arch, string.IsNullOrEmpty(detVer) ? "Auto-Patched" : detVer);
                var pNode = JsonSerializer.SerializeToNode(patchRes);
                bool ok = pNode?["ok"]?.GetValue<bool>() == true;
                bool needsInteractive = pNode?["requiresInteractivePatcher"]?.GetValue<bool>() == true;

                if (ok && !needsInteractive)
                {
                    Directory.CreateDirectory(appliedDir);
                    string archivedDest = Path.Combine(appliedDir, $"{DateTime.Now:yyyyMMdd-HHmmss}_{Path.GetFileName(arch)}");
                    File.Move(arch, archivedDest, overwrite: true);
                    appliedCount++;
                    string note = $"{match.Name} -> {(string.IsNullOrEmpty(detVer) ? "Patched" : detVer)} ({DateTime.Now:HH:mm})";
                    appliedNotes.Add(note);
                    lock (_lock)
                    {
                        _ledger.Automation ??= new();
                        _ledger.Automation.LastDropAppliedNote = note;
                        SaveLedgerLocked();
                    }
                    _runner.Log("Auto-Patch Watcher", $"Automatically patched '{match.Name}' from drop folder ({Path.GetFileName(arch)})!");
                }
            }

            string summary = appliedCount > 0
                ? $"Auto-patched {appliedCount} game(s) from drop folder: {string.Join(", ", appliedNotes)}!"
                : (unmatchedFiles.Count > 0
                    ? $"Found {unmatchedFiles.Count} archive(s) in drop folder without an unambiguous game title match ({string.Join(", ", unmatchedFiles.Take(3))}) — rename with game title or apply via Tab 2."
                    : "Checked drop folder — no new completed patch archives.");

            return new
            {
                ok = true,
                appliedCount,
                appliedNotes,
                unmatchedFiles,
                dropFolderPath = dropDir,
                automation = GetAutomationState(),
                message = summary
            };
        }
        finally
        {
            _dropGate.Release();
        }
    }

    private async Task BackgroundAutoLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(8));
            while (await timer.WaitForNextTickAsync(ct))
            {
                // NEVER touch disk/network while a 3D game is active!
                if (_overlay.IsGameCurrentlyActive()) continue;

                bool watchDrop, idleScan, idlePatch;
                int intervalHrs;
                lock (_lock)
                {
                    _ledger.Automation ??= new();
                    watchDrop = _ledger.Automation.AutoWatchDropFolder;
                    idleScan = _ledger.Automation.IdleAutoScanEnabled;
                    idlePatch = _ledger.Automation.IdleAutoPatchDeltasEnabled;
                    intervalHrs = Math.Clamp(_ledger.Automation.IdleScanIntervalHours, 1, 72);
                }

                if (watchDrop)
                {
                    try { await PollDropFolderOnceAsync(forceEvenIfToggleOff: false); } catch { }
                }

                if (idleScan && (DateTime.UtcNow - _lastIdleScanUtc).TotalHours >= intervalHrs)
                {
                    _lastIdleScanUtc = DateTime.UtcNow;
                    try
                    {
                        await ScanLibraryUpdatesAsync("drmfree-and-gog", 80);
                        lock (_lock)
                        {
                            _ledger.Automation ??= new();
                            _ledger.Automation.LastAutoScanIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                            SaveLedgerLocked();
                        }
                        if (idlePatch)
                            await BatchAutoPatchReadyGamesAsync();
                    }
                    catch { }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    // =========================================================================
    // 4. UNIFIED NATIVE MULTI-LAUNCHER "UPDATE ALL GAMES & MODS" ORCHESTRATOR
    // =========================================================================
    public event Action<string>? UnifiedUpdateCompleted;

    public async Task<object> RunUnifiedUpdateAllAsync(bool wakeStoreClients = true)
    {
        var actions = new List<string>();

        // 1. Steam Pending Updates (trigger real silent background updates via steam.exe +app_install <appId>)
        int steamPending = 0;
        try
        {
            var stmNode = JsonSerializer.SerializeToNode(_hydraSteam.GetSteamStatusAndDownloads());
            var qArr = stmNode?["queuedUpdates"]?.AsArray();
            int qCnt = qArr?.Count ?? 0;
            int aCnt = stmNode?["activeDownloads"]?.AsArray()?.Count ?? 0;
            steamPending = qCnt + aCnt;
            if (steamPending > 0 && wakeStoreClients)
            {
                int triggeredSilent = 0;
                if (qArr != null)
                {
                    foreach (var qItem in qArr.OfType<JsonObject>())
                    {
                        string qAppId = qItem["appId"]?.ToString() ?? "";
                        if (TriggerSilentSteamAppUpdate(qAppId))
                            triggeredSilent++;
                    }
                }
                if (triggeredSilent == 0)
                    _runner.LaunchDetached("steam://open/downloads");
                actions.Add($"Steam: triggered {Math.Max(triggeredSilent, steamPending)} silent background update(s)");
            }
            else
            {
                actions.Add("Steam: 0 queued manifest updates");
            }
        }
        catch { }

        // 2, 3 & 4 in Parallel: Headless Epic Legendary + RenoDX HDR Shaders + GOG & DRM-Free Upstream Build Scan
        int epicQueued = 0;
        int hdrModsAvailable = 0;
        int drmAndGogUpdates = 0;

        var epicTask = Task.Run(async () =>
        {
            try
            {
                var legUpds = await _hydraParity.CheckLegendaryUpdatesListAsync();
                foreach (var lu in legUpds)
                {
                    _hydraParity.EnqueueLegendaryUpdate(lu.AppName, lu.Title);
                    Interlocked.Increment(ref epicQueued);
                }
            }
            catch { }
        });

        var hdrTask = Task.Run(async () =>
        {
            try
            {
                var modCheck = JsonSerializer.SerializeToNode(await _hdrGuard.CheckModUpdatesAsync());
                var addons = modCheck?["hdrAddons"]?.AsArray();
                if (addons != null)
                {
                    // Count unique upstream RenoDX shader URLs that have newer builds available
                    hdrModsAvailable = addons.OfType<JsonObject>()
                        .Where(ad => ad["hasUpdate"]?.GetValue<bool>() == true)
                        .Select(ad => ad["sourceUrl"]?.ToString() ?? "")
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count();
                }
            }
            catch { }
        });

        var drmScanTask = Task.Run(async () =>
        {
            try
            {
                var scanRes = JsonSerializer.SerializeToNode(await ScanLibraryUpdatesAsync("drmfree-and-gog", 120));
                drmAndGogUpdates = scanRes?["updatesFoundCount"]?.GetValue<int>() ?? 0;
            }
            catch { }
        });

        await Task.WhenAll(epicTask, hdrTask, drmScanTask);

        actions.Add(epicQueued > 0
            ? $"Epic (Legendary): auto-queued {epicQueued} headless update(s)"
            : "Epic (Legendary): 0 pending updates");
        actions.Add(hdrModsAvailable > 0
            ? $"HDR Shaders: {hdrModsAvailable} RenoDX upstream shader update(s) ready"
            : "HDR Shaders: all RenoDX addons up to date");
        actions.Add($"DRM-Free & GOG: {drmAndGogUpdates} newer upstream build(s) detected");

        string summary = string.Join(" • ", actions);
        _runner.Log("Update All", summary);
        try { UnifiedUpdateCompleted?.Invoke(summary); } catch { }
        return new
        {
            ok = true,
            steamPending,
            epicQueued,
            hdrModsAvailable,
            drmAndGogUpdates,
            actions,
            message = summary
        };
    }
}
