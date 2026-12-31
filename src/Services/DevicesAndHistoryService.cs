using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

public sealed class DeviceHistoryRecord
{
    public string Id { get; set; } = "";
    public string Category { get; set; } = "peripheral"; // display | audio | controller | peripheral | bluetooth | system
    public string SubType { get; set; } = "";            // Monitor, Output, Microphone, Gamepad, Keyboard, Mouse, Camera, GPU, Drive, Network...
    public string Name { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Connection { get; set; } = "";         // HDMI/DP, USB, Bluetooth, PCIe, Audio Endpoint
    public string HardwareId { get; set; } = "";
    public string StateLabel { get; set; } = "Disconnected / Past";
    public bool IsConnectedNow { get; set; }
    public string FirstSeen { get; set; } = "";
    public string LastSeen { get; set; } = "";
    public int TimesSeen { get; set; } = 1;

    // Live transient details (populated on scan, not relied on when disconnected)
    public string? Details { get; set; }
    public string? EndpointId { get; set; }
    public bool? IsCapture { get; set; }
    public bool? IsDefault { get; set; }
    public bool? IsDefaultComms { get; set; }
    public bool? IsPrimary { get; set; }
    public int? VolumePct { get; set; }
    public bool? Muted { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? RefreshHz { get; set; }
    public string? DriverVersion { get; set; }
    public string? PnpInstanceId { get; set; }
    public int? ProblemCode { get; set; }

    // Persistent user settings saved in devices-history.json
    public string Nickname { get; set; } = "";
    public string Role { get; set; } = "";
    public string Notes { get; set; } = "";
    public int? SavedPeakNits { get; set; }
    public int? SavedVolumePct { get; set; }
    public bool Hidden { get; set; }
    public bool IsRawGhost { get; set; }

    public DeviceHistoryRecord Clone() => new()
    {
        Id = Id,
        Category = Category,
        SubType = SubType,
        Name = Name,
        Manufacturer = Manufacturer,
        Connection = Connection,
        HardwareId = HardwareId,
        StateLabel = StateLabel,
        IsConnectedNow = IsConnectedNow,
        FirstSeen = FirstSeen,
        LastSeen = LastSeen,
        TimesSeen = TimesSeen,
        Details = Details,
        EndpointId = EndpointId,
        IsCapture = IsCapture,
        IsDefault = IsDefault,
        IsDefaultComms = IsDefaultComms,
        IsPrimary = IsPrimary,
        VolumePct = VolumePct,
        Muted = Muted,
        Width = Width,
        Height = Height,
        RefreshHz = RefreshHz,
        DriverVersion = DriverVersion,
        PnpInstanceId = PnpInstanceId,
        ProblemCode = ProblemCode,
        Nickname = Nickname,
        Role = Role,
        Notes = Notes,
        SavedPeakNits = SavedPeakNits,
        SavedVolumePct = SavedVolumePct,
        Hidden = Hidden,
        IsRawGhost = IsRawGhost
    };
}

internal static class NativePnpCfgMgr
{
    [StructLayout(LayoutKind.Sequential)]
    public struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    public static DEVPROPKEY KeyBusReportedDesc = new() { fmtid = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), pid = 4 };
    public static DEVPROPKEY KeyDriverDate = new() { fmtid = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), pid = 2 };
    public static DEVPROPKEY KeyDriverVersion = new() { fmtid = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), pid = 3 };
    public static DEVPROPKEY KeyDriverDesc = new() { fmtid = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), pid = 4 };
    public static DEVPROPKEY KeyDriverInfPath = new() { fmtid = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), pid = 5 };
    public static DEVPROPKEY KeyDriverProvider = new() { fmtid = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), pid = 9 };
    public static DEVPROPKEY KeyLocationInfo = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 15 };
    public static DEVPROPKEY KeyService = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 6 };
    public static DEVPROPKEY KeyClass = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 9 };
    public static DEVPROPKEY KeyParent = new() { fmtid = new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), pid = 8 };
    public static DEVPROPKEY KeyInstallDate = new() { fmtid = new Guid("83da6326-97a6-4088-9453-a1923f573b29"), pid = 100 };
    public static DEVPROPKEY KeyFirstInstallDate = new() { fmtid = new Guid("83da6326-97a6-4088-9453-a1923f573b29"), pid = 101 };
    public static DEVPROPKEY KeyLastArrivalDate = new() { fmtid = new Guid("83da6326-97a6-4088-9453-a1923f573b29"), pid = 102 };
    public static DEVPROPKEY KeyLastRemovalDate = new() { fmtid = new Guid("83da6326-97a6-4088-9453-a1923f573b29"), pid = 103 };

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryInfoKeyW(
        Microsoft.Win32.SafeHandles.SafeRegistryHandle hKey,
        IntPtr lpClass,
        IntPtr lpcchClass,
        IntPtr lpReserved,
        IntPtr lpcSubKeys,
        IntPtr lpcbMaxSubKeyLen,
        IntPtr lpcbMaxClassLen,
        IntPtr lpcValues,
        IntPtr lpcbMaxValueNameLen,
        IntPtr lpcbMaxValueLen,
        IntPtr lpcbSecurityDescriptor,
        out long lpftLastWriteTime);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY PropertyKey,
        out uint PropertyType,
        byte[]? PropertyBuffer,
        ref uint PropertyBufferSize,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    public static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern uint CM_Get_Device_ID_ListW(string? pszFilter, char[] Buffer, uint BufferLen, uint ulFlags);

    public const uint CM_GETIDLIST_FILTER_PRESENT = 0x00000100;

    private static readonly Dictionary<string, string> UsbVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["046D"] = "Logitech",
        ["1532"] = "Razer Inc.",
        ["1B1C"] = "Corsair",
        ["1038"] = "SteelSeries",
        ["0951"] = "HyperX / Kingston",
        ["0B05"] = "ASUS ROG",
        ["31E3"] = "Wooting",
        ["3434"] = "Keychron",
        ["045E"] = "Microsoft",
        ["054C"] = "Sony Interactive",
        ["057E"] = "Nintendo",
        ["044F"] = "Thrustmaster",
        ["0EB7"] = "Fanatec",
        ["346E"] = "Moza Racing",
        ["2DC8"] = "8BitDo",
        ["3537"] = "GameSir",
        ["28DE"] = "Valve",
        ["046A"] = "Cherry",
        ["2516"] = "Cooler Master",
        ["320F"] = "Glorious",
        ["0C45"] = "Redragon / Microdia",
        ["1395"] = "Sennheiser / EPOS",
        ["12BA"] = "Sony Computer Ent.",
        ["24C6"] = "PowerA",
        ["0E6F"] = "PDP",
        ["1462"] = "MSI",
        ["048D"] = "ITE / Gigabyte",
        ["26CE"] = "ASRock",
        ["0BDA"] = "Realtek",
        ["8087"] = "Intel"
    };

    public static string? LookupUsbVendor(string? hwOrInstanceId)
    {
        if (string.IsNullOrWhiteSpace(hwOrInstanceId)) return null;
        var m = Regex.Match(hwOrInstanceId, @"VID_([0-9A-Fa-f]{4})", RegexOptions.IgnoreCase);
        if (m.Success && UsbVendors.TryGetValue(m.Groups[1].Value, out var v))
            return v;
        return null;
    }

    public static bool TryLocate(string? instanceId, out uint devInst, out bool isLive)
    {
        devInst = 0;
        isLive = false;
        if (string.IsNullOrWhiteSpace(instanceId)) return false;
        if (CM_Locate_DevNodeW(out devInst, instanceId, 0) == 0 && devInst != 0)
        {
            isLive = true;
            return true;
        }
        // CM_LOCATE_DEVNODE_PHANTOM = 1 reads past/disconnected PnP device nodes too!
        return CM_Locate_DevNodeW(out devInst, instanceId, 1) == 0 && devInst != 0;
    }

    public static string? GetStringProp(uint devInst, ref DEVPROPKEY key)
    {
        if (devInst == 0) return null;
        uint size = 512;
        byte[] buf = new byte[size];
        uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out uint propType, buf, ref size, 0);
        if (cr == 26 && size > 0 && size <= 8192) // CR_BUFFER_SMALL
        {
            buf = new byte[size];
            cr = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buf, ref size, 0);
        }
        if (cr != 0 || propType != 18 || size < 2) return null; // DEVPROP_TYPE_STRING = 18
        return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0', ' ');
    }

    public static string? GetFileTimeProp(uint devInst, ref DEVPROPKEY key, bool includeTime = false)
    {
        if (devInst == 0) return null;
        uint size = 16;
        byte[] buf = new byte[size];
        if (CM_Get_DevNode_PropertyW(devInst, ref key, out uint propType, buf, ref size, 0) != 0) return null;
        if (propType == 16 && size >= 8) // DEVPROP_TYPE_FILETIME
        {
            try
            {
                long ft = BitConverter.ToInt64(buf, 0);
                if (ft > 0)
                {
                    var dt = DateTime.FromFileTimeUtc(ft).ToLocalTime();
                    return dt.ToString(includeTime ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd");
                }
            }
            catch { }
        }
        return null;
    }

    public static string? GetRegistryKeyLastWriteLocal(RegistryKey? key)
    {
        if (key == null) return null;
        try
        {
            if (RegQueryInfoKeyW(
                key.Handle,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                out long ft) == 0 && ft > 0)
            {
                return DateTime.FromFileTimeUtc(ft).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            }
        }
        catch { }
        return null;
    }

    public static (string? FirstSeen, string? LastSeen) GetHistoricalTimestampsForInstance(string? pnpInstanceId)
    {
        if (string.IsNullOrWhiteSpace(pnpInstanceId)) return (null, null);
        string? first = null;
        string? last = null;
        if (TryLocate(pnpInstanceId, out uint devInst, out _))
        {
            first = GetFileTimeProp(devInst, ref KeyFirstInstallDate, includeTime: true)
                 ?? GetFileTimeProp(devInst, ref KeyInstallDate, includeTime: true);
            string? rem = GetFileTimeProp(devInst, ref KeyLastRemovalDate, includeTime: true);
            string? arr = GetFileTimeProp(devInst, ref KeyLastArrivalDate, includeTime: true);
            if (!string.IsNullOrEmpty(rem) && !string.IsNullOrEmpty(arr))
                last = string.CompareOrdinal(rem, arr) >= 0 ? rem : arr;
            else
                last = rem ?? arr ?? first;
        }
        if (string.IsNullOrEmpty(last))
        {
            try
            {
                using var rk = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{pnpInstanceId}");
                last = GetRegistryKeyLastWriteLocal(rk);
                first ??= last;
            }
            catch { }
        }
        return (first, last);
    }

    public static (string? FirstSeen, string? LastSeen) GetAudioEndpointTimestamps(string flowSubKey, string guidKey, string fullEndpointId)
    {
        var (first, last) = GetHistoricalTimestampsForInstance($@"SWD\MMDEVAPI\{fullEndpointId}");
        if (string.IsNullOrEmpty(last))
        {
            try
            {
                using var epKey = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowSubKey}\{guidKey}");
                last = GetRegistryKeyLastWriteLocal(epKey);
                first ??= last;
            }
            catch { }
        }
        return (first, last);
    }

    public static (bool HasStatus, uint StatusFlags, int ProblemCode) GetStatusAndProblem(uint devInst)
    {
        if (devInst == 0) return (false, 0, 0);
        if (CM_Get_DevNode_Status(out uint st, out uint prob, devInst, 0) == 0)
            return (true, st, (int)prob);
        return (false, 0, 0);
    }

    public static string ExplainProblemCode(int code, bool connected)
    {
        if (!connected && code == 0) return "Disconnected / Unplugged (No driver fault recorded)";
        return code switch
        {
            0 => "OK (0) — Device is working properly",
            1 => "Code 1 — Device is not configured correctly (reinstall driver)",
            10 => "Code 10 — Device cannot start (try Restart Device or check USB power/cable)",
            12 => "Code 12 — Not enough free PCIe/IRQ resources",
            14 => "Code 14 — Restart required to complete setup",
            18 => "Code 18 — Reinstall drivers for this device",
            19 => "Code 19 — Registry configuration incomplete/damaged",
            22 => "Code 22 — Device is currently Disabled in Windows (click Enable Device to restore)",
            24 => "Code 24 — Device not present or unplugged",
            28 => "Code 28 — Drivers are not installed for this device",
            31 => "Code 31 — Windows cannot load the required drivers",
            32 => "Code 32 — Driver service start type is disabled",
            37 => "Code 37 — Windows cannot initialize the device driver",
            39 => "Code 39 — Driver corrupted or missing",
            43 => "Code 43 — Device reported a hardware/USB descriptor fault (try Restart Device or direct motherboard port)",
            45 => "Code 45 — Currently not connected to the computer",
            47 => "Code 47 — Prepared for safe removal",
            48 => "Code 48 — Driver blocked from starting",
            52 => "Code 52 — Unsigned driver signature error",
            _ => $"Code {code} — Windows Configuration Manager problem flag"
        };
    }
}

