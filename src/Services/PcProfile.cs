using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

/// <summary>
/// Portable machine configuration stored at &lt;GameToolsDir&gt;\pc-profile.json.
/// Auto-detects user profile, Steam libraries, game vaults, media roots, tools,
/// displays/nits, Volume GUIDs, hardware SeekPenalty HDD protection, and optional
/// LG TV settings so zero personal paths/IPs/MACs are hardcoded in source code.
/// </summary>
public sealed class PcProfile
{
    public int SchemaVersion { get; set; } = 2;
    public string MachineName { get; set; } = Environment.MachineName;
    public string UserProfileDir { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string GameToolsDir { get; set; } = "";
    public string WorkspaceDir { get; set; } = "";
    public string DownloadsDir { get; set; } = "";
    public string MusicLibraryDir { get; set; } = "";
    public bool QbitNoSeedAutoRemove { get; set; }

    // Game Vaults & Media Roots
    public string PrimaryGameVault { get; set; } = "";
    public List<string> ExtraGameVaults { get; set; } = new();
    public string PrimaryFilmDir { get; set; } = "";
    public List<string> FilmRoots { get; set; } = new();
    public List<string> MovieDriveRoots { get; set; } = new();
    public List<string> ExtraFilmVaults { get; set; } = new();
    public string ArchiveFilmRoot { get; set; } = "";
    public List<string> SeriesRoots { get; set; } = new();
    public bool DisableArchiveHddWake { get; set; } = true;
    public List<string> ManualWakeAllowedDrives { get; set; } = new();
    public List<string> ManualSleepingPaths { get; set; } = new();

    // Wave 7 Universal Portability, Save Vault, SystemState, AI Models, Emulators & Volume GUIDs
    public string SaveBackupRoot { get; set; } = "";
    public string SystemStateDir { get; set; } = "";
    public string NucleusCoopDir { get; set; } = "";
    public List<string> EmulatorRoots { get; set; } = new();
    public List<string> ExtraAiModelDirs { get; set; } = new();
    public List<string> ProtectedPaths { get; set; } = new();
    public Dictionary<string, string> KnownVolumeGuids { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Explicit Capability-Driven Audio & Display Profiles (replaces fragile file-existence owner heuristics)
    public string ActiveHeadphoneEqFile { get; set; } = "ucc-headphone-eq.txt";
    public string ActiveMicEqFile { get; set; } = "ucc-mic-dsp.txt";
    public string DisplayTierPreset { get; set; } = "auto_edid";
    public bool PortableUsbMode { get; set; }
    public bool PortableDualLibraryMerge { get; set; } = true;

    // External Tools (auto-discovered via UniversalPlatformResolver 5-Layer Engine)
    public string DwcExe { get; set; } = "";
    public string LgTvCliExe { get; set; } = "";
    public string FfmpegExe { get; set; } = "";
    public string FfprobeExe { get; set; } = "";
    public string YtDlpExe { get; set; } = "";
    public string MpvExe { get; set; } = "";
    public string VlcExe { get; set; } = "";
    public string HydraExe { get; set; } = "";
    public string HydraSevenZipExe { get; set; } = "";
    public string SteamRoot { get; set; } = "";
    public string ActiveSteamUserId { get; set; } = "";
    public string LocalAiLauncherCmd { get; set; } = "";
    public string SpecialKOsdPath { get; set; } = "";
    public string DefaultNexusUser { get; set; } = "";

    // Displays & 3-Tier HDR Peak Nits
    public string DeskDisplayLabel { get; set; } = "32\" 4K OLED";
    public string TvDisplayLabel { get; set; } = "48\" OLED TV";
    public string DeskDisplayMatch { get; set; } = "";
    public string CouchTvDisplayMatch { get; set; } = "";
    public int PeakNitsDesk4k { get; set; } = 1200;
    public int PeakNitsDesk480 { get; set; } = 500;
    public int PeakNitsTv { get; set; } = 800;

    // Network & Smart TV (populated from LGTV Companion config.json if present)
    public string LgTvName { get; set; } = "";
    public string LgTvIp { get; set; } = "";
    public string LgTvMac { get; set; } = "";
    public string BroadcastIp { get; set; } = "255.255.255.255";
    public bool AutoPowerOffTvOnDeskSwitch { get; set; } = true;
    public bool AutoCloseTvConsoleOnDeskSwitch { get; set; } = true;
    public bool AutoIngestDownloadsToLibrary { get; set; } = true;
    public bool AutoRescanOnHardwareAndDriverEvents { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasDedicatedOwnerHeadsetEq =>
        ActiveMicEqFile.Contains("mmx330pro", StringComparison.OrdinalIgnoreCase)
        || ActiveHeadphoneEqFile.Contains("mmx330pro", StringComparison.OrdinalIgnoreCase);

    public string ResolveSystemStateDir()
    {
        string raw = string.IsNullOrWhiteSpace(SystemStateDir)
            ? Path.Combine(GameToolsDir, "SystemState")
            : UniversalPlatformResolver.ExpandPortableTokens(SystemStateDir, this);
        return raw;
    }

    public string ResolveSaveBackupRoot()
    {
        if (!string.IsNullOrWhiteSpace(SaveBackupRoot))
            return UniversalPlatformResolver.ExpandPortableTokens(SaveBackupRoot, this);
        return Path.Combine(GameToolsDir, "SaveBackups");
    }

    public string ResolveSaveBackupSubDir(string childFolder) =>
        Path.Combine(ResolveSaveBackupRoot(), childFolder);

    public IEnumerable<string> AllGameVaults()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(PrimaryGameVault))
        {
            string exp = UniversalPlatformResolver.ExpandPortableTokens(PrimaryGameVault, this);
            if (seen.Add(exp)) yield return exp;
        }
        foreach (var v in ExtraGameVaults)
        {
            if (string.IsNullOrWhiteSpace(v)) continue;
            string exp = UniversalPlatformResolver.ExpandPortableTokens(v, this);
            if (seen.Add(exp)) yield return exp;
        }
    }

    public string ResolveGameSubPath(params string[] relativeCandidates)
    {
        foreach (var vault in AllGameVaults())
        {
            if (UniversalPlatformResolver.ShouldSkipSleepingStorage(vault, this)) continue;
            foreach (var rel in relativeCandidates)
            {
                string full = Path.Combine(vault, rel);
                if (File.Exists(full) || Directory.Exists(full))
                    return full;
            }
        }
        string root = !string.IsNullOrWhiteSpace(PrimaryGameVault)
            ? UniversalPlatformResolver.ExpandPortableTokens(PrimaryGameVault, this)
            : Path.Combine(UserProfileDir, "Games");
        return relativeCandidates.Length > 0 ? Path.Combine(root, relativeCandidates[0]) : root;
    }
}

public static class PcProfileManager
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public static PcProfile Current { get; private set; } = new();
    public static string ProfilePath { get; private set; } = "";
    public static bool PortableIsolatedMode { get; private set; }
    internal static bool SuppressHosting { get; set; }
    internal static bool LocalOnly => PortableIsolatedMode || SuppressHosting;

