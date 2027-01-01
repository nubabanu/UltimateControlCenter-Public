using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed record HardwareTierProfile(
    string GpuName,
    string GpuVendor,
    int VramGb,
    bool IsDiscreteGpu,
    string GpuTier,
    string RecommendedUpscaler,
    string TextureBudget,
    string CpuName,
    int CpuThreads,
    int ActiveWidth,
    int ActiveHeight,
    int ActiveHz,
    int MaxMonitorHz,
    int RecommendedVrrCap,
    int Recommended480Cap,
    bool IsOwnerRig);

public sealed class HardwareAndTvService
{
    private readonly ProcessRunner _runner;
    private readonly HdrGuardAndModUpdaterService _hdrGuard;
    private AudioAndMicService? _audioMic;
    private AudioAutomationAndRemoteService? _undoSvc;
    private GameMetricsOverlayService? _gameOverlay;
    private DevicesAndHistoryService? _devices;
    public void AttachAudioService(AudioAndMicService audioMic) => _audioMic = audioMic;
    public void AttachUndoService(AudioAutomationAndRemoteService undoSvc) => _undoSvc = undoSvc;
    public void AttachGameOverlay(GameMetricsOverlayService gameOverlay) => _gameOverlay = gameOverlay;
    public void AttachDevicesService(DevicesAndHistoryService devices) => _devices = devices;
    private static string LgConfigPath => UniversalPlatformResolver.ResolveLgTvCompanionConfigPath();

    private JsonNode? _cachedGpuJson;
    private DateTime _lastGpuFetch = DateTime.MinValue;
    private string? _cachedGpuName;
    private int _cachedVramGb;
    private bool _cachedGpuDiscrete;
    private string? _cachedCpuName;

    private void EnsureHardwareInfoCached()
    {
        if (!string.IsNullOrEmpty(_cachedGpuName) && !string.IsNullOrEmpty(_cachedCpuName)) return;

        var gpus = new List<(string Name, long Score, long VramBytes, bool IsDiscrete)>();
        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (classKey != null)
            {
                foreach (var subName in classKey.GetSubKeyNames())
                {
                    if (!Regex.IsMatch(subName, @"^\d{4}$")) continue;
                    try
                    {
                        using var sk = classKey.OpenSubKey(subName);
                        string n = (sk?.GetValue("DriverDesc")?.ToString() ?? "").Trim();
                        if (string.IsNullOrEmpty(n)) continue;
                        if (Regex.IsMatch(n, @"(?i)(Microsoft Basic|Parsec|Virtual|Remote|Meta |Citrix|TeamViewer|DisplayLink)")) continue;
                        long ram = 0;
                        object? qw = sk?.GetValue("HardwareInformation.qwMemorySize");
                        if (qw is long l) ram = l;
                        else if (qw is byte[] b && b.Length >= 8) ram = BitConverter.ToInt64(b, 0);
                        else if (sk?.GetValue("HardwareInformation.MemorySize") is int mi && mi > 0) ram = mi;
                        else if (sk?.GetValue("HardwareInformation.MemorySize") is byte[] mb && mb.Length >= 4) ram = BitConverter.ToUInt32(mb, 0);

                        bool looksDiscrete = Regex.IsMatch(n, @"(?i)\b(RTX|GTX|RX\s*\d{3,4}|Radeon\s*Pro|Arc\s*[AB]\d{3}|Titan|Quadro)\b");
                        bool looksIntegrated = Regex.IsMatch(n, @"(?i)(Radeon\(TM\)\s*Graphics$|UHD\s*Graphics|Iris\s*Xe|Vega\s*\d+\s*Graphics)");
                        long score = ram + (looksDiscrete ? 100_000_000_000L : 0) - (looksIntegrated ? 50_000_000_000L : 0);
                        gpus.Add((n, score, ram, looksDiscrete && !looksIntegrated));
                    }
                    catch { }
                }
            }
        }
        catch { }

