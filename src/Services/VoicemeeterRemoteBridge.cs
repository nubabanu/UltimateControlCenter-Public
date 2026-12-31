using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

/// <summary>
/// Tool #19 — Native VoicemeeterRemote64.dll C-API Dynamic Bridge.
/// Dynamically binds VoicemeeterRemote64.dll via NativeLibrary.TryLoad + NativeLibrary.TryGetExport
/// (StdCall calling convention) from Voicemeeter's install directory without static DLL lock-in.
/// Crucially avoids calling VBVMR_Login() during passive status polling unless a voicemeeter* process
/// is already running, preventing VBVMR_Login() from auto-launching Voicemeeter unexpectedly.
/// </summary>
public sealed class VoicemeeterRemoteBridge : IDisposable
{
    private const string VoicemeeterUninstallSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:Voicemeeter {17359A74-1236-5467}";

    private static readonly string[] KnownVoicemeeterProcessStems =
    {
        "voicemeeter",
        "voicemeeterpro",
        "voicemeeter8",
        "voicemeeter8x64",
        "voicemeeter_x64",
        "voicemeeterpro_x64"
    };

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrLoginDel();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrLogoutDel();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrGetVoicemeeterTypeDel(out int pType);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrIsParametersDirtyDel();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrGetParameterFloatDel([MarshalAs(UnmanagedType.LPStr)] string szParamName, out float pValue);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrGetParameterStringADel([MarshalAs(UnmanagedType.LPStr)] string szParamName, IntPtr szString);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrSetParameterFloatDel([MarshalAs(UnmanagedType.LPStr)] string szParamName, float value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrSetParametersDel([MarshalAs(UnmanagedType.LPStr)] string szParamScript);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int VbvmrGetLevelDel(int nType, int nuChannel, out float pValue);

    private readonly Lock _sync = new();
    private IntPtr _dllHandle;
    private string _loadedDllPath = "";
    private bool _loggedIn;
    private bool _disposed;

    private VbvmrLoginDel? _fnLogin;
    private VbvmrLogoutDel? _fnLogout;
    private VbvmrGetVoicemeeterTypeDel? _fnGetVoicemeeterType;
    private VbvmrIsParametersDirtyDel? _fnIsParametersDirty;
    private VbvmrGetParameterFloatDel? _fnGetParameterFloat;
    private VbvmrGetParameterStringADel? _fnGetParameterStringA;
    private VbvmrSetParameterFloatDel? _fnSetParameterFloat;
    private VbvmrSetParametersDel? _fnSetParameters;
    private VbvmrGetLevelDel? _fnGetLevel;

    /// <summary>
    /// Locates VoicemeeterRemote64.dll via the official VB:Voicemeeter Uninstall registry key,
    /// ProgramFiles(x86)\VB\Voicemeeter, and ProgramFiles\VB\Voicemeeter.
    /// </summary>
    public static string? ResolveVoicemeeterDllPath()
    {
        string dllName = Environment.Is64BitProcess ? "VoicemeeterRemote64.dll" : "VoicemeeterRemote.dll";

        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var sk = baseKey.OpenSubKey(VoicemeeterUninstallSubKey);
                    if (sk == null) continue;

                    foreach (var valueName in new[] { "InstallLocation", "UninstallString", "DisplayIcon" })
                    {
                        string? raw = sk.GetValue(valueName)?.ToString();
                        string? dir = ExtractDirectoryFromRegistryPath(raw);
                        if (!string.IsNullOrWhiteSpace(dir))
                        {
                            string candidate = Path.Combine(dir, dllName);
                            if (File.Exists(candidate))
                                return candidate;
                        }
                    }
                }
                catch { }
            }
        }

        string pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(pfx86))
        {
            string candX86 = Path.Combine(pfx86, "VB", "Voicemeeter", dllName);
            if (File.Exists(candX86)) return candX86;
        }

        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(pf))
        {
            string candX64 = Path.Combine(pf, "VB", "Voicemeeter", dllName);
            if (File.Exists(candX64)) return candX64;
        }

        return null;
    }

    private static string? ExtractDirectoryFromRegistryPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.StartsWith('"'))
        {
            int endQuote = s.IndexOf('"', 1);
            if (endQuote > 1)
                s = s[1..endQuote];
        }
        else
        {
            int comma = s.IndexOf(',');
            if (comma > 0) s = s[..comma];
            int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0) s = s[..(exeIdx + 4)];
        }

        s = s.Trim().Trim('"');
        if (Directory.Exists(s)) return s;
        if (File.Exists(s)) return Path.GetDirectoryName(s);
        string? parent = Path.GetDirectoryName(s);
        return !string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent) ? parent : null;
    }

    public static bool IsVoicemeeterProcessRunning()
    {
        if (ActiveProcessSnapshotService.AnyProcessRunning(800, KnownVoicemeeterProcessStems))
            return true;

        try
        {
            var snap = ActiveProcessSnapshotService.Shared.GetSnapshot(800);
            return snap.Stems.Any(s => s.StartsWith("voicemeeter", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static string DetectInstalledEditionFromDirectory(string? dllPath)
    {
        if (string.IsNullOrWhiteSpace(dllPath)) return "None";
        string? dir = Path.GetDirectoryName(dllPath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return "Standard";

        if (File.Exists(Path.Combine(dir, "voicemeeter8x64.exe")) || File.Exists(Path.Combine(dir, "voicemeeter8.exe")))
            return "Potato";
        if (File.Exists(Path.Combine(dir, "voicemeeterpro_x64.exe")) || File.Exists(Path.Combine(dir, "voicemeeterpro.exe")))
            return "Banana";
        if (File.Exists(Path.Combine(dir, "voicemeeter_x64.exe")) || File.Exists(Path.Combine(dir, "voicemeeter.exe")))
            return "Standard";
        return "Standard";
    }

    public static (string Edition, int TotalStrips, int HardwareStrips, int TotalBuses) MapVoicemeeterEdition(int vmType, string fallbackEdition = "Standard")
    {
        return vmType switch
        {
            1 => ("Standard", 3, 2, 2),
            2 => ("Banana", 5, 3, 5),
            3 => ("Potato", 8, 5, 8),
            _ => fallbackEdition switch
            {
                "Potato" => ("Potato", 8, 5, 8),
                "Banana" => ("Banana", 5, 3, 5),
                _ => ("Standard", 3, 2, 2)
            }
        };
    }

    private bool EnsureDllBoundLocked(out string? dllPath, out string error)
    {
        error = "";
        dllPath = ResolveVoicemeeterDllPath();
        if (_dllHandle != IntPtr.Zero && _fnLogin != null)
        {
            dllPath = _loadedDllPath;
            return true;
        }

        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
        {
            error = "VoicemeeterRemote64.dll was not found on this PC.";
            return false;
        }

        if (!NativeLibrary.TryLoad(dllPath, out IntPtr handle) || handle == IntPtr.Zero)
        {
            error = "Failed to load VoicemeeterRemote64.dll via NativeLibrary.TryLoad.";
            return false;
        }

        if (!TryBind(handle, "VBVMR_Login", out _fnLogin)
            || !TryBind(handle, "VBVMR_Logout", out _fnLogout)
            || !TryBind(handle, "VBVMR_GetVoicemeeterType", out _fnGetVoicemeeterType)
            || !TryBind(handle, "VBVMR_IsParametersDirty", out _fnIsParametersDirty)
            || !TryBind(handle, "VBVMR_GetParameterFloat", out _fnGetParameterFloat)
            || !TryBind(handle, "VBVMR_GetParameterStringA", out _fnGetParameterStringA)
            || !TryBind(handle, "VBVMR_SetParameterFloat", out _fnSetParameterFloat)
            || !TryBind(handle, "VBVMR_SetParameters", out _fnSetParameters)
            || !TryBind(handle, "VBVMR_GetLevel", out _fnGetLevel))
        {
            NativeLibrary.Free(handle);
            error = "VoicemeeterRemote64.dll is missing one or more required VBVMR_* C-API exports.";
            return false;
        }

        _dllHandle = handle;
        _loadedDllPath = dllPath;
        return true;
    }

    private static bool TryBind<TDelegate>(IntPtr handle, string exportName, out TDelegate? fn) where TDelegate : Delegate
    {
        fn = null;
        if (!NativeLibrary.TryGetExport(handle, exportName, out IntPtr addr) || addr == IntPtr.Zero)
            return false;
        fn = Marshal.GetDelegateForFunctionPointer<TDelegate>(addr);
        return fn != null;
    }

    private bool EnsureLoggedInLocked(bool allowAutoLaunch, out string error)
    {
        error = "";
        if (!EnsureDllBoundLocked(out _, out error))
            return false;

        bool runningNow = IsVoicemeeterProcessRunning();
        if (!runningNow && !allowAutoLaunch)
        {
            if (_loggedIn)
            {
                try { _fnLogout?.Invoke(); } catch { }
                _loggedIn = false;
            }
            error = "Voicemeeter is not currently running.";
            return false;
        }

        if (_loggedIn)
            return true;

        int rc = _fnLogin!();
        // rc == 0: OK (Voicemeeter running), rc == 1: OK (Voicemeeter auto-launched), rc == -2: already logged in
        if (rc is 0 or 1 or -2)
        {
            _loggedIn = true;
            if (rc == 1)
                Thread.Sleep(350);
            try { _fnIsParametersDirty?.Invoke(); } catch { }
            return true;
        }

        error = $"VBVMR_Login returned error code {rc}.";
        return false;
    }

    private float GetFloatLocked(string paramName, float fallback = 0f)
    {
        if (_fnGetParameterFloat == null) return fallback;
        try
        {
            return _fnGetParameterFloat(paramName, out float val) == 0 ? val : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private string GetStringALocked(string paramName)
    {
        if (_fnGetParameterStringA == null) return "";
        IntPtr buf = Marshal.AllocHGlobal(512);
        try
        {
            Marshal.WriteByte(buf, 0, 0);
            int rc = _fnGetParameterStringA(paramName, buf);
            if (rc != 0) return "";
            return (Marshal.PtrToStringAnsi(buf) ?? "").Trim();
        }
        catch
        {
            return "";
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private float GetInputPeakLocked(int stripIndex, int hwStrips, bool rightChannel)
    {
        if (_fnGetLevel == null) return 0f;
        int baseCh = stripIndex < hwStrips
            ? stripIndex * 2
            : (hwStrips * 2) + ((stripIndex - hwStrips) * 8);
        int ch = rightChannel ? baseCh + 1 : baseCh;
        try
        {
            return _fnGetLevel(1, ch, out float val) == 0 && float.IsFinite(val) ? Math.Max(0f, val) : 0f;
        }
        catch
        {
            return 0f;
        }
    }

    private float GetBusPeakLocked(int busIndex, bool rightChannel)
    {
        if (_fnGetLevel == null) return 0f;
        int ch = (busIndex * 8) + (rightChannel ? 1 : 0);
        try
        {
            return _fnGetLevel(3, ch, out float val) == 0 && float.IsFinite(val) ? Math.Max(0f, val) : 0f;
        }
        catch
        {
            return 0f;
        }
    }

    private static string DefaultStripLabel(string edition, int index, int hwStrips)
    {
        if (index < hwStrips)
            return $"Hardware Input {index + 1}";
        int vIdx = index - hwStrips;
        return (edition, vIdx) switch
        {
            (_, 0) => "Voicemeeter VAIO",
            (_, 1) => "Voicemeeter AUX",
            (_, 2) => "Voicemeeter VAIO3",
            _ => $"Virtual Input {vIdx + 1}"
        };
    }

    private static string DefaultBusLabel(string edition, int index)
    {
        return edition switch
        {
            "Standard" => index == 0 ? "A1" : "B1",
            "Banana" => index < 3 ? $"A{index + 1}" : $"B{index - 2}",
            "Potato" => index < 5 ? $"A{index + 1}" : $"B{index - 4}",
            _ => $"Bus {index + 1}"
        };
    }

    /// <summary>
    /// Reads a complete live Voicemeeter mixer snapshot without auto-launching Voicemeeter if closed.
    /// </summary>
    public object GetMixerSnapshot()
    {
        if (PcProfileManager.PortableIsolatedMode)
        {
            return new
            {
                ok = true,
                installed = false,
                dllFound = false,
                running = false,
                edition = "None",
                stripCount = 0,
                busCount = 0,
                strips = Array.Empty<object>(),
                buses = Array.Empty<object>()
            };
        }

        string? dllPath = ResolveVoicemeeterDllPath();
        bool dllFound = !string.IsNullOrWhiteSpace(dllPath) && File.Exists(dllPath);
        bool installed = dllFound;
        string fallbackEdition = dllFound ? DetectInstalledEditionFromDirectory(dllPath) : "None";
        bool running = IsVoicemeeterProcessRunning();

        if (!dllFound || !running)
        {
            lock (_sync)
            {
                if (!running && _loggedIn)
                {
                    try { _fnLogout?.Invoke(); } catch { }
                    _loggedIn = false;
                }
            }

            var (offlineEd, offlineStrips, _, offlineBuses) = dllFound
                ? MapVoicemeeterEdition(0, fallbackEdition)
                : ("None", 0, 0, 0);

            return new
            {
                ok = true,
                installed,
                dllFound,
                dllPath = dllPath ?? "",
                running = false,
                edition = offlineEd,
                stripCount = dllFound ? offlineStrips : 0,
                busCount = dllFound ? offlineBuses : 0,
                strips = Array.Empty<object>(),
                buses = Array.Empty<object>()
            };
        }

        lock (_sync)
        {
            if (!EnsureLoggedInLocked(allowAutoLaunch: false, out string err))
            {
                return new
                {
                    ok = false,
                    installed,
                    dllFound,
                    dllPath = dllPath ?? "",
                    running = false,
                    edition = fallbackEdition,
                    stripCount = 0,
                    busCount = 0,
                    strips = Array.Empty<object>(),
                    buses = Array.Empty<object>(),
                    message = err
                };
            }

            // Refresh Voicemeeter's internal client parameter snapshot before reading floats/strings
            try
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    if (_fnIsParametersDirty!() <= 0) break;
                }
            }
            catch { }

            int vmType = 0;
            try { _fnGetVoicemeeterType!(out vmType); } catch { }
            var (edition, stripCount, hwStrips, busCount) = MapVoicemeeterEdition(vmType, fallbackEdition);

            var strips = new List<object>(stripCount);
            for (int i = 0; i < stripCount; i++)
            {
                string customLabel = GetStringALocked($"Strip[{i}].Label");
                string label = string.IsNullOrWhiteSpace(customLabel)
                    ? DefaultStripLabel(edition, i, hwStrips)
                    : customLabel;

                bool a1 = GetFloatLocked($"Strip[{i}].A1") >= 0.5f;
                bool a2 = edition != "Standard" ? GetFloatLocked($"Strip[{i}].A2") >= 0.5f : GetFloatLocked($"Strip[{i}].A2") >= 0.5f;
                bool a3 = busCount >= 5 && GetFloatLocked($"Strip[{i}].A3") >= 0.5f;
                bool b1 = GetFloatLocked($"Strip[{i}].B1") >= 0.5f;
                bool b2 = busCount >= 5 && GetFloatLocked($"Strip[{i}].B2") >= 0.5f;

                strips.Add(new
                {
                    index = i,
                    isHardware = i < hwStrips,
                    label,
                    mute = GetFloatLocked($"Strip[{i}].Mute") >= 0.5f,
                    solo = GetFloatLocked($"Strip[{i}].Solo") >= 0.5f,
                    mono = GetFloatLocked($"Strip[{i}].Mono") >= 0.5f,
                    gainDb = Math.Round(GetFloatLocked($"Strip[{i}].Gain"), 1),
                    gate = Math.Round(GetFloatLocked($"Strip[{i}].Gate"), 1),
                    comp = Math.Round(GetFloatLocked($"Strip[{i}].Comp"), 1),
                    a1,
                    a2,
                    a3,
                    b1,
                    b2,
                    peakLeft = Math.Round(GetInputPeakLocked(i, hwStrips, rightChannel: false), 4),
                    peakRight = Math.Round(GetInputPeakLocked(i, hwStrips, rightChannel: true), 4)
                });
            }

            var buses = new List<object>(busCount);
            for (int b = 0; b < busCount; b++)
            {
                string customBusLabel = GetStringALocked($"Bus[{b}].Label");
                string busRole = DefaultBusLabel(edition, b);
                string label = string.IsNullOrWhiteSpace(customBusLabel)
                    ? busRole
                    : $"{busRole} ({customBusLabel})";

                buses.Add(new
                {
                    index = b,
                    busCode = busRole,
                    label,
                    mute = GetFloatLocked($"Bus[{b}].Mute") >= 0.5f,
                    eqOn = GetFloatLocked($"Bus[{b}].EQ.on") >= 0.5f,
                    gainDb = Math.Round(GetFloatLocked($"Bus[{b}].Gain"), 1),
                    peakLeft = Math.Round(GetBusPeakLocked(b, rightChannel: false), 4),
                    peakRight = Math.Round(GetBusPeakLocked(b, rightChannel: true), 4)
                });
            }

            return new
            {
                ok = true,
                installed = true,
                dllFound = true,
                dllPath = _loadedDllPath,
                running = true,
                edition,
                stripCount,
                busCount,
                strips,
                buses
            };
        }
    }

    /// <summary>
    /// Executes a Voicemeeter parameter script via VBVMR_SetParameters (e.g. "Strip[0].Mute=1; Strip[0].Gain=-3.0;").
    /// Only allowed when explicitly triggered by the user/API.
    /// </summary>
    public (bool Ok, int ReturnCode, string Message) ExecuteScript(string script, bool allowAutoLaunch = true)
    {
        if (string.IsNullOrWhiteSpace(script))
            return (false, -3, "Voicemeeter parameter script cannot be empty.");

        string trimmed = script.Trim();
        if (trimmed.Length > 4096)
            return (false, -4, "Voicemeeter parameter script exceeds 4096-byte safety limit.");

        lock (_sync)
        {
            if (!EnsureLoggedInLocked(allowAutoLaunch, out string err))
                return (false, -1, err);

            int rc = _fnSetParameters!(trimmed);
            if (rc == 0)
            {
                Thread.Sleep(25);
                try { _fnIsParametersDirty?.Invoke(); } catch { }
                return (true, 0, "Applied Voicemeeter script live via VoicemeeterRemote64.dll.");
            }
            if (rc > 0)
                return (false, rc, $"Voicemeeter script syntax error on line {rc}.");
            return (false, rc, $"VBVMR_SetParameters failed with code {rc}.");
        }
    }

    public (bool Ok, int ReturnCode, string Message) SetParameterFloat(string parameterName, float value, bool allowAutoLaunch = false)
    {
        if (string.IsNullOrWhiteSpace(parameterName))
            return (false, -3, "Parameter name is required.");

        lock (_sync)
        {
            if (!EnsureLoggedInLocked(allowAutoLaunch, out string err))
                return (false, -1, err);

            int rc = _fnSetParameterFloat!(parameterName.Trim(), value);
            if (rc == 0)
            {
                Thread.Sleep(20);
                try { _fnIsParametersDirty?.Invoke(); } catch { }
                return (true, 0, $"Set {parameterName.Trim()} = {value:0.00}.");
            }
            return (false, rc, $"VBVMR_SetParameterFloat('{parameterName}') returned {rc}.");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (_loggedIn && _fnLogout != null)
            {
                try { _fnLogout(); } catch { }
                _loggedIn = false;
            }
            if (_dllHandle != IntPtr.Zero)
            {
                try { NativeLibrary.Free(_dllHandle); } catch { }
                _dllHandle = IntPtr.Zero;
            }
        }
    }
}
