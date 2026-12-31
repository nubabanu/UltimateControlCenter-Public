using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace UltimateControlCenter.Services;

public sealed record DriveHardwareSnapshot(
    string DriveRoot,
    string VolumeGuid,
    string VolumeLabel,
    string DriveFormat,
    string DriveType,
    bool IsMechanicalHdd,
    bool IsSleepingProtected,
    long TotalBytes,
    long FreeBytes,
    double? TemperatureCelsius,
    double? MaxTemperatureCelsius,
    bool ThermalWarning
)
{
    public bool SleepProtected => IsSleepingProtected;
    public double TotalGb => Math.Round(TotalBytes / (1024.0 * 1024.0 * 1024.0), 1);
    public double FreeGb => Math.Round(FreeBytes / (1024.0 * 1024.0 * 1024.0), 1);
}

public sealed record VolumeRemapRecord(
    string VolumeGuid,
    string OldDriveRoot,
    string NewDriveRoot,
    int RemappedFieldsCount,
    DateTime HealedUtc
);

public sealed record WholePcHardwareBlueprint(
    string CpuName,
    string GpuName,
    string GpuVendor,
    int TotalRamGb,
    int PhysicalCores,
    int LogicalThreads,
    bool HasBattery,
    bool OnBattery,
    bool IsDualCcdAsymmetricX3D,
    bool IsModernCppcOrSpeedShift,
    bool IsOwner6950XtSilicon,
    string TargetPowerPlan,
    bool UnparkAllCores,
    int MinProcessorStatePct,
    bool KeepGameBarPresenceWriter,
    bool RecommendedHagsEnabled,
    bool AutoEnableHagsInAdmin,
    bool DisableAmdUlps,
    int RecommendedPagefileInitialMb,
    int RecommendedPagefileMaxMb,
    string CpuStrategySummary,
    string GpuStrategySummary,
    string MemoryAndStorageStrategySummary
);

/// <summary>
/// Wave 7 Universal Platform Resolver:
/// 1. Zero-Admin Win32 SeekPenalty mechanical HDD vs NVMe/SSD detector (0 ms spin-up, replaces all hardcoded "Z:" checks).
/// 2. Physical Volume GUID tracker &lt;50 ms automatic drive-letter change healer + zero-admin NVMe thermal probe.
/// 3. Central 5-Layer Tool &amp; Launcher Resolver (PcProfile -&gt; Vendor/AppPaths/Uninstall Registry -&gt; GameTools\tools -&gt; WinGet/Scoop/Choco/PATH -&gt; SpecialFolder fallbacks).
/// 4. Dynamic OS SpecialFolder + PcProfile Vault Safety Shield (zero hardcoded drive letters).
/// 5. NTFS 64-bit FileId + 12 KB Head/Mid/Tail XxHash64 fast content fingerprinter &amp; .lnk shortcut repairer.
/// </summary>
public static class UniversalPlatformResolver
{
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_DELETE = 0x00000004;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const int PropertyStandardQuery = 0;
    private const int StorageDeviceSeekPenaltyProperty = 7;
    private const int StorageAdapterTemperatureProperty = 10;
    private const int StorageDeviceTemperatureProperty = 11;

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public int PropertyId;
        public int QueryType;
        public int AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_SEEK_PENALTY_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        [MarshalAs(UnmanagedType.U1)]
        public bool IncursSeekPenalty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_TEMPERATURE_INFO
    {
        public ushort Index;
        public short Temperature;
        public short OverThreshold;
        public short UnderThreshold;
        [MarshalAs(UnmanagedType.U1)]
        public bool OverThresholdChangable;
        [MarshalAs(UnmanagedType.U1)]
        public bool UnderThresholdChangable;
        [MarshalAs(UnmanagedType.U1)]
        public bool EventGenerated;
        public byte Reserved0;
        public uint Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_TEMPERATURE_DATA_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        public short CriticalTemperature;
        public short WarningTemperature;
        public ushort InfoCount;
        public byte Reserved0;
        public byte Reserved1;
        public uint Reserved2;
        public uint Reserved3;
        public STORAGE_TEMPERATURE_INFO FirstInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref STORAGE_PROPERTY_QUERY lpInBuffer,
        uint nInBufferSize,
        ref DEVICE_SEEK_PENALTY_DESCRIPTOR lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        ref STORAGE_PROPERTY_QUERY lpInBuffer,
        uint nInBufferSize,
        ref STORAGE_TEMPERATURE_DATA_DESCRIPTOR lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint,
        StringBuilder lpszVolumeName,
        uint cchBufferLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out BY_HANDLE_FILE_INFORMATION lpFileInformation);

    private static readonly ConcurrentDictionary<string, (bool IsHdd, DateTime CachedUtc)> SeekPenaltyCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (string Path, DateTime CachedUtc)> ToolCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<VolumeRemapRecord> RecentVolumeRemaps = new();

    public static IReadOnlyList<VolumeRemapRecord> GetRecentVolumeRemaps() => RecentVolumeRemaps.ToArray();

    // =========================================================================
    // 1. OS SPECIAL FOLDERS (ZERO HARDCODED DRIVE LETTERS)
    // =========================================================================

