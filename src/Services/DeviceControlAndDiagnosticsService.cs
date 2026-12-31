using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

/// <summary>
/// v7.99 Universal Per-Device Control, Live Hardware Debugger &amp; Deep Troubleshooter Service.
/// Gives real hardware control, SetupAPI/CfgMgr32 diagnostics, Event Log fault history, USB power-saving
/// dropout fixes, live controller/wheel/audio/display/GPU/drive/network telemetry, and 1-click self-healing
/// for every connected and past device on ANY Windows 10/11 PC.
/// </summary>
public sealed class DeviceControlAndDiagnosticsService
{
    private readonly ProcessRunner _runner;
    private readonly DevicesAndHistoryService _devices;
    private readonly AudioAndMicService _audioMic;
    private readonly NativeAudioRouterService _audioRouter;
    private readonly HardwareAndTvService _hwTv;
    private readonly InputTuningService _inputTuning;
    private readonly PerformanceDriversService _perfDrivers;
    private readonly NativeAutomationWatchersService _watchers;

    public DeviceControlAndDiagnosticsService(
        ProcessRunner runner,
        DevicesAndHistoryService devices,
        AudioAndMicService audioMic,
        NativeAudioRouterService audioRouter,
        HardwareAndTvService hwTv,
        InputTuningService inputTuning,
        PerformanceDriversService perfDrivers,
        NativeAutomationWatchersService watchers)
    {
        _runner = runner;
        _devices = devices;
        _audioMic = audioMic;
        _audioRouter = audioRouter;
        _hwTv = hwTv;
        _inputTuning = inputTuning;
        _perfDrivers = perfDrivers;
        _watchers = watchers;
    }

    // --- Win32 Display & XInput P/Invoke ---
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
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string lpszDeviceName, ref DEVMODEW lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
    private static extern uint XInputSetState(uint dwUserIndex, ref XINPUT_VIBRATION pVibration);

    // =========================================================================
    // 1. DEEP PER-DEVICE INSPECTOR, CAPABILITIES & TROUBLESHOOT AUDIT
    // =========================================================================
    public async Task<object> InspectDeviceDeepAsync(string deviceId)
    {
        var rec = _devices.GetDeviceById(deviceId);
        if (rec == null)
            return new { ok = false, message = "Device not found in ledger — click Rescan Windows first." };

        string? instanceId = ResolveBestPnpInstanceId(rec);
        object pnpInfo = BuildPnpDiagnostics(rec, instanceId, out int probCode, out bool usbSleepAllowed, out string? usbPowerRegPath);
        var recentEvents = QueryRecentPnpEvents(rec, instanceId);
        var findings = new List<object>();

        if (probCode == 22)
        {
            findings.Add(new
            {
                severity = "warn",
                title = "Device is Disabled in Windows (Code 22)",
                detail = "Windows Configuration Manager currently has this hardware disabled.",
                fixAction = "pnp_enable",
                fixLabel = "Enable Device Now"
            });
        }
        else if (probCode > 0 && probCode != 45 && probCode != 24)
        {
            findings.Add(new
            {
                severity = "error",
                title = NativePnpCfgMgr.ExplainProblemCode(probCode, rec.IsConnectedNow),
                detail = "Soft-restarting the PnP driver stack or moving from an unpowered hub to a direct motherboard USB/PCIe port resolves most Code 10/43 faults.",
                fixAction = "pnp_restart",
                fixLabel = "Soft-Restart Device Driver"
            });
        }

        if (usbSleepAllowed && rec.IsConnectedNow && rec.Category is "peripheral" or "controller" or "bluetooth" or "audio")
        {
            findings.Add(new
            {
                severity = "warn",
                title = "Windows USB Power-Saving Sleep Is Enabled",
                detail = "EnhancedPowerManagementEnabled allows Windows to suspend this USB device when idle, which can cause random micro-disconnects or missed wake inputs.",
                fixAction = "disable_usb_sleep",
                fixLabel = "Disable USB Sleep Dropouts"
            });
        }

        object? displayData = null;
        object? audioData = null;
        object? controllerData = null;
        object? peripheralData = null;
        object? gpuData = null;
        object? driveData = null;
        object? netData = null;

        switch (rec.Category)
        {
            case "display":
                displayData = BuildDisplayCapabilities(rec, findings);
                break;
            case "audio":
                audioData = BuildAudioCapabilities(rec, findings);
                break;
            case "controller":
                controllerData = BuildControllerCapabilities(rec, findings);
                break;
            case "peripheral":
                peripheralData = BuildPeripheralCapabilities(rec, findings);
                break;
            case "system":
                if (string.Equals(rec.SubType, "GPU", StringComparison.OrdinalIgnoreCase))
                    gpuData = await BuildGpuCapabilitiesAsync(rec, findings);
                else if (string.Equals(rec.SubType, "Storage Drive", StringComparison.OrdinalIgnoreCase))
                    driveData = BuildDriveCapabilities(rec, findings);
                else
                    netData = BuildNetworkCapabilities(rec, findings);
                break;
        }

        if (findings.Count == 0)
        {
            findings.Add(new
            {
                severity = "ok",
                title = rec.IsConnectedNow ? "Hardware & Driver Stack Healthy (Code 0)" : "Remembered Historical Device (Currently Unplugged)",
                detail = rec.IsConnectedNow
                    ? "Zero Windows Configuration Manager errors or power-throttle faults detected."
                    : "Plug the device in or click Scan for Hardware Changes if it is physically connected.",
                fixAction = rec.IsConnectedNow ? "" : "pnp_scan",
                fixLabel = rec.IsConnectedNow ? "" : "Scan for Hardware Changes"
            });
        }

        return new
        {
            ok = true,
            inspectedAt = DateTime.Now.ToString("HH:mm:ss"),
            device = rec,
            pnpInstanceId = instanceId ?? "",
            usbSleepAllowed,
            hasUsbPowerKey = !string.IsNullOrEmpty(usbPowerRegPath),
            pnp = pnpInfo,
            findings,
            recentEvents,
            display = displayData,
            audio = audioData,
            controller = controllerData,
            peripheral = peripheralData,
            gpu = gpuData,
            drive = driveData,
            network = netData
        };
    }

