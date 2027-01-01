using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class NativeGpuSnapshot
{
    public bool AdlConnected { get; set; }
    public bool NvmlConnected { get; set; }
    public bool NativeDriverConnected => AdlConnected || NvmlConnected;
    public string PrimaryGpuName { get; set; } = "";
    public string GpuVendor { get; set; } = "Unknown";
    public string TelemetryBackend { get; set; } = "Windows DXGI+PDH";
    public double? GpuUtilPct { get; set; }
    public double? MemCtrlUtilPct { get; set; }
    public double? GpuCoreMhz { get; set; }
    public double? GpuMemMhz { get; set; }
    public double? GpuEdgeTemp { get; set; }
    public double? GpuHotSpotTemp { get; set; }
    public double? GpuMemTemp { get; set; }
    public double? GpuPowerW { get; set; }
    public double? GpuVoltageMv { get; set; }
    public double? GpuFanRpm { get; set; }
    public double? GpuFanPct { get; set; }
    public int? PcieGen { get; set; }
    public int? PcieLanes { get; set; }

    // Cross-vendor Windows PDH VRAM & Utilization (AMD / NVIDIA / Intel, zero admin!)
    public double? VramUsedGb { get; set; }
    public double VramTotalGb { get; set; }
    public double? VramSharedMb { get; set; }
    public double PdhGpu3dPct { get; set; }

    // v7.94 Deterministic DXGI Hybrid dGPU + iGPU Topology
    public bool HasHybridIgpu { get; set; }
    public string IgpuName { get; set; } = "";
    public double IgpuUsedMb { get; set; }
    public int IgpuOffloadedCount { get; set; }

    // Background resource stealers (strictly on primary gaming dGPU; excludes OS core & current game!)
    public List<string> TopVramStealers { get; set; } = new();
    public List<string> TopRamStealers { get; set; } = new();
}

/// <summary>
/// v7.91 Zero-HWiNFO64 Native Silicon Telemetry:
///   1) AMD ADL2 (atiadlxx.dll) direct Overdrive8 PM Log — edge/hotspot/mem temp, power W,
///      core/VRAM clocks, fan RPM/%, voltage mV, GPU/VRAM controller %, PCIe Gen x Lanes (&lt;0.1 ms, zero UAC, zero 12h limit!).
///   2) Windows PDH (pdh.dll) cross-vendor VRAM Dedicated/Shared usage + Top 3 VRAM stealers (every 3s).
///   3) Top 2 background RAM stealers (every 3s, excluding active game &amp; core OS).
/// </summary>
public sealed class NativeGpuTelemetryReader : IDisposable
{
    private delegate IntPtr AdlMallocCb(int size);
    private static readonly AdlMallocCb AllocKeep = size => Marshal.AllocHGlobal(size);

    [DllImport("atiadlxx.dll")] private static extern int ADL2_Main_Control_Create(AdlMallocCb cb, int enumConnected, out IntPtr ctx);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Adapter_Active_Get(IntPtr ctx, int idx, out int active);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_Overdrive_Caps(IntPtr ctx, int idx, out int supported, out int enabled, out int version);
    [DllImport("atiadlxx.dll")] private static extern int ADL2_New_QueryPMLogData_Get(IntPtr ctx, int idx, IntPtr output);

