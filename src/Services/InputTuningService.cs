using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class InputSettingsSnapshot
{
    public int MouseSpeed { get; set; } = 10;              // 1..20 (10 = true 1:1)
    public bool MouseAcceleration { get; set; } = false;   // Enhance Pointer Precision
    public bool SwapMouseButtons { get; set; } = false;    // Left-handed swap
    public int DoubleClickMs { get; set; } = 500;          // 200..900
    public int WheelScrollLines { get; set; } = 3;         // 1..20
    public int MouseTrails { get; set; } = 0;              // 0 = off, 2..10
    public bool HidePointerTyping { get; set; } = true;

    public int KeyboardDelay { get; set; } = 1;            // 0 (shortest) .. 3 (longest)
    public int KeyboardSpeed { get; set; } = 31;           // 0 (slow) .. 31 (fastest)
    public int CursorBlinkMs { get; set; } = 530;          // 200..1200
    public bool StickyKeysHotkey { get; set; } = false;    // 5x Shift popup
    public bool FilterKeysHotkey { get; set; } = false;    // 8s Right Shift popup
    public bool ToggleKeysHotkey { get; set; } = false;    // 5s NumLock popup
}

public sealed class InputTuningService
{
    private readonly ProcessRunner _runner;
    private readonly string _backupPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "input-settings-backup.json");

    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;
    private const uint SPIF_BOTH = SPIF_UPDATEINIFILE | SPIF_SENDCHANGE;

    private const uint SPI_GETMOUSE = 0x0003;
    private const uint SPI_SETMOUSE = 0x0004;
    private const uint SPI_GETKEYBOARDSPEED = 0x000A;
    private const uint SPI_SETKEYBOARDSPEED = 0x000B;
    private const uint SPI_GETKEYBOARDDELAY = 0x0016;
    private const uint SPI_SETKEYBOARDDELAY = 0x0017;
    private const uint SPI_GETMOUSETRAILS = 0x005E;
    private const uint SPI_SETMOUSETRAILS = 0x005D;
    private const uint SPI_GETWHEELSCROLLLINES = 0x0068;
    private const uint SPI_SETWHEELSCROLLLINES = 0x0069;
    private const uint SPI_GETMOUSESPEED = 0x0070;
    private const uint SPI_SETMOUSESPEED = 0x0071;
    private const uint SPI_GETMOUSEVANISH = 0x1020;
    private const uint SPI_SETMOUSEVANISH = 0x1021;
    private const uint SPI_GETSTICKYKEYS = 0x003A;
    private const uint SPI_SETSTICKYKEYS = 0x003B;
    private const uint SPI_GETFILTERKEYS = 0x0032;
    private const uint SPI_SETFILTERKEYS = 0x0033;
    private const uint SPI_GETTOGGLEKEYS = 0x0034;
    private const uint SPI_SETTOGGLEKEYS = 0x0035;

    private const uint HOTKEYACTIVE = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct STICKYKEYS { public uint cbSize; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOGGLEKEYS { public uint cbSize; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILTERKEYS
    {
        public uint cbSize;
        public uint dwFlags;
        public uint iWaitMSec;
        public uint iDelayMSec;
        public uint iRepeatMSec;
        public uint iBounceMSec;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref int pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref bool pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref STICKYKEYS pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref TOGGLEKEYS pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref FILTERKEYS pvParam, uint fWinIni);

    [DllImport("user32.dll")]
    private static extern bool SwapMouseButton(bool fSwap);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern bool SetDoubleClickTime(uint uInterval);

    [DllImport("user32.dll")]
    private static extern uint GetCaretBlinkTime();

    [DllImport("user32.dll")]
    private static extern bool SetCaretBlinkTime(uint uMSeconds);

    public InputTuningService(ProcessRunner runner)
    {
        _runner = runner;
    }

    public InputSettingsSnapshot ReadCurrent()
    {
        var s = new InputSettingsSnapshot();
        int v = 0;

        if (SystemParametersInfo(SPI_GETMOUSESPEED, 0, ref v, 0)) s.MouseSpeed = Math.Clamp(v, 1, 20);
        int[] mp = new int[3];
        if (SystemParametersInfo(SPI_GETMOUSE, 0, mp, 0)) s.MouseAcceleration = mp[2] != 0;
        s.SwapMouseButtons = GetSystemMetrics(23) != 0; // SM_SWAPBUTTON
        s.DoubleClickMs = Math.Clamp((int)GetDoubleClickTime(), 200, 900);
        if (SystemParametersInfo(SPI_GETWHEELSCROLLLINES, 0, ref v, 0)) s.WheelScrollLines = Math.Clamp(v, 1, 20);
        if (SystemParametersInfo(SPI_GETMOUSETRAILS, 0, ref v, 0)) s.MouseTrails = v > 1 ? Math.Clamp(v, 2, 10) : 0;
        bool vanish = false;
        if (SystemParametersInfo(SPI_GETMOUSEVANISH, 0, ref vanish, 0)) s.HidePointerTyping = vanish;

        if (SystemParametersInfo(SPI_GETKEYBOARDDELAY, 0, ref v, 0)) s.KeyboardDelay = Math.Clamp(v, 0, 3);
        if (SystemParametersInfo(SPI_GETKEYBOARDSPEED, 0, ref v, 0)) s.KeyboardSpeed = Math.Clamp(v, 0, 31);
        int cb = (int)GetCaretBlinkTime();
        s.CursorBlinkMs = cb > 0 ? Math.Clamp(cb, 200, 1200) : 530;

        var sk = new STICKYKEYS { cbSize = (uint)Marshal.SizeOf<STICKYKEYS>() };
        if (SystemParametersInfo(SPI_GETSTICKYKEYS, sk.cbSize, ref sk, 0))
            s.StickyKeysHotkey = (sk.dwFlags & HOTKEYACTIVE) != 0;

        var fk = new FILTERKEYS { cbSize = (uint)Marshal.SizeOf<FILTERKEYS>() };
        if (SystemParametersInfo(SPI_GETFILTERKEYS, fk.cbSize, ref fk, 0))
            s.FilterKeysHotkey = (fk.dwFlags & HOTKEYACTIVE) != 0;

        var tk = new TOGGLEKEYS { cbSize = (uint)Marshal.SizeOf<TOGGLEKEYS>() };
        if (SystemParametersInfo(SPI_GETTOGGLEKEYS, tk.cbSize, ref tk, 0))
            s.ToggleKeysHotkey = (tk.dwFlags & HOTKEYACTIVE) != 0;

        return s;
    }

    public object GetState()
    {
        return new
        {
            ok = true,
            settings = ReadCurrent(),
            hasBackup = File.Exists(_backupPath),
            vendorApps = DetectVendorApps()
        };
    }

    private static readonly Lock SettingsLock=new();
    internal static string[] Mismatches(InputSettingsSnapshot requested,InputSettingsSnapshot actual) =>
        typeof(InputSettingsSnapshot).GetProperties().Where(p=>!Equals(p.GetValue(requested),p.GetValue(actual))).Select(p=>p.Name).ToArray();

    internal static InputSettingsSnapshot NormalizeRequest(InputSettingsSnapshot s) => new()
    {
        MouseSpeed=Math.Clamp(s.MouseSpeed,1,20),
        MouseAcceleration=s.MouseAcceleration,
        SwapMouseButtons=s.SwapMouseButtons,
        DoubleClickMs=Math.Clamp(s.DoubleClickMs,200,900),
        WheelScrollLines=Math.Clamp(s.WheelScrollLines,1,20),
        MouseTrails=s.MouseTrails>1 ? Math.Clamp(s.MouseTrails,2,10) : 0,
        HidePointerTyping=s.HidePointerTyping,
        KeyboardDelay=Math.Clamp(s.KeyboardDelay,0,3),
        KeyboardSpeed=Math.Clamp(s.KeyboardSpeed,0,31),
        CursorBlinkMs=Math.Clamp(s.CursorBlinkMs,200,1200),
        StickyKeysHotkey=s.StickyKeysHotkey,
        FilterKeysHotkey=s.FilterKeysHotkey,
        ToggleKeysHotkey=s.ToggleKeysHotkey
    };

    public object ApplySettings(InputSettingsSnapshot s,string? label=null)
    {
        lock(SettingsLock)
        {
            s=NormalizeRequest(s);
            var original=ReadCurrent();
            if(Mismatches(s,original).Length==0)
                return new {ok=true,settings=original,hasBackup=File.Exists(_backupPath),message="Already active. No changes made."};
            try
            {
                AtomicJsonStore.WriteJson(_backupPath,original,UccJson.Indented);
                var backup=ReadBackup();
                if(backup==null || Mismatches(original,backup).Length>0)throw new IOException("Backup mismatch.");
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return new {ok=false,message="Input backup could not be verified. No changes made."};
            }
            return ApplyAndCheck(s,label);
        }
    }
    private InputSettingsSnapshot? ReadBackup()
    {
        var raw=AtomicJsonStore.ReadTextOrRecoverPrev(_backupPath);
        if(string.IsNullOrWhiteSpace(raw))return null;
        using var doc=JsonDocument.Parse(raw);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object || !typeof(InputSettingsSnapshot).GetProperties().All(p=>
            doc.RootElement.EnumerateObject().Any(x=>string.Equals(x.Name,p.Name,StringComparison.OrdinalIgnoreCase))))return null;
        return JsonSerializer.Deserialize<InputSettingsSnapshot>(raw,UccJson.Web);
    }
    private object ApplyAndCheck(InputSettingsSnapshot s,string? label)
    {
        int mSpeed = s.MouseSpeed;
        SystemParametersInfo(SPI_SETMOUSESPEED, 0, new IntPtr(mSpeed), SPIF_BOTH);

        int[] mp = s.MouseAcceleration ? new[] { 6, 10, 1 } : new[] { 0, 0, 0 };
        SystemParametersInfo(SPI_SETMOUSE, 0, mp, SPIF_BOTH);
        if (s.MouseAcceleration) UniversalAutoOptimizerService.NotifyManualMouseAccelChoiceGlobal(true);

        SwapMouseButton(s.SwapMouseButtons);
        try
        {
            using var mk = Registry.CurrentUser.CreateSubKey(@"Control Panel\Mouse");
            mk?.SetValue("SwapMouseButtons", s.SwapMouseButtons ? "1" : "0", RegistryValueKind.String);
            mk?.SetValue("DoubleClickSpeed", s.DoubleClickMs.ToString(), RegistryValueKind.String);
            mk?.SetValue("MouseSensitivity", mSpeed.ToString(), RegistryValueKind.String);
        }
        catch { }

        SetDoubleClickTime((uint)s.DoubleClickMs);
        SystemParametersInfo(SPI_SETWHEELSCROLLLINES, (uint)s.WheelScrollLines, IntPtr.Zero, SPIF_BOTH);
        SystemParametersInfo(SPI_SETMOUSETRAILS, (uint)s.MouseTrails, IntPtr.Zero, SPIF_BOTH);
        SystemParametersInfo(SPI_SETMOUSEVANISH, 0, s.HidePointerTyping ? new IntPtr(1) : IntPtr.Zero, SPIF_BOTH);

        int kDelay = s.KeyboardDelay;
        int kSpeed = s.KeyboardSpeed;
        SystemParametersInfo(SPI_SETKEYBOARDDELAY, (uint)kDelay, IntPtr.Zero, SPIF_BOTH);
        SystemParametersInfo(SPI_SETKEYBOARDSPEED, (uint)kSpeed, IntPtr.Zero, SPIF_BOTH);

        int blink = s.CursorBlinkMs;
        SetCaretBlinkTime((uint)blink);
        try
        {
            using var dk = Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop");
            dk?.SetValue("CursorBlinkRate", blink.ToString(), RegistryValueKind.String);
        }
        catch { }

        ApplyAccessibilityFlags(s.StickyKeysHotkey, s.FilterKeysHotkey, s.ToggleKeysHotkey);

        var applied = ReadCurrent();
        var failed=Mismatches(s,applied);
        if(failed.Length>0)return new {ok=false,settings=applied,hasBackup=File.Exists(_backupPath),failed,
            message="Windows readback differed for "+string.Join(", ",failed)+". Review or restore the input backup."};
        return new
        {
            ok = true,
            settings = applied,
            hasBackup = File.Exists(_backupPath),
            message = string.IsNullOrWhiteSpace(label)
                ? "Applied live Windows Mouse & Keyboard settings!"
                : $"Applied '{label}' live!"
        };
    }

    private static void ApplyAccessibilityFlags(bool stickyHotkey, bool filterHotkey, bool toggleHotkey)
    {
        try
        {
            var sk = new STICKYKEYS { cbSize = (uint)Marshal.SizeOf<STICKYKEYS>() };
            if (SystemParametersInfo(SPI_GETSTICKYKEYS, sk.cbSize, ref sk, 0))
            {
                sk.dwFlags = stickyHotkey ? (sk.dwFlags | HOTKEYACTIVE) : (sk.dwFlags & ~HOTKEYACTIVE);
                SystemParametersInfo(SPI_SETSTICKYKEYS, sk.cbSize, ref sk, SPIF_BOTH);
            }
        }
        catch { }

        try
        {
            var fk = new FILTERKEYS { cbSize = (uint)Marshal.SizeOf<FILTERKEYS>() };
            if (SystemParametersInfo(SPI_GETFILTERKEYS, fk.cbSize, ref fk, 0))
            {
                fk.dwFlags = filterHotkey ? (fk.dwFlags | HOTKEYACTIVE) : (fk.dwFlags & ~HOTKEYACTIVE);
                SystemParametersInfo(SPI_SETFILTERKEYS, fk.cbSize, ref fk, SPIF_BOTH);
            }
        }
        catch { }

        try
        {
            var tk = new TOGGLEKEYS { cbSize = (uint)Marshal.SizeOf<TOGGLEKEYS>() };
            if (SystemParametersInfo(SPI_GETTOGGLEKEYS, tk.cbSize, ref tk, 0))
            {
                tk.dwFlags = toggleHotkey ? (tk.dwFlags | HOTKEYACTIVE) : (tk.dwFlags & ~HOTKEYACTIVE);
                SystemParametersInfo(SPI_SETTOGGLEKEYS, tk.cbSize, ref tk, SPIF_BOTH);
            }
        }
        catch { }
    }

    public object ApplyPreset(string preset)
    {
        var cur = ReadCurrent();
        switch (preset.ToLowerInvariant())
        {
            case "esports":
                cur.MouseSpeed = 10;
                cur.MouseAcceleration = false;
                cur.MouseTrails = 0;
                cur.KeyboardDelay = 0;
                cur.KeyboardSpeed = 31;
                cur.StickyKeysHotkey = false;
                cur.FilterKeysHotkey = false;
                cur.ToggleKeysHotkey = false;
                return ApplySettings(cur, "Esports 1:1 (Accel OFF, Fastest Repeat, No Sticky Popups)");
            case "windows_default":
                return ApplySettings(new InputSettingsSnapshot
                {
                    MouseSpeed = 10,
                    MouseAcceleration = true,
                    SwapMouseButtons = false,
                    DoubleClickMs = 500,
                    WheelScrollLines = 3,
                    MouseTrails = 0,
                    HidePointerTyping = true,
                    KeyboardDelay = 1,
                    KeyboardSpeed = 31,
                    CursorBlinkMs = 530,
                    StickyKeysHotkey = true,
                    FilterKeysHotkey = true,
                    ToggleKeysHotkey = true
                }, "Windows Factory Defaults");
            default:
                return new { ok = false, message = $"Unknown input preset '{preset}'." };
        }
    }

    public object RestoreBackup()
    {
        lock(SettingsLock)return RestoreBackupLocked();
    }
    private object RestoreBackupLocked()
    {
        if (!File.Exists(_backupPath))
            return new { ok = false, message = "No saved backup yet — apply a change first." };
        try
        {
            var snap = ReadBackup();
            if (snap == null) return new { ok = false, message = "Backup file unreadable." };
            return ApplyAndCheck(NormalizeRequest(snap), "Restored Pre-Tune Input Backup");
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Restore failed: {ex.Message}" };
        }
    }

    public static List<object> DetectVendorApps()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new (string Id, string Name, string[] Paths, string Desc)[]
        {
            ("razer_synapse", "Razer Synapse", new[]
            {
                Path.Combine(pf, @"Razer\Synapse3\WPFUI\Framework\Razer Synapse 3 Host\Razer Synapse 3.exe"),
                Path.Combine(pf86, @"Razer\Synapse3\WPFUI\Framework\Razer Synapse 3 Host\Razer Synapse 3.exe"),
                Path.Combine(pf, @"Razer\RazerAppEngine\RazerAppEngine.exe")
            }, "Hardware DPI, 4K/8K Polling, Motion Sync, LOD & Chroma RGB"),
            ("logitech_ghub", "Logitech G HUB", new[]
            {
                Path.Combine(pf, @"LGHUB\lghub.exe"),
                Path.Combine(pf, @"LGHUB\system_tray\lghub_system_tray.exe")
            }, "LIGHTSPEED DPI, Polling Rate, Onboard Profiles & Wheel"),
            ("openrgb", "OpenRGB", new[]
            {
                Path.Combine(pf, @"OpenRGB\OpenRGB.exe"),
                Path.Combine(lad, @"Programs\OpenRGB\OpenRGB.exe")
            }, "Lightweight Open-Source Cross-Brand RGB"),
            ("wootility", "Wootility", new[]
            {
                Path.Combine(lad, @"Programs\wootility\Wootility.exe")
            }, "Rapid Trigger & Actuation Point Tuning"),
            ("steelseries", "SteelSeries GG", new[]
            {
                Path.Combine(pf, @"SteelSeries\GG\SteelSeriesGG.exe")
            }, "Mouse/Keyboard Firmware & Profiles"),
            ("icue", "Corsair iCUE", new[]
            {
                Path.Combine(pf, @"Corsair\Corsair iCUE5 Software\iCUE.exe"),
                Path.Combine(pf, @"Corsair\CORSAIR iCUE 4 Software\iCUE.exe")
            }, "DPI, Macros & Lighting"),
            ("glorious_core", "Glorious CORE", new[]
            {
                Path.Combine(pf, @"Glorious\Glorious CORE\Glorious CORE.exe"),
                Path.Combine(lad, @"Programs\glorious-core\Glorious CORE.exe")
            }, "Mouse/Keyboard Debounce, Polling & Keybinds"),
            ("via_vial", "Vial / QMK Configurator", new[]
            {
                Path.Combine(pf, @"Vial\Vial.exe"),
                Path.Combine(lad, @"Programs\Vial\Vial.exe")
            }, "QMK/VIA Open-Source Hardware Key & Rotary Encoder Remapping"),
            ("thrustmaster_cpl", "Thrustmaster Control Panel", new[]
            {
                Path.Combine(pf, @"Thrustmaster\FFB Racing wheel\drivers\tmJoycpl.exe"),
                Path.Combine(pf86, @"Thrustmaster\FFB Racing wheel\drivers\tmJoycpl.exe")
            }, "Thrustmaster TX/T300/T500 Wheel Rotation (270°–1080°), FFB Gain, Pedals & Shifter"),
            ("moza_pithouse", "MOZA Pit House", new[]
            {
                Path.Combine(pf, @"MOZA Pit House\MOZA Pit House.exe")
            }, "Direct-Drive Wheel FFB, Rotation & Pedals"),
            ("fanatec_cp", "Fanatec Control Panel", new[]
            {
                Path.Combine(pf, @"Fanatec\Fanatec Wheel\Fanatec.exe")
            }, "Wheelbase FFB, Tuning Menu & Pedals"),
            ("simhub", "SimHub", new[]
            {
                Path.Combine(pf86, @"SimHub\SimHubWPF.exe"),
                Path.Combine(pf, @"SimHub\SimHubWPF.exe")
            }, "Sim Telemetry Dashboards, Bass Shakers & Wheel LEDs"),
            ("hidhide_gui", "HidHide Client", new[]
            {
                Path.Combine(pf, @"Nefarius Software Solutions\HidHide\x64\HidHideClient.exe")
            }, "Cloak Wheels/Pedals/Shifters or Gamepads to Stop Double-Input")
        };

        var found = new List<object>();
        foreach (var c in candidates)
        {
            string? hit = c.Paths.FirstOrDefault(File.Exists);
            if (hit != null) found.Add(new { id = c.Id, name = c.Name, path = hit, description = c.Desc });
        }
        return found;
    }

    public object LaunchVendorApp(string id)
    {
        var apps = DetectVendorApps();
        foreach (var a in apps)
        {
            dynamic d = a;
            if (string.Equals((string)d.id, id, StringComparison.OrdinalIgnoreCase))
            {
                _runner.LaunchDetached((string)d.path);
                return new { ok = true, message = $"Launched {(string)d.name}." };
            }
        }
        return new { ok = false, message = "That vendor app is not installed on this PC." };
    }

    public object OpenControlPanel(string target)
    {
        string? exe = target.ToLowerInvariant() switch
        {
            "mouse_cpl" => "main.cpl",
            "keyboard_cpl" => "control.exe",
            "win_mouse" => "ms-settings:mousetouchpad",
            "win_keyboard" => "ms-settings:keyboard",
            "win_lighting" => "ms-settings:personalization-lighting",
            _ => null
        };
        if (exe == null) return new { ok = false, message = $"Unknown target '{target}'." };
        string args = target.Equals("keyboard_cpl", StringComparison.OrdinalIgnoreCase) ? "keyboard" : "";
        _runner.LaunchDetached(exe, args);
        return new { ok = true, message = $"Opened {target}." };
    }
}
