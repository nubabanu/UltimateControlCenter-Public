using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UltimateControlCenter.Services;

public interface IDesktopInputActuator
{
    (bool Ok, string Message) ClickAbsolute(int screenX, int screenY, string button = "left", bool doubleClick = false, string? targetProcessName = null);
    (bool Ok, string Message) TypeUnicodeText(string text, string? targetProcessName = null);
    (bool Ok, string Message) SendHotkeyChord(string chord, string? targetProcessName = null);
    (bool Ok, string Message) ScrollWheel(int delta, string? targetProcessName = null);
    (bool Ok, string Message) FocusWindow(IntPtr hwnd);
    void ReleaseAllModifierKeys();
    (int X, int Y) GetCursorPosition();
}

/// <summary>
/// DPI-aware, multi-monitor Win32 SendInput actuator with full EN/TR/DE Unicode typing,
/// guaranteed modifier release on Kill-Switch, and non-overridable anti-cheat process refusal.
/// </summary>
public sealed class Win32InputActuator : IDesktopInputActuator
{
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private static readonly ushort[] ModifierVirtualKeys =
    {
        0xA2, // VK_LCONTROL
        0xA3, // VK_RCONTROL
        0xA4, // VK_LMENU (Left Alt)
        0xA5, // VK_RMENU (Right Alt)
        0xA0, // VK_LSHIFT
        0xA1, // VK_RSHIFT
        0x5B, // VK_LWIN
        0x5C  // VK_RWIN
    };

    public static (int NormX, int NormY) NormalizeVirtualDesktopCoordinates(
        int x, int y, int virtualLeft, int virtualTop, int virtualWidth, int virtualHeight)
    {
        double denomX = Math.Max(1, virtualWidth - 1);
        double denomY = Math.Max(1, virtualHeight - 1);
        int nx = Math.Clamp((int)Math.Round(((x - virtualLeft) / denomX) * 65535.0), 0, 65535);
        int ny = Math.Clamp((int)Math.Round(((y - virtualTop) / denomY) * 65535.0), 0, 65535);
        return (nx, ny);
    }

    internal static bool IsBlockedByAntiCheat(string? callerProcessName, string? liveForegroundProcessName)
        => PcPilotPolicyEngine.IsProtectedAntiCheatProcess(liveForegroundProcessName)
           || PcPilotPolicyEngine.IsProtectedAntiCheatProcess(callerProcessName);

    public (bool Ok, string Message) ClickAbsolute(
        int screenX,
        int screenY,
        string button = "left",
        bool doubleClick = false,
        string? targetProcessName = null)
    {
        string liveProc = GetForegroundProcessName();
        if (IsBlockedByAntiCheat(targetProcessName, liveProc))
            return (false, $"Refused: protected anti-cheat window '{(string.IsNullOrWhiteSpace(liveProc) ? targetProcessName : liveProc)}' active.");

        int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vWidth = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vHeight = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        var (nx, ny) = NormalizeVirtualDesktopCoordinates(screenX, screenY, vLeft, vTop, vWidth, vHeight);

        (uint downFlag, uint upFlag) = (button ?? "left").Trim().ToLowerInvariant() switch
        {
            "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
        };

        var inputs = new List<INPUT>(6)
        {
            MakeMouseInput(nx, ny, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0),
            MakeMouseInput(nx, ny, downFlag | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0),
            MakeMouseInput(nx, ny, upFlag | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0)
        };

        if (doubleClick)
        {
            inputs.Add(MakeMouseInput(nx, ny, downFlag | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0));
            inputs.Add(MakeMouseInput(nx, ny, upFlag | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK, 0));
        }

        uint sent = SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
        return sent > 0
            ? (true, $"Clicked {button}{(doubleClick ? " (double)" : "")} at ({screenX}, {screenY}).")
            : (false, "SendInput was blocked (possible UIPI / elevated target window).");
    }

    public (bool Ok, string Message) TypeUnicodeText(string text, string? targetProcessName = null)
    {
        string liveProc = GetForegroundProcessName();
        if (IsBlockedByAntiCheat(targetProcessName, liveProc))
            return (false, $"Refused: protected anti-cheat window '{(string.IsNullOrWhiteSpace(liveProc) ? targetProcessName : liveProc)}' active.");

        if (string.IsNullOrEmpty(text))
            return (true, "No text to type.");

        var inputs = new List<INPUT>(text.Length * 2);
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n')
            {
                inputs.Add(MakeVirtualKeyInput(0x0D, false)); // VK_RETURN
                inputs.Add(MakeVirtualKeyInput(0x0D, true));
                continue;
            }
            inputs.Add(MakeUnicodeInput(ch, false));
            inputs.Add(MakeUnicodeInput(ch, true));
        }