    // Dynamic NVIDIA NVML loader (ships in System32\nvml.dll with all GeForce drivers; zero crash when absent on AMD/Intel!)
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryW(string lpFileName);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)] private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);
    [StructLayout(LayoutKind.Sequential)] private struct NvmlUtilization { public uint Gpu; public uint Memory; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlInitDel();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlShutdownDel();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetCountDel(out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetHandleDel(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetUIntArgDel(IntPtr device, int type, out uint val);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetUIntDel(IntPtr device, out uint val);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlGetUtilDel(IntPtr device, out NvmlUtilization util);

    // Locale-independent Windows PDH API (works on German/English/Turkish/ANY Windows, AMD/NVIDIA/Intel!)
    private const uint PDH_FMT_LARGE = 0x00000400;
    [StructLayout(LayoutKind.Sequential)] private struct PDH_FMT_COUNTERVALUE_ITEM_LARGE { public IntPtr szName; public uint CStatus; public long longValue; }
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? src, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint fmt, ref uint bufSz, out uint count, IntPtr buf);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);

    // Deterministic DXGI 1.1 Adapter & LUID Enumeration (distinguishes 16 GB gaming dGPU vs 512 MB CPU iGPU!)
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 ppFactory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LuidLowPart;
        public int LuidHighPart;
        public uint Flags;
    }

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr pUnknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int EnumAdapters(uint adapter, out IntPtr ppAdapter);
        [PreserveSig] int MakeWindowAssociation(IntPtr windowHandle, uint flags);
        [PreserveSig] int GetWindowAssociation(out IntPtr pWindowHandle);
        [PreserveSig] int CreateSwapChain(IntPtr pDevice, IntPtr pDesc, out IntPtr ppSwapChain);
        [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr ppAdapter);
        [PreserveSig] int EnumAdapters1(uint adapter, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 ppAdapter);
        [PreserveSig] bool IsCurrent();
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr pUnknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int EnumOutputs(uint output, out IntPtr ppOutput);
        [PreserveSig] int GetDesc(IntPtr pDesc);
        [PreserveSig] int CheckInterfaceSupport(ref Guid interfaceName, out long pUMDVersion);
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
    }

    private static readonly HashSet<string> CoreIgnoreProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Memory Compression", "dwm", "csrss", "smss", "wininit",
        "services", "lsass", "svchost", "explorer", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "TextInputHost", "ApplicationFrameHost", "WmiPrvSE", "MsMpEng",
        "ultimatecontrolcenter", "msedgewebview2", "rtss", "rtsshooksloader64", "hwinfo64"
    };

    private IntPtr _adlCtx = IntPtr.Zero;
    private int _adlAdapter = -1;
    private bool _adlInitAttempted;
    private IntPtr _nvmlMod = IntPtr.Zero;
    private IntPtr _nvmlDev = IntPtr.Zero;
    private bool _nvmlInitAttempted;
    private NvmlShutdownDel? _nvmlShutdown;
    private NvmlGetUIntArgDel? _nvmlGetTemp, _nvmlGetClock;
    private NvmlGetUIntDel? _nvmlGetPower, _nvmlGetFan, _nvmlGetPcieGen, _nvmlGetPcieWidth;
    private NvmlGetUtilDel? _nvmlGetUtil;
    private string _primaryGpuName = "";
    private string _gpuVendor = "Unknown";
    private double _vramTotalGb;
    private string _primaryLuidToken = "";
    private bool _hasHybridIgpu;
    private string _igpuName = "";
    private string _igpuLuidToken = "";
    private readonly Lock _lock = new();

    private DateTime _lastPdhUtc = DateTime.MinValue;
    private DateTime _lastStealersUtc = DateTime.MinValue;
    private double? _cachedVramUsedGb, _cachedVramSharedMb;
    private double _cachedPdhGpu3d, _cachedIgpuUsedMb;
    private int _cachedIgpuOffloadedCount;
    private List<string> _cachedVramStealers = new();
    private List<string> _cachedRamStealers = new();
    private bool _stealerScanRunning;

    public NativeGpuTelemetryReader()
    {
        DetectGpuTopology();
        if (_vramTotalGb <= 0)
            _vramTotalGb = DetectTotalVramGbFallback();
    }

    public static List<(string Name, long DedicatedVramBytes, uint VendorId)> EnumerateAllAdapters() =>
        EnumerateNamedAdapters().Select(d=>(d.Name,d.DedicatedVramBytes,d.VendorId)).ToList();

    internal sealed record Board(string Name, long DedicatedVramBytes, uint VendorId, string Luid, uint DeviceId, uint SubSystemId);

    internal static List<(string Name, long DedicatedVramBytes, uint VendorId, string Luid)> EnumerateNamedAdapters() =>
        EnumerateBoards().Select(b=>(b.Name,b.DedicatedVramBytes,b.VendorId,b.Luid)).ToList();

    internal static List<Board> EnumerateBoards()
    {
        var list = new List<Board>();
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out var factory) != 0 || factory == null) return list;
            var seenLuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (uint idx = 0; idx < 16; idx++)
                {
                    if (factory.EnumAdapters1(idx, out var adp) != 0 || adp == null) break;
                    try
                    {
                        if (adp.GetDesc1(out var d) == 0)
                        {
                            if ((d.Flags & 2u) != 0) continue;
                            string nm = (d.Description ?? "").Trim();
                            if (string.IsNullOrEmpty(nm) || nm.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)) continue;
                            string luid = $"luid_0x{d.LuidHighPart:x8}_0x{d.LuidLowPart:x8}";
                            if (!seenLuids.Add(luid)) continue;
                            list.Add(new(nm,(long)d.DedicatedVideoMemory,d.VendorId,luid,d.DeviceId,d.SubSysId));
                        }
                    }
                    finally { try { Marshal.ReleaseComObject(adp); } catch { } }
                }
            }
            finally { try { Marshal.ReleaseComObject(factory); } catch { } }
        }
        catch { }
        return list;
    }

    private void DetectGpuTopology()
    {
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out var factory) != 0 || factory == null) return;
            var hwAdapters = new List<(string Name, ulong DedBytes, string LuidToken)>();
            try
            {
                for (uint idx = 0; idx < 16; idx++)
                {
                    if (factory.EnumAdapters1(idx, out var adp) != 0 || adp == null) break;
                    try
                    {
                        if (adp.GetDesc1(out var d) == 0)
                        {
                            // Skip DXGI_ADAPTER_FLAG_SOFTWARE (2) / Microsoft Basic Render Driver
                            if ((d.Flags & 2u) != 0) continue;
                            string nm = (d.Description ?? "").Trim();
                            if (nm.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)) continue;
                            string luid = $"luid_0x{d.LuidHighPart:x8}_0x{d.LuidLowPart:x8}";
                            if (hwAdapters.Any(x => x.LuidToken.Equals(luid, StringComparison.OrdinalIgnoreCase))) continue;
                            hwAdapters.Add((nm, (ulong)d.DedicatedVideoMemory, luid));
                        }
                    }
                    finally { try { Marshal.ReleaseComObject(adp); } catch { } }
                }
            }
            finally { try { Marshal.ReleaseComObject(factory); } catch { } }

            if (hwAdapters.Count == 0) return;
            var ordered = hwAdapters.OrderByDescending(x => x.DedBytes).ToList();
            var primary = ordered[0];
            _primaryGpuName = primary.Name;
            _gpuVendor = primary.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || primary.Name.Contains("GeForce", StringComparison.OrdinalIgnoreCase) || primary.Name.Contains("RTX", StringComparison.OrdinalIgnoreCase) || primary.Name.Contains("GTX", StringComparison.OrdinalIgnoreCase) ? "NVIDIA"
                : (primary.Name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || primary.Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "AMD"
                : (primary.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase) || primary.Name.Contains("Arc", StringComparison.OrdinalIgnoreCase) ? "Intel" : "Unknown"));
            _primaryLuidToken = primary.LuidToken;
            if (primary.DedBytes > 0)
                _vramTotalGb = Math.Round(primary.DedBytes / 1073741824.0, 1);

            if (ordered.Count >= 2)
            {
                var secondary = ordered[^1];
                if (!secondary.LuidToken.Equals(primary.LuidToken, StringComparison.OrdinalIgnoreCase))
                {
                    _hasHybridIgpu = true;
                    _igpuName = secondary.Name;
                    _igpuLuidToken = secondary.LuidToken;
                }
            }
        }
        catch { }
    }

    private static double DetectTotalVramGbFallback()
    {
        long best = 0;
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls != null)
            {
                foreach (var sub in cls.GetSubKeyNames().Where(s => s.Length == 4 && s.All(char.IsDigit)))
                {
                    try
                    {
                        using var sk = cls.OpenSubKey(sub);
                        object? qw = sk?.GetValue("HardwareInformation.qwMemorySize");
                        long bytes = qw switch
                        {
                            long l => l,
                            byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
                            int i => i,
                            _ => 0L
                        };
                        if (bytes > best) best = bytes;
                    }
                    catch { }
                }
            }
        }
        catch { }
        return best > 0 ? Math.Round(best / 1073741824.0, 1) : 0;
    }

    private void EnsureAdl()
    {
        if (_adlInitAttempted) return;
        _adlInitAttempted = true;
        try
        {
            if (ADL2_Main_Control_Create(AllocKeep, 1, out _adlCtx) != 0 || _adlCtx == IntPtr.Zero) return;
            _adlAdapter=GpuTuningReadback.SensorAdapter(_adlCtx,_primaryGpuName);
        }
        catch { _adlAdapter = -1; }
    }

    private static T? BindProc<T>(IntPtr mod, string name) where T : Delegate
    {
        IntPtr p = GetProcAddress(mod, name);
        return p != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
    }

    private void EnsureNvml()
    {
        if (_nvmlInitAttempted) return;
        _nvmlInitAttempted = true;
        try
        {
            string sys32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvml.dll");
            string nvsmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll");
            _nvmlMod = File.Exists(sys32) ? LoadLibraryW(sys32) : (File.Exists(nvsmi) ? LoadLibraryW(nvsmi) : LoadLibraryW("nvml.dll"));
            if (_nvmlMod == IntPtr.Zero) return;

            var init = BindProc<NvmlInitDel>(_nvmlMod, "nvmlInit_v2") ?? BindProc<NvmlInitDel>(_nvmlMod, "nvmlInit");
            var getCnt = BindProc<NvmlGetCountDel>(_nvmlMod, "nvmlDeviceGetCount_v2") ?? BindProc<NvmlGetCountDel>(_nvmlMod, "nvmlDeviceGetCount");
            var getHnd = BindProc<NvmlGetHandleDel>(_nvmlMod, "nvmlDeviceGetHandleByIndex_v2") ?? BindProc<NvmlGetHandleDel>(_nvmlMod, "nvmlDeviceGetHandleByIndex");
            var shutdown = BindProc<NvmlShutdownDel>(_nvmlMod, "nvmlShutdown");
            if (init == null || getCnt == null || getHnd == null || shutdown == null) return;
            if (init() != 0) return;
            _nvmlShutdown = shutdown; // Every successful init owns a reference, even without a usable device.
            if (getCnt(out uint cnt) != 0 || cnt != 1) return;
            if (getHnd(0, out _nvmlDev) != 0 || _nvmlDev == IntPtr.Zero) return;
            _nvmlGetTemp = BindProc<NvmlGetUIntArgDel>(_nvmlMod, "nvmlDeviceGetTemperature");
            _nvmlGetClock = BindProc<NvmlGetUIntArgDel>(_nvmlMod, "nvmlDeviceGetClockInfo");
            _nvmlGetPower = BindProc<NvmlGetUIntDel>(_nvmlMod, "nvmlDeviceGetPowerUsage");
            _nvmlGetFan = BindProc<NvmlGetUIntDel>(_nvmlMod, "nvmlDeviceGetFanSpeed");
            _nvmlGetPcieGen = BindProc<NvmlGetUIntDel>(_nvmlMod, "nvmlDeviceGetCurrPcieLinkGeneration");
            _nvmlGetPcieWidth = BindProc<NvmlGetUIntDel>(_nvmlMod, "nvmlDeviceGetCurrPcieLinkWidth");
            _nvmlGetUtil = BindProc<NvmlGetUtilDel>(_nvmlMod, "nvmlDeviceGetUtilizationRates");
        }
        catch { _nvmlDev = IntPtr.Zero; }
    }

    public NativeGpuSnapshot Sample(string activeGameExe = "",bool needRankings=true)
    {
        var snap = new NativeGpuSnapshot
        {
            VramTotalGb = _vramTotalGb,
            PrimaryGpuName = _primaryGpuName,
            GpuVendor = _gpuVendor,
            TelemetryBackend = "Windows DXGI+PDH"
        };

        // 1) Direct AMD ADL2 OR NVIDIA NVML silicon readout (<0.1 ms, zero HWiNFO64 needed!)
        lock (_lock)
        {
            if (_gpuVendor == "AMD") EnsureAdl();
            if (_adlCtx != IntPtr.Zero && _adlAdapter >= 0)
            {
                IntPtr m = Marshal.AllocHGlobal(2052);
                try
                {
                    Marshal.Copy(new byte[2052], 0, m, 2052);
                    Marshal.WriteInt32(m, 0, 2052);
                    if (ADL2_New_QueryPMLogData_Get(_adlCtx, _adlAdapter, m) == 0)
                    {
                        int? Sensor(int idx)
                        {
                            int sup = Marshal.ReadInt32(m, 4 + idx * 8);
                            int val = Marshal.ReadInt32(m, 8 + idx * 8);
                            return sup != 0 ? val : null;
                        }
                        snap.AdlConnected = true;
                        snap.TelemetryBackend = "AMD ADL2";
                        snap.GpuCoreMhz = Sensor(1);
                        snap.GpuMemMhz = Sensor(2);
                        snap.GpuEdgeTemp = Sensor(8);
                        snap.GpuMemTemp = Sensor(9);
                        snap.GpuFanRpm = Sensor(14);
                        snap.GpuFanPct = Sensor(15);
                        snap.GpuUtilPct = Sensor(19);
                        snap.MemCtrlUtilPct = Sensor(20);
                        snap.GpuVoltageMv = Sensor(21);
                        snap.GpuPowerW = Sensor(23);
                        snap.GpuHotSpotTemp = Sensor(27);
                        snap.PcieGen = Sensor(40);
                        snap.PcieLanes = Sensor(41);
                    }
                }
                catch { }
                finally { Marshal.FreeHGlobal(m); }
            }
            else if (_gpuVendor == "NVIDIA")
            {
                EnsureNvml();
                if (_nvmlDev != IntPtr.Zero)
                {
                    snap.NvmlConnected = true;
                    snap.TelemetryBackend = "NVIDIA NVML";
                    if (_nvmlGetTemp != null && _nvmlGetTemp(_nvmlDev, 0, out uint tc) == 0) snap.GpuEdgeTemp = tc;
                    if (_nvmlGetClock != null && _nvmlGetClock(_nvmlDev, 0, out uint clk) == 0) snap.GpuCoreMhz = clk;
                    if (_nvmlGetClock != null && _nvmlGetClock(_nvmlDev, 2, out uint mclk) == 0) snap.GpuMemMhz = mclk;
                    if (_nvmlGetPower != null && _nvmlGetPower(_nvmlDev, out uint mw) == 0) snap.GpuPowerW = Math.Round(mw / 1000.0, 1);
                    if (_nvmlGetFan != null && _nvmlGetFan(_nvmlDev, out uint fan) == 0) snap.GpuFanPct = fan;
                    if (_nvmlGetUtil != null && _nvmlGetUtil(_nvmlDev, out var ut) == 0) { snap.GpuUtilPct = ut.Gpu; snap.MemCtrlUtilPct = ut.Memory; }
                    if (_nvmlGetPcieGen != null && _nvmlGetPcieGen(_nvmlDev, out uint pg) == 0) snap.PcieGen = (int)pg;
                    if (_nvmlGetPcieWidth != null && _nvmlGetPcieWidth(_nvmlDev, out uint pw) == 0) snap.PcieLanes = (int)pw;
                }
            }
        }

        // 2) Background PDH VRAM + Top Stealers refresh every 3s (non-blocking, zero frame-time hitch!)
        if ((DateTime.UtcNow - _lastStealersUtc).TotalSeconds >= (needRankings ? 3.0 : 20.0) && !_stealerScanRunning)
        {
            _stealerScanRunning = true;
            _lastStealersUtc = DateTime.UtcNow;
            string gameStem = string.IsNullOrWhiteSpace(activeGameExe) ? "" : Path.GetFileNameWithoutExtension(activeGameExe);
            _ = Task.Run(() =>
            {
                try { RefreshVramAndStealers(gameStem); }
                finally { _stealerScanRunning = false; }
            });
        }

        lock (_lock)
        {
            snap.VramUsedGb = _cachedVramUsedGb;
            snap.VramSharedMb = _cachedVramSharedMb;
            snap.PdhGpu3dPct = _cachedPdhGpu3d;
            snap.HasHybridIgpu = _hasHybridIgpu;
            snap.IgpuName = _igpuName;
            snap.IgpuUsedMb = _cachedIgpuUsedMb;
            snap.IgpuOffloadedCount = _cachedIgpuOffloadedCount;
            snap.TopVramStealers = _cachedVramStealers.ToList();
            snap.TopRamStealers = _cachedRamStealers.ToList();
        }
        return snap;
    }

    // A missing dGPU counter after a reset must never be replaced with iGPU memory.
    // Preserve zero as a valid sample, and with no DXGI identity accept a single device only.
    internal static long? AdapterBytes(IEnumerable<(string name, long val)> counters, string luid)
    {
        long? result=null;
        string? matched=null;
        foreach(var (name, value) in counters)
        {
            if(value<0 || string.IsNullOrEmpty(name))continue;
            if(!string.IsNullOrEmpty(luid) && !name.Equals(luid,StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith(luid+"_phys_",StringComparison.OrdinalIgnoreCase))continue;
            if(matched!=null && !name.Equals(matched,StringComparison.OrdinalIgnoreCase))return null;
            matched=name;
            result=Math.Max(result??0,value);
        }
        return result;
    }

    private static List<(string name, long val)> ReadPdhLargeArray(IntPtr counter)
    {
        var list = new List<(string, long)>();
        if (counter == IntPtr.Zero) return list;
        uint sz = 0, cnt = 0;
        PdhGetFormattedCounterArrayW(counter, PDH_FMT_LARGE, ref sz, out cnt, IntPtr.Zero);
        if (sz == 0) return list;
        IntPtr buf = Marshal.AllocHGlobal((int)sz);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_LARGE, ref sz, out cnt, buf) != 0) return list;
            int itemSz = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM_LARGE>();
            for (int i = 0; i < cnt; i++)
            {
                var it = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM_LARGE>(IntPtr.Add(buf, i * itemSz));
                if (it.CStatus != 0) continue;
                string nm = Marshal.PtrToStringUni(it.szName) ?? "";
                list.Add((nm, it.longValue));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    private void RefreshVramAndStealers(string gameStem)
    {
        double? dedGb = null, sharedMb = null;
        double gpu3d = 0, igpuMb = 0;
        var vramStealers = new List<string>();
        var ramStealers = new List<string>();

        // 1) Locale-independent pdh.dll wildcard query filtered deterministically by DXGI primary dGPU LUID!
        IntPtr q = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out q) == 0 && q != IntPtr.Zero)
            {
                PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out IntPtr cDed);
                PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out IntPtr cSh);
                PdhAddEnglishCounterW(q, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out IntPtr cGpu3d);
                // Use WDDM Local Usage (true resident VRAM, matching Win11 Task Manager) so cross-process shared surface drift
                // in WDDM 3.x Dedicated Usage never reports impossible multi-GB phantom numbers (e.g. AMDRSServ 20 GB on a 16 GB GPU).
                IntPtr cProc = IntPtr.Zero, cProcFallback = IntPtr.Zero;
                bool hasLocalCounter = PdhAddEnglishCounterW(q, @"\GPU Process Memory(*)\Local Usage", IntPtr.Zero, out cProc) == 0 && cProc != IntPtr.Zero;
                if (!hasLocalCounter)
                    PdhAddEnglishCounterW(q, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out cProcFallback);
                if (PdhCollectQueryData(q) == 0)
                {
                    long primaryDedBytes = 0;
                    var deds = ReadPdhLargeArray(cDed);
                    if (deds.Count > 0)
                    {
                        if(AdapterBytes(deds,_primaryLuidToken) is long bytes)
                        {
                            primaryDedBytes=bytes;
                            dedGb=Math.Round(bytes / 1073741824.0,2);
                        }

                        if (!string.IsNullOrEmpty(_igpuLuidToken))
                        {
                            var igpuDeds = deds.Where(x => x.name.Contains(_igpuLuidToken, StringComparison.OrdinalIgnoreCase)).ToList();
                            if (igpuDeds.Count > 0)
                                igpuMb = Math.Round(igpuDeds.Max(x => x.val) / 1048576.0, 0);
                        }
                    }

                    var shs = ReadPdhLargeArray(cSh);
                    if (shs.Count > 0)
                    {
                        if(AdapterBytes(shs,_primaryLuidToken) is long bytes)
                            sharedMb=Math.Round(bytes / 1048576.0,0);
                    }

                    var procRows = ReadPdhLargeArray(hasLocalCounter ? cProc : cProcFallback);
                    double maxValidProcMb = primaryDedBytes > 0 ? (primaryDedBytes / 1048576.0) * 1.05 : (_vramTotalGb > 0 ? _vramTotalGb * 1024.0 : 65536.0);
                    var byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    var procNameCache = new Dictionary<int, string>();
                    foreach (var (inst, rawBytes) in procRows)
                    {
                        // Strictly filter process VRAM allocations to the primary gaming dGPU LUID so apps offloaded to iGPU are excluded!
                        if (!string.IsNullOrEmpty(_primaryLuidToken) && !inst.Contains(_primaryLuidToken, StringComparison.OrdinalIgnoreCase))
                            continue;

                        double mb = rawBytes / 1048576.0;
                        if (mb < 25 || mb > maxValidProcMb || !inst.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) continue;
                        int u2 = inst.IndexOf('_', 4);
                        if (u2 <= 4 || !int.TryParse(inst.AsSpan(4, u2 - 4), out int pid)) continue;
                        if (!procNameCache.TryGetValue(pid, out var pname))
                        {
                            try
                            {
                                using var procObj = Process.GetProcessById(pid);
                                pname = procObj.ProcessName;
                            }
                            catch { pname = ""; }
                            procNameCache[pid] = pname;
                        }
                        if (string.IsNullOrWhiteSpace(pname) || CoreIgnoreProcs.Contains(pname)) continue;
                        if (!string.IsNullOrEmpty(gameStem) && pname.Equals(gameStem, StringComparison.OrdinalIgnoreCase)) continue;
                        byName[pname] = byName.GetValueOrDefault(pname) + mb;
                    }
                    vramStealers = byName
                        .OrderByDescending(kv => kv.Value)
                        .Take(3)
                        .Select(kv => $"{ShortProc(kv.Key)} {Math.Round(kv.Value)}M")
                        .ToList();

                    if (cGpu3d != IntPtr.Zero)
                    {
                        try
                        {
                            Thread.Sleep(25);
                            if (PdhCollectQueryData(q) == 0)
                            {
                                var g3Rows = ReadPdhLargeArray(cGpu3d);
                                var dgpu3d = !string.IsNullOrEmpty(_primaryLuidToken)
                                    ? g3Rows.Where(x => x.name.Contains(_primaryLuidToken, StringComparison.OrdinalIgnoreCase)).ToList()
                                    : g3Rows;
                                if (dgpu3d.Count > 0)
                                    gpu3d = Math.Clamp(dgpu3d.Sum(x => x.val), 0, 100);
                            }
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
        finally { if (q != IntPtr.Zero) try { PdhCloseQuery(q); } catch { } }

        int offloadedCnt = 0;
        try
        {
            using var gp = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            if (gp != null)
            {
                foreach (var vn in gp.GetValueNames())
                {
                    if (vn.Contains("UltimateControlCenter.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string val = gp.GetValue(vn)?.ToString() ?? "";
                    if (val.Contains("GpuPreference=1;", StringComparison.OrdinalIgnoreCase))
                        offloadedCnt++;
                }
            }
        }
        catch { }

        // Private resident pages avoid charging shared pages to every member
        // of a browser group. Reuse the same cached table as the live monitor.
        try
        {
            ramStealers=LiveProcessAccounting.Read().Processes
                .Where(x=>x.PrivateResidentBytes is >0)
                .GroupBy(x=>Path.GetFileNameWithoutExtension(x.Name),StringComparer.OrdinalIgnoreCase)
                .Where(g=>!string.IsNullOrWhiteSpace(g.Key) && !CoreIgnoreProcs.Contains(g.Key)
                    && !g.Key.Equals(gameStem,StringComparison.OrdinalIgnoreCase))
                .Select(g=>(Name:g.Key,Mb:g.Sum(x=>x.PrivateResidentBytes??0L)/1048576d))
                .Where(x=>x.Mb>=200).OrderByDescending(x=>x.Mb).Take(3)
                .Select(x=>$"{ShortProc(x.Name)} {(x.Mb >= 1024 ? $"{(x.Mb / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}G" : $"{Math.Round(x.Mb)}M")}")
                .ToList();
        }
        catch { }

        lock (_lock)
        {
            _cachedVramUsedGb = dedGb;
            _cachedVramSharedMb = sharedMb;
            _cachedPdhGpu3d = gpu3d;
            _cachedIgpuUsedMb = igpuMb;
            _cachedIgpuOffloadedCount = offloadedCnt;
            _cachedVramStealers = vramStealers;
            _cachedRamStealers = ramStealers;
            _lastPdhUtc = DateTime.UtcNow;
        }
    }

    private static string ShortProc(string n)
    {
        if (n.Equals("RazerExperienceService", StringComparison.OrdinalIgnoreCase)) return "RazerExp";
        if (n.Equals("RazerAppEngine", StringComparison.OrdinalIgnoreCase)) return "Razer";
        if (n.Equals("AMDRSSrcExt", StringComparison.OrdinalIgnoreCase)) return "AMDRec";
        return n.Length > 18 ? n[..18] : n;
    }

    public sealed record LiveVramProcessEntry(
        string Name,
        int ProcessCount,
        double VramMb,
        double Gpu3dPct,
        double RamMb,
        string ExePath);

    public sealed record LiveGpuVramBreakdown(
        string PrimaryGpuName,
        string GpuVendor,
        double? VramUsedGb,
        double VramTotalGb,
        double? VramSharedMb,
        double TotalGpu3dPct,
        bool HasHybridIgpu,
        string IgpuName,
        List<LiveVramProcessEntry> TopProcesses);

    /// <summary>
    /// v10.17 One-shot cross-vendor DXGI + locale-independent PDH VRAM &amp; 3D load snapshot
    /// for the Live Gaming Stutter &amp; Bloat Radar (zero PowerShell, properly disposes all Process handles).
    /// </summary>
    public static LiveGpuVramBreakdown ProbeLiveGpuVramAndLoadBreakdown()
    {
        string primaryName = "Primary GPU", gpuVendor = "Unknown", primaryLuid = "", igpuName = "";
        bool hasHybridIgpu = false;
        double vramTotalGb = 0;

        try
        {
            Guid iid = new("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iid, out var factory) == 0 && factory != null)
            {
                var adapters = new List<(string Name, long DedBytes, string LuidToken)>();
                try
                {
                    for (uint i = 0; i < 12; i++)
                    {
                        if (factory.EnumAdapters1(i, out var adapter) != 0 || adapter == null) break;
                        try
                        {
                            if (adapter.GetDesc1(out var desc) == 0 && (desc.Flags & 2u) == 0)
                            {
                                string luid = $"luid_0x{desc.LuidHighPart:X8}_0x{desc.LuidLowPart:X8}";
                                adapters.Add(((desc.Description ?? "").Trim(), (long)desc.DedicatedVideoMemory, luid));
                            }
                        }
                        finally { Marshal.ReleaseComObject(adapter); }
                    }
                }
                finally { Marshal.ReleaseComObject(factory); }

                if (adapters.Count > 0)
                {
                    var ordered = adapters.OrderByDescending(x => x.DedBytes).ToList();
                    primaryName = ordered[0].Name;
                    primaryLuid = ordered[0].LuidToken;
                    vramTotalGb = ordered[0].DedBytes > 0 ? Math.Round(ordered[0].DedBytes / 1073741824.0, 1) : DetectTotalVramGbFallback();
                    gpuVendor = primaryName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || primaryName.Contains("GeForce", StringComparison.OrdinalIgnoreCase) || primaryName.Contains("RTX", StringComparison.OrdinalIgnoreCase) ? "NVIDIA"
                        : (primaryName.Contains("AMD", StringComparison.OrdinalIgnoreCase) || primaryName.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "AMD"
                        : (primaryName.Contains("Intel", StringComparison.OrdinalIgnoreCase) || primaryName.Contains("Arc", StringComparison.OrdinalIgnoreCase) ? "Intel" : "Unknown"));
                    if (ordered.Count >= 2 && !ordered[^1].LuidToken.Equals(primaryLuid, StringComparison.OrdinalIgnoreCase))
                    {
                        hasHybridIgpu = true;
                        igpuName = ordered[^1].Name;
                    }
                }
            }
        }
        catch { }

        if (vramTotalGb <= 0) vramTotalGb = DetectTotalVramGbFallback();

        double? dedGb = null, sharedMb = null;
        double total3d = 0;
        var vramByPid = new Dictionary<int, double>();
        var gpu3dByPid = new Dictionary<int, double>();

        IntPtr q = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out q) == 0 && q != IntPtr.Zero)
            {
                PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out IntPtr cDed);
                PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out IntPtr cSh);
                PdhAddEnglishCounterW(q, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out IntPtr cGpu3d);
                IntPtr cProc = IntPtr.Zero, cProcFallback = IntPtr.Zero;
                bool hasLocal = PdhAddEnglishCounterW(q, @"\GPU Process Memory(*)\Local Usage", IntPtr.Zero, out cProc) == 0 && cProc != IntPtr.Zero;
                if (!hasLocal)
                    PdhAddEnglishCounterW(q, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out cProcFallback);

                if (PdhCollectQueryData(q) == 0)
                {
                    long primaryDedBytes = 0;
                    var deds = ReadPdhLargeArray(cDed);
                    if (deds.Count > 0)
                    {
                        if(AdapterBytes(deds,primaryLuid) is long bytes)
                        {
                            primaryDedBytes=bytes;
                            dedGb=Math.Round(bytes / 1073741824.0,2);
                        }
                    }

                    var shs = ReadPdhLargeArray(cSh);
                    if (shs.Count > 0)
                    {
                        if(AdapterBytes(shs,primaryLuid) is long bytes)
                            sharedMb=Math.Round(bytes / 1048576.0,0);
                    }

                    double maxValidMb = primaryDedBytes > 0 ? (primaryDedBytes / 1048576.0) * 1.15 : (vramTotalGb > 0 ? vramTotalGb * 1024.0 : 65536.0);
                    foreach (var (inst, rawBytes) in ReadPdhLargeArray(hasLocal ? cProc : cProcFallback))
                    {
                        if (!string.IsNullOrEmpty(primaryLuid) && !inst.Contains(primaryLuid, StringComparison.OrdinalIgnoreCase)) continue;
                        double mb = rawBytes / 1048576.0;
                        if (mb < 15 || mb > maxValidMb || !inst.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) continue;
                        int u2 = inst.IndexOf('_', 4);
                        if (u2 <= 4 || !int.TryParse(inst.AsSpan(4, u2 - 4), out int pid)) continue;
                        vramByPid[pid] = vramByPid.GetValueOrDefault(pid) + mb;
                    }

                    if (cGpu3d != IntPtr.Zero)
                    {
                        Thread.Sleep(60);
                        if (PdhCollectQueryData(q) == 0)
                        {
                            var rows = ReadPdhLargeArray(cGpu3d);
                            foreach (var (inst, val) in rows)
                            {
                                if (!string.IsNullOrEmpty(primaryLuid) && !inst.Contains(primaryLuid, StringComparison.OrdinalIgnoreCase)) continue;
                                total3d += val;
                                if (val > 0 && inst.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
                                {
                                    int u2 = inst.IndexOf('_', 4);
                                    if (u2 > 4 && int.TryParse(inst.AsSpan(4, u2 - 4), out int pid))
                                        gpu3dByPid[pid] = gpu3dByPid.GetValueOrDefault(pid) + val;
                                }
                            }
                            total3d = Math.Clamp(Math.Round(total3d, 1), 0, 100);
                        }
                    }
                }
            }
        }
        catch { }
        finally { if (q != IntPtr.Zero) try { PdhCloseQuery(q); } catch { } }

        // Group PIDs by process name cleanly and dispose every Process handle
        var grouped = new Dictionary<string, (int Count, double VramMb, double Gpu3d, double RamMb, string ExePath)>(StringComparer.OrdinalIgnoreCase);
        var pids = vramByPid.Keys.Union(gpu3dByPid.Keys).ToList();
        foreach (int pid in pids)
        {
            string pname = "";
            string exePath = "";
            double ramMb = 0;
            try
            {
                using var pr = Process.GetProcessById(pid);
                pname = pr.ProcessName;
                ramMb = pr.WorkingSet64 / 1048576.0;
                try { exePath = pr.MainModule?.FileName ?? ""; } catch { }
            }
            catch { continue; }
            if (string.IsNullOrWhiteSpace(pname)) continue;

            double vm = vramByPid.GetValueOrDefault(pid);
            double g3 = gpu3dByPid.GetValueOrDefault(pid);
            if (grouped.TryGetValue(pname, out var cur))
            {
                grouped[pname] = (cur.Count + 1, cur.VramMb + vm, Math.Min(100, cur.Gpu3d + g3), cur.RamMb + ramMb, string.IsNullOrEmpty(cur.ExePath) ? exePath : cur.ExePath);
            }
            else
            {
                grouped[pname] = (1, vm, Math.Min(100, g3), ramMb, exePath);
            }
        }

        var topProcs = grouped
            .OrderByDescending(kv => kv.Value.VramMb)
            .ThenByDescending(kv => kv.Value.Gpu3d)
            .Take(12)
            .Select(kv => new LiveVramProcessEntry(
                kv.Key,
                kv.Value.Count,
                Math.Round(kv.Value.VramMb, 1),
                Math.Round(kv.Value.Gpu3d, 1),
                Math.Round(kv.Value.RamMb, 0),
                kv.Value.ExePath))
            .ToList();

        return new LiveGpuVramBreakdown(primaryName, gpuVendor, dedGb, vramTotalGb, sharedMb, total3d, hasHybridIgpu, igpuName, topProcs);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_adlCtx != IntPtr.Zero)
            {
                try { ADL2_Main_Control_Destroy(_adlCtx); } catch { }
                _adlCtx = IntPtr.Zero;
                _adlAdapter = -1;
            }
            if (_nvmlShutdown != null)
            {
                try { _nvmlShutdown(); } catch { }
                _nvmlShutdown = null;
                _nvmlDev = IntPtr.Zero;
            }
            if (_nvmlMod != IntPtr.Zero)
            {
                NativeLibrary.Free(_nvmlMod);
                _nvmlMod = IntPtr.Zero;
            }
        }
    }
}