    // =========================================================================
    // 2. LIVE REAL-TIME CONTROLLER & WHEEL TELEMETRY (DRIFT, AXES, BUTTONS)
    // =========================================================================
    public object PollLiveControllerTelemetry()
    {
        var pads = new List<object>();
        for (uint i = 0; i < 4; i++)
        {
            try
            {
                if (XInputGetState(i, out var st) == 0)
                {
                    var gp = st.Gamepad;
                    double lx = Math.Round(gp.sThumbLX / 327.67, 1);
                    double ly = Math.Round(gp.sThumbLY / 327.67, 1);
                    double rx = Math.Round(gp.sThumbRX / 327.67, 1);
                    double ry = Math.Round(gp.sThumbRY / 327.67, 1);
                    double lMag = Math.Round(Math.Min(100.0, Math.Sqrt(lx * lx + ly * ly)), 1);
                    double rMag = Math.Round(Math.Min(100.0, Math.Sqrt(rx * rx + ry * ry)), 1);
                    double lt = Math.Round(gp.bLeftTrigger / 2.55, 1);
                    double rt = Math.Round(gp.bRightTrigger / 2.55, 1);

                    var btns = DecodeXInputButtons(gp.wButtons);
                    pads.Add(new
                    {
                        slot = (int)i,
                        packet = st.dwPacketNumber,
                        lxPct = lx,
                        lyPct = ly,
                        leftMagnitudePct = lMag,
                        rxPct = rx,
                        ryPct = ry,
                        rightMagnitudePct = rMag,
                        ltPct = lt,
                        rtPct = rt,
                        buttonsMask = $"0x{gp.wButtons:X4}",
                        pressedButtons = btns,
                        driftWarning = (btns.Count == 0 && lt < 2 && rt < 2 && (lMag > 8.5 && lMag < 24.0 || rMag > 8.5 && rMag < 24.0))
                            ? $"Resting stick offset detected (L:{lMag}% / R:{rMag}%) — recommend >= {Math.Ceiling(Math.Max(lMag, rMag) + 2)}% in-game deadzone."
                            : ""
                    });
                }
            }
            catch { }
        }
        return new { ok = true, count = pads.Count, controllers = pads };
    }

    private static List<string> DecodeXInputButtons(ushort b)
    {
        var list = new List<string>(8);
        if ((b & 0x1000) != 0) list.Add("A");
        if ((b & 0x2000) != 0) list.Add("B");
        if ((b & 0x4000) != 0) list.Add("X");
        if ((b & 0x8000) != 0) list.Add("Y");
        if ((b & 0x0100) != 0) list.Add("LB");
        if ((b & 0x0200) != 0) list.Add("RB");
        if ((b & 0x0010) != 0) list.Add("Start");
        if ((b & 0x0020) != 0) list.Add("Back");
        if ((b & 0x0040) != 0) list.Add("L3");
        if ((b & 0x0080) != 0) list.Add("R3");
        if ((b & 0x0001) != 0) list.Add("D-Up");
        if ((b & 0x0002) != 0) list.Add("D-Down");
        if ((b & 0x0004) != 0) list.Add("D-Left");
        if ((b & 0x0008) != 0) list.Add("D-Right");
        if ((b & 0x0400) != 0) list.Add("Guide");
        return list;
    }