    private static readonly string SandboxRoot=Path.Combine(Path.GetTempPath(),"UCC-Tests",Guid.NewGuid().ToString("N"));
    internal static string ResolveGameToolsRoot(string? gameToolsOverride, bool isolatedMode) =>
        isolatedMode?FirstNonEmpty(gameToolsOverride,SandboxRoot):FirstNonEmpty(gameToolsOverride, Environment.GetEnvironmentVariable("UCC_GAMETOOLS_DIR"),
            ResolveAdjacentGameToolsDirFromBaseDirectory(isolatedMode),
            Path.Combine(UniversalPlatformResolver.MyDocumentsDir, "GameTools"));

    // Recovery must not deserialize, repair or rewrite the profile being recovered.
    internal static void PrepareRecovery(string root, bool isolatedMode)
    {
        PortableIsolatedMode = isolatedMode;
        ProfilePath = Path.Combine(root, "pc-profile.json");
        Current = new PcProfile { GameToolsDir = root, WorkspaceDir = root };
    }

    public static PcProfile Initialize(string? gameToolsOverride = null, string? workspaceOverride = null, string? profileOverride = null, bool isolatedMode = false, bool shadowReadOnlyCatalog = false)
    {
        PortableIsolatedMode = isolatedMode;
        string user = UniversalPlatformResolver.UserProfileDir;

        string gtDir = ResolveGameToolsRoot(gameToolsOverride, isolatedMode);

        bool portableMarker = !isolatedMode && (
            File.Exists(Path.Combine(gtDir, ".portable-mode"))
            || File.Exists(Path.Combine(AppContext.BaseDirectory, ".portable-mode"))
            || string.Equals(Environment.GetEnvironmentVariable("UCC_PORTABLE_USB"), "1", StringComparison.OrdinalIgnoreCase));

        string wsDir = FirstNonEmpty(
            workspaceOverride,
            isolatedMode?gtDir:Environment.GetEnvironmentVariable("UCC_WORKSPACE_DIR"),
            (!portableMarker && Directory.Exists(Path.Combine(user, "Downloads", "TheUltimateGamingSetup")))
                ? Path.Combine(user, "Downloads", "TheUltimateGamingSetup")
                : gtDir);

        Directory.CreateDirectory(gtDir);
        ProfilePath = FirstNonEmpty(profileOverride, Path.Combine(gtDir, "pc-profile.json"));

        var read=LoadProfileFile(ProfilePath);
        var loaded=read.Content;
        ProfileState=read.State;
        LastSaveError="";
        _recoveryStamp=read.Revision;
        bool isFirstWrite = loaded == null && ProfileState=="new";
        var profile = loaded ?? new PcProfile();
        if (portableMarker) profile.PortableUsbMode = true;

        bool gtRelocated = !string.IsNullOrWhiteSpace(profile.GameToolsDir)
            && !string.Equals(
                UniversalPlatformResolver.ExpandPortableTokens(profile.GameToolsDir, profile).TrimEnd('\\', '/'),
                gtDir.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);

        if (gtRelocated)
        {
            string oldPrefix = profile.GameToolsDir.TrimEnd('\\', '/') + "\\";
            string newPrefix = gtDir.TrimEnd('\\', '/') + "\\";
            UniversalPlatformResolver.RewriteDrivePrefixAcrossProfile(profile, oldPrefix, newPrefix);
        }

        profile.GameToolsDir = gtDir;
        profile.WorkspaceDir = wsDir;
        if (string.IsNullOrWhiteSpace(profile.UserProfileDir)) profile.UserProfileDir = user;
        if (string.IsNullOrWhiteSpace(profile.MachineName)) profile.MachineName = Environment.MachineName;

        // Expand any portable tokens across tool paths immediately so downstream File.Exists checks succeed seamlessly
        ExpandToolAndRootTokensInPlace(profile);

        // Heal physical Volume GUID drive-letter reassignments (<50 ms)
        var volRemaps = UniversalPlatformResolver.SyncAndHealVolumeGuids(profile, isolatedMode);
        bool volumeHealed = volRemaps.Count > 0;

        string normalizedSteamId3 = NormalizeSteamUserIdToId3(profile.ActiveSteamUserId);
        bool steamIdHealed = !string.Equals(profile.ActiveSteamUserId, normalizedSteamId3, StringComparison.Ordinal);
        if (steamIdHealed) profile.ActiveSteamUserId = normalizedSteamId3;

        bool bcastHealed = false;
        if (IsBogusBroadcastIp(profile.BroadcastIp))
        {
            string freshBcast = DetectBroadcastIp();
            if (!string.Equals(profile.BroadcastIp, freshBcast, StringComparison.OrdinalIgnoreCase))
            {
                profile.BroadcastIp = freshBcast;
                bcastHealed = true;
            }
        }

        // Strip accidental bare drive roots (e.g. "D:\", "Z:\") from ExtraGameVaults and auto-heal relocated LocalAiLauncherCmd
        bool extraVaultsCleaned = profile.ExtraGameVaults.RemoveAll(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= 3) > 0;
        bool localAiCmdHealed = false;
        if (!isolatedMode && !string.IsNullOrWhiteSpace(profile.LocalAiLauncherCmd) && !File.Exists(profile.LocalAiLauncherCmd))
        {
            string portCmd = Path.Combine(gtDir, @"LocalAI\llama-vulkan\Start-Llama-Vulkan-WebUI.cmd");
            if (File.Exists(portCmd))
            {
                profile.LocalAiLauncherCmd = portCmd;
                localAiCmdHealed = true;
            }
        }

        FillMissingWithAutoDetect(profile, isolatedMode, shadowReadOnlyCatalog);
        ExpandToolAndRootTokensInPlace(profile);
        Current = profile;

        if (!ReadOnly && (isFirstWrite || steamIdHealed || bcastHealed || gtRelocated || volumeHealed || extraVaultsCleaned || localAiCmdHealed))
        {
            Save(profile);
        }
        return profile;
    }

