using System.Runtime.InteropServices;

namespace UltimateControlCenter.Services;

internal sealed record GpuTuningValues(int MaxClockMHz, int MinClockMHz, int VoltageMv, int VramMHz,
    int PowerPercent, int ZeroRpm, string FanCurve);

internal sealed record GpuTuningSnapshot(GpuTuningValues Current, GpuTuningValues Defaults,
    bool IsFactory, bool IsFactoryPowerAndClocks, string Key)
{
    public int MaxClockMHz => Current.MaxClockMHz;
    public int MinClockMHz => Current.MinClockMHz;
    public int VoltageMv => Current.VoltageMv;
    public int VramMHz => Current.VramMHz;
    public int PowerPercent => Current.PowerPercent;
    public int ZeroRpm => Current.ZeroRpm;
    public string FanCurve => Current.FanCurve;
    public string Profile => FormattableString.Invariant(
        $"{(IsFactory ? "Factory" : IsFactoryPowerAndClocks ? "Factory clocks · custom tuning" : "Custom")} · {MinClockMHz}–{MaxClockMHz} MHz · {VoltageMv} mV · VRAM {VramMHz} MHz · {PowerPercent:+0;-0;0}%");
}

/// <summary>Reads configured limits, not momentary sensor values or UCC's requested mode.
/// The OD8 voltage and curve interpretation is verified for desktop RX 6950 XT only.</summary>
internal static class GpuTuningReadback
{
    private static readonly Lock Gate = new();
    private static GpuTuningSnapshot? _cached;
    private static long _refreshAt;