    // =========================================================================
    // 3. EXECUTE REAL HARDWARE CONTROL & TROUBLESHOOTING ACTIONS
    // =========================================================================
    public async Task<object> ExecuteDeviceActionAsync(JsonElement body)
    {
        string id = body.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
        string action = body.TryGetProperty("action", out var actEl) ? (actEl.GetString() ?? "") : "";
        var rec = _devices.GetDeviceById(id);

        switch (action)
        {
            case "pnp_scan":
                return await RunPnpUtilActionAsync(new[] { "/scan-devices" }, "Scanned Windows PCIe, USB, Display & Audio buses for hardware changes");

            case "pnp_restart":
            case "pnp_enable":
            case "pnp_disable":
            {
                if (rec == null) return new { ok = false, message = "Device not found." };
                string? inst = ResolveBestPnpInstanceId(rec);
                if (string.IsNullOrWhiteSpace(inst))
                    return new { ok = false, message = "No direct Windows PnP Instance ID available for this virtual/logical entry." };

                if (action == "pnp_disable")
                {
                    if (rec.Category == "display" && Screen.AllScreens.Length <= 1)
                        return new { ok = false, message = "Safety Guard: Refusing to disable your only active display!" };
                    if (rec.SubType == "Storage Drive" && inst.Contains("NVME", StringComparison.OrdinalIgnoreCase))
                        return new { ok = false, message = "Safety Guard: Refusing to disable an active NVMe system drive!" };
                }

                string flag = action == "pnp_restart" ? "/restart-device"
                    : action == "pnp_enable" ? "/enable-device"
                    : "/disable-device";
                return await RunPnpUtilActionAsync(new[] { flag, inst }, $"{flag} on {rec.Name}");
            }

            case "open_device_properties":
            {
                if (rec == null) return new { ok = false, message = "Device not found." };
                string? inst = ResolveBestPnpInstanceId(rec);
                if (string.IsNullOrWhiteSpace(inst))
                {
                    _runner.LaunchDetached("devmgmt.msc");
                    return new { ok = true, message = "Opened Windows Device Manager." };
                }
                _runner.LaunchDetached("rundll32.exe", $"devmgr.dll,DeviceProperties_RunDLL /DeviceID \"{inst}\"");
                return new { ok = true, message = $"Opened Windows Hardware & Driver Properties for {rec.Name}." };
            }

            case "disable_usb_sleep":
            case "enable_usb_sleep":
            {
                if (rec == null) return new { ok = false, message = "Device not found." };
                string? inst = ResolveBestPnpInstanceId(rec);
                var (_, regPaths) = InspectUsbPowerRegistry(inst);
                if (regPaths.Count == 0 && !string.IsNullOrWhiteSpace(inst))
                    regPaths.Add($@"HKLM:\SYSTEM\CurrentControlSet\Enum\{inst}\Device Parameters");
                if (regPaths.Count == 0)
                    return new { ok = false, message = "No USB power-management registry node found for this device." };

                int val = action == "disable_usb_sleep" ? 0 : 1;
                var sb = new StringBuilder("$ErrorActionPreference = 'Stop'\n");
                foreach (var rp in regPaths)
                {
                    string safe = rp.Replace("'", "''");
                    sb.AppendLine($"if (Test-Path '{safe}') {{ Set-ItemProperty -Path '{safe}' -Name 'EnhancedPowerManagementEnabled' -Value {val} -Type DWord -Force -ErrorAction Stop; Set-ItemProperty -Path '{safe}' -Name 'AllowIdleIrpInD3' -Value {val} -Type DWord -Force -ErrorAction Stop }}");
                }
                var res = await RunElevatedOrDirectPsAsync(sb.ToString(), $"{(val == 0 ? "Disable" : "Enable")} USB Selective Suspend on {rec.Name}");
                return new
                {
                    ok = res.Ok,
                    message = res.Ok
                        ? (val == 0 ? $"Disabled Windows USB power-saving sleep on {rec.Name} (prevents random disconnects/stutters)!" : $"Restored default USB power-saving on {rec.Name}.")
                        : res.Message
                };
            }

            // --- DISPLAY / MONITOR / TV CONTROLS ---
            case "display_set_mode":
            {
                string dispName = body.TryGetProperty("displayName", out var dn) ? (dn.GetString() ?? "") : "";
                int w = body.TryGetProperty("width", out var wEl) ? wEl.GetInt32() : 0;
                int h = body.TryGetProperty("height", out var hEl) ? hEl.GetInt32() : 0;
                int hz = body.TryGetProperty("hz", out var hzEl) ? hzEl.GetInt32() : 0;
                return ApplyDisplayResolutionAndRefresh(dispName, w, h, hz);
            }

            case "tv_command":
            {
                string cmd = body.TryGetProperty("command", out var cEl) ? (cEl.GetString() ?? "wake") : "wake";
                string? arg = body.TryGetProperty("arg", out var aEl) ? aEl.GetString() : null;
                return await _hwTv.SendLgTvCommandAsync(cmd, arg);
            }

            // --- AUDIO & MICROPHONE CONTROLS ---
            case "audio_set_role":
            {
                string epId = rec?.EndpointId ?? (body.TryGetProperty("endpointId", out var eEl) ? (eEl.GetString() ?? "") : "");
                string scope = body.TryGetProperty("scope", out var sEl) ? (sEl.GetString() ?? "all") : "all";
                return _audioMic.SetDefaultAudioDeviceByRole(epId, scope);
            }

            case "audio_set_format":
            {
                string? epId = rec?.EndpointId ?? (body.TryGetProperty("endpointId", out var eEl) ? eEl.GetString() : null);
                int ch = body.TryGetProperty("channels", out var cEl) ? cEl.GetInt32() : 2;
                int bits = body.TryGetProperty("bits", out var bEl) ? bEl.GetInt32() : 24;
                int rate = body.TryGetProperty("rate", out var rEl) ? rEl.GetInt32() : 48000;
                return _audioMic.SetDeviceFormatNative(ch, bits, rate, epId);
            }

            case "audio_pin_wheel":
            {
                string epId = rec?.EndpointId ?? "";
                bool pin = !body.TryGetProperty("pin", out var pEl) || pEl.GetBoolean();
                var cur = _watchers.GetKeyboardMediaConfigSnapshot();
                if (pin && !string.IsNullOrWhiteSpace(epId))
                {
                    cur.WheelTargetMode = "SpecificDevice";
                    cur.WheelTargetDeviceId = epId;
                    _watchers.UpdateKeyboardMediaConfig(cur);
                    return new { ok = true, message = $"Locked your Keyboard Volume Wheel exclusively to {rec?.Name ?? epId}!" };
                }
                else
                {
                    cur.WheelTargetMode = "SyncedActiveOutputs";
                    cur.WheelTargetDeviceId = "";
                    _watchers.UpdateKeyboardMediaConfig(cur);
                    return new { ok = true, message = "Restored Keyboard Volume Wheel to Synced Active Outputs." };
                }
            }

            case "audio_fix_silent":
                return FixSilentOrStuckAudioDevice(rec);

            case "audio_test_chime":
            {
                string epId = rec?.EndpointId ?? "";
                return await _audioMic.PlayDeviceTestChimeAsync(epId);
            }

            // --- CONTROLLER & RACING WHEEL CONTROLS ---
            case "controller_rumble":
            {
                int slot = body.TryGetProperty("slot", out var sEl) ? Math.Clamp(sEl.GetInt32(), 0, 3) : 0;
                string motor = body.TryGetProperty("motor", out var mEl) ? (mEl.GetString() ?? "both") : "both";
                return await PulseControllerRumbleAsync((uint)slot, motor);
            }

            case "controller_calibrate":
                _runner.LaunchDetached("joy.cpl");
                return new { ok = true, message = "Opened Windows Game Controller Calibration & Raw Axis Inspector (joy.cpl)." };

            // --- KEYBOARD & MOUSE CONTROLS ---
            case "keyboard_heal_driver":
                return _audioMic.EnsureKeyboardDriverHealthyIfConfigured();

            case "input_esports_preset":
                return _inputTuning.ApplyPreset("esports");

            // --- GPU CONTROLS ---
            case "gpu_set_profile":
            {
                string mode = body.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? "Tuned") : "Tuned";
                var res = await _hwTv.SetGpuProfileAsync(mode);
                return new { ok = res.Ok, message = res.Combined };
            }

            case "gpu_clear_shader_cache":
                return _perfDrivers.ApplyOptimization("clearShaderCache", body);

            // --- STORAGE DRIVE CONTROLS ---
            case "drive_open_explorer":
            {
                string sysRoot = UniversalPlatformResolver.SystemDriveRoot;
                string letter = body.TryGetProperty("driveRoot", out var dr) ? (dr.GetString() ?? sysRoot) : sysRoot;
                if (Directory.Exists(letter)) _runner.LaunchDetached("explorer.exe", $"\"{letter}\"");
                return new { ok = true, message = $"Opened {letter} in File Explorer." };
            }

            case "drive_benchmark_read":
            {
                string sysRoot = UniversalPlatformResolver.SystemDriveRoot;
                string root = body.TryGetProperty("driveRoot", out var dr) ? (dr.GetString() ?? sysRoot) : sysRoot;
                return await RunSafeReadBenchmarkAsync(root);
            }

            case "drive_trim":
            {
                string sysDrive = UniversalPlatformResolver.SystemDriveRoot.TrimEnd('\\');
                string root = body.TryGetProperty("driveRoot", out var dr) ? (dr.GetString() ?? sysDrive) : sysDrive;
                string driveArg = root.TrimEnd('\\');
                var res = await RunElevatedOrDirectPsAsync($"defrag.exe {driveArg} /L", $"SSD ReTrim on {driveArg}");
                return new { ok = res.Ok, message = res.Ok ? $"Completed SSD TRIM optimization on {driveArg}!" : res.Message };
            }

            // --- NETWORK & WI-FI ADAPTER CONTROLS ---
            case "net_ping_diag":
                return await RunNetworkLatencyAndDnsDiagnosticsAsync(rec);

            case "net_flush_dns":
            {
                var res = await _runner.RunProcessAsync("ipconfig.exe", new[] { "/flushdns" }, 8000, null, true, "Flush Windows DNS Cache");
                return new { ok = res.Ok, message = res.Ok ? "Flushed Windows DNS Resolver Cache cleanly!" : res.Combined };
            }

            case "net_toggle_adapter":
            {
                string ifName = body.TryGetProperty("interfaceName", out var inEl) ? (inEl.GetString() ?? "") : "";
                bool enable = !body.TryGetProperty("enable", out var enEl) || enEl.GetBoolean();
                if (string.IsNullOrWhiteSpace(ifName))
                    return new { ok = false, message = "Interface name missing." };
                string safe = ifName.Replace("\"", "");
                string cmd = $"netsh interface set interface name=\"{safe}\" admin={(enable ? "ENABLED" : "DISABLED")}";
                var res = await RunElevatedOrDirectPsAsync(cmd, $"{(enable ? "Enable" : "Disable")} Network Adapter {safe}");
                return new { ok = res.Ok, message = res.Ok ? $"{(enable ? "Enabled" : "Disabled")} network adapter '{safe}'." : res.Message };
            }

            default:
                return new { ok = false, message = $"Unknown device action '{action}'." };
        }
    }

    // =========================================================================
    // INTERNAL DIAGNOSTIC BUILDERS PER HARDWARE CLASS
    // =========================================================================
    private static string? ResolveBestPnpInstanceId(DeviceHistoryRecord rec)
    {
        if (!string.IsNullOrWhiteSpace(rec.PnpInstanceId)) return rec.PnpInstanceId;
        if (!string.IsNullOrWhiteSpace(rec.HardwareId))
        {
            if (rec.HardwareId.Count(c => c == '\\') >= 2)
                return rec.HardwareId;

            if (rec.HardwareId.Contains("VID_", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var root in new[] { "USB", "HID" })
                {
                    try
                    {
                        using var rk = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{root}");
                        if (rk == null) continue;
                        var matchSub = rk.GetSubKeyNames().FirstOrDefault(s => s.StartsWith(rec.HardwareId, StringComparison.OrdinalIgnoreCase));
                        if (matchSub != null)
                        {
                            using var sk = rk.OpenSubKey(matchSub);
                            var inst = sk?.GetSubKeyNames().FirstOrDefault();
                            if (!string.IsNullOrWhiteSpace(inst))
                                return $@"{root}\{matchSub}\{inst}";
                        }
                    }
                    catch { }
                }
            }

            if (rec.SubType == "GPU" && rec.HardwareId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var pk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI");
                    var sub = pk?.GetSubKeyNames().FirstOrDefault(s => s.StartsWith(rec.HardwareId[4..], StringComparison.OrdinalIgnoreCase));
                    if (sub != null)
                    {
                        using var sk = pk!.OpenSubKey(sub);
                        var inst = sk?.GetSubKeyNames().FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(inst)) return $@"PCI\{sub}\{inst}";
                    }
                }
                catch { }
            }
        }

        if (rec.Category == "audio" && !string.IsNullOrWhiteSpace(rec.EndpointId))
            return $@"SWD\MMDEVAPI\{rec.EndpointId}";

        return null;
    }

    private static object BuildPnpDiagnostics(DeviceHistoryRecord rec, string? instanceId, out int problemCode, out bool usbSleepAllowed, out string? usbPowerPath)
    {
        problemCode = rec.ProblemCode ?? 0;
        usbSleepAllowed = false;
        usbPowerPath = null;

        string? busDesc = null, drvVer = rec.DriverVersion, drvDate = null, drvProv = rec.Manufacturer, drvInf = null, svc = null, cls = null, loc = null, parent = null;
        bool located = false, isLiveNode = rec.IsConnectedNow;
        uint statusFlags = 0;

        if (!string.IsNullOrWhiteSpace(instanceId) && NativePnpCfgMgr.TryLocate(instanceId, out uint devInst, out isLiveNode))
        {
            located = true;
            busDesc = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyBusReportedDesc);
            drvVer = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyDriverVersion) ?? drvVer;
            drvDate = NativePnpCfgMgr.GetFileTimeProp(devInst, ref NativePnpCfgMgr.KeyDriverDate);
            drvProv = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyDriverProvider) ?? drvProv;
            drvInf = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyDriverInfPath);
            svc = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyService);
            cls = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyClass);
            loc = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyLocationInfo);
            parent = NativePnpCfgMgr.GetStringProp(devInst, ref NativePnpCfgMgr.KeyParent);
            var st = NativePnpCfgMgr.GetStatusAndProblem(devInst);
            if (st.HasStatus)
            {
                statusFlags = st.StatusFlags;
                problemCode = st.ProblemCode;
            }
        }

        var (sleepOn, paths) = InspectUsbPowerRegistry(instanceId, parent);
        usbSleepAllowed = sleepOn;
        usbPowerPath = paths.FirstOrDefault();

        return new
        {
            located,
            isLiveNode,
            instanceId = instanceId ?? "",
            parentInstanceId = parent ?? "",
            busReportedName = busDesc ?? "",
            pnpClass = cls ?? "",
            service = svc ?? "",
            location = loc ?? "",
            driverProvider = drvProv ?? "",
            driverVersion = drvVer ?? "",
            driverDate = drvDate ?? "",
            driverInf = drvInf ?? "",
            statusFlagsHex = $"0x{statusFlags:X8}",
            problemCode,
            problemText = NativePnpCfgMgr.ExplainProblemCode(problemCode, rec.IsConnectedNow),
            canRestartOrToggle = !string.IsNullOrWhiteSpace(instanceId)
        };
    }

    private static (bool SleepAllowed, List<string> RegPaths) InspectUsbPowerRegistry(string? instanceId, string? parentId = null)
    {
        var paths = new List<string>();
        bool sleepAllowed = false;
        foreach (var id in new[] { instanceId, parentId })
        {
            if (string.IsNullOrWhiteSpace(id) || (!id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) && !id.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                string subPath = $@"SYSTEM\CurrentControlSet\Enum\{id}\Device Parameters";
                using var k = Registry.LocalMachine.OpenSubKey(subPath);
                if (k != null)
                {
                    paths.Add($@"HKLM:\{subPath}");
                    if (k.GetValue("EnhancedPowerManagementEnabled") is int ep && ep != 0) sleepAllowed = true;
                    if (k.GetValue("AllowIdleIrpInD3") is int d3 && d3 != 0) sleepAllowed = true;
                }
            }
            catch { }
        }
        return (sleepAllowed, paths);
    }

    private static List<object> QueryRecentPnpEvents(DeviceHistoryRecord rec, string? instanceId)
    {
        var list = new List<object>();
        if (string.IsNullOrWhiteSpace(instanceId) && string.IsNullOrWhiteSpace(rec.HardwareId))
            return list;

        string needle = "";
        if (!string.IsNullOrWhiteSpace(rec.HardwareId))
        {
            var m = Regex.Match(rec.HardwareId, @"VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}|VEN_[0-9A-Fa-f]{4}&DEV_[0-9A-Fa-f]{4}", RegexOptions.IgnoreCase);
            needle = m.Success ? m.Value : rec.HardwareId;
        }
        if (string.IsNullOrWhiteSpace(needle) && !string.IsNullOrWhiteSpace(instanceId))
            needle = instanceId;
        if (string.IsNullOrWhiteSpace(needle)) return list;

        try
        {
            var q = new EventLogQuery("Microsoft-Windows-Kernel-PnP/Configuration", PathType.LogName, "*[System[TimeCreated[timediff(@SystemTime) <= 2592000000]]]")
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(q);
            int scanned = 0;
            while (scanned < 260 && list.Count < 8)
            {
                using var ev = reader.ReadEvent();
                if (ev == null) break;
                scanned++;
                string xml = "";
                try { xml = ev.ToXml(); } catch { }
                if (!xml.Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;
                string msg = "";
                try { msg = ev.FormatDescription() ?? ""; } catch { }
                if (string.IsNullOrWhiteSpace(msg)) msg = $"Kernel-PnP Event {ev.Id}";
                string firstLine = msg.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? msg;
                list.Add(new
                {
                    time = ev.TimeCreated?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                    eventId = ev.Id,
                    level = ev.LevelDisplayName ?? (ev.Level <= 2 ? "Error" : ev.Level == 3 ? "Warning" : "Info"),
                    summary = firstLine.Length > 180 ? firstLine[..179] + "…" : firstLine
                });
            }
        }
        catch { }
        return list;
    }

    private object BuildDisplayCapabilities(DeviceHistoryRecord rec, List<object> findings)
    {
        var screens = Screen.AllScreens;
        Screen? matchedScreen = null;
        if (screens.Length == 1 && rec.IsConnectedNow && rec.Width > 0)
            matchedScreen = screens[0];
        else if (screens.Length > 1)
            matchedScreen = screens.FirstOrDefault(s => rec.IsPrimary == true ? s.Primary : !s.Primary) ?? screens[0];

        var modes = new List<object>();
        string activeDevName = matchedScreen?.DeviceName ?? (screens.FirstOrDefault()?.DeviceName ?? @"\\.\DISPLAY1");
        int curW = 0, curH = 0, curHz = 0;

        if (matchedScreen != null)
        {
            var curDm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettingsW(activeDevName, -1, ref curDm))
            {
                curW = (int)curDm.dmPelsWidth;
                curH = (int)curDm.dmPelsHeight;
                curHz = (int)curDm.dmDisplayFrequency;
            }

            var seen = new HashSet<string>();
            var rawModes = new List<(int W, int H, int Hz)>();
            int idx = 0;
            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            while (EnumDisplaySettingsW(activeDevName, idx++, ref dm))
            {
                if (dm.dmPelsWidth < 1280 || dm.dmPelsHeight < 720 || dm.dmBitsPerPel < 32 || dm.dmDisplayFrequency < 50)
                    continue;
                string key = $"{dm.dmPelsWidth}x{dm.dmPelsHeight}@{dm.dmDisplayFrequency}";
                if (seen.Add(key))
                    rawModes.Add(((int)dm.dmPelsWidth, (int)dm.dmPelsHeight, (int)dm.dmDisplayFrequency));
            }

            foreach (var m in rawModes.OrderByDescending(x => (long)x.W * x.H).ThenByDescending(x => x.Hz).Take(18))
            {
                modes.Add(new
                {
                    width = m.W,
                    height = m.H,
                    hz = m.Hz,
                    isCurrent = m.W == curW && m.H == curH && m.Hz == curHz,
                    label = $"{m.W} × {m.H} @ {m.Hz} Hz"
                });
            }
        }

        bool isLgTv = rec.SubType == "TV" || rec.Name.Contains("LG", StringComparison.OrdinalIgnoreCase) || rec.Name.Contains("SSCR2", StringComparison.OrdinalIgnoreCase);
        if (rec.IsConnectedNow && curHz > 0 && curHz <= 60 && !isLgTv && modes.Count > 0)
        {
            findings.Add(new
            {
                severity = "warn",
                title = $"Monitor Running at {curHz} Hz Instead of High Refresh Rate",
                detail = "A higher refresh rate mode is available in the Display Mode switcher on the Controls tab.",
                fixAction = "",
                fixLabel = ""
            });
        }

        return new
        {
            displayName = activeDevName,
            isActiveOutput = matchedScreen != null,
            currentWidth = curW,
            currentHeight = curH,
            currentHz = curHz,
            isPrimary = matchedScreen?.Primary ?? false,
            isLgTv,
            supportedModes = modes
        };
    }

    private object BuildAudioCapabilities(DeviceHistoryRecord rec, List<object> findings)
    {
        bool isCap = rec.IsCapture == true;
        int volPct = rec.VolumePct ?? 0;
        bool muted = rec.Muted == true;
        double peakPct = 0;
        int ch = 2, rate = 48000, bits = 24;
        string state = rec.StateLabel;
        var sessions = new List<object>();

        var kmCfg = _watchers.GetKeyboardMediaConfigSnapshot();
        bool wheelPinnedHere = kmCfg.WheelTargetMode == "SpecificDevice"
            && !string.IsNullOrWhiteSpace(rec.EndpointId)
            && string.Equals(kmCfg.WheelTargetDeviceId, rec.EndpointId, StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(rec.EndpointId))
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                using var dev = en.GetDevice(rec.EndpointId);
                state = dev.State.ToString();
                if (dev.State == DeviceState.Active)
                {
                    volPct = (int)Math.Round(dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                    muted = dev.AudioEndpointVolume.Mute;
                    peakPct = Math.Round(dev.AudioMeterInformation.MasterPeakValue * 100.0, 1);
                    using var ac = dev.CreateAudioClient();
                    var fmt = ac.MixFormat;
                    ch = fmt.Channels;
                    rate = fmt.SampleRate;
                    bits = fmt.BitsPerSample;

                    if (!isCap)
                    {
                        var sm = dev.AudioSessionManager.Sessions;
                        for (int i = 0; i < sm.Count; i++)
                        {
                            var s = sm[i];
                            int pid = (int)s.GetProcessID;
                            if (pid <= 0 || s.IsSystemSoundsSession) continue;
                            string pName = $"PID {pid}";
                            try { using var p = Process.GetProcessById(pid); pName = p.ProcessName; } catch { continue; }
                            bool sMuted = s.SimpleAudioVolume.Mute;
                            int sVol = (int)Math.Round(s.SimpleAudioVolume.Volume * 100);
                            double sPeak = Math.Round(s.AudioMeterInformation.MasterPeakValue * 100.0, 1);
                            sessions.Add(new { pid, name = pName, volumePct = sVol, muted = sMuted, peakPct = sPeak });
                        }
                    }
                }
            }
            catch { }
        }

        if (rec.IsConnectedNow && (muted || volPct == 0))
        {
            findings.Add(new
            {
                severity = "warn",
                title = muted ? "Audio Endpoint Is Currently Muted" : "Audio Endpoint Volume Is at 0%",
                detail = "No sound will be heard from this device until it is unmuted and raised above 0%.",
                fixAction = "audio_fix_silent",
                fixLabel = "1-Click Unmute & Restore Audio"
            });
        }
        else if (sessions.Any(s => JsonSerializer.SerializeToNode(s)?["muted"]?.GetValue<bool>() == true))
        {
            findings.Add(new
            {
                severity = "warn",
                title = "One or More App Audio Sessions on This Output Are Muted",
                detail = "An individual application is muted inside Windows Volume Mixer on this output.",
                fixAction = "audio_fix_silent",
                fixLabel = "Unmute All App Sessions"
            });
        }

        return new
        {
            endpointId = rec.EndpointId ?? "",
            isCapture = isCap,
            state,
            volumePct = volPct,
            muted,
            peakPct,
            channels = ch,
            sampleRate = rate,
            bitsPerSample = bits,
            formatLabel = $"{ch}ch • {bits}-bit • {rate} Hz",
            wheelPinnedHere,
            appSessions = sessions
        };
    }

    private object BuildControllerCapabilities(DeviceHistoryRecord rec, List<object> findings)
    {
        var live = PollLiveControllerTelemetry();
        bool ds4Running = ActiveProcessSnapshotService.IsProcessRunning("DS4Windows");
        bool hidHideInstalled = File.Exists(UniversalPlatformResolver.ResolveToolExe("hidhide-cli"));

        return new
        {
            liveXInput = live,
            ds4WindowsRunning = ds4Running,
            hidHideInstalled
        };
    }

    private object BuildPeripheralCapabilities(DeviceHistoryRecord rec, List<object> findings)
    {
        bool isKeyboard = string.Equals(rec.SubType, "Keyboard", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(rec.Name, @"(?i)(keyboard|tastatur|blackwidow|huntsman|g815|g915|wooting|keychron|k70|apex)");
        bool isMouse = string.Equals(rec.SubType, "Mouse", StringComparison.OrdinalIgnoreCase)
            || Regex.IsMatch(rec.Name, @"(?i)(mouse|maus|basilisk|deathadder|viper|superlight|g502)");

        var inputSnap = _inputTuning.ReadCurrent();
        if (isMouse && inputSnap.MouseAcceleration && rec.IsConnectedNow)
        {
            findings.Add(new
            {
                severity = "warn",
                title = "Windows Mouse Acceleration ('Enhance Pointer Precision') Is Enabled",
                detail = "Disabling OS pointer acceleration gives true 1:1 sensor tracking for FPS & action games.",
                fixAction = "input_esports_preset",
                fixLabel = "Apply 1:1 Raw Esports Input"
            });
        }

        if (isKeyboard && rec.Name.Contains("Razer", StringComparison.OrdinalIgnoreCase) && rec.IsConnectedNow)
        {
            int rz = ActiveProcessSnapshotService.CountRunningProcesses("RazerAppEngine");
            if (rz == 0 && File.Exists(UniversalPlatformResolver.ResolveToolExe("razer-engine")))
            {
                findings.Add(new
                {
                    severity = "warn",
                    title = "Razer Synapse 4 Background Helper Is Not Running",
                    detail = "Restarting RazerAppEngine restores custom multi-function roller & macro profiles.",
                    fixAction = "keyboard_heal_driver",
                    fixLabel = "Heal Razer Wheel Driver"
                });
            }
        }

        return new
        {
            isKeyboard,
            isMouse,
            inputSettings = inputSnap,
            keyboardMedia = isKeyboard ? _audioMic.GetKeyboardMediaStatus() : null,
            vendorApps = InputTuningService.DetectVendorApps()
        };
    }

    private GameMetricsOverlayService? _overlay;
    public void AttachOverlayService(GameMetricsOverlayService overlay) => _overlay = overlay;

    private async Task<object> BuildGpuCapabilitiesAsync(DeviceHistoryRecord rec, List<object> findings)
    {
        object? dash = null;
        try { dash = await _hwTv.GetLiveDashboardAsync(false); } catch { }
        var node = dash != null ? JsonSerializer.SerializeToNode(dash) : null;
        var gpuNode = node?["gpu"];
        var ovSnap = _overlay?.GetLiveSnapshot();
        var adapters = NativeGpuTelemetryReader.EnumerateAllAdapters();
        double totalVramGb = adapters.Count > 0 ? Math.Round(adapters.Max(a => a.DedicatedVramBytes) / 1073741824.0, 1) : 0;

        // Count Display TDR (Event ID 4101) in last 14 days
        int tdrCount = 0;
        try
        {
            var q = new EventLogQuery("System", PathType.LogName, "*[System[(EventID=4101) and TimeCreated[timediff(@SystemTime) <= 1209600000]]]");
            using var r = new EventLogReader(q);
            while (r.ReadEvent() is { } ev) { using (ev) tdrCount++; if (tdrCount >= 25) break; }
        }
        catch { }

        if (tdrCount > 0)
        {
            findings.Add(new
            {
                severity = "warn",
                title = $"{tdrCount} Display Driver Timeout (TDR Event 4101) Recorded in Last 14 Days",
                detail = "If games stutter or crash, clearing stale DirectX/Vulkan shader caches or switching to Stock GPU profile helps isolate unstable game shaders vs OC.",
                fixAction = "gpu_clear_shader_cache",
                fixLabel = "Clear GPU Shader Cache"
            });
        }

        bool isDiscrete = Regex.IsMatch(rec.Name, @"(?i)(RX\s*\d{3,4}|RTX\s*\d{3,4}|GTX\s*\d{3,4}|Arc\s*[AB]\d{3})");
        int coreClock = (int)Math.Round(ovSnap?.GpuClock ?? 0);
        if (coreClock <= 0 && gpuNode?["telemetry"]?["maxClockMHz"] != null)
            int.TryParse(gpuNode["telemetry"]!["maxClockMHz"]!.ToString(), out coreClock);

        return new
        {
            isDiscrete,
            tdrEventsLast14d = tdrCount,
            liveGpu = new
            {
                name = gpuNode?["name"]?.GetValue<string>() ?? rec.Name,
                profile = gpuNode?["profile"]?.GetValue<string>() ?? _hwTv.GetCurrentGpuProfile(),
                coreClockMhz = coreClock > 0 ? coreClock : (int?)null,
                tempC = ovSnap?.GpuTemp is > 0 ? Math.Round(ovSnap.GpuTemp.Value, 1) : (double?)null,
                hotSpotC = ovSnap?.GpuHotSpot is > 0 ? Math.Round(ovSnap.GpuHotSpot.Value, 1) : (double?)null,
                powerW = ovSnap?.GpuPower is > 0 ? Math.Round(ovSnap.GpuPower.Value, 1) : (double?)null,
                utilPct = ovSnap?.GpuUtil != null ? Math.Round(ovSnap.GpuUtil.Value, 0) : (double?)null,
                vramUsedGb = ovSnap != null && ovSnap.VramUsedGb > 0 ? Math.Round(ovSnap.VramUsedGb, 2) : (double?)null,
                vramTotalGb = totalVramGb > 0 ? totalVramGb : (double?)null,
                telemetry = gpuNode?["telemetry"]
            }
        };
    }

    private object BuildDriveCapabilities(DeviceHistoryRecord rec, List<object> findings)
    {
        var volumes = new List<object>();
        bool skipSleepingArchive = PcProfileManager.Current.DisableArchiveHddWake;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (UniversalPlatformResolver.ShouldSkipSleepingStorage(d.Name)) continue;
                if (!d.IsReady) continue;
                double totalGb = Math.Round(d.TotalSize / 1073741824.0, 1);
                double freeGb = Math.Round(d.AvailableFreeSpace / 1073741824.0, 1);
                double usedPct = totalGb > 0 ? Math.Round(((totalGb - freeGb) / totalGb) * 100.0, 1) : 0;
                volumes.Add(new
                {
                    root = d.Name,
                    label = d.VolumeLabel,
                    format = d.DriveFormat,
                    driveType = d.DriveType.ToString(),
                    totalGb,
                    freeGb,
                    usedPct
                });
                if (freeGb < 25 && totalGb > 100)
                {
                    findings.Add(new
                    {
                        severity = "warn",
                        title = $"Low Free Disk Space on {d.Name} ({freeGb} GB free of {totalGb} GB)",
                        detail = "NVMe and SATA SSDs need ~5–10% free space for wear-leveling and high sustained write speeds.",
                        fixAction = "",
                        fixLabel = ""
                    });
                }
            }
            catch { }
        }

        return new
        {
            busType = rec.Connection,
            volumes
        };
    }

    private object BuildNetworkCapabilities(DeviceHistoryRecord rec, List<object> findings)
    {
        var ni = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => string.Equals(n.Id, rec.HardwareId, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(n.Description, rec.Name, StringComparison.OrdinalIgnoreCase));

        if (ni == null)
            return new { found = false };

        var props = ni.GetIPProperties();
        var stats = ni.GetIPStatistics();
        var ipv4 = props.UnicastAddresses
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString())
            .ToList();
        var ipv6 = props.UnicastAddresses
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal)
            .Select(a => a.Address.ToString())
            .ToList();
        var gateways = props.GatewayAddresses.Select(g => g.Address.ToString()).Where(g => g != "0.0.0.0").ToList();
        var dns = props.DnsAddresses.Select(d => d.ToString()).ToList();
        long spdMbps = ni.Speed > 0 && ni.Speed < 1_000_000_000_000L ? ni.Speed / 1_000_000L : 0;

        if (ni.OperationalStatus == OperationalStatus.Up && ipv4.Count == 0 && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        {
            findings.Add(new
            {
                severity = "error",
                title = "Adapter Is Up With No IPv4 Address Assigned",
                detail = "DHCP or static IPv4 routing may be stalled on this interface.",
                fixAction = "net_flush_dns",
                fixLabel = "Flush DNS & Test Route"
            });
        }

        return new
        {
            found = true,
            interfaceName = ni.Name,
            status = ni.OperationalStatus.ToString(),
            speedMbps = spdMbps,
            macAddress = string.Join(":", ni.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2"))),
            ipv4,
            ipv6,
            gateways,
            dns,
            bytesReceivedMb = Math.Round(stats.BytesReceived / 1048576.0, 1),
            bytesSentMb = Math.Round(stats.BytesSent / 1048576.0, 1),
            inErrors = stats.IncomingPacketsWithErrors,
            outErrors = stats.OutgoingPacketsWithErrors,
            discards = stats.IncomingPacketsDiscarded + stats.OutgoingPacketsDiscarded
        };
    }

    // =========================================================================
    // ACTION EXECUTOR HELPERS
    // =========================================================================
    private object ApplyDisplayResolutionAndRefresh(string displayName, int width, int height, int hz)
    {
        if (width < 800 || height < 600 || hz < 30)
            return new { ok = false, message = "Invalid resolution or refresh rate." };

        string dev = string.IsNullOrWhiteSpace(displayName) ? (Screen.PrimaryScreen?.DeviceName ?? @"\\.\DISPLAY1") : displayName;
        var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
        if (!EnumDisplaySettingsW(dev, -1, ref dm))
            return new { ok = false, message = $"Could not query active mode on {dev}." };

        dm.dmPelsWidth = (uint)width;
        dm.dmPelsHeight = (uint)height;
        dm.dmDisplayFrequency = (uint)hz;
        dm.dmFields = 0x00080000u | 0x00100000u | 0x00400000u; // DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFREQUENCY

        UniversalAutoOptimizerService.NotifyIntentionalDisplayModeChangeGlobal(60);
        int res = ChangeDisplaySettingsExW(dev, ref dm, IntPtr.Zero, 0x00000001u, IntPtr.Zero); // CDS_UPDATEREGISTRY
        bool ok = res == 0; // DISP_CHANGE_SUCCESSFUL
        string msg = ok
            ? $"Switched {dev} to {width}×{height} @ {hz} Hz live!"
            : $"Windows display driver rejected {width}×{height} @ {hz} Hz (code {res}).";
        _runner.Log("Display Control", msg, null, !ok);
        return new { ok, code = res, message = msg };
    }

    private object FixSilentOrStuckAudioDevice(DeviceHistoryRecord? rec)
    {
        try
        {
            _audioMic.EnsureRealtekMultiStreamEnabled(force: true);
            using var en = new MMDeviceEnumerator();
            MMDevice? dev = null;
            if (!string.IsNullOrWhiteSpace(rec?.EndpointId))
                try { dev = en.GetDevice(rec.EndpointId); } catch { }
            dev ??= en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

            using (dev)
            {
                if (dev.State != DeviceState.Active)
                    return new { ok = false, message = $"'{dev.FriendlyName}' is currently {dev.State} in Windows (plug in the jack/cable or enable it in Windows Sound)." };

                bool wasMuted = dev.AudioEndpointVolume.Mute;
                float prevVol = dev.AudioEndpointVolume.MasterVolumeLevelScalar;
                if (wasMuted) dev.AudioEndpointVolume.Mute = false;
                if (prevVol < 0.08f) dev.AudioEndpointVolume.MasterVolumeLevelScalar = 0.35f;

                int unmutedApps = 0;
                if (rec?.IsCapture != true)
                {
                    var sm = dev.AudioSessionManager.Sessions;
                    for (int i = 0; i < sm.Count; i++)
                    {
                        var s = sm[i];
                        if (s.SimpleAudioVolume.Mute) { s.SimpleAudioVolume.Mute = false; unmutedApps++; }
                        if (s.SimpleAudioVolume.Volume < 0.05f) s.SimpleAudioVolume.Volume = 1.0f;
                    }
                }

                int newPct = (int)Math.Round(dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                string msg = $"Healed '{dev.FriendlyName}': Unmuted endpoint ({newPct}%), unmuted {unmutedApps} app session(s), and verified Realtek MultiStream.";
                _runner.Log("Audio Troubleshooter", msg);
                return new { ok = true, volumePct = newPct, unmutedApps, message = msg };
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Audio self-heal failed: {ex.Message}" };
        }
    }

    private async Task<object> PulseControllerRumbleAsync(uint slot, string motor)
    {
        if (XInputGetState(slot, out _) != 0)
            return new { ok = false, message = $"No XInput controller connected on Slot #{slot + 1}." };

        var vib = new XINPUT_VIBRATION
        {
            wLeftMotorSpeed = motor is "left" or "both" ? (ushort)38000 : (ushort)0,
            wRightMotorSpeed = motor is "right" or "both" ? (ushort)42000 : (ushort)0
        };
        XInputSetState(slot, ref vib);
        await Task.Delay(380).ConfigureAwait(false);
        var off = new XINPUT_VIBRATION();
        XInputSetState(slot, ref off);
        return new { ok = true, message = $"Pulsed {motor.ToUpperInvariant()} rumble motor(s) on Controller Slot #{slot + 1}!" };
    }

    private async Task<object> RunSafeReadBenchmarkAsync(string driveRoot)
    {
        try
        {
            string root = string.IsNullOrWhiteSpace(driveRoot) ? UniversalPlatformResolver.SystemDriveRoot : driveRoot;
            if (!Directory.Exists(root)) return new { ok = false, message = $"Drive {root} is not mounted." };

            // Pick an existing >= 32 MB file on that volume for a 100% zero-write, zero-SSD-wear sequential read benchmark!
            FileInfo? bestFile = null;
            var candidateDirs = new List<string> { root };
            foreach (var sub in new[] { "films", "Games", "SteamLibrary", "Program Files", "Windows\\System32", "Users" })
            {
                string p = Path.Combine(root, sub);
                if (Directory.Exists(p)) candidateDirs.Add(p);
            }

            foreach (var dir in candidateDirs)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly).Take(40))
                    {
                        var fi = new FileInfo(f);
                        if (fi.Length >= 32 * 1024 * 1024 && (bestFile == null || fi.Length > bestFile.Length))
                        {
                            bestFile = fi;
                            if (fi.Length >= 192 * 1024 * 1024) break;
                        }
                    }
                    if (bestFile != null && bestFile.Length >= 128 * 1024 * 1024) break;
                }
                catch { }
            }

            if (bestFile == null)
                return new { ok = false, message = $"No large sample file (>=32 MB) found on {root} for zero-write read benchmark." };

            long maxBytes = Math.Min(bestFile.Length, 256L * 1024 * 1024);
            byte[] buf = new byte[1024 * 1024];
            long totalRead = 0;
            var sw = Stopwatch.StartNew();
            await using (var fs = new FileStream(bestFile.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 1024, FileOptions.SequentialScan))
            {
                while (totalRead < maxBytes)
                {
                    int toRead = (int)Math.Min(buf.Length, maxBytes - totalRead);
                    int r = await fs.ReadAsync(buf.AsMemory(0, toRead)).ConfigureAwait(false);
                    if (r <= 0) break;
                    totalRead += r;
                }
            }
            sw.Stop();
            double sec = Math.Max(0.005, sw.Elapsed.TotalSeconds);
            double mbps = Math.Round((totalRead / 1048576.0) / sec, 1);
            string msg = $"Sequential Read on {root}: {mbps} MB/s ({Math.Round(totalRead / 1048576.0, 0)} MB read in {sw.ElapsedMilliseconds} ms, zero SSD wear).";
            _runner.Log("Drive Benchmark", msg);
            return new { ok = true, readMbPerSec = mbps, sampleMb = Math.Round(totalRead / 1048576.0, 0), elapsedMs = sw.ElapsedMilliseconds, message = msg };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Read benchmark failed: {ex.Message}" };
        }
    }

    private async Task<object> RunNetworkLatencyAndDnsDiagnosticsAsync(DeviceHistoryRecord? rec)
    {
        var targets = new List<(string Label, string Host)>();
        var ni = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => rec != null && (string.Equals(n.Id, rec.HardwareId, StringComparison.OrdinalIgnoreCase) || string.Equals(n.Description, rec.Name, StringComparison.OrdinalIgnoreCase)))
            ?? NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback);

        var gw = ni?.GetIPProperties().GatewayAddresses.Select(g => g.Address.ToString()).FirstOrDefault(g => g != "0.0.0.0" && !g.Contains(':'));
        if (!string.IsNullOrWhiteSpace(gw)) targets.Add(("Router Gateway", gw));
        targets.Add(("Cloudflare 1.1.1.1", "1.1.1.1"));
        targets.Add(("Google 8.8.8.8", "8.8.8.8"));

        var results = new List<object>();
        foreach (var (lbl, host) in targets)
        {
            var rtts = new List<long>();
            int lost = 0;
            using var ping = new Ping();
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    var rep = await ping.SendPingAsync(host, 1200).ConfigureAwait(false);
                    if (rep.Status == IPStatus.Success) rtts.Add(rep.RoundtripTime);
                    else lost++;
                }
                catch { lost++; }
            }
            double avg = rtts.Count > 0 ? Math.Round(rtts.Average(), 1) : -1;
            long jitter = rtts.Count >= 2 ? (rtts.Max() - rtts.Min()) : 0;
            results.Add(new { target = lbl, host, reachable = rtts.Count > 0, avgMs = avg, jitterMs = jitter, lossPct = (int)Math.Round(lost * 100.0 / 3.0) });
        }

        double dnsMs = -1;
        bool dnsOk = false;
        try
        {
            var sw = Stopwatch.StartNew();
            var addrs = await Dns.GetHostAddressesAsync("one.one.one.one").ConfigureAwait(false);
            sw.Stop();
            dnsOk = addrs.Length > 0;
            dnsMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
        }
        catch { }

        var cf = results.Skip(targets.Count > 2 ? 1 : 0).FirstOrDefault();
        var cfNode = cf != null ? JsonSerializer.SerializeToNode(cf) : null;
        double cfMs = cfNode?["avgMs"]?.GetValue<double>() ?? -1;
        string summary = $"Internet Ping: {(cfMs >= 0 ? cfMs + " ms" : "Offline")} • DNS Lookup: {(dnsOk ? dnsMs + " ms" : "FAILED")}";
        _runner.Log("Network Diagnostics", summary);
        return new { ok = true, dnsOk, dnsMs, pings = results, message = summary };
    }

    private async Task<object> RunPnpUtilActionAsync(string[] args, string logTitle)
    {
        string pnpExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");
        var direct = await _runner.RunProcessAsync(pnpExe, args, 12000, null, false, logTitle);
        if (direct.Ok)
        {
            _devices.GetAllDevicesAndHistory(forceRescan: true);
            return new { ok = true, message = $"{logTitle} succeeded!" };
        }

        // PnP enable/disable/restart requires UAC elevation when UCC runs in standard non-admin gaming mode
        string psArgs = string.Join(" ", args.Select(a => $"'{a.Replace("'", "''")}'"));
        var elev = await RunElevatedOrDirectPsAsync($"& pnputil.exe {psArgs}; if ($LASTEXITCODE -ne 0) {{ exit $LASTEXITCODE }}", logTitle);
        _devices.GetAllDevicesAndHistory(forceRescan: true);
        return new { ok = elev.Ok, message = elev.Message };
    }

    private async Task<(bool Ok, string Message)> RunElevatedOrDirectPsAsync(string psBody, string label)
    {
        var direct = await _runner.RunPsCommandAsync(psBody, 15000, false, label);
        if (direct.Ok) return (true, $"{label} completed.");

        string tmpPs1 = Path.Combine(Path.GetTempPath(), $"ucc_dev_{Guid.NewGuid():N}.ps1");
        try
        {
            await File.WriteAllTextAsync(tmpPs1, psBody, new UTF8Encoding(false));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{tmpPs1}\"",
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p == null) return (false, $"Could not start elevated helper for {label}.");
            await p.WaitForExitAsync().ConfigureAwait(false);
            bool ok = p.ExitCode == 0;
            _runner.Log("Device Control", $"{label} -> exit {p.ExitCode}", null, !ok);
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
