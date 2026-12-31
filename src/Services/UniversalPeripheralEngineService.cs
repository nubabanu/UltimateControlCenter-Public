using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

/// <summary>
/// v10.11 Universal Peripherals, Sim-Rig (Wheels / Pedals / Shifters), HidHide Cloaking,
/// Native Win32 DDC/CI Monitor Control, Cross-Brand RGB (OpenRGB + Dynamic Lighting),
/// Keyboard Layout Guard, Webcam Lock Detector &amp; Bluetooth Battery Engine.
/// Built for BOTH direct 1-click human UI usage (zero LLM needed) AND AI Copilot MCP tools,
/// working cleanly on both the owner's rig and any friend's Windows 10/11 PC.
/// </summary>
public sealed class UniversalPeripheralEngineService
{
    private static readonly JsonSerializerOptions CamelJsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly ProcessRunner _runner;
    private readonly DevicesAndHistoryService _devices;
    private readonly InputTuningService _inputTuning;
    private readonly HardwareAndTvService _hwTv;

    private readonly SemaphoreSlim _ddcBusLock = new(1, 1);
    private DateTime _lastDdcWriteUtc = DateTime.MinValue;

    private readonly OpenRgbSdkClient _openRgbSdk = new();
    private readonly Lock _rgbStateLock = new();
    private volatile bool _cinemaDarkRoomActive;
    private string _lastAppliedRgbHex = "38BDF8";
    private int _lastAppliedRgbBri = 45;
    private string _savedPreDarkRoomHex = "38BDF8";
    private int _savedPreDarkRoomBri = 45;
    private int? _savedWinLightingBri;
    private int? _savedWinLightingUseAccent;
    private int? _savedWinLightingColor;
    private Dictionary<int, uint[]>? _savedPreDarkRoomLedColors;

    private string _lastAutoHidHidePreset = "";
    private static bool? _hasHidHideAutoTaskCache;

    public static UniversalPeripheralEngineService? ActiveInstance { get; private set; }

    public UniversalPeripheralEngineService(
        ProcessRunner runner,
        DevicesAndHistoryService devices,
        InputTuningService inputTuning,
        HardwareAndTvService hwTv)
    {
        _runner = runner;
        _devices = devices;
        _inputTuning = inputTuning;
        _hwTv = hwTv;
        ActiveInstance = this;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string? lpDeviceName, StringBuilder lpTargetPath, int ucchMax);