        if (inputs.Count == 0) return (true, "Typed empty string.");
        uint sent = SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
        return sent > 0
            ? (true, $"Typed {text.Length} character(s).")
            : (false, "SendInput keyboard typing blocked (possible UIPI / elevated target window).");
    }

    public (bool Ok, string Message) SendHotkeyChord(string chord, string? targetProcessName = null)
    {
        string liveProc = GetForegroundProcessName();
        if (IsBlockedByAntiCheat(targetProcessName, liveProc))
            return (false, $"Refused: protected anti-cheat window '{(string.IsNullOrWhiteSpace(liveProc) ? targetProcessName : liveProc)}' active.");

        if (string.IsNullOrWhiteSpace(chord))
            return (false, "Empty hotkey chord.");

        var parts = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var mods = new List<ushort>(4);
        ushort mainVk = 0;

        foreach (string part in parts)
        {
            string p = part.ToLowerInvariant();
            switch (p)
            {
                case "ctrl":
                case "control":
                    mods.Add(0x11); // VK_CONTROL
                    break;
                case "alt":
                case "menu":
                    mods.Add(0x12); // VK_MENU
                    break;
                case "shift":
                    mods.Add(0x10); // VK_SHIFT
                    break;
                case "win":
                case "meta":
                case "super":
                    mods.Add(0x5B); // VK_LWIN
                    break;
                default:
                    mainVk = ResolveVirtualKey(p);
                    break;
            }
        }

        if (mainVk == 0 && mods.Count == 0)
            return (false, $"Unrecognized hotkey chord '{chord}'.");

        try
        {
            var inputs = new List<INPUT>((mods.Count + 1) * 2);
            foreach (ushort m in mods) inputs.Add(MakeVirtualKeyInput(m, false));
            if (mainVk != 0)
            {
                inputs.Add(MakeVirtualKeyInput(mainVk, false));
                inputs.Add(MakeVirtualKeyInput(mainVk, true));
            }
            for (int i = mods.Count - 1; i >= 0; i--)
                inputs.Add(MakeVirtualKeyInput(mods[i], true));

            uint sent = SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
            return sent > 0
                ? (true, $"Sent hotkey '{chord}'.")
                : (false, "SendInput hotkey blocked (possible UIPI / elevated target window).");
        }
        finally
        {
            ReleaseAllModifierKeys();
        }
    }

    public (bool Ok, string Message) ScrollWheel(int delta, string? targetProcessName = null)
    {
        string liveProc = GetForegroundProcessName();
        if (IsBlockedByAntiCheat(targetProcessName, liveProc))
            return (false, $"Refused: protected anti-cheat window '{(string.IsNullOrWhiteSpace(liveProc) ? targetProcessName : liveProc)}' active.");

        var input = new[] { MakeMouseInput(0, 0, MOUSEEVENTF_WHEEL, unchecked((uint)delta)) };
        uint sent = SendInput(1, input, Marshal.SizeOf<INPUT>());
        return sent > 0 ? (true, $"Scrolled {delta}.") : (false, "SendInput scroll blocked.");
    }

    public (bool Ok, string Message) FocusWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return (false, "Invalid window handle.");
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        string proc = TryGetProcessName((int)pid);
        if (PcPilotPolicyEngine.IsProtectedAntiCheatProcess(proc))
            return (false, $"Refused: protected anti-cheat window '{proc}' active.");

        if (IsIconic(hwnd))
            _ = ShowWindow(hwnd, 9); // SW_RESTORE
        bool ok = SetForegroundWindow(hwnd);
        return (ok, ok ? $"Focused window '{proc}'." : "Could not bring target window to foreground.");
    }

    public void ReleaseAllModifierKeys()
    {
        var ups = new INPUT[ModifierVirtualKeys.Length];
        for (int i = 0; i < ModifierVirtualKeys.Length; i++)
            ups[i] = MakeVirtualKeyInput(ModifierVirtualKeys[i], true);
        try { _ = SendInput((uint)ups.Length, ups, Marshal.SizeOf<INPUT>()); } catch { }
    }

    public (int X, int Y) GetCursorPosition()
    {
        return GetCursorPos(out POINT pt) ? (pt.X, pt.Y) : (0, 0);
    }

    private static ushort ResolveVirtualKey(string key) => key switch
    {
        "enter" or "return" => 0x0D,
        "tab" => 0x09,
        "esc" or "escape" => 0x1B,
        "space" => 0x20,
        "backspace" or "back" => 0x08,
        "delete" or "del" => 0x2E,
        "insert" or "ins" => 0x2D,
        "home" => 0x24,
        "end" => 0x23,
        "pageup" or "pgup" => 0x21,
        "pagedown" or "pgdn" => 0x22,
        "up" => 0x26,
        "down" => 0x28,
        "left" => 0x25,
        "right" => 0x27,
        "f1" => 0x70, "f2" => 0x71, "f3" => 0x72, "f4" => 0x73,
        "f5" => 0x74, "f6" => 0x75, "f7" => 0x76, "f8" => 0x77,
        "f9" => 0x78, "f10" => 0x79, "f11" => 0x7A, "f12" => 0x7B,
        _ when key.Length == 1 && key[0] is >= 'a' and <= 'z' => (ushort)(key[0] - 'a' + 0x41),
        _ when key.Length == 1 && key[0] is >= '0' and <= '9' => (ushort)(key[0] - '0' + 0x30),
        _ => 0
    };

    private static string GetForegroundProcessName()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return "";
        _ = GetWindowThreadProcessId(fg, out uint pid);
        return TryGetProcessName((int)pid);
    }

    private static string TryGetProcessName(int pid)
    {
        if (pid <= 4) return "";
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch { return ""; }
    }

    private static INPUT MakeMouseInput(int dx, int dy, uint flags, uint mouseData) => new()
    {
        type = INPUT_MOUSE,
        u = new InputUnion
        {
            mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = mouseData, dwFlags = flags }
        }
    };

    private static INPUT MakeVirtualKeyInput(ushort vk, bool keyUp) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion
        {
            ki = new KEYBDINPUT { wVk = vk, wScan = 0, dwFlags = keyUp ? KEYEVENTF_KEYUP : 0u }
        }
    };

    private static INPUT MakeUnicodeInput(char ch, bool keyUp) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = 0,
                wScan = ch,
                dwFlags = KEYEVENTF_UNICODE | (keyUp ? KEYEVENTF_KEYUP : 0u)
            }
        }
    };

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }
}