    public static string WindowsDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static string System32Dir => Environment.GetFolderPath(Environment.SpecialFolder.System);
    public static string SystemDriveRoot => Path.GetPathRoot(WindowsDir) ?? ("C" + Path.VolumeSeparatorChar + Path.DirectorySeparatorChar);
    public static string ProgramFilesDir => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static string ProgramFilesX86Dir => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    public static string ProgramDataDir => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static string PublicDocumentsDir => Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments);
    public static string UserProfileDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string LocalAppDataDir => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string RoamingAppDataDir => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string MyDocumentsDir => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static string UsersParentDir => Path.GetDirectoryName(UserProfileDir.TrimEnd('\\', '/')) ?? Path.Combine(SystemDriveRoot, "Users");

    public static string SystemPowerShellExe
    {
        get
        {
            string sysPs = Path.Combine(System32Dir, @"WindowsPowerShell\v1.0\powershell.exe");
            return File.Exists(sysPs) ? sysPs : "powershell.exe";
        }
    }

    // =========================================================================
    // 2. ZERO-ADMIN HARDWARE SEEK-PENALTY HDD DETECTOR & SLEEP SHIELD
    // =========================================================================

    public static string NormalizeDriveLetter(string? pathOrDrive)
    {
        if (string.IsNullOrWhiteSpace(pathOrDrive)) return "";
        string trimmed = ExpandPortableTokens(pathOrDrive.Trim().Trim('"'));
        if (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
            return char.ToUpperInvariant(trimmed[0]) + ":";
        return "";
    }

    /// <summary>
    /// Queries Win32 IOCTL_STORAGE_QUERY_PROPERTY (StorageDeviceSeekPenaltyProperty) with dwDesiredAccess = 0.
    /// Requires ZERO Admin UAC and does NOT spin up sleeping mechanical hard drives.
    /// </summary>
    public static bool IsMechanicalHardDrive(string? pathOrDrive)
    {
        string dl = NormalizeDriveLetter(pathOrDrive);
        if (string.IsNullOrEmpty(dl)) return false;

        if (SeekPenaltyCache.TryGetValue(dl, out var cached) && (DateTime.UtcNow - cached.CachedUtc).TotalMinutes < 30)
            return cached.IsHdd;

        bool isHdd = false;
        try
        {
            using var handle = CreateFileW(
                @"\\.\" + dl,
                0, // Zero access mask: queries storage controller metadata without UAC or disk platter spin-up!
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (!handle.IsInvalid)
            {
                var query = new STORAGE_PROPERTY_QUERY
                {
                    PropertyId = StorageDeviceSeekPenaltyProperty,
                    QueryType = PropertyStandardQuery
                };
                var desc = new DEVICE_SEEK_PENALTY_DESCRIPTOR();
                if (DeviceIoControl(
                    handle,
                    IOCTL_STORAGE_QUERY_PROPERTY,
                    ref query,
                    (uint)Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                    ref desc,
                    (uint)Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(),
                    out _,
                    IntPtr.Zero))
                {
                    isHdd = desc.IncursSeekPenalty;
                }
            }
        }
        catch { }

        SeekPenaltyCache[dl] = (isHdd, DateTime.UtcNow);
        return isHdd;
    }

    /// <summary>
    /// Replaces all legacy hardcoded `StartsWith("Z:")` checks across the entire codebase.
    /// Honors:
    ///   1. PcProfile.ManualWakeAllowedDrives (explicit user opt-in to wake an HDD)
    ///   2. PcProfile.ManualSleepingPaths &amp; PcProfile.ArchiveFilmRoot (when DisableArchiveHddWake is true)
    ///   3. Automatic hardware Win32 SeekPenalty mechanical HDD detection (when DisableArchiveHddWake is true)
    /// </summary>
    public static bool ShouldSkipSleepingStorage(string? path, PcProfile? profileOverride = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = profileOverride ?? PcProfileManager.Current;
        string expanded = ExpandPortableTokens(path);
        string dl = NormalizeDriveLetter(expanded);

        if (!string.IsNullOrEmpty(dl) && p.ManualWakeAllowedDrives.Any(x => NormalizeDriveLetter(x).Equals(dl, StringComparison.OrdinalIgnoreCase)))
            return false;

        foreach (var manualSleep in p.ManualSleepingPaths)
        {
            if (string.IsNullOrWhiteSpace(manualSleep)) continue;
            string ms = ExpandPortableTokens(manualSleep).TrimEnd('\\', '/');
            if (expanded.StartsWith(ms, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!p.DisableArchiveHddWake) return false;

        if (!string.IsNullOrWhiteSpace(p.ArchiveFilmRoot))
        {
            string archRoot = ExpandPortableTokens(p.ArchiveFilmRoot).TrimEnd('\\', '/');
            if (archRoot.Length >= 2 && expanded.StartsWith(archRoot, StringComparison.OrdinalIgnoreCase))
                return true;
            string archDrive = NormalizeDriveLetter(archRoot);
            if (!string.IsNullOrEmpty(archDrive) && archDrive.Equals(dl, StringComparison.OrdinalIgnoreCase) && IsMechanicalHardDrive(archDrive))
                return true;
        }

        return !string.IsNullOrEmpty(dl) && IsMechanicalHardDrive(dl);
    }

    // =========================================================================
    // 3. PHYSICAL VOLUME GUID REMAPPER & ZERO-ADMIN NVME THERMAL PROBE
    // =========================================================================

    public static string GetVolumeGuidForDriveRoot(string driveRoot)
    {
        string dl = NormalizeDriveLetter(driveRoot);
        if (string.IsNullOrEmpty(dl)) return "";
        try
        {
            var sb = new StringBuilder(64);
            if (GetVolumeNameForVolumeMountPointW(dl + "\\", sb, (uint)sb.Capacity))
                return sb.ToString().Trim();
        }
        catch { }
        return "";
    }

    public static (double? TempC, double? WarningC) ProbeDriveTemperatureZeroAdmin(string driveRoot, bool skipIfMechanical = true)
    {
        string dl = NormalizeDriveLetter(driveRoot);
        if (string.IsNullOrEmpty(dl)) return (null, null);
        if (skipIfMechanical && IsMechanicalHardDrive(dl)) return (null, null);

        try
        {
            using var handle = CreateFileW(
                @"\\.\" + dl,
                0,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid) return (null, null);

            foreach (int propId in new[] { StorageDeviceTemperatureProperty, StorageAdapterTemperatureProperty })
            {
                var query = new STORAGE_PROPERTY_QUERY
                {
                    PropertyId = propId,
                    QueryType = PropertyStandardQuery
                };
                var desc = new STORAGE_TEMPERATURE_DATA_DESCRIPTOR();
                if (DeviceIoControl(
                    handle,
                    IOCTL_STORAGE_QUERY_PROPERTY,
                    ref query,
                    (uint)Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                    ref desc,
                    (uint)Marshal.SizeOf<STORAGE_TEMPERATURE_DATA_DESCRIPTOR>(),
                    out _,
                    IntPtr.Zero) && desc.InfoCount > 0)
                {
                    short t = desc.FirstInfo.Temperature;
                    if (t > -20 && t < 150)
                    {
                        double? warn = desc.WarningTemperature > 0 && desc.WarningTemperature < 150
                            ? desc.WarningTemperature
                            : 70.0;
                        return (t, warn);
                    }
                }
            }
        }
        catch { }
        return (null, null);
    }

    public static List<DriveHardwareSnapshot> GetAllDriveHardwareSnapshots(PcProfile? profileOverride = null)
    {
        var p = profileOverride ?? PcProfileManager.Current;
        var list = new List<DriveHardwareSnapshot>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                string root = d.RootDirectory.FullName;
                bool isHdd = d.DriveType == DriveType.Fixed && IsMechanicalHardDrive(root);
                bool sleepProtected = ShouldSkipSleepingStorage(root, p);
                string volGuid = GetVolumeGuidForDriveRoot(root);
                var (tempC, warnC) = ProbeDriveTemperatureZeroAdmin(root, skipIfMechanical: sleepProtected);

                long total = 0, free = 0;
                string label = "", fmt = "";
                // Avoid calling VolumeLabel/AvailableFreeSpace on sleeping protected HDDs if it might wake platters unnecessarily,
                // though Windows caches volume space metadata in VPB for mounted NTFS drives.
                if (d.IsReady && !sleepProtected)
                {
                    try { total = d.TotalSize; free = d.AvailableFreeSpace; label = d.VolumeLabel; fmt = d.DriveFormat; } catch { }
                }
                else if (d.IsReady)
                {
                    try { total = d.TotalSize; free = d.AvailableFreeSpace; fmt = d.DriveFormat; } catch { }
                }

                bool thermalWarn = tempC.HasValue && tempC.Value >= (warnC ?? 70.0);
                list.Add(new DriveHardwareSnapshot(
                    root,
                    volGuid,
                    label,
                    fmt,
                    isHdd ? "Mechanical HDD" : (d.DriveType == DriveType.Fixed ? "SSD / NVMe" : d.DriveType.ToString()),
                    isHdd,
                    sleepProtected,
                    total,
                    free,
                    tempC,
                    warnC,
                    thermalWarn));
            }
            catch { }
        }
        return list;
    }

    /// <summary>
    /// Detects if any physical volume GUID moved to a different drive letter (e.g. external NVMe E:\ -&gt; G:\)
    /// and heals all PcProfile paths automatically in &lt;50 ms.
    /// </summary>
    public static List<VolumeRemapRecord> SyncAndHealVolumeGuids(PcProfile p, bool isolatedMode = false)
    {
        var remaps = new List<VolumeRemapRecord>();
        if (isolatedMode) return remaps;

        var liveGuidToRoot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in DriveInfo.GetDrives().Where(x => x.DriveType is DriveType.Fixed or DriveType.Removable))
        {
            string root = d.RootDirectory.FullName;
            string guid = GetVolumeGuidForDriveRoot(root);
            if (!string.IsNullOrWhiteSpace(guid))
                liveGuidToRoot[guid] = root;
        }

        foreach (var (guid, oldRootRaw) in p.KnownVolumeGuids.ToList())
        {
            if (string.IsNullOrWhiteSpace(guid) || string.IsNullOrWhiteSpace(oldRootRaw)) continue;
            if (!liveGuidToRoot.TryGetValue(guid, out string? currentRoot)) continue;

            string oldRoot = oldRootRaw.TrimEnd('\\', '/') + "\\";
            string newRoot = currentRoot.TrimEnd('\\', '/') + "\\";
            if (string.Equals(oldRoot, newRoot, StringComparison.OrdinalIgnoreCase)) continue;
            // Never remap the active OS boot drive
            if (string.Equals(oldRoot, SystemDriveRoot, StringComparison.OrdinalIgnoreCase)) continue;
            // Only remap if oldRoot is genuinely no longer mounted (or mounted to a DIFFERENT VolumeGuid)
            bool oldStillSameGuid = liveGuidToRoot.Any(kv =>
                kv.Value.TrimEnd('\\', '/').Equals(oldRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                && kv.Key.Equals(guid, StringComparison.OrdinalIgnoreCase));
            if (oldStillSameGuid) continue;

            int changed = RewriteDrivePrefixAcrossProfile(p, oldRoot, newRoot);
            if (changed > 0)
            {
                var rec = new VolumeRemapRecord(guid, oldRoot, newRoot, changed, DateTime.UtcNow);
                remaps.Add(rec);
                RecentVolumeRemaps.Enqueue(rec);
                while (RecentVolumeRemaps.Count > 32) RecentVolumeRemaps.TryDequeue(out _);
            }
        }

        foreach (var (guid, root) in liveGuidToRoot)
            p.KnownVolumeGuids[guid] = root;

        return remaps;
    }

    public static int RewriteDrivePrefixAcrossProfile(PcProfile p, string oldPrefix, string newPrefix)
    {
        int count = 0;
        string Rewrite(string val)
        {
            if (!string.IsNullOrWhiteSpace(val) && val.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
            {
                count++;
                return newPrefix + val[oldPrefix.Length..];
            }
            return val;
        }
        void RewriteList(List<string> list)
        {
            for (int i = 0; i < list.Count; i++)
                list[i] = Rewrite(list[i]);
        }

        p.PrimaryGameVault = Rewrite(p.PrimaryGameVault);
        RewriteList(p.ExtraGameVaults);
        p.PrimaryFilmDir = Rewrite(p.PrimaryFilmDir);
        RewriteList(p.FilmRoots);
        RewriteList(p.ExtraFilmVaults);
        p.ArchiveFilmRoot = Rewrite(p.ArchiveFilmRoot);
        RewriteList(p.SeriesRoots);
        p.MusicLibraryDir = Rewrite(p.MusicLibraryDir);
        p.DownloadsDir = Rewrite(p.DownloadsDir);
        p.SaveBackupRoot = Rewrite(p.SaveBackupRoot);
        p.SystemStateDir = Rewrite(p.SystemStateDir);
        p.NucleusCoopDir = Rewrite(p.NucleusCoopDir);
        RewriteList(p.EmulatorRoots);
        RewriteList(p.ExtraAiModelDirs);
        RewriteList(p.ProtectedPaths);
        p.DwcExe = Rewrite(p.DwcExe);
        p.YtDlpExe = Rewrite(p.YtDlpExe);
        p.LocalAiLauncherCmd = Rewrite(p.LocalAiLauncherCmd);
        return count;
    }

    // =========================================================================
    // 4. PORTABLE TOKEN EXPANSION & CONTRACTION ({GameToolsDir}, {AppDrive}, ...)
    // =========================================================================

    public static string ExpandPortableTokens(string? raw, PcProfile? profileOverride = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim();
        if (!s.Contains('{') && !s.Contains('%')) return s;

        var p = profileOverride ?? PcProfileManager.Current;
        string gt = !string.IsNullOrWhiteSpace(p.GameToolsDir)
            ? p.GameToolsDir.TrimEnd('\\', '/')
            : AppContext.BaseDirectory.TrimEnd('\\', '/');
        string appDrive = (Path.GetPathRoot(gt) ?? SystemDriveRoot).TrimEnd('\\', '/');
        string user = !string.IsNullOrWhiteSpace(p.UserProfileDir) ? p.UserProfileDir.TrimEnd('\\', '/') : UserProfileDir.TrimEnd('\\', '/');
        string steam = !string.IsNullOrWhiteSpace(p.SteamRoot) ? p.SteamRoot.TrimEnd('\\', '/') : Path.Combine(ProgramFilesX86Dir, "Steam");
        string sysState = !string.IsNullOrWhiteSpace(p.SystemStateDir) && !p.SystemStateDir.Contains("{SystemStateDir}", StringComparison.OrdinalIgnoreCase)
            ? p.SystemStateDir.TrimEnd('\\', '/')
            : Path.Combine(gt, "SystemState");
        string saveRoot = !string.IsNullOrWhiteSpace(p.SaveBackupRoot) && !p.SaveBackupRoot.Contains("{SaveBackupRoot}", StringComparison.OrdinalIgnoreCase)
            ? p.SaveBackupRoot.TrimEnd('\\', '/')
            : Path.Combine(gt, "SaveBackups");

        s = s.Replace("{GameToolsDir}", gt, StringComparison.OrdinalIgnoreCase)
             .Replace("{AppDrive}", appDrive, StringComparison.OrdinalIgnoreCase)
             .Replace("{UserProfile}", user, StringComparison.OrdinalIgnoreCase)
             .Replace("{SteamRoot}", steam, StringComparison.OrdinalIgnoreCase)
             .Replace("{SystemStateDir}", sysState, StringComparison.OrdinalIgnoreCase)
             .Replace("{SaveBackupRoot}", saveRoot, StringComparison.OrdinalIgnoreCase);

        if (s.Contains('%'))
            s = Environment.ExpandEnvironmentVariables(s);

        return s;
    }

    public static string TokenizeForPortableMode(string? fullPath, PcProfile? profileOverride = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return "";
        var p = profileOverride ?? PcProfileManager.Current;
        string s = fullPath.Trim();
        string gt = (p.GameToolsDir ?? "").TrimEnd('\\', '/');
        if (!string.IsNullOrEmpty(gt) && s.StartsWith(gt + "\\", StringComparison.OrdinalIgnoreCase))
            return "{GameToolsDir}\\" + s[(gt.Length + 1)..];
        if (!string.IsNullOrEmpty(gt) && s.Equals(gt, StringComparison.OrdinalIgnoreCase))
            return "{GameToolsDir}";
        string appDrive = (Path.GetPathRoot(gt) ?? "").TrimEnd('\\', '/');
        if (!string.IsNullOrEmpty(appDrive) && !appDrive.Equals(SystemDriveRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            && s.StartsWith(appDrive + "\\", StringComparison.OrdinalIgnoreCase))
            return "{AppDrive}\\" + s[(appDrive.Length + 1)..];
        return s;
    }

    // =========================================================================
    // 5. CENTRAL 5-LAYER UNIVERSAL TOOL & DIRECTORY RESOLVER
    // =========================================================================

    public static string? ReadRegistryString(RegistryHive hive, string subKey, string valueName)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var sk = baseKey.OpenSubKey(subKey);
                string? val = sk?.GetValue(valueName)?.ToString();
                if (!string.IsNullOrWhiteSpace(val))
                    return val.Trim().Trim('"');
            }
            catch { }
        }
        return null;
    }

    public static string? FindViaAppPathsRegistry(string exeName)
    {
        string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName;
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            string? val = ReadRegistryString(hive, subKey, "");
            if (!string.IsNullOrWhiteSpace(val))
            {
                string clean = Environment.ExpandEnvironmentVariables(val.Trim().Trim('"'));
                if (File.Exists(clean)) return clean;
            }
        }
        return null;
    }

    public static string? FindViaUninstallRegistry(string displayNameContains, string? expectedExeRelOrName = null)
    {
        const string uninstKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var root = baseKey.OpenSubKey(uninstKey);
                    if (root == null) continue;
                    foreach (var name in root.GetSubKeyNames())
                    {
                        try
                        {
                            using var sk = root.OpenSubKey(name);
                            string? disp = sk?.GetValue("DisplayName")?.ToString();
                            if (string.IsNullOrWhiteSpace(disp) || !disp.Contains(displayNameContains, StringComparison.OrdinalIgnoreCase))
                                continue;
                            string? loc = sk?.GetValue("InstallLocation")?.ToString()?.Trim().Trim('"');
                            if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc))
                            {
                                if (string.IsNullOrWhiteSpace(expectedExeRelOrName)) return loc;
                                string direct = Path.Combine(loc, expectedExeRelOrName);
                                if (File.Exists(direct)) return direct;
                            }
                            string? icon = sk?.GetValue("DisplayIcon")?.ToString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(icon))
                            {
                                int comma = icon.IndexOf(',');
                                if (comma > 0) icon = icon[..comma];
                                icon = icon.Trim().Trim('"');
                                if (!string.IsNullOrWhiteSpace(expectedExeRelOrName))
                                {
                                    if (icon.EndsWith(expectedExeRelOrName, StringComparison.OrdinalIgnoreCase) && File.Exists(icon))
                                        return icon;
                                }
                                else if (File.Exists(icon))
                                {
                                    return Path.GetDirectoryName(icon);
                                }
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
        return null;
    }

    public static string? FindViaPackageManagersAndPath(string exeName, string? wingetPkgWildcard = null)
    {
        // 1. WinGet Links
        string wgLink = Path.Combine(LocalAppDataDir, @"Microsoft\WinGet\Links", exeName);
        if (File.Exists(wgLink)) return wgLink;

        // 2. Scoop Shims
        string scoopShim = Path.Combine(UserProfileDir, @"scoop\shims", exeName);
        if (File.Exists(scoopShim)) return scoopShim;

        // 3. Chocolatey Bin
        string chocoBin = Path.Combine(ProgramDataDir, @"chocolatey\bin", exeName);
        if (File.Exists(chocoBin)) return chocoBin;

        // 4. WinGet Package Directory
        if (!string.IsNullOrWhiteSpace(wingetPkgWildcard))
        {
            try
            {
                string wgRoot = Path.Combine(LocalAppDataDir, @"Microsoft\WinGet\Packages");
                if (Directory.Exists(wgRoot))
                {
                    foreach (var dir in Directory.GetDirectories(wgRoot, wingetPkgWildcard))
                    {
                        var found = Directory.EnumerateFiles(dir, exeName, SearchOption.AllDirectories).FirstOrDefault();
                        if (found != null) return found;
                    }
                }
            }
            catch { }
        }

        // 5. Live PATH (Process + Machine + User)
        return PcProfileManager.FindOnLivePath(exeName);
    }

    public static string ResolveEqualizerApoInstallDir()
    {
        string? reg = ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\EqualizerAPO", "InstallPath");
        if (!string.IsNullOrWhiteSpace(reg) && Directory.Exists(reg)) return reg;
        return Path.Combine(ProgramFilesDir, "EqualizerAPO");
    }

    public static string ResolveEqualizerApoConfigDir()
    {
        string? reg = ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\EqualizerAPO", "ConfigPath");
        if (!string.IsNullOrWhiteSpace(reg) && Directory.Exists(reg)) return reg;
        return Path.Combine(ResolveEqualizerApoInstallDir(), "config");
    }

    public static string ResolveEqualizerApoDll() => Path.Combine(ResolveEqualizerApoInstallDir(), "EqualizerAPO.dll");

    public static string ResolveEqualizerApoConfiguratorExe()
    {
        string dir = ResolveEqualizerApoInstallDir();
        string devSel = Path.Combine(dir, "DeviceSelector.exe");
        return File.Exists(devSel) ? devSel : Path.Combine(dir, "Configurator.exe");
    }

    public static string ResolveRtssInstallDir()
    {
        string? reg = ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Unwinder\RTSS", "InstallDir")
                   ?? Path.GetDirectoryName(ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Unwinder\RTSS", "InstallPath") ?? "");
        if (!string.IsNullOrWhiteSpace(reg) && Directory.Exists(reg)) return reg;
        return Path.Combine(ProgramFilesX86Dir, "RivaTuner Statistics Server");
    }

    public static string ResolveSteamRoot(string? profileSteamRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(profileSteamRoot))
        {
            string exp = ExpandPortableTokens(profileSteamRoot);
            if (Directory.Exists(exp)) return exp;
        }
        string? reg = ReadRegistryString(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                   ?? ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        if (!string.IsNullOrWhiteSpace(reg))
        {
            string norm = reg.Replace('/', '\\');
            if (Directory.Exists(norm)) return norm;
        }
        string x86 = Path.Combine(ProgramFilesX86Dir, "Steam");
        if (Directory.Exists(x86)) return x86;
        string x64 = Path.Combine(ProgramFilesDir, "Steam");
        return Directory.Exists(x64) ? x64 : x86;
    }

    public static string ResolveSteamExe(string? profileSteamRoot = null)
    {
        string root = ResolveSteamRoot(profileSteamRoot);
        string exe = Path.Combine(root, "steam.exe");
        if (File.Exists(exe)) return exe;
        return FindViaAppPathsRegistry("steam.exe") ?? exe;
    }

    public static string ResolveGogGalaxyDbPath() =>
        Path.Combine(ProgramDataDir, @"GOG.com\Galaxy\storage\galaxy-2.0.db");

    public static string ResolveGogGalaxyExe()
    {
        string? regPath = ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\GalaxyClient\paths", "client")
                       ?? ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\GalaxyClient\paths", "client");
        if (!string.IsNullOrWhiteSpace(regPath))
        {
            string regExe = Path.Combine(regPath.Trim().Trim('"'), "GalaxyClient.exe");
            if (File.Exists(regExe)) return regExe;
        }
        string? appPath = FindViaAppPathsRegistry("GalaxyClient.exe")
                       ?? FindViaUninstallRegistry("GOG GALAXY", "GalaxyClient.exe");
        if (!string.IsNullOrWhiteSpace(appPath) && File.Exists(appPath)) return appPath;
        string x86 = Path.Combine(ProgramFilesX86Dir, @"GOG Galaxy\GalaxyClient.exe");
        if (File.Exists(x86)) return x86;
        string x64 = Path.Combine(ProgramFilesDir, @"GOG Galaxy\GalaxyClient.exe");
        return File.Exists(x64) ? x64 : "";
    }

    public static string ResolveEpicManifestsDir()
    {
        string? appData = ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\EpicGames\EpicGamesLauncher", "AppDataPath");
        if (!string.IsNullOrWhiteSpace(appData))
        {
            string m = Path.Combine(appData, "Manifests");
            if (Directory.Exists(m)) return m;
        }
        return Path.Combine(ProgramDataDir, @"Epic\EpicGamesLauncher\Data\Manifests");
    }

    public static string ResolveLgTvCompanionConfigPath() =>
        Path.Combine(ProgramDataDir, @"LGTV Companion\config.json");

    public static string ResolveEdgeBrowserExe()
    {
        string? appPath = FindViaAppPathsRegistry("msedge.exe");
        if (!string.IsNullOrWhiteSpace(appPath)) return appPath;
        string x86 = Path.Combine(ProgramFilesX86Dir, @"Microsoft\Edge\Application\msedge.exe");
        if (File.Exists(x86)) return x86;
        return Path.Combine(ProgramFilesDir, @"Microsoft\Edge\Application\msedge.exe");
    }

    /// <summary>
    /// Universal 5-Layer Tool Executable Resolver:
    /// 1) PcProfile Override -&gt; 2) Vendor &amp; AppPaths/Uninstall Registry -&gt; 3) Portable GameTools\tools -&gt;
    /// 4) WinGet/Scoop/Chocolatey/PATH -&gt; 5) Environment.SpecialFolder ProgramFiles Fallbacks.
    /// </summary>
    public static string ResolveToolExe(string toolKey, string? profileOverridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(profileOverridePath))
        {
            string exp = ExpandPortableTokens(profileOverridePath);
            if (File.Exists(exp)) return exp;
        }

        if (ToolCache.TryGetValue(toolKey, out var cached)
            && (DateTime.UtcNow - cached.CachedUtc).TotalMinutes < 10
            && (string.IsNullOrEmpty(cached.Path) || File.Exists(cached.Path)))
        {
            if (!string.IsNullOrEmpty(cached.Path)) return cached.Path;
        }

        string gt = ExpandPortableTokens(PcProfileManager.Current.GameToolsDir);
        string resolved = ResolveToolExeUncached(toolKey.ToLowerInvariant(), gt);
        ToolCache[toolKey] = (resolved, DateTime.UtcNow);
        return resolved;
    }

    public static void InvalidateToolCache() => ToolCache.Clear();

    private static string ResolveToolExeUncached(string key, string gt)
    {
        static string FirstFile(params string?[] candidates) =>
            candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && File.Exists(c)) ?? "";

        return key switch
        {
            "7z" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\7-Zip", "Path64") is { } p64 ? Path.Combine(p64, "7z.exe") : null,
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\7-Zip", "Path") is { } p32 ? Path.Combine(p32, "7z.exe") : null,
                FindViaAppPathsRegistry("7zFM.exe") is { } fm ? Path.Combine(Path.GetDirectoryName(fm) ?? "", "7z.exe") : null,
                Path.Combine(gt, @"tools\7z\7z.exe"),
                FindViaPackageManagersAndPath("7z.exe", "7zip.7zip*"),
                Path.Combine(ProgramFilesDir, @"7-Zip\7z.exe"),
                Path.Combine(ProgramFilesX86Dir, @"7-Zip\7z.exe")),

            "mpv" => FirstFile(
                FindViaAppPathsRegistry("mpv.exe"),
                Path.Combine(gt, @"tools\mpv\mpv.exe"),
                FindViaPackageManagersAndPath("mpv.exe", "*mpv*"),
                Path.Combine(ProgramFilesDir, @"MPV Player\mpv.exe"),
                Path.Combine(ProgramFilesDir, @"mpv\mpv.exe")),

            "mpc-hc" => FirstFile(
                FindViaAppPathsRegistry("mpc-hc64.exe"),
                Path.Combine(gt, @"tools\mpc-hc\mpc-hc64.exe"),
                FindViaPackageManagersAndPath("mpc-hc64.exe", "*MPC-HC*"),
                Path.Combine(ProgramFilesX86Dir, @"K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe"),
                Path.Combine(ProgramFilesDir, @"K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe"),
                Path.Combine(ProgramFilesDir, @"MPC-HC\mpc-hc64.exe")),

            "vlc" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\VideoLAN\VLC", ""),
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\VideoLAN\VLC", "InstallDir") is { } vd ? Path.Combine(vd, "vlc.exe") : null,
                FindViaAppPathsRegistry("vlc.exe"),
                Path.Combine(UserProfileDir, @"VLC\vlc.exe"),
                FindViaPackageManagersAndPath("vlc.exe", "VideoLAN.VLC*"),
                Path.Combine(ProgramFilesDir, @"VideoLAN\VLC\vlc.exe"),
                Path.Combine(ProgramFilesX86Dir, @"VideoLAN\VLC\vlc.exe")),

            "ffmpeg" => FirstFile(
                Path.Combine(gt, @"tools\ffmpeg\bin\ffmpeg.exe"),
                FindViaPackageManagersAndPath("ffmpeg.exe", "Gyan.FFmpeg*"),
                Path.Combine(SystemDriveRoot, @"ffmpeg\bin\ffmpeg.exe")),

            "ffprobe" => FirstFile(
                Path.Combine(gt, @"tools\ffmpeg\bin\ffprobe.exe"),
                FindViaPackageManagersAndPath("ffprobe.exe", "Gyan.FFmpeg*"),
                Path.Combine(SystemDriveRoot, @"ffmpeg\bin\ffprobe.exe")),

            "yt-dlp" => FirstFile(
                Path.Combine(gt, @"tools\yt-dlp\yt-dlp.exe"),
                FindViaPackageManagersAndPath("yt-dlp.exe", "yt-dlp.yt-dlp*")),

            "lgtvcli" => FirstFile(
                FindViaUninstallRegistry("LGTV Companion", "LGTVcli.exe"),
                FindViaPackageManagersAndPath("LGTVcli.exe"),
                Path.Combine(ProgramFilesDir, @"LGTV Companion\LGTVcli.exe")),

            "hidhide-cli" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Nefarius Software Solutions e.U.\HidHide", "Path") is { } hh
                    ? FirstFile(Path.Combine(hh, @"x64\HidHideCLI.exe"), Path.Combine(hh, "HidHideCLI.exe")) : null,
                Path.Combine(ProgramFilesDir, @"Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe"),
                Path.Combine(ProgramFilesDir, @"Nefarius Software Solutions\HidHide\HidHideCLI.exe")),

            "hidhide-client" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Nefarius Software Solutions e.U.\HidHide", "Path") is { } hh2
                    ? FirstFile(Path.Combine(hh2, @"x64\HidHideClient.exe"), Path.Combine(hh2, "HidHideClient.exe")) : null,
                Path.Combine(ProgramFilesDir, @"Nefarius Software Solutions\HidHide\x64\HidHideClient.exe"),
                Path.Combine(ProgramFilesDir, @"Nefarius Software Solutions\HidHide\HidHideClient.exe")),

            "qbittorrent" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\qBittorrent", "InstallLocation") is { } qb ? Path.Combine(qb, "qbittorrent.exe") : null,
                FindViaAppPathsRegistry("qbittorrent.exe"),
                FindViaPackageManagersAndPath("qbittorrent.exe", "qBittorrent.qBittorrent*"),
                Path.Combine(ProgramFilesDir, @"qBittorrent\qbittorrent.exe")),

            "tailscale" => FirstFile(
                FindViaAppPathsRegistry("tailscale.exe"),
                FindViaPackageManagersAndPath("tailscale.exe", "Tailscale.Tailscale*"),
                Path.Combine(ProgramFilesDir, @"Tailscale\tailscale.exe"),
                Path.Combine(ProgramFilesX86Dir, @"Tailscale\tailscale.exe")),

            "ludusavi" => FirstFile(
                Path.Combine(gt, @"Ludusavi\ludusavi.exe"),
                Path.Combine(gt, @"tools\ludusavi\ludusavi.exe"),
                FindViaPackageManagersAndPath("ludusavi.exe", "mtkennerly.ludusavi*"),
                Path.Combine(ProgramFilesDir, @"ludusavi\ludusavi.exe")),

            "vortex" => FirstFile(
                FindViaUninstallRegistry("Vortex", "Vortex.exe"),
                Path.Combine(ProgramFilesDir, @"Black Tree Gaming Ltd\Vortex\Vortex.exe"),
                Path.Combine(ProgramFilesX86Dir, @"Black Tree Gaming Ltd\Vortex\Vortex.exe")),

            "capframex" => FirstFile(
                FindViaUninstallRegistry("CapFrameX", "CapFrameX.exe"),
                FindViaPackageManagersAndPath("CapFrameX.exe", "CXWorld.CapFrameX*"),
                Path.Combine(ProgramFilesX86Dir, @"CapFrameX\CapFrameX.exe"),
                Path.Combine(ProgramFilesDir, @"CapFrameX\CapFrameX.exe")),

            "hwinfo64" => FirstFile(
                FindViaUninstallRegistry("HWiNFO", "HWiNFO64.EXE"),
                Path.Combine(gt, @"tools\HWiNFO64\HWiNFO64.EXE"),
                Path.Combine(ProgramFilesDir, @"HWiNFO64\HWiNFO64.EXE")),

            "sunshine" => FirstFile(
                FindViaUninstallRegistry("Sunshine", "sunshine.exe"),
                FindViaUninstallRegistry("Apollo", "sunshine.exe"),
                Path.Combine(ProgramFilesDir, @"Sunshine\sunshine.exe"),
                Path.Combine(ProgramFilesDir, @"Apollo\sunshine.exe")),

            "parsec" => FirstFile(
                FindViaUninstallRegistry("Parsec", "parsecd.exe"),
                Path.Combine(ProgramFilesDir, @"Parsec\parsecd.exe")),

            "razer-engine" => FirstFile(
                Path.Combine(ProgramFilesDir, @"Razer\RazerAppEngine\RazerAppEngine.exe")),

            "radeon-software" => FirstFile(
                Path.Combine(ProgramFilesDir, @"AMD\CNext\CNext\RadeonSoftware.exe")),

            "ea-launcher" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "LauncherAppPath"),
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "DesktopAppPath"),
                Path.Combine(ProgramFilesDir, @"Electronic Arts\EA Desktop\EA Desktop\EALauncher.exe")),

            "battlenet" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Blizzard Entertainment\Battle.net\Capabilities", "ApplicationIcon")?.Split(',')[0].Trim('"'),
                FindViaUninstallRegistry("Battle.net", "Battle.net Launcher.exe"),
                Path.Combine(ProgramFilesX86Dir, @"Battle.net\Battle.net Launcher.exe")),

            "rockstar" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Rockstar Games\Launcher", "InstallFolder") is { } rf
                    ? FirstFile(Path.Combine(rf, "LauncherPatcher.exe"), Path.Combine(rf, "Launcher.exe")) : null,
                Path.Combine(ProgramFilesDir, @"Rockstar Games\Launcher\LauncherPatcher.exe"),
                Path.Combine(ProgramFilesDir, @"Rockstar Games\Launcher\Launcher.exe")),

            "ubisoft" => FirstFile(
                ReadRegistryString(RegistryHive.LocalMachine, @"SOFTWARE\Ubisoft\Launcher", "InstallDir") is { } ub ? Path.Combine(ub, "upc.exe") : null,
                Path.Combine(ProgramFilesX86Dir, @"Ubisoft\Ubisoft Game Launcher\upc.exe")),

            "heroic-legendary" => FirstFile(
                FindViaPackageManagersAndPath("legendary.exe"),
                Path.Combine(LocalAppDataDir, @"Programs\heroic\resources\app.asar.unpacked\build\bin\x64\win32\legendary.exe"),
                Path.Combine(ProgramFilesDir, @"Heroic\resources\app.asar.unpacked\build\bin\x64\win32\legendary.exe")),

            "hesuvi" => FirstFile(
                Path.Combine(ResolveEqualizerApoConfigDir(), @"HeSuVi\HeSuVi.exe")),

            "thrustmaster-cpl" => FirstFile(
                Path.Combine(ProgramFilesDir, @"Thrustmaster\FFB Racing wheel\drivers\tmJoycpl.exe"),
                Path.Combine(ProgramFilesX86Dir, @"Thrustmaster\FFB Racing wheel\drivers\tmJoycpl.exe")),

            _ => FindViaPackageManagersAndPath(key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? key : key + ".exe") ?? ""
        };
    }

    // =========================================================================
    // 6. DYNAMIC DESTRUCTIVE-ACTION SAFETY SHIELD (ALL OS & PROFILE ROOTS)
    // =========================================================================

    public static HashSet<string> GetAllProtectedRoots(PcProfile? profileOverride = null)
    {
        var p = profileOverride ?? PcProfileManager.Current;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddSafe(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            try
            {
                string exp = ExpandPortableTokens(raw, p);
                string full = Path.GetFullPath(exp).TrimEnd('\\', '/');
                if (full.Length >= 2) set.Add(full);
            }
            catch { }
        }

        // System & User profile roots
        AddSafe(WindowsDir);
        AddSafe(System32Dir);
        AddSafe(ProgramFilesDir);
        AddSafe(ProgramFilesX86Dir);
        AddSafe(ProgramDataDir);
        AddSafe(UsersParentDir);
        AddSafe(UserProfileDir);
        AddSafe(MyDocumentsDir);
        AddSafe(PublicDocumentsDir);

        // Configured PcProfile roots across every drive letter
        AddSafe(p.GameToolsDir);
        AddSafe(p.WorkspaceDir);
        AddSafe(p.DownloadsDir);
        AddSafe(p.MusicLibraryDir);
        AddSafe(p.PrimaryGameVault);
        foreach (var v in p.ExtraGameVaults) AddSafe(v);
        AddSafe(p.PrimaryFilmDir);
        foreach (var v in p.FilmRoots) AddSafe(v);
        foreach (var v in p.ExtraFilmVaults) AddSafe(v);
        AddSafe(p.ArchiveFilmRoot);
        foreach (var v in p.SeriesRoots) AddSafe(v);
        AddSafe(p.SaveBackupRoot);
        AddSafe(p.SystemStateDir);
        foreach (var v in p.EmulatorRoots) AddSafe(v);
        foreach (var v in p.ExtraAiModelDirs) AddSafe(v);
        foreach (var v in p.ProtectedPaths) AddSafe(v);

        return set;
    }

    public static bool IsInsideWindowsSystemDirectory(string? candidatePath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath)) return false;
        try
        {
            string full = Path.GetFullPath(ExpandPortableTokens(candidatePath)).TrimEnd('\\', '/');
            string win = Path.GetFullPath(WindowsDir).TrimEnd('\\', '/');
            return full.Equals(win, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    public static bool IsProtectedRootPath(string? candidatePath, out string reason, PcProfile? profileOverride = null)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            reason = "Empty path is blocked.";
            return true;
        }
        try
        {
            string full = Path.GetFullPath(ExpandPortableTokens(candidatePath, profileOverride)).TrimEnd('\\', '/');
            if (full.Length <= 3)
            {
                reason = $"Safety Guard blocked bare drive root: {full}";
                return true;
            }
            if (IsInsideWindowsSystemDirectory(full))
            {
                reason = $"Safety Guard blocked Windows system directory: {full}";
                return true;
            }
            var roots = GetAllProtectedRoots(profileOverride);
            if (roots.Contains(full))
            {
                reason = $"Safety Guard blocked deleting protected library or system root: {full}";
                return true;
            }
            return false;
        }
        catch (Exception ex)
        {
            reason = $"Invalid path ({ex.Message})";
            return true;
        }
    }

    // =========================================================================
    // 7. NTFS 64-BIT FILE ID + 12 KB XXHASH64 FINGERPRINTER + .LNK REPAIRER
    // =========================================================================

    public static (bool Ok, uint VolumeSerial, ulong FileId) TryGetNtfsFileId(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return (false, 0, 0);
        try
        {
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) return (false, 0, 0);
            uint flags = isDir ? FILE_FLAG_BACKUP_SEMANTICS : 0;
            using var h = CreateFileW(
                path,
                0,
                FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                IntPtr.Zero,
                OPEN_EXISTING,
                flags,
                IntPtr.Zero);
            if (h.IsInvalid) return (false, 0, 0);
            if (GetFileInformationByHandle(h, out var info))
            {
                ulong fid = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                return (true, info.VolumeSerialNumber, fid);
            }
        }
        catch { }
        return (false, 0, 0);
    }

    /// <summary>
    /// Fast 12 KB (4 KB Head + 4 KB Middle + 4 KB Tail + FileLength) XxHash64-style 64-bit fingerprint.
    /// Fingerprints a 50 GB 4K movie or game binary in &lt;2 ms without reading the full file.
    /// </summary>
    public static string ComputeFast12KbFingerprint(string filePath, int chunkBytes = 4096)
    {
        try
        {
            var fi = new FileInfo(filePath);
            if (!fi.Exists) return "";
            long len = fi.Length;

            const ulong Prime1 = 11400714785074694791UL;
            const ulong Prime2 = 14029467366897019727UL;
            const ulong Prime3 = 1609587929392839161UL;
            const ulong Prime5 = 2870177450012600261UL;

            ulong h = Prime5 + (ulong)len;
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buf = new byte[chunkBytes];

            long[] offsets = len <= chunkBytes
                ? new[] { 0L }
                : (len <= chunkBytes * 2
                    ? new[] { 0L, Math.Max(0L, len - chunkBytes) }
                    : new[] { 0L, len / 2, Math.Max(0L, len - chunkBytes) });

            foreach (long off in offsets)
            {
                fs.Seek(off, SeekOrigin.Begin);
                int read = fs.Read(buf, 0, chunkBytes);
                for (int i = 0; i < read; i++)
                {
                    h ^= buf[i] * Prime5;
                    h = ((h << 11) | (h >> 53)) * Prime1;
                }
            }

            h ^= h >> 33;
            h *= Prime2;
            h ^= h >> 29;
            h *= Prime3;
            h ^= h >> 32;
            return $"{len:X}:{h:X16}";
        }
        catch
        {
            return "";
        }
    }

    public static (string TargetPath, string WorkingDir, string Arguments) InspectWindowsShortcut(string lnkPath)
    {
        if (!File.Exists(lnkPath)) return ("", "", "");
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return ("", "", "");
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return ("", "", "");
            dynamic sc = shell.CreateShortcut(lnkPath);
            string target = (string)(sc.TargetPath ?? "");
            string wd = (string)(sc.WorkingDirectory ?? "");
            string args = (string)(sc.Arguments ?? "");
            return (target, wd, args);
        }
        catch
        {
            return ("", "", "");
        }
    }

    public static bool RepairWindowsShortcut(string lnkPath, string newTargetPath, string? newWorkingDir = null, string? newArguments = null)
    {
        if (!File.Exists(lnkPath) || string.IsNullOrWhiteSpace(newTargetPath)) return false;
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return false;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return false;
            dynamic sc = shell.CreateShortcut(lnkPath);
            sc.TargetPath = newTargetPath;
            sc.WorkingDirectory = !string.IsNullOrWhiteSpace(newWorkingDir)
                ? newWorkingDir
                : (Path.GetDirectoryName(newTargetPath) ?? "");
            if (newArguments != null)
                sc.Arguments = newArguments;
            sc.Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    // =========================================================================
    // 6. WHOLE-PC MAXIMUM PERFORMANCE ENGINE (ANTI-ECOQOS, 1MS TIMER & CORES)
    // =========================================================================

    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int ProcessInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE ProcessInformation,
        int ProcessInformationSize);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint timeEndPeriod(uint uPeriod);

    private static readonly Lock MultimediaTimerLock = new();
    private static bool _highPrecisionTimerActive;

    public static bool IsHighPrecisionTimerActive
    {
        get { lock (MultimediaTimerLock) return _highPrecisionTimerActive; }
    }

    private static readonly HashSet<string> HeavyWorkerExecutableStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "7z", "7za", "7zr", "ffmpeg", "ffprobe", "aria2c", "whisper-cli", "whisper",
        "llama-server", "llama-cli", "yt-dlp", "robocopy", "python", "xdelta3", "hpatchz"
    };

    private static readonly HashSet<string> KernelAntiCheatProcessStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "BattlEye", "vgk", "vgc",
        "EAAntiCheat.GameService", "EAAntiCheat.Installer", "randgrid", "hyprotect", "ace-base"
    };

    /// <summary>
    /// Explicitly disables Windows 11 Efficiency Mode / EcoQoS clock down-binning AND background timer coalescing
    /// (sets HighQoS in user-mode with zero UAC required), and optionally elevates CPU priority to AboveNormal.
    /// </summary>
    public static bool DisableProcessEcoQosAndBoost(Process? proc, bool boostAboveNormal = false)
    {
        if (proc == null) return false;
        bool ok = false;
        try
        {
            if (proc.HasExited) return false;
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
                StateMask = 0 // 0 = HighQoS (disable execution-speed & timer-resolution throttling)
            };
            ok = SetProcessInformation(proc.Handle, ProcessPowerThrottling, ref state, Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch { }

        if (boostAboveNormal)
        {
            try
            {
                if (!proc.HasExited && proc.PriorityClass is ProcessPriorityClass.Normal or ProcessPriorityClass.BelowNormal or ProcessPriorityClass.Idle)
                    proc.PriorityClass = ProcessPriorityClass.AboveNormal;
            }
            catch { }
        }
        return ok;
    }

    public static bool DisableProcessEcoQosAndBoostCurrentProcess(bool boostAboveNormal = false)
    {
        try
        {
            using var cur = Process.GetCurrentProcess();
            return DisableProcessEcoQosAndBoost(cur, boostAboveNormal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Requests 1 ms Windows multimedia timer resolution while a 3D game is active for tighter frame pacing and input polling,
    /// and cleanly releases it when returning to idle Desktop.
    /// </summary>
    public static void SetHighPrecisionMultimediaTimer(bool enable1Ms)
    {
        lock (MultimediaTimerLock)
        {
            if (enable1Ms && !_highPrecisionTimerActive)
            {
                try
                {
                    if (timeBeginPeriod(1) == 0)
                        _highPrecisionTimerActive = true;
                }
                catch { }
            }
            else if (!enable1Ms && _highPrecisionTimerActive)
            {
                try { timeEndPeriod(1); } catch { }
                _highPrecisionTimerActive = false;
            }
        }
    }

    public static bool IsHeavyComputeWorkerBinary(string? exeNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(exeNameOrPath)) return false;
        string stem = Path.GetFileNameWithoutExtension(exeNameOrPath.Trim().Trim('"'));
        return !string.IsNullOrEmpty(stem) && HeavyWorkerExecutableStems.Contains(stem);
    }

    public static bool HasActiveKernelAntiCheat(IEnumerable<string>? runningProcessStems)
    {
        if (runningProcessStems == null) return false;
        foreach (var s in runningProcessStems)
        {
            if (!string.IsNullOrWhiteSpace(s) && KernelAntiCheatProcessStems.Contains(s))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns (PhysicalCoreEstimate, LogicalThreadCount) for hybrid compute workloads like llama-server
    /// (physical cores for cache-optimal token decode; all logical SMT threads for prompt batch prefill).
    /// </summary>
    public static (int PhysicalCores, int LogicalThreads) GetOptimalComputeThreadCounts()
    {
        int logical = Math.Max(2, Environment.ProcessorCount);
        int physical = logical >= 8 ? Math.Max(4, logical / 2) : logical;
        return (physical, logical);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public static string ReadInstalledCpuName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (k?.GetValue("ProcessorNameString")?.ToString() ?? "").Trim();
        }
        catch { return ""; }
    }

    public static int ReadInstalledPhysicalRamGb()
    {
        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
                return Math.Max(4, (int)Math.Round(ms.ullTotalPhys / (1024.0 * 1024.0 * 1024.0)));
        }
        catch { }
        return 16;
    }

    /// <summary>
    /// Detects asymmetric Dual-CCD AMD Ryzen 9 X3D processors (7900X3D, 7950X3D, 9900X3D, 9950X3D)
    /// where CCD0 carries 3D V-Cache and CCD1 is frequency-binned: these chips REQUIRE Balanced Power Plan,
    /// Core Parking ENABLED, and GameBarPresenceWriter ENABLED so amd3dvcacheSvc parks CCD1 during gaming.
    /// </summary>
    public static bool IsDualCcdAsymmetricX3dProcessor(string? cpuName = null)
    {
        string name = string.IsNullOrWhiteSpace(cpuName) ? ReadInstalledCpuName() : cpuName.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(
            name,
            @"(?i)\bRyzen\s+9\s+(7900|7950|9900|9950)X3D\b");
    }

    /// <summary>
    /// Detects modern CPPC / hardware P-state processors (AMD Ryzen Zen 2/3/4/5 &amp; Intel 6th-14th Gen SpeedShift / Core Ultra)
    /// where PROCTHROTTLEMIN = 5% ramps in ~1 ms while giving 1-2 active cores extra single-core boost thermal headroom.
    /// </summary>
    public static bool IsModernCppcProcessor(string? cpuName = null)
    {
        string name = string.IsNullOrWhiteSpace(cpuName) ? ReadInstalledCpuName() : cpuName.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        if (name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase)
            || name.Contains("EPYC", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Threadripper", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Core(TM) Ultra", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        // Intel 6th-14th Gen Core i3/i5/i7/i9 & Core 3/5/7/9 all support hardware SpeedShift (HWP)
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"(?i)\b(?:i[3579]-(?:[6-9]\d{3}|1[0-4]\d{3})|Core\(TM\)\s+[3579]\s+\d{3})"))
            return true;
        return false;
    }

    /// <summary>
    /// Computes RAM-proportional and free-space-bounded NVMe pagefile (InitialMb, MaxMb) sizes.
    /// Never allocates more than 10% of target NVMe free space for InitialMb, and requires >= 80 GB free.
    /// </summary>
    public static (int InitialMb, int MaxMb, bool Eligible) ComputeOptimalPagefileSizesMb(int totalRamGb, double targetDriveFreeGb)
    {
        if (targetDriveFreeGb < 80.0)
            return (0, 0, false);

        int initMb, maxMb;
        if (totalRamGb <= 12) { initMb = 8192; maxMb = 24576; }
        else if (totalRamGb <= 24) { initMb = 12288; maxMb = 32768; }
        else if (totalRamGb <= 48) { initMb = 16384; maxMb = 49152; }
        else { initMb = 8192; maxMb = 32768; }

        int maxAllowedInitMb = (int)Math.Floor(targetDriveFreeGb * 1024.0 * 0.10);
        int maxAllowedPeakMb = (int)Math.Floor(targetDriveFreeGb * 1024.0 * 0.25);
        initMb = Math.Clamp(Math.Min(initMb, maxAllowedInitMb), 4096, 32768);
        maxMb = Math.Clamp(Math.Max(initMb * 2, Math.Min(maxMb, maxAllowedPeakMb)), initMb, 65536);
        return (initMb, maxMb, true);
    }

    public static WholePcHardwareBlueprint BuildHardwareOptimalRigBlueprint(
        string? cpuNameOverride = null,
        string? gpuNameOverride = null,
        int? ramGbOverride = null,
        bool? hasBatteryOverride = null,
        bool? onBatteryOverride = null)
    {
        string cpu = string.IsNullOrWhiteSpace(cpuNameOverride) ? ReadInstalledCpuName() : cpuNameOverride.Trim();
        if (string.IsNullOrEmpty(cpu)) cpu = "x64 Processor";
        string gpu = (gpuNameOverride ?? "").Trim();
        if (string.IsNullOrEmpty(gpu))
        {
            try
            {
                using var gk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
                gpu = (gk?.GetValue("DriverDesc")?.ToString() ?? "").Trim();
            }
            catch { }
        }
        if (string.IsNullOrEmpty(gpu)) gpu = "Graphics Adapter";

        int ramGb = ramGbOverride ?? ReadInstalledPhysicalRamGb();
        var bat = UserCustomizationAndRulesService.ReadBatteryAndPowerState();
        bool hasBat = hasBatteryOverride ?? bat.HasBattery;
        bool onBat = onBatteryOverride ?? bat.OnBattery;

        bool dualCcdX3d = IsDualCcdAsymmetricX3dProcessor(cpu);
        bool cppc = IsModernCppcProcessor(cpu);
        var (physCores, logicalThreads) = GetOptimalComputeThreadCounts();

        bool isNvidia = System.Text.RegularExpressions.Regex.IsMatch(gpu, @"(?i)(NVIDIA|GeForce|RTX|GTX|Quadro)");
        bool isAmdGpu = System.Text.RegularExpressions.Regex.IsMatch(gpu, @"(?i)(AMD|Radeon|\bRX\s*\d)");
        bool isIntelGpu = System.Text.RegularExpressions.Regex.IsMatch(gpu, @"(?i)(Intel|\bArc\s*[AB]|Iris|UHD)");
        bool isOwner6950Xt = isAmdGpu && gpu.Contains("6950 XT", StringComparison.OrdinalIgnoreCase);
        bool isRtx40Or50 = isNvidia && System.Text.RegularExpressions.Regex.IsMatch(gpu, @"(?i)\bRTX\s*[45]0\d{2}\b");
        bool isRdna3OrNewer = isAmdGpu && System.Text.RegularExpressions.Regex.IsMatch(gpu, @"(?i)\bRX\s*[79]\d{3}\b");
        bool isIntelArcDiscrete = isIntelGpu && System.Text.RegularExpressions.Regex.IsMatch(gpu, @"(?i)\bArc\s*[AB]\d{3}\b");

        string targetPlan = (hasBat && onBat) ? "battery_preserved"
            : dualCcdX3d ? "balanced"
            : "ultimate";
        bool unparkAll = !dualCcdX3d && !(hasBat && onBat);
        bool keepGameBarWriter = dualCcdX3d;
        int minCpuPct = cppc ? 5 : 100;

        bool recHags = isRtx40Or50 || isRdna3OrNewer || isIntelArcDiscrete;
        bool autoEnableHagsAdmin = isRtx40Or50; // Mandatory for NVIDIA DLSS 3/4 Frame Generation

        string cpuStrategy = (hasBat && onBat)
            ? "Unplugged Laptop Battery: Eco-Autopilot Active (resumes Max Performance automatically on AC charger)"
            : dualCcdX3d
                ? "Dual-CCD 3D V-Cache Safe Mode: Balanced Plan + Core Parking ON + GameBar V-Cache CCD Router Preserved"
                : cppc
                    ? $"CPPC2 / SpeedShift Max Boost: Ultimate Performance + 100% Unparked ({logicalThreads}T) + 5% Dynamic Floor + EPP 0"
                    : $"Fixed Max Clock Desktop: Ultimate Performance + 100% Unparked ({logicalThreads}T) + 100% Min/Max CPU";

        string gpuStrategy = isOwner6950Xt
            ? "AMD RDNA 2 Owner Silicon (RX 6950 XT): 347W Tuned Profile + ULPS Off + HAGS Off (Zero RDNA 2 Stutter)"
            : isRtx40Or50
                ? "NVIDIA Ada/Blackwell (RTX 40/50): HAGS Auto-Enabled (DLSS 3/4 FG Ready) + Max Power Limit + dGPU Pin"
                : isNvidia
                    ? "NVIDIA GeForce: Max Power Limit + DirectX High-Performance dGPU Pin + NvAPI DLSS Override Ready"
                    : isRdna3OrNewer
                        ? "AMD Radeon RDNA 3/4: ULPS Off + Safe Factory Voltage Curve Protected + DirectX dGPU Pin"
                        : isAmdGpu
                            ? "AMD Radeon: ULPS Off + Safe Factory Clocks Protected (6950 XT OC Table Skipped) + dGPU Pin"
                            : isIntelArcDiscrete
                                ? "Intel Arc Discrete: DirectX High-Performance dGPU Pin + XeSS Native Path"
                                : "Integrated / Universal GPU: Safe DirectX Preferences (Hardware Voltage Tables Untouched)";

        var (pfInitMb, pfMaxMb, _) = ComputeOptimalPagefileSizesMb(ramGb, 250.0);
        string memStrategy = $"{ramGb} GB RAM • mmcss=10 (90% Real-Time Budget) • Win32 HighQoS + 1ms Game Timer • Fastest-NVMe Pagefile ({pfInitMb / 1024}–{pfMaxMb / 1024} GB if separate Gen4 NVMe)";

        return new WholePcHardwareBlueprint(
            CpuName: cpu,
            GpuName: gpu,
            GpuVendor: isNvidia ? "NVIDIA" : isAmdGpu ? "AMD" : isIntelGpu ? "Intel" : "Universal",
            TotalRamGb: ramGb,
            PhysicalCores: physCores,
            LogicalThreads: logicalThreads,
            HasBattery: hasBat,
            OnBattery: onBat,
            IsDualCcdAsymmetricX3D: dualCcdX3d,
            IsModernCppcOrSpeedShift: cppc,
            IsOwner6950XtSilicon: isOwner6950Xt,
            TargetPowerPlan: targetPlan,
            UnparkAllCores: unparkAll,
            MinProcessorStatePct: minCpuPct,
            KeepGameBarPresenceWriter: keepGameBarWriter,
            RecommendedHagsEnabled: recHags,
            AutoEnableHagsInAdmin: autoEnableHagsAdmin,
            DisableAmdUlps: isAmdGpu,
            RecommendedPagefileInitialMb: pfInitMb,
            RecommendedPagefileMaxMb: pfMaxMb,
            CpuStrategySummary: cpuStrategy,
            GpuStrategySummary: gpuStrategy,
            MemoryAndStorageStrategySummary: memStrategy);
    }

    /// <summary>
    /// Scales file/directory/hash parallelism to full multi-core NVMe speed on Desktop,
    /// yields to 4 threads while an active 3D game is running, and strictly caps mechanical HDDs at 1 to prevent head thrashing.
    /// </summary>
    public static int GetOptimalIoParallelism(string? targetPath = null, bool yieldToActiveGame = true)
    {
        if (!string.IsNullOrWhiteSpace(targetPath) && IsMechanicalHardDrive(targetPath))
            return 1;
        if (yieldToActiveGame && NativeAutomationWatchersService.IsAnyGameActiveStatic)
            return 4;
        return Math.Clamp(Environment.ProcessorCount, 8, 16);
    }
}