        if (gpus.Count == 0)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string n = (obj["Name"]?.ToString() ?? "").Trim();
                    if (string.IsNullOrEmpty(n) || Regex.IsMatch(n, @"(?i)(Microsoft Basic|Virtual|Remote)")) continue;
                    long ram = 0;
                    try { ram = Convert.ToInt64(obj["AdapterRAM"] ?? 0); } catch { }
                    bool disc = Regex.IsMatch(n, @"(?i)\b(RTX|GTX|RX\s*\d{3,4}|Arc\s*[AB]\d{3})\b");
                    gpus.Add((n, ram, ram, disc));
                }
            }
            catch { }
        }

        if (gpus.Count > 0)
        {
            var best = gpus.OrderByDescending(x => x.Score).First();
            _cachedVramGb = best.VramBytes >= 1_500_000_000L ? (int)Math.Round(best.VramBytes / (1024.0 * 1024 * 1024)) : 0;
            _cachedGpuDiscrete = best.IsDiscrete;
            _cachedGpuName = (_cachedVramGb > 0 && !Regex.IsMatch(best.Name, @"\b\d+\s*GB\b", RegexOptions.IgnoreCase))
                ? $"{best.Name} ({_cachedVramGb} GB)"
                : best.Name;
        }
        else
        {
            _cachedGpuName = "Graphics Adapter";
            _cachedVramGb = 0;
            _cachedGpuDiscrete = false;
        }

        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string n = Regex.Replace((k?.GetValue("ProcessorNameString")?.ToString() ?? "").Trim(), @"\s+", " ");
            _cachedCpuName = !string.IsNullOrEmpty(n) ? $"{n} ({Environment.ProcessorCount}T)" : "Processor";
        }
        catch { _cachedCpuName = "Processor"; }
    }

    internal string RecipeGpuName()=>DetectPrimaryGpuName();
    private string DetectPrimaryGpuName() { EnsureHardwareInfoCached(); return _cachedGpuName!; }
    private string DetectCpuName() { EnsureHardwareInfoCached(); return _cachedCpuName!; }

    public static int CalcVrrCapForHz(int hz)
    {
        if (hz >= 470 && hz <= 490) return 460;
        if (hz >= 235 && hz <= 245) return 230;
        if (hz >= 115 && hz <= 125) return 116;
        if (hz >= 60) return Math.Max(55, (int)Math.Floor(hz * 0.96));
        return Math.Max(30, hz);
    }

    internal static int PrimaryHz() => DisplayHz(null);
    internal static int DisplayHz(string? device)
    {
        DEVMODEW mode=new(){dmSize=(ushort)Marshal.SizeOf<DEVMODEW>()};
        return EnumDisplaySettingsW(device,-1,ref mode) && mode.dmDisplayFrequency is >1 and <=1000
            ?(int)mode.dmDisplayFrequency:0;
    }
    private static readonly Lock AdapterGate=new();
    private static long _driverChecked;
    private static AdapterState[] _adapters=[];
    internal sealed record AdapterState(string Name,string Driver,int Code);
    internal static string? PlaybackDriverFault(IReadOnlyList<AdapterState> adapters)
    {
        var active=adapters.Where(x=>x.Code!=22).ToArray();
        if (active.Length==0 || active.Any(x=>x.Code<=0)) return null;
        return "Playback paused before launch. Windows reports a graphics fault on every enabled adapter. "+
            string.Join(", ",active.Select(x=>$"{x.Name} (Code {x.Code})"))+
            ". Save your work and check Device Manager before trying again.";
    }

    internal static string DisplayHealth(int hz, IReadOnlyList<AdapterState> drivers)
    {
        if (drivers.Any(x => x.Code > 0 && x.Code != 22)) return "driver fault";
        if (hz is < 2 or > 1000) return "unknown refresh";
        var enabled = drivers.Where(x => x.Code != 22).ToArray();
        if (enabled.Length == 0 || enabled.Any(x => x.Code < 0 || string.IsNullOrWhiteSpace(x.Driver) || string.IsNullOrWhiteSpace(x.Name)))
            return "driver status unavailable";
        if (enabled.Any(x => x.Name.Contains("Basic Display",StringComparison.OrdinalIgnoreCase) ||
            x.Name.Contains("Basisgrafikkarte",StringComparison.OrdinalIgnoreCase) ||
            x.Name.Contains("BasicDisplay",StringComparison.OrdinalIgnoreCase))) return "fallback driver";
        return "ready";
    }
    internal static AdapterState[] DisplayDrivers(bool refresh = false)
    {
        lock(AdapterGate)
        {
            if(!refresh && _driverChecked!=0 && Environment.TickCount64-_driverChecked<10000)return _adapters;
            var adapters=new List<AdapterState>();
            try
            {
                using var query=new ManagementObjectSearcher("SELECT Name,DriverVersion,ConfigManagerErrorCode FROM Win32_VideoController");
                query.Options.Timeout=TimeSpan.FromSeconds(3);
                using var result=query.Get();
                foreach(ManagementObject adapter in result)
                {
                    using(adapter)adapters.Add(new(adapter["Name"]?.ToString()??"",adapter["DriverVersion"]?.ToString()??"",
                        adapter["ConfigManagerErrorCode"]==null?-1:Convert.ToInt32(adapter["ConfigManagerErrorCode"])));
                }
            }
            catch { adapters.Clear(); }
            _driverChecked=Environment.TickCount64;
            return _adapters=adapters.ToArray();
        }
    }
    public HardwareTierProfile GetHardwareTierProfile()
    {
        EnsureHardwareInfoCached();
        string gpu = _cachedGpuName ?? "Graphics Adapter";
        int vram = _cachedVramGb;
        bool disc = _cachedGpuDiscrete;

        string vendor = Regex.IsMatch(gpu, @"(?i)(NVIDIA|GeForce|RTX|GTX|Quadro)") ? "NVIDIA"
            : Regex.IsMatch(gpu, @"(?i)(AMD|Radeon|\bRX\s*\d)") ? "AMD"
            : Regex.IsMatch(gpu, @"(?i)(Intel|\bArc\s*[AB]|Iris|UHD)") ? "Intel"
            : "Unknown";

        string tier = (!disc && vram < 8) ? "Entry"
            : vram >= 16 ? "Ultra"
            : vram >= 12 ? "High"
            : vram >= 8 ? "Mid"
            : "Entry";

        string upscaler = vendor switch
        {
            "NVIDIA" => "DLSS Quality (Zero FG)",
            "AMD" => "OptiScaler FSR 4 INT8 (Zero FG)",
            "Intel" => "XeSS Quality (Zero FG)",
            _ => "FSR Quality (Zero FG)"
        };

        string texBudget = vram >= 12 ? "Ultra" : vram >= 8 ? "High" : vram >= 6 ? "Medium" : "Low";

        int w = 1920, h = 1080, hz = 60, maxHz = 60;
        try
        {
            DEVMODEW dm = new() { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettingsW(null, -1, ref dm))
            {
                w = (int)dm.dmPelsWidth;
                h = (int)dm.dmPelsHeight;
                hz = (int)dm.dmDisplayFrequency;
                maxHz = hz;
            }
            for (int modeIdx = 0; modeIdx < 500; modeIdx++)
            {
                DEVMODEW m = new() { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                if (!EnumDisplaySettingsW(null, modeIdx, ref m)) break;
                if ((int)m.dmDisplayFrequency > maxHz) maxHz = (int)m.dmDisplayFrequency;
            }
        }
        catch { }

        bool isOwnerRig = !PcProfileManager.PortableIsolatedMode
            && gpu.Contains("6950 XT", StringComparison.OrdinalIgnoreCase)
            && PcProfileManager.Current.HasDedicatedOwnerHeadsetEq;

        return new HardwareTierProfile(
            gpu, vendor, vram, disc, tier, upscaler, texBudget,
            _cachedCpuName ?? "Processor", Environment.ProcessorCount,
            w, h, hz, maxHz,
            CalcVrrCapForHz(hz),
            maxHz >= 360 ? CalcVrrCapForHz(maxHz) : CalcVrrCapForHz(hz),
            isOwnerRig);
    }

    private readonly NativeAutomationWatchersService _watchers;

    public HardwareAndTvService(ProcessRunner runner, HdrGuardAndModUpdaterService hdrGuard, NativeAutomationWatchersService watchers)
    {
        _runner = runner;
        _hdrGuard = hdrGuard;
        _watchers = watchers;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(
        string? lpszDeviceName,
        ref DEVMODEW lpDevMode,
        IntPtr hwnd,
        uint dwflags,
        IntPtr lParam);

    private const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x00000001;
    private const uint DM_PELSWIDTH = 0x00080000;
    private const uint DM_PELSHEIGHT = 0x00100000;
    private const uint DM_BITSPERPEL = 0x00040000;
    private const uint DM_DISPLAYFREQUENCY = 0x00400000;
    private const uint CDS_UPDATEREGISTRY = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    private static bool IsDriveLetterMechanical(string driveRoot) =>
        UniversalPlatformResolver.IsMechanicalHardDrive(driveRoot);

    public string DetectPrimaryGpuNamePublic() => DetectPrimaryGpuName();

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    public object GetFastHomeHardwareSummary()
    {
        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        int width = 0, height = 0, hz = 0;
        if (EnumDisplaySettingsW(null, -1, ref dm))
        {
            width = (int)dm.dmPelsWidth;
            height = (int)dm.dmPelsHeight;
            hz = (int)dm.dmDisplayFrequency;
        }
        var liveDispInfo = NativeDisplaySwitchHelper.GetActiveDisplayInfo();
        string activeTarget = !string.IsNullOrWhiteSpace(liveDispInfo.ActiveNames) ? liveDispInfo.Mode : "Primary Display";

        var mem = new MEMORYSTATUSEX();
        GlobalMemoryStatusEx(mem);
        double ramTotalGb = Math.Round(mem.ullTotalPhys / (1024.0 * 1024 * 1024), 1);
        double ramUsedGb = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024 * 1024), 1);

        var drives = DriveInfo.GetDrives()
            .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
            .Select(d => new
            {
                letter = d.Name.TrimEnd('\\'),
                label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : d.VolumeLabel,
                freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024 * 1024), 1),
                totalGb = Math.Round(d.TotalSize / (1024.0 * 1024 * 1024), 1),
                usedPct = Math.Round(100.0 * (d.TotalSize - d.AvailableFreeSpace) / Math.Max(1, d.TotalSize), 1),
                isMechanical = IsDriveLetterMechanical(d.Name)
            })
            .ToList();

        return new
        {
            display = new
            {
                width,
                height,
                hz,
                activeTarget,
                hdrOn = NativeDisplaySwitchHelper.ReadPanel(Screen.PrimaryScreen?.DeviceName??"").Hdr
            },
            ram = new { usedGb = ramUsedGb, totalGb = ramTotalGb },
            drives,
            gpu = new { name = DetectPrimaryGpuName(), profile = "Unconfirmed" },
            flags = new { mpoDisabled = PerformanceDriversService.GetCurrentMpoStatus().Disabled }
        };
    }

    public async Task<object> GetLiveDashboardAsync(bool forceGpuRefresh = false)
    {
        // 1. Primary Display Live Resolution & Hz via Win32
        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        int width = 0, height = 0, hz = 0;
        if (EnumDisplaySettingsW(null, -1, ref dm))
        {
            width = (int)dm.dmPelsWidth;
            height = (int)dm.dmPelsHeight;
            hz = (int)dm.dmDisplayFrequency;
        }
        int screenCount = Screen.AllScreens.Length;
        bool isOwner = !PcProfileManager.PortableIsolatedMode
            && DetectPrimaryGpuName().Contains("6950 XT", StringComparison.OrdinalIgnoreCase)
            && PcProfileManager.Current.HasDedicatedOwnerHeadsetEq;
        var liveDispInfo = NativeDisplaySwitchHelper.GetActiveDisplayInfo();
        var primary=NativeDisplaySwitchHelper.ReadPanel(Screen.PrimaryScreen?.DeviceName??"");
        string activeTarget=string.IsNullOrWhiteSpace(primary.Name)?"Primary display":primary.Name;
        var tierPresetInfo = HdrGuardAndModUpdaterService.ResolveDisplayTierPresetInfo();

        // 2. RAM Status
        var mem = new MEMORYSTATUSEX();
        GlobalMemoryStatusEx(mem);
        double ramTotalGb = Math.Round(mem.ullTotalPhys / (1024.0 * 1024 * 1024), 1);
        double ramUsedGb = Math.Round((mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024 * 1024), 1);

        // 3. Drives Status
        var drives = DriveInfo.GetDrives()
            .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
            .Select(d => new
            {
                letter = d.Name.TrimEnd('\\'),
                label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : d.VolumeLabel,
                freeGb = Math.Round(d.AvailableFreeSpace / (1024.0 * 1024 * 1024), 1),
                totalGb = Math.Round(d.TotalSize / (1024.0 * 1024 * 1024), 1),
                usedPct = Math.Round(100.0 * (d.TotalSize - d.AvailableFreeSpace) / Math.Max(1, d.TotalSize), 1),
                isMechanical = IsDriveLetterMechanical(d.Name)
            })
            .ToList();

        // 4. GPU Tuning Telemetry (cached 10s unless forced)
        if (forceGpuRefresh || _cachedGpuJson == null || (DateTime.UtcNow - _lastGpuFetch).TotalSeconds > 12)
        {
            var gpuRes = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Get-GpuTuning.ps1"), new[] { "-Json" }, 8000, false);
            _cachedGpuJson=null;
            if (gpuRes.Ok && !string.IsNullOrWhiteSpace(gpuRes.StdOut))
            {
                try { _cachedGpuJson = JsonNode.Parse(gpuRes.StdOut.Trim()); _lastGpuFetch = DateTime.UtcNow; } catch { }
            }
        }
        string gpuProfile = GetCurrentGpuProfile();
        var gpuDriverGuard = GetGpuDriverGuardStatus();

        // 5. System & Gaming Parity Flags (OS-build-aware MPO, VBS, GameMode, Lighting, WOLED Grayscale, CRT ShaderBeam, Esports 480Hz)
        var mpoStatus = PerformanceDriversService.GetCurrentMpoStatus();
        bool mpoDisabled = mpoStatus.Disabled;

        int? fontSmoothType = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "FontSmoothingType", null) as int?;
        bool woledTextClarity = fontSmoothType == 1;

        var procSnap = ActiveProcessSnapshotService.Shared.GetSnapshot();
        bool gameModeActive = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "gamemode-state.json"));
        bool darkLightingActive = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "lighting-prev.json"));
        bool shaderBeamRunning = procSnap.IsRunning("ShaderBeam");
        bool winKeyBlocked = CheckPidAlive(Path.Combine(ProcessRunner.GameToolsDir, "winkey-block.pid"));
        bool oledGuardRunning = (_watchers.IsNativeModeActive && _watchers.IsOledLoopAlive && _watchers.IsOledEnabled)
            || CheckPidAlive(Path.Combine(ProcessRunner.GameToolsDir, "oled-guard.pid"));
        bool jellyfinRunning = procSnap.IsRunning("jellyfin");
        bool kodiRunning = procSnap.IsRunning("kodi");
        bool llamaRunning = procSnap.IsRunning("llama-server");
        bool qobuzRunning = procSnap.IsRunning("Qobuz");

        var wSnap = _watchers.GetConfigSnapshot();
        bool esportsAuto480 = wSnap.EqCinema.Enabled && wSnap.EqCinema.AutoEsports480Hz;

        // 6. LAN & Tailscale IPs
        string lanIp = PcProfileManager.DetectLanIp();
        string tailscaleIp = "";
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("100.")) tailscaleIp = ip;
                }
            }
        }

        var overlaySnap = _gameOverlay?.GetLiveSnapshot();
        bool liveGameActive = overlaySnap?.IsGameActive ?? NativeAutomationWatchersService.IsAnyGameActiveStatic;
        string liveActiveGame = !string.IsNullOrWhiteSpace(overlaySnap?.ActiveExe)
            ? overlaySnap!.ActiveExe
            : (overlaySnap?.IsGameActive == true ? (overlaySnap.ActiveApp ?? "") : "");

        return new
        {
            appVersion = AppVersionInfo.Version,
            isGameActive = liveGameActive,
            activeGame = liveGameActive ? liveActiveGame : "",
            display = new
            {
                width,
                height,
                hz,
                screenCount,
                hdrOn=primary.Hdr,
                activeTarget,
                activeMonitors = liveDispInfo.ActiveNames,
                displayTierPreset = tierPresetInfo.TierPreset,
                displayTierLabel = tierPresetInfo.Label,
                isHdrTier = tierPresetInfo.IsHdrCapable,
                isOledTier = tierPresetInfo.IsOledTier,
                is480Hz = (width == 1920 && hz >= 360)
            },
            ram = new { usedGb = ramUsedGb, totalGb = ramTotalGb, loadPct = mem.dwMemoryLoad },
            drives,
            gpu = new
            {
                name = DetectPrimaryGpuName(),
                profile = gpuProfile,
                telemetry = _cachedGpuJson,
                driverGuard = gpuDriverGuard
            },
            cpuName = DetectCpuName(),
            profile = new
            {
                isOwnerRig = !PcProfileManager.PortableIsolatedMode
                    && DetectPrimaryGpuName().Contains("6950 XT", StringComparison.OrdinalIgnoreCase)
                    && PcProfileManager.Current.HasDedicatedOwnerHeadsetEq,
                isAmdGpu = DetectPrimaryGpuName().Contains("AMD", StringComparison.OrdinalIgnoreCase)
                    || DetectPrimaryGpuName().Contains("Radeon", StringComparison.OrdinalIgnoreCase),
                deskDisplayLabel = string.IsNullOrWhiteSpace(PcProfileManager.Current.DeskDisplayLabel) ? "Desk Display" : PcProfileManager.Current.DeskDisplayLabel,
                tvDisplayLabel = string.IsNullOrWhiteSpace(PcProfileManager.Current.TvDisplayLabel) ? "TV Display" : PcProfileManager.Current.TvDisplayLabel,
                deskDisplayMatch = PcProfileManager.Current.DeskDisplayMatch,
                couchTvDisplayMatch = PcProfileManager.Current.CouchTvDisplayMatch,
                displayTierPreset = tierPresetInfo.TierPreset,
                tvName = string.IsNullOrWhiteSpace(PcProfileManager.Current.LgTvName) ? "OLED TV" : PcProfileManager.Current.LgTvName,
                primaryFilmDir = PcProfileManager.Current.PrimaryFilmDir,
                primaryGameVault = PcProfileManager.Current.PrimaryGameVault,
                peakNitsDesk4k = tierPresetInfo.PresetPeakNits ?? PcProfileManager.Current.PeakNitsDesk4k,
                peakNitsDesk480 = PcProfileManager.Current.PeakNitsDesk480,
                peakNitsTv = PcProfileManager.Current.PeakNitsTv,
                autoPowerOffTvOnDeskSwitch = PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch,
                autoCloseTvConsoleOnDeskSwitch = PcProfileManager.Current.AutoCloseTvConsoleOnDeskSwitch
            },
            flags = new
            {
                mpoDisabled,
                mpoMethod = mpoStatus.MethodLabel,
                mpoLegacyOnly = mpoStatus.LegacyOnly,
                woledTextClarity,
                gameModeActive,
                darkLightingActive,
                shaderBeamRunning,
                winKeyBlocked,
                oledGuardRunning,
                jellyfinRunning,
                kodiRunning,
                llamaRunning,
                qobuzRunning,
                esportsAuto480
            },
            network = new { lanIp, tailscaleIp },
            tv = await GetLgTvStateAsync(quickPing: true)
        };
    }

    private static bool CheckPidAlive(string pidFile)
    {
        if (!File.Exists(pidFile)) return false;
        string raw = File.ReadAllText(pidFile).Trim();
        if (!int.TryParse(raw, out int pid)) return false;
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch { return false; }
    }

    public sealed record GpuDriverGuardInfo(
        bool DriverMismatch,
        string SavedDriverVersion,
        string LiveDriverVersion,
        string ProfileName,
        bool StockFlagActive,
        string Message);

    private static DateTime _lastLiveDriverCheckUtc = DateTime.MinValue;
    private static string _cachedLiveAmdDriverVersion = "";

    public static GpuDriverGuardInfo EvaluateGpuDriverGuard(string? savedDriver, string? liveDriver, bool stockFlagActive, string profileName = "Validated")
    {
        string saved = (savedDriver ?? "").Trim();
        string live = (liveDriver ?? "").Trim();
        bool mismatch = !string.IsNullOrWhiteSpace(saved)
            && !string.IsNullOrWhiteSpace(live)
            && !string.Equals(saved, live, StringComparison.OrdinalIgnoreCase);
        string msg = mismatch
            ? $"Saved {profileName} GPU profile is stamped for AMD driver {saved}, live driver is {live}. Auto-OC is paused for stability."
            : "";
        return new GpuDriverGuardInfo(mismatch, saved, live, profileName, stockFlagActive, msg);
    }

    public static string ReadLiveAmdDiscreteDriverVersion(bool forceRefresh = false)
    {
        if (!forceRefresh && (DateTime.UtcNow - _lastLiveDriverCheckUtc).TotalSeconds < 30 && !string.IsNullOrEmpty(_cachedLiveAmdDriverVersion))
            return _cachedLiveAmdDriverVersion;

        string best = "";
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController");
            foreach (var mo in s.Get())
            {
                string name = mo["Name"]?.ToString() ?? "";
                string drv = mo["DriverVersion"]?.ToString()?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(drv)) continue;
                if (name.Contains("RX ", StringComparison.OrdinalIgnoreCase)
                    || (name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) && !name.Contains("Graphics", StringComparison.OrdinalIgnoreCase)))
                {
                    best = drv;
                    break;
                }
            }
        }
        catch { }
        _cachedLiveAmdDriverVersion = best;
        _lastLiveDriverCheckUtc = DateTime.UtcNow;
        return best;
    }

    public static GpuDriverGuardInfo GetGpuDriverGuardStatus(string? profileOverride = null, bool forceRefresh = false)
    {
        bool stockFlag = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "gpu-stock.flag"));
        bool quietFlag = File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "gpu-quiet.flag"));
        string profName = !string.IsNullOrWhiteSpace(profileOverride)
            ? profileOverride!
            : (quietFlag ? "Quiet" : "Validated");
        string jsonName = profName.Equals("Quiet", StringComparison.OrdinalIgnoreCase)
            ? "gpu-tuning-quiet.json"
            : "gpu-tuning-validated.json";
        string jsonPath = Path.Combine(ProcessRunner.GameToolsDir, jsonName);
        string savedDrv = "";
        if (File.Exists(jsonPath))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(jsonPath));
                savedDrv = node?["driver"]?.GetValue<string>()?.Trim() ?? "";
            }
            catch { }
        }
        string liveDrv = ReadLiveAmdDiscreteDriverVersion(forceRefresh);
        return EvaluateGpuDriverGuard(savedDrv, liveDrv, stockFlag, profName);
    }

    public Task<object> ApproveCurrentGpuDriverForProfilesAsync()
    {
        string liveDrv = ReadLiveAmdDiscreteDriverVersion(forceRefresh: true);
        if (string.IsNullOrWhiteSpace(liveDrv))
            return Task.FromResult<object>(new { ok = false, message = "Could not detect the active AMD discrete GPU driver version." });

        int updated = 0;
        var touched = new List<string>();
        foreach (string fname in new[] { "gpu-tuning-validated.json", "gpu-tuning-quiet.json" })
        {
            string fpath = Path.Combine(ProcessRunner.GameToolsDir, fname);
            if (!File.Exists(fpath)) continue;
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(fpath))?.AsObject();
                if (node == null) continue;
                string prevDrv = node["driver"]?.GetValue<string>()?.Trim() ?? "unknown";
                if (string.Equals(prevDrv, liveDrv, StringComparison.OrdinalIgnoreCase)) continue;
                string bakPath = $"{fpath}.bak-{Regex.Replace(prevDrv, @"[^0-9A-Za-z._-]", "_")}";
                if (!File.Exists(bakPath)) File.Copy(fpath, bakPath, overwrite: false);
                node["driver"] = liveDrv;
                node["approvedAt"] = DateTime.Now.ToString("s");
                File.WriteAllText(fpath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                updated++;
                touched.Add($"{fname} ({prevDrv} -> {liveDrv})");
            }
            catch (Exception ex)
            {
                return Task.FromResult<object>(new { ok = false, message = $"Failed updating {fname}: {ex.Message}" });
            }
        }
        _lastGpuFetch = DateTime.MinValue;
        _lastLiveDriverCheckUtc = DateTime.MinValue;
        if (updated > 0)
        {
            UnifiedChangeLedger.RecordChange("GPU Driver Guard", "Approved Tuning Driver", "mismatch", liveDrv);
            FlightRecorder.RecordEvent("GPU", "ApproveDriverGuard", string.Join("; ", touched));
        }
        return Task.FromResult<object>(new
        {
            ok = true,
            liveDriverVersion = liveDrv,
            updated,
            driverGuard = GetGpuDriverGuardStatus(forceRefresh: true),
            message = updated > 0
                ? $"Approved AMD driver {liveDrv} for {updated} saved tuning profile(s). You can now switch back to Tuned or Quiet safely."
                : $"Saved GPU tuning profiles are already stamped for AMD driver {liveDrv}."
        });
    }

    internal static string RequestedPreset(bool stock,bool quiet,bool tuned) =>
        (stock,quiet,tuned) switch
        {
            (true,false,false) => "Stock",
            (false,true,false) => "Quiet",
            (false,false,true) => "Tuned",
            _ => "Unconfirmed"
        };

    internal static string RestorePausePath => Path.Combine(ProcessRunner.GameToolsDir,"gpu-restore-paused.flag");
    internal static bool RestorePaused => Path.Exists(RestorePausePath);

    public string GetCurrentGpuProfile() => RestorePaused ? "Unconfirmed" : RequestedPreset(
        File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "gpu-stock.flag")),
        File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "gpu-quiet.flag")),
        File.Exists(Path.Combine(ProcessRunner.GameToolsDir, "gpu-tuned.flag")));

    private static void SaveGpuPreference(string mode)
    {
        // Commit the new preference before deleting the prior one. If cleanup
        // fails, conflicting flags conservatively disable automatic restores.
        AtomicJsonStore.WriteText(Path.Combine(ProcessRunner.GameToolsDir,"gpu-"+mode.ToLowerInvariant()+".flag"),"1");
        foreach (var name in new[] {"Stock","Quiet","Tuned"})
        {
            var flag=Path.Combine(ProcessRunner.GameToolsDir,"gpu-"+name.ToLowerInvariant()+".flag");
            if(name!=mode) File.Delete(flag);
        }
    }

    internal static ExecResult SaveNvidiaPreference(string mode,int watts,string gpu,Action<string> save)
    {
        string applied=$"The NVIDIA driver applied the '{mode}' power limit ({watts} W) on {gpu}.";
        try { save(mode); }
        catch(Exception ex)
        {
            return new ExecResult(-1,"",$"{applied} The preference could not be saved. Check local storage. {ex.Message}",0);
        }
        return new ExecResult(0,applied,"",0);
    }

    internal static string TuningBlock(TuningHealth.Snapshot health,OverlayLiveSnapshot? live,long now)
    {
        if (health.Whea.Count>0 || health.UnexpectedShutdown.Count>0 || health.DisplayReset.Count>0)
            return "A hardware event, unexpected shutdown or display reset was logged in the last 24 hours. Review PC health before tuning.";
        if (health.Whea.Count is null || health.UnexpectedShutdown.Count is null || health.DisplayReset.Count is null)
            return "Windows System event history is unavailable. Check access to the System log before tuning.";
        if (live==null || live.SampledAtTick<=0 || now-live.SampledAtTick is <0 or >2500 || live.GpuTemp is not (>0 and <80)
            || live.GpuHotSpot>=90 || live.GpuMemTemp>=94 || live.WheaErrors>0)
            return "Fresh, cool GPU readings are required before tuning. Check the live sensors in Performance.";
        return "";
    }

    private static readonly SemaphoreSlim GpuProfileGate = new(1,1);

    public Task<ExecResult> SetGpuProfileAsync(string mode, bool fromAutomation = false, bool captureUndo = true) =>
        SetGpuProfileAsync(mode,fromAutomation,captureUndo,expectedCurrent:null);

    internal static bool MatchesGpuPreference(string? expectedCurrent, string current) =>
        expectedCurrent is null || expectedCurrent is ("Stock" or "Quiet" or "Tuned") && expectedCurrent==current;

    public async Task<ExecResult> SetGpuProfileAsync(string mode, bool fromAutomation, bool captureUndo, string? expectedCurrent)
    {
        // Mode: Tuned | Quiet | Stock
        if (mode is not ("Tuned" or "Quiet" or "Stock")) return new ExecResult(-1, "", "Unknown GPU preset.", 0);
        if (PcProfileManager.LocalOnly) return new ExecResult(-1,"","GPU changes are disabled in isolated sessions.",0);
        // A pending automatic request must not run after a manual override.
        if (fromAutomation)
        {
            if (!await GpuProfileGate.WaitAsync(0))
                return new ExecResult(-1,"","Another GPU request is in progress. Retry after it finishes.",0);
        }
        else await GpuProfileGate.WaitAsync();
        try
        {
            if (fromAutomation && RestorePaused)
                return new ExecResult(-1,"","Automatic GPU restore is paused after a Stock request. Select a profile manually to resume.",0);
            string previous=GetCurrentGpuProfile();
            if (!MatchesGpuPreference(expectedCurrent,previous))
                return new ExecResult(-1,"","The GPU preference changed or is unconfirmed. Review it again before switching.",0);
            if (fromAutomation && mode!="Stock" && previous is not ("Tuned" or "Quiet"))
                return new ExecResult(-1,"","Automatic tuning requires an explicit Quiet or Tuned preference.",0);
            var result=await ApplyGpuProfileAsync(mode,fromAutomation,captureUndo,previous);
            if (result.Ok)
            {
                if (!fromAutomation) NativeAutomationWatchersService.NotifyManualGpuProfileSwitch(mode);
                UnifiedChangeLedger.RecordChange("GPU Profile", "GPU profile preference", previous, mode,
                    previous=="Quiet" ? "gpu_safe_quiet" : "");
            }
            return result;
        }
        finally { GpuProfileGate.Release(); }
    }

    private async Task<ExecResult> ApplyGpuProfileAsync(string mode,bool fromAutomation,bool captureUndo,string prevProfile)
    {
        if (mode!="Stock")
        {
            var health=await Task.Run(TuningHealth.Read);
            string block=TuningBlock(health,_gameOverlay?.GetLiveSnapshot(),Environment.TickCount64);
            if (block.Length!=0) return new ExecResult(-1,"",block,0);
        }
        if (!fromAutomation && captureUndo)
        {
            try { _undoSvc?.CapturePreSwitchSnapshot($"GPU Profile -> {mode}"); } catch { }
        }
        FlightRecorder.RecordEvent("GPU", "SetGpuProfile", $"Switching GPU profile: {prevProfile} -> {mode}",
            string.Equals(mode, "Tuned", StringComparison.OrdinalIgnoreCase) ? "high-power" : "");
        string gpu = DetectPrimaryGpuName();
        if (mode=="Stock" && !fromAutomation && (gpu.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase) ||
            gpu.Contains("6950 XT",StringComparison.OrdinalIgnoreCase)))
        {
            // Cover missing helper scripts, NVIDIA utility failures and timeouts
            // before the driver helper has acquired its own lock.
            try { AtomicJsonStore.WriteText(RestorePausePath,"1"); }
            catch(Exception ex)
            {
                return new ExecResult(-1,"",$"Could not pause automatic restore. No GPU change attempted. {ex.Message}",0);
            }
        }
        if (gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            // NVIDIA NVML / nvidia-smi power profile support
            try
            {
                var q = await _runner.RunProcessAsync("nvidia-smi", new[] { "--query-gpu=power.default_limit,power.min_limit,power.max_limit", "--format=csv,noheader,nounits" }, 4000);
                if (q.ExitCode == 0 && !string.IsNullOrWhiteSpace(q.StdOut))
                {
                    var parts = q.StdOut.Split(',').Select(s => double.TryParse(s.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0).ToArray();
                    if (parts.Length == 3 && Array.TrueForAll(parts,double.IsFinite) && parts[1] > 0 &&
                        parts[1]<=parts[0] && parts[0]>40 && parts[0]<=parts[2])
                    {
                        int targetWatts = mode.Equals("Quiet", StringComparison.OrdinalIgnoreCase)
                            ? (int)Math.Max(parts[1], Math.Round(parts[0] * 0.80))
                            : (mode.Equals("Tuned", StringComparison.OrdinalIgnoreCase) ? (int)Math.Min(parts[2], Math.Round(parts[0] * 1.05)) : (int)Math.Round(parts[0]));
                        var plRes = await _runner.RunProcessAsync("nvidia-smi", new[] { "-i", "0", "-pl", targetWatts.ToString() }, 5000);
                        if (plRes.ExitCode == 0)
                        {
                            return SaveNvidiaPreference(mode,targetWatts,gpu,selected =>
                            {
                                SaveGpuPreference(selected);
                                if (!fromAutomation) File.Delete(RestorePausePath);
                            });
                        }
                        return new ExecResult(-1, "", $"The driver declined the {targetWatts} W request. Check the NVIDIA utility. No preference saved.", 0);
                    }
                }
            }
            catch (Exception ex) { return new ExecResult(-1,"",$"The NVIDIA power limit request could not be verified. {ex.Message}",0); }
            return new ExecResult(-1,"","Could not read one valid NVIDIA power limit range. No preference saved.",0);
        }
        if (!gpu.Contains("AMD", StringComparison.OrdinalIgnoreCase) && !gpu.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return new ExecResult(-1, "", $"Direct hardware voltage/power profiles apply to AMD Radeon & NVIDIA GeForce GPUs (detected: {gpu}).", 0);

        // SAFETY GUARD: Set-GpuProfile.ps1 applies RX 6950 XT silicon-specific clocks/voltages (347W / 2718 MHz / 1075 mV).
        // On any other AMD Radeon GPU (RX 6600, RX 7800 XT, RX 9070 XT, Radeon 780M iGPU), persist preference flags safely without touching silicon voltages!
        if (!gpu.Contains("6950 XT", StringComparison.OrdinalIgnoreCase))
        {
            if (fromAutomation || RestorePaused)
                return new ExecResult(-1,"","This adapter requires the vendor utility. No GPU settings were verified.",0);
            SaveGpuPreference(mode);
            return new ExecResult(0, $"Saved '{mode}' preference for {gpu}. This adapter requires the vendor utility for actual driver changes.", "", 0);
        }

        if (mode!="Stock" && GpuTuningReadback.Read()==null)
            return new ExecResult(-1,"","Could not verify an unambiguous supported adapter and driver table. No preset applied.",0);
        // Driver-mismatch safety guard: never apply an OC/undervolt table saved for a different AMD driver version
        if (!mode.Equals("Stock", StringComparison.OrdinalIgnoreCase))
        {
            var guard = GetGpuDriverGuardStatus(mode.Equals("Quiet", StringComparison.OrdinalIgnoreCase) ? "Quiet" : "Validated", forceRefresh: true);
            if (guard.DriverMismatch)
            {
                return new ExecResult(-1, "", $"Driver mismatch safety guard: {guard.Message} Click 'Approve Current Driver' (only after verifying stability) or stay on Stock.", 0);
            }
        }

        var args = new List<string> { "-Mode", mode, "-NoWindow" };
        if (fromAutomation) args.Add("-FromAutomation");
        var res = await _runner.RunPsScriptAsync(
            Path.Combine(ProcessRunner.GameToolsDir, "Set-GpuProfile.ps1"),
            args,
            20000, true, $"GPU Profile -> {mode}");
        _lastGpuFetch = DateTime.MinValue;
        return res;
    }

    // --- ASUS XG32UCWMG HARDWARE DDC/CI LIVE READ & WRITE ---
    public async Task<object> GetAsusOledHardwareRegistersAsync()
    {
        var props = new[]
        {
            "FrameRateBoost", "OledUniformBrightness", "OledOuterDimming", "OledGlobalDimming", "OledScreenDimming",
            "PowerIndicator", "ProximityDistance", "ProximityScreenOffTime", "Crosshair", "ShadowBoost", "FPS",
            "GameVisual", "Brightness", "Contrast", "ColorTemp"
        };
        var dict = new Dictionary<string, int?>();
        foreach (var p in props)
        {
            dict[p] = await _runner.GetOledDdcAsync(p);
        }
        return dict;
    }

    public Task<bool> SetAsusOledRegisterAsync(string prop, int value) => _runner.SetOledDdcAsync(prop, value);

    // --- PER-MONITOR DISPLAY WHITE POINT (AMD ADL2 4000K-10000K WITH DDC/CI FALLBACK) ---
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr AdlColorAllocFn(int size);
    private static readonly AdlColorAllocFn AdlColorAlloc = Marshal.AllocHGlobal;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct AdlColorAdapterInfo
    {
        public int Size, AdapterIndex;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Udid;
        public int BusNumber, DeviceNumber, FunctionNumber, VendorId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AdapterName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DisplayName;
        public int Present, Exist;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DriverPath;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DriverPathExt;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string PnpString;
        public int OsDisplayIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdlColorDisplayId { public int LogIdx, PhysIdx, LogAdp, PhysAdp; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct AdlColorDisplayInfo
    {
        public AdlColorDisplayId Id;
        public int Ctrl;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Mfg;
        public int Type, OutType, Conn, Mask, Val;
    }

    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Main_Control_Create(AdlColorAllocFn cb, int enumConnected, out IntPtr ctx);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr ctx, IntPtr info, int size);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Display_DisplayInfo_Get(IntPtr ctx, int adp, out int num, out IntPtr info, int force);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Display_ColorTemperatureSource_Set(IntPtr ctx, int adp, int disp, int src);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Display_Color_Get(IntPtr ctx, int adp, int disp, int colorType, out int cur, out int def, out int min, out int max, out int step);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Display_Color_Set(IntPtr ctx, int adp, int disp, int colorType, int val);

    public static int MapKelvinToDdcColorTempPreset(int kelvin)
    {
        if (kelvin <= 4400) return 3;  // 4000K
        if (kelvin <= 5700) return 4;  // 5000K
        if (kelvin <= 6900) return 5;  // 6500K (D65)
        if (kelvin <= 7800) return 6;  // 7500K (Crisp Cool)
        if (kelvin <= 8700) return 7;  // 8200K
        if (kelvin <= 9600) return 8;  // 9300K
        return 9;                      // 10000K
    }

    private static string ColorTempFilePath => Path.Combine(ProcessRunner.GameToolsDir, "oled-color-temp.txt");

    private static int ReadSavedDeskColorTempKelvin()
    {
        try
        {
            if (File.Exists(ColorTempFilePath))
            {
                string raw = File.ReadAllText(ColorTempFilePath).Trim();
                if (int.TryParse(raw, out int k) && k is >= 4000 and <= 10000) return k;
            }
        }
        catch { }
        return 6500;
    }

    private static (bool Supported, int? LiveKelvin, int Applied, int Already, string MonitorName) QueryOrApplyAmdDeskColorTemp(int? targetKelvin)
    {
        IntPtr ctx = IntPtr.Zero;
        try
        {
            if (ADL2_Main_Control_Create(AdlColorAlloc, 1, out ctx) != 0 || ctx == IntPtr.Zero)
                return (false, null, 0, 0, "");
            if (ADL2_Adapter_NumberOfAdapters_Get(ctx, out int n) != 0 || n <= 0)
                return (false, null, 0, 0, "");
            int aiSz = Marshal.SizeOf<AdlColorAdapterInfo>();
            IntPtr aiBuf = Marshal.AllocHGlobal(aiSz * n);
            try
            {
                if (ADL2_Adapter_AdapterInfo_Get(ctx, aiBuf, aiSz * n) != 0)
                    return (false, null, 0, 0, "");
                int diSz = Marshal.SizeOf<AdlColorDisplayInfo>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var busTried = new HashSet<int>();
                bool supported = false;
                int? firstLive = null;
                int applied = 0, already = 0;
                string firstName = "";

                for (int pass = 0; pass < 2; pass++)
                {
                    for (int i = 0; i < n; i++)
                    {
                        var ai = Marshal.PtrToStructure<AdlColorAdapterInfo>(IntPtr.Add(aiBuf, i * aiSz));
                        if (ai.Present == 0) continue;
                        bool isDiscrete = (ai.AdapterName ?? "").IndexOf("Graphics", StringComparison.OrdinalIgnoreCase) < 0;
                        if ((pass == 0 && !isDiscrete) || (pass == 1 && isDiscrete)) continue;
                        if (!busTried.Add(ai.BusNumber)) continue;

                        if (ADL2_Main_Control_Create(AdlColorAlloc, 1, out IntPtr subCtx) != 0 || subCtx == IntPtr.Zero) continue;
                        try
                        {
                            if (ADL2_Display_DisplayInfo_Get(subCtx, ai.AdapterIndex, out int num, out IntPtr diPtr, 0) != 0 || diPtr == IntPtr.Zero) continue;
                            try
                            {
                                for (int j = 0; j < num; j++)
                                {
                                    var di = Marshal.PtrToStructure<AdlColorDisplayInfo>(IntPtr.Add(diPtr, j * diSz));
                                    if ((di.Val & 3) != 3 || di.Id.LogAdp < 0) continue;
                                    string dName = di.Name ?? "";
                                    if (dName.Contains("TV", StringComparison.OrdinalIgnoreCase) || dName.Contains("SSCR", StringComparison.OrdinalIgnoreCase)) continue;
                                    if (!seen.Add($"{di.Id.LogAdp}:{di.Id.LogIdx}")) continue;

                                    if (ADL2_Display_Color_Get(subCtx, di.Id.LogAdp, di.Id.LogIdx, 16, out int cur, out _, out _, out _, out _) != 0) continue;
                                    supported = true;
                                    if (!firstLive.HasValue) { firstLive = cur; firstName = dName; }

                                    if (targetKelvin.HasValue)
                                    {
                                        if (cur == targetKelvin.Value) { already++; continue; }
                                        ADL2_Display_ColorTemperatureSource_Set(subCtx, di.Id.LogAdp, di.Id.LogIdx, 64);
                                        if (ADL2_Display_Color_Set(subCtx, di.Id.LogAdp, di.Id.LogIdx, 16, targetKelvin.Value) == 0)
                                        {
                                            applied++;
                                            if (firstName == dName) firstLive = targetKelvin.Value;
                                        }
                                    }
                                }
                            }
                            finally { Marshal.FreeHGlobal(diPtr); }
                        }
                        finally { ADL2_Main_Control_Destroy(subCtx); }
                    }
                }
                return (supported, firstLive, applied, already, firstName);
            }
            finally { Marshal.FreeHGlobal(aiBuf); }
        }
        catch (DllNotFoundException)
        {
            return (false, null, 0, 0, "");
        }
        catch
        {
            return (false, null, 0, 0, "");
        }
        finally
        {
            if (ctx != IntPtr.Zero) try { ADL2_Main_Control_Destroy(ctx); } catch { }
        }
    }

    public Task<object> GetDeskColorTempStatusAsync()
    {
        int savedK = ReadSavedDeskColorTempKelvin();
        var adl = QueryOrApplyAmdDeskColorTemp(targetKelvin: null);
        return Task.FromResult<object>(new
        {
            ok = true,
            savedKelvin = savedK,
            liveKelvin = adl.LiveKelvin,
            adlSupported = adl.Supported,
            monitorName = adl.MonitorName
        });
    }

    public async Task<object> SetDeskColorTempAsync(int kelvin)
    {
        int targetK = kelvin <= 0 ? 6500 : Math.Clamp((int)(Math.Round(kelvin / 100.0) * 100), 4000, 10000);
        try
        {
            Directory.CreateDirectory(ProcessRunner.GameToolsDir);
            await File.WriteAllTextAsync(ColorTempFilePath, targetK.ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
        }
        catch { }

        var adl = QueryOrApplyAmdDeskColorTemp(targetK);
        if (adl.Supported && (adl.Applied > 0 || adl.Already > 0))
        {
            _runner.Log("White Point", $"Desk OLED ({adl.MonitorName}) -> {targetK}K via AMD ADL2 (applied={adl.Applied}, already={adl.Already})");
            return new
            {
                ok = true,
                savedKelvin = targetK,
                liveKelvin = adl.LiveKelvin ?? targetK,
                adlSupported = true,
                monitorName = adl.MonitorName,
                method = "AMD ADL2",
                message = $"Desk display white point set to {targetK}K via AMD ADL2 (TV untouched)."
            };
        }

        int ddcPreset = MapKelvinToDdcColorTempPreset(targetK);
        bool ddcOk = await _runner.SetOledDdcAsync("ColorTemp", ddcPreset);
        return new
        {
            ok = ddcOk,
            savedKelvin = targetK,
            liveKelvin = ddcOk ? targetK : (int?)null,
            adlSupported = false,
            monitorName = "",
            method = ddcOk ? "DDC/CI" : "saved",
            message = ddcOk
                ? $"Desk display ColorTemp preset updated to ~{targetK}K via DDC/CI."
                : $"Saved {targetK}K preference (AMD ADL2 not available on this GPU; adjust Color Temp in monitor OSD if HDR-locked)."
        };
    }

    public async Task<object> SwitchDisplayModeAsync(string mode, bool? powerOffTvOverride = null)
    {
        bool powerOff = powerOffTvOverride ?? PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch;
        var res = await NativeDisplaySwitchHelper.ToggleOrSwitchAsync(mode, powerOff, _runner, _audioMic, _hdrGuard);
        if(!OccasionsAndEncyclopediaService.StepAccepted(res))return res;
        try
        {
            var disp = NativeDisplaySwitchHelper.GetActiveDisplayInfo();
            if (!string.IsNullOrWhiteSpace(disp.ActiveNames))
            {
                foreach (var mon in disp.ActiveNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    _devices?.ApplySavedDevicePreferencesIfConfigured(mon);
            }

            int pcPort = LoadLgTvExtConfig().PcHdmiPort;
            if (pcPort is >= 1 and <= 4 && disp.Mode is "TV" or "Dual" or "Clone")
            {
                _ = AutoSwitchLgTvPcHdmiOnWakeAsync(pcPort);
            }
        }
        catch { }
        return res;
    }

    public async Task<object> ToggleSystemFeatureAsync(string feature, JsonElement? payload = null)
    {
        switch (feature)
        {
            case "switchDisplay":
            {
                string mode = payload?.TryGetProperty("mode", out var m) == true ? (m.GetString() ?? "Toggle") : "Toggle";
                bool skipUndo = payload?.TryGetProperty("skipUndoCapture", out var su) == true && su.ValueKind == JsonValueKind.True;
                if (!skipUndo)
                {
                    try { _undoSvc?.CapturePreSwitchSnapshot($"Display Switch -> {mode}"); } catch { }
                }
                bool? explicitPowerOff = payload?.TryGetProperty("powerOffTv", out var pEl) == true &&
                                         (pEl.ValueKind == JsonValueKind.True || pEl.ValueKind == JsonValueKind.False)
                    ? pEl.GetBoolean()
                    : null;
                return await SwitchDisplayModeAsync(mode, explicitPowerOff);
            }
            case "tvSwitchPrefs":
            {
                if (payload.HasValue)
                {
                    if (payload.Value.TryGetProperty("autoPowerOffTvOnDeskSwitch", out var ap) &&
                        (ap.ValueKind == JsonValueKind.True || ap.ValueKind == JsonValueKind.False))
                        PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch = ap.GetBoolean();
                    if (payload.Value.TryGetProperty("autoCloseTvConsoleOnDeskSwitch", out var ac) &&
                        (ac.ValueKind == JsonValueKind.True || ac.ValueKind == JsonValueKind.False))
                        PcProfileManager.Current.AutoCloseTvConsoleOnDeskSwitch = ac.GetBoolean();
                    PcProfileManager.Save(PcProfileManager.Current);
                }
                return new
                {
                    ok = true,
                    autoPowerOffTvOnDeskSwitch = PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch,
                    autoCloseTvConsoleOnDeskSwitch = PcProfileManager.Current.AutoCloseTvConsoleOnDeskSwitch,
                    message = $"Saved TV switch preferences (Auto Power-Off TV on Desk Switch = {(PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch ? "ON" : "OFF")}, Auto-Close 10-Foot Console on Desk = {(PcProfileManager.Current.AutoCloseTvConsoleOnDeskSwitch ? "ON" : "OFF")})."
                };
            }
            case "dualMode":
            case "monitorDualMode":
            {
                string mode = payload?.TryGetProperty("mode", out var m) == true ? (m.GetString() ?? "Toggle") : "Toggle";
                bool skipUndo = payload?.TryGetProperty("skipUndoCapture", out var su) == true && su.ValueKind == JsonValueKind.True;
                if (!skipUndo)
                {
                    try { _undoSvc?.CapturePreSwitchSnapshot($"Monitor Dual-Mode -> {mode}"); } catch { }
                }
                return await NativeDisplaySwitchHelper.ToggleMonitorDualModeAsync(mode, _runner, _hdrGuard);
            }
            case "windowsHdr":
            {
                string state = payload?.TryGetProperty("state", out var s) == true ? (s.GetString() ?? "Toggle") : "Toggle";
                string disp = payload?.TryGetProperty("display", out var d) == true ? (d.GetString() ?? "*") : "*";
                var nativeHdr = NativeDisplaySwitchHelper.ControlWindowsHdrNative(state, disp);
                if (nativeHdr.Ok)
                {
                    _runner.Log("Windows HDR", nativeHdr.Message);
                    return new { ok = true, enabledCount = nativeHdr.EnabledCount, supportedCount = nativeHdr.SupportedCount, displays = nativeHdr.Displays, message = nativeHdr.Message };
                }
                string hdrPs1 = Path.Combine(ProcessRunner.GameToolsDir, "Set-Hdr.ps1");
                if (File.Exists(hdrPs1))
                {
                    var res = await _runner.RunPsScriptAsync(hdrPs1, new[] { "-State", state, "-Display", disp }, 15000, true, $"Windows HDR -> {state}");
                    return new { ok = res.Ok, message = res.Combined };
                }
                return new { ok = false, displays = nativeHdr.Displays, message = nativeHdr.Message };
            }
            case "hdrScreenshot":
            {
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Save-HdrScreenshot.ps1"),
                    null, 15000, true, "Capture 4K ACES HDR-to-SDR Screenshot");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "woledTextClarity":
            {
                bool enable = payload?.TryGetProperty("enable", out var e) == true && e.GetBoolean();
                var args = enable ? Array.Empty<string>() : new[] { "-Restore" };
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-OledTextClarity.ps1"),
                    args, 10000, true, $"WOLED Grayscale Text Clarity -> {(enable ? "ON" : "Stock ClearType")}");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "crtClarity":
            {
                bool enable = payload?.TryGetProperty("enable", out var e) == true && e.GetBoolean();
                string script = Path.Combine(ProcessRunner.GameToolsDir, enable ? "Start-CrtClarity.ps1" : "Stop-CrtClarity.ps1");
                var args = enable ? new[] { "-Yes" } : Array.Empty<string>();
                var res = await _runner.RunPsScriptAsync(script, args, 40000, true, $"480 Hz CRT ShaderBeam -> {(enable ? "ON" : "OFF")}");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "dynamicLighting":
            {
                string mode = payload?.TryGetProperty("mode", out var m) == true ? (m.GetString() ?? "Game") : "Game";
                if (mode == "Custom" && payload.HasValue)
                {
                    int brightness = payload.Value.TryGetProperty("brightness", out var b) ? Math.Clamp(b.GetInt32(), 0, 100) : 15;
                    string hex = payload.Value.TryGetProperty("hexColor", out var c) ? (c.GetString() ?? "#E07828").TrimStart('#') : "E07828";
                    if (hex.Length == 6)
                    {
                        uint r = Convert.ToUInt32(hex[..2], 16);
                        uint g = Convert.ToUInt32(hex.Substring(2, 2), 16);
                        uint bl = Convert.ToUInt32(hex.Substring(4, 2), 16);
                        uint aabbggrr = 0xFF000000u | (bl << 16) | (g << 8) | r;
                        using var lk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
                        lk.SetValue("Brightness", brightness, RegistryValueKind.DWord);
                        lk.SetValue("UseSystemAccentColor", 0, RegistryValueKind.DWord);
                        lk.SetValue("EffectType", 0, RegistryValueKind.DWord);
                        lk.SetValue("Color", unchecked((int)aabbggrr), RegistryValueKind.DWord);
                        _runner.Log("Lighting", $"Custom RGB Bias Lighting -> #{hex} @ {brightness}%");
                        return new { ok = true, message = $"Applied custom RGB #{hex} at {brightness}% via Windows Dynamic Lighting (compatible devices only)." };
                    }
                }
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-DynamicLighting.ps1"),
                    new[] { "-Mode", mode }, 10000, true, $"Dynamic RGB Lighting -> {mode}");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "gameMode":
                _runner.LaunchDetached("ms-settings:gaming-gamemode");
                return new {ok=true,message="Requested Windows Game Mode settings. Choose the Windows setting there. UCC left running apps and system updates alone."};
            case "winKeyBlock":
            {
                bool enable = payload?.TryGetProperty("enable", out var e) == true && e.GetBoolean();
                string script = Path.Combine(ProcessRunner.GameToolsDir, "Block-WinKey.ps1");
                if (enable)
                {
                    _runner.LaunchDetached("conhost.exe", $"--headless \"{ProcessRunner.PsExe}\" -NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{script}\"");
                    await Task.Delay(600);
                    return new { ok = true, message = "Win-Key Game Blocker started (auto-disables if anti-cheat runs)." };
                }
                else
                {
                    var res = await _runner.RunPsScriptAsync(script, new[] { "-Stop" }, 8000, true, "Stop Win-Key Blocker");
                    return new { ok = res.Ok, message = res.Combined };
                }
            }
            case "oledIdleGuard":
            {
                string action = payload?.TryGetProperty("action", out var a) == true ? (a.GetString() ?? "TestNow") : "TestNow";
                if (_watchers.IsNativeModeActive && _watchers.IsOledLoopAlive)
                {
                    if (action == "TestNow")
                        return _watchers.RequestOledPreview();
                    if (action == "Stop")
                    {
                        _watchers.SetOledShieldState(false);
                        return new { ok = true, message = "Native OLED 0-Nit Burn-In Shield paused." };
                    }
                    int secsN = payload?.TryGetProperty("seconds", out var sn) == true ? Math.Clamp(sn.GetInt32(), 30, 3600) : 240;
                    _watchers.SetOledShieldState(true, secsN);
                    return new { ok = true, message = $"Native OLED 0-Nit Burn-In Shield active ({secsN}s timeout; cinema/audio protected)." };
                }
                string script = Path.Combine(ProcessRunner.GameToolsDir, "Start-OledIdleGuard.ps1");
                if (action == "TestNow")
                {
                    var res = await _runner.RunPsScriptAsync(script, new[] { "-TestNow" }, 10000, true, "Preview 0-Nit OLED Curtain");
                    return new { ok = res.Ok, message = "Previewed 0-nit OLED Burn-In Shield for 2.5s." };
                }
                if (action == "Stop")
                {
                    var res = await _runner.RunPsScriptAsync(script, new[] { "-Stop" }, 8000, true, "Stop OLED Idle Guard");
                    return new { ok = res.Ok, message = res.Combined };
                }
                int secs = payload?.TryGetProperty("seconds", out var s) == true ? Math.Clamp(s.GetInt32(), 60, 3600) : 240;
                await _runner.RunPsScriptAsync(script, new[] { "-Stop" }, 6000, false);
                _runner.LaunchDetached("conhost.exe", $"--headless \"{ProcessRunner.PsExe}\" -NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{script}\" -IdleSeconds {secs}");
                await Task.Delay(600);
                return new { ok = true, message = $"OLED 0-Nit Idle Burn-In Shield active ({secs}s timeout; cinema/audio protected)." };
            }
            case "esportsAuto480":
            {
                bool enable = payload?.TryGetProperty("enable", out var e) == true && e.GetBoolean();
                _watchers.SetEsportsAuto480Enabled(enable);
                _runner.Log("Esports 480Hz", $"Auto 1080p @ 480 Hz Switch -> {(enable ? "ENABLED" : "DISABLED")}");
                return new { ok = true, message = $"Automatic 1080p @ 480 Hz Esports Switching {(enable ? "Enabled" : "Disabled")}." };
            }
            case "cpuAffinityShield":
            {
                bool enable = payload?.TryGetProperty("enable", out var e) == true && e.GetBoolean();
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Set-CpuAffinityShield.ps1"),
                    new[] { "-Mode", enable ? "On" : "Off" }, 10000, true, $"Core-5 Background Affinity Shield -> {(enable ? "ON" : "OFF")}");
                return new { ok = res.Ok, message = res.Combined };
            }
            case "iGpuOffload":
            {
                bool enable = payload?.TryGetProperty("enable", out var e) == true && e.GetBoolean();
                var res = await _runner.RunPsScriptAsync(Path.Combine(ProcessRunner.GameToolsDir, "Sync-iGpuOffload.ps1"),
                    new[] { "-Mode", enable ? "Apply" : "Undo" }, 15000, true, $"Integrated iGPU App Offload -> {(enable ? "APPLIED" : "REVERTED")}");
                return new { ok = res.Ok, message = res.Combined };
            }
            default:
                return new { ok = false, message = $"Unknown feature: {feature}" };
        }
    }

    // --- 48" LG C1 OLED TV & LGTV COMPANION ZERO-UAC BOOT / MULTI-TV / EXTENDED REMOTE CONTROL ---
    private bool _lastTvReachable;
    private DateTime _lastTvPingUtc = DateTime.MinValue;
    private int _tvPingInFlight;

    private sealed class LgTvCompanionExtConfig
    {
        public int PcHdmiPort { get; set; } = 0; // 0 = auto/unset, 1..4 = HDMI_1..HDMI_4
        public string SelectedDeviceId { get; set; } = "Device1";
        public string UpdatedAtUtc { get; set; } = "";
    }

    private sealed record LgCompanionDeviceEntry(
        string Id,
        int Index,
        string Name,
        string Ip,
        string Mac,
        bool Enabled,
        bool Paired,
        string SessionKey,
        bool SafeHdmiPowerOff,
        int HdmiInputNumber);

    private static string LgTvExtConfigPath =>
        Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "lgtv-companion-ext.json");

    private static LgTvCompanionExtConfig LoadLgTvExtConfig() =>
        AtomicJsonStore.ReadJsonOrDefault(LgTvExtConfigPath, UccJson.WebIndented, () => new LgTvCompanionExtConfig());

    private static void SaveLgTvExtConfig(LgTvCompanionExtConfig cfg)
    {
        cfg.UpdatedAtUtc = DateTime.UtcNow.ToString("O");
        try { AtomicJsonStore.WriteJson(LgTvExtConfigPath, cfg, UccJson.WebIndented); }
        catch { }
    }

    private static List<LgCompanionDeviceEntry> ReadAllLgCompanionDevices(out JsonObject? lgGlobalNode)
    {
        lgGlobalNode = null;
        var list = new List<LgCompanionDeviceEntry>();
        if (!File.Exists(LgConfigPath)) return list;

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(LgConfigPath)) as JsonObject;
            if (root == null) return list;
            lgGlobalNode = root["LGTV Companion"] as JsonObject;

            var matches = new List<(int Index, string Key, JsonObject Node)>();
            foreach (var kv in root)
            {
                if (kv.Value is not JsonObject devObj) continue;
                var m = Regex.Match(kv.Key, @"^Device(\d+)$", RegexOptions.IgnoreCase);
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out int idx)) continue;
                matches.Add((idx, kv.Key, devObj));
            }

            foreach (var (idx, key, dev) in matches.OrderBy(x => x.Index))
            {
                try
                {
                    string devName = dev["Name"]?.ToString() ?? $"LG OLED TV {idx}";
                    string devIp = dev["IP"]?.ToString() ?? "";
                    string devMac = dev["MAC"]?[0]?.ToString() ?? "";
                    string? arpIp = NativeDisplaySwitchHelper.TryFindIpForMacInArp(devMac);
                    if (!string.IsNullOrWhiteSpace(arpIp)) devIp = arpIp;

                    bool enabled = bool.TryParse(dev["Enabled"]?.ToString(), out bool enVal) && enVal;
                    string sessionKey = dev["SessionKey"]?.ToString() ?? "";
                    bool paired = !string.IsNullOrWhiteSpace(sessionKey);
                    bool safeHdmi = bool.TryParse(dev["CheckHdmiInputWhenPoweringOff"]?.ToString(), out bool shVal) && shVal;
                    int hdmiIn = 0;
                    foreach (var hKey in new[] { "OnlyTurnOffIfCurrentHDMIInputNumberIs", "SourceHdmiInput", "HDMIinput" })
                    {
                        if (int.TryParse(dev[hKey]?.ToString(), out int parsedH) && parsedH is >= 1 and <= 4)
                        {
                            hdmiIn = parsedH;
                            break;
                        }
                    }

                    list.Add(new LgCompanionDeviceEntry(
                        key, idx, devName, devIp, devMac, enabled, paired, sessionKey, safeHdmi, hdmiIn));
                }
                catch { }
            }
        }
        catch { }

        return list;
    }

    private static string? ResolveLgTvCliExe()
    {
        string?[] candidates =
        {
            ProcessRunner.LgTvCli,
            UniversalPlatformResolver.ResolveToolExe("lgtvcli"),
            Path.Combine(UniversalPlatformResolver.ProgramFilesDir, @"LGTV Companion\LGTVcli.exe"),
            Path.Combine(ProcessRunner.GameToolsDir, @"LGTVCompanion\LGTVcli.exe")
        };
        return candidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
    }

    private static (LgCompanionDeviceEntry Target, int TotalDeviceCount) ResolveTargetLgDevice(string? deviceId = null)
    {
        var all = ReadAllLgCompanionDevices(out _);
        if (all.Count > 0)
        {
            string want = string.IsNullOrWhiteSpace(deviceId) ? LoadLgTvExtConfig().SelectedDeviceId : deviceId.Trim();
            var match = all.FirstOrDefault(d =>
                d.Id.Equals(want, StringComparison.OrdinalIgnoreCase)
                || d.Name.Equals(want, StringComparison.OrdinalIgnoreCase))
                ?? all[0];
            return (match, all.Count);
        }

        var (fallbackIp, fallbackMac) = RefreshLgTvIpFromMac();
        string fallbackName = string.IsNullOrWhiteSpace(PcProfileManager.Current.LgTvName) ? "LG OLED TV" : PcProfileManager.Current.LgTvName;
        return (new LgCompanionDeviceEntry("Device1", 1, fallbackName, fallbackIp, fallbackMac, false, false, "", false, 1), 0);
    }

    public async Task<object> GetLgTvStateAsync(bool quickPing = false)
    {
        bool deviceEnabled = false;
        bool adhereDisplayTopology = true;
        bool keepTopologyOnBoot = true;
        bool safeHdmiPowerOff = false;
        bool blankWhenIdle = false;
        int blankIdleMin = 10;
        string ip = PcProfileManager.Current.LgTvIp;
        string mac = PcProfileManager.Current.LgTvMac;
        string name = string.IsNullOrWhiteSpace(PcProfileManager.Current.LgTvName) ? "LG OLED TV" : PcProfileManager.Current.LgTvName;
        bool paired = false;

        var extCfg = LoadLgTvExtConfig();
        var allDevices = ReadAllLgCompanionDevices(out var lg);
        var d1 = allDevices.FirstOrDefault(d => d.Id.Equals("Device1", StringComparison.OrdinalIgnoreCase))
              ?? allDevices.FirstOrDefault();

        if (d1 != null)
        {
            deviceEnabled = d1.Enabled;
            safeHdmiPowerOff = d1.SafeHdmiPowerOff;
            if (!string.IsNullOrWhiteSpace(d1.Ip)) ip = d1.Ip;
            if (!string.IsNullOrWhiteSpace(d1.Name)) name = d1.Name;
            if (!string.IsNullOrWhiteSpace(d1.Mac)) mac = d1.Mac;
            paired = d1.Paired;
        }
        if (lg != null)
        {
            adhereDisplayTopology = lg["AdhereDisplayTopology"]?.GetValue<bool>() ?? true;
            keepTopologyOnBoot = lg["KeepTopologyOnBoot"]?.GetValue<bool>() ?? false;
            blankWhenIdle = lg["BlankWhenIdle"]?.GetValue<bool>() ?? false;
            blankIdleMin = lg["BlankWhenIdleDelay"]?.GetValue<int>() ?? 10;
        }

        // Check passive ARP MAC table first in case DHCP reassigned IP
        string? arpIp = NativeDisplaySwitchHelper.TryFindIpForMacInArp(mac);
        if (!string.IsNullOrWhiteSpace(arpIp)) ip = arpIp;

        static async Task<bool> ProbeTvAliveAsync(string targetIp, int timeoutMs)
        {
            if (await NativeDisplaySwitchHelper.ProbeWebOsPortAsync(targetIp, timeoutMs)) return true;
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(targetIp, timeoutMs);
                return reply.Status == IPStatus.Success;
            }
            catch
            {
                return false;
            }
        }

        bool reachable = _lastTvReachable;
        bool stale = (DateTime.UtcNow - _lastTvPingUtc).TotalSeconds > 20;
        if (string.IsNullOrWhiteSpace(ip))
        {
            reachable = false;
            _lastTvReachable = false;
        }
        else if (!quickPing)
        {
            reachable = await ProbeTvAliveAsync(ip, 450);
            _lastTvReachable = reachable;
            _lastTvPingUtc = DateTime.UtcNow;
        }
        else if (stale && Interlocked.Exchange(ref _tvPingInFlight, 1) == 0)
        {
            // Non-blocking background probe so /api/dashboard responds in <10ms even when 48" TV is in standby!
            string pingIp = ip;
            _ = Task.Run(async () =>
            {
                try
                {
                    _lastTvReachable = await ProbeTvAliveAsync(pingIp, 280);
                    _lastTvPingUtc = DateTime.UtcNow;
                }
                catch { }
                finally { Interlocked.Exchange(ref _tvPingInFlight, 0); }
            });
        }

        string svcStatus = "Unknown";
        try { using var sc = new ServiceController("LGTVsvc"); svcStatus = sc.Status.ToString(); } catch { }

        // In LGTV Companion:
        // - syncWithDisplayTopology = deviceEnabled && adhereDisplayTopology (auto-wake on TV switch, auto-off on Desk switch, stays OFF on Desk boot)
        // - wakeOnEveryPcBoot = deviceEnabled && !adhereDisplayTopology (turns on with every PC boot even on Desk)
        bool syncWithDisplayTopology = deviceEnabled && adhereDisplayTopology;
        bool wakeOnEveryPcBoot = deviceEnabled && !adhereDisplayTopology;

        var devicesPayload = allDevices.Count > 0
            ? allDevices.Select(d => (object)new
            {
                id = d.Id,
                index = d.Index,
                name = d.Name,
                ip = d.Ip,
                mac = d.Mac,
                enabled = d.Enabled,
                paired = d.Paired,
                safeHdmiPowerOff = d.SafeHdmiPowerOff,
                hdmiInputNumber = d.HdmiInputNumber,
                isPrimary = d.Id.Equals("Device1", StringComparison.OrdinalIgnoreCase),
                isSelected = d.Id.Equals(extCfg.SelectedDeviceId, StringComparison.OrdinalIgnoreCase)
            }).ToList()
            : (!string.IsNullOrWhiteSpace(ip) || !string.IsNullOrWhiteSpace(mac)
                ? new List<object>
                {
                    new
                    {
                        id = "Device1",
                        index = 1,
                        name,
                        ip,
                        mac,
                        enabled = deviceEnabled,
                        paired,
                        safeHdmiPowerOff,
                        hdmiInputNumber = extCfg.PcHdmiPort,
                        isPrimary = true,
                        isSelected = true
                    }
                }
                : new List<object>());

        return new
        {
            name,
            ip,
            mac,
            paired,
            reachable,
            serviceStatus = svcStatus,
            deviceEnabled,
            adhereDisplayTopology,
            keepTopologyOnBoot,
            syncWithDisplayTopology,
            wakeOnEveryPcBoot,
            autoTurnOnWithPc = wakeOnEveryPcBoot,
            autoPowerOffOnDeskSwitch = PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch,
            autoCloseTvConsoleOnDeskSwitch = PcProfileManager.Current.AutoCloseTvConsoleOnDeskSwitch,
            safeHdmiPowerOff,
            blankWhenIdle,
            blankIdleMin,
            pcHdmiPort = extCfg.PcHdmiPort,
            selectedDeviceId = extCfg.SelectedDeviceId,
            deviceCount = devicesPayload.Count,
            devices = devicesPayload
        };
    }

    public async Task<object> UpdateLgTvCompanionSettingsAsync(
        bool autoTurnOnWithPc,
        bool safeHdmiPowerOff,
        bool blankWhenIdle,
        int blankIdleMin,
        bool? syncWithDisplayTopology = null,
        bool? autoPowerOffOnDeskSwitch = null,
        bool? autoCloseTvConsoleOnDeskSwitch = null)
    {
        if (autoPowerOffOnDeskSwitch.HasValue)
            PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch = autoPowerOffOnDeskSwitch.Value;
        if (autoCloseTvConsoleOnDeskSwitch.HasValue)
            PcProfileManager.Current.AutoCloseTvConsoleOnDeskSwitch = autoCloseTvConsoleOnDeskSwitch.Value;
        if (autoPowerOffOnDeskSwitch.HasValue || autoCloseTvConsoleOnDeskSwitch.HasValue)
            PcProfileManager.Save(PcProfileManager.Current);

        if (!File.Exists(LgConfigPath))
            return new { ok = autoPowerOffOnDeskSwitch.HasValue || autoCloseTvConsoleOnDeskSwitch.HasValue, message = "LG Smart TV automation unavailable — Why: LGTV Companion is not installed or paired on this PC yet. Steps: 1) Install 'LGTV Companion' in System, Setup & Help → Companion Setup Hub, 2) Pair your LG webOS TV IP/MAC once in LGTV Companion." };

        string bkp = Path.Combine(ProcessRunner.GameToolsDir, "backups", "lgtv_companion_config.last.json");
        Directory.CreateDirectory(Path.GetDirectoryName(bkp)!);
        File.Copy(LgConfigPath, bkp, overwrite: true);

        var root = JsonNode.Parse(File.ReadAllText(LgConfigPath))!.AsObject();
        bool existingDeviceEnabled = root["Device1"] is JsonObject exD1 && (exD1["Enabled"]?.GetValue<bool>() ?? false);
        bool wantTopologySync = syncWithDisplayTopology ?? existingDeviceEnabled;
        bool wantDeviceEnabled = wantTopologySync || autoTurnOnWithPc;
        bool wantAdhereTopology = !autoTurnOnWithPc;
        bool wantKeepTopologyOnBoot = !autoTurnOnWithPc;

        if (root["Device1"] is JsonObject d1)
        {
            d1["Enabled"] = wantDeviceEnabled;
            d1["CheckHdmiInputWhenPoweringOff"] = safeHdmiPowerOff;
        }
        if (root["LGTV Companion"] is JsonObject lg)
        {
            lg["AdhereDisplayTopology"] = wantAdhereTopology;
            lg["KeepTopologyOnBoot"] = wantKeepTopologyOnBoot;
            lg["BlankWhenIdle"] = blankWhenIdle;
            lg["BlankWhenIdleDelay"] = Math.Clamp(blankIdleMin, 1, 120);
        }

        AtomicJsonStore.WriteText(LgConfigPath, root.ToJsonString(UccJson.Indented));

        // Restart LGTVsvc without UAC (Interactive Users have SERVICE_START | SERVICE_STOP DACL!)
        string svcMsg = "";
        await Task.Run(() =>
        {
            try
            {
                using var sc = new ServiceController("LGTVsvc");
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(8));
                }
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(8));
                svcMsg = " (LGTVsvc reloaded live with zero UAC)";
            }
            catch (Exception ex)
            {
                svcMsg = $" (Note: {ex.Message})";
            }
        });

        _runner.Log("48\" LG TV", $"LGTVsvc Auto-Sync -> {(wantDeviceEnabled ? "ON" : "OFF")}, KeepTopologyOnBoot -> {(wantKeepTopologyOnBoot ? "ON" : "OFF")}, Every-Boot Wake -> {(autoTurnOnWithPc ? "ON" : "OFF")}, Auto-Off on Desk -> {(PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch ? "ON" : "OFF")}, Safe HDMI -> {safeHdmiPowerOff}", svcMsg);
        return new
        {
            ok = true,
            message = $"LG OLED TV Automation updated: LGTVsvc Background Sync = {(wantDeviceEnabled ? "ENABLED" : "DISABLED (Silent on PC Boot)")}, Wake on Every PC Boot = {(autoTurnOnWithPc ? "ON" : "OFF (Stays Off on PC Boot)")}, Auto-Off on Desk Switch = {(PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch ? "ON" : "OFF")}{svcMsg}."
        };
    }

    private static (string ip, string mac) RefreshLgTvIpFromMac()
    {
        string ip = PcProfileManager.Current.LgTvIp;
        string mac = PcProfileManager.Current.LgTvMac;
        if (!File.Exists(LgConfigPath)) return (ip, mac);
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(LgConfigPath))?.AsObject();
            var d1 = root?["Device1"]?.AsObject();
            if (d1 == null) return (ip, mac);
            ip = d1["IP"]?.GetValue<string>() ?? ip;
            mac = d1["MAC"]?[0]?.GetValue<string>() ?? mac ?? "";

            // Self-heal stale DHCP IP by matching TV MAC in Windows ARP table
            string macDash = mac.Replace(":", "-").Trim().ToLowerInvariant();
            if (macDash.Length < 11) return (ip, mac);
            using var p = Process.Start(new ProcessStartInfo("arp", "-a")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p != null)
            {
                string outTxt = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2000);
                foreach (var ln in outTxt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!ln.Contains(macDash, StringComparison.OrdinalIgnoreCase)) continue;
                    var m = Regex.Match(ln, @"(\d{1,3}(?:\.\d{1,3}){3})");
                    if (m.Success)
                    {
                        string liveIp = m.Groups[1].Value;
                        if (!liveIp.Equals(ip, StringComparison.OrdinalIgnoreCase))
                        {
                            d1["IP"] = liveIp;
                            AtomicJsonStore.WriteText(LgConfigPath, root!.ToJsonString(UccJson.Indented));
                            ip = liveIp;
                        }
                        break;
                    }
                }
            }
        }
        catch { }
        return (ip, mac);
    }

    public async Task<object> SendLgTvCommandAsync(string command, string? arg = null)
    {
        var (liveIp, liveMac) = RefreshLgTvIpFromMac();
        if (string.IsNullOrWhiteSpace(liveIp) && string.IsNullOrWhiteSpace(liveMac) && !File.Exists(LgConfigPath))
            return new { ok = false, message = "LG webOS TV remote unavailable — Why: No LG Smart TV is paired on this PC yet. Steps: 1) Install 'LGTV Companion' in System, Setup & Help → Companion Setup Hub, 2) Discover & pair your LG TV on Wi-Fi/LAN." };

        string cleanCmd = command.Trim().TrimStart('-');
        if (cleanCmd.Equals("wake", StringComparison.OrdinalIgnoreCase) || cleanCmd.Equals("powerOn", StringComparison.OrdinalIgnoreCase))
        {
            SendWakeOnLan(liveIp, liveMac);
            string? lgCli = ResolveLgTvCliExe();
            if (!string.IsNullOrEmpty(lgCli))
                await _runner.RunProcessAsync(lgCli, new[] { "-powerOn" }, 6000, logActivity: true, logTitle: "LG TV Power ON");

            int pcPort = LoadLgTvExtConfig().PcHdmiPort;
            if (pcPort is >= 1 and <= 4)
                _ = AutoSwitchLgTvPcHdmiOnWakeAsync(pcPort);

            string hdmiNote = pcPort is >= 1 and <= 4 ? $" + Auto-HDMI_{pcPort}" : "";
            return new { ok = true, pcHdmiPort = pcPort, message = $"Sent Wake-on-Wi-Fi Magic Packets + WebSocket PowerOn{hdmiNote} to LG OLED TV ({liveIp})." };
        }

        if (cleanCmd.Equals("powerOff", StringComparison.OrdinalIgnoreCase))
        {
            var offRes = await NativeDisplaySwitchHelper.PowerOffLgTvReliableAsync(_runner, allowSubnetSweep: true);
            return new { ok = offRes.Ok, status = offRes.Status, message = offRes.Detail };
        }

        var resolved = await NativeDisplaySwitchHelper.ResolveLiveLgTvIpAsync(liveIp, liveMac, LgConfigPath, probeTimeoutMs: 420, allowSubnetSweep: true);
        if (resolved.Reachable) liveIp = resolved.LiveIp;

        if (!File.Exists(ProcessRunner.LgTvCli))
            return new { ok = false, message = "LGTVcli.exe not found." };

        var args = new List<string> { "-" + cleanCmd };
        if (!string.IsNullOrWhiteSpace(arg)) args.Add(arg);

        var res = await _runner.RunProcessAsync(ProcessRunner.LgTvCli, args, 8000, logActivity: true, logTitle: $"LG TV -{cleanCmd} {arg}".Trim());
        bool hasCliError = res.Combined.Contains("\"error\"", StringComparison.OrdinalIgnoreCase);
        return new
        {
            ok = res.Ok && !hasCliError,
            message = hasCliError && !resolved.Reachable
                ? $"LG OLED TV did not respond on Wi-Fi ({liveIp}) — check TV Wi-Fi connection."
                : (string.IsNullOrWhiteSpace(res.Combined)
                    ? $"Sent -{cleanCmd} {arg} to LG OLED TV ({liveIp})."
                    : res.Combined)
        };
    }

    private async Task AutoSwitchLgTvPcHdmiOnWakeAsync(int hdmiPort)
    {
        if (hdmiPort is < 1 or > 4) return;
        try
        {
            var first = await SwitchLgTvToPcHdmiInternalAsync(hdmiPort, null, allowSubnetSweep: false);
            if (first.SwitchedLive) return;
            await Task.Delay(2400);
            await SwitchLgTvToPcHdmiInternalAsync(hdmiPort, null, allowSubnetSweep: false);
        }
        catch { }
    }

    private async Task<(bool SwitchedLive, string Method, string LiveIp, string Detail)> SwitchLgTvToPcHdmiInternalAsync(
        int port,
        string? deviceId,
        bool allowSubnetSweep)
    {
        var (targetDev, totalDevices) = ResolveTargetLgDevice(deviceId);
        string liveIp = targetDev.Ip;
        var resolved = await NativeDisplaySwitchHelper.ResolveLiveLgTvIpAsync(
            targetDev.Ip, targetDev.Mac, LgConfigPath, probeTimeoutMs: 420, allowSubnetSweep: allowSubnetSweep);
        if (resolved.Reachable)
            liveIp = resolved.LiveIp;

        string? lgCli = ResolveLgTvCliExe();
        string cliNote = "";
        if (!string.IsNullOrEmpty(lgCli))
        {
            var cliArgs = new List<string> { $"-sethdmi{port}" };
            if (totalDevices > 1 && !string.IsNullOrWhiteSpace(targetDev.Name))
                cliArgs.Add(targetDev.Name);

            var cliRes = await _runner.RunProcessAsync(lgCli, cliArgs, 7000, logActivity: true, logTitle: $"LG TV -sethdmi{port} ({targetDev.Name})");
            bool hasErr = cliRes.Combined.Contains("\"error\"", StringComparison.OrdinalIgnoreCase);
            if (cliRes.Ok && !hasErr && (resolved.Reachable || !string.IsNullOrWhiteSpace(cliRes.StdOut)))
            {
                return (true, "LGTVcli", liveIp, $"Switched {targetDev.Name} ({liveIp}) to HDMI {port} via LGTVcli.exe.");
            }
            cliNote = cliRes.Combined;
        }

        // WebOS SSAP fallback: ssap://tv/switchInput {"inputId":"HDMI_{port}"}
        if (!string.IsNullOrWhiteSpace(targetDev.SessionKey) && !string.IsNullOrWhiteSpace(liveIp))
        {
            var wsRes = await NativeDisplaySwitchHelper.TrySendDirectWebOsSsapAsync(
                liveIp,
                targetDev.SessionKey,
                "ssap://tv/switchInput",
                new { inputId = $"HDMI_{port}" },
                timeoutMs: 2600);
            if (wsRes.SentWebSocket)
            {
                _runner.Log("LG TV HDMI", $"Switched {targetDev.Name} ({liveIp}) to HDMI_{port} via direct WebOS SSAP.");
                return (true, "WebOS_SSAP", liveIp, $"Switched {targetDev.Name} ({liveIp}) to HDMI {port} via WebOS SSAP.");
            }
            if (string.IsNullOrWhiteSpace(cliNote))
                cliNote = wsRes.Detail;
        }

        string detail = string.IsNullOrWhiteSpace(cliNote)
            ? $"{targetDev.Name} ({(string.IsNullOrWhiteSpace(liveIp) ? "offline" : liveIp)}) did not respond on Wi-Fi/LAN."
            : cliNote;
        return (false, "none", liveIp, detail);
    }

    public async Task<object> SwitchLgTvToPcHdmiAsync(int? hdmiPort = null)
    {
        var extCfg = LoadLgTvExtConfig();
        int port = hdmiPort ?? extCfg.PcHdmiPort;
        if (port is < 1 or > 4)
        {
            var (dev, _) = ResolveTargetLgDevice(extCfg.SelectedDeviceId);
            if (dev.HdmiInputNumber is >= 1 and <= 4)
                port = dev.HdmiInputNumber;
            else
                return new { ok = false, pcHdmiPort = extCfg.PcHdmiPort, message = "Specify an HDMI port between 1 and 4 (or configure PcHdmiPort first)." };
        }

        var res = await SwitchLgTvToPcHdmiInternalAsync(port, extCfg.SelectedDeviceId, allowSubnetSweep: true);
        return new
        {
            ok = res.SwitchedLive,
            hdmiPort = port,
            inputId = $"HDMI_{port}",
            pcHdmiPort = extCfg.PcHdmiPort,
            method = res.Method,
            ip = res.LiveIp,
            message = res.Detail
        };
    }

    public async Task<object> SendLgTvExtendedControlAsync(string action, string? value = null, string? deviceId = null)
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(act))
            return new { ok = false, message = "Missing LG TV extended control action." };

        string val = (value ?? "").Trim();
        var extCfg = LoadLgTvExtConfig();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            extCfg.SelectedDeviceId = deviceId.Trim();
            SaveLgTvExtConfig(extCfg);
        }

        if (act is "select_device" or "set_device")
        {
            if (string.IsNullOrWhiteSpace(val) && string.IsNullOrWhiteSpace(deviceId))
                return new { ok = false, message = "Specify a target device ID (e.g. Device1, Device2)." };
            string chosenId = !string.IsNullOrWhiteSpace(val) ? val : deviceId!.Trim();
            extCfg.SelectedDeviceId = chosenId;
            SaveLgTvExtConfig(extCfg);
            var (chosenDev, _) = ResolveTargetLgDevice(chosenId);
            return new
            {
                ok = true,
                action = "select_device",
                selectedDeviceId = chosenDev.Id,
                deviceName = chosenDev.Name,
                pcHdmiPort = extCfg.PcHdmiPort,
                message = $"Selected active LG TV target: {chosenDev.Name} ({chosenDev.Id})."
            };
        }

        if (act is "set_hdmi" or "sethdmi" or "switch_hdmi")
        {
            if (!int.TryParse(val, out int port) || port is < 0 or > 4)
                return new { ok = false, message = "HDMI port must be 1, 2, 3, or 4 (or 0 to clear auto-HDMI override)." };

            extCfg.PcHdmiPort = port;
            SaveLgTvExtConfig(extCfg);

            if (port == 0)
            {
                _runner.Log("LG TV HDMI", "Reset PC HDMI auto-switch port to Auto (0).");
                return new
                {
                    ok = true,
                    action = "set_hdmi",
                    pcHdmiPort = 0,
                    liveSwitched = false,
                    message = "Cleared automatic PC HDMI input override (set to Auto)."
                };
            }

            var swRes = await SwitchLgTvToPcHdmiInternalAsync(port, extCfg.SelectedDeviceId, allowSubnetSweep: false);
            return new
            {
                ok = true,
                action = "set_hdmi",
                pcHdmiPort = port,
                inputId = $"HDMI_{port}",
                liveSwitched = swRes.SwitchedLive,
                method = swRes.Method,
                message = swRes.SwitchedLive
                    ? $"{swRes.Detail} (Saved PcHdmiPort = HDMI {port} for automatic Couch TV wake)."
                    : $"Saved PC HDMI Port = HDMI {port} (TV currently in standby/offline — will auto-switch to HDMI {port} when woken)."
            };
        }

        var (targetDev, totalDevices) = ResolveTargetLgDevice(extCfg.SelectedDeviceId);
        if (string.IsNullOrWhiteSpace(targetDev.Ip) && string.IsNullOrWhiteSpace(targetDev.Mac) && !File.Exists(LgConfigPath))
        {
            return new
            {
                ok = false,
                action = act,
                message = "No paired LG webOS TV found — install & pair 'LGTV Companion' in System, Setup & Help → Companion Setup Hub."
            };
        }

        var resolved = await NativeDisplaySwitchHelper.ResolveLiveLgTvIpAsync(
            targetDev.Ip, targetDev.Mac, LgConfigPath, probeTimeoutMs: 420, allowSubnetSweep: true);
        string liveIp = resolved.Reachable ? resolved.LiveIp : targetDev.Ip;

        int activePort = extCfg.PcHdmiPort is >= 1 and <= 4
            ? extCfg.PcHdmiPort
            : (targetDev.HdmiInputNumber is >= 1 and <= 4 ? targetDev.HdmiInputNumber : 1);

        static string NormalizeOnOff(string raw)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant();
            return s is "off" or "false" or "0" or "disable" or "disabled" ? "off" : "on";
        }

        var cliArgs = new List<string>();
        string? ssapFallbackUri = null;
        object? ssapFallbackPayload = null;
        string friendlyLabel;

        switch (act)
        {
            case "oled_backlight":
            case "backlight":
            {
                if (!int.TryParse(val, out int level))
                    return new { ok = false, action = act, message = "OLED backlight value must be an integer from 0 to 100." };
                int clamped = Math.Clamp(level, 0, 100);
                cliArgs.Add("-backlight");
                cliArgs.Add(clamped.ToString());
                ssapFallbackUri = "ssap://settings/setSystemSettings";
                ssapFallbackPayload = new { category = "picture", settings = new { backlight = clamped.ToString() } };
                friendlyLabel = $"OLED Backlight -> {clamped}%";
                break;
            }
            case "freesync_vrr":
            case "freesync":
            case "vrr":
            {
                string onOff = NormalizeOnOff(val);
                cliArgs.Add($"-freesyncoled_hdmi{activePort}");
                cliArgs.Add(onOff);
                friendlyLabel = $"AMD FreeSync / VRR (HDMI {activePort}) -> {onOff.ToUpperInvariant()}";
                break;
            }
            case "hdmi_pc_mode":
            case "pc_mode":
            case "hdmipcmode":
            {
                string onOff = NormalizeOnOff(val);
                cliArgs.Add($"-hdmipcmode_hdmi{activePort}");
                cliArgs.Add(onOff);
                friendlyLabel = $"HDMI 4:4:4 PC Mode (HDMI {activePort}) -> {onOff.ToUpperInvariant()}";
                break;
            }
            case "screen_off":
            case "screenoff":
            {
                cliArgs.Add("-screenOff");
                ssapFallbackUri = "ssap://com.webos.service.tvpower/power/turnOffScreen";
                ssapFallbackPayload = new { standbyMode = "active" };
                friendlyLabel = "OLED Panel 0-Nit Screen OFF (Audio Kept Alive)";
                break;
            }
            case "screen_on":
            case "screenon":
            {
                cliArgs.Add("-screenOn");
                ssapFallbackUri = "ssap://com.webos.service.tvpower/power/turnOnScreen";
                friendlyLabel = "OLED Panel Screen ON";
                break;
            }
            default:
                return new { ok = false, action = act, message = $"Unsupported LG TV extended action: '{action}'." };
        }

        if (totalDevices > 1 && !string.IsNullOrWhiteSpace(targetDev.Name))
            cliArgs.Add(targetDev.Name);

        string? lgCli = ResolveLgTvCliExe();
        string cliErrNote = "";
        if (!string.IsNullOrEmpty(lgCli))
        {
            var res = await _runner.RunProcessAsync(lgCli, cliArgs, 8000, logActivity: true, logTitle: $"LG TV {friendlyLabel}");
            bool hasErr = res.Combined.Contains("\"error\"", StringComparison.OrdinalIgnoreCase);
            if (res.Ok && !hasErr && (resolved.Reachable || !string.IsNullOrWhiteSpace(res.StdOut)))
            {
                return new
                {
                    ok = true,
                    action = act,
                    deviceId = targetDev.Id,
                    deviceName = targetDev.Name,
                    hdmiPort = activePort,
                    method = "LGTVcli",
                    message = $"{targetDev.Name} ({liveIp}): {friendlyLabel} applied."
                };
            }
            cliErrNote = res.Combined;
        }

        if (!string.IsNullOrEmpty(ssapFallbackUri) && !string.IsNullOrWhiteSpace(targetDev.SessionKey) && !string.IsNullOrWhiteSpace(liveIp))
        {
            var wsRes = await NativeDisplaySwitchHelper.TrySendDirectWebOsSsapAsync(
                liveIp,
                targetDev.SessionKey,
                ssapFallbackUri,
                ssapFallbackPayload,
                timeoutMs: 2600);
            if (wsRes.SentWebSocket)
            {
                _runner.Log("LG TV Extended", $"{targetDev.Name} ({liveIp}): {friendlyLabel} via WebOS SSAP.");
                return new
                {
                    ok = true,
                    action = act,
                    deviceId = targetDev.Id,
                    deviceName = targetDev.Name,
                    hdmiPort = activePort,
                    method = "WebOS_SSAP",
                    message = $"{targetDev.Name} ({liveIp}): {friendlyLabel} applied via WebOS SSAP."
                };
            }
            if (string.IsNullOrWhiteSpace(cliErrNote))
                cliErrNote = wsRes.Detail;
        }

        return new
        {
            ok = false,
            action = act,
            deviceId = targetDev.Id,
            deviceName = targetDev.Name,
            hdmiPort = activePort,
            message = string.IsNullOrEmpty(lgCli) && string.IsNullOrEmpty(ssapFallbackUri)
                ? "LGTVcli.exe is required for HDMI FreeSync/PC-Mode system commands — install LGTV Companion in Companion Setup Hub."
                : (!resolved.Reachable
                    ? $"{targetDev.Name} ({liveIp}) did not respond on Wi-Fi/LAN."
                    : (string.IsNullOrWhiteSpace(cliErrNote) ? $"Could not apply {friendlyLabel}." : cliErrNote))
        };
    }

    private static void SendWakeOnLan(string targetIp, string macHex)
    {
        try
        {
            byte[] mac = macHex.Split(':', '-').Select(h => Convert.ToByte(h, 16)).ToArray();
            byte[] pkt = new byte[102];
            for (int i = 0; i < 6; i++) pkt[i] = 0xFF;
            for (int r = 1; r <= 16; r++) Buffer.BlockCopy(mac, 0, pkt, r * 6, 6);
            using var udp = new UdpClient { EnableBroadcast = true };
            string bcast = PcProfileManager.IsBogusBroadcastIp(PcProfileManager.Current.BroadcastIp)
                ? PcProfileManager.DetectBroadcastIp()
                : PcProfileManager.Current.BroadcastIp;
            for (int b = 0; b < 3; b++)
            {
                foreach (int port in new[] { 9, 7 })
                {
                    udp.Send(pkt, pkt.Length, bcast, port);
                    if (!string.IsNullOrWhiteSpace(targetIp)) udp.Send(pkt, pkt.Length, targetIp, port);
                }
            }
        }
        catch { }
    }

    // =========================================================================
    // HEADLESS VIRTUAL DISPLAY DRIVER (VDD / Virtual-Display-Driver / IddSampleDriver)
    // FOR ZERO-HDMI MOONLIGHT & SUNSHINE 4K 120HZ HDR STREAMING
    // =========================================================================

    private sealed class HeadlessVddPersistedConfig
    {
        public int PreferredWidth { get; set; } = 3840;
        public int PreferredHeight { get; set; } = 2160;
        public int PreferredRefreshHz { get; set; } = 120;
        public bool PreferredHdr { get; set; } = true;
        public string LastKnownInstanceId { get; set; } = "";
        public string UpdatedAtUtc { get; set; } = "";
    }

    private static readonly Regex VirtualDisplayAdapterRx = new(
        @"(?i)(Virtual[\s_-]*Display|MttVDD|IddSample|Indirect[\s_-]*Display|MikeTheTech|SudoVDA|Amyuni|Parsec\s+Virtual\s+Display|\bVDD\b)",
        RegexOptions.Compiled);

    private static string HeadlessVddConfigPath =>
        Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "virtual-display-config.json");

    private static readonly HttpClient VddDownloadHttp = DohResilientNetwork.CreateResilientHttpClient(TimeSpan.FromMinutes(3));

    private static HeadlessVddPersistedConfig LoadHeadlessVddConfig() =>
        AtomicJsonStore.ReadJsonOrDefault(HeadlessVddConfigPath, null, () => new HeadlessVddPersistedConfig());

    private static void SaveHeadlessVddConfig(HeadlessVddPersistedConfig cfg)
    {
        if (PcProfileManager.PortableIsolatedMode) return;
        try { AtomicJsonStore.WriteJson(HeadlessVddConfigPath, cfg, UccJson.Indented); }
        catch { }
    }

    private static (bool Installed, bool Enabled, string AdapterName, string InstanceId, string DriverVersion, string StatusText) ProbeInstalledVddPnpDevice()
    {
        if (PcProfileManager.PortableIsolatedMode)
            return (false, false, "", "", "", "Isolated Mode");

        // 1) WMI Win32_PnPEntity query for Display class virtual drivers (reports exact DeviceID + ConfigManagerErrorCode 0=Enabled, 22=Disabled)
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, Description, DeviceID, Status, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPClass = 'Display'");
            foreach (ManagementObject obj in searcher.Get())
            {
                string name = (obj["Name"]?.ToString() ?? obj["Description"]?.ToString() ?? "").Trim();
                string devId = (obj["DeviceID"]?.ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(devId)) continue;
                if (!VirtualDisplayAdapterRx.IsMatch(name) && !VirtualDisplayAdapterRx.IsMatch(devId)) continue;

                // Never match physical discrete/integrated GPU vendors
                if (Regex.IsMatch(name, @"(?i)\b(GeForce|Radeon|RTX|GTX|RX\s*\d{3,4}|Arc\s*[AB]\d{3}|Intel\(R\)\s*(UHD|Iris)|Microsoft Basic)\b"))
                    continue;

                uint errCode = 0;
                try { errCode = Convert.ToUInt32(obj["ConfigManagerErrorCode"] ?? 0); } catch { }
                string st = (obj["Status"]?.ToString() ?? "").Trim();
                bool isEnabled = errCode == 0 && !st.Equals("Error", StringComparison.OrdinalIgnoreCase);
                string ver = LookupDisplayClassDriverVersion(name);
                return (true, isEnabled, name, devId, ver, isEnabled ? "Enabled" : (errCode == 22 ? "Disabled (Standby)" : $"PnP Code {errCode}"));
            }
        }
        catch { }

        // 2) Registry fallback under Display Class {4d36e968-e325-11ce-bfc1-08002be10318}
        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (classKey != null)
            {
                foreach (var sub in classKey.GetSubKeyNames())
                {
                    if (!Regex.IsMatch(sub, @"^\d{4}$")) continue;
                    using var sk = classKey.OpenSubKey(sub);
                    string desc = (sk?.GetValue("DriverDesc")?.ToString() ?? "").Trim();
                    string infSec = (sk?.GetValue("InfSection")?.ToString() ?? "").Trim();
                    if (!VirtualDisplayAdapterRx.IsMatch(desc) && !VirtualDisplayAdapterRx.IsMatch(infSec)) continue;
                    string ver = (sk?.GetValue("DriverVersion")?.ToString() ?? "").Trim();
                    string matchId = (sk?.GetValue("MatchingDeviceId")?.ToString() ?? "").Trim();
                    return (true, true, string.IsNullOrEmpty(desc) ? "Virtual Display Driver" : desc, matchId, ver, "Installed");
                }
            }
        }
        catch { }

        return (false, false, "", "", "", "Not Installed");
    }

    private static string LookupDisplayClassDriverVersion(string adapterName)
    {
        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (classKey == null) return "";
            foreach (var sub in classKey.GetSubKeyNames())
            {
                if (!Regex.IsMatch(sub, @"^\d{4}$")) continue;
                using var sk = classKey.OpenSubKey(sub);
                string desc = (sk?.GetValue("DriverDesc")?.ToString() ?? "").Trim();
                if (desc.Equals(adapterName, StringComparison.OrdinalIgnoreCase) || VirtualDisplayAdapterRx.IsMatch(desc))
                    return (sk?.GetValue("DriverVersion")?.ToString() ?? "").Trim();
            }
        }
        catch { }
        return "";
    }

    private static (bool ActiveOnDesktop, string GdiDeviceName, int Width, int Height, int RefreshHz) ProbeActiveVirtualGdiOutput()
    {
        if (PcProfileManager.PortableIsolatedMode)
            return (false, "", 0, 0, 0);

        try
        {
            for (uint idx = 0; idx < 16; idx++)
            {
                var dd = new DISPLAY_DEVICEW { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>() };
                if (!EnumDisplayDevicesW(null, idx, ref dd, 0)) break;
                if (!VirtualDisplayAdapterRx.IsMatch(dd.DeviceString ?? "") && !VirtualDisplayAdapterRx.IsMatch(dd.DeviceID ?? ""))
                    continue;
                if ((dd.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0)
                    continue;

                var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                if (EnumDisplaySettingsW(dd.DeviceName, -1, ref dm))
                {
                    return (true, dd.DeviceName, (int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmDisplayFrequency);
                }
                return (true, dd.DeviceName, 0, 0, 0);
            }
        }
        catch { }
        return (false, "", 0, 0, 0);
    }

    private static (bool Installed, bool Running, bool Paired, int PairedCount, List<string> PairedClientNames, string SunshineExe, string PinUrl, string LanIp, string TailscaleIp) ProbeSunshinePairingStatus()
    {
        string sunshineExe = UniversalPlatformResolver.ResolveToolExe("sunshine");
        bool installed = !string.IsNullOrWhiteSpace(sunshineExe) && File.Exists(sunshineExe);
        bool running = !PcProfileManager.PortableIsolatedMode && ActiveProcessSnapshotService.IsProcessRunning("sunshine");

        string lanIp = PcProfileManager.DetectLanIp();
        string tailscaleIp = "";
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("100.", StringComparison.Ordinal)) { tailscaleIp = ip; break; }
                }
            }
        }
        catch { }

        var clientNames = new List<string>();
        if (!PcProfileManager.PortableIsolatedMode)
        {
            var stateCandidates = new List<string>();
            if (installed)
            {
                string? sunDir = Path.GetDirectoryName(sunshineExe);
                if (!string.IsNullOrEmpty(sunDir))
                    stateCandidates.Add(Path.Combine(sunDir, @"config\sunshine_state.json"));
            }
            stateCandidates.Add(Path.Combine(UniversalPlatformResolver.ProgramFilesDir, @"Sunshine\config\sunshine_state.json"));
            stateCandidates.Add(Path.Combine(UniversalPlatformResolver.UserProfileDir, @".config\sunshine\sunshine_state.json"));

            foreach (var stPath in stateCandidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(stPath)) continue;
                try
                {
                    string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(stPath);
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var node = JsonNode.Parse(raw);
                    var namedDevs = (node?["root"]?["named_devices"] as JsonArray)
                                 ?? (node?["named_devices"] as JsonArray);
                    if (namedDevs != null)
                    {
                        foreach (var nd in namedDevs.OfType<JsonObject>())
                        {
                            string nm = nd["name"]?.ToString() ?? "Moonlight Client";
                            if (!string.IsNullOrWhiteSpace(nm)) clientNames.Add(nm);
                        }
                    }
                    else if (node?["root"]?["uniqueid"] != null && raw.Contains("\"certs\"", StringComparison.OrdinalIgnoreCase))
                    {
                        var certsArr = node?["root"]?["certs"] as JsonArray;
                        if (certsArr != null && certsArr.Count > 0)
                            clientNames.Add($"{certsArr.Count} Paired Moonlight Device(s)");
                    }
                    if (clientNames.Count > 0) break;
                }
                catch { }
            }
        }

        string pinHost = !string.IsNullOrEmpty(tailscaleIp) ? lanIp : lanIp;
        return (
            installed,
            running,
            clientNames.Count > 0,
            clientNames.Count,
            clientNames,
            sunshineExe,
            $"https://{pinHost}:47990/pin",
            lanIp,
            tailscaleIp);
    }

    public object GetHeadlessVirtualDisplayStatus()
    {
        var pref = LoadHeadlessVddConfig();
        var pnp = ProbeInstalledVddPnpDevice();
        var gdi = ProbeActiveVirtualGdiOutput();
        var sun = ProbeSunshinePairingStatus();
        int physicalScreens = 1;
        try { physicalScreens = Screen.AllScreens.Length; } catch { }

        return new
        {
            ok = true,
            driverInstalled = pnp.Installed,
            driverEnabled = pnp.Enabled,
            activeOnDesktop = gdi.ActiveOnDesktop,
            adapterName = pnp.AdapterName,
            instanceId = pnp.InstanceId,
            driverVersion = pnp.DriverVersion,
            statusLabel = !pnp.Installed
                ? "Not Installed"
                : (gdi.ActiveOnDesktop
                    ? $"Active • {gdi.Width}×{gdi.Height} @ {gdi.RefreshHz}Hz"
                    : (pnp.Enabled ? "Enabled (Awaiting Virtual Output)" : "Installed (Standby / Disabled)")),
            gdiDeviceName = gdi.GdiDeviceName,
            activeWidth = gdi.Width,
            activeHeight = gdi.Height,
            activeRefreshHz = gdi.RefreshHz,
            preferredWidth = pref.PreferredWidth,
            preferredHeight = pref.PreferredHeight,
            preferredRefreshHz = pref.PreferredRefreshHz,
            preferredHdr = pref.PreferredHdr,
            totalScreensCount = physicalScreens,
            sunshine = new
            {
                installed = sun.Installed,
                running = sun.Running,
                paired = sun.Paired,
                pairedCount = sun.PairedCount,
                pairedClients = sun.PairedClientNames,
                pinUrl = sun.PinUrl,
                lanIp = sun.LanIp,
                tailscaleIp = sun.TailscaleIp
            },
            presets = new[]
            {
                new { id = "3840x2160@120", label = "4K 120Hz HDR OLED (3840×2160 @ 120Hz)", width = 3840, height = 2160, refreshHz = 120, hdr = true },
                new { id = "2560x1440@120", label = "1440p 120Hz HDR (2560×1440 @ 120Hz)", width = 2560, height = 1440, refreshHz = 120, hdr = true },
                new { id = "1920x1080@120", label = "1080p 120Hz Handheld (1920×1080 @ 120Hz)", width = 1920, height = 1080, refreshHz = 120, hdr = false },
                new { id = "3840x2160@60", label = "4K 60Hz HDR TV (3840×2160 @ 60Hz)", width = 3840, height = 2160, refreshHz = 60, hdr = true }
            }
        };
    }

    public async Task<object> InstallVirtualDisplayDriverAsync()
    {
        var existing = ProbeInstalledVddPnpDevice();
        if (existing.Installed)
        {
            return new
            {
                ok = true,
                alreadyInstalled = true,
                status = GetHeadlessVirtualDisplayStatus(),
                message = $"{existing.AdapterName} is already installed ({existing.StatusText})! Click 'Enable Virtual 4K 120Hz HDR Display' to activate it."
            };
        }

        string stageDir = Path.Combine(ProcessRunner.GameToolsDir, "tools", "VirtualDisplayDriver");
        Directory.CreateDirectory(stageDir);

        // 1) Try official open-source VirtualDrivers/Virtual-Display-Driver (IddSampleDriver HDR fork) via GitHub Releases
        string[] releaseApis =
        {
            "https://api.github.com/repos/VirtualDrivers/Virtual-Display-Driver/releases/latest",
            "https://api.github.com/repos/itsmikethetech/Virtual-Display-Driver/releases/latest"
        };

        string assetUrl = "";
        string assetName = "";
        string releaseTag = "";
        foreach (var apiUrl in releaseApis)
        {
            try
            {
                string? relJson = await GitHubReleasesClient.GetJsonWithEtagAsync(apiUrl);
                if (string.IsNullOrWhiteSpace(relJson)) continue;
                var root = JsonNode.Parse(relJson);
                releaseTag = root?["tag_name"]?.GetValue<string>() ?? "";
                if (root?["assets"] is JsonArray assets)
                {
                    // Prefer official setup .exe, then .msi, then driver .zip
                    var picked = assets.OfType<JsonObject>()
                        .Select(a => (
                            Name: a["name"]?.GetValue<string>() ?? "",
                            Url: a["browser_download_url"]?.GetValue<string>() ?? ""))
                        .Where(a => !string.IsNullOrEmpty(a.Name) && a.Url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && a.Name.Contains("setup", StringComparison.OrdinalIgnoreCase) ? 3
                                              : a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? 2
                                              : a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                        .FirstOrDefault(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                          || a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
                                          || a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

                    if (!string.IsNullOrEmpty(picked.Url))
                    {
                        assetName = picked.Name;
                        assetUrl = picked.Url;
                        break;
                    }
                }
            }
            catch { }
        }

        if (!string.IsNullOrEmpty(assetUrl))
        {
            string dlPath = Path.Combine(stageDir, Path.GetFileName(assetName));
            try
            {
                if (!File.Exists(dlPath) || new FileInfo(dlPath).Length < 32_768)
                {
                    using var stream = await VddDownloadHttp.GetStreamAsync(assetUrl);
                    await using var fs = new FileStream(dlPath, FileMode.Create, FileAccess.Write, FileShare.None);
                    await stream.CopyToAsync(fs);
                }

                if (dlPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    string extractDir = Path.Combine(stageDir, "extracted");
                    if (Directory.Exists(extractDir)) try { Directory.Delete(extractDir, true); } catch { }
                    System.IO.Compression.ZipFile.ExtractToDirectory(dlPath, extractDir, overwriteFiles: true);
                    string? infFile = Directory.EnumerateFiles(extractDir, "*.inf", SearchOption.AllDirectories).FirstOrDefault();
                    if (!string.IsNullOrEmpty(infFile))
                    {
                        string pnpUtil = Path.Combine(UniversalPlatformResolver.System32Dir, "pnputil.exe");
                        var pnpRes = await _runner.RunProcessAsync(pnpUtil, new[] { "/add-driver", infFile, "/install" }, 60_000, logActivity: true, logTitle: $"Install Virtual Display Driver ({releaseTag})");
                        var postProbe = ProbeInstalledVddPnpDevice();
                        LiveEventBus.Emit(
                            category: "hardware_audio_display",
                            title: $"Virtual Display Driver {(postProbe.Installed ? "Installed" : "Staged")} ({releaseTag})",
                            summary: postProbe.Installed ? $"Installed {postProbe.AdapterName}" : pnpRes.Combined,
                            severity: postProbe.Installed ? "success" : "info",
                            refreshTargets: new[] { "dashboard", "displays" },
                            source: "Headless VDD Manager");
                        return new
                        {
                            ok = postProbe.Installed || pnpRes.Ok,
                            tag = releaseTag,
                            installerPath = dlPath,
                            status = GetHeadlessVirtualDisplayStatus(),
                            message = postProbe.Installed
                                ? $"Installed {postProbe.AdapterName} ({releaseTag})! Ready for Zero-HDMI 4K 120Hz HDR streaming."
                                : $"Staged VDD driver package at {extractDir} (approve Administrator prompt or install {Path.GetFileName(infFile)} via pnputil)."
                        };
                    }
                }

                // Launch official signed VDD setup .exe / .msi (with elevation prompt for UMDF Indirect Display Driver registration)
                Process.Start(new ProcessStartInfo(dlPath)
                {
                    UseShellExecute = true,
                    WorkingDirectory = stageDir
                });
                _runner.Log("Headless VDD", $"Downloaded & launched official Virtual-Display-Driver {releaseTag} installer ({Path.GetFileName(dlPath)}).");
                LiveEventBus.Emit(
                    category: "hardware_audio_display",
                    title: $"Launched Virtual Display Driver Installer ({releaseTag})",
                    summary: $"Downloaded official {Path.GetFileName(dlPath)} from GitHub Releases",
                    severity: "info",
                    refreshTargets: new[] { "dashboard", "displays" },
                    source: "Headless VDD Manager");

                return new
                {
                    ok = true,
                    tag = releaseTag,
                    installerLaunched = true,
                    installerPath = dlPath,
                    status = GetHeadlessVirtualDisplayStatus(),
                    message = $"Downloaded & launched official Virtual-Display-Driver {releaseTag} installer ({Path.GetFileName(dlPath)})! Complete the UAC prompt, then click Refresh / Enable."
                };
            }
            catch (Exception ex)
            {
                _runner.Log("Headless VDD", $"GitHub installer launch warning ({ex.Message}) — trying winget fallback.");
            }
        }

        // 2) Fallback: WinGet official package (VirtualDrivers.Virtual-Display-Driver / MikeTheTech.VirtualDisplayDriver)
        string wingetExe = UniversalPlatformResolver.FindViaPackageManagersAndPath("winget.exe") ?? "winget.exe";
        foreach (var pkgId in new[] { "VirtualDrivers.Virtual-Display-Driver", "MikeTheTech.VirtualDisplayDriver" })
        {
            var wgRes = await _runner.RunProcessAsync(
                wingetExe,
                new[] { "install", "--id", pkgId, "-e", "--accept-package-agreements", "--accept-source-agreements" },
                180_000,
                logActivity: true,
                logTitle: $"WinGet Install {pkgId}");
            var afterWg = ProbeInstalledVddPnpDevice();
            if (wgRes.Ok || afterWg.Installed)
            {
                LiveEventBus.Emit(
                    category: "hardware_audio_display",
                    title: "Installed Headless Virtual Display Driver",
                    summary: $"Installed {pkgId} via WinGet for Zero-HDMI 4K 120Hz HDR streaming",
                    severity: "success",
                    refreshTargets: new[] { "dashboard", "displays" },
                    source: "Headless VDD Manager");
                return new
                {
                    ok = true,
                    packageId = pkgId,
                    status = GetHeadlessVirtualDisplayStatus(),
                    message = $"Installed Virtual Display Driver ({pkgId}) via WinGet!"
                };
            }
        }

        return new
        {
            ok = false,
            status = GetHeadlessVirtualDisplayStatus(),
            message = "Could not download or install Virtual-Display-Driver automatically (check internet connection or run as Administrator)."
        };
    }

    private static void TrySyncVddXmlSettingsIfPresent(int width, int height, int refreshHz)
    {
        if (PcProfileManager.PortableIsolatedMode) return;
        string[] xmlCandidates =
        {
            Path.Combine(UniversalPlatformResolver.SystemDriveRoot, "VirtualDisplayDriver", "vdd_settings.xml"),
            Path.Combine(UniversalPlatformResolver.ProgramFilesDir, "Virtual Display Driver", "vdd_settings.xml")
        };
        foreach (var xmlPath in xmlCandidates)
        {
            if (!File.Exists(xmlPath)) continue;
            try
            {
                var xdoc = System.Xml.Linq.XDocument.Load(xmlPath);
                var resolutions = xdoc.Descendants("resolutions").FirstOrDefault();
                if (resolutions != null)
                {
                    bool hasMatch = resolutions.Elements("resolution").Any(r =>
                        (string?)r.Element("width") == width.ToString()
                        && (string?)r.Element("height") == height.ToString()
                        && (string?)r.Element("refresh_rate") == refreshHz.ToString());
                    if (!hasMatch)
                    {
                        resolutions.AddFirst(new System.Xml.Linq.XElement("resolution",
                            new System.Xml.Linq.XElement("width", width),
                            new System.Xml.Linq.XElement("height", height),
                            new System.Xml.Linq.XElement("refresh_rate", refreshHz)));
                        xdoc.Save(xmlPath);
                    }
                }
            }
            catch { }
        }
    }

    public async Task<object> SetHeadlessVirtualDisplayEnabledAsync(
        bool enabled,
        int width = 3840,
        int height = 2160,
        int refreshHz = 120,
        bool hdr = true)
    {
        int w = Math.Clamp(width, 640, 7680);
        int h = Math.Clamp(height, 480, 4320);
        int hz = Math.Clamp(refreshHz, 30, 480);

        var pnp = ProbeInstalledVddPnpDevice();
        var pref = LoadHeadlessVddConfig();
        pref.PreferredWidth = w;
        pref.PreferredHeight = h;
        pref.PreferredRefreshHz = hz;
        pref.PreferredHdr = hdr;
        if (!string.IsNullOrEmpty(pnp.InstanceId))
            pref.LastKnownInstanceId = pnp.InstanceId;
        pref.UpdatedAtUtc = DateTime.UtcNow.ToString("O");
        SaveHeadlessVddConfig(pref);

        if (!pnp.Installed || string.IsNullOrWhiteSpace(pnp.InstanceId))
        {
            return new
            {
                ok = false,
                needsInstall = true,
                status = GetHeadlessVirtualDisplayStatus(),
                message = "Headless Virtual Display Driver is not installed yet — click '1-Click Install Virtual Display Driver' first."
            };
        }

        // Strict safety guard: verify PnP InstanceId / AdapterName is unambiguously a Virtual Display adapter
        if (!VirtualDisplayAdapterRx.IsMatch(pnp.AdapterName) && !VirtualDisplayAdapterRx.IsMatch(pnp.InstanceId))
        {
            return new
            {
                ok = false,
                status = GetHeadlessVirtualDisplayStatus(),
                message = $"Safety check blocked toggling non-virtual display '{pnp.AdapterName}'."
            };
        }

        if (enabled)
            TrySyncVddXmlSettingsIfPresent(w, h, hz);

        string pnpUtilExe = Path.Combine(UniversalPlatformResolver.System32Dir, "pnputil.exe");
        string pnpFlag = enabled ? "/enable-device" : "/disable-device";
        var pnpRes = await _runner.RunProcessAsync(
            pnpUtilExe,
            new[] { pnpFlag, pnp.InstanceId },
            20_000,
            logActivity: true,
            logTitle: $"Headless VDD {pnpFlag} {pnp.InstanceId}");

        bool usedElevatedRetry = false;
        if (!pnpRes.Ok && (pnp.Enabled != enabled))
        {
            try
            {
                using var elevProc = Process.Start(new ProcessStartInfo(pnpUtilExe)
                {
                    Arguments = $"{pnpFlag} \"{pnp.InstanceId}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                if (elevProc != null)
                {
                    usedElevatedRetry = true;
                    await Task.Run(() => elevProc.WaitForExit(15_000));
                }
            }
            catch { }
        }

        bool modeApplied = false;
        bool hdrApplied = false;
        string appliedDisplay = "";

        if (enabled)
        {
            // Wait up to ~1.6s for Windows PnP / UMDF IddCx to attach the virtual monitor output
            (bool ActiveOnDesktop, string GdiDeviceName, int Width, int Height, int RefreshHz) gdi = default;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                await Task.Delay(260);
                gdi = ProbeActiveVirtualGdiOutput();
                if (gdi.ActiveOnDesktop && !string.IsNullOrEmpty(gdi.GdiDeviceName))
                    break;
            }

            if (gdi.ActiveOnDesktop && !string.IsNullOrEmpty(gdi.GdiDeviceName))
            {
                appliedDisplay = gdi.GdiDeviceName;
                var targetDm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                if (!EnumDisplaySettingsW(gdi.GdiDeviceName, -1, ref targetDm))
                    targetDm.dmSize = (ushort)Marshal.SizeOf<DEVMODEW>();

                targetDm.dmPelsWidth = (uint)w;
                targetDm.dmPelsHeight = (uint)h;
                targetDm.dmDisplayFrequency = (uint)hz;
                targetDm.dmBitsPerPel = 32;
                targetDm.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY | DM_BITSPERPEL;

                int cdsRc = ChangeDisplaySettingsExW(gdi.GdiDeviceName, ref targetDm, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
                if (cdsRc == 0)
                {
                    modeApplied = true;
                }
                else
                {
                    // Fallback: pick closest EDID mode enumerated by the VDD driver
                    DEVMODEW bestMode = default;
                    bool foundBest = false;
                    long bestDiff = long.MaxValue;
                    for (int mIdx = 0; mIdx < 400; mIdx++)
                    {
                        var cand = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                        if (!EnumDisplaySettingsW(gdi.GdiDeviceName, mIdx, ref cand)) break;
                        long diff = Math.Abs((long)cand.dmPelsWidth - w) * 10
                                  + Math.Abs((long)cand.dmPelsHeight - h) * 10
                                  + Math.Abs((long)cand.dmDisplayFrequency - hz);
                        if (diff < bestDiff)
                        {
                            bestDiff = diff;
                            bestMode = cand;
                            foundBest = true;
                        }
                    }
                    if (foundBest)
                    {
                        bestMode.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY | DM_BITSPERPEL;
                        modeApplied = ChangeDisplaySettingsExW(gdi.GdiDeviceName, ref bestMode, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero) == 0;
                    }
                }

                var hdrRes = NativeDisplaySwitchHelper.ControlWindowsHdrNative(hdr ? "On" : "Off", gdi.GdiDeviceName);
                hdrApplied = hdrRes.Ok;
            }
        }
        else
        {
            await Task.Delay(350);
        }

        var postPnp = ProbeInstalledVddPnpDevice();
        var postGdi = ProbeActiveVirtualGdiOutput();
        bool ok = enabled ? (postPnp.Enabled || postGdi.ActiveOnDesktop) : (!postPnp.Enabled || !postGdi.ActiveOnDesktop);

        string summaryMsg = enabled
            ? (ok
                ? $"Enabled Headless Virtual Display ({(postGdi.ActiveOnDesktop ? $"{postGdi.Width}×{postGdi.Height} @ {postGdi.RefreshHz}Hz" : $"{w}×{h} @ {hz}Hz")}{(hdr ? " • HDR" : "")}) — ready to stream via Sunshine/Moonlight with physical monitor OFF!"
                : $"Could not enable {pnp.AdapterName} (approve Administrator prompt to enable PnP device {pnp.InstanceId}).")
            : (ok
                ? $"Disabled Headless Virtual Display ({pnp.AdapterName}) cleanly."
                : $"Could not disable {pnp.AdapterName} (approve Administrator prompt).");

        if (ok)
        {
            LiveEventBus.Emit(
                category: "hardware_audio_display",
                title: enabled ? $"Headless Virtual Display ON ({w}×{h} @ {hz}Hz)" : "Headless Virtual Display OFF",
                summary: summaryMsg,
                severity: "success",
                beforeValue: enabled ? "Disabled" : "Active",
                afterValue: enabled ? $"{w}×{h} @ {hz}Hz{(hdr ? " HDR" : "")}" : "Standby",
                refreshTargets: new[] { "dashboard", "displays" },
                source: "Headless VDD Manager");
        }

        return new
        {
            ok,
            enabled,
            modeApplied,
            hdrApplied,
            usedElevatedRetry,
            gdiDeviceName = appliedDisplay,
            status = GetHeadlessVirtualDisplayStatus(),
            message = summaryMsg
        };
    }
}