public sealed class DevicesAndHistoryService
{
    private readonly ProcessRunner _runner;
    private readonly string _ledgerPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "devices-history.json");
    private readonly object _lock = new();
    private readonly Lock _scanGateLock = new();
    private Dictionary<string, DeviceHistoryRecord> _ledger = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _forgottenIds = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded;
    private DateTime _lastScanUtc = DateTime.MinValue;
    private volatile List<DeviceHistoryRecord>? _cachedSnapshot;
    private volatile List<DeviceHistoryRecord>? _fastItemsSnap;
    private int _bgScanRunning;
    private List<string> _lastDiagnostics = new();
    private readonly ConcurrentDictionary<string, string> _endpointNameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _endpointFmtCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string? BusDesc, string? DrvVer)> _pnpPropCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly PropertyKey PkeyAudioEngineDeviceFormat = new(new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), 0);

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct DEVMODE
    {
        private const int CCHDEVICENAME = 32;
        private const int CCHFORMNAME = 32;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCHDEVICENAME)] public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCHFORMNAME)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

    public DevicesAndHistoryService(ProcessRunner runner)
    {
        _runner = runner;
    }

    private AudioAndMicService? _audio;
    private HdrGuardAndModUpdaterService? _hdrGuard;

    public void AttachLiveDeviceServices(AudioAndMicService audio, HdrGuardAndModUpdaterService hdrGuard)
    {
        _audio = audio;
        _hdrGuard = hdrGuard;
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(_ledgerPath))
            {
                var list = JsonSerializer.Deserialize<List<DeviceHistoryRecord>>(File.ReadAllText(_ledgerPath), JsonOpts);
                if (list != null)
                {
                    foreach (var d in list)
                    {
                        if (!string.IsNullOrWhiteSpace(d.Id))
                            _ledger[d.Id] = d;
                    }
                }
            }
        }
        catch { }
    }

    private void SaveLedger()
    {
        try
        {
            string dir = Path.GetDirectoryName(_ledgerPath)!;
            Directory.CreateDirectory(dir);
            string tmpPath = _ledgerPath + ".tmp";
            string json = JsonSerializer.Serialize(_ledger.Values.OrderBy(x => x.Category).ThenBy(x => x.Name).ToList(), JsonOpts);
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, _ledgerPath, overwrite: true);
        }
        catch { }
    }

    public void InvalidateAndRescanBackground()
    {
        _pnpPropCache.Clear();
        _endpointNameCache.Clear();
        _endpointFmtCache.Clear();
        TriggerBackgroundScanIfIdle();
    }

    private void TriggerBackgroundScanIfIdle()
    {
        if (Interlocked.CompareExchange(ref _bgScanRunning, 1, 0) != 0) return;
        _ = Task.Run(() =>
        {
            try { ExecuteFullScanAndSwap(); }
            catch { }
            finally { Interlocked.Exchange(ref _bgScanRunning, 0); }
        });
    }

    private List<DeviceHistoryRecord> ExecuteFullScanAndSwap()
    {
        lock (_scanGateLock)
        {
            Dictionary<string, DeviceHistoryRecord> working;
            lock (_lock)
            {
                EnsureLoaded();
                _forgottenIds.Clear();
                working = new Dictionary<string, DeviceHistoryRecord>(_ledger.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var kv in _ledger)
                {
                    var clone = kv.Value.Clone();
                    clone.IsConnectedNow = false;
                    clone.StateLabel = "Disconnected / Past";
                    clone.IsDefault = false;
                    clone.IsDefaultComms = false;
                    clone.IsPrimary = false;
                    working[kv.Key] = clone;
                }
            }

            var diags = new List<string>();
            ScanIntoWorkingLedger(working, diags);

            lock (_lock)
            {
                foreach (var fid in _forgottenIds)
                {
                    if (working.TryGetValue(fid, out var wRec) && !wRec.IsConnectedNow)
                        working.Remove(fid);
                }
                foreach (var kv in working)
                {
                    if (_ledger.TryGetValue(kv.Key, out var curLive))
                    {
                        kv.Value.Nickname = curLive.Nickname;
                        kv.Value.Role = curLive.Role;
                        kv.Value.Notes = curLive.Notes;
                        kv.Value.Hidden = curLive.Hidden;
                        kv.Value.SavedPeakNits = curLive.SavedPeakNits;
                        kv.Value.SavedVolumePct = curLive.SavedVolumePct;
                    }
                }

                _ledger = working;
                _lastDiagnostics = diags;
                _lastScanUtc = DateTime.UtcNow;
                var immutableSnap = _ledger.Values.Select(r => r.Clone()).ToList();
                _cachedSnapshot = immutableSnap;
                _fastItemsSnap = immutableSnap;
                SaveLedger();
                return immutableSnap;
            }
        }
    }

    public (int CtrlCount, int MouseCount, int KbdCount, int WheelCount, List<string> Controllers, List<string> Wheels) GetFastConnectedInputSummary()
    {
        var snap = _fastItemsSnap;
        bool triggerBgScan = false;
        if (snap == null)
        {
            if (Monitor.TryEnter(_lock, 5))
            {
                try
                {
                    EnsureLoaded();
                    snap = _cachedSnapshot ?? _ledger.Values.Select(r => r.Clone()).ToList();
                    _fastItemsSnap = snap;
                    if (_cachedSnapshot == null || (DateTime.UtcNow - _lastScanUtc).TotalSeconds > 120)
                        triggerBgScan = true;
                }
                finally { Monitor.Exit(_lock); }
            }
            else
            {
                try
                {
                    if (File.Exists(_ledgerPath))
                        snap = JsonSerializer.Deserialize<List<DeviceHistoryRecord>>(File.ReadAllText(_ledgerPath), JsonOpts) ?? new();
                }
                catch { }
                snap ??= new List<DeviceHistoryRecord>();
            }
        }
        else if (_cachedSnapshot == null || (DateTime.UtcNow - _lastScanUtc).TotalSeconds > 120)
        {
            triggerBgScan = true;
        }

        if (triggerBgScan)
        {
            TriggerBackgroundScanIfIdle();
        }

        int ctrlCount = 0, mouseCount = 0, kbdCount = 0, wheelCount = 0;
        var controllers = new List<string>();
        var wheels = new List<string>();
        foreach (var d in snap)
        {
            if (!d.IsConnectedNow || d.Hidden || d.IsRawGhost) continue;
            string nm = string.IsNullOrWhiteSpace(d.Nickname) ? d.Name : d.Nickname;
            if (d.Category == "controller") { ctrlCount++; controllers.Add(nm); }
            else if (d.Category == "peripheral")
            {
                if (Regex.IsMatch(nm, @"(?i)(wheel|pedal|shifter|hotas|thrustmaster|fanatec|moza|g29|g920|g923|sim|flight|stick)"))
                { wheelCount++; wheels.Add(nm); }
                else if (Regex.IsMatch(nm, @"(?i)(mouse|deathadder|viper|basilisk|g\s?pro|superlight|pulsefire)")) mouseCount++;
                else if (Regex.IsMatch(nm, @"(?i)(keyboard|blackwidow|huntsman|wooting|keychron|apex|k70|tastatur)")) kbdCount++;
            }
        }
        return (ctrlCount, mouseCount, kbdCount, wheelCount, controllers, wheels);
    }

    public object GetAllDevicesAndHistory(bool forceRescan = false, bool includeHidden = false, bool includeGhosts = false)
    {
        List<DeviceHistoryRecord>? allItems = null;
        if (forceRescan || _cachedSnapshot == null)
        {
            allItems = ExecuteFullScanAndSwap();
        }

        List<string> diags;
        string scannedStamp;
        lock (_lock)
        {
            EnsureLoaded();
            if (!forceRescan && (DateTime.UtcNow - _lastScanUtc).TotalMinutes >= 5)
            {
                // Stale-while-revalidate: serve immutable cached snapshot in <1 ms and swap atomically in background
                TriggerBackgroundScanIfIdle();
            }

            allItems ??= _cachedSnapshot ?? _ledger.Values.Select(r => r.Clone()).ToList();
            diags = _lastDiagnostics.ToList();
            scannedStamp = (_lastScanUtc > DateTime.MinValue ? _lastScanUtc.ToLocalTime() : DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss");
        }

        var items = allItems
            .Where(d => (includeHidden || !d.Hidden) && (includeGhosts || !d.IsRawGhost))
            .OrderByDescending(d => d.IsConnectedNow)
            .ThenBy(d => CategoryOrder(d.Category))
            .ThenBy(d => string.IsNullOrWhiteSpace(d.Nickname) ? d.Name : d.Nickname)
            .ToList();

        var activeScreens = Screen.AllScreens.Select((s, i) =>
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            int hz = 0, w = s.Bounds.Width, h = s.Bounds.Height;
            if (EnumDisplaySettings(s.DeviceName, -1, ref dm))
            {
                if (dm.dmPelsWidth > 0) w = dm.dmPelsWidth;
                if (dm.dmPelsHeight > 0) h = dm.dmPelsHeight;
                hz = dm.dmDisplayFrequency;
            }
            return new
            {
                index = i + 1,
                deviceName = s.DeviceName,
                isPrimary = s.Primary,
                width = w,
                height = h,
                hz,
                bounds = $"{s.Bounds.X},{s.Bounds.Y} ({w}x{h})"
            };
        }).ToList();

        return new
        {
            ok = true,
            scannedAt = scannedStamp,
            summary = new
            {
                total = items.Count,
                connectedNow = items.Count(d => d.IsConnectedNow),
                pastOrDisconnected = items.Count(d => !d.IsConnectedNow),
                rawGhostsHidden = allItems.Count(d => d.IsRawGhost),
                activeScreensCount = activeScreens.Count,
                displays = items.Count(d => d.Category == "display"),
                audio = items.Count(d => d.Category == "audio"),
                controllers = items.Count(d => d.Category == "controller"),
                peripherals = items.Count(d => d.Category == "peripheral"),
                bluetooth = items.Count(d => d.Category == "bluetooth"),
                system = items.Count(d => d.Category == "system")
            },
            activeScreens,
            diagnostics = diags,
            devices = items
        };
    }

    public DeviceHistoryRecord? GetDeviceById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (_cachedSnapshot == null)
            ExecuteFullScanAndSwap();
        lock (_lock)
        {
            EnsureLoaded();
            return _ledger.TryGetValue(id, out var rec) ? rec.Clone() : null;
        }
    }

    public object ApplySavedDevicePreferencesIfConfigured(string deviceIdOrName)
    {
        string key = (deviceIdOrName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(key))
            return new { ok = false, applied = false, message = "Device identifier is required." };

        DeviceHistoryRecord? rec = null;
        lock (_lock)
        {
            EnsureLoaded();
            if (!_ledger.TryGetValue(key, out rec))
            {
                rec = _ledger.Values.FirstOrDefault(r =>
                    (!string.IsNullOrWhiteSpace(r.EndpointId) && r.EndpointId.Equals(key, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrWhiteSpace(r.HardwareId) && r.HardwareId.Equals(key, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrWhiteSpace(r.PnpInstanceId) && r.PnpInstanceId.Equals(key, StringComparison.OrdinalIgnoreCase))
                    || r.Name.Equals(key, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(r.Nickname) && r.Nickname.Equals(key, StringComparison.OrdinalIgnoreCase)));

                if (rec == null && key.Length >= 3)
                {
                    rec = _ledger.Values
                        .OrderByDescending(r => r.IsConnectedNow)
                        .FirstOrDefault(r =>
                            r.Name.Contains(key, StringComparison.OrdinalIgnoreCase)
                            || (!string.IsNullOrWhiteSpace(r.Nickname) && r.Nickname.Contains(key, StringComparison.OrdinalIgnoreCase)));
                }
            }
            rec = rec?.Clone();
        }

        if (rec == null)
            return new { ok = false, applied = false, message = $"Device '{key}' not found in ledger." };

        var appliedItems = new List<string>();
        int? appliedVolumePct = null;
        int? appliedPeakNits = null;

        if (rec.SavedVolumePct is > 0 && (rec.Category.Equals("audio", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(rec.EndpointId)))
        {
            int vol = Math.Clamp(rec.SavedVolumePct.Value, 1, 100);
            appliedVolumePct = vol;
            if (!PcProfileManager.PortableIsolatedMode && _audio != null)
            {
                string epId = !string.IsNullOrWhiteSpace(rec.EndpointId) ? rec.EndpointId! : rec.Id;
                try
                {
                    _audio.SetDeviceVolumeOrMute(epId, vol, mute: false, isCapture: rec.IsCapture == true);
                }
                catch { }
            }
            appliedItems.Add($"Volume -> {vol}%");
        }

        if (rec.SavedPeakNits is > 0 && rec.Category.Equals("display", StringComparison.OrdinalIgnoreCase))
        {
            int nits = Math.Clamp(rec.SavedPeakNits.Value, 400, 2000);
            appliedPeakNits = nits;
            try
            {
                var hdr = _hdrGuard ?? new HdrGuardAndModUpdaterService(_runner);
                var nCfg = hdr.LoadNitsConfig();
                bool isTv = rec.SubType.Equals("TV", StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(PcProfileManager.Current.CouchTvDisplayMatch) && NativeDisplaySwitchHelper.MatchesDisplayHint(rec.Name, PcProfileManager.Current.CouchTvDisplayMatch))
                    || rec.Name.Contains("TV", StringComparison.OrdinalIgnoreCase)
                    || rec.Name.Contains("SSCR", StringComparison.OrdinalIgnoreCase);
                if (isTv) nCfg.Tv48PeakNits = Math.Clamp(nits, 400, 1500);
                else nCfg.Desk32PeakNits = nits;
                hdr.SaveNitsConfig(nCfg);
                hdr.SyncPeakNitsForDisplay(rec.Name, overrideNits: nits);
            }
            catch { }
            appliedItems.Add($"Peak HDR Nits -> {nits} nits");
        }

        bool didApply = appliedItems.Count > 0;
        if (didApply)
            _runner.Log("Device Profile", $"Applied saved profile for {(string.IsNullOrWhiteSpace(rec.Nickname) ? rec.Name : rec.Nickname)}: {string.Join(", ", appliedItems)}");

        return new
        {
            ok = true,
            applied = didApply,
            deviceId = rec.Id,
            appliedVolumePct,
            appliedPeakNits,
            message = didApply
                ? $"Applied saved preferences for {(string.IsNullOrWhiteSpace(rec.Nickname) ? rec.Name : rec.Nickname)} ({string.Join(", ", appliedItems)})."
                : $"No active non-zero volume/nits preference configured for {(string.IsNullOrWhiteSpace(rec.Nickname) ? rec.Name : rec.Nickname)}."
        };
    }

    public object SaveDevicePreferences(JsonElement body)
    {
        DeviceHistoryRecord recCopy;
        bool applyNow = body.TryGetProperty("applyNow", out var anEl)
            && (anEl.ValueKind == JsonValueKind.True
                || (anEl.ValueKind == JsonValueKind.String && string.Equals(anEl.GetString(), "true", StringComparison.OrdinalIgnoreCase)));

        lock (_lock)
        {
            EnsureLoaded();
            string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(id) || !_ledger.TryGetValue(id, out var rec))
                return new { ok = false, message = "Device not found in history ledger." };

            if (body.TryGetProperty("nickname", out var nk)) rec.Nickname = (nk.GetString() ?? "").Trim();
            if (body.TryGetProperty("role", out var rl)) rec.Role = (rl.GetString() ?? "").Trim();
            if (body.TryGetProperty("notes", out var nt)) rec.Notes = (nt.GetString() ?? "").Trim();
            if (body.TryGetProperty("hidden", out var hd) && (hd.ValueKind == JsonValueKind.True || hd.ValueKind == JsonValueKind.False))
                rec.Hidden = hd.GetBoolean();
            if (body.TryGetProperty("savedPeakNits", out var pn))
                rec.SavedPeakNits = pn.ValueKind == JsonValueKind.Number ? pn.GetInt32() : null;
            if (body.TryGetProperty("savedVolumePct", out var vp))
                rec.SavedVolumePct = vp.ValueKind == JsonValueKind.Number ? Math.Clamp(vp.GetInt32(), 0, 100) : null;

            SaveLedger();
            var immutableSnap = _ledger.Values.Select(r => r.Clone()).ToList();
            _cachedSnapshot = immutableSnap;
            _fastItemsSnap = immutableSnap;
            recCopy = rec.Clone();
        }

        object? appliedResult = null;
        string extraMsg = "";
        if (applyNow || (recCopy.IsConnectedNow && ((body.TryGetProperty("savedPeakNits", out _) && recCopy.SavedPeakNits is > 0) || (body.TryGetProperty("savedVolumePct", out _) && recCopy.SavedVolumePct is > 0))))
        {
            if (applyNow || !body.TryGetProperty("applyNow", out _))
            {
                appliedResult = ApplySavedDevicePreferencesIfConfigured(recCopy.Id);
                if (applyNow)
                    extraMsg = " (applied live)";
            }
        }

        return new
        {
            ok = true,
            device = recCopy,
            applied = appliedResult,
            message = $"Saved settings for {(string.IsNullOrWhiteSpace(recCopy.Nickname) ? recCopy.Name : recCopy.Nickname)}{extraMsg}."
        };
    }

    public object ForgetDevice(string id)
    {
        lock (_lock)
        {
            EnsureLoaded();
            if (string.IsNullOrWhiteSpace(id) || !_ledger.TryGetValue(id, out var rec))
                return new { ok = false, message = "Device not found." };
            if (rec.IsConnectedNow)
                return new { ok = false, message = "Cannot forget a currently connected device — hide it instead or disconnect first." };
            _ledger.Remove(id);
            _forgottenIds.Add(id);
            SaveLedger();
            var immutableSnap = _ledger.Values.Select(r => r.Clone()).ToList();
            _cachedSnapshot = immutableSnap;
            _fastItemsSnap = immutableSnap;
            return new { ok = true, message = $"Removed '{rec.Name}' from history." };
        }
    }

    public object ExecuteBulkDeviceLedgerAction(string action, List<string>? ids)
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        var idSet = new HashSet<string>(ids ?? new(), StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            EnsureLoaded();
            int affected = 0;
            switch (act)
            {
                case "hide_selected":
                    foreach (var id in idSet) if (_ledger.TryGetValue(id, out var r) && !r.Hidden) { r.Hidden = true; affected++; }
                    break;
                case "unhide_selected":
                    foreach (var id in idSet) if (_ledger.TryGetValue(id, out var r) && r.Hidden) { r.Hidden = false; affected++; }
                    break;
                case "unhide_all":
                    foreach (var r in _ledger.Values) if (r.Hidden) { r.Hidden = false; affected++; }
                    break;
                case "forget_selected":
                    foreach (var id in idSet)
                    {
                        if (_ledger.TryGetValue(id, out var r) && !r.IsConnectedNow)
                        {
                            _ledger.Remove(id);
                            _forgottenIds.Add(id);
                            affected++;
                        }
                    }
                    break;
                case "forget_all_disconnected":
                    foreach (var kv in _ledger.Where(kv => !kv.Value.IsConnectedNow).ToList())
                    {
                        _ledger.Remove(kv.Key);
                        _forgottenIds.Add(kv.Key);
                        affected++;
                    }
                    break;
                case "reset_all_custom_profiles":
                    foreach (var r in _ledger.Values)
                    {
                        if (!string.IsNullOrEmpty(r.Nickname) || !string.IsNullOrEmpty(r.Role) || !string.IsNullOrEmpty(r.Notes) || r.SavedPeakNits.HasValue || r.SavedVolumePct.HasValue)
                        {
                            r.Nickname = ""; r.Role = ""; r.Notes = ""; r.SavedPeakNits = null; r.SavedVolumePct = null;
                            affected++;
                        }
                    }
                    break;
                default:
                    return new { ok = false, message = $"Unknown bulk device action: {act}" };
            }
            SaveLedger();
            var immutableSnap = _ledger.Values.Select(r => r.Clone()).ToList();
            _cachedSnapshot = immutableSnap;
            _fastItemsSnap = immutableSnap;
            return new { ok = true, action = act, affected, message = $"Device bulk action '{act}' applied to {affected} device(s)!" };
        }
    }

    public static string? NormalizeDisplayTopologyMode(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "internal" or "desk" => "Desk",
        "external" or "tv" => "TV",
        "extend" or "both" or "dual" => "Extend",
        "clone" or "duplicate" => "Clone",
        "toggle" => "Toggle",
        _ => null
    };

    public async Task<object> SwitchDisplayTopologyAsync(string mode, HardwareAndTvService? hwTv = null, bool? powerOffTvOverride = null)
    {
        string? normalized = NormalizeDisplayTopologyMode(mode);
        if (normalized == null)
            return new { ok = false, message = $"Unknown display topology '{mode}'." };

        if (hwTv != null)
            return await hwTv.SwitchDisplayModeAsync(normalized, powerOffTvOverride);

        bool powerOff = powerOffTvOverride ?? PcProfileManager.Current.AutoPowerOffTvOnDeskSwitch;
        return await NativeDisplaySwitchHelper.ToggleOrSwitchAsync(normalized, powerOff, _runner, null, new HdrGuardAndModUpdaterService(_runner));
    }

    public object SwitchDisplayTopology(string mode) =>
        SwitchDisplayTopologyAsync(mode).GetAwaiter().GetResult();

    public object OpenWindowsDeviceSettings(string target)
    {
        string? uri = target.ToLowerInvariant() switch
        {
            "display" => "ms-settings:display",
            "sound" => "ms-settings:sound",
            "bluetooth" => "ms-settings:bluetooth",
            "devices" => "ms-settings:connecteddevices",
            "usb" => "ms-settings:usb",
            "joy" => "joy.cpl",
            "devmgmt" => "devmgmt.msc",
            _ => null
        };
        if (uri == null) return new { ok = false, message = $"Unknown settings target '{target}'." };
        _runner.LaunchDetached(uri);
        return new { ok = true, message = $"Opened Windows Settings ({target})." };
    }

    private static int CategoryOrder(string cat) => cat switch
    {
        "display" => 1,
        "audio" => 2,
        "controller" => 3,
        "bluetooth" => 4,
        "peripheral" => 5,
        "system" => 6,
        _ => 9
    };

    private static bool IsPlaceholderLastSeen(string? s) =>
        string.IsNullOrWhiteSpace(s) || s.Equals("Previously Seen", StringComparison.OrdinalIgnoreCase);

    private static void Upsert(Dictionary<string, DeviceHistoryRecord> targetLedger, DeviceHistoryRecord live, string now)
    {
        if (string.IsNullOrWhiteSpace(live.Id) || string.IsNullOrWhiteSpace(live.Name)) return;
        if (!live.IsConnectedNow && IsPlaceholderLastSeen(live.LastSeen) && !string.IsNullOrWhiteSpace(live.PnpInstanceId))
        {
            var (pFirst, pLast) = NativePnpCfgMgr.GetHistoricalTimestampsForInstance(live.PnpInstanceId);
            if (!string.IsNullOrWhiteSpace(pLast)) live.LastSeen = pLast;
            if (string.IsNullOrWhiteSpace(live.FirstSeen) && !string.IsNullOrWhiteSpace(pFirst)) live.FirstSeen = pFirst;
        }
        if (targetLedger.TryGetValue(live.Id, out var existing))
        {
            existing.Category = live.Category;
            existing.SubType = live.SubType;
            existing.Name = live.Name;
            if (!string.IsNullOrWhiteSpace(live.Manufacturer)) existing.Manufacturer = live.Manufacturer;
            if (!string.IsNullOrWhiteSpace(live.Connection)) existing.Connection = live.Connection;
            if (!string.IsNullOrWhiteSpace(live.HardwareId)) existing.HardwareId = live.HardwareId;
            existing.StateLabel = live.StateLabel;
            if (live.IsConnectedNow)
            {
                if (!existing.IsConnectedNow) existing.TimesSeen++;
                existing.LastSeen = now;
            }
            else if (IsPlaceholderLastSeen(existing.LastSeen) && !IsPlaceholderLastSeen(live.LastSeen))
            {
                existing.LastSeen = live.LastSeen;
            }
            existing.IsConnectedNow = live.IsConnectedNow;
            existing.Details = live.Details;
            existing.EndpointId = live.EndpointId;
            existing.IsCapture = live.IsCapture;
            existing.IsDefault = live.IsDefault;
            existing.IsDefaultComms = live.IsDefaultComms;
            existing.IsPrimary = live.IsPrimary;
            existing.VolumePct = live.VolumePct;
            existing.Muted = live.Muted;
            existing.Width = live.Width;
            existing.Height = live.Height;
            existing.RefreshHz = live.RefreshHz;
            existing.DriverVersion = live.DriverVersion;
            if (!string.IsNullOrWhiteSpace(live.PnpInstanceId)) existing.PnpInstanceId = live.PnpInstanceId;
            existing.ProblemCode = live.ProblemCode;
            existing.IsRawGhost = live.IsRawGhost;
            if (string.IsNullOrWhiteSpace(existing.FirstSeen)) existing.FirstSeen = !string.IsNullOrWhiteSpace(live.FirstSeen) ? live.FirstSeen : (!IsPlaceholderLastSeen(existing.LastSeen) ? existing.LastSeen : now);
            if (!string.IsNullOrWhiteSpace(live.FirstSeen) && string.CompareOrdinal(live.FirstSeen, existing.FirstSeen) < 0)
                existing.FirstSeen = live.FirstSeen;
            if (IsPlaceholderLastSeen(existing.LastSeen))
                existing.LastSeen = !IsPlaceholderLastSeen(live.LastSeen) ? live.LastSeen : existing.FirstSeen;
        }
        else
        {
            string resolvedLast = live.IsConnectedNow
                ? now
                : (!IsPlaceholderLastSeen(live.LastSeen) ? live.LastSeen : (!string.IsNullOrWhiteSpace(live.FirstSeen) ? live.FirstSeen : "Previously Seen"));
            live.FirstSeen = !string.IsNullOrWhiteSpace(live.FirstSeen) ? live.FirstSeen : (!IsPlaceholderLastSeen(resolvedLast) ? resolvedLast : now);
            live.LastSeen = resolvedLast;
            live.TimesSeen = 1;
            targetLedger[live.Id] = live;
        }
    }

    private void ScanIntoWorkingLedger(Dictionary<string, DeviceHistoryRecord> working, List<string> diags)
    {
        string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        // Direct in-process cfgmgr32.dll CM_Locate_DevNodeW checks against isolated working clones (zero lock contention & zero in-place snapshot mutation!)
        ScanDisplays(working, diags, now);
        ScanAudioEndpoints(working, diags, now);
        ScanRegistryPnpHistory(working, now);
        ScanBluetoothHistory(working, now);
        ScanSystemAdapters(working, diags, now);
    }

    private static void ScanDisplays(Dictionary<string, DeviceHistoryRecord> working, List<string> diags, string now)
    {
        // Read ALL monitors ever seen by Windows from Enum\DISPLAY, deduplicated by model name
        var byModel = new Dictionary<string, (string ModelKey, string Mfg, string PnpId, bool Connected, int Ports)>(StringComparer.OrdinalIgnoreCase);
        var activeScreens = Screen.AllScreens;
        try
        {
            using var dispRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\DISPLAY");
            if (dispRoot != null)
            {
                foreach (var modelKeyName in dispRoot.GetSubKeyNames())
                {
                    if (modelKeyName.StartsWith("Default_Monitor", StringComparison.OrdinalIgnoreCase)) continue;
                    using var modelKey = dispRoot.OpenSubKey(modelKeyName);
                    if (modelKey == null) continue;
                    foreach (var instName in modelKey.GetSubKeyNames())
                    {
                        using var instKey = modelKey.OpenSubKey(instName);
                        if (instKey == null) continue;
                        string pnpId = $@"DISPLAY\{modelKeyName}\{instName}";
                        NativePnpCfgMgr.TryLocate(pnpId, out _, out bool connected);
                        string friendly = CleanDeviceDesc(instKey.GetValue("FriendlyName")?.ToString() ?? instKey.GetValue("DeviceDesc")?.ToString() ?? "").Trim('(', ')', ' ');
                        string mfg = CleanDeviceDesc(instKey.GetValue("Mfg")?.ToString() ?? "");
                        if (string.IsNullOrWhiteSpace(friendly) || friendly.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase))
                            friendly = modelKeyName;
                        // Canonicalize short variants (e.g. "XG32UCWMG" vs "ROG STRIX XG32UCWMG")
                        string dedupeKey = Regex.Replace(friendly.ToLowerInvariant(), @"[^a-z0-9]", "");
                        if (byModel.TryGetValue(dedupeKey, out var cur))
                        {
                            byModel[dedupeKey] = (cur.ModelKey, string.IsNullOrWhiteSpace(cur.Mfg) ? mfg : cur.Mfg, connected ? pnpId : cur.PnpId, cur.Connected || connected, cur.Ports + 1);
                        }
                        else
                        {
                            byModel[dedupeKey] = (friendly, mfg, pnpId, connected, 1);
                        }
                    }
                }
            }
        }
        catch (Exception ex) { diags.Add($"dispErr={ex.GetType().Name}:{ex.Message}"); }

        // Merge "XG32UCWMG" into "ROG STRIX XG32UCWMG" if the longer EDID name exists
        var allKeys = byModel.Keys.ToList();
        foreach (var shortKey in allKeys)
        {
            if (!byModel.ContainsKey(shortKey)) continue;
            var longer = byModel.Keys.FirstOrDefault(k => k != shortKey && k.Length > shortKey.Length && k.Contains(shortKey));
            if (longer != null && byModel.TryGetValue(shortKey, out var sv) && byModel.TryGetValue(longer, out var lv))
            {
                byModel[longer] = (lv.ModelKey, string.IsNullOrWhiteSpace(lv.Mfg) ? sv.Mfg : lv.Mfg, sv.Connected ? sv.PnpId : lv.PnpId, lv.Connected || sv.Connected, lv.Ports + sv.Ports);
                byModel.Remove(shortKey);
            }
        }

        int connectedModelsCount = byModel.Values.Count(v => v.Connected);
        string cfgTvName = PcProfileManager.Current.LgTvName;
        foreach (var kv in byModel)
        {
            var d = kv.Value;
            int? w = null, h = null, hz = null;
            bool isPrimary = false;
            string details = $"{d.Ports} port(s) seen";
            bool isTvModel = d.ModelKey.Contains("TV", StringComparison.OrdinalIgnoreCase)
                || d.ModelKey.Contains("SSCR", StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(d.ModelKey, @"(?i)\bOLED(42|48|55|65|77|83|97)\b")
                || (!string.IsNullOrWhiteSpace(cfgTvName) && d.ModelKey.Contains(cfgTvName, StringComparison.OrdinalIgnoreCase));
            if (d.Connected && activeScreens.Length == 1)
            {
                var sc = activeScreens[0];
                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                int sw = sc.Bounds.Width, sh = sc.Bounds.Height, shz = 0;
                if (EnumDisplaySettings(sc.DeviceName, -1, ref dm)) { sw = dm.dmPelsWidth; sh = dm.dmPelsHeight; shz = dm.dmDisplayFrequency; }
                // If only 1 display model is connected on this PC, it IS the active screen (including 60/120 Hz desk monitors!).
                // When 2+ displays are physically connected (e.g. Desk 240 Hz + Standby 120 Hz TV), distinguish by TV vs high-Hz monitor.
                bool hasConnectedTv = byModel.Values.Any(v => v.Connected && (v.ModelKey.Contains("TV", StringComparison.OrdinalIgnoreCase) || v.ModelKey.Contains("SSCR", StringComparison.OrdinalIgnoreCase)));
                bool matchesActive = connectedModelsCount <= 1 || !hasConnectedTv
                    ? true
                    : (isTvModel ? (shz > 0 && shz <= 125) : (shz > 125));
                if (matchesActive)
                {
                    w = sw; h = sh; hz = shz; isPrimary = sc.Primary;
                    details = $"{w}x{h} @ {hz}Hz{(isPrimary ? " • Primary" : "")} • {d.Ports} port(s) seen";
                }
                else
                {
                    details = $"Connected (Standby / Inactive Output) • {d.Ports} port(s) seen";
                }
            }
            else if (d.Connected && activeScreens.Length >= 2)
            {
                details = $"Active in multi-display topology • {d.Ports} port(s) seen";
            }

            Upsert(working, new DeviceHistoryRecord
            {
                Id = $"display:{kv.Key}",
                Category = "display",
                SubType = isTvModel ? "TV" : "Monitor",
                Name = d.ModelKey,
                Manufacturer = d.Mfg,
                Connection = "HDMI / DisplayPort",
                HardwareId = d.PnpId,
                PnpInstanceId = d.PnpId,
                IsConnectedNow = d.Connected,
                StateLabel = d.Connected ? (isPrimary ? "Active / Primary" : (activeScreens.Length == 1 ? "Connected / Standby" : "Active / Connected")) : "Disconnected / Past",
                Details = details,
                Width = w,
                Height = h,
                RefreshHz = hz,
                IsPrimary = isPrimary
            }, now);
        }
    }

    private static string? TryReadRegistryAudioEndpointName(string flowSubKey, string guidKey, out int devState)
    {
        devState = 0;
        try
        {
            using var epKey = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowSubKey}\{guidKey}");
            if (epKey == null) return null;
            devState = epKey.GetValue("DeviceState") is int ds ? ds : 0;
            using var propKey = epKey.OpenSubKey("Properties");
            if (propKey == null) return null;
            string epDesc = (propKey.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2")?.ToString() ?? "").Trim();
            string ifaceDesc = (propKey.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6")?.ToString() ?? "").Trim();
            if (string.IsNullOrEmpty(epDesc) && string.IsNullOrEmpty(ifaceDesc)) return null;
            if (string.IsNullOrEmpty(ifaceDesc)) return epDesc;
            if (string.IsNullOrEmpty(epDesc)) return ifaceDesc;
            return epDesc.Contains(ifaceDesc, StringComparison.OrdinalIgnoreCase) ? epDesc : $"{epDesc} ({ifaceDesc})";
        }
        catch { return null; }
    }

    private void ScanAudioEndpoints(Dictionary<string, DeviceHistoryRecord> working, List<string> diags, string now)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            string defRender = "", defRenderComms = "", defCap = "", defCapComms = "";
            try { defRender = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }
            try { defRenderComms = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Communications).ID; } catch { }
            try { defCap = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia).ID; } catch { }
            try { defCapComms = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).ID; } catch { }

            var audioNoiseRx = new Regex(@"(?i)(interne aux-buchse|internal aux jack|digitale ausgabe|digitalaudio \(hdmi\)|digital audio \(hdmi\)|digital audio \(s/pdif\)|^(front|center|rear|side|subwoofer|eingang)\s*\(realtek|stereo\s*mix|stereomix)");
            var dedupedAudio = new Dictionary<string, (DeviceHistoryRecord Rec, int Instances)>(StringComparer.OrdinalIgnoreCase);

            static int AudioStateRank(DeviceHistoryRecord r)
            {
                if (r.IsConnectedNow) return 3;
                if (string.Equals(r.StateLabel, "Disabled", StringComparison.OrdinalIgnoreCase)) return 2;
                if (string.Equals(r.StateLabel, "Unplugged / Past", StringComparison.OrdinalIgnoreCase)) return 1;
                return 0;
            }

            void MergeAudioRecord(DeviceHistoryRecord rec, string key)
            {
                if (dedupedAudio.TryGetValue(key, out var cur))
                {
                    int newRank = AudioStateRank(rec);
                    int curRank = AudioStateRank(cur.Rec);
                    bool takeNew = newRank > curRank
                        || (newRank == curRank && rec.IsDefault == true && cur.Rec.IsDefault != true);
                    dedupedAudio[key] = (takeNew ? rec : cur.Rec, cur.Instances + 1);
                }
                else
                {
                    dedupedAudio[key] = (rec, 1);
                }
            }

            // 1) Active endpoints via CoreAudio COM (only ~10-24 active devices — reads live volume, mute & PKEY format)
            var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
            {
                bool isCap = flow == DataFlow.Capture;
                string flowSub = isCap ? "Capture" : "Render";
                foreach (var dev in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    try
                    {
                        activeIds.Add(dev.ID);
                        if (!_endpointNameCache.TryGetValue(dev.ID, out string? name) || string.IsNullOrWhiteSpace(name))
                        {
                            int guidIdx = dev.ID.LastIndexOf('{');
                            string? regFastName = guidIdx >= 0 ? TryReadRegistryAudioEndpointName(flowSub, dev.ID[guidIdx..], out _) : null;
                            name = !string.IsNullOrWhiteSpace(regFastName) ? regFastName : "";
                            if (string.IsNullOrWhiteSpace(name))
                            {
                                try { name = dev.FriendlyName; } catch { }
                            }
                            if (!string.IsNullOrWhiteSpace(name)) _endpointNameCache[dev.ID] = name;
                        }
                        if (string.IsNullOrWhiteSpace(name)) continue;

                        int? vol = null; bool? muted = null; string? details = null;
                        try
                        {
                            vol = (int)Math.Round(dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                            muted = dev.AudioEndpointVolume.Mute;
                        }
                        catch { }
                        if (!_endpointFmtCache.TryGetValue(dev.ID, out details))
                        {
                            try
                            {
                                if (dev.Properties.Contains(PkeyAudioEngineDeviceFormat) && dev.Properties[PkeyAudioEngineDeviceFormat].Value is byte[] blob && blob.Length >= 8)
                                {
                                    int ch = BitConverter.ToUInt16(blob, 2);
                                    int sr = BitConverter.ToInt32(blob, 4);
                                    if (ch > 0 && sr > 0) details = $"{ch}ch • {sr} Hz";
                                }
                            }
                            catch { }
                            if (!string.IsNullOrEmpty(details)) _endpointFmtCache[dev.ID] = details;
                        }

                        string normName = Regex.Replace(name.ToLowerInvariant(), @"^\d+\s*-\s*|\s+", " ").Trim();
                        string key = $"{(isCap ? "cap" : "ren")}:{normName}";
                        MergeAudioRecord(new DeviceHistoryRecord
                        {
                            Id = $"audio:{key}",
                            Category = "audio",
                            SubType = isCap ? "Microphone" : "Audio Output",
                            Name = name,
                            Connection = name.Contains("HDMI", StringComparison.OrdinalIgnoreCase) ? "HDMI / DP Audio"
                                : name.Contains("USB", StringComparison.OrdinalIgnoreCase) ? "USB Audio"
                                : name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) || name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase) ? "Bluetooth Audio"
                                : "Audio Jack / Internal",
                            HardwareId = dev.ID,
                            EndpointId = dev.ID,
                            IsCapture = isCap,
                            IsConnectedNow = true,
                            StateLabel = "Active / Connected",
                            IsDefault = dev.ID == (isCap ? defCap : defRender),
                            IsDefaultComms = dev.ID == (isCap ? defCapComms : defRenderComms),
                            VolumePct = vol,
                            Muted = muted,
                            Details = details,
                            IsRawGhost = false
                        }, key);
                    }
                    catch (Exception iex) { diags.Add($"audioDevErr={iex.GetType().Name}:{iex.Message}"); }
                }

                // 2) Historical / Unplugged / Disabled endpoints directly from MMDevices Registry (~2 ms total vs ~1,300 ms COM RPC!)
                try
                {
                    using var mmRoot = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowSub}");
                    if (mmRoot != null)
                    {
                        string prefix = isCap ? "{0.0.1.00000000}." : "{0.0.0.00000000}.";
                        foreach (var guidKey in mmRoot.GetSubKeyNames())
                        {
                            string fullId = prefix + guidKey;
                            if (activeIds.Contains(fullId)) continue;
                            string? name = TryReadRegistryAudioEndpointName(flowSub, guidKey, out int ds);
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            // Windows MMDevices DeviceState: low nibble 1=Present, 2=Disabled, 4=NotPresent, 8=Unplugged; 0x10000000=UserDisabled
                            int lowState = ds & 0x0F;
                            bool userDisabled = (ds & 0x10000000) != 0;
                            if (lowState == 1 && !userDisabled) continue;
                            bool isDisabledNow = lowState == 2 || (lowState == 1 && userDisabled);
                            string stateLbl = isDisabledNow ? "Disabled" : (lowState == 8 ? "Unplugged / Past" : "Disconnected / Past");
                            bool isGhost = audioNoiseRx.IsMatch(name);
                            string normName = Regex.Replace(name.ToLowerInvariant(), @"^\d+\s*-\s*|\s+", " ").Trim();
                            string key = $"{(isCap ? "cap" : "ren")}:{normName}";
                            var (audFirst, audLast) = NativePnpCfgMgr.GetAudioEndpointTimestamps(flowSub, guidKey, fullId);
                            MergeAudioRecord(new DeviceHistoryRecord
                            {
                                Id = $"audio:{key}",
                                Category = "audio",
                                SubType = isCap ? "Microphone" : "Audio Output",
                                Name = name,
                                Connection = name.Contains("HDMI", StringComparison.OrdinalIgnoreCase) ? "HDMI / DP Audio"
                                    : name.Contains("USB", StringComparison.OrdinalIgnoreCase) ? "USB Audio"
                                    : name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) || name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase) ? "Bluetooth Audio"
                                    : "Audio Jack / Internal",
                                HardwareId = fullId,
                                EndpointId = fullId,
                                IsCapture = isCap,
                                IsConnectedNow = false,
                                FirstSeen = audFirst ?? "",
                                LastSeen = audLast ?? "",
                                StateLabel = stateLbl,
                                ProblemCode = isDisabledNow ? 22 : null,
                                IsRawGhost = isGhost
                            }, key);
                        }
                    }
                }
                catch { }
            }

            foreach (var entry in dedupedAudio.Values)
            {
                if (entry.Instances > 1)
                {
                    entry.Rec.Details = string.IsNullOrWhiteSpace(entry.Rec.Details)
                        ? $"{entry.Instances} Windows endpoint IDs merged"
                        : $"{entry.Rec.Details} • {entry.Instances} IDs merged";
                }
                Upsert(working, entry.Rec, now);
            }
        }
        catch (Exception ex) { diags.Add($"audioErr={ex.GetType().Name}:{ex.Message}"); }
    }

    private void ScanRegistryPnpHistory(Dictionary<string, DeviceHistoryRecord> working, string now)
    {
        var ctrlRx = new Regex(@"(?i)(xbox|dualsense|dualshock|wireless controller|game\s*pad|joystick|wheel|driving\s*force|g29|g920|g923|fanatec|thrustmaster|moza|pedal|switch\s*pro|joy-?con|xinput|hid-compliant game controller|gamesir|cyclone|flydigi|gulikit|8bitdo|scuf|hori|nacon)");
        var genericDescRx = new Regex(@"(?i)^(usb-verbundger.*|usb composite device|usb-eingabeger.*|usb input device|hid-tastatur|hid keyboard device|hid-konforme.*maus|hid-compliant mouse|hid-konformes.*|hid-compliant.*|vendor-defined.*)$");
        var skipRx = new Regex(@"(?i)(root hub|generic usb hub|usb hub|virtual|system control|systemcontroller|consumer control|benutzersteuerger|pci|acpi|bridge|host controller|serial bus|printer|storage volume|lamparray|razer control device)");

        // Group sibling USB & HID interfaces by base VID_xxxx&PID_xxxx so composite keyboards/mice/headsets (e.g. Logitech G815, Razer BlackWidow V4, Basilisk V3)
        // merge their real USB BusReportedDeviceDesc model name with their Keyboard/Mouse/Controller HID class!
        var byVidPid = new Dictionary<string, (
            string BestName,
            string BestMfg,
            string RootName,
            string FullVidPid,
            string BestInstanceId,
            bool Connected,
            bool IsController,
            bool HasKeyboardClass,
            bool HasMouseClass,
            bool HasCameraClass,
            bool HasAudioOrHeadset,
            int? ProblemCode,
            string? DriverVer)>(StringComparer.OrdinalIgnoreCase);

        foreach (var rootName in new[] { "USB", "HID" })
        {
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{rootName}");
                if (root == null) continue;
                foreach (var vidPid in root.GetSubKeyNames())
                {
                    if (!vidPid.Contains("VID_", StringComparison.OrdinalIgnoreCase)) continue;
                    var vpMatch = Regex.Match(vidPid, @"(VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4})", RegexOptions.IgnoreCase);
                    string baseVp = vpMatch.Success ? vpMatch.Groups[1].Value.ToUpperInvariant() : vidPid.ToUpperInvariant();
                    string? usbVendor = NativePnpCfgMgr.LookupUsbVendor(baseVp);

                    using var sub = root.OpenSubKey(vidPid);
                    if (sub == null) continue;
                    foreach (var inst in sub.GetSubKeyNames())
                    {
                        using var k = sub.OpenSubKey(inst);
                        if (k == null) continue;
                        string fullInstanceId = $@"{rootName}\{vidPid}\{inst}";
                        bool located = NativePnpCfgMgr.TryLocate(fullInstanceId, out uint devInst, out bool connected);

                        string regName = CleanDeviceDesc(k.GetValue("FriendlyName")?.ToString() ?? k.GetValue("DeviceDesc")?.ToString() ?? "");
                        string cls = k.GetValue("Class")?.ToString() ?? "";
                        string mfg = CleanDeviceDesc(k.GetValue("Mfg")?.ToString() ?? "");
                        if (string.IsNullOrWhiteSpace(mfg) || mfg.StartsWith("("))
                            mfg = usbVendor ?? mfg;

                        string? busDesc = null;
                        string? drvVer = null;
                        int? probCode = null;
                        if (located)
                        {
                            if (_pnpPropCache.TryGetValue(fullInstanceId, out var cachedProps))
                            {
                                busDesc = cachedProps.BusDesc;
                                drvVer = cachedProps.DrvVer;
                            }
                            else
                            {
                                busDesc = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyBusReportedDesc);
                                drvVer = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyDriverVersion);
                                _pnpPropCache[fullInstanceId] = (busDesc, drvVer);
                            }
                            if (connected)
                            {
                                var st = NativePnpCfgMgr.GetStatusAndProblem(devInst);
                                if (st.HasStatus) probCode = st.ProblemCode;
                            }
                        }

                        string candidateName = !string.IsNullOrWhiteSpace(busDesc) && !skipRx.IsMatch(busDesc) && !busDesc.StartsWith("RzVirt", StringComparison.OrdinalIgnoreCase)
                            ? busDesc.Trim()
                            : regName;
                        if (string.IsNullOrWhiteSpace(candidateName)) continue;

                        // Prefix vendor if bus descriptor is short model code like "G815" or "G815 RGB MECHANICAL GAMING KEYBOARD"
                        if (!string.IsNullOrWhiteSpace(usbVendor) &&
                            Regex.IsMatch(candidateName, @"^(G\d{3}|PRO\s*X|MX\s*MASTER|ORV|BLACKWIDOW|BASILISK|DEATHADDER|VIPER|HUNTSMAN|K\d{2}\b|APEX\s|ARCTIS\s|CLOUD\s)", RegexOptions.IgnoreCase) &&
                            !candidateName.Contains(usbVendor.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
                        {
                            candidateName = $"{usbVendor.Split(' ')[0]} {candidateName}";
                        }

                        bool isCtrl = ctrlRx.IsMatch(candidateName) || ctrlRx.IsMatch(regName) || vidPid.Contains("IG_0", StringComparison.OrdinalIgnoreCase);
                        bool isKbd = cls.Equals("Keyboard", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(candidateName, @"(?i)(keyboard|tastatur|blackwidow|huntsman|g815|g915|wooting|keychron|k70|k95|k100|apex\s*pro)");
                        bool isMse = cls.Equals("Mouse", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(candidateName, @"(?i)(mouse|maus|basilisk|deathadder|viper|naga|superlight|g502|g305)");
                        bool isCam = cls.Equals("Camera", StringComparison.OrdinalIgnoreCase) || cls.Equals("Image", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(candidateName, @"(?i)(webcam|camera|brio|c920|c922|kiyo)");
                        bool isAud = Regex.IsMatch(candidateName, @"(?i)(headset|sound\s*card|microphone|dac|audio)");

                        bool isGenericOnly = genericDescRx.IsMatch(candidateName);
                        bool isInteresting = isCtrl || isKbd || isMse || isCam || isAud
                            || (!isGenericOnly && (!string.IsNullOrWhiteSpace(usbVendor) || Regex.IsMatch(candidateName, @"(?i)(razer|logitech|corsair|steelseries|hyperx|beyerdynamic|wooting|keychron|stream\s*deck|dongle|receiver|xbox|playstation|sony|nintendo|8bitdo|dualsense)")));

                        if (!isInteresting) continue;
                        if (!isCtrl && !isKbd && !isMse && !isCam && skipRx.IsMatch(candidateName)) continue;

                        if (byVidPid.TryGetValue(baseVp, out var cur))
                        {
                            bool curIsGeneric = genericDescRx.IsMatch(cur.BestName);
                            string bestName = (!isGenericOnly && (curIsGeneric || candidateName.Length > cur.BestName.Length))
                                ? candidateName
                                : cur.BestName;
                            // Note: gaming mice often expose a secondary Keyboard macro interface; keep Mouse if primary name is a known mouse!
                            bool nextKbd = cur.HasKeyboardClass || isKbd;
                            bool nextMse = cur.HasMouseClass || isMse;
                            string bestInst = (connected && !cur.Connected)
                                || (connected == cur.Connected && rootName == "USB" && cur.RootName != "USB")
                                ? fullInstanceId
                                : cur.BestInstanceId;
                            byVidPid[baseVp] = (
                                bestName,
                                !string.IsNullOrWhiteSpace(cur.BestMfg) && !cur.BestMfg.StartsWith("(") ? cur.BestMfg : mfg,
                                rootName == "USB" ? "USB" : cur.RootName,
                                cur.FullVidPid.Contains("&MI_") ? vidPid : cur.FullVidPid,
                                bestInst,
                                cur.Connected || connected,
                                cur.IsController || isCtrl,
                                nextKbd,
                                nextMse,
                                cur.HasCameraClass || isCam,
                                cur.HasAudioOrHeadset || isAud,
                                probCode is > 0 ? probCode : (cur.ProblemCode ?? probCode),
                                !string.IsNullOrWhiteSpace(cur.DriverVer) ? cur.DriverVer : drvVer
                            );
                        }
                        else
                        {
                            byVidPid[baseVp] = (
                                candidateName,
                                mfg,
                                rootName,
                                vidPid,
                                fullInstanceId,
                                connected,
                                isCtrl,
                                isKbd,
                                isMse,
                                isCam,
                                isAud,
                                probCode,
                                drvVer
                            );
                        }
                    }
                }
            }
            catch { }
        }

        foreach (var kv in byVidPid)
        {
            var g = kv.Value;
            // Skip pure generic "HID Keyboard Device" / "HID-compliant mouse" orphans that have no real hardware name when real named peripherals exist
            if (genericDescRx.IsMatch(g.BestName)) continue;

            bool nameLooksMouse = Regex.IsMatch(g.BestName, @"(?i)(mouse|maus|basilisk|deathadder|viper|naga|superlight|g502|g305|rival|aerox|model\s*[od]|mamba)");
            bool nameLooksKbd = Regex.IsMatch(g.BestName, @"(?i)(keyboard|tastatur|blackwidow|huntsman|g815|g915|wooting|keychron|k70|k95|k100|apex)");

            string subType = g.IsController ? "Controller / Wheel"
                : nameLooksMouse ? "Mouse"
                : nameLooksKbd ? "Keyboard"
                : g.HasCameraClass ? "Camera"
                : g.HasMouseClass && !g.HasKeyboardClass ? "Mouse"
                : g.HasKeyboardClass ? "Keyboard"
                : g.HasAudioOrHeadset ? "USB Audio / Headset"
                : "USB / HID Device";

            string cat = g.IsController ? "controller" : "peripheral";
            string cleanKey = Regex.Replace(kv.Key.ToLowerInvariant(), @"[^a-z0-9]", "");
            string stateLbl = g.ProblemCode is > 0 && g.Connected
                ? (g.ProblemCode == 22 ? "Disabled (Code 22)" : $"Driver Fault (Code {g.ProblemCode})")
                : (g.Connected ? "Active / Connected" : "Disconnected / Past");

            Upsert(working, new DeviceHistoryRecord
            {
                Id = $"pnp:{cat}:{cleanKey}",
                Category = cat,
                SubType = subType,
                Name = g.BestName,
                Manufacturer = g.BestMfg,
                Connection = g.RootName,
                HardwareId = kv.Key,
                PnpInstanceId = g.BestInstanceId,
                DriverVersion = g.DriverVer,
                ProblemCode = g.ProblemCode,
                IsConnectedNow = g.Connected,
                StateLabel = stateLbl,
                Details = $"{subType} • {kv.Key}" + (!string.IsNullOrWhiteSpace(g.DriverVer) ? $" • Driver {g.DriverVer}" : "")
            }, now);
        }

        // Remove stale legacy generic IDs from older scans if superseded by clean VID/PID records
        foreach (var oldKey in working.Keys.Where(k => k.StartsWith("pnp:peripheral:", StringComparison.OrdinalIgnoreCase) && !k.Contains("vid")).ToList())
        {
            if (working.TryGetValue(oldKey, out var oldRec) &&
                byVidPid.Values.Any(v => v.BestName.Contains(oldRec.Name, StringComparison.OrdinalIgnoreCase) || oldRec.Name.Contains(v.BestName, StringComparison.OrdinalIgnoreCase)))
            {
                working.Remove(oldKey);
            }
        }
    }

    private static void ScanBluetoothHistory(Dictionary<string, DeviceHistoryRecord> working, string now)
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices");
            if (root == null) return;
            var liveBthAddrs = new List<string>();
            try
            {
                using var bthEnum = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\BTHENUM");
                if (bthEnum != null)
                {
                    foreach (var subName in bthEnum.GetSubKeyNames())
                    {
                        using var subKey = bthEnum.OpenSubKey(subName);
                        if (subKey == null) continue;
                        foreach (var inst in subKey.GetSubKeyNames())
                        {
                            string bthId = $@"BTHENUM\{subName}\{inst}";
                            if (NativePnpCfgMgr.TryLocate(bthId, out _, out bool bthLive) && bthLive)
                                liveBthAddrs.Add(bthId);
                        }
                    }
                }
            }
            catch { }

            foreach (var addr in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(addr);
                if (k == null) continue;
                string name = "";
                if (k.GetValue("Name") is byte[] bytes)
                    name = Encoding.UTF8.GetString(bytes).TrimEnd('\0', ' ');
                if (string.IsNullOrWhiteSpace(name)) continue;

                bool connected = liveBthAddrs.Any(id => id.Contains(addr, StringComparison.OrdinalIgnoreCase));
                string lastConn = "";
                if (k.GetValue("LastConnected") is byte[] ftBytes && ftBytes.Length == 8)
                {
                    try
                    {
                        long ft = BitConverter.ToInt64(ftBytes, 0);
                        if (ft > 0) lastConn = DateTime.FromFileTime(ft).ToString("yyyy-MM-dd HH:mm");
                    }
                    catch { }
                }
                if (string.IsNullOrWhiteSpace(lastConn))
                {
                    lastConn = NativePnpCfgMgr.GetRegistryKeyLastWriteLocal(k) ?? "";
                }

                Upsert(working, new DeviceHistoryRecord
                {
                    Id = $"bt:{addr}",
                    Category = "bluetooth",
                    SubType = "Bluetooth Paired",
                    Name = name,
                    Connection = "Bluetooth",
                    HardwareId = $"BT-{addr[^4..]}",
                    IsConnectedNow = connected,
                    StateLabel = connected ? "Active / Connected" : "Paired / Offline",
                    LastSeen = lastConn,
                    Details = !string.IsNullOrWhiteSpace(lastConn) ? $"Last connected: {lastConn}" : "Paired Bluetooth device"
                }, now);
            }
        }
        catch { }
    }

    private static void ScanSystemAdapters(Dictionary<string, DeviceHistoryRecord> working, List<string> diags, string now)
    {
        // 1. GPUs from Display Class Registry (zero WMI dependency!)
        try
        {
            using var gpuRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (gpuRoot != null)
            {
                foreach (var sub in gpuRoot.GetSubKeyNames())
                {
                    if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                    using var k = gpuRoot.OpenSubKey(sub);
                    if (k == null) continue;
                    string name = (k.GetValue("DriverDesc")?.ToString() ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(name) || name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;
                    string drv = (k.GetValue("DriverVersion")?.ToString() ?? "").Trim();
                    string mfg = (k.GetValue("ProviderName")?.ToString() ?? "").Trim();
                    string matchId = (k.GetValue("MatchingDeviceId")?.ToString() ?? "").Trim();
                    Upsert(working, new DeviceHistoryRecord
                    {
                        Id = $"sys:gpu:{name}",
                        Category = "system",
                        SubType = "GPU",
                        Name = name,
                        Manufacturer = mfg,
                        Connection = "PCIe",
                        HardwareId = string.IsNullOrWhiteSpace(matchId) ? $"DISPLAY-CLASS-{sub}" : matchId,
                        DriverVersion = drv,
                        IsConnectedNow = true,
                        StateLabel = "Active / Connected",
                        Details = !string.IsNullOrWhiteSpace(drv) ? $"Driver: {drv}" : "Graphics Adapter"
                    }, now);
                }
            }
        }
        catch (Exception ex) { diags.Add($"gpuErr={ex.GetType().Name}:{ex.Message}"); }

        // 2. Physical Storage Drives from Services\disk\Enum
        try
        {
            using var diskEnum = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\disk\Enum");
            if (diskEnum != null)
            {
                int count = diskEnum.GetValue("Count") is int c ? c : 0;
                for (int i = 0; i < count; i++)
                {
                    string pnp = (diskEnum.GetValue(i.ToString())?.ToString() ?? "").Trim();
                    if (string.IsNullOrWhiteSpace(pnp)) continue;
                    using var dk = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{pnp}");
                    string name = CleanDeviceDesc(dk?.GetValue("FriendlyName")?.ToString() ?? dk?.GetValue("DeviceDesc")?.ToString() ?? pnp);
                    string iface = pnp.Contains("NVME", StringComparison.OrdinalIgnoreCase) ? "NVMe"
                        : pnp.Contains("USBSTOR", StringComparison.OrdinalIgnoreCase) ? "USB Storage"
                        : "SATA / SCSI";
                    Upsert(working, new DeviceHistoryRecord
                    {
                        Id = $"sys:disk:{pnp}",
                        Category = "system",
                        SubType = "Storage Drive",
                        Name = name,
                        Connection = iface,
                        HardwareId = pnp,
                        PnpInstanceId = pnp,
                        IsConnectedNow = true,
                        StateLabel = "Active / Connected",
                        Details = $"Interface: {iface}"
                    }, now);
                }
            }
        }
        catch (Exception ex) { diags.Add($"diskErr={ex.GetType().Name}:{ex.Message}"); }

        // 3. Network Adapters via System.Net.NetworkInformation (zero WMI!)
        var netGhostRx = new Regex(@"(?i)(qos packet scheduler|wfp\s|kernel debug|wi-fi direct virtual|wan miniport|lightweight filter|filter-\d{4}|npcap|hyper-v virtual|virtual miniport)");
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                bool up = ni.OperationalStatus == OperationalStatus.Up;
                bool isGhost = netGhostRx.IsMatch(ni.Description);
                string spdLbl = ni.Speed > 0 && ni.Speed < 1_000_000_000_000L ? $"{Math.Round(ni.Speed / 1_000_000.0)} Mbps" : "";
                Upsert(working, new DeviceHistoryRecord
                {
                    Id = $"sys:net:{ni.Id}",
                    Category = "system",
                    SubType = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi Adapter" : "Network Adapter",
                    Name = ni.Description,
                    Connection = ni.NetworkInterfaceType.ToString(),
                    HardwareId = ni.Id,
                    IsConnectedNow = up,
                    StateLabel = up ? "Connected" : "Idle / Disconnected",
                    Details = !string.IsNullOrWhiteSpace(spdLbl) ? $"Link: {spdLbl} • {ni.Name}" : ni.Name,
                    IsRawGhost = isGhost
                }, now);
            }
        }
        catch (Exception ex) { diags.Add($"netErr={ex.GetType().Name}:{ex.Message}"); }
    }

    private static string CleanDeviceDesc(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        int semi = raw.LastIndexOf(';');
        if (semi >= 0 && semi + 1 < raw.Length) raw = raw[(semi + 1)..];
        return raw.Trim();
    }

    private static string DecodeUShortAscii(ushort[]? arr)
    {
        if (arr == null || arr.Length == 0) return "";
        var sb = new StringBuilder();
        foreach (ushort u in arr)
        {
            if (u == 0) break;
            sb.Append((char)u);
        }
        return sb.ToString().Trim();
    }
}
