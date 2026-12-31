using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class FullScreenControlService
{
    private readonly ProcessRunner _runner;
    private readonly HardwareAndTvService _hwTv;

    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const uint CDS_UPDATEREGISTRY = 0x00000001u;
    private const uint CDS_TEST = 0x00000002u;
    private const int DM_PELSWIDTH = 0x00080000;
    private const int DM_PELSHEIGHT = 0x00100000;
    private const int DM_DISPLAYFREQUENCY = 0x00400000;
    private const int DM_DISPLAYORIENTATION = 0x00000080;
    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    private const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL = 11;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2 = 15;
    private const int DISPLAYCONFIG_DEVICE_INFO_SET_WCG_STATE = 17;
    private const int DISPLAYCONFIG_DEVICE_INFO_SET_SDR_WHITE_LEVEL = unchecked((int)0xFFFFFFEE);
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_DPI_SCALE = -3;
    private const int DISPLAYCONFIG_DEVICE_INFO_SET_DPI_SCALE = -4;

    private static readonly int[] DpiScaleTable = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };

    private const string NlStatePath = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";
    private const string NlSettingsPath = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.settings\windows.data.bluelightreduction.settings";
    private const string DxPrefsPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string IcmDisplayBase = @"Software\Microsoft\Windows NT\CurrentVersion\ICM\ProfileAssociations\Display\{4d36e96e-e325-11ce-bfc1-08002be10318}";

    private static string PrevWallpaperFile => Path.Combine(ProcessRunner.GameToolsDir, "prev-wallpaper.txt");

    public FullScreenControlService(ProcessRunner runner, HardwareAndTvService hwTv)
    {
        _runner = runner;
        _hwTv = hwTv;
    }

    // ==================== WIN32 INTEROP ====================
    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] private struct DC_HDR { public int type; public int size; public LUID luid; public uint id; }
    [StructLayout(LayoutKind.Sequential)] private struct DC_SDR_GET { public DC_HDR header; public uint level; }
    [StructLayout(LayoutKind.Sequential)] private struct DC_SDR_SET { public DC_HDR header; public uint level; public byte finalValue; }
    [StructLayout(LayoutKind.Sequential)] private struct DC_COLOR1 { public DC_HDR header; public uint value; public int colorEncoding; public int bitsPerColorChannel; }
    [StructLayout(LayoutKind.Sequential)] private struct DC_COLOR2 { public DC_HDR header; public uint value; public int colorEncoding; public uint bitsPerColorChannel; public int activeColorMode; }
    [StructLayout(LayoutKind.Sequential)] private struct DC_SET_STATE { public DC_HDR header; public uint value; }
    [StructLayout(LayoutKind.Sequential)] private struct DC_DPI_GET { public DC_HDR header; public int minScaleRel; public int curScaleRel; public int maxScaleRel; }
    [StructLayout(LayoutKind.Sequential)] private struct DC_DPI_SET { public DC_HDR header; public int scaleRel; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DC_SOURCE_NAME
    {
        public DC_HDR header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DC_TARGET_NAME
    {
        public DC_HDR header;
        public uint flags;
        public int outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DC_SDR_GET info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int DisplayConfigGetColor1(ref DC_COLOR1 info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int DisplayConfigGetColor2(ref DC_COLOR2 info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int DisplayConfigGetSourceName(ref DC_SOURCE_NAME info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int DisplayConfigGetTargetName(ref DC_TARGET_NAME info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int DisplayConfigGetDpi(ref DC_DPI_GET info);
    [DllImport("user32.dll")] private static extern int DisplayConfigSetDeviceInfo(ref DC_SDR_SET info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")] private static extern int DisplayConfigSetState(ref DC_SET_STATE info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo")] private static extern int DisplayConfigSetDpi(ref DC_DPI_SET info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string lpszDeviceName, ref DEVMODEW lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, string pvParam, uint fWinIni);

    // ==================== AMD ADL2 INTEROP ====================
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr AdlAllocFn(int size);
    private static readonly AdlAllocFn AdlAlloc = Marshal.AllocHGlobal;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct AdlAdapterInfo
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

    [StructLayout(LayoutKind.Sequential)] private struct AdlDisplayId { public int LogIdx, PhysIdx, LogAdp, PhysAdp; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct AdlDisplayInfo
    {
        public AdlDisplayId Id; public int Ctrl;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Mfg;
        public int Type, OutType, Conn, Mask, Val;
    }

    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL2_Main_Control_Create(AdlAllocFn cb, int enumConnected, out IntPtr ctx);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr ctx, IntPtr info, int size);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL2_Display_DisplayInfo_Get(IntPtr ctx, int adp, out int num, out IntPtr info, int force);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL2_Display_Color_Get(IntPtr ctx, int adp, int disp, int colorType, out int cur, out int def, out int min, out int max, out int step);
    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int ADL2_Display_Color_Set(IntPtr ctx, int adp, int disp, int colorType, int val);

    // ==================== PURE HELPERS (UNIT-TESTED) ====================
    public static int SdrWhiteLevelUnitsToNits(uint units) => (int)Math.Round(units * 0.08);
    public static uint NitsToSdrWhiteLevelUnits(int nits) => (uint)Math.Clamp((int)Math.Round(nits * 1000.0 / 80.0), 1000, 6000);

    public static int ComputeDpiPercentFromRel(int minRel, int curRel)
    {
        int recommendedIdx = Math.Clamp(-minRel, 0, DpiScaleTable.Length - 1);
        int actualIdx = Math.Clamp(recommendedIdx + curRel, 0, DpiScaleTable.Length - 1);
        return DpiScaleTable[actualIdx];
    }

    public static int ComputeDpiRelFromPercent(int minRel, int maxRel, int targetPercent)
    {
        int recommendedIdx = Math.Clamp(-minRel, 0, DpiScaleTable.Length - 1);
        int bestIdx = 0;
        int bestDiff = int.MaxValue;
        for (int i = 0; i < DpiScaleTable.Length; i++)
        {
            int diff = Math.Abs(DpiScaleTable[i] - targetPercent);
            if (diff < bestDiff) { bestDiff = diff; bestIdx = i; }
        }
        return Math.Clamp(bestIdx - recommendedIdx, minRel, maxRel);
    }

    public static int? ParsePowercfgVideoIdleMinutes(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var matches = Regex.Matches(output, @"0x([0-9a-fA-F]{8})");
        if (matches.Count < 1) return null;
        // Powercfg prints: minimum (0x00000000), maximum (0xffffffff), increment (0x00000001), current AC, current DC
        // Take the second-to-last hex match if >= 5 matches, else the last.
        string hex = matches.Count >= 5 ? matches[^2].Groups[1].Value : matches[^1].Groups[1].Value;
        if (uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint seconds))
            return seconds == 0 ? 0 : (int)Math.Max(1, Math.Round(seconds / 60.0));
        return null;
    }

    public static string UpdateDirectXGlobalFlag(string current, string key, string value)
    {
        var parts = (current ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        parts.Add($"{key}={value}");
        return string.Join(';', parts) + ";";
    }

    public static (bool Active, bool ScheduleEnabled, int StartHour, int StartMin, int EndHour, int EndMin, int StrengthPct) DecodeNightLightState(byte[]? stateBytes, byte[]? settingsBytes)
    {
        bool active = stateBytes != null && stateBytes.Length > 18 && stateBytes[18] == 0x15;
        bool sched = false;
        int sh = 21, sm = 0, eh = 7, em = 0, tempK = 4800;

        if (settingsBytes != null && settingsBytes.Length >= 32)
        {
            int idx = 23;
            if (idx + 1 < settingsBytes.Length && settingsBytes[idx] == 0x02 && settingsBytes[idx + 1] == 0x01)
            {
                sched = true;
                idx += 2;
            }
            for (int i = idx; i < settingsBytes.Length - 3; i++)
            {
                if (settingsBytes[i] == 0xCA && settingsBytes[i + 1] == 0x14 && settingsBytes[i + 2] == 0x0E)
                {
                    sh = Math.Clamp((int)settingsBytes[i + 3], 0, 23);
                    if (i + 5 < settingsBytes.Length && settingsBytes[i + 4] == 0x2E) sm = Math.Clamp((int)settingsBytes[i + 5], 0, 59);
                }
                else if (settingsBytes[i] == 0xCA && settingsBytes[i + 1] == 0x1E && settingsBytes[i + 2] == 0x0E)
                {
                    eh = Math.Clamp((int)settingsBytes[i + 3], 0, 23);
                    if (i + 5 < settingsBytes.Length && settingsBytes[i + 4] == 0x2E) em = Math.Clamp((int)settingsBytes[i + 5], 0, 59);
                }
                else if (settingsBytes[i] == 0xCF && settingsBytes[i + 1] == 0x28 && i + 3 < settingsBytes.Length)
                {
                    int b0 = settingsBytes[i + 2];
                    int b1 = settingsBytes[i + 3];
                    int k = ((b1 & 0xFF) << 6) | ((b0 & 0x7F) >> 1);
                    if (k is >= 1200 and <= 6500) tempK = k;
                }
            }
        }
        int strengthPct = Math.Clamp((int)Math.Round((6500 - tempK) / (6500.0 - 1200.0) * 100.0), 0, 100);
        return (active, sched, sh, sm, eh, em, strengthPct);
    }

    public static byte[] BuildNightLightStateBytes(byte[]? existing, bool enable)
    {
        byte[] ts = { 0xB5, 0xC3, 0xD0, 0xD8, 0x06 };
        if (existing != null && existing.Length >= 15)
        {
            ts = existing.Skip(10).Take(5).ToArray();
            ts[0] = (byte)((ts[0] + 1) & 0x7F | 0x80);
        }
        var list = new List<byte>
        {
            0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06
        };
        list.AddRange(ts);
        list.AddRange(new byte[] { 0x2A, 0x2B, 0x0E, enable ? (byte)0x15 : (byte)0x13, 0x43, 0x42, 0x01, 0x00 });
        if (enable) list.AddRange(new byte[] { 0x10, 0x00 });
        list.AddRange(new byte[] { 0xD0, 0x0A, 0x02, 0xC6, 0x14, 0xE5, 0xD3, 0x9F, 0xEE, 0xE2, 0x98, 0xE1, 0xEE, 0x01, 0x00, 0x00, 0x00, 0x00 });
        return list.ToArray();
    }

    public static byte[] BuildNightLightSettingsBytes(byte[]? existing, bool scheduleEnabled, int startHour, int startMin, int endHour, int endMin, int strengthPct)
    {
        startHour = Math.Clamp(startHour, 0, 23);
        startMin = Math.Clamp(startMin, 0, 59);
        endHour = Math.Clamp(endHour, 0, 23);
        endMin = Math.Clamp(endMin, 0, 59);
        int kelvin = Math.Clamp((int)Math.Round(6500 - Math.Clamp(strengthPct, 0, 100) / 100.0 * (6500 - 1200)), 1200, 6500);
        byte tempLo = (byte)(((kelvin & 0x3F) << 1) | 0x80);
        byte tempHi = (byte)((kelvin >> 6) & 0x7F);

        byte[] ts = { 0x8B, 0xF3, 0xD8, 0x9C, 0x06 };
        if (existing != null && existing.Length >= 15)
        {
            ts = existing.Skip(10).Take(5).ToArray();
            ts[0] = (byte)((ts[0] + 1) & 0x7F | 0x80);
        }

        var payload = new List<byte> { 0x43, 0x42, 0x01, 0x00 };
        if (scheduleEnabled) payload.AddRange(new byte[] { 0x02, 0x01 });
        payload.AddRange(new byte[] { 0xCA, 0x14, 0x0E, (byte)startHour });
        if (startMin > 0) payload.AddRange(new byte[] { 0x2E, (byte)startMin });
        payload.Add(0x00);
        payload.AddRange(new byte[] { 0xCA, 0x1E, 0x0E, (byte)endHour });
        if (endMin > 0) payload.AddRange(new byte[] { 0x2E, (byte)endMin });
        payload.Add(0x00);
        payload.AddRange(new byte[] { 0xCF, 0x28, tempLo, tempHi, 0xCA, 0x32, 0x00, 0xCA, 0x3C, 0x00 });

        var all = new List<byte> { 0x43, 0x42, 0x01, 0x00, 0x0A, 0x02, 0x01, 0x00, 0x2A, 0x06 };
        all.AddRange(ts);
        all.AddRange(new byte[] { 0x2A, 0x2B, 0x0E, (byte)payload.Count });
        all.AddRange(payload);
        all.AddRange(new byte[] { 0x00, 0x00, 0x00, 0x00 });
        return all.ToArray();
    }

    // ==================== #1 + #2 + #6 DISPLAY CONFIG (MODES, DPI, SDR WHITE, ACM, ICC) ====================
    private sealed record ActivePathEntry(LUID Luid, uint SourceId, uint TargetId, string GdiName, string FriendlyName, string MonitorPath);

    private static List<ActivePathEntry> EnumerateActiveDisplayPaths()
    {
        var list = new List<ActivePathEntry>();
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint nPaths, out uint nModes) != 0 || nPaths == 0)
            return list;
        IntPtr paths = Marshal.AllocHGlobal((int)nPaths * 72);
        IntPtr modes = Marshal.AllocHGlobal((int)nModes * 64);
        try
        {
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref nPaths, paths, ref nModes, modes, IntPtr.Zero) != 0)
                return list;
            var seen = new HashSet<string>();
            for (int i = 0; i < nPaths; i++)
            {
                int srcOff = i * 72;
                var luid = new LUID { Low = (uint)Marshal.ReadInt32(paths, srcOff), High = Marshal.ReadInt32(paths, srcOff + 4) };
                uint srcId = (uint)Marshal.ReadInt32(paths, srcOff + 8);
                int tgtOff = srcOff + 20;
                uint tgtId = (uint)Marshal.ReadInt32(paths, tgtOff + 8);
                if (!seen.Add($"{luid.Low}:{luid.High}:{tgtId}")) continue;

                var sn = new DC_SOURCE_NAME { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, size = Marshal.SizeOf<DC_SOURCE_NAME>(), luid = luid, id = srcId } };
                string gdi = DisplayConfigGetSourceName(ref sn) == 0 ? sn.viewGdiDeviceName : "";

                var tn = new DC_TARGET_NAME { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, size = Marshal.SizeOf<DC_TARGET_NAME>(), luid = luid, id = tgtId } };
                string friendly = gdi;
                string mPath = "";
                if (DisplayConfigGetTargetName(ref tn) == 0)
                {
                    if (!string.IsNullOrWhiteSpace(tn.monitorFriendlyDeviceName)) friendly = tn.monitorFriendlyDeviceName;
                    mPath = tn.monitorDevicePath ?? "";
                }
                list.Add(new ActivePathEntry(luid, srcId, tgtId, gdi, friendly, mPath));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(paths);
            Marshal.FreeHGlobal(modes);
        }
        return list;
    }

    private static List<object> GetMonitorsFullInfo()
    {
        var paths = EnumerateActiveDisplayPaths();
        var iccList = GetInstalledIccProfiles();
        var res = new List<object>();

        foreach (var p in paths)
        {
            var curDm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            bool hasCur = !string.IsNullOrEmpty(p.GdiName) && EnumDisplaySettingsW(p.GdiName, -1, ref curDm);
            int curW = hasCur ? (int)curDm.dmPelsWidth : 0;
            int curH = hasCur ? (int)curDm.dmPelsHeight : 0;
            int curHz = hasCur ? (int)curDm.dmDisplayFrequency : 0;
            int curOrient = hasCur ? (int)curDm.dmDisplayOrientation : 0;

            var modeSet = new HashSet<(int W, int H, int Hz)>();
            if (!string.IsNullOrEmpty(p.GdiName))
            {
                var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                for (int m = 0; EnumDisplaySettingsW(p.GdiName, m, ref dm); m++)
                {
                    if (dm.dmBitsPerPel >= 24 && dm.dmPelsWidth >= 800 && dm.dmPelsHeight >= 600 && dm.dmDisplayFrequency >= 24)
                        modeSet.Add(((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmDisplayFrequency));
                }
            }
            var modes = modeSet
                .OrderByDescending(x => x.W * x.H)
                .ThenByDescending(x => x.Hz)
                .Take(40)
                .Select(x => new { width = x.W, height = x.H, hz = x.Hz, label = $"{x.W}×{x.H} @ {x.Hz} Hz" })
                .ToList();

            var dpiInfo = new DC_DPI_GET { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_DPI_SCALE, size = Marshal.SizeOf<DC_DPI_GET>(), luid = p.Luid, id = p.SourceId } };
            int dpiPct = 100;
            var dpiOptions = new List<int> { 100, 125, 150, 175, 200 };
            if (DisplayConfigGetDpi(ref dpiInfo) == 0)
            {
                dpiPct = ComputeDpiPercentFromRel(dpiInfo.minScaleRel, dpiInfo.curScaleRel);
                int recIdx = Math.Clamp(-dpiInfo.minScaleRel, 0, DpiScaleTable.Length - 1);
                dpiOptions = Enumerable.Range(dpiInfo.minScaleRel, Math.Max(1, dpiInfo.maxScaleRel - dpiInfo.minScaleRel + 1))
                    .Select(rel => DpiScaleTable[Math.Clamp(recIdx + rel, 0, DpiScaleTable.Length - 1)])
                    .Distinct()
                    .ToList();
            }

            var sdrInfo = new DC_SDR_GET { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, size = Marshal.SizeOf<DC_SDR_GET>(), luid = p.Luid, id = p.TargetId } };
            int? sdrNits = DisplayConfigGetDeviceInfo(ref sdrInfo) == 0 && sdrInfo.level > 0
                ? SdrWhiteLevelUnitsToNits(sdrInfo.level)
                : null;

            bool? hdrSupported=null,hdrEnabled=null,hdrPreference=null,acmSupported=null,acmEnabled=null,wideActive=null;
            var c2 = new DC_COLOR2 { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2, size = Marshal.SizeOf<DC_COLOR2>(), luid = p.Luid, id = p.TargetId } };
            if (DisplayConfigGetColor2(ref c2) == 0)
            {
                hdrSupported = (c2.value & 0x10) != 0;
                hdrPreference = (c2.value & 0x20) != 0;
                hdrEnabled = NativeDisplaySwitchHelper.IsHdrMode((uint)c2.activeColorMode);
                if(hdrEnabled.HasValue)wideActive=c2.activeColorMode==1;
                acmSupported = (c2.value & 0x40) != 0;
                acmEnabled = (c2.value & 0x80) != 0;
            }
            else
            {
                var c1 = new DC_COLOR1 { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, size = Marshal.SizeOf<DC_COLOR1>(), luid = p.Luid, id = p.TargetId } };
                if (DisplayConfigGetColor1(ref c1) == 0)
                {
                    hdrSupported = (c1.value & 0x1) != 0;
                    hdrEnabled=(c1.value&2)==0?false:(c1.value&4)!=0?null:true;
                }
            }

            var (regSubKey, sdrIcc, hdrIcc) = ReadMonitorIccAssociation(p.GdiName);

            res.Add(new
            {
                gdiName = p.GdiName,
                friendlyName = p.FriendlyName,
                width = curW,
                height = curH,
                hz = curHz,
                orientation = curOrient,
                dpiPercent = dpiPct,
                dpiOptions,
                sdrWhiteNits = sdrNits,
                hdrSupported,
                hdrEnabled, hdrPreference, wideActive,
                acmSupported,
                acmEnabled,
                icmSubKey = regSubKey,
                sdrIccProfile = sdrIcc,
                hdrIccProfile = hdrIcc,
                availableIccProfiles = iccList,
                modes
            });
        }
        return res;
    }

    public object ApplyMonitorMode(string gdiName, int width, int height, int hz, int orientation)
    {
        var cur = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsW(gdiName, -1, ref cur))
            return new { ok = false, message = $"Monitor '{gdiName}' not found." };
        cur.dmPelsWidth = (uint)Math.Max(640, width);
        cur.dmPelsHeight = (uint)Math.Max(480, height);
        cur.dmDisplayFrequency = (uint)Math.Max(24, hz);
        cur.dmDisplayOrientation = (uint)Math.Clamp(orientation, 0, 3);
        cur.dmFields = DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY | DM_DISPLAYORIENTATION;

        int testRc = ChangeDisplaySettingsExW(gdiName, ref cur, IntPtr.Zero, CDS_TEST, IntPtr.Zero);
        if (testRc != 0)
            return new { ok = false, message = $"Windows rejected mode {width}×{height} @ {hz} Hz on {gdiName} (rc={testRc})." };

        int applyRc = ChangeDisplaySettingsExW(gdiName, ref cur, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero);
        return new
        {
            ok = applyRc == 0,
            message = applyRc == 0
                ? $"Applied {width}×{height} @ {hz} Hz ({orientation * 90}°) on {gdiName}."
                : $"Failed to apply mode on {gdiName} (rc={applyRc})."
        };
    }

    public object ApplyMonitorDpi(string gdiName, int scalePercent)
    {
        var target = EnumerateActiveDisplayPaths().FirstOrDefault(x => x.GdiName.Equals(gdiName, StringComparison.OrdinalIgnoreCase));
        if (target == null) return new { ok = false, message = $"Monitor '{gdiName}' not found." };

        var dpiInfo = new DC_DPI_GET { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_DPI_SCALE, size = Marshal.SizeOf<DC_DPI_GET>(), luid = target.Luid, id = target.SourceId } };
        if (DisplayConfigGetDpi(ref dpiInfo) != 0)
            return new { ok = false, message = "Could not query Windows DPI scaling range for this display." };

        int rel = ComputeDpiRelFromPercent(dpiInfo.minScaleRel, dpiInfo.maxScaleRel, scalePercent);
        var setReq = new DC_DPI_SET { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_SET_DPI_SCALE, size = Marshal.SizeOf<DC_DPI_SET>(), luid = target.Luid, id = target.SourceId }, scaleRel = rel };
        int rc = DisplayConfigSetDpi(ref setReq);
        return new
        {
            ok = rc == 0,
            dpiPercent = ComputeDpiPercentFromRel(dpiInfo.minScaleRel, rel),
            message = rc == 0 ? $"Set Windows DPI scaling on {target.FriendlyName} to {ComputeDpiPercentFromRel(dpiInfo.minScaleRel, rel)}%." : $"Windows returned rc={rc} updating DPI scale."
        };
    }

    public object ApplySdrWhiteLevel(string gdiName, int nits)
    {
        var target = EnumerateActiveDisplayPaths().FirstOrDefault(x => x.GdiName.Equals(gdiName, StringComparison.OrdinalIgnoreCase));
        if (target == null) return new { ok = false, message = $"Monitor '{gdiName}' not found." };
        uint units = NitsToSdrWhiteLevelUnits(nits);
        var req = new DC_SDR_SET
        {
            header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_SET_SDR_WHITE_LEVEL, size = Marshal.SizeOf<DC_SDR_SET>(), luid = target.Luid, id = target.TargetId },
            level = units,
            finalValue = 1
        };
        int rc = DisplayConfigSetDeviceInfo(ref req);
        var actual=new DC_SDR_GET { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL,
            size = Marshal.SizeOf<DC_SDR_GET>(), luid = target.Luid, id = target.TargetId } };
        int? applied=DisplayConfigGetDeviceInfo(ref actual)==0 && actual.level>0?SdrWhiteLevelUnitsToNits(actual.level):null;
        bool verified=rc==0 && applied==SdrWhiteLevelUnitsToNits(units);
        return new
        {
            ok=verified,
            sdrWhiteNits=applied,
            message=verified?$"Windows reports SDR content white at {applied} nits on {target.FriendlyName}.":
                $"Windows did not confirm the requested SDR white level on {target.FriendlyName}. Check HDR status."
        };
    }

    public object ApplyAcmState(string gdiName, bool enabled)
    {
        var target = EnumerateActiveDisplayPaths().FirstOrDefault(x => x.GdiName.Equals(gdiName, StringComparison.OrdinalIgnoreCase));
        if (target == null) return new { ok = false, message = $"Monitor '{gdiName}' not found." };
        var req = new DC_SET_STATE
        {
            header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_SET_WCG_STATE, size = Marshal.SizeOf<DC_SET_STATE>(), luid = target.Luid, id = target.TargetId },
            value = enabled ? 1u : 0u
        };
        int rc = DisplayConfigSetState(ref req);
        var actual = new DC_COLOR2 { header = new DC_HDR { type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2,
            size = Marshal.SizeOf<DC_COLOR2>(), luid = target.Luid, id = target.TargetId } };
        bool? preference=DisplayConfigGetColor2(ref actual)==0?(actual.value&0x80)!=0:null;
        bool verified=rc==0 && preference==enabled;
        return new
        {
            ok=verified,acmEnabled=preference,
            message = verified ? $"Windows confirmed the wide color preference on {target.FriendlyName}." :
                $"Windows did not confirm the wide color preference on {target.FriendlyName}."
        };
    }

    private static List<string> GetInstalledIccProfiles()
    {
        try
        {
            string colorDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\spool\drivers\color");
            if (!Directory.Exists(colorDir)) return new();
            return Directory.EnumerateFiles(colorDir)
                .Where(f => f.EndsWith(".icc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".icm", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(n => n!)
                .ToList();
        }
        catch { return new(); }
    }

    private static (string SubKey, string SdrProfile, string HdrProfile) ReadMonitorIccAssociation(string gdiName)
    {
        try
        {
            var m = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
            if (!EnumDisplayDevicesW(gdiName, 0, ref m, 0)) return ("", "", "");
            string tail = m.DeviceID?.Split('\\').LastOrDefault() ?? "";
            if (string.IsNullOrWhiteSpace(tail)) return ("", "", "");
            using var rk = Registry.CurrentUser.OpenSubKey($@"{IcmDisplayBase}\{tail}");
            if (rk == null) return (tail, "", "");
            string[] sdrArr = rk.GetValue("ICMProfile") as string[] ?? Array.Empty<string>();
            string[] hdrArr = rk.GetValue("ICMProfileAC") as string[] ?? Array.Empty<string>();
            return (tail, sdrArr.FirstOrDefault() ?? "", hdrArr.FirstOrDefault() ?? "");
        }
        catch { return ("", "", ""); }
    }

    public object SetMonitorIccProfile(string icmSubKey, bool isHdr, string profileFileName)
    {
        if (string.IsNullOrWhiteSpace(icmSubKey) || !Regex.IsMatch(icmSubKey, @"^[0-9]{4}$"))
            return new { ok = false, message = "Monitor ICC association key not found." };
        string safeFile = Path.GetFileName(profileFileName ?? "");
        try
        {
            using var rk = Registry.CurrentUser.CreateSubKey($@"{IcmDisplayBase}\{icmSubKey}");
            rk.SetValue("UsePerUserProfiles", 1, RegistryValueKind.DWord);
            string valueName = isHdr ? "ICMProfileAC" : "ICMProfile";
            if (string.IsNullOrWhiteSpace(safeFile))
                rk.DeleteValue(valueName, throwOnMissingValue: false);
            else
                rk.SetValue(valueName, new[] { safeFile }, RegistryValueKind.MultiString);
            return new { ok = true, message = $"Assigned {(isHdr ? "HDR" : "SDR")} color profile '{(string.IsNullOrWhiteSpace(safeFile) ? "System Default" : safeFile)}' (re-open Settings/app if needed)." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    // ==================== #3 WINDOWS NIGHT LIGHT ====================
    public object GetNightLightStatus()
    {
        byte[]? st = null, cfg = null;
        try { using var k1 = Registry.CurrentUser.OpenSubKey(NlStatePath); st = k1?.GetValue("Data") as byte[]; } catch { }
        try { using var k2 = Registry.CurrentUser.OpenSubKey(NlSettingsPath); cfg = k2?.GetValue("Data") as byte[]; } catch { }
        var d = DecodeNightLightState(st, cfg);
        return new
        {
            active = d.Active,
            scheduleEnabled = d.ScheduleEnabled,
            startHour = d.StartHour,
            startMin = d.StartMin,
            endHour = d.EndHour,
            endMin = d.EndMin,
            strengthPct = d.StrengthPct
        };
    }

    public object ApplyNightLight(bool? active, bool? scheduleEnabled, int? startHour, int? startMin, int? endHour, int? endMin, int? strengthPct)
    {
        try
        {
            byte[]? curSt = null, curCfg = null;
            using (var k1 = Registry.CurrentUser.OpenSubKey(NlStatePath)) curSt = k1?.GetValue("Data") as byte[];
            using (var k2 = Registry.CurrentUser.OpenSubKey(NlSettingsPath)) curCfg = k2?.GetValue("Data") as byte[];
            var cur = DecodeNightLightState(curSt, curCfg);

            if (active.HasValue)
            {
                using var wk1 = Registry.CurrentUser.CreateSubKey(NlStatePath);
                wk1.SetValue("Data", BuildNightLightStateBytes(curSt, active.Value), RegistryValueKind.Binary);
            }
            if (scheduleEnabled.HasValue || startHour.HasValue || startMin.HasValue || endHour.HasValue || endMin.HasValue || strengthPct.HasValue)
            {
                using var wk2 = Registry.CurrentUser.CreateSubKey(NlSettingsPath);
                wk2.SetValue("Data", BuildNightLightSettingsBytes(
                    curCfg,
                    scheduleEnabled ?? cur.ScheduleEnabled,
                    startHour ?? cur.StartHour,
                    startMin ?? cur.StartMin,
                    endHour ?? cur.EndHour,
                    endMin ?? cur.EndMin,
                    strengthPct ?? cur.StrengthPct), RegistryValueKind.Binary);
            }
            return new { ok = true, nightLight = GetNightLightStatus(), message = "Updated Windows Night Light settings." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    // ==================== #4 FULL AMD ADL2 GPU COLOR CONTROLS ====================
    private static object QueryOrApplyAmdFullColor(int? brightness = null, int? contrast = null, int? saturation = null, int? hue = null, int? colorTemp = null, bool reset = false)
    {
        IntPtr ctx = IntPtr.Zero;
        try
        {
            if (ADL2_Main_Control_Create(AdlAlloc, 1, out ctx) != 0 || ctx == IntPtr.Zero)
                return new { supported = false, message = "AMD ADL2 unavailable (NVIDIA/Intel GPU)." };
            if (ADL2_Adapter_NumberOfAdapters_Get(ctx, out int n) != 0 || n <= 0)
                return new { supported = false };
            int aiSz = Marshal.SizeOf<AdlAdapterInfo>();
            IntPtr aiBuf = Marshal.AllocHGlobal(aiSz * n);
            try
            {
                if (ADL2_Adapter_AdapterInfo_Get(ctx, aiBuf, aiSz * n) != 0)
                    return new { supported = false };
                int diSz = Marshal.SizeOf<AdlDisplayInfo>();
                var busTried = new HashSet<int>();
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int i = 0; i < n; i++)
                    {
                        var ai = Marshal.PtrToStructure<AdlAdapterInfo>(IntPtr.Add(aiBuf, i * aiSz));
                        if (ai.Present == 0) continue;
                        bool isDiscrete = (ai.AdapterName ?? "").IndexOf("Graphics", StringComparison.OrdinalIgnoreCase) < 0;
                        if ((pass == 0 && !isDiscrete) || (pass == 1 && isDiscrete)) continue;
                        if (!busTried.Add(ai.BusNumber)) continue;

                        if (ADL2_Main_Control_Create(AdlAlloc, 1, out IntPtr subCtx) != 0 || subCtx == IntPtr.Zero) continue;
                        try
                        {
                            if (ADL2_Display_DisplayInfo_Get(subCtx, ai.AdapterIndex, out int num, out IntPtr diPtr, 0) != 0 || diPtr == IntPtr.Zero) continue;
                            try
                            {
                                for (int j = 0; j < num; j++)
                                {
                                    var di = Marshal.PtrToStructure<AdlDisplayInfo>(IntPtr.Add(diPtr, j * diSz));
                                    if ((di.Val & 3) != 3 || di.Id.LogAdp < 0) continue;
                                    string dName = di.Name ?? "";
                                    if (dName.Contains("TV", StringComparison.OrdinalIgnoreCase) || dName.Contains("SSCR", StringComparison.OrdinalIgnoreCase)) continue;

                                    int a = di.Id.LogAdp, d = di.Id.LogIdx;
                                    if (reset)
                                    {
                                        ADL2_Display_Color_Set(subCtx, a, d, 1, 0);
                                        ADL2_Display_Color_Set(subCtx, a, d, 2, 100);
                                        ADL2_Display_Color_Set(subCtx, a, d, 4, 100);
                                        ADL2_Display_Color_Set(subCtx, a, d, 8, 0);
                                        ADL2_Display_Color_Set(subCtx, a, d, 16, 6500);
                                    }
                                    else
                                    {
                                        if (brightness.HasValue) ADL2_Display_Color_Set(subCtx, a, d, 1, Math.Clamp(brightness.Value, -100, 100));
                                        if (contrast.HasValue) ADL2_Display_Color_Set(subCtx, a, d, 2, Math.Clamp(contrast.Value, 0, 200));
                                        if (saturation.HasValue) ADL2_Display_Color_Set(subCtx, a, d, 4, Math.Clamp(saturation.Value, 0, 200));
                                        if (hue.HasValue) ADL2_Display_Color_Set(subCtx, a, d, 8, Math.Clamp(hue.Value, -30, 30));
                                        if (colorTemp.HasValue) ADL2_Display_Color_Set(subCtx, a, d, 16, Math.Clamp(colorTemp.Value, 4000, 10000));
                                    }

                                    ADL2_Display_Color_Get(subCtx, a, d, 1, out int br, out _, out _, out _, out _);
                                    ADL2_Display_Color_Get(subCtx, a, d, 2, out int co, out _, out _, out _, out _);
                                    ADL2_Display_Color_Get(subCtx, a, d, 4, out int sa, out _, out _, out _, out _);
                                    ADL2_Display_Color_Get(subCtx, a, d, 8, out int hu, out _, out _, out _, out _);
                                    ADL2_Display_Color_Get(subCtx, a, d, 16, out int ct, out _, out _, out _, out _);
                                    return new { supported = true, monitorName = dName, brightness = br, contrast = co, saturation = sa, hue = hu, colorTemp = ct };
                                }
                            }
                            finally { Marshal.FreeHGlobal(diPtr); }
                        }
                        finally { ADL2_Main_Control_Destroy(subCtx); }
                    }
                }
                return new { supported = false };
            }
            finally { Marshal.FreeHGlobal(aiBuf); }
        }
        catch { return new { supported = false }; }
        finally { if (ctx != IntPtr.Zero) try { ADL2_Main_Control_Destroy(ctx); } catch { } }
    }

    public object SetGpuColor(int? brightness, int? contrast, int? saturation, int? hue, int? colorTemp, bool reset)
    {
        var result = QueryOrApplyAmdFullColor(brightness, contrast, saturation, hue, colorTemp, reset);
        if (reset)
        {
            try { File.WriteAllText(Path.Combine(ProcessRunner.GameToolsDir, "oled-color-temp.txt"), "6500", new UTF8Encoding(false)); } catch { }
        }
        else if (colorTemp.HasValue)
        {
            try { File.WriteAllText(Path.Combine(ProcessRunner.GameToolsDir, "oled-color-temp.txt"), Math.Clamp(colorTemp.Value, 4000, 10000).ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false)); } catch { }
        }
        return new { ok = true, gpuColor = result, message = reset ? "Reset GPU display color controls to factory defaults." : "Applied GPU display color controls." };
    }

    // ==================== #5 EXTENDED ASUS OLED CARE & PICTURE REGISTERS ====================
    public async Task<object> GetExtendedOledCareRegistersAsync()
    {
        if (!File.Exists(ProcessRunner.DwcExe))
            return new { supported = false, registers = new Dictionary<string, object?>() };
        var intProps = new[]
        {
            "OledLogoDetection", "OledTaskbarDetection", "OledBoundaryDetection", "OledScreenMove", "OledWarningTimer",
            "GameVisual", "Sharpness", "ShadowBoost", "Crosshair", "InputRange", "Brightness", "Contrast"
        };
        var dict = new Dictionary<string, object?>();
        foreach (var prop in intProps)
            dict[prop] = await _runner.GetOledDdcAsync(prop);

        // Gamma returns decimal string like "2.2"
        var gammaRes = await _runner.RunProcessAsync(ProcessRunner.DwcExe, new[] { "get", "Gamma" }, 4000);
        var gm = Regex.Match(gammaRes.StdOut, @"Monitor\s+\d+:\s*([0-9.]+)");
        dict["Gamma"] = gm.Success ? gm.Groups[1].Value : "2.2";
        return new { supported = true, registers = dict };
    }

    public async Task<object> SetExtendedOledCareRegisterAsync(string property, string value)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OledLogoDetection", "OledTaskbarDetection", "OledBoundaryDetection", "OledScreenMove", "OledWarningTimer",
            "OledPixelClean", "GameVisual", "Gamma", "Sharpness", "ShadowBoost", "Crosshair", "InputRange", "Brightness", "Contrast"
        };
        if (!allowed.Contains(property))
            return new { ok = false, message = $"Unsupported OLED/Picture register '{property}'." };
        if (property.Equals("Gamma", StringComparison.OrdinalIgnoreCase))
        {
            if (value is not ("1.8" or "2.0" or "2.2" or "2.4" or "2.6"))
                return new { ok = false, message = "Gamma must be 1.8, 2.0, 2.2, 2.4, or 2.6." };
            var res = await _runner.RunProcessAsync(ProcessRunner.DwcExe, new[] { "set", "Gamma", value }, 6000);
            return new { ok = res.Ok, message = res.Ok ? $"Monitor Gamma set to {value}." : res.Combined };
        }
        if (!int.TryParse(value, out int iv))
            return new { ok = false, message = "Register value must be an integer." };
        bool ok = await _runner.SetOledDdcAsync(property, iv);
        return new { ok, message = ok ? $"Monitor {property} set to {iv}." : $"Monitor rejected {property}={iv}." };
    }

    // ==================== #7 GLOBAL VRR, SCREEN SLEEP TIMEOUT & OLED BLACK WALLPAPER ====================
    internal static bool? VrrPreference(string? global)
    {
        if(string.IsNullOrEmpty(global))return null;
        var flags=global.Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(s=>s.StartsWith("VRROptimizeEnable=",StringComparison.OrdinalIgnoreCase))
            .Select(s=>s["VRROptimizeEnable=".Length..]).Distinct().ToList();
        return flags.Count==1 ? flags[0] switch {"1"=>true,"0"=>false,_=>(bool?)null} : null;
    }

    public async Task<object> GetVrrPowerWallpaperStatusAsync()
    {
        bool? vrrEnabled = null;
        try
        {
            using var rk = Registry.CurrentUser.OpenSubKey(DxPrefsPath);
            string global = rk?.GetValue("DirectXUserGlobalSettings") as string ?? "";
            vrrEnabled=VrrPreference(global);
        }
        catch { }

        int sleepMinutes = 0;
        try
        {
            var pc = await _runner.RunProcessAsync("powercfg.exe", new[] { "/query", "SCHEME_CURRENT", "SUB_VIDEO", "VIDEOIDLE" }, 4000);
            sleepMinutes = ParsePowercfgVideoIdleMinutes(pc.StdOut) ?? 0;
        }
        catch { }

        string curWp = "";
        string bgRgb = "0 0 0";
        try
        {
            using var desk = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            curWp = desk?.GetValue("WallPaper") as string ?? "";
            using var cols = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
            bgRgb = cols?.GetValue("Background") as string ?? "0 0 0";
        }
        catch { }

        bool isOledBlack = string.IsNullOrWhiteSpace(curWp) && bgRgb.Trim() == "0 0 0";
        bool hasSavedWp = File.Exists(PrevWallpaperFile) && !string.IsNullOrWhiteSpace(File.ReadAllText(PrevWallpaperFile));
        return new { vrrEnabled, sleepMinutes, currentWallpaper = curWp, isOledBlackWallpaper = isOledBlack, canRestoreWallpaper = hasSavedWp };
    }

    public object SetGlobalVrr(bool enabled)
    {
        try
        {
            using var rk = Registry.CurrentUser.CreateSubKey(DxPrefsPath);
            string cur = rk.GetValue("DirectXUserGlobalSettings") as string ?? "";
            string next = UpdateDirectXGlobalFlag(cur, "VRROptimizeEnable", enabled ? "1" : "0");
            rk.SetValue("DirectXUserGlobalSettings", next, RegistryValueKind.String);
            var value=VrrPreference(rk.GetValue("DirectXUserGlobalSettings") as string);
            return new { ok = value==enabled, vrrEnabled = value, message = value==enabled ?
                "Windows VRR preference verified. Check active VRR in the display's own menu." : "Windows did not confirm the VRR preference." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    public async Task<object> SetScreenSleepTimeoutAsync(int minutes)
    {
        int clamped = Math.Clamp(minutes, 0, 240);
        var res = await _runner.RunProcessAsync("powercfg.exe", new[] { "/change", "monitor-timeout-ac", clamped.ToString(CultureInfo.InvariantCulture) }, 5000);
        return new
        {
            ok = res.Ok,
            sleepMinutes = clamped,
            message = res.Ok
                ? (clamped == 0 ? "Screen auto-off timeout set to Never (AC)." : $"Screen auto-off timeout set to {clamped} min (AC).")
                : res.Combined
        };
    }

    public object SetOledBlackWallpaper(bool pureBlack)
    {
        try
        {
            using var desk = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop");
            using var cols = Registry.CurrentUser.CreateSubKey(@"Control Panel\Colors");
            if (pureBlack)
            {
                string curWp = desk.GetValue("WallPaper") as string ?? "";
                if (!string.IsNullOrWhiteSpace(curWp))
                {
                    Directory.CreateDirectory(ProcessRunner.GameToolsDir);
                    File.WriteAllText(PrevWallpaperFile, curWp, new UTF8Encoding(false));
                }
                cols.SetValue("Background", "0 0 0", RegistryValueKind.String);
                desk.SetValue("WallPaper", "", RegistryValueKind.String);
                SystemParametersInfoW(SPI_SETDESKWALLPAPER, 0, "", SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                return new { ok = true, isOledBlackWallpaper = true, message = "Applied pure #000000 OLED black wallpaper (previous wallpaper saved for 1-click restore)." };
            }
            if (!File.Exists(PrevWallpaperFile))
                return new { ok = false, message = "No saved previous wallpaper found." };
            string prev = File.ReadAllText(PrevWallpaperFile).Trim();
            if (!File.Exists(prev))
                return new { ok = false, message = $"Saved wallpaper file no longer exists: {prev}" };
            desk.SetValue("WallPaper", prev, RegistryValueKind.String);
            SystemParametersInfoW(SPI_SETDESKWALLPAPER, 0, prev, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            return new { ok = true, isOledBlackWallpaper = false, message = $"Restored previous wallpaper: {Path.GetFileName(prev)}" };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = ex.Message };
        }
    }

    // ==================== UNIFIED STATUS SNAPSHOT ====================
    public async Task<object> GetFullStatusAsync(bool includeDdc = true)
    {
        var monitors = GetMonitorsFullInfo();
        var nightLight = GetNightLightStatus();
        var gpuColor = QueryOrApplyAmdFullColor();
        var vrrPowerWp = await GetVrrPowerWallpaperStatusAsync();
        object oledCare = includeDdc ? await GetExtendedOledCareRegistersAsync() : new { supported = false, registers = new Dictionary<string, object?>() };
        return new
        {
            ok = true,
            monitors,
            nightLight,
            gpuColor,
            oledCare,
            powerAndVrr = vrrPowerWp
        };
    }
}