    internal static GpuTuningSnapshot? Read()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return null;
        lock (Gate)
        {
            if (Environment.TickCount64 < _refreshAt) return _cached;
            try { _cached = Query(); }
            catch (Exception) { _cached = null; } // A driver update can remove the library or an export.
            _refreshAt = Environment.TickCount64 + 3000;
            return _cached;
        }
    }

    // See GPUOpen ADL adl_defines.h (ADLOD8SettingId) and adl_structures.h.
    // Init returns count, capabilities, then feature/min/max/default for each setting.
    // Current returns count then one configured value per setting.
    private const int Capacity = 120, Voltage = 37;
    private static readonly int[] Required = [0, 1, 8, 9, 15, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, Voltage];

    internal static GpuTuningSnapshot? Decode(ReadOnlySpan<int> init, ReadOnlySpan<int> current)
    {
        if (init.IsEmpty || current.IsEmpty || init[0] is <= Voltage or > Capacity ||
            current[0] != init[0] || init.Length < 2 + 4 * init[0] || current.Length < 1 + current[0])
            return null;
        int count = init[0];
        ReadOnlySpan<int> values = current.Slice(1, count);
        Span<int> defaults = stackalloc int[count];
        foreach (int i in Required)
        {
            int offset = 2 + 4 * i;
            if (init[offset] == 0 || init[offset + 1] > init[offset + 2]) return null;
            // Some factory fan points are below the manual editing floor.
            if (values[i] != init[offset + 3] &&
                (values[i] < init[offset + 1] || values[i] > init[offset + 2])) return null;
        }
        bool factory = true;
        var key = new System.Text.StringBuilder("od8-6950xt");
        for (int i = 0; i < count; i++)
        {
            int offset = 2 + 4 * i;
            defaults[i] = init[offset + 3];
            if (init[offset] == 0) continue;
            factory &= values[i] == defaults[i];
            key.Append(System.Globalization.CultureInfo.InvariantCulture, $"|{i}={values[i]}");
        }
        var actual = ParseValues(values);
        var original = ParseValues(defaults);
        if (actual is null || original is null) return null;
        bool sameLimits = actual.MaxClockMHz == original.MaxClockMHz && actual.MinClockMHz == original.MinClockMHz &&
            actual.VoltageMv == original.VoltageMv && actual.VramMHz == original.VramMHz &&
            actual.PowerPercent == original.PowerPercent;
        return new(actual, original, factory, sameLimits, key.ToString());
    }

    private static GpuTuningValues? ParseValues(ReadOnlySpan<int> values)
    {
        if (values[0] <= 0 || values[1] <= 0 || values[1] > values[0] || values[8] <= 0 ||
            values[Voltage] is < 400 or > 2000 || values[9] is < -100 or > 100 || values[15] is not (0 or 1))
            return null;
        string[] curve = new string[5];
        for (int p = 0; p < curve.Length; p++)
        {
            int i = 19 + 2 * p;
            if (values[i] is <= 0 or > 150 || values[i + 1] is < 0 or > 100 ||
                (p > 0 && values[i] < values[i - 2])) return null;
            curve[p] = FormattableString.Invariant($"{values[i]}°C {values[i + 1]}%");
        }
        return new(values[0], values[1], values[Voltage], values[8], values[9], values[15], string.Join(", ", curve));
    }

    internal static bool MatchesAdapter(int vendorId, string? name) =>
        vendorId is 1002 or 0x1002 &&
        string.Equals(name?.Trim(), "AMD Radeon RX 6950 XT", StringComparison.OrdinalIgnoreCase);

    // A motherboard GPU may be the first active AMD adapter even on a PC with
    // an unrelated discrete GPU. Match the DXGI target before sampling ADL.
    internal static int SensorAdapter(IntPtr context,string name)
    {
        if(string.IsNullOrWhiteSpace(name) || ADL2_Adapter_NumberOfAdapters_Get(context,out int n)!=0 ||
            n is <1 or >64)return -1;
        int size=Marshal.SizeOf<AdapterInfo>();
        var adapters=new AdapterInfo[n];
        for(int i=0;i<n;i++)adapters[i].Size=size;
        if(ADL2_Adapter_AdapterInfo_Get(context,adapters,n*size)!=0)return -1;
        var candidates=new List<(int Index,int Bus,int Device,int Function)>();
        foreach(var a in adapters)
        {
            if(a.Present==0 || a.Vendor is not (1002 or 0x1002) || a.Index<0
               || !string.Equals(a.Name?.Trim(),name.Trim(),StringComparison.OrdinalIgnoreCase))continue;
            if(ADL2_Adapter_Active_Get(context,a.Index,out int active)!=0 || active==0)continue;
            if(ADL2_Overdrive_Caps(context,a.Index,out int supported,out _,out int version)!=0
                || supported==0 || version<7)continue;
            candidates.Add((a.Index,a.Bus,a.Device,a.Function));
        }
        return SelectSensorIndex(candidates);
    }

    internal static int SelectSensorIndex(IReadOnlyList<(int Index,int Bus,int Device,int Function)> matches)
    {
        if(matches.Count==0)return -1;
        var first=matches[0];
        if(matches.Count>1 && (first.Bus<0 || matches.Any(x=>x.Bus!=first.Bus ||
            x.Device!=first.Device || x.Function!=first.Function)))return -1;
        return first.Index;
    }

    private static GpuTuningSnapshot? Query()
    {
        if (ADL2_Main_Control_Create(Allocate, 1, out var context) != 0 || context == IntPtr.Zero) return null;
        try
        {
            if (ADL2_Adapter_NumberOfAdapters_Get(context, out int n) != 0 || n is < 1 or > 64) return null;
            int size = Marshal.SizeOf<AdapterInfo>();
            var adapters = new AdapterInfo[n];
            for (int i = 0; i < n; i++) adapters[i].Size = size;
            if (ADL2_Adapter_AdapterInfo_Get(context, adapters, n * size) != 0) return null;
            AdapterInfo? selected = null;
            foreach (var adapter in adapters)
            {
                if (adapter.Present == 0 || !MatchesAdapter(adapter.Vendor, adapter.Name)) continue;
                if (adapter.Index < 0 || ADL2_Adapter_Active_Get(context, adapter.Index, out int active) != 0) return null;
                if (active == 0) continue;
                if (ADL2_Overdrive_Caps(context, adapter.Index, out int supported, out _, out int version) != 0 ||
                    supported == 0 || version != 8) return null;
                // Multiple display handles on the same PCI function refer to one board.
                if (selected is { } previous && (adapter.Bus < 0 ||
                    (adapter.Bus, adapter.Device, adapter.Function) != (previous.Bus, previous.Device, previous.Function)))
                    return null;
                selected ??= adapter;
            }
            if (selected is not { } target) return null;
            int[] init = new int[2 + 4 * Capacity], current = new int[1 + Capacity];
            init[0] = current[0] = Capacity;
            if (ADL2_Overdrive8_Init_Setting_Get(context, target.Index, init) != 0 ||
                ADL2_Overdrive8_Current_Setting_Get(context, target.Index, current) != 0) return null;
            return Decode(init, current);
        }
        finally { ADL2_Main_Control_Destroy(context); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct AdapterInfo
    {
        public int Size, Index;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Udid;
        public int Bus, Device, Function, Vendor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DisplayName;
        public int Present, Exists;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DriverPath;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string DriverPathExt;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Pnp;
        public int OsDisplayIndex;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr Allocator(int size);
    private static readonly Allocator Allocate = Marshal.AllocHGlobal;
    private const string Adl = "atiadlxx.dll";

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Adl, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Main_Control_Create(Allocator cb, int connected, out IntPtr context);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Adl, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Main_Control_Destroy(IntPtr context);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Adl, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Adl, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context, [In, Out] AdapterInfo[] adapters, int size);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Adl, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Adapter_Active_Get(IntPtr context, int index, out int active);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Adl, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Overdrive_Caps(IntPtr context, int index, out int supported, out int enabled, out int version);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Adl, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Overdrive8_Init_Setting_Get(IntPtr context, int index, [In, Out] int[] table);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport(Adl, CallingConvention = CallingConvention.Cdecl)]
    private static extern int ADL2_Overdrive8_Current_Setting_Get(IntPtr context, int index, [In, Out] int[] table);
}