    private static void ExpandToolAndRootTokensInPlace(PcProfile p)
    {
        p.DwcExe = UniversalPlatformResolver.ExpandPortableTokens(p.DwcExe, p);
        p.YtDlpExe = UniversalPlatformResolver.ExpandPortableTokens(p.YtDlpExe, p);
        p.FfmpegExe = UniversalPlatformResolver.ExpandPortableTokens(p.FfmpegExe, p);
        p.FfprobeExe = UniversalPlatformResolver.ExpandPortableTokens(p.FfprobeExe, p);
        p.MpvExe = UniversalPlatformResolver.ExpandPortableTokens(p.MpvExe, p);
        p.VlcExe = UniversalPlatformResolver.ExpandPortableTokens(p.VlcExe, p);
        p.LgTvCliExe = UniversalPlatformResolver.ExpandPortableTokens(p.LgTvCliExe, p);
        p.HydraExe = UniversalPlatformResolver.ExpandPortableTokens(p.HydraExe, p);
        p.HydraSevenZipExe = UniversalPlatformResolver.ExpandPortableTokens(p.HydraSevenZipExe, p);
        p.LocalAiLauncherCmd = UniversalPlatformResolver.ExpandPortableTokens(p.LocalAiLauncherCmd, p);
        p.SpecialKOsdPath = UniversalPlatformResolver.ExpandPortableTokens(p.SpecialKOsdPath, p);
        p.SaveBackupRoot = UniversalPlatformResolver.ExpandPortableTokens(p.SaveBackupRoot, p);
        p.SystemStateDir = UniversalPlatformResolver.ExpandPortableTokens(p.SystemStateDir, p);
        p.NucleusCoopDir = UniversalPlatformResolver.ExpandPortableTokens(p.NucleusCoopDir, p);
        p.PrimaryGameVault = UniversalPlatformResolver.ExpandPortableTokens(p.PrimaryGameVault, p);
        p.PrimaryFilmDir = UniversalPlatformResolver.ExpandPortableTokens(p.PrimaryFilmDir, p);
        p.ArchiveFilmRoot = UniversalPlatformResolver.ExpandPortableTokens(p.ArchiveFilmRoot, p);
        p.MusicLibraryDir = UniversalPlatformResolver.ExpandPortableTokens(p.MusicLibraryDir, p);
        p.DownloadsDir = UniversalPlatformResolver.ExpandPortableTokens(p.DownloadsDir, p);
    }