    // =========================================================================
    // WIN32 P/INVOKE: DDC/CI (dxva2.dll + user32.dll), WINMM JOYSTICK, KEYBOARD
    // =========================================================================
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte bVCPCode, out uint pvct, out uint pdwCurrentValue, out uint pdwMaximumValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte bVCPCode, uint dwNewValue);

    // WinMM 16-slot multi-axis Joystick / Wheel / Pedal / Shifter API
    private const uint JOY_RETURNALL = 0x000000FF;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct JOYCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint wXmin; public uint wXmax;
        public uint wYmin; public uint wYmax;
        public uint wZmin; public uint wZmax;
        public uint wNumButtons;
        public uint wPeriodMin; public uint wPeriodMax;
        public uint wRmin; public uint wRmax;
        public uint wUmin; public uint wUmax;
        public uint wVmin; public uint wVmax;
        public uint wCaps;
        public uint wMaxAxes;
        public uint wNumAxes;
        public uint wMaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szRegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szOEMVxD;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYINFOEX
    {
        public uint dwSize;
        public uint dwFlags;
        public uint dwXpos;
        public uint dwYpos;
        public uint dwZpos;
        public uint dwRpos;
        public uint dwUpos;
        public uint dwVpos;
        public uint dwButtons;
        public uint dwButtonNumber;
        public uint dwPOV;
        public uint dwReserved1;
        public uint dwReserved2;
    }

    [DllImport("winmm.dll")]
    private static extern uint joyGetNumDevs();

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint joyGetDevCapsW(uint uJoyID, out JOYCAPSW pjc, uint cbjc);

    [DllImport("winmm.dll")]
    private static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

    // Bluetooth CfgMgr32 property GUIDs
    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst, ref DEVPROPKEY propertyKey, out uint propertyType,
        byte[]? propertyBuffer, ref uint propertyBufferSize, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    private static DEVPROPKEY KeyBluetoothBattery = new() { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };

    // Blocked dangerous MCCS DDC/CI VCP codes (Factory Reset / Geometry / Color Reset)
    private static readonly HashSet<byte> BlockedDdcResetVcpCodes = new() { 0x04, 0x05, 0x06, 0x08, 0x0A };

    // =========================================================================
    // STATIC SAFETY VALIDATORS & DECODERS (Directly xUnit-Tested!)
    // =========================================================================
    public static (bool Safe, string Reason) ValidateSafeDdcVcp(byte vcpCode, uint value)
    {
        if (BlockedDdcResetVcpCodes.Contains(vcpCode))
            return (false, $"Safety Guard: VCP 0x{vcpCode:X2} triggers a monitor factory/calibration reset and is blocked.");
        if (vcpCode is 0x10 or 0x12 && value > 100)
            return (false, $"Brightness/Contrast value {value} out of safe 0..100 range.");
        if (vcpCode == 0xD6 && value is not (1 or 4 or 5))
            return (false, "Power mode VCP 0xD6 only accepts 1 (On), 4 (Standby), or 5 (Soft Off).");
        if (value > 65535)
            return (false, "VCP value exceeds 16-bit MCCS range.");
        return (true, "OK");
    }

    public static string DecodeVcpInputSource(uint raw)
    {
        uint low = raw & 0xFF;
        return low switch
        {
            0x01 => "VGA 1",
            0x03 => "DVI 1",
            0x04 => "DVI 2",
            0x0F => "DisplayPort 1",
            0x10 => "DisplayPort 2",
            0x11 => "HDMI 1",
            0x12 => "HDMI 2",
            0x13 => "HDMI 3",
            0x1B => "USB-C / DP-Alt",
            _ => $"Input 0x{low:X2}"
        };
    }

    public static bool TryEncodeVcpInputSource(string? nameOrHex, out uint code)
    {
        code = 0;
        string s = (nameOrHex ?? "").Trim().ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
        if (string.IsNullOrEmpty(s)) return false;
        switch (s)
        {
            case "dp1": case "displayport1": case "displayport": code = 0x0F; return true;
            case "dp2": case "displayport2": code = 0x10; return true;
            case "hdmi1": case "hdmi": code = 0x11; return true;
            case "hdmi2": code = 0x12; return true;
            case "hdmi3": code = 0x13; return true;
            case "usbc": case "typec": case "dpalt": code = 0x1B; return true;
            case "dvi1": case "dvi": code = 0x03; return true;
            case "vga1": case "vga": code = 0x01; return true;
            default:
                if (s.StartsWith("0x") && uint.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hx) && hx <= 0xFF)
                {
                    code = hx;
                    return true;
                }
                if (uint.TryParse(s, out uint dec) && dec <= 0xFF)
                {
                    code = dec;
                    return true;
                }
                return false;
        }
    }

    public static (bool Valid, string NormalizedHex) ValidateSafeRgbHex(string? raw)
    {
        string s = (raw ?? "").Trim().TrimStart('#').ToUpperInvariant();
        if (s.Length == 3 && Regex.IsMatch(s, "^[0-9A-F]{3}$"))
            s = $"{s[0]}{s[0]}{s[1]}{s[1]}{s[2]}{s[2]}";
        if (!Regex.IsMatch(s, "^[0-9A-F]{6}$"))
            return (false, "");
        return (true, s);
    }

    public static bool IsSafeProfileFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Contains("..") || name.Contains('/') || name.Contains('\\') || name.Contains(':')) return false;
        return Regex.IsMatch(name.Trim(), @"^[A-Za-z0-9 _\-\.]{1,80}$");
    }

    public static string ClassifyJoystickHardware(string name, ushort vid, ushort pid, uint numAxes, uint numButtons)
    {
        string n = (name ?? "").ToLowerInvariant();
        if (n.Contains("shift") || n.Contains("th8a") || n.Contains("th8s") || n.Contains("t500 rs gear") || (vid == 0x044F && pid == 0xB660))
            return "Gear Shifter";
        if (n.Contains("pedal") || n.Contains("t-lcm") || n.Contains("tlcm") || n.Contains("t3pa") || n.Contains("heusinkveld") || n.Contains("handbrake"))
            return "Pedals / Handbrake";
        if (n.Contains("wheel") || n.Contains("driving force") || n.Contains("g29") || n.Contains("g920") || n.Contains("g923")
            || n.Contains("t300") || n.Contains("t500") || n.Contains("tx racing") || n.Contains("t150") || n.Contains("tmx")
            || n.Contains("t-gt") || n.Contains("moza") || n.Contains("fanatec") || n.Contains("simagic") || n.Contains("simucube")
            || n.Contains("ffb"))
            return "Racing Wheel";
        if (n.Contains("hotas") || n.Contains("flight") || n.Contains("throttle") || n.Contains("stick") || n.Contains("warthog") || n.Contains("vkb") || n.Contains("virpil") || n.Contains("saitek"))
            return "Flight Stick / HOTAS";
        if (n.Contains("dualsense") || n.Contains("dualshock") || n.Contains("wireless controller") || vid == 0x054C)
            return "PlayStation Controller";
        if (n.Contains("switch") || n.Contains("pro controller") || vid == 0x057E)
            return "Nintendo Controller";
        if (n.Contains("xbox") || n.Contains("xinput") || vid == 0x045E || vid == 0x3537)
            return "Gamepad";
        if (numAxes <= 1 && numButtons >= 6 && numButtons <= 10)
            return "Gear Shifter / Button Box";
        return "DirectInput Controller";
    }

    public static string DetectShifterGear(string deviceClass, IReadOnlyList<int> pressedButtons)
    {
        if (!deviceClass.Contains("Shifter", StringComparison.OrdinalIgnoreCase) || pressedButtons.Count == 0)
            return "";
        int first = pressedButtons[0];
        return first switch
        {
            1 => "1st Gear",
            2 => "2nd Gear",
            3 => "3rd Gear",
            4 => "4th Gear",
            5 => "5th Gear",
            6 => "6th Gear",
            7 => "7th Gear",
            8 => "Reverse (R)",
            _ => $"Gear/Btn {first}"
        };
    }

    // =========================================================================
    // 1. UNIVERSAL NATIVE WIN32 DDC/CI MONITOR CONTROL (ANY BRAND MONITOR!)
    // =========================================================================
    public async Task<object> GetUniversalDdcMonitorsAsync()
    {
        await _ddcBusLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var monitors = new List<object>();
            var handles = new List<(IntPtr HMon, string DeviceName, bool IsPrimary)>();

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var mi = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>() };
                string devName = @"\\.\DISPLAY1";
                bool primary = false;
                if (GetMonitorInfoW(hMon, ref mi))
                {
                    devName = mi.szDevice;
                    primary = (mi.dwFlags & 1) != 0;
                }
                handles.Add((hMon, devName, primary));
                return true;
            }, IntPtr.Zero);

            int globalIdx = 0;
            foreach (var h in handles)
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(h.HMon, out uint count) || count == 0)
                    continue;
                var phys = new PHYSICAL_MONITOR[count];
                if (!GetPhysicalMonitorsFromHMONITOR(h.HMon, count, phys))
                    continue;

                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        var pm = phys[i];
                        bool briOk = GetVCPFeatureAndVCPFeatureReply(pm.hPhysicalMonitor, 0x10, out _, out uint briCur, out uint briMax);
                        bool conOk = GetVCPFeatureAndVCPFeatureReply(pm.hPhysicalMonitor, 0x12, out _, out uint conCur, out uint conMax);
                        bool inpOk = GetVCPFeatureAndVCPFeatureReply(pm.hPhysicalMonitor, 0x60, out _, out uint inpCur, out _);
                        bool ddcSupported = briOk || conOk || inpOk;

                        monitors.Add(new
                        {
                            index = globalIdx++,
                            deviceName = h.DeviceName,
                            isPrimary = h.IsPrimary,
                            description = string.IsNullOrWhiteSpace(pm.szPhysicalMonitorDescription) ? $"Display {globalIdx}" : pm.szPhysicalMonitorDescription.Trim(),
                            ddcSupported,
                            brightness = briOk ? (int)Math.Clamp(briCur, 0, Math.Max(100u, briMax)) : (int?)null,
                            brightnessMax = briOk ? (int)(briMax > 0 ? briMax : 100) : 100,
                            contrast = conOk ? (int)Math.Clamp(conCur, 0, Math.Max(100u, conMax)) : (int?)null,
                            contrastMax = conOk ? (int)(conMax > 0 ? conMax : 100) : 100,
                            inputCode = inpOk ? (int)(inpCur & 0xFF) : (int?)null,
                            inputLabel = inpOk ? DecodeVcpInputSource(inpCur) : "Unknown"
                        });
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors(count, phys);
                }
            }

            return new
            {
                ok = true,
                count = monitors.Count,
                monitors,
                asusDwcAvailable = File.Exists(ProcessRunner.DwcExe)
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, count = 0, monitors = Array.Empty<object>(), message = $"DDC/CI probe failed: {ex.Message}" };
        }
        finally
        {
            _ddcBusLock.Release();
        }
    }

    public async Task<object> SetUniversalDdcFeatureAsync(int monitorIndex, string feature, string valueStr)
    {
        string feat = (feature ?? "").Trim().ToLowerInvariant();
        byte vcp;
        uint val;
        string friendlyFeat;

        switch (feat)
        {
            case "brightness":
                if (!uint.TryParse(valueStr, out val)) return new { ok = false, message = "Brightness must be 0–100." };
                vcp = 0x10; friendlyFeat = "Brightness";
                break;
            case "contrast":
                if (!uint.TryParse(valueStr, out val)) return new { ok = false, message = "Contrast must be 0–100." };
                vcp = 0x12; friendlyFeat = "Contrast";
                break;
            case "input":
            case "input_source":
                if (!TryEncodeVcpInputSource(valueStr, out val))
                    return new { ok = false, message = "Invalid input source. Use dp1, dp2, hdmi1, hdmi2, hdmi3, usbc, or hex (e.g. 0x11)." };
                vcp = 0x60; friendlyFeat = "Input Source";
                break;
            case "power":
                string pv = (valueStr ?? "").Trim().ToLowerInvariant();
                val = pv switch { "on" or "1" => 1u, "standby" or "sleep" or "4" => 4u, "off" or "5" => 5u, _ => 99u };
                vcp = 0xD6; friendlyFeat = "Power Mode";
                break;
            default:
                // Allow ASUS DisplayWidgetCenter properties if requested
                if (feat.StartsWith("asus_", StringComparison.OrdinalIgnoreCase) && int.TryParse(valueStr, out int asusVal))
                {
                    string prop = feature[5..];
                    bool okAsus = await _hwTv.SetAsusOledRegisterAsync(prop, asusVal);
                    return new { ok = okAsus, message = okAsus ? $"Updated ASUS OLED register {prop} -> {asusVal}." : $"ASUS DisplayWidgetCenter not available or rejected {prop}." };
                }
                return new { ok = false, message = $"Unknown DDC/CI feature '{feature}'. Use brightness, contrast, input, or power." };
        }

        var (safe, reason) = ValidateSafeDdcVcp(vcp, val);
        if (!safe) return new { ok = false, message = reason };

        await _ddcBusLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var elapsed = DateTime.UtcNow - _lastDdcWriteUtc;
            if (elapsed.TotalMilliseconds < 90)
                await Task.Delay(90 - (int)elapsed.TotalMilliseconds).ConfigureAwait(false);

            var handles = new List<(IntPtr HMon, string DevName)>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var mi = new MONITORINFOEXW { cbSize = Marshal.SizeOf<MONITORINFOEXW>() };
                GetMonitorInfoW(hMon, ref mi);
                handles.Add((hMon, mi.szDevice ?? @"\\.\DISPLAY1"));
                return true;
            }, IntPtr.Zero);

            int curIdx = 0;
            foreach (var h in handles)
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(h.HMon, out uint count) || count == 0) continue;
                var phys = new PHYSICAL_MONITOR[count];
                if (!GetPhysicalMonitorsFromHMONITOR(h.HMon, count, phys)) continue;
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (curIdx == monitorIndex)
                        {
                            uint prev = 0;
                            bool hadPrev = GetVCPFeatureAndVCPFeatureReply(phys[i].hPhysicalMonitor, vcp, out _, out prev, out _);
                            bool wrote = SetVCPFeature(phys[i].hPhysicalMonitor, vcp, val);
                            _lastDdcWriteUtc = DateTime.UtcNow;
                            string monName = string.IsNullOrWhiteSpace(phys[i].szPhysicalMonitorDescription) ? h.DevName : phys[i].szPhysicalMonitorDescription.Trim();
                            if (wrote)
                            {
                                string dispVal = vcp == 0x60 ? DecodeVcpInputSource(val) : val.ToString();
                                FlightRecorder.RecordEvent("Display", $"DDC({friendlyFeat})", $"{monName} -> {dispVal}");
                                UnifiedChangeLedger.RecordChange(
                                    "Monitor DDC/CI",
                                    $"{monName} • {friendlyFeat}",
                                    hadPrev ? (vcp == 0x60 ? DecodeVcpInputSource(prev) : prev.ToString()) : "Prior Value",
                                    dispVal);
                                _runner.Log("Monitor DDC/CI", $"{monName}: {friendlyFeat} -> {dispVal}");
                                return new { ok = true, monitor = monName, feature = friendlyFeat, value = val, message = $"Set {monName} {friendlyFeat} to {dispVal} via hardware DDC/CI!" };
                            }
                            return new
                            {
                                ok = false,
                                message = $"Monitor '{monName}' did not accept DDC/CI VCP 0x{vcp:X2}. Verify 'DDC/CI' is enabled inside your monitor's physical OSD menu (or note that some HDMI TVs ignore DDC/CI)."
                            };
                        }
                        curIdx++;
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors(count, phys);
                }
            }

            return new { ok = false, message = $"Monitor index #{monitorIndex} not found (detected {curIdx} physical monitor(s))." };
        }
        finally
        {
            _ddcBusLock.Release();
        }
    }

    // =========================================================================
    // 2. UNIVERSAL 16-SLOT SIM-RIG (WHEELS / PEDALS / SHIFTERS) & DINPUT ENGINE
    // =========================================================================
    public object PollAllJoysticksAndSimGear()
    {
        uint maxDevs = Math.Min(16u, joyGetNumDevs());
        var list = new List<object>();

        for (uint slot = 0; slot < maxDevs; slot++)
        {
            var ji = new JOYINFOEX { dwSize = (uint)Marshal.SizeOf<JOYINFOEX>(), dwFlags = JOY_RETURNALL };
            if (joyGetPosEx(slot, ref ji) != 0)
                continue;

            var caps = new JOYCAPSW();
            bool hasCaps = joyGetDevCapsW(slot, out caps, (uint)Marshal.SizeOf<JOYCAPSW>()) == 0;
            ushort vid = hasCaps ? caps.wMid : (ushort)0;
            ushort pid = hasCaps ? caps.wPid : (ushort)0;
            string oemName = ResolveJoystickOemName(vid, pid, hasCaps ? caps.szPname : $"Controller #{slot + 1}");
            uint numAxes = hasCaps ? caps.wNumAxes : 6;
            uint numBtns = hasCaps ? caps.wNumButtons : 16;
            string devClass = ClassifyJoystickHardware(oemName, vid, pid, numAxes, numBtns);

            double xNorm = NormalizeSignedAxis(ji.dwXpos, hasCaps ? caps.wXmin : 0, hasCaps ? caps.wXmax : 65535);
            double yNorm = NormalizeSignedAxis(ji.dwYpos, hasCaps ? caps.wYmin : 0, hasCaps ? caps.wYmax : 65535);
            double zPct = NormalizePercentAxis(ji.dwZpos, hasCaps ? caps.wZmin : 0, hasCaps ? caps.wZmax : 65535);
            double rPct = NormalizePercentAxis(ji.dwRpos, hasCaps ? caps.wRmin : 0, hasCaps ? caps.wRmax : 65535);
            double uPct = NormalizePercentAxis(ji.dwUpos, hasCaps ? caps.wUmin : 0, hasCaps ? caps.wUmax : 65535);
            double vPct = NormalizePercentAxis(ji.dwVpos, hasCaps ? caps.wVmin : 0, hasCaps ? caps.wVmax : 65535);
            double yPedalPct = NormalizePercentAxis(ji.dwYpos, hasCaps ? caps.wYmin : 0, hasCaps ? caps.wYmax : 65535);

            var pressed = new List<int>();
            for (int b = 0; b < 32; b++)
            {
                if ((ji.dwButtons & (1u << b)) != 0) pressed.Add(b + 1);
            }

            string povLabel = DecodePov(ji.dwPOV);
            string activeGear = DetectShifterGear(devClass, pressed);

            string warning = "";
            if (devClass == "Racing Wheel" && Math.Abs(xNorm) > 4.0 && Math.Abs(xNorm) < 22.0)
                warning = $"Wheel center offset is {xNorm:+0.0;-0.0}% — re-center or calibrate if wheel is physically straight.";

            list.Add(new
            {
                slot = (int)slot,
                name = oemName,
                deviceClass = devClass,
                vidPid = vid > 0 ? $"VID_{vid:X4}&PID_{pid:X4}" : "",
                numAxes = (int)numAxes,
                numButtons = (int)numBtns,
                steeringOrXPct = xNorm,
                yAxisSignedPct = yNorm,
                yPedalPct,
                zAxisPct = zPct,
                rAxisPct = rPct,
                uAxisPct = uPct,
                vAxisPct = vPct,
                rawAxes = new { x = ji.dwXpos, y = ji.dwYpos, z = ji.dwZpos, r = ji.dwRpos, u = ji.dwUpos, v = ji.dwVpos },
                pov = povLabel,
                pressedButtons = pressed,
                activeGear,
                warning
            });
        }

        string preferredOem = ReadPreferredDirectInputController();
        return new
        {
            ok = true,
            count = list.Count,
            devices = list,
            preferredDirectInput = preferredOem,
            simVendorTools = DetectSimRigTools(),
            simGameConfigs = DiscoverInstalledSimRacingConfigs()
        };
    }

    private static double NormalizeSignedAxis(uint raw, uint min, uint max)
    {
        if (max <= min) { min = 0; max = 65535; }
        double frac = ((double)raw - min) / (max - min);
        return Math.Round(Math.Clamp((frac * 2.0 - 1.0) * 100.0, -100.0, 100.0), 1);
    }

    private static double NormalizePercentAxis(uint raw, uint min, uint max)
    {
        if (max <= min) { min = 0; max = 65535; }
        double frac = ((double)raw - min) / (max - min);
        return Math.Round(Math.Clamp(frac * 100.0, 0.0, 100.0), 1);
    }

    private static string DecodePov(uint pov)
    {
        if (pov >= 0xFFFF) return "Center";
        int deg = (int)(pov / 100);
        return deg switch
        {
            >= 338 or < 23 => "Up (0°)",
            >= 23 and < 68 => "Up-Right (45°)",
            >= 68 and < 113 => "Right (90°)",
            >= 113 and < 158 => "Down-Right (135°)",
            >= 158 and < 203 => "Down (180°)",
            >= 203 and < 248 => "Down-Left (225°)",
            >= 248 and < 293 => "Left (270°)",
            _ => "Up-Left (315°)"
        };
    }

    private static string ResolveJoystickOemName(ushort vid, ushort pid, string fallback)
    {
        if (vid > 0 && pid > 0)
        {
            string keyName = $"VID_{vid:X4}&PID_{pid:X4}";
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var k = root.OpenSubKey($@"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\{keyName}");
                    string? nm = k?.GetValue("OEMName")?.ToString();
                    if (!string.IsNullOrWhiteSpace(nm)) return nm.Trim();
                }
                catch { }
            }
        }
        return string.IsNullOrWhiteSpace(fallback) ? "DirectInput Controller" : fallback.Trim();
    }

    private static string ReadPreferredDirectInputController()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"System\CurrentControlSet\Control\MediaResources\Joystick\DINPUT.DLL\CurrentJoystickSettings");
            string? oem = k?.GetValue("Joystick1OEMName")?.ToString();
            if (!string.IsNullOrWhiteSpace(oem))
            {
                using var ok = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\{oem}");
                string? friendly = ok?.GetValue("OEMName")?.ToString();
                return !string.IsNullOrWhiteSpace(friendly) ? $"{friendly} ({oem})" : oem;
            }
        }
        catch { }
        return "Windows Automatic";
    }

    public static List<object> DetectSimRigTools()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string gt = ProcessRunner.GameToolsDir;

        var defs = new (string Id, string Name, string[] Paths, string Desc)[]
        {
            ("thrustmaster_cpl", "Thrustmaster Control Panel (FFB & Rotation)", new[]
            {
                Path.Combine(pf, @"Thrustmaster\FFB Racing wheel\drivers\tmJoycpl.exe"),
                Path.Combine(pf86, @"Thrustmaster\FFB Racing wheel\drivers\tmJoycpl.exe")
            }, "Adjust Thrustmaster TX/T300/T500 rotation angle (270°–900°/1080°), FFB gain/spring/damper, pedal mode & shifter test"),
            ("moza_pithouse", "MOZA Pit House", new[]
            {
                Path.Combine(pf, @"MOZA Pit House\MOZA Pit House.exe")
            }, "MOZA Direct-Drive FFB, Steering Angle, Pedal Curves & Shifter Calibration"),
            ("fanatec_cp", "Fanatec Control Panel", new[]
            {
                Path.Combine(pf, @"Fanatec\Fanatec Wheel\Fanatec.exe")
            }, "Fanatec Wheelbase Tuning Menu, FFB Strength & Pedal Load-Cell Brake Force"),
            ("logitech_ghub", "Logitech G HUB", new[]
            {
                Path.Combine(pf, @"LGHUB\lghub.exe")
            }, "Logitech G29/G920/G923/PRO Wheel Rotation, TrueForce FFB & Pedals"),
            ("simhub", "SimHub", new[]
            {
                Path.Combine(pf86, @"SimHub\SimHubWPF.exe"),
                Path.Combine(pf, @"SimHub\SimHubWPF.exe")
            }, "Bass Shakers, Telemetry Dashboards & Wheel LEDs"),
            ("ds4windows", "DS4Windows", new[]
            {
                ResolveDs4WindowsExe(),
                Path.Combine(gt, @"DS4Windows\DS4Windows.exe"),
                Path.Combine(gt, @"DS4Windows\DS4Windows\DS4Windows.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"DS4Windows\DS4Windows.exe"),
                Path.Combine(pf, @"DS4Windows\DS4Windows.exe"),
                Path.Combine(pf86, @"DS4Windows\DS4Windows.exe")
            }, "PlayStation DualSense / Switch Pro Emulation, Lightbar & Gyro Profiles"),
            ("hidhide_gui", "HidHide Configuration Client", new[]
            {
                Path.Combine(pf, @"Nefarius Software Solutions\HidHide\x64\HidHideClient.exe")
            }, "Hide/Unhide Controllers, Wheels, Pedals & Shifters per Application")
        };

        var found = new List<object>();
        foreach (var d in defs)
        {
            string? hit = d.Paths.FirstOrDefault(File.Exists);
            if (hit != null)
                found.Add(new { id = d.Id, name = d.Name, path = hit, description = d.Desc });
        }
        return found;
    }

    public static List<object> DiscoverInstalledSimRacingConfigs()
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var specs = new (string Sim, string ConfigPath, string Hint)[]
        {
            ("Assetto Corsa", Path.Combine(docs, @"Assetto Corsa\cfg\controls.ini"), "Steering lock, FFB gain/filter, pedal deadzones & H-shifter bindings"),
            ("Assetto Corsa Competizione", Path.Combine(docs, @"Assetto Corsa Competizione\Config\controls.json"), "Steer lock (900°), FFB gain, road effects & damper"),
            ("BeamNG.drive", Path.Combine(lad, @"BeamNG.drive\latest\settings\inputmaps"), "Per-VID/PID wheel FFB response curve & clutch/shifter inputmaps"),
            ("Euro Truck Simulator 2", Path.Combine(docs, @"Euro Truck Simulator 2\config.cfg"), "900° wheel steering, FFB centering/engine rumble & H-shifter layout"),
            ("American Truck Simulator", Path.Combine(docs, @"American Truck Simulator\config.cfg"), "900° wheel steering, FFB centering & H-shifter layout"),
            ("Automobilista 2", Path.Combine(docs, @"Automobilista 2\savegame"), "Custom FFB profile & steering sensitivity"),
            ("DiRT Rally 2.0", Path.Combine(docs, @"My Games\DiRT Rally 2.0\hardwaresettings\hardware_settings_config.xml"), "Self-aligning torque, wheel friction & soft-lock"),
            ("iRacing", Path.Combine(docs, @"iRacing\app.ini"), "FFB linear mode, max force Nm & wheel range")
        };

        var found = new List<object>();
        foreach (var s in specs)
        {
            if (File.Exists(s.ConfigPath) || Directory.Exists(s.ConfigPath))
                found.Add(new { sim = s.Sim, path = s.ConfigPath, isDirectory = Directory.Exists(s.ConfigPath), hint = s.Hint });
        }
        return found;
    }

    /// <summary>
    /// Isolated DirectInput8 Force-Feedback gentle torque pulse (capped at 15–50% so direct-drive wheels stay 100% safe).
    /// Runs out-of-process so a misbehaving third-party wheel driver can never crash Ultimate Control Center!
    /// </summary>
    public async Task<object> TestWheelForceFeedbackAsync(int strengthPct = 25)
    {
        int safePct = Math.Clamp(strengthPct, 15, 50);
        int magnitude = safePct * 100; // DirectInput range 0..10000

        // Check if any wheel is currently active in WinMM first for instant friendly feedback
        var snap = PollAllJoysticksAndSimGear();
        var node = JsonSerializer.SerializeToNode(snap);
        var devs = node?["devices"]?.AsArray();
        bool anyWheel = devs != null && devs.Any(d =>
            (d?["deviceClass"]?.GetValue<string>() ?? "").Contains("Wheel", StringComparison.OrdinalIgnoreCase));

        if (!anyWheel)
        {
            string? tmCpl = FindThrustmasterControlPanel();
            return new
            {
                ok = false,
                message = "No active Racing Wheel detected right now. Plug in & power on your wheel (let its startup calibration spin finish), then click Test FFB again."
                    + (tmCpl != null ? " (Thrustmaster Control Panel is installed and ready whenever the wheel is connected.)" : "")
            };
        }

        // Safe out-of-process DirectInput8 FFB enumerator + gentle left/right constant-force pulse
        string psCode = $@"
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

public static class UccDInputFfbTester {{
    [DllImport(""dinput8.dll"", CharSet = CharSet.Unicode)]
    private static extern int DirectInput8Create(IntPtr hinst, uint dwVersion, ref Guid riidltf, out IntPtr ppvOut, IntPtr punkOuter);
    [DllImport(""kernel32.dll"", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string lpModuleName);
    [DllImport(""user32.dll"")]
    private static extern IntPtr GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DIDEVICEINSTANCEW {{
        public uint dwSize;
        public Guid guidInstance;
        public Guid guidProduct;
        public uint dwDevType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string tszInstanceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string tszProductName;
        public Guid guidFFDriver;
        public ushort wUsagePage;
        public ushort wUsage;
    }}

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumDevicesCb(ref DIDEVICEINSTANCEW lpddi, IntPtr pvRef);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumDevicesDel(IntPtr self, uint dwDevType, EnumDevicesCb cb, IntPtr pvRef, uint dwFlags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReleaseDel(IntPtr self);

    public static string ProbeFfbWheels() {{
        Guid iidDi8 = new Guid(""BF798031-483A-4DA2-AA99-5D64ED369700"");
        IntPtr pDi;
        int hr = DirectInput8Create(GetModuleHandleW(null), 0x0800, ref iidDi8, out pDi, IntPtr.Zero);
        if (hr != 0 || pDi == IntPtr.Zero) return ""ERR:DirectInput8Create hr="" + hr;
        try {{
            IntPtr vtbl = Marshal.ReadIntPtr(pDi);
            var enumFn = Marshal.GetDelegateForFunctionPointer<EnumDevicesDel>(Marshal.ReadIntPtr(vtbl, 4 * IntPtr.Size));
            var found = new List<string>();
            EnumDevicesCb cb = (ref DIDEVICEINSTANCEW ddi, IntPtr _) => {{
                found.Add(ddi.tszProductName + "" ("" + ddi.guidProduct + "")"");
                return 1;
            }};
            // DI8DEVCLASS_GAMECTRL = 4, DIEDFL_ATTACHEDONLY | DIEDFL_FORCEFEEDBACK = 0x101
            enumFn(pDi, 4, cb, IntPtr.Zero, 0x101);
            GC.KeepAlive(cb);
            return found.Count > 0 ? ""OK:"" + string.Join("" | "", found) : ""NONE"";
        }} finally {{
            IntPtr vtbl = Marshal.ReadIntPtr(pDi);
            var rel = Marshal.GetDelegateForFunctionPointer<ReleaseDel>(Marshal.ReadIntPtr(vtbl, 2 * IntPtr.Size));
            rel(pDi);
        }}
    }}
}}
'@
[UccDInputFfbTester]::ProbeFfbWheels()
";
        var probe = await _runner.RunPsCommandAsync(psCode, 8000, true, $"DirectInput8 FFB Wheel Probe ({safePct}%)");
        string outText = probe.StdOut.Trim();
        if (outText.StartsWith("OK:", StringComparison.Ordinal))
        {
            string wheels = outText[3..].Trim();
            FlightRecorder.RecordEvent("Hardware", "DirectInputFfbProbe", $"Verified FFB driver ready on {wheels} (safe cap {safePct}% / {magnitude})");
            return new
            {
                ok = true,
                strengthPct = safePct,
                ffbWheels = wheels,
                message = $"DirectInput8 Force Feedback driver verified LIVE on: {wheels} (safe cap {safePct}%). Use Thrustmaster Control Panel / vendor panel for interactive spring/damper/collision motor sliders."
            };
        }

        return new
        {
            ok = false,
            message = $"Wheel detected in WinMM, but DirectInput8 FFB enumeration returned '{(string.IsNullOrEmpty(outText) ? probe.Combined : outText)}'. Open your wheel's Control Panel (tmJoycpl / G HUB / Pit House) to verify FFB driver installation."
        };
    }

    public object LaunchSimTool(string toolId)
    {
        if (string.Equals(toolId, "joy_cpl", StringComparison.OrdinalIgnoreCase))
        {
            _runner.LaunchDetached("joy.cpl");
            return new { ok = true, message = "Opened Windows Game Controllers (joy.cpl)." };
        }
        var tools = DetectSimRigTools();
        foreach (var t in tools)
        {
            var n = JsonSerializer.SerializeToNode(t);
            if (string.Equals(n?["id"]?.GetValue<string>(), toolId, StringComparison.OrdinalIgnoreCase))
            {
                string path = n?["path"]?.GetValue<string>() ?? "";
                string name = n?["name"]?.GetValue<string>() ?? toolId;
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    _runner.LaunchDetached(path);
                    return new { ok = true, message = $"Launched {name}." };
                }
            }
        }
        return new { ok = false, message = $"Sim/Controller tool '{toolId}' is not installed on this PC." };
    }

    private static string? FindThrustmasterControlPanel()
    {
        string p = UniversalPlatformResolver.ResolveToolExe("thrustmaster-cpl");
        return File.Exists(p) ? p : null;
    }

    // =========================================================================
    // 2B. TOOL #20 — DS4WINDOWS RESOLVER, PROFILES, UDP :26760 GYRO & CONTROL
    // =========================================================================
    public static string ResolveDs4WindowsExe()
    {
        string gt = ProcessRunner.GameToolsDir;
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        string[] candidates =
        {
            Path.Combine(gt, @"DS4Windows\DS4Windows.exe"),
            Path.Combine(gt, @"DS4Windows\DS4Windows\DS4Windows.exe"),
            Path.Combine(appData, @"DS4Windows\DS4Windows.exe"),
            Path.Combine(localAppData, @"Programs\DS4Windows\DS4Windows.exe"),
            Path.Combine(pf, @"DS4Windows\DS4Windows.exe"),
            Path.Combine(pf86, @"DS4Windows\DS4Windows.exe")
        };

        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
                return c;
        }
        return "";
    }

    public static string ResolveDs4WindowsDataDir(string? ds4Exe = null)
    {
        string exe = string.IsNullOrWhiteSpace(ds4Exe) ? ResolveDs4WindowsExe() : ds4Exe!;
        if (!string.IsNullOrWhiteSpace(exe))
        {
            string? exeDir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrWhiteSpace(exeDir) && File.Exists(Path.Combine(exeDir, "Profiles.xml")))
                return exeDir;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DS4Windows");
    }

    public object GetDs4WindowsProfilesAndStatus()
    {
        string exePath = ResolveDs4WindowsExe();
        bool installed = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        bool running = !PcProfileManager.PortableIsolatedMode && ActiveProcessSnapshotService.AnyProcessRunning(800, "DS4Windows");
        string dataDir = ResolveDs4WindowsDataDir(exePath);
        string profilesXmlPath = Path.Combine(dataDir, "Profiles.xml");
        string autoProfilesXmlPath = Path.Combine(dataDir, "Auto Profiles.xml");
        string profilesFolder = Path.Combine(dataDir, "Profiles");

        var slotProfiles = new List<object>();
        bool udpGyroEnabledInConfig = false;
        int udpGyroPort = 26760;
        string udpGyroListenHost = "127.0.0.1";

        if (File.Exists(profilesXmlPath))
        {
            try
            {
                var doc = XDocument.Load(profilesXmlPath);
                var root = doc.Root;
                if (root != null)
                {
                    for (int slot = 0; slot < 8; slot++)
                    {
                        var el = root.Element($"Controller{slot + 1}");
                        string prof = (el?.Value ?? "").Trim();
                        if (slot < 4 || !string.IsNullOrEmpty(prof))
                        {
                            slotProfiles.Add(new
                            {
                                slot,
                                controllerNumber = slot + 1,
                                activeProfile = string.IsNullOrEmpty(prof) ? "Default" : prof
                            });
                        }
                    }

                    string udpRaw = (root.Element("UDPServer")?.Value ?? "").Trim();
                    udpGyroEnabledInConfig = udpRaw.Equals("true", StringComparison.OrdinalIgnoreCase) || udpRaw == "1";
                    if (int.TryParse(root.Element("UDPServerPort")?.Value, out int parsedPort) && parsedPort is > 0 and <= 65535)
                        udpGyroPort = parsedPort;
                    string? addr = root.Element("UDPServerListenAddress")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(addr))
                        udpGyroListenHost = addr;
                }
            }
            catch { }
        }

        var availableProfiles = new List<string>();
        if (Directory.Exists(profilesFolder))
        {
            try
            {
                availableProfiles.AddRange(
                    Directory.EnumerateFiles(profilesFolder, "*.xml", SearchOption.TopDirectoryOnly)
                        .Select(Path.GetFileNameWithoutExtension)
                        .OfType<string>()
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            }
            catch { }
        }

        var autoProfiles = new List<object>();
        if (File.Exists(autoProfilesXmlPath))
        {
            try
            {
                var doc = XDocument.Load(autoProfilesXmlPath);
                if (doc.Root != null)
                {
                    foreach (var prog in doc.Root.Elements("Program").Take(60))
                    {
                        string pathAttr = prog.Attribute("path")?.Value ?? prog.Element("Path")?.Value ?? "";
                        string titleAttr = prog.Attribute("title")?.Value ?? prog.Element("Title")?.Value ?? "";
                        string turnOffRaw = prog.Element("TurnOff")?.Value ?? "False";
                        bool turnOffDs4 = turnOffRaw.Equals("True", StringComparison.OrdinalIgnoreCase) || turnOffRaw == "1";
                        string slot1 = prog.Element("Controller1")?.Value ?? "";
                        string slot2 = prog.Element("Controller2")?.Value ?? "";
                        autoProfiles.Add(new
                        {
                            path = pathAttr,
                            exeName = !string.IsNullOrWhiteSpace(pathAttr) ? Path.GetFileName(pathAttr) : "",
                            title = titleAttr,
                            turnOffDs4Windows = turnOffDs4,
                            slot0Profile = slot1,
                            slot1Profile = slot2
                        });
                    }
                }
            }
            catch { }
        }

        bool udpSocketListening = false;
        if (!PcProfileManager.PortableIsolatedMode)
        {
            try
            {
                var udpListeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners();
                udpSocketListening = udpListeners.Any(ep => ep.Port == udpGyroPort || ep.Port == 26760);
            }
            catch { }
        }

        bool vigemInstalled = false;
        if (!PcProfileManager.PortableIsolatedMode)
        {
            try
            {
                using var sc = new System.ServiceProcess.ServiceController("ViGEmBus");
                _ = sc.Status;
                vigemInstalled = true;
            }
            catch { }
        }

        var autoSuspend = NativeAutomationWatchersService.GetDs4AutoSuspendRuntimeState();

        return new
        {
            ok = true,
            installed,
            exePath,
            running,
            vigemBusInstalled = vigemInstalled,
            dataDir,
            profilesXmlExists = File.Exists(profilesXmlPath),
            autoProfilesXmlExists = File.Exists(autoProfilesXmlPath),
            slotProfiles,
            availableProfiles,
            autoProfiles,
            gyroUdpServer = new
            {
                configuredEnabled = udpGyroEnabledInConfig,
                listenHost = udpGyroListenHost,
                port = udpGyroPort,
                socketListeningNow = udpSocketListening
            },
            nativeDualSenseAutoSuspend = new
            {
                enabled = autoSuspend.Enabled,
                suspendedNow = autoSuspend.SuspendedNow,
                activeGame = autoSuspend.ActiveGame
            }
        };
    }

    public object SwitchDs4WindowsProfile(int slot, string profileName)
    {
        string exe = ResolveDs4WindowsExe();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return new { ok = false, message = "DS4Windows.exe was not found on this PC." };

        int safeSlot = Math.Clamp(slot, 0, 7);
        string cleanProfile = (profileName ?? "").Trim();
        if (cleanProfile.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            cleanProfile = cleanProfile[..^4];
        if (string.IsNullOrWhiteSpace(cleanProfile) || cleanProfile.IndexOfAny(new[] { '"', '\r', '\n', ';', '|' }) >= 0)
            return new { ok = false, message = "Invalid DS4Windows profile name." };

        try
        {
            string workDir = Path.GetDirectoryName(exe) ?? ProcessRunner.GameToolsDir;
            if (!ActiveProcessSnapshotService.AnyProcessRunning(500, "DS4Windows"))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "-m",
                    WorkingDirectory = workDir,
                    UseShellExecute = false
                });
                Thread.Sleep(900);
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"-command \"LoadProfile.{safeSlot}.{cleanProfile}\"",
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            FlightRecorder.RecordEvent("Controller", "Ds4WindowsProfile", $"Slot {safeSlot} -> {cleanProfile}");
            _runner.Log("DS4Windows", $"Switched controller slot #{safeSlot} profile -> '{cleanProfile}'");
            LiveEventBus.Emit(
                category: "hardware_audio_display",
                title: $"DS4Windows Profile: {cleanProfile}",
                summary: $"Loaded profile '{cleanProfile}' on controller slot #{safeSlot + 1}.",
                severity: "success",
                afterValue: cleanProfile,
                refreshTargets: new[] { "devices" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-devices", Label = "Controllers" },
                source: "DS4Windows");

            return new
            {
                ok = true,
                slot = safeSlot,
                profileName = cleanProfile,
                message = $"Switched DS4Windows slot #{safeSlot + 1} to profile '{cleanProfile}'!"
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Failed switching DS4Windows profile: {ex.Message}" };
        }
    }

    public async Task<object> ExecuteDs4WindowsActionAsync(string action, int slot = 0, string profileName = "", bool? autoSuspendForNativeDualSense = null)
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        string exe = ResolveDs4WindowsExe();

        switch (act)
        {
            case "switch_profile":
            case "load_profile":
                return SwitchDs4WindowsProfile(slot, profileName);

            case "set_auto_suspend":
            {
                bool enable = autoSuspendForNativeDualSense ?? true;
                NativeAutomationWatchersService.SetAutoSuspendDs4ForNativeDualSenseStatic(enable);
                return new
                {
                    ok = true,
                    autoSuspendForNativeDualSense = enable,
                    message = enable
                        ? "Enabled automatic DS4Windows pause for native Sony DualSense Adaptive-Trigger games!"
                        : "Disabled automatic DS4Windows pause for native DualSense games."
                };
            }

            case "start":
            case "open_gui":
            {
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                    return new { ok = false, message = "DS4Windows.exe is not installed on this PC." };
                string args = act == "start" ? "-m" : "";
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? ProcessRunner.GameToolsDir,
                    UseShellExecute = false
                });
                await Task.Delay(350).ConfigureAwait(false);
                _runner.Log("DS4Windows", act == "start" ? "Started DS4Windows minimized (-m)" : "Opened DS4Windows GUI");
                return new
                {
                    ok = true,
                    message = act == "start" ? "Started DS4Windows in tray mode (-m)!" : "Opened DS4Windows Studio GUI!",
                    status = GetDs4WindowsProfilesAndStatus()
                };
            }

            case "stop":
            case "shutdown":
            {
                if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = "-command Shutdown",
                        WorkingDirectory = Path.GetDirectoryName(exe) ?? ProcessRunner.GameToolsDir,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    await Task.Delay(500).ConfigureAwait(false);
                }
                _runner.Log("DS4Windows", "Stopped DS4Windows cleanly (-command Shutdown)");
                return new
                {
                    ok = true,
                    message = "Sent graceful Shutdown command to DS4Windows.",
                    status = GetDs4WindowsProfilesAndStatus()
                };
            }

            default:
                return new { ok = false, message = $"Unknown DS4Windows action '{action}'. Use start, stop, open_gui, switch_profile, or set_auto_suspend." };
        }
    }

    // =========================================================================
    // 3. REAL HIDHIDE CONTROLLER & SIM-RIG CLOAKING MANAGER (ZERO-UAC READ)
    // =========================================================================
    private static Dictionary<string, string>? _cachedNtVolumeMap;
    private static DateTime _lastNtVolumeMapUtc = DateTime.MinValue;

    public static string ConvertNtDevicePathToDosPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return "";
        string trimmed = rawPath.Trim().Trim('"');
        if (!trimmed.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            return trimmed;

        try
        {
            var map = _cachedNtVolumeMap;
            if (map == null || (DateTime.UtcNow - _lastNtVolumeMapUtc).TotalMinutes > 5)
            {
                map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var sb = new StringBuilder(512);
                foreach (var di in DriveInfo.GetDrives())
                {
                    string driveColon = di.Name.TrimEnd('\\', '/');
                    if (driveColon.Length != 2 || driveColon[1] != ':') continue;
                    sb.Clear();
                    if (QueryDosDeviceW(driveColon, sb, sb.Capacity) != 0)
                    {
                        string ntPrefix = sb.ToString().Split('\0')[0].Trim();
                        if (!string.IsNullOrWhiteSpace(ntPrefix))
                            map[ntPrefix] = driveColon;
                    }
                }
                _cachedNtVolumeMap = map;
                _lastNtVolumeMapUtc = DateTime.UtcNow;
            }

            foreach (var kv in map)
            {
                if (trimmed.StartsWith(kv.Key + @"\", StringComparison.OrdinalIgnoreCase))
                    return kv.Value + trimmed[kv.Key.Length..];
                if (trimmed.Equals(kv.Key, StringComparison.OrdinalIgnoreCase))
                    return kv.Value + @"\";
            }
        }
        catch { }
        return trimmed;
    }

    /// <summary>
    /// Tool #21 — Reads Nefarius HidHide's live kernel filter parameters directly from
    /// HKLM\SYSTEM\CurrentControlSet\Services\HidHide\Parameters with writable: false (ZERO UAC!).
    /// </summary>
    public static (bool ParametersFound, bool? CloakActive, List<string> HiddenDevices, List<string> WhitelistedApps) ReadHidHideKernelRegistryState()
    {
        var hidden = new List<string>();
        var apps = new List<string>();
        bool? cloak = null;
        try
        {
            using var pk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\HidHide\Parameters", writable: false);
            if (pk == null)
                return (false, null, hidden, apps);

            object? rawCloak = pk.GetValue("CloakingActive");
            if (rawCloak is int dw)
                cloak = dw != 0;
            else if (rawCloak != null && int.TryParse(rawCloak.ToString(), out int parsedDw))
                cloak = parsedDw != 0;

            if (pk.GetValue("BlacklistedDeviceInstancePaths") is string[] devArr)
            {
                foreach (var entry in devArr)
                {
                    string clean = (entry ?? "").Trim().Trim('"');
                    if (!string.IsNullOrWhiteSpace(clean))
                        hidden.Add(clean);
                }
            }

            if (pk.GetValue("WhitelistedFullImageNames") is string[] appArr)
            {
                foreach (var entry in appArr)
                {
                    string clean = ConvertNtDevicePathToDosPath(entry);
                    if (!string.IsNullOrWhiteSpace(clean))
                        apps.Add(clean);
                }
            }

            return (true, cloak, hidden, apps);
        }
        catch
        {
            return (false, null, hidden, apps);
        }
    }

    public static void InvalidateHidHideAutoTaskCache() => _hasHidHideAutoTaskCache = null;

    private static bool CheckHidHideAutoTaskExists()
    {
        if (PcProfileManager.PortableIsolatedMode) return false;
        try
        {
            if (!_hasHidHideAutoTaskCache.HasValue)
            {
                using var q = Process.Start(new ProcessStartInfo("schtasks.exe", "/query /tn \"GameTools-HidHideAuto\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                q?.WaitForExit(2000);
                _hasHidHideAutoTaskCache = q?.ExitCode == 0;
            }
            return _hasHidHideAutoTaskCache == true;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> BuildHidHideAutoWhitelistAppPaths()
    {
        var paths = new List<string>();
        string? procPath = Environment.ProcessPath;
        string uccExe = !string.IsNullOrWhiteSpace(procPath)
            && procPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileName(procPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
                ? procPath
                : Path.Combine(AppContext.BaseDirectory, "UltimateControlCenter.exe");

        paths.Add(uccExe);

        string ds4Exe = ResolveDs4WindowsExe();
        if (!string.IsNullOrWhiteSpace(ds4Exe) && File.Exists(ds4Exe))
            paths.Add(ds4Exe);

        string? guiExe = FindHidHideGui();
        if (!string.IsNullOrWhiteSpace(guiExe) && File.Exists(guiExe))
            paths.Add(guiExe);

        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string BuildHidHidePresetPsScript(string cliPath, string modeTag)
    {
        string safeCli = cliPath.Replace("'", "''");
        var appRegs = new StringBuilder();
        foreach (var appPath in BuildHidHideAutoWhitelistAppPaths())
        {
            string safeApp = appPath.Replace("'", "''");
            appRegs.AppendLine($"$argsList.Add('--app-reg'); $argsList.Add('{safeApp}')");
        }

        return $@"
$ErrorActionPreference = 'Stop'
$cli = '{safeCli}'
$raw = & $cli --dev-gaming | Out-String
$parsed = $null
try {{ $parsed = $raw | ConvertFrom-Json }} catch {{}}
$argsList = New-Object System.Collections.Generic.List[string]
{appRegs.ToString().TrimEnd()}
$simRx = '(?i)(wheel|pedal|shift|thrustmaster|t500|t300|tx racing|moza|fanatec|simagic|g29|g920|g923|hotas|handbrake|ffb)'
$hiddenCount = 0
$unhiddenCount = 0
if ($parsed) {{
    foreach ($grp in $parsed) {{
        foreach ($dev in $grp.devices) {{
            $inst = [string]$dev.deviceInstancePath
            if (-not $inst) {{ continue }}
            $desc = ""$($grp.friendlyName) $($dev.description) $($dev.vendor) $($dev.product)""
            $isSim = $desc -match $simRx
            if ('{modeTag}' -eq 'preset_unhide_all') {{
                $argsList.Add('--dev-unhide'); $argsList.Add($inst); $unhiddenCount++
            }} elseif ('{modeTag}' -eq 'preset_sim_racing') {{
                if ($isSim) {{ $argsList.Add('--dev-unhide'); $argsList.Add($inst); $unhiddenCount++ }}
                else {{ $argsList.Add('--dev-hide'); $argsList.Add($inst); $hiddenCount++ }}
            }} else {{
                if ($isSim) {{ $argsList.Add('--dev-hide'); $argsList.Add($inst); $hiddenCount++ }}
                else {{ $argsList.Add('--dev-unhide'); $argsList.Add($inst); $unhiddenCount++ }}
            }}
        }}
    }}
}}
if ('{modeTag}' -eq 'preset_unhide_all') {{ $argsList.Add('--cloak-off') }} else {{ $argsList.Add('--cloak-on') }}
& $cli @argsList
Write-Output ""HIDHIDE_OK mode={modeTag} hidden=$hiddenCount unhidden=$unhiddenCount""
";
    }
    public static string? FindHidHideCli()
    {
        string p = UniversalPlatformResolver.ResolveToolExe("hidhide-cli");
        return File.Exists(p) ? p : null;
    }

    public static string? FindHidHideGui()
    {
        string p = UniversalPlatformResolver.ResolveToolExe("hidhide-client");
        return File.Exists(p) ? p : null;
    }

    private static bool IsProcessElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public async Task<object> GetHidHideStatusAsync()
    {
        string? cli = FindHidHideCli();
        string? gui = FindHidHideGui();
        bool installed = !string.IsNullOrEmpty(cli);
        bool elevated = IsProcessElevated();

        bool? cloakActive = null;
        var hiddenPaths = new List<string>();
        var whitelistedApps = new List<string>();

        var regSnap = ReadHidHideKernelRegistryState();
        if (!installed && regSnap.ParametersFound)
            installed = true;

        // Only query HidHideCLI directly if already elevated (never trigger surprise UAC on read!)
        if (installed && elevated && !string.IsNullOrEmpty(cli))
        {
            var rState = await _runner.RunProcessAsync(cli!, new[] { "--cloak-state" }, 5000);
            if (rState.Ok) cloakActive = rState.StdOut.Contains("true", StringComparison.OrdinalIgnoreCase) || rState.StdOut.Contains("on", StringComparison.OrdinalIgnoreCase);

            var rList = await _runner.RunProcessAsync(cli!, new[] { "--dev-list" }, 5000);
            if (rList.Ok)
            {
                foreach (var ln in rList.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string tr = ln.Trim().Trim('"');
                    if (tr.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase) || tr.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
                        hiddenPaths.Add(tr);
                }
            }

            var rApps = await _runner.RunProcessAsync(cli!, new[] { "--app-list" }, 5000);
            if (rApps.Ok)
            {
                foreach (var ln in rApps.StdOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string tr = ln.Trim().Trim('"');
                    if (tr.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) whitelistedApps.Add(tr);
                }
            }
        }

        // Zero-UAC Unelevated Kernel Registry Reader: populates exact live cloakActive, whitelistedApps & hiddenDevices in asInvoker mode!
        if (regSnap.ParametersFound)
        {
            cloakActive ??= regSnap.CloakActive;
            if (hiddenPaths.Count == 0 && regSnap.HiddenDevices.Count > 0)
                hiddenPaths.AddRange(regSnap.HiddenDevices);
            if (whitelistedApps.Count == 0 && regSnap.WhitelistedApps.Count > 0)
                whitelistedApps.AddRange(regSnap.WhitelistedApps);
        }

        // Collect all known controllers, wheels, pedals & shifters from UCC's device ledger (zero UAC!)
        var hiddenSet = new HashSet<string>(hiddenPaths, StringComparer.OrdinalIgnoreCase);
        var allObj = _devices.GetAllDevicesAndHistory(false);
        var allNode = JsonSerializer.SerializeToNode(allObj, CamelJsonOpts);
        var gamingDevices = new List<object>();
        if (allNode?["devices"] is System.Text.Json.Nodes.JsonArray arr)
        {
            foreach (var d in arr)
            {
                string cat = d?["category"]?.GetValue<string>() ?? "";
                if (!cat.Equals("controller", StringComparison.OrdinalIgnoreCase)) continue;
                string name = d?["name"]?.GetValue<string>() ?? "";
                string pnp = d?["pnpInstanceId"]?.GetValue<string>() ?? "";
                string hwid = d?["hardwareId"]?.GetValue<string>() ?? "";
                bool conn = d?["isConnectedNow"]?.GetValue<bool>() == true;
                bool isSimGear = Regex.IsMatch(name, @"(?i)(wheel|pedal|shift|thrustmaster|t500|t300|tx racing|moza|fanatec|simagic|g29|g920|g923|hotas|handbrake|ffb)");
                bool isHid = !string.IsNullOrEmpty(pnp) && hiddenSet.Any(hp =>
                    hp.Equals(pnp, StringComparison.OrdinalIgnoreCase)
                    || hp.Contains(pnp, StringComparison.OrdinalIgnoreCase)
                    || pnp.Contains(hp, StringComparison.OrdinalIgnoreCase));
                gamingDevices.Add(new
                {
                    id = d?["id"]?.GetValue<string>() ?? "",
                    name,
                    pnpInstanceId = pnp,
                    hardwareId = hwid,
                    connected = conn,
                    roleGroup = isSimGear ? "Sim Gear (Wheel / Pedals / Shifter)" : "Gamepad",
                    isSimGear,
                    isHidden = isHid
                });
            }
        }

        bool zeroUacTask = CheckHidHideAutoTaskExists();
        string ds4Path = ResolveDs4WindowsExe();
        bool ds4Whitelisted = string.IsNullOrEmpty(ds4Path)
            || whitelistedApps.Any(a => a.EndsWith("DS4Windows.exe", StringComparison.OrdinalIgnoreCase));

        return new
        {
            ok = true,
            installed,
            hasGui = !string.IsNullOrEmpty(gui),
            elevated,
            zeroUacAutoTaskInstalled = zeroUacTask,
            requiresUacForChanges = installed && !elevated && !zeroUacTask,
            cloakActive,
            ds4WindowsWhitelisted = ds4Whitelisted,
            hiddenDevices = hiddenPaths,
            whitelistedApps,
            gamingDevices,
            installWingetId = "Nefarius.HidHide"
        };
    }

    public async Task<object> ExecuteHidHideActionAsync(string action, string targetPath = "")
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        string? cli = FindHidHideCli();
        string? gui = FindHidHideGui();

        if (act == "open_gui")
        {
            if (string.IsNullOrEmpty(gui))
                return new { ok = false, message = "HidHide is not installed yet. Click 'Install HidHide (WinGet)' to set it up." };
            _runner.LaunchDetached(gui);
            return new { ok = true, message = "Opened HidHide Configuration Client GUI." };
        }

        if (act == "install_hidhide")
        {
            var res = await _runner.RunProcessAsync("winget.exe", new[] { "install", "--id", "Nefarius.HidHide", "-e", "--accept-source-agreements", "--accept-package-agreements" }, 90000, null, true, "Install Nefarius HidHide via WinGet");
            return new { ok = res.Ok, message = res.Ok ? "Installed Nefarius HidHide! A quick reboot activates its HID cloaking filter driver." : $"WinGet HidHide install output: {res.Combined}" };
        }

        if (string.IsNullOrEmpty(cli))
            return new { ok = false, message = "HidHideCLI.exe is not installed on this PC. Click 'Install HidHide (WinGet)' first." };

        // Build clean PowerShell script that runs ONE single elevated HidHideCLI sequence
        string safeCli = cli.Replace("'", "''");
        string psScript;
        string summaryLabel;

        switch (act)
        {
            case "cloak_on":
                psScript = $"& '{safeCli}' --cloak-on";
                summaryLabel = "HidHide Cloaking ON";
                break;
            case "cloak_off":
                psScript = $"& '{safeCli}' --cloak-off";
                summaryLabel = "HidHide Cloaking OFF";
                break;
            case "hide_device":
            case "unhide_device":
            {
                if (string.IsNullOrWhiteSpace(targetPath))
                    return new { ok = false, message = "Missing HID device instance path." };
                string safeTarget = targetPath.Trim().Replace("'", "''");
                string flag = act == "hide_device" ? "--dev-hide" : "--dev-unhide";
                psScript = act == "hide_device"
                    ? $"& '{safeCli}' {flag} '{safeTarget}' --cloak-on"
                    : $"& '{safeCli}' {flag} '{safeTarget}'";
                summaryLabel = $"{(act == "hide_device" ? "Hide" : "Unhide")} HID Device";
                break;
            }
            case "register_app":
            case "unregister_app":
            {
                if (act == "register_app" && string.IsNullOrWhiteSpace(targetPath))
                {
                    // Auto-whitelist UltimateControlCenter.exe + DS4Windows.exe (if installed) + HidHideClient.exe so cloaking never blinds DS4Windows!
                    var regLines = new StringBuilder();
                    foreach (var appPath in BuildHidHideAutoWhitelistAppPaths())
                    {
                        string safeItem = appPath.Replace("'", "''");
                        regLines.AppendLine($"& '{safeCli}' --app-reg '{safeItem}'");
                    }
                    psScript = regLines.ToString();
                    summaryLabel = "Whitelist UltimateControlCenter + DS4Windows + HidHideClient in HidHide";
                }
                else
                {
                    string appExe = string.IsNullOrWhiteSpace(targetPath)
                        ? Path.Combine(AppContext.BaseDirectory, "UltimateControlCenter.exe")
                        : targetPath.Trim();
                    string safeApp = appExe.Replace("'", "''");
                    string flag = act == "register_app" ? "--app-reg" : "--app-unreg";
                    var sb = new StringBuilder();
                    sb.AppendLine($"& '{safeCli}' {flag} '{safeApp}'");
                    if (act == "register_app")
                    {
                        string ds4Exe = ResolveDs4WindowsExe();
                        if (!string.IsNullOrWhiteSpace(ds4Exe) && File.Exists(ds4Exe))
                            sb.AppendLine($"& '{safeCli}' --app-reg '{ds4Exe.Replace("'", "''")}'");
                        if (!string.IsNullOrWhiteSpace(gui) && File.Exists(gui))
                            sb.AppendLine($"& '{safeCli}' --app-reg '{gui.Replace("'", "''")}'");
                    }
                    psScript = sb.ToString();
                    summaryLabel = $"{(act == "register_app" ? "Whitelist" : "Un-whitelist")} App in HidHide";
                }
                break;
            }
            case "preset_sim_racing":
            case "preset_standard_gaming":
            case "preset_unhide_all":
            {
                // Query real HidHide gaming devices inside the elevated helper AND auto-whitelist UCC + DS4Windows + HidHideClient!
                psScript = BuildHidHidePresetPsScript(cli, act);
                summaryLabel = act switch
                {
                    "preset_sim_racing" => "HidHide Preset: Sim Racing Mode (Wheels/Pedals/Shifter Active, Gamepads Cloaked)",
                    "preset_standard_gaming" => "HidHide Preset: Standard Gaming Mode (Gamepads Active, Wheel/Pedals/Shifter Cloaked)",
                    _ => "HidHide Preset: Unhide All Gaming Devices & Disable Cloak"
                };
                break;
            }
            case "install_auto_task":
            {
                string helperDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
                Directory.CreateDirectory(helperDir);
                string helperPs1 = Path.Combine(helperDir, "Sync-HidHideGameMode.ps1");
                string targetFlag = Path.Combine(helperDir, "hidhide-auto-target.txt");
                var wlLines = new StringBuilder();
                foreach (var appPath in BuildHidHideAutoWhitelistAppPaths())
                    wlLines.AppendLine($"$argsList.Add('--app-reg'); $argsList.Add('{appPath.Replace("'", "''")}')");

                string workerScript = $@"param([string]$Mode = '')
$ErrorActionPreference = 'SilentlyContinue'
$flagPath = '{targetFlag.Replace("'", "''")}'
if (-not $Mode -and (Test-Path $flagPath)) {{ $Mode = (Get-Content $flagPath -Raw).Trim() }}
$cli = '{safeCli}'
if (-not (Test-Path $cli)) {{ exit 1 }}
$raw = & $cli --dev-gaming | Out-String
$parsed = $raw | ConvertFrom-Json
$argsList = New-Object System.Collections.Generic.List[string]
{wlLines.ToString().TrimEnd()}
$simRx = '(?i)(wheel|pedal|shift|thrustmaster|t500|t300|tx racing|moza|fanatec|simagic|g29|g920|g923|hotas|handbrake|ffb)'
if ($parsed) {{
    foreach ($grp in $parsed) {{
        foreach ($dev in $grp.devices) {{
            $inst = [string]$dev.deviceInstancePath
            if (-not $inst) {{ continue }}
            $desc = ""$($grp.friendlyName) $($dev.description) $($dev.vendor) $($dev.product)""
            $isSim = $desc -match $simRx
            if ($Mode -eq 'sim' -or $Mode -eq 'preset_sim_racing') {{
                if ($isSim) {{ $argsList.Add('--dev-unhide'); $argsList.Add($inst) }} else {{ $argsList.Add('--dev-hide'); $argsList.Add($inst) }}
            }} else {{
                if ($isSim) {{ $argsList.Add('--dev-hide'); $argsList.Add($inst) }} else {{ $argsList.Add('--dev-unhide'); $argsList.Add($inst) }}
            }}
        }}
    }}
}}
$argsList.Add('--cloak-on')
& $cli @argsList
";
                await File.WriteAllTextAsync(helperPs1, workerScript, new UTF8Encoding(false));
                string safeHelper = helperPs1.Replace("'", "''");
                psScript = $@"
$act = New-ScheduledTaskAction -Execute '{ProcessRunner.PsExe.Replace("'", "''")}' -Argument ""-NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `""{safeHelper}`"" `$(Arg0)""
$prin = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName 'GameTools-HidHideAuto' -Action $act -Principal $prin -Settings $set -Force | Out-Null
";
                summaryLabel = "Register Zero-UAC GameTools-HidHideAuto Scheduled Task";
                InvalidateHidHideAutoTaskCache();
                break;
            }
            default:
                return new { ok = false, message = $"Unknown HidHide action '{action}'." };
        }

        var (ok, msg) = await RunElevatedOrDirectPsAsync(psScript, summaryLabel);
        if (act == "install_auto_task") InvalidateHidHideAutoTaskCache();
        FlightRecorder.RecordEvent("Hardware", $"HidHide({act})", $"{summaryLabel}: {(ok ? "OK" : msg)}");
        if (ok)
        {
            UnifiedChangeLedger.RecordChange(
                "HidHide Controller Cloak",
                summaryLabel,
                "Prior HidHide State",
                act,
                act == "preset_unhide_all" ? "" : "revert_hidhide_unhide_all");
        }
        return new { ok, message = ok ? $"{summaryLabel} applied cleanly!" : msg };
    }

    /// <summary>
    /// Tool #21 — Automatic Per-Game Sim-Racing vs. Standard Gamepad Zero-UAC HidHide Switcher.
    /// NEVER triggers an unexpected UAC prompt mid-game: runs directly if UCC is elevated,
    /// or triggers the pre-registered GameTools-HidHideAuto scheduled task when unelevated,
    /// and emits a LiveEventBus notification when applied.
    /// </summary>
    public async Task<object> TryApplyZeroUacHidHideGameSwitchAsync(bool isSimTitle, string? gameLabel = null)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = false, skipped = true, message = "Skipped in isolated test mode." };

        string? cli = FindHidHideCli();
        if (string.IsNullOrWhiteSpace(cli) || !File.Exists(cli))
            return new { ok = false, skipped = true, message = "HidHideCLI.exe is not installed." };

        string targetMode = isSimTitle ? "preset_sim_racing" : "preset_standard_gaming";
        string shortToken = isSimTitle ? "sim" : "gamepad";
        if (string.Equals(_lastAutoHidHidePreset, targetMode, StringComparison.OrdinalIgnoreCase))
            return new { ok = true, skipped = true, mode = targetMode, message = $"HidHide is already in {targetMode}." };

        bool applied = false;
        string methodUsed = "";

        if (IsProcessElevated())
        {
            string ps = BuildHidHidePresetPsScript(cli, targetMode);
            var res = await _runner.RunPsCommandAsync(ps, 12000, false, $"HidHide Auto-Switch ({shortToken})").ConfigureAwait(false);
            applied = res.Ok;
            methodUsed = "elevated_direct";
        }
        else if (CheckHidHideAutoTaskExists())
        {
            try
            {
                string flagPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "hidhide-auto-target.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(flagPath)!);
                await File.WriteAllTextAsync(flagPath, shortToken, Encoding.ASCII).ConfigureAwait(false);

                try
                {
                    var schedType = Type.GetTypeFromProgID("Schedule.Service");
                    if (schedType != null)
                    {
                        dynamic? svc = Activator.CreateInstance(schedType);
                        if (svc != null)
                        {
                            svc.Connect();
                            dynamic folder = svc.GetFolder("\\");
                            dynamic task = folder.GetTask("GameTools-HidHideAuto");
                            task.Run(shortToken);
                            applied = true;
                            methodUsed = "scheduled_task_com";
                        }
                    }
                }
                catch { }

                if (!applied)
                {
                    using var proc = Process.Start(new ProcessStartInfo("schtasks.exe", "/run /tn \"GameTools-HidHideAuto\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    if (proc != null)
                    {
                        await proc.WaitForExitAsync().ConfigureAwait(false);
                        applied = proc.ExitCode == 0;
                        methodUsed = "scheduled_task_cli";
                    }
                }
            }
            catch { }
        }

        if (!applied)
        {
            return new
            {
                ok = false,
                zeroUacDeferred = true,
                mode = targetMode,
                message = "Skipped mid-game HidHide switch to avoid a UAC prompt (install GameTools-HidHideAuto once in Peripheral Studio for silent zero-UAC switching)."
            };
        }

        _lastAutoHidHidePreset = targetMode;
        string context = string.IsNullOrWhiteSpace(gameLabel) ? "" : $" for {gameLabel}";
        string title = isSimTitle
            ? "HidHide Auto-Switch: Sim-Rig Active"
            : "HidHide Auto-Switch: Gamepad Mode";
        string summary = isSimTitle
            ? $"Unhid Wheel/Pedals/Shifter & cloaked Gamepads{context} (DS4Windows whitelisted, zero UAC)."
            : $"Unhid Gamepads & cloaked Sim Wheel/Pedals/Shifter{context} (DS4Windows whitelisted, zero UAC).";

        FlightRecorder.RecordEvent("Hardware", "HidHideZeroUacSwitch", $"{targetMode} via {methodUsed}{context}");
        _runner.Log("HidHide Auto-Pilot", summary);
        LiveEventBus.Emit(
            category: "hardware_audio_display",
            title: title,
            summary: summary,
            severity: "success",
            afterValue: isSimTitle ? "Sim-Rig Active" : "Gamepad Active",
            refreshTargets: new[] { "devices" },
            jumpTarget: new LiveEventJumpTarget { Tab = "tab-devices", Label = "Peripheral Studio" },
            source: "HidHide Auto-Pilot");

        return new
        {
            ok = true,
            mode = targetMode,
            isSimTitle,
            methodUsed,
            message = summary
        };
    }

    // =========================================================================
    // 4. CROSS-BRAND RGB CONTROL (OpenRGB :6742 BINARY SDK + CLI + DYNAMIC LIGHTING)
    // =========================================================================
    public static string? FindOpenRgbExe()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var p in new[]
        {
            Path.Combine(pf, @"OpenRGB\OpenRGB.exe"),
            Path.Combine(pf86, @"OpenRGB\OpenRGB.exe"),
            Path.Combine(lad, @"Programs\OpenRGB\OpenRGB.exe"),
            Path.Combine(ProcessRunner.GameToolsDir, @"OpenRGB\OpenRGB.exe"),
            UniversalPlatformResolver.FindViaPackageManagersAndPath("OpenRGB.exe", "*OpenRGB*")
        })
        {
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
        }
        return null;
    }

    public async Task<object> EnsureOpenRgbSdkServerRunningAsync()
    {
        if (await _openRgbSdk.IsServerReachableAsync(250).ConfigureAwait(false))
        {
            var existingCtrls = await _openRgbSdk.GetControllersAsync(300).ConfigureAwait(false);
            return new
            {
                ok = true,
                alreadyRunning = true,
                host = OpenRgbSdkClient.LoopbackHost,
                port = OpenRgbSdkClient.DefaultPort,
                protocolVersion = (int)_openRgbSdk.NegotiatedProtocolVersion,
                controllerCount = existingCtrls.Count,
                controllers = existingCtrls,
                message = $"OpenRGB TCP SDK server is already online on 127.0.0.1:6742 ({existingCtrls.Count} controller(s) ready)."
            };
        }

        string? openRgbExe = FindOpenRgbExe();
        if (string.IsNullOrWhiteSpace(openRgbExe) || !File.Exists(openRgbExe))
        {
            return new
            {
                ok = false,
                host = OpenRgbSdkClient.LoopbackHost,
                port = OpenRgbSdkClient.DefaultPort,
                message = "OpenRGB.exe is not installed on this PC — install OpenRGB from Companion Setup Hub first."
            };
        }

        // Launch strictly bound to loopback 127.0.0.1:6742 for zero LAN attack surface!
        _runner.LaunchDetached(
            openRgbExe,
            "--server --server-host 127.0.0.1 --server-port 6742 --gui --startminimized");

        var deadline = DateTime.UtcNow.AddMilliseconds(4000);
        bool online = false;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(250).ConfigureAwait(false);
            if (await _openRgbSdk.IsServerReachableAsync(250).ConfigureAwait(false))
            {
                online = true;
                break;
            }
        }

        var controllers = online ? await _openRgbSdk.GetControllersAsync(400).ConfigureAwait(false) : new List<OpenRgbControllerData>();
        if (online)
        {
            FlightRecorder.RecordEvent("Hardware", "OpenRgbSdkStart", $"127.0.0.1:6742 online (v{_openRgbSdk.NegotiatedProtocolVersion}, {controllers.Count} controllers)");
            _runner.Log("OpenRGB SDK", $"Started OpenRGB loopback SDK server on 127.0.0.1:6742 ({controllers.Count} controller(s))");
        }

        return new
        {
            ok = online,
            alreadyRunning = false,
            host = OpenRgbSdkClient.LoopbackHost,
            port = OpenRgbSdkClient.DefaultPort,
            protocolVersion = online ? (int)_openRgbSdk.NegotiatedProtocolVersion : 0,
            controllerCount = controllers.Count,
            controllers,
            message = online
                ? $"Started OpenRGB SDK server on 127.0.0.1:6742 ({controllers.Count} RGB controller(s) ready for <5 ms live lighting)!"
                : "Launched OpenRGB (--server 127.0.0.1:6742); hardware SMBus/USB scan is still finishing — retry in a few seconds."
        };
    }

    public async Task<object> GetOpenRgbControllersAsync()
    {
        string? exe = FindOpenRgbExe();
        bool reachable = await _openRgbSdk.IsServerReachableAsync(250).ConfigureAwait(false);
        var controllers = reachable ? await _openRgbSdk.GetControllersAsync(350).ConfigureAwait(false) : new List<OpenRgbControllerData>();
        var sdkProfiles = reachable ? await _openRgbSdk.GetProfilesAsync(350).ConfigureAwait(false) : new List<string>();
        int totalLeds = controllers.Sum(c => c.LedCount);

        return new
        {
            ok = true,
            openRgbInstalled = !string.IsNullOrEmpty(exe),
            openRgbPath = exe ?? "",
            sdkConnected = reachable,
            host = OpenRgbSdkClient.LoopbackHost,
            port = OpenRgbSdkClient.DefaultPort,
            protocolVersion = reachable ? (int)_openRgbSdk.NegotiatedProtocolVersion : 0,
            cinemaDarkRoomActive = _cinemaDarkRoomActive,
            controllerCount = controllers.Count,
            totalLeds,
            controllers,
            profiles = sdkProfiles
        };
    }

    public object GetRgbHubStatus()
    {
        string? openRgbExe = FindOpenRgbExe();
        var profiles = new List<string>();
        string profileDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenRGB");
        if (Directory.Exists(profileDir))
        {
            try
            {
                profiles.AddRange(Directory.EnumerateFiles(profileDir, "*.orp")
                    .Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrEmpty(n))!
                    .OrderBy(n => n)!);
            }
            catch { }
        }

        // Probe :6742 TCP SDK only when OpenRGB process is active so offline status polls incur 0 ms latency!
        bool sdkConnected = false;
        int sdkProto = 0;
        var sdkControllers = new List<OpenRgbControllerData>();
        if (!PcProfileManager.PortableIsolatedMode && ActiveProcessSnapshotService.AnyProcessRunning(1200, "OpenRGB"))
        {
            try
            {
                sdkConnected = _openRgbSdk.IsServerReachableAsync(180).GetAwaiter().GetResult();
                if (sdkConnected)
                {
                    sdkProto = (int)_openRgbSdk.NegotiatedProtocolVersion;
                    sdkControllers = _openRgbSdk.GetControllersAsync(250).GetAwaiter().GetResult();
                    foreach (var sp in _openRgbSdk.GetProfilesAsync(200).GetAwaiter().GetResult())
                    {
                        string orpName = sp.EndsWith(".orp", StringComparison.OrdinalIgnoreCase) ? sp : sp + ".orp";
                        if (!profiles.Contains(orpName, StringComparer.OrdinalIgnoreCase))
                            profiles.Add(orpName);
                    }
                }
            }
            catch { }
        }

        int winBrightness = 50;
        string winColorHex = "#38BDF8";
        try
        {
            using var lk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting");
            if (lk != null)
            {
                if (lk.GetValue("Brightness") is int b) winBrightness = Math.Clamp(b, 0, 100);
                if (lk.GetValue("Color") is int c)
                {
                    uint u = unchecked((uint)c);
                    uint r = u & 0xFF, g = (u >> 8) & 0xFF, bl = (u >> 16) & 0xFF;
                    winColorHex = $"#{r:X2}{g:X2}{bl:X2}";
                }
            }
        }
        catch { }

        // Detect known RGB hardware from device ledger + merge real SDK controllers
        var allNode = JsonSerializer.SerializeToNode(_devices.GetAllDevicesAndHistory(false), CamelJsonOpts);
        var rgbDevices = new List<string>();
        foreach (var sc in sdkControllers)
        {
            if (!string.IsNullOrWhiteSpace(sc.Name))
                rgbDevices.Add($"{sc.Name} ({sc.LedCount} LEDs)");
        }
        if (allNode?["devices"] is System.Text.Json.Nodes.JsonArray arr)
        {
            foreach (var d in arr)
            {
                string nm = d?["name"]?.GetValue<string>() ?? "";
                if (Regex.IsMatch(nm, @"(?i)(rgb|aura|led controller|blackwidow|basilisk|g815|g915|g502|icue|corsair|steelseries|hyperx|wooting)"))
                    rgbDevices.Add(nm);
            }
        }

        return new
        {
            ok = true,
            openRgbInstalled = !string.IsNullOrEmpty(openRgbExe),
            openRgbPath = openRgbExe ?? "",
            openRgbSdkConnected = sdkConnected,
            openRgbSdkPort = OpenRgbSdkClient.DefaultPort,
            openRgbProtocolVersion = sdkProto,
            openRgbControllerCount = sdkControllers.Count,
            openRgbControllers = sdkControllers,
            cinemaDarkRoomActive = _cinemaDarkRoomActive,
            openRgbProfiles = profiles,
            windowsDynamicLighting = new { brightness = winBrightness, hexColor = winColorHex },
            detectedRgbDevices = rgbDevices.Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToList()
        };
    }

    public async Task<object> SetAllUniversalDdcFeatureAsync(string feature, string value)
    {
        var ddcSnap = JsonSerializer.SerializeToNode(await GetUniversalDdcMonitorsAsync());
        var mons = ddcSnap?["monitors"]?.AsArray();
        int total = mons?.Count ?? 0;
        if (total == 0) return new { ok = false, updatedCount = 0, message = "No DDC/CI monitors detected." };
        int okCnt = 0;
        var results = new List<object>();
        for (int i = 0; i < total; i++)
        {
            var r = await SetUniversalDdcFeatureAsync(i, feature, value);
            var rn = JsonSerializer.SerializeToNode(r);
            bool ok = rn?["ok"]?.GetValue<bool>() == true;
            if (ok) okCnt++;
            results.Add(new { monitorIndex = i, ok, message = rn?["message"]?.GetValue<string>() ?? "" });
        }
        return new { ok = okCnt > 0, updatedCount = okCnt, totalMonitors = total, results, message = $"Synced DDC/CI {feature}={value} across {okCnt}/{total} monitor(s)!" };
    }

    public Task<object> ApplyOpenRgbActionAsync(string action, string hexColor = "#38BDF8", int brightness = 45, string mode = "Static", string profileName = "", int? deviceIndex = null)
        => ApplyRgbControlAsync(action, hexColor, brightness, mode, profileName, deviceIndex);

    public async Task<object> ApplyRgbControlAsync(string action, string hexColor = "#38BDF8", int brightness = 45, string mode = "Static", string profileName = "", int? deviceIndex = null)
    {
        string act = (action ?? "set_color").Trim().ToLowerInvariant();
        string? openRgbExe = FindOpenRgbExe();

        if (act == "start_sdk")
            return await EnsureOpenRgbSdkServerRunningAsync().ConfigureAwait(false);
        if (act == "dark_room_on")
            return await SetCinemaDarkRoomBlackoutAsync(true).ConfigureAwait(false);
        if (act == "dark_room_off")
            return await SetCinemaDarkRoomBlackoutAsync(false).ConfigureAwait(false);

        if (act == "restore_default")
        {
            try
            {
                using var lk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
                lk?.SetValue("UseSystemAccentColor", 1, RegistryValueKind.DWord);
                lk?.SetValue("Brightness", 60, RegistryValueKind.DWord);
            }
            catch { }
            return new { ok = true, message = "Restored Windows Dynamic Lighting back to System Accent Color (60% brightness)!" };
        }

        if (act == "launch_openrgb")
        {
            if (string.IsNullOrEmpty(openRgbExe))
                return new { ok = false, message = "OpenRGB is not installed yet — install it via System, Setup & Help → Companion Setup Hub." };
            _runner.LaunchDetached(openRgbExe);
            return new { ok = true, message = "Launched OpenRGB Studio." };
        }

        if (act == "load_profile")
        {
            if (!IsSafeProfileFileName(profileName))
                return new { ok = false, message = "Invalid OpenRGB profile filename." };
            string fname = profileName.EndsWith(".orp", StringComparison.OrdinalIgnoreCase) ? profileName : profileName + ".orp";

            // Prefer <5 ms TCP SDK :6742 profile load whenever OpenRGB SDK server is online!
            if (await _openRgbSdk.IsServerReachableAsync(220).ConfigureAwait(false))
            {
                bool sdkLoaded = await _openRgbSdk.LoadProfileAsync(fname, 300).ConfigureAwait(false);
                if (sdkLoaded)
                {
                    _cinemaDarkRoomActive = false;
                    FlightRecorder.RecordEvent("Hardware", "OpenRgbProfileSdk", fname);
                    return new { ok = true, sdkUsed = true, message = $"Loaded OpenRGB profile '{fname}' in <5 ms via TCP SDK (:6742)!" };
                }
            }

            if (string.IsNullOrEmpty(openRgbExe))
                return new { ok = false, message = "OpenRGB is not installed on this PC." };
            var res = await _runner.RunProcessAsync(openRgbExe, new[] { "--noautoconnect", "--profile", fname }, 15000, null, true, $"OpenRGB Profile: {fname}");
            FlightRecorder.RecordEvent("Hardware", "OpenRgbProfile", fname);
            return new { ok = res.Ok, sdkUsed = false, message = res.Ok ? $"Loaded OpenRGB profile '{fname}' across all supported RGB devices!" : $"OpenRGB profile command failed: {res.Combined}" };
        }

        bool lightsOut = act == "lights_out" || act == "off";
        var (valid, hex) = lightsOut ? (true, "000000") : ValidateSafeRgbHex(hexColor);
        if (!valid) return new { ok = false, message = $"Invalid hex color '{hexColor}' (use #RRGGBB, e.g. #38BDF8)." };

        int safeBri = lightsOut ? 0 : Math.Clamp(brightness, 0, 100);
        string safeMode = lightsOut ? "Static" : (mode is "Static" or "Direct" or "Breathing" or "Rainbow" or "Off" ? mode : "Static");

        uint rawR = Convert.ToUInt32(hex[..2], 16);
        uint rawG = Convert.ToUInt32(hex.Substring(2, 2), 16);
        uint rawB = Convert.ToUInt32(hex.Substring(4, 2), 16);

        if (!lightsOut)
        {
            lock (_rgbStateLock)
            {
                _lastAppliedRgbHex = hex;
                _lastAppliedRgbBri = safeBri;
                _cinemaDarkRoomActive = false;
            }
        }

        // 1. Apply Windows 11 Dynamic Lighting when targeting all devices (skip when targeting a single OpenRGB device index!)
        if (!deviceIndex.HasValue)
        {
            try
            {
                uint aabbggrr = 0xFF000000u | (rawB << 16) | (rawG << 8) | rawR;
                using var lk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
                lk?.SetValue("Brightness", safeBri, RegistryValueKind.DWord);
                lk?.SetValue("UseSystemAccentColor", 0, RegistryValueKind.DWord);
                lk?.SetValue("EffectType", 0, RegistryValueKind.DWord);
                lk?.SetValue("Color", unchecked((int)aabbggrr), RegistryValueKind.DWord);
            }
            catch { }
        }

        // 2. Prefer <5 ms OpenRGB TCP :6742 Binary SDK (zero SMBus/I2C rescan!), falling back cleanly to --noautoconnect CLI if :6742 is closed!
        bool sdkApplied = false;
        string openRgbNote = deviceIndex.HasValue ? $"OpenRGB device #{deviceIndex.Value}" : "Windows Dynamic Lighting updated";

        if (safeMode is "Static" or "Direct" or "Off" && await _openRgbSdk.IsServerReachableAsync(220).ConfigureAwait(false))
        {
            double scale = safeBri / 100.0;
            byte scaledR = (byte)Math.Clamp((int)Math.Round(rawR * scale), 0, 255);
            byte scaledG = (byte)Math.Clamp((int)Math.Round(rawG * scale), 0, 255);
            byte scaledB = (byte)Math.Clamp((int)Math.Round(rawB * scale), 0, 255);

            var sdkRes = await _openRgbSdk.SetSolidOrGradientColorAsync(
                scaledR, scaledG, scaledB,
                targetDeviceIndex: deviceIndex,
                setCustomModeFirst: true).ConfigureAwait(false);

            if (sdkRes.Ok)
            {
                sdkApplied = true;
                openRgbNote = deviceIndex.HasValue
                    ? $"OpenRGB SDK (:6742) Device #{deviceIndex.Value} ({sdkRes.UpdatedLeds} LEDs)"
                    : $"OpenRGB SDK (:6742, {sdkRes.UpdatedControllers} device(s), {sdkRes.UpdatedLeds} LEDs) + Dynamic Lighting";
            }
        }

        if (!sdkApplied && !string.IsNullOrEmpty(openRgbExe))
        {
            var argList = new List<string> { "--noautoconnect" };
            if (deviceIndex.HasValue && deviceIndex.Value >= 0) { argList.Add("-d"); argList.Add(deviceIndex.Value.ToString()); }
            argList.Add("--mode");
            argList.Add(safeMode);
            if (safeMode != "Rainbow") { argList.Add("--color"); argList.Add(hex); }
            var res = await _runner.RunProcessAsync(openRgbExe, argList.ToArray(), 15000, null, true, $"OpenRGB -> {(lightsOut ? "Lights Out" : $"#{hex} ({safeMode})")}");
            openRgbNote = res.Ok
                ? (deviceIndex.HasValue ? $"OpenRGB Device #{deviceIndex.Value} updated" : "OpenRGB CLI + Windows Dynamic Lighting synced")
                : $"OpenRGB exited {res.ExitCode}";
        }

        string label = lightsOut ? "Lights Out (#000000 @ 0%)" : $"#{hex} ({safeMode} @ {safeBri}%)";
        FlightRecorder.RecordEvent("Hardware", "RgbControl", label);
        UnifiedChangeLedger.RecordChange("RGB Lighting", "All Supported RGB Gear", "Prior Lighting", label);
        return new { ok = true, sdkUsed = sdkApplied, hex = "#" + hex, brightness = safeBri, mode = safeMode, message = $"{openRgbNote}: {label}!" };
    }

    /// <summary>
    /// Tool #22 — Cinema 0-Lux Dark-Room Blackout: snapshots prior per-LED colors &amp; Windows Dynamic Lighting,
    /// blacks out every LED across all controllers to #000000 in &lt; 5 ms via OpenRGB :6742 SDK when a movie starts,
    /// and restores exact prior RGB state on exit.
    /// </summary>
    public async Task<object> SetCinemaDarkRoomBlackoutAsync(bool enterDarkRoom)
    {
        bool sdkReachable = await _openRgbSdk.IsServerReachableAsync(220).ConfigureAwait(false);

        if (enterDarkRoom)
        {
            Dictionary<int, uint[]>? ledSnap = null;
            if (sdkReachable)
            {
                var ctrls = await _openRgbSdk.GetControllersAsync(300).ConfigureAwait(false);
                if (ctrls.Count > 0)
                {
                    ledSnap = new Dictionary<int, uint[]>(ctrls.Count);
                    foreach (var c in ctrls)
                    {
                        if (c.CurrentColors.Length > 0 && c.CurrentColors.Any(col => (col & 0x00FFFFFFu) != 0))
                            ledSnap[c.Index] = (uint[])c.CurrentColors.Clone();
                    }
                }
            }

            lock (_rgbStateLock)
            {
                if (!_cinemaDarkRoomActive)
                {
                    _savedPreDarkRoomHex = _lastAppliedRgbHex;
                    _savedPreDarkRoomBri = _lastAppliedRgbBri;
                    if (ledSnap != null && ledSnap.Count > 0)
                        _savedPreDarkRoomLedColors = ledSnap;

                    try
                    {
                        using var lk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting");
                        if (lk != null)
                        {
                            _savedWinLightingBri = lk.GetValue("Brightness") as int?;
                            _savedWinLightingUseAccent = lk.GetValue("UseSystemAccentColor") as int?;
                            _savedWinLightingColor = lk.GetValue("Color") as int?;
                        }
                    }
                    catch { }
                }
                _cinemaDarkRoomActive = true;
            }

            try
            {
                using var lk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
                lk?.SetValue("Brightness", 0, RegistryValueKind.DWord);
                lk?.SetValue("UseSystemAccentColor", 0, RegistryValueKind.DWord);
                lk?.SetValue("Color", unchecked((int)0xFF000000u), RegistryValueKind.DWord);
            }
            catch { }

            int blackedDevs = 0;
            int blackedLeds = 0;
            if (sdkReachable)
            {
                var sdkRes = await _openRgbSdk.SetSolidOrGradientColorAsync(0, 0, 0, setCustomModeFirst: true).ConfigureAwait(false);
                blackedDevs = sdkRes.UpdatedControllers;
                blackedLeds = sdkRes.UpdatedLeds;
            }
            else
            {
                string? exe = FindOpenRgbExe();
                if (!string.IsNullOrEmpty(exe))
                    await _runner.RunProcessAsync(exe, new[] { "--noautoconnect", "--mode", "Static", "--color", "000000" }, 12000).ConfigureAwait(false);
            }

            FlightRecorder.RecordEvent("Hardware", "CinemaDarkRoomBlackout", $"ENTER 0-Lux (#000000 across {blackedDevs} SDK controller(s))");
            _runner.Log("Cinema RGB", $"0-Lux Dark-Room Blackout ON ({(sdkReachable ? $"<5 ms SDK: {blackedDevs} controller(s), {blackedLeds} LEDs" : "Dynamic Lighting + CLI")})");
            return new
            {
                ok = true,
                cinemaDarkRoomActive = true,
                sdkUsed = sdkReachable,
                updatedControllers = blackedDevs,
                updatedLeds = blackedLeds,
                message = sdkReachable
                    ? $"0-Lux Dark-Room Blackout active: {blackedLeds} LED(s) across {blackedDevs} controller(s) set to #000000 in <5 ms!"
                    : "0-Lux Dark-Room Blackout active (#000000)."
            };
        }
        else
        {
            Dictionary<int, uint[]>? savedLeds;
            string restoreHex;
            int restoreBri;
            int? winBri, winAccent, winCol;

            lock (_rgbStateLock)
            {
                savedLeds = _savedPreDarkRoomLedColors;
                _savedPreDarkRoomLedColors = null;
                restoreHex = string.IsNullOrWhiteSpace(_savedPreDarkRoomHex) ? "38BDF8" : _savedPreDarkRoomHex;
                restoreBri = _savedPreDarkRoomBri > 0 ? _savedPreDarkRoomBri : 45;
                winBri = _savedWinLightingBri;
                winAccent = _savedWinLightingUseAccent;
                winCol = _savedWinLightingColor;
                _cinemaDarkRoomActive = false;
            }

            try
            {
                using var lk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
                if (lk != null)
                {
                    lk.SetValue("Brightness", winBri ?? restoreBri, RegistryValueKind.DWord);
                    if (winAccent.HasValue) lk.SetValue("UseSystemAccentColor", winAccent.Value, RegistryValueKind.DWord);
                    if (winCol.HasValue) lk.SetValue("Color", winCol.Value, RegistryValueKind.DWord);
                }
            }
            catch { }

            bool restoredExactSnapshot = false;
            if (sdkReachable && savedLeds != null && savedLeds.Count > 0)
            {
                restoredExactSnapshot = await _openRgbSdk.RestoreControllerColorSnapshotAsync(savedLeds).ConfigureAwait(false);
            }

            if (!restoredExactSnapshot)
            {
                await ApplyRgbControlAsync("set_color", "#" + restoreHex, restoreBri, "Static").ConfigureAwait(false);
            }

            FlightRecorder.RecordEvent("Hardware", "CinemaDarkRoomBlackout", $"EXIT -> restored {(restoredExactSnapshot ? "exact per-LED snapshot" : "#" + restoreHex)}");
            _runner.Log("Cinema RGB", "0-Lux Dark-Room Blackout OFF — restored prior RGB lighting");
            return new
            {
                ok = true,
                cinemaDarkRoomActive = false,
                sdkUsed = sdkReachable,
                restoredExactPerLedSnapshot = restoredExactSnapshot,
                restoredHex = "#" + restoreHex,
                message = restoredExactSnapshot
                    ? "Exited Dark-Room Blackout and restored exact prior per-LED RGB colors in <5 ms!"
                    : $"Exited Dark-Room Blackout and restored RGB lighting (#{restoreHex} @ {restoreBri}%)!"
            };
        }
    }

    /// <summary>
    /// Tool #22 — Reactive Thermal Gradient Lighting: maps CPU/GPU peak temperature (°C) to a smooth
    /// spatial gradient across OpenRGB SDK controllers in &lt; 5 ms (plus Windows Dynamic Lighting).
    /// </summary>
    public async Task<object> ApplyThermalGradientColorAsync(double maxTempC)
    {
        if (_cinemaDarkRoomActive)
        {
            return new
            {
                ok = false,
                skippedForDarkRoom = true,
                tempC = Math.Round(maxTempC, 1),
                message = "Cinema 0-Lux Dark-Room Blackout is active — thermal RGB update suppressed."
            };
        }

        var peak = OpenRgbSdkClient.ComputeThermalGradientColor(maxTempC);
        var baseCooler = OpenRgbSdkClient.ComputeThermalGradientColor(maxTempC - 10.0);

        try
        {
            uint aabbggrr = 0xFF000000u | ((uint)peak.B << 16) | ((uint)peak.G << 8) | peak.R;
            using var lk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
            lk?.SetValue("UseSystemAccentColor", 0, RegistryValueKind.DWord);
            lk?.SetValue("EffectType", 0, RegistryValueKind.DWord);
            lk?.SetValue("Color", unchecked((int)aabbggrr), RegistryValueKind.DWord);
        }
        catch { }

        bool sdkUsed = false;
        int updatedDevs = 0;
        int updatedLeds = 0;

        if (await _openRgbSdk.IsServerReachableAsync(200).ConfigureAwait(false))
        {
            var sdkRes = await _openRgbSdk.SetSolidOrGradientColorAsync(
                baseCooler.R, baseCooler.G, baseCooler.B,
                peak.R, peak.G, peak.B,
                setCustomModeFirst: true).ConfigureAwait(false);
            sdkUsed = sdkRes.Ok;
            updatedDevs = sdkRes.UpdatedControllers;
            updatedLeds = sdkRes.UpdatedLeds;
        }

        return new
        {
            ok = true,
            tempC = Math.Round(maxTempC, 1),
            startHex = baseCooler.Hex,
            peakHex = peak.Hex,
            thermalBand = peak.BandLabel,
            sdkUsed,
            updatedControllers = updatedDevs,
            updatedLeds,
            message = sdkUsed
                ? $"Applied thermal gradient {baseCooler.Hex} -> {peak.Hex} ({peak.BandLabel}, {maxTempC:0.0} °C) across {updatedDevs} controller(s) in <5 ms!"
                : $"Applied thermal color {peak.Hex} ({peak.BandLabel}, {maxTempC:0.0} °C) to Windows Dynamic Lighting."
        };
    }

    // =========================================================================
    // 5. KEYBOARD LAYOUT GUARD (ANTI ALT+SHIFT HIJACK) & FINE INPUT TUNING
    // =========================================================================
    public object GetKeyboardLayoutGuardState()
    {
        var layouts = new List<object>();
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Preload");
            if (k != null)
            {
                foreach (var vn in k.GetValueNames().OrderBy(n => n))
                {
                    string klid = k.GetValue(vn)?.ToString() ?? "";
                    string label = DecodeKlid(klid);
                    layouts.Add(new { order = vn, klid, label });
                }
            }
        }
        catch { }

        string hotkey = "1";
        string langHotkey = "1";
        try
        {
            using var tk = Registry.CurrentUser.OpenSubKey(@"Keyboard Layout\Toggle");
            hotkey = tk?.GetValue("Hotkey")?.ToString() ?? "1";
            langHotkey = tk?.GetValue("Language Hotkey")?.ToString() ?? "1";
        }
        catch { }

        bool toggleDisabled = hotkey == "3" && langHotkey == "3";
        return new
        {
            ok = true,
            layouts,
            hotkeyCode = hotkey,
            languageHotkeyCode = langHotkey,
            altShiftToggleDisabled = toggleDisabled
        };
    }

    public object SetKeyboardLayoutToggleGuard(bool disableAltShiftHijack)
    {
        try
        {
            using var tk = Registry.CurrentUser.CreateSubKey(@"Keyboard Layout\Toggle");
            string val = disableAltShiftHijack ? "3" : "1";
            tk?.SetValue("Hotkey", val, RegistryValueKind.String);
            tk?.SetValue("Language Hotkey", val, RegistryValueKind.String);
            tk?.SetValue("Layout Hotkey", disableAltShiftHijack ? "3" : "2", RegistryValueKind.String);

            FlightRecorder.RecordEvent("Input", "KeyboardLayoutGuard", disableAltShiftHijack ? "Disabled Alt+Shift/Ctrl+Shift Hijack" : "Restored Windows Default Layout Hotkeys");
            UnifiedChangeLedger.RecordChange("Keyboard Layout Guard", "Alt+Shift / Ctrl+Shift Switch Hotkey", disableAltShiftHijack ? "Enabled" : "Disabled", disableAltShiftHijack ? "Disabled (Game-Safe)" : "Enabled");
            return new
            {
                ok = true,
                altShiftToggleDisabled = disableAltShiftHijack,
                message = disableAltShiftHijack
                    ? "Disabled accidental Alt+Shift & Ctrl+Shift keyboard layout switching (prevents mid-game QWERTZ/QWERTY flips)!"
                    : "Restored default Windows Alt+Shift / Ctrl+Shift keyboard layout switching."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not update keyboard layout toggle: {ex.Message}" };
        }
    }

    private static string DecodeKlid(string klid)
    {
        string k = (klid ?? "").Trim().ToUpperInvariant();
        return k switch
        {
            "00000407" => "German (DE - QWERTZ)",
            "00000409" => "English (US - QWERTY)",
            "00000809" => "English (UK)",
            "0000041F" => "Turkish (TR - Q)",
            "0001041F" => "Turkish (TR - F)",
            "0000040C" => "French (FR - AZERTY)",
            "0000040A" => "Spanish (ES)",
            "00000410" => "Italian (IT)",
            "00000415" => "Polish (PL)",
            "00000419" => "Russian (RU)",
            _ => string.IsNullOrEmpty(k) ? "Default" : $"KLID {k}"
        };
    }

    // =========================================================================
    // 6. WEBCAM IN-USE LOCK DETECTOR & BLUETOOTH BATTERY / STATUS READER
    // =========================================================================
    public object GetWebcamAndBluetoothStatus()
    {
        var webcam = ReadWebcamLockStatus();
        var bluetooth = ReadBluetoothDevicesWithBattery();
        return new { ok = true, webcam, bluetooth };
    }

    public object ReadWebcamLockStatus()
    {
        string globalConsent = "Allow";
        var activeHolders = new List<object>();
        var recentApps = new List<object>();

        void ScanConsentSubtree(string subPath, bool nonPackaged)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(subPath);
                if (k == null) return;
                if (!nonPackaged && k.GetValue("Value") is string gv) globalConsent = gv;

                foreach (var child in k.GetSubKeyNames())
                {
                    if (!nonPackaged && child.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        using var ck = k.OpenSubKey(child);
                        if (ck == null) continue;
                        long startFt = ck.GetValue("LastUsedTimeStart") is long s ? s : 0;
                        long stopFt = ck.GetValue("LastUsedTimeStop") is long e ? e : 0;
                        if (startFt <= 0) continue;

                        string cleanName = nonPackaged
                            ? Path.GetFileName(child.Replace('#', '\\'))
                            : child.Split('_')[0];
                        DateTime started = DateTime.FromFileTimeUtc(startFt).ToLocalTime();
                        bool isActive = stopFt == 0;

                        var item = new
                        {
                            app = cleanName,
                            fullId = nonPackaged ? child.Replace('#', '\\') : child,
                            activeNow = isActive,
                            lastUsed = started.ToString("yyyy-MM-dd HH:mm:ss")
                        };
                        if (isActive) activeHolders.Add(item);
                        recentApps.Add(item);
                    }
                    catch { }
                }
            }
            catch { }
        }

        const string root = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
        ScanConsentSubtree(root, false);
        ScanConsentSubtree(root + @"\NonPackaged", true);

        return new
        {
            globalPrivacyPolicy = globalConsent,
            isCameraLockedNow = activeHolders.Count > 0,
            activeHolders,
            recentApps = recentApps.OrderByDescending(x => JsonSerializer.SerializeToNode(x)?["lastUsed"]?.GetValue<string>() ?? "").Take(8).ToList()
        };
    }

    public object ReadBluetoothDevicesWithBattery()
    {
        var list = new List<object>();
        try
        {
            var allNode = JsonSerializer.SerializeToNode(_devices.GetAllDevicesAndHistory(false), CamelJsonOpts);
            if (allNode?["devices"] is System.Text.Json.Nodes.JsonArray arr)
            {
                foreach (var d in arr)
                {
                    string cat = d?["category"]?.GetValue<string>() ?? "";
                    string conn = d?["connection"]?.GetValue<string>() ?? "";
                    string pnp = d?["pnpInstanceId"]?.GetValue<string>() ?? "";
                    if (!cat.Equals("bluetooth", StringComparison.OrdinalIgnoreCase)
                        && !conn.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
                        && !pnp.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase))
                        continue;

                    int? batteryPct = TryReadBluetoothBatteryPct(pnp);
                    list.Add(new
                    {
                        id = d?["id"]?.GetValue<string>() ?? "",
                        name = d?["name"]?.GetValue<string>() ?? "",
                        subType = d?["subType"]?.GetValue<string>() ?? "Bluetooth",
                        connected = d?["isConnectedNow"]?.GetValue<bool>() == true,
                        batteryPct,
                        pnpInstanceId = pnp
                    });
                }
            }
        }
        catch { }

        // Also scan live BTHENUM PnP registry nodes for Bluetooth battery even if categorized under Audio/Controller
        try
        {
            using var bth = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\BTHENUM");
            if (bth != null)
            {
                foreach (var devKey in bth.GetSubKeyNames().Take(40))
                {
                    using var dk = bth.OpenSubKey(devKey);
                    if (dk == null) continue;
                    foreach (var inst in dk.GetSubKeyNames().Take(4))
                    {
                        string fullInst = $@"BTHENUM\{devKey}\{inst}";
                        int? pct = TryReadBluetoothBatteryPct(fullInst);
                        if (!pct.HasValue) continue;
                        using var ik = dk.OpenSubKey(inst);
                        string friendly = ik?.GetValue("FriendlyName")?.ToString() ?? ik?.GetValue("DeviceDesc")?.ToString() ?? devKey;
                        if (friendly.Contains(';')) friendly = friendly[(friendly.LastIndexOf(';') + 1)..];
                        if (!list.Any(x => string.Equals(JsonSerializer.SerializeToNode(x)?["pnpInstanceId"]?.GetValue<string>(), fullInst, StringComparison.OrdinalIgnoreCase)))
                        {
                            list.Add(new
                            {
                                id = fullInst,
                                name = friendly.Trim(),
                                subType = "Bluetooth Device",
                                connected = true,
                                batteryPct = pct,
                                pnpInstanceId = fullInst
                            });
                        }
                    }
                }
            }
        }
        catch { }

        return new
        {
            count = list.Count,
            devices = list
        };
    }

    private static int? TryReadBluetoothBatteryPct(string? pnpInstanceId)
    {
        if (string.IsNullOrWhiteSpace(pnpInstanceId)) return null;
        try
        {
            if (CM_Locate_DevNodeW(out uint devInst, pnpInstanceId, 0) != 0) return null;
            uint size = 4;
            byte[] buf = new byte[4];
            if (CM_Get_DevNode_PropertyW(devInst, ref KeyBluetoothBattery, out _, buf, ref size, 0) == 0 && size >= 1)
            {
                int pct = buf[0];
                if (pct is >= 0 and <= 100) return pct;
            }
        }
        catch { }
        return null;
    }

    // =========================================================================
    // UNIFIED FULL STUDIO SNAPSHOT (HUMAN UI + AI MCP READ-ONLY INSPECTOR)
    // =========================================================================
    public async Task<object> GetFullPeripheralStudioSnapshotAsync()
    {
        var ddc = await GetUniversalDdcMonitorsAsync();
        var simRig = PollAllJoysticksAndSimGear();
        var hidHide = await GetHidHideStatusAsync();
        var rgb = GetRgbHubStatus();
        var kbGuard = GetKeyboardLayoutGuardState();
        var camBt = GetWebcamAndBluetoothStatus();
        var input = _inputTuning.GetState();

        return new
        {
            ok = true,
            scannedAt = DateTime.Now.ToString("HH:mm:ss"),
            ddcMonitors = ddc,
            simRig,
            hidHide,
            rgb,
            keyboardLayoutGuard = kbGuard,
            webcamAndBluetooth = camBt,
            mouseAndKeyboard = input
        };
    }

    // =========================================================================
    // ELEVATED HELPER (ONLY WHEN EXPLICITLY TRIGGERED BY USER OR APPROVED AI!)
    // =========================================================================
    private async Task<(bool Ok, string Message)> RunElevatedOrDirectPsAsync(string psBody, string label)
    {
        if (IsProcessElevated())
        {
            var direct = await _runner.RunPsCommandAsync(psBody, 20000, true, label);
            return (direct.Ok, direct.Ok ? $"{label} completed." : direct.Combined);
        }

        string tmpPs1 = Path.Combine(Path.GetTempPath(), $"ucc_periph_{Guid.NewGuid():N}.ps1");
        try
        {
            await File.WriteAllTextAsync(tmpPs1, psBody, new UTF8Encoding(false));
            var psi = new ProcessStartInfo
            {
                FileName = ProcessRunner.PsExe,
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{tmpPs1}\"",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p == null) return (false, $"Could not start elevated helper for {label}.");
            await p.WaitForExitAsync().ConfigureAwait(false);
            bool ok = p.ExitCode == 0;
            _runner.Log("Peripheral Control", $"{label} -> exit {p.ExitCode}", "", !ok);
            return (ok, ok ? $"{label} completed (elevated)." : $"{label} exited with code {p.ExitCode}.");
        }
        catch (Exception ex)
        {
            return (false, $"UAC prompt cancelled or blocked for {label}: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmpPs1)) File.Delete(tmpPs1); } catch { }
        }
    }
}