    /// <summary>
    /// Self-locates GameToolsDir directly from the running executable's directory
    /// so moving the folder across drives works out of the box.
    /// </summary>
    private static string? ResolveAdjacentGameToolsDirFromBaseDirectory(bool isolatedMode)
    {
        if (isolatedMode) return null;
        try
        {
            string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var dir = new DirectoryInfo(baseDir);
            if (dir.Name.Equals("app", StringComparison.OrdinalIgnoreCase)
                && dir.Parent != null
                && dir.Parent.Name.Equals("ControlCenter", StringComparison.OrdinalIgnoreCase)
                && dir.Parent.Parent != null)
            {
                return dir.Parent.Parent.FullName;
            }
            if (File.Exists(Path.Combine(baseDir, "UltimateControlCenter.exe"))
                && (File.Exists(Path.Combine(baseDir, "pc-profile.json")) || Directory.Exists(Path.Combine(baseDir, "ControlCenter"))))
            {
                return baseDir;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Converts 64-bit SteamID64 to 32-bit SteamID3 (matching Steam\userdata\&lt;id&gt;\) so ActiveSteamUserId never holds a 17-digit ID.</summary>
    public static string NormalizeSteamUserIdToId3(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string trimmed = raw.Trim();
        if (ulong.TryParse(trimmed, out ulong n) && n > 76561197960265728UL)
            return (n - 76561197960265728UL).ToString();
        return trimmed;
    }

    public static (string MusicDir, string MoviesDir, string TvSeriesDir, string GamesDir, string DownloadsDir) GetDefaultMediaDirs(string? userProfileDir = null)
    {
        string user = !string.IsNullOrWhiteSpace(userProfileDir)
            ? userProfileDir
            : UniversalPlatformResolver.UserProfileDir;
        return (
            Path.Combine(user, "Music", "UCC Library"),
            Path.Combine(user, "Videos", "Movies"),
            Path.Combine(user, "Videos", "TV Series"),
            Path.Combine(user, "Games"),
            Path.Combine(user, "Downloads")
        );
    }

    public static PcProfile ReAutoDetectAndSave()
    {
        UniversalPlatformResolver.InvalidateToolCache();
        var fresh = new PcProfile
        {
            GameToolsDir = Current.GameToolsDir,
            WorkspaceDir = Current.WorkspaceDir,
            UserProfileDir = UniversalPlatformResolver.UserProfileDir,
            MachineName = Environment.MachineName,
            DeskDisplayLabel = Current.DeskDisplayLabel,
            TvDisplayLabel = Current.TvDisplayLabel,
            DeskDisplayMatch = Current.DeskDisplayMatch,
            CouchTvDisplayMatch = Current.CouchTvDisplayMatch,
            PeakNitsDesk4k = Current.PeakNitsDesk4k,
            PeakNitsDesk480 = Current.PeakNitsDesk480,
            PeakNitsTv = Current.PeakNitsTv,
            DisableArchiveHddWake = Current.DisableArchiveHddWake,
            ManualWakeAllowedDrives = new List<string>(Current.ManualWakeAllowedDrives),
            ManualSleepingPaths = new List<string>(Current.ManualSleepingPaths),
            MusicLibraryDir = Current.MusicLibraryDir,
            DownloadsDir = Current.DownloadsDir,
            QbitNoSeedAutoRemove = Current.QbitNoSeedAutoRemove,
            PrimaryGameVault = Current.PrimaryGameVault,
            ExtraGameVaults = new List<string>(Current.ExtraGameVaults),
            PrimaryFilmDir = Current.PrimaryFilmDir,
            FilmRoots = new List<string>(Current.FilmRoots),
            MovieDriveRoots = new List<string>(Current.MovieDriveRoots),
            ExtraFilmVaults = new List<string>(Current.ExtraFilmVaults),
            ArchiveFilmRoot = Current.ArchiveFilmRoot,
            SeriesRoots = new List<string>(Current.SeriesRoots),
            SaveBackupRoot = Current.SaveBackupRoot,
            SystemStateDir = Current.SystemStateDir,
            NucleusCoopDir = Current.NucleusCoopDir,
            EmulatorRoots = new List<string>(Current.EmulatorRoots),
            ExtraAiModelDirs = new List<string>(Current.ExtraAiModelDirs),
            ProtectedPaths = new List<string>(Current.ProtectedPaths),
            KnownVolumeGuids = new Dictionary<string, string>(Current.KnownVolumeGuids, StringComparer.OrdinalIgnoreCase),
            ActiveHeadphoneEqFile = Current.ActiveHeadphoneEqFile,
            ActiveMicEqFile = Current.ActiveMicEqFile,
            DisplayTierPreset = Current.DisplayTierPreset,
            PortableUsbMode = Current.PortableUsbMode,
            PortableDualLibraryMerge = Current.PortableDualLibraryMerge,
            ActiveSteamUserId = NormalizeSteamUserIdToId3(Current.ActiveSteamUserId),
            AutoPowerOffTvOnDeskSwitch = Current.AutoPowerOffTvOnDeskSwitch,
            AutoCloseTvConsoleOnDeskSwitch = Current.AutoCloseTvConsoleOnDeskSwitch,
            AutoIngestDownloadsToLibrary = Current.AutoIngestDownloadsToLibrary,
            AutoRescanOnHardwareAndDriverEvents = Current.AutoRescanOnHardwareAndDriverEvents
        };
        FillMissingWithAutoDetect(fresh, PortableIsolatedMode);
        ExpandToolAndRootTokensInPlace(fresh);
        Save(fresh);
        return Current;
    }

    public static void RefreshInstalledTools()
    {
        UniversalPlatformResolver.InvalidateToolCache();
        string localAppData = UniversalPlatformResolver.LocalAppDataDir;
        var p = Current;

        static bool Exists(string? path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

        if (!Exists(p.YtDlpExe))
            p.YtDlpExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("yt-dlp")) ?? p.YtDlpExe;
        if (!Exists(p.FfmpegExe))
            p.FfmpegExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("ffmpeg")) ?? p.FfmpegExe;
        if (!Exists(p.FfprobeExe))
            p.FfprobeExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("ffprobe")) ?? p.FfprobeExe;
        if (!Exists(p.MpvExe))
            p.MpvExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("mpv")) ?? p.MpvExe;
        if (!Exists(p.VlcExe))
            p.VlcExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("vlc")) ?? p.VlcExe;
        if (!Exists(p.LgTvCliExe))
            p.LgTvCliExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("lgtvcli")) ?? p.LgTvCliExe;

        if (!Exists(p.HydraExe))
            p.HydraExe = FirstExisting(
                Path.Combine(localAppData, @"Programs\Hydra Neo\Hydra Neo.exe"),
                Path.Combine(localAppData, @"Programs\Hydra\Hydra.exe"),
                Path.Combine(localAppData, @"Programs\hydralauncher\Hydra.exe"),
                UniversalPlatformResolver.FindViaPackageManagersAndPath("Hydra.exe", "HydraLauncher.Hydra*")) ?? p.HydraExe;

        if (!Exists(p.HydraSevenZipExe))
            p.HydraSevenZipExe = FirstExisting(
                Path.Combine(Path.GetDirectoryName(p.HydraExe) ?? "", "7z.exe"),
                NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("7z"))) ?? p.HydraSevenZipExe;

        Save(p);
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    public static string? FindOnLivePath(string exeName)
    {
        try
        {
            var dirs = new List<string>();
            string? procPath = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrWhiteSpace(procPath)) dirs.AddRange(procPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
            try
            {
                using var mk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
                string? mp = mk?.GetValue("Path") as string;
                if (!string.IsNullOrWhiteSpace(mp)) dirs.AddRange(mp.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
            }
            catch { }
            try
            {
                using var uk = Registry.CurrentUser.OpenSubKey(@"Environment");
                string? up = uk?.GetValue("Path") as string;
                if (!string.IsNullOrWhiteSpace(up)) dirs.AddRange(up.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
            }
            catch { }
            dirs.Add(Path.Combine(UniversalPlatformResolver.LocalAppDataDir, @"Microsoft\WinGet\Links"));
            dirs.Add(Path.Combine(UniversalPlatformResolver.UserProfileDir, @"scoop\shims"));
            dirs.Add(Path.Combine(UniversalPlatformResolver.ProgramDataDir, @"chocolatey\bin"));

            foreach (var raw in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string dir = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
                if (dir.Length == 0) continue;
                string cand = Path.Combine(dir, exeName);
                if (File.Exists(cand)) return cand;
            }
        }
        catch { }
        return null;
    }

    private static readonly Lock ProfileWriteLock=new();
    public static string ProfileState {get;private set;}="new";
    public static string LastSaveError {get;private set;}="";
    public static bool ReadOnly=>ProfileState is "backup" or "unreadable";
    private static string _recoveryStamp="";

    // Only persisted fields. Computed properties can depend on several of these being non-null.
    private static readonly System.Reflection.PropertyInfo[] ProfileReferences = typeof(PcProfile)
        .GetProperties().Where(p=>p.CanWrite && !p.PropertyType.IsValueType).ToArray();

    internal static bool ValidProfile(PcProfile? p)=>p!=null && ProfileReferences.All(field=>field.GetValue(p) switch
    {
        null => false,
        List<string> list => list.All(item=>item!=null),
        Dictionary<string,string> map => map.Values.All(item=>item!=null),
        _ => true
    });

    internal static (PcProfile? Content,string State,string Revision) LoadProfileFile(string path)
    {
        static (PcProfile? Profile,string Stamp) TryRead(string file)
        {
            string stamp="unreadable";
            try
            {
                string text=File.ReadAllText(file);
                stamp=AtomicJsonStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(text));
                var item=JsonSerializer.Deserialize<PcProfile>(text,JsonOpts);
                if(ValidProfile(item))return (item,stamp);
            }
            catch(FileNotFoundException){return (null,"new");}
            catch(DirectoryNotFoundException){return (null,"new");}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException){}
            return (null,stamp);
        }
        var original=TryRead(path);
        if(original.Profile!=null)return (original.Profile,"ready",original.Stamp);
        var backup=TryRead(path+".prev");
        if(backup.Profile!=null)return (backup.Profile,"backup",original.Stamp+"."+backup.Stamp);
        return (null,original.Stamp=="new" && backup.Stamp=="new"?"new":"unreadable",original.Stamp);
    }

    public static bool Save(PcProfile profile)
    {
        lock(ProfileWriteLock)
        {
            if(ReadOnly || !ValidProfile(profile))
            {
                LastSaveError="Profile cannot be saved. Check the original file and its .prev backup.";
                return false;
            }
            try
            {
                var old=LoadProfileFile(ProfilePath);
                if(old.State is "unreadable" or "backup" || ProfileState=="ready" && old.State=="new")
                {
                    ProfileState="unreadable";
                    LastSaveError="Profile missing or unreadable. Original files preserved. Reopen UCC to check for recovery.";
                    return false;
                }
                string text=JsonSerializer.Serialize(profile,JsonOpts);
                AtomicJsonStore.WriteText(ProfilePath,text);
                if(!string.Equals(File.ReadAllText(ProfilePath),text,StringComparison.Ordinal))throw new IOException();
                ProfileState="ready";
                LastSaveError="";
                Current=profile;
                return true;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
            {
                LastSaveError="Could not verify the saved profile. Check free space and write access. "+e.GetType().Name;
                return false;
            }
        }
    }

    // Publish a verified copy of .prev without ever rotating the failed primary onto .prev.
    internal static void RestoreProfileFile(string path,string revision)
    {
        string text=File.ReadAllText(path+".prev");
        if (!revision.EndsWith("."+AtomicJsonStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(text)),StringComparison.Ordinal) ||
            !ValidProfile(JsonSerializer.Deserialize<PcProfile>(text,JsonOpts)))
            throw new InvalidDataException();
        string id=Guid.NewGuid().ToString("N");
        string staged=path+".restore-"+id+".tmp";
        try
        {
            using (var stream=new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk:true);
            }
            var latest=LoadProfileFile(path);
            if (latest.State!="backup" || latest.Revision!=revision ||
                !string.Equals(File.ReadAllText(staged),text,StringComparison.Ordinal)) throw new InvalidDataException();
            if(File.Exists(path))File.Copy(path,path+".preserved-"+id,overwrite:false);
            File.Move(staged,path,overwrite:true);
            if(!string.Equals(File.ReadAllText(path),text,StringComparison.Ordinal))throw new IOException();
        }
        finally { if(File.Exists(staged))File.Delete(staged); }
    }

    public static object RestoreProfileBackup()
    {
        lock(ProfileWriteLock)
        {
            var current=LoadProfileFile(ProfilePath);
            if(ProfileState!="backup" || current.State!="backup" || current.Content==null || current.Revision!=_recoveryStamp)
                return new {ok=false,message="Profile or backup changed. Reopen UCC to review again."};
            try
            {
                RestoreProfileFile(ProfilePath,current.Revision);
                ProfileState="ready";
                LastSaveError="";
                return new {ok=true,message="Profile restored. Reopen UCC to refresh all services."};
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                return new {ok=false,message="Restore could not be verified. Check the files before retrying."};
            }
        }
    }

    public static bool IsPrivateLanIpv4(string? ip, bool excludeVirtualBoxHostOnly = true)
    {
        if (string.IsNullOrWhiteSpace(ip)) return false;
        if (excludeVirtualBoxHostOnly && ip.StartsWith("192.168.56.", StringComparison.Ordinal)) return false;
        return ip.StartsWith("192.168.", StringComparison.Ordinal)
            || ip.StartsWith("10.", StringComparison.Ordinal)
            || Regex.IsMatch(ip, @"^172\.(1[6-9]|2\d|3[0-1])\.");
    }

    public static bool IsBogusBroadcastIp(string? bcast)
    {
        if (string.IsNullOrWhiteSpace(bcast)) return true;
        string s = bcast.Trim();
        if (s.StartsWith("100.", StringComparison.Ordinal)
            || s.StartsWith("127.", StringComparison.Ordinal)
            || s.StartsWith("169.254.", StringComparison.Ordinal)
            || s.StartsWith("192.168.56.", StringComparison.Ordinal))
            return true;
        return false;
    }

    public static string DetectLanIp()
    {
        try
        {
            foreach (bool excludeVbox in new[] { true, false })
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                {
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = ua.Address.ToString();
                        if (IsPrivateLanIpv4(ip, excludeVbox))
                            return ip;
                    }
                }
            }
        }
        catch { }
        return "127.0.0.1";
    }

    public static string DetectBroadcastIp()
    {
        try
        {
            foreach (bool excludeVbox in new[] { true, false })
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
                {
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ipStr = ua.Address.ToString();
                        if (!IsPrivateLanIpv4(ipStr, excludeVbox)) continue;
                        var ipBytes = ua.Address.GetAddressBytes();
                        var maskBytes = ua.IPv4Mask?.GetAddressBytes();
                        if (ipBytes.Length == 4 && maskBytes is { Length: 4 })
                        {
                            if (maskBytes[0] == 255 && maskBytes[1] == 255 && maskBytes[2] == 255 && maskBytes[3] == 255)
                                continue;
                            byte[] bcast = new byte[4];
                            for (int i = 0; i < 4; i++) bcast[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                            string candidate = string.Join('.', bcast);
                            if (!string.Equals(candidate, ipStr, StringComparison.Ordinal))
                                return candidate;
                        }
                    }
                }
            }
        }
        catch { }
        return "255.255.255.255";
    }

    /// <summary>
    /// Picks the best default media/game root for a brand-new Friend PC:
    /// prefers the largest ready non-OS SSD/NVMe fixed drive with &gt;= 100 GB free space
    /// (automatically skipping mechanical HDDs detected via Win32 SeekPenalty).
    /// Falls back to userProfileDir on single-drive PCs/laptops.
    /// </summary>
    public static string PickBestMediaDriveRoot(
        IReadOnlyList<(string Root, long FreeBytes)> drives,
        string userProfileDir,
        string? sysDriveRoot = null,
        Func<string, bool>? isMechanicalDrive = null)
    {
        string osRoot = string.IsNullOrWhiteSpace(sysDriveRoot) ? UniversalPlatformResolver.SystemDriveRoot : sysDriveRoot;
        var isHdd = isMechanicalDrive ?? UniversalPlatformResolver.IsMechanicalHardDrive;
        const long minNonOsFree = 100L * 1024 * 1024 * 1024;
        var bestNonOs = drives
            .Where(d => !string.IsNullOrWhiteSpace(d.Root)
                        && !d.Root.TrimEnd('\\').Equals(osRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                        && !isHdd(d.Root)
                        && d.FreeBytes >= minNonOsFree)
            .OrderByDescending(d => d.FreeBytes)
            .FirstOrDefault();
        return !string.IsNullOrWhiteSpace(bestNonOs.Root) ? bestNonOs.Root : userProfileDir;
    }

    public static void EnsureDefaultMediaFoldersExist(PcProfile p)
    {
        foreach (var dir in new[]
        {
            p.PrimaryGameVault,
            p.PrimaryFilmDir,
            p.SeriesRoots.FirstOrDefault(),
            p.MusicLibraryDir,
            p.DownloadsDir
        })
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try { Directory.CreateDirectory(dir); } catch { }
        }
    }

    private static void FillMissingWithAutoDetect(PcProfile p, bool isolatedMode, bool shadowReadOnlyCatalog = false)
    {
        string user = p.UserProfileDir;
        string localAppData = UniversalPlatformResolver.LocalAppDataDir;
        string appData = UniversalPlatformResolver.RoamingAppDataDir;
        string docs = UniversalPlatformResolver.MyDocumentsDir;
        string sysRoot = UniversalPlatformResolver.SystemDriveRoot;

        if (shadowReadOnlyCatalog)
        {
            // Force ALL mutable write roots strictly inside the temporary snapshot directory while
            // preserving cloned read-only game/film/series library root paths for realistic preview rendering.
            p.SaveBackupRoot = Path.Combine(p.GameToolsDir, "SaveBackups");
            p.SystemStateDir = Path.Combine(p.GameToolsDir, "SystemState");
        }
        else if (string.IsNullOrWhiteSpace(p.SystemStateDir))
        {
            p.SystemStateDir = Path.Combine(p.GameToolsDir, "SystemState");
        }

        if (string.IsNullOrWhiteSpace(p.DownloadsDir))
            p.DownloadsDir = p.PortableUsbMode ? Path.Combine(p.GameToolsDir, "Downloads") : Path.Combine(user, "Downloads");
        if (string.IsNullOrWhiteSpace(p.MusicLibraryDir))
            p.MusicLibraryDir = (isolatedMode || p.PortableUsbMode)
                ? Path.Combine(p.GameToolsDir, "MusicLibrary")
                : Path.Combine(user, "Music", "UCC Library");

        if (isolatedMode)
        {
            if (string.IsNullOrWhiteSpace(p.SteamRoot))
                p.SteamRoot = Path.Combine(p.GameToolsDir, "Steam");
            if (string.IsNullOrWhiteSpace(p.PrimaryGameVault))
                p.PrimaryGameVault = Path.Combine(p.GameToolsDir, "Games");
            if (string.IsNullOrWhiteSpace(p.PrimaryFilmDir))
                p.PrimaryFilmDir = Path.Combine(p.GameToolsDir, "Movies");
            if (p.FilmRoots.Count == 0)
                p.FilmRoots.Add(p.PrimaryFilmDir);
            if (p.SeriesRoots.Count == 0)
                p.SeriesRoots.Add(Path.Combine(p.GameToolsDir, "TV Series"));
            if (string.IsNullOrWhiteSpace(p.SaveBackupRoot))
                p.SaveBackupRoot = Path.Combine(p.GameToolsDir, "SaveBackups");
            if (!shadowReadOnlyCatalog)
            {
                p.DeskDisplayLabel = "Primary Monitor";
                p.TvDisplayLabel = "2nd Display / TV";
                p.PeakNitsDesk4k = 400;
                EnsureDefaultMediaFoldersExist(p);
            }
        }

        if (!isolatedMode)
        {
            var readyDriveInfos = DriveInfo.GetDrives()
                .Where(d => d.IsReady && (d.DriveType == DriveType.Fixed || (p.PortableUsbMode && d.DriveType == DriveType.Removable)))
                .ToList();
            var readyDrives = readyDriveInfos.Select(d => d.RootDirectory.FullName).ToList();
            string bestMediaBase = p.PortableUsbMode
                ? p.GameToolsDir
                : PickBestMediaDriveRoot(
                    readyDriveInfos.Select(d => (d.RootDirectory.FullName, d.AvailableFreeSpace)).ToList(),
                    user);
            bool usingDataDrive = !bestMediaBase.Equals(user, StringComparison.OrdinalIgnoreCase);

            // Equalizer APO capability auto-detection (persisted explicitly into pc-profile.json once)
            string apoCfg = UniversalPlatformResolver.ResolveEqualizerApoConfigDir();
            if (File.Exists(Path.Combine(apoCfg, "mmx330pro-active.txt"))
                && (string.IsNullOrWhiteSpace(p.ActiveHeadphoneEqFile) || p.ActiveHeadphoneEqFile == "ucc-headphone-eq.txt"))
            {
                p.ActiveHeadphoneEqFile = "mmx330pro-active.txt";
            }
            if (File.Exists(Path.Combine(apoCfg, "mmx330pro-mic.txt"))
                && (string.IsNullOrWhiteSpace(p.ActiveMicEqFile) || p.ActiveMicEqFile == "ucc-mic-dsp.txt"))
            {
                p.ActiveMicEqFile = "mmx330pro-mic.txt";
            }

            // Game vaults
            if (string.IsNullOrWhiteSpace(p.PrimaryGameVault))
            {
                if (p.PortableUsbMode && Directory.Exists(Path.Combine(p.GameToolsDir, "Games")))
                {
                    p.PrimaryGameVault = Path.Combine(p.GameToolsDir, "Games");
                }
                else
                {
                    foreach (var name in new[] { "Spiele", "Games" })
                    {
                        var found = readyDrives
                            .Where(dr => !dr.Equals(sysRoot, StringComparison.OrdinalIgnoreCase) && !UniversalPlatformResolver.IsMechanicalHardDrive(dr))
                            .Select(dr => Path.Combine(dr, name))
                            .FirstOrDefault(Directory.Exists);
                        if (found != null) { p.PrimaryGameVault = found; break; }
                    }
                    if (string.IsNullOrWhiteSpace(p.PrimaryGameVault))
                        p.PrimaryGameVault = Path.Combine(bestMediaBase, "Games");
                }
            }
            if (p.ExtraGameVaults.Count == 0 && (!p.PortableUsbMode || p.PortableDualLibraryMerge))
            {
                foreach (var dr in readyDrives)
                {
                    if (p.DisableArchiveHddWake && UniversalPlatformResolver.IsMechanicalHardDrive(dr)) continue;
                    foreach (var name in new[] { "Spiele", "Games", @"SteamLibrary\steamapps\common" })
                    {
                        string cand = Path.Combine(dr, name);
                        if (Directory.Exists(cand) && !cand.Equals(p.PrimaryGameVault, StringComparison.OrdinalIgnoreCase) &&
                            !p.ExtraGameVaults.Contains(cand, StringComparer.OrdinalIgnoreCase))
                            p.ExtraGameVaults.Add(cand);
                    }
                    if (!dr.Equals(sysRoot, StringComparison.OrdinalIgnoreCase)
                        && !UniversalPlatformResolver.IsMechanicalHardDrive(dr)
                        && !p.ExtraGameVaults.Contains(dr, StringComparer.OrdinalIgnoreCase))
                        p.ExtraGameVaults.Add(dr);
                }
            }

            // SaveBackupRoot: prefer an existing SaveBackups folder on a secondary non-OS SSD (2-drive hardware redundancy!),
            // or create on secondary SSD if dual-SSD rig, otherwise <GameToolsDir>\SaveBackups.
            if (string.IsNullOrWhiteSpace(p.SaveBackupRoot))
            {
                if (p.PortableUsbMode)
                {
                    p.SaveBackupRoot = Path.Combine(p.GameToolsDir, "SaveBackups");
                }
                else
                {
                    string gameVaultRoot = Path.GetPathRoot(p.PrimaryGameVault) ?? "";
                    var nonHddDrives = readyDrives
                        .Where(dr => !UniversalPlatformResolver.IsMechanicalHardDrive(dr))
                        .ToList();

                    string? existingVault = nonHddDrives
                        .Select(dr => Path.Combine(dr, "SaveBackups"))
                        .FirstOrDefault(Directory.Exists);

                    if (!string.IsNullOrWhiteSpace(existingVault))
                    {
                        p.SaveBackupRoot = existingVault;
                    }
                    else
                    {
                        var secondarySsd = readyDriveInfos
                            .Where(d => !d.RootDirectory.FullName.Equals(sysRoot, StringComparison.OrdinalIgnoreCase)
                                     && !d.RootDirectory.FullName.Equals(gameVaultRoot, StringComparison.OrdinalIgnoreCase)
                                     && !UniversalPlatformResolver.IsMechanicalHardDrive(d.RootDirectory.FullName)
                                     && d.AvailableFreeSpace >= 25L * 1024 * 1024 * 1024)
                            .OrderByDescending(d => d.AvailableFreeSpace)
                            .FirstOrDefault();

                        p.SaveBackupRoot = secondarySsd != null
                            ? Path.Combine(secondarySsd.RootDirectory.FullName, "SaveBackups")
                            : Path.Combine(p.GameToolsDir, "SaveBackups");
                    }
                }
            }

            // Emulator roots & NucleusCoop auto-discovery
            if (p.EmulatorRoots.Count == 0)
            {
                foreach (var dr in readyDrives.Where(d => !UniversalPlatformResolver.IsMechanicalHardDrive(d)))
                {
                    foreach (var sub in new[] { "Emulators", @"Spiele\Emulators", @"Games\Emulators" })
                    {
                        string cand = Path.Combine(dr, sub);
                        if (Directory.Exists(cand) && !p.EmulatorRoots.Contains(cand, StringComparer.OrdinalIgnoreCase))
                            p.EmulatorRoots.Add(cand);
                    }
                }
                string portEmu = Path.Combine(p.GameToolsDir, "Emulators");
                if (Directory.Exists(portEmu) && !p.EmulatorRoots.Contains(portEmu, StringComparer.OrdinalIgnoreCase))
                    p.EmulatorRoots.Add(portEmu);
            }

            if (string.IsNullOrWhiteSpace(p.NucleusCoopDir))
            {
                foreach (var vault in p.AllGameVaults())
                {
                    if (UniversalPlatformResolver.ShouldSkipSleepingStorage(vault, p)) continue;
                    string cand = Path.Combine(vault, "NucleusCoop");
                    if (Directory.Exists(cand)) { p.NucleusCoopDir = cand; break; }
                }
                if (string.IsNullOrWhiteSpace(p.NucleusCoopDir))
                {
                    string portNuc = Path.Combine(p.GameToolsDir, @"tools\NucleusCoop");
                    if (Directory.Exists(portNuc)) p.NucleusCoopDir = portNuc;
                }
            }

            // Film & TV roots (skip waking mechanical HDDs when DisableArchiveHddWake is active)
            if (p.FilmRoots.Count == 0)
            {
                foreach (var dr in readyDrives)
                {
                    if (p.DisableArchiveHddWake && UniversalPlatformResolver.IsMechanicalHardDrive(dr)) continue;
                    foreach (var name in new[] { "films", "Movies", "Films" })
                    {
                        string cand = Path.Combine(dr, name);
                        if (Directory.Exists(cand) && !p.FilmRoots.Contains(cand, StringComparer.OrdinalIgnoreCase))
                            p.FilmRoots.Add(cand);
                    }
                }
                string defaultMovies = usingDataDrive ? Path.Combine(bestMediaBase, "Movies") : Path.Combine(user, "Videos", "Movies");
                if (p.FilmRoots.Count == 0) p.FilmRoots.Add(defaultMovies);
            }
            if (string.IsNullOrWhiteSpace(p.PrimaryFilmDir))
                p.PrimaryFilmDir = p.FilmRoots.FirstOrDefault() ?? (usingDataDrive ? Path.Combine(bestMediaBase, "Movies") : Path.Combine(user, "Videos", "Movies"));

            if (string.IsNullOrWhiteSpace(p.ArchiveFilmRoot))
            {
                var hddRoot = readyDrives.FirstOrDefault(d=>!p.MovieDriveRoots.Any(r=>string.Equals(Path.GetPathRoot(r),Path.GetPathRoot(d),StringComparison.OrdinalIgnoreCase))
                    && UniversalPlatformResolver.IsMechanicalHardDrive(d));
                if (hddRoot != null) p.ArchiveFilmRoot = Path.Combine(hddRoot, "films");
            }

            if (p.SeriesRoots.Count == 0)
            {
                foreach (var dr in readyDrives)
                {
                    if (p.DisableArchiveHddWake && UniversalPlatformResolver.IsMechanicalHardDrive(dr)) continue;
                    foreach (var name in new[] { "Series", "TV Series", "TV", "TV Shows" })
                    {
                        string cand = Path.Combine(dr, name);
                        if (Directory.Exists(cand) && !p.SeriesRoots.Contains(cand, StringComparer.OrdinalIgnoreCase))
                            p.SeriesRoots.Add(cand);
                    }
                }
                if (p.SeriesRoots.Count == 0)
                {
                    string defaultSeries = usingDataDrive ? Path.Combine(bestMediaBase, "TV Series") : Path.Combine(user, "Videos", "TV Series");
                    p.SeriesRoots.Add(defaultSeries);
                }
                foreach (var fr in p.FilmRoots)
                    if (!p.SeriesRoots.Contains(fr, StringComparer.OrdinalIgnoreCase))
                        p.SeriesRoots.Add(fr);
            }

            // Steam discovery
            if (string.IsNullOrWhiteSpace(p.SteamRoot))
                p.SteamRoot = UniversalPlatformResolver.ResolveSteamRoot();
            if (string.IsNullOrWhiteSpace(p.ActiveSteamUserId))
                p.ActiveSteamUserId = DetectSteamUserId(p.SteamRoot);
            if (!p.PortableUsbMode || p.PortableDualLibraryMerge)
            {
                string steamCommon = Path.Combine(p.SteamRoot, @"steamapps\common");
                if (Directory.Exists(steamCommon) && !p.ExtraGameVaults.Contains(steamCommon, StringComparer.OrdinalIgnoreCase))
                    p.ExtraGameVaults.Insert(0, steamCommon);
            }

            // Auto-label real connected display name on fresh PCs instead of assuming 32" 4K OLED
            string lgCfgPath = UniversalPlatformResolver.ResolveLgTvCompanionConfigPath();
            if (p.DeskDisplayLabel == "32\" 4K OLED" && !p.HasDedicatedOwnerHeadsetEq)
            {
                try
                {
                    var disp = NativeDisplaySwitchHelper.GetActiveDisplayInfo();
                    var mons = disp.ActiveNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (mons.Length >= 1 && !mons[0].Contains("XG32", StringComparison.OrdinalIgnoreCase))
                    {
                        p.DeskDisplayLabel = mons[0];
                        int? liveDxgiPeak = SystemControlPlaneService.TryGetLiveDxgiPrimaryPeakNits();
                        p.PeakNitsDesk4k = ResolveRecommendedDeskPeakNits(mons[0], liveDxgiPeak, p.PeakNitsDesk4k);
                    }
                    if (mons.Length >= 2)
                        p.TvDisplayLabel = mons[1];
                    else if (!File.Exists(lgCfgPath))
                        p.TvDisplayLabel = "2nd Display / TV";
                }
                catch { }
            }

            // Vortex nexus username
            if (string.IsNullOrWhiteSpace(p.DefaultNexusUser))
            {
                try
                {
                    string vState = Path.Combine(appData, "Vortex", "state.json");
                    if (File.Exists(vState))
                    {
                        var node = JsonNode.Parse(File.ReadAllText(vState));
                        p.DefaultNexusUser = node?["persistent"]?["nexus"]?["userInfo"]?["name"]?.GetValue<string>() ?? "";
                    }
                }
                catch { }
            }

            // LG TV Companion config
            if (string.IsNullOrWhiteSpace(p.LgTvIp) || string.IsNullOrWhiteSpace(p.LgTvMac))
            {
                if (File.Exists(lgCfgPath))
                {
                    try
                    {
                        var d1 = JsonNode.Parse(File.ReadAllText(lgCfgPath))?["Device1"];
                        if (string.IsNullOrWhiteSpace(p.LgTvIp)) p.LgTvIp = d1?["IP"]?.GetValue<string>() ?? "";
                        if (string.IsNullOrWhiteSpace(p.LgTvMac)) p.LgTvMac = d1?["MAC"]?[0]?.GetValue<string>() ?? "";
                        if (string.IsNullOrWhiteSpace(p.LgTvName)) p.LgTvName = d1?["Name"]?.GetValue<string>() ?? "";
                    }
                    catch { }
                }
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(p.PrimaryGameVault)) p.PrimaryGameVault = Path.Combine(p.GameToolsDir, "MockGames");
            if (string.IsNullOrWhiteSpace(p.PrimaryFilmDir)) p.PrimaryFilmDir = Path.Combine(p.GameToolsDir, "MockFilms");
            if (string.IsNullOrWhiteSpace(p.SteamRoot)) p.SteamRoot = Path.Combine(p.GameToolsDir, "MockSteam");
            if (p.SeriesRoots.Count == 0) p.SeriesRoots.Add(Path.Combine(p.GameToolsDir, "MockSeries"));
        }

        // Central 5-layer tool discovery
        if (string.IsNullOrWhiteSpace(p.DwcExe))
            p.DwcExe = Path.Combine(p.GameToolsDir, @"dwc\win-x64\dwc.exe");
        if (string.IsNullOrWhiteSpace(p.YtDlpExe))
            p.YtDlpExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("yt-dlp")) ?? Path.Combine(p.GameToolsDir, @"tools\yt-dlp\yt-dlp.exe");
        if (string.IsNullOrWhiteSpace(p.LgTvCliExe))
            p.LgTvCliExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("lgtvcli")) ?? Path.Combine(UniversalPlatformResolver.ProgramFilesDir, @"LGTV Companion\LGTVcli.exe");
        if (string.IsNullOrWhiteSpace(p.MpvExe))
            p.MpvExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("mpv")) ?? Path.Combine(UniversalPlatformResolver.ProgramFilesDir, @"MPV Player\mpv.exe");
        if (string.IsNullOrWhiteSpace(p.VlcExe))
            p.VlcExe = NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("vlc")) ?? Path.Combine(UniversalPlatformResolver.ProgramFilesDir, @"VideoLAN\VLC\vlc.exe");
        if (string.IsNullOrWhiteSpace(p.FfmpegExe))
            p.FfmpegExe = UniversalPlatformResolver.ResolveToolExe("ffmpeg");
        if (string.IsNullOrWhiteSpace(p.FfprobeExe))
            p.FfprobeExe = UniversalPlatformResolver.ResolveToolExe("ffprobe");
        if (string.IsNullOrWhiteSpace(p.HydraExe))
            p.HydraExe = FirstExisting(
                Path.Combine(localAppData, @"Programs\Hydra Neo\Hydra Neo.exe"),
                Path.Combine(localAppData, @"Programs\Hydra\Hydra.exe"),
                Path.Combine(localAppData, @"Programs\hydralauncher\Hydra.exe"),
                UniversalPlatformResolver.FindViaPackageManagersAndPath("Hydra.exe", "HydraLauncher.Hydra*")) ?? Path.Combine(localAppData, @"Programs\Hydra Neo\Hydra Neo.exe");
        if (string.IsNullOrWhiteSpace(p.HydraSevenZipExe))
            p.HydraSevenZipExe = FirstExisting(
                Path.Combine(Path.GetDirectoryName(p.HydraExe) ?? "", "7z.exe"),
                NullIfEmpty(UniversalPlatformResolver.ResolveToolExe("7z"))) ?? Path.Combine(UniversalPlatformResolver.ProgramFilesDir, @"7-Zip\7z.exe");
        if (string.IsNullOrWhiteSpace(p.SpecialKOsdPath))
            p.SpecialKOsdPath = Path.Combine(docs, @"My Mods\SpecialK\Global\osd.ini");
        if (string.IsNullOrWhiteSpace(p.LocalAiLauncherCmd))
        {
            string portCmd = Path.Combine(p.GameToolsDir, @"LocalAI\llama-vulkan\Start-Llama-Vulkan-WebUI.cmd");
            p.LocalAiLauncherCmd = File.Exists(portCmd)
                ? portCmd
                : Path.Combine(docs, @"LocalAI\llama-vulkan\Start-Llama-Vulkan-WebUI.cmd");
        }
        if (IsBogusBroadcastIp(p.BroadcastIp) || p.BroadcastIp == "255.255.255.255")
            p.BroadcastIp = DetectBroadcastIp();
    }

    private static string DetectSteamUserId(string steamRoot)
    {
        try
        {
            string vdf = Path.Combine(steamRoot, @"config\loginusers.vdf");
            if (File.Exists(vdf))
            {
                string raw = File.ReadAllText(vdf);
                var matches = Regex.Matches(raw, "\"(\\d{17})\"\\s*\\{([^}]*)\\}");
                foreach (Match m in matches)
                {
                    if (m.Groups[2].Value.Contains("\"MostRecent\"\t\t\"1\"", StringComparison.OrdinalIgnoreCase) ||
                        Regex.IsMatch(m.Groups[2].Value, "\"MostRecent\"\\s+\"1\""))
                    {
                        if (ulong.TryParse(m.Groups[1].Value, out ulong s64) && s64 > 76561197960265728UL)
                            return (s64 - 76561197960265728UL).ToString();
                    }
                }
            }
            string ud = Path.Combine(steamRoot, "userdata");
            if (Directory.Exists(ud))
            {
                var first = Directory.GetDirectories(ud)
                    .Select(Path.GetFileName)
                    .FirstOrDefault(n => !string.IsNullOrEmpty(n) && n.All(char.IsDigit) && n != "0");
                if (!string.IsNullOrEmpty(first)) return first;
            }
        }
        catch { }
        return "";
    }

    public static int ResolveRecommendedDeskPeakNits(string monitorName, int? liveDxgiPeakNits, int currentFallback)
    {
        if (liveDxgiPeakNits is >= 400 and <= 4000)
            return liveDxgiPeakNits.Value;
        if (!string.IsNullOrWhiteSpace(monitorName)
            && !monitorName.Contains("OLED", StringComparison.OrdinalIgnoreCase)
            && currentFallback == 1200)
            return 400;
        return currentFallback;
    }

    private static string? FirstExisting(params string?[] candidates) =>
        candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c));

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
}
