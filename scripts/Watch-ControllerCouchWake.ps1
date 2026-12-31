<#
.SYNOPSIS
    Near-zero-CPU Universal Controller Couch, Replay & Emergency Mouse Listener v3 (task GameTools-ControllerCouchWake):
    Supports ALL your controllers seamlessly (GameSir Cyclone 2, Xbox Series/One, PS5 DualSense, PS4 DS4, Switch Pro):

    Actions:
      1. Hold Guide / PS Button / Switch Home (or Start+Back) for ~2.0s (rumbles at 2s -> release!):
         - Toggles 48" LG C1 OLED TV <-> 32" Desk ASUS OLED Monitor! (Holding >4.5s to power off pad cancels safely.)
      2. Hold Back+RB (or Share+R1 / Capture+R) for ~0.35s:
         - Saves the last 90 seconds of 10-bit HDR Instant Replay (Ctrl + Shift + S)!
      3. Hold Back+L3 (Select + Left-Stick Click) for ~0.4s:
         - Toggles COUCH MOUSE MODE for old PC launchers & menus!
           * Right Stick = Smooth 4K Mouse Cursor
           * A (Cross)   = Left Mouse Click
           * X (Square)  = Right Mouse Click
           * D-Pad Up/Dn = Mouse Wheel Scroll
           * Back + L3   = Exit Couch Mouse Mode (also auto-exits after 3 min idle)
      4. Hold Back+Start+LB+RB for 1.5s:
         - Sends polite Alt+F4 to close a stuck old game or launcher dialog from the couch!
#>
param([switch]$TestOnce)
$ErrorActionPreference = 'Continue'
$gt          = Split-Path -Parent $MyInvocation.MyCommand.Path
$couchScript = Join-Path $gt 'Switch-CouchTvMode.ps1'
$gmState     = Join-Path $gt 'gamemode-state.json'
$stateFile   = Join-Path $gt 'active-display-mode.txt'
$log         = Join-Path $gt 'logs\couch-mode.log'

$code = @'
using System;
using System.Runtime.InteropServices;

public static class GTUniversalPad {
    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_GAMEPAD {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_STATE {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_VIBRATION {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct JOYINFOEX {
        public uint dwSize;
        public uint dwFlags;
        public uint dwXpos, dwYpos, dwZpos, dwRpos, dwUpos, dwVpos;
        public uint dwButtons;
        public uint dwButtonNumber;
        public uint dwPOV;
        public uint dwReserved1, dwReserved2;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "#100")]
    static extern uint XInputGetStateEx14(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
    static extern uint XInputSetState14(uint dwUserIndex, ref XINPUT_VIBRATION pVibration);

    [DllImport("winmm.dll")] static extern uint joyGetNumDevs();
    [DllImport("winmm.dll")] static extern uint joyGetDevCapsW(uint uJoyID, byte[] pjc, uint cbjc);
    [DllImport("winmm.dll")] static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);
    [DllImport("user32.dll")] static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);

    const uint KEYEVENTF_KEYUP = 0x0002;
    const byte VK_CONTROL = 0x11, VK_SHIFT = 0x10, VK_S = 0x53, VK_MENU = 0x12, VK_F4 = 0x73;
    const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
    const uint MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010, MOUSEEVENTF_WHEEL = 0x0800;

    // Return codes:
    //   0..3   -> XInput Couch Toggle Hold (Guide or Start+Back)
    //   4      -> DirectInput Couch Toggle Hold
    //   10..13 -> XInput Replay Save (Back+RB)
    //   14     -> DirectInput Replay Save (Share+R1)
    //   20..23 -> XInput Mouse Mode Toggle (Back+L3 = 0x0020 | 0x0040 = 0x0060)
    //   24     -> DirectInput Mouse Mode Toggle (Share+L3 = 0x0100 | 0x0400 = 0x0500)
    //   30..33 -> XInput Alt+F4 Quit Chord (Back+Start+LB+RB = 0x0330)
    //   -1     -> No chord
    static bool[] xinputConnected = new bool[4];
    static DateTime lastXInputScan = DateTime.MinValue;
    static uint[] sonyOrNintendoSlots = new uint[0];
    static DateTime lastJoyScan = DateTime.MinValue;

    static void RefreshJoyCacheIfNeeded(DateTime nowUtc) {
        if ((nowUtc - lastJoyScan).TotalSeconds < 5.0) return;
        lastJoyScan = nowUtc;
        try {
            uint n = Math.Min(joyGetNumDevs(), 16u);
            byte[] caps = new byte[728];
            JOYINFOEX ji = new JOYINFOEX { dwSize = 52, dwFlags = 0x80 };
            var found = new System.Collections.Generic.List<uint>();
            for (uint j = 0; j < n; j++) {
                if (joyGetPosEx(j, ref ji) != 0) continue;
                if (joyGetDevCapsW(j, caps, 728) != 0) continue;
                ushort vid = BitConverter.ToUInt16(caps, 0);
                if (vid == 0x054C || vid == 0x057E) found.Add(j);
            }
            sonyOrNintendoSlots = found.ToArray();
        } catch {
            sonyOrNintendoSlots = new uint[0];
        }
    }

    public static int PollControllerChord() {
        DateTime nowUtc = DateTime.UtcNow;
        bool probeEmpty = (nowUtc - lastXInputScan).TotalSeconds >= 2.0;
        if (probeEmpty) lastXInputScan = nowUtc;

        for (uint i = 0; i < 4; i++) {
            if (!probeEmpty && !xinputConnected[i]) continue;
            XINPUT_STATE st;
            try {
                if (XInputGetStateEx14(i, out st) == 0) {
                    xinputConnected[i] = true;
                    ushort b = st.Gamepad.wButtons;
                    if ((b & 0x0330) == 0x0330) return (int)(30 + i); // Back+Start+LB+RB
                    if (((b & 0x0060) == 0x0060) && ((b & 0x0010) == 0)) return (int)(20 + i); // Back+L3
                    bool guide = (b & 0x0400) != 0;
                    bool startBack = (b & 0x0030) == 0x0030;
                    if (guide || startBack) return (int)i;
                    bool backRb = ((b & 0x0220) == 0x0220) && ((b & 0x0010) == 0);
                    if (backRb) return (int)(10 + i);
                } else {
                    xinputConnected[i] = false;
                }
            } catch { xinputConnected[i] = false; }
        }

        RefreshJoyCacheIfNeeded(nowUtc);
        if (sonyOrNintendoSlots.Length > 0) {
            try {
                JOYINFOEX ji = new JOYINFOEX { dwSize = 52, dwFlags = 0x80 };
                foreach (uint j in sonyOrNintendoSlots) {
                    if (joyGetPosEx(j, ref ji) != 0) { lastJoyScan = DateTime.MinValue; continue; }
                    if (ji.dwButtons == 0) continue;
                    uint btn = ji.dwButtons;
                    if (((btn & 0x0500u) == 0x0500u) && ((btn & 0x0200u) == 0)) return 24;
                    bool psOrHome = ((btn & 0x1000u) != 0) || ((btn & 0x0300u) == 0x0300u);
                    if (psOrHome) return 4;
                    bool shareR1 = (((btn & 0x0120u) == 0x0120u) && ((btn & 0x0200u) == 0)) || ((btn & 0x2020u) == 0x2020u);
                    if (shareR1) return 14;
                }
            } catch { }
        }

        return -1;
    }

    static bool prevLeftClick = false;
    static bool prevRightClick = false;
    static int scrollTick = 0;

    // Steps 16ms mouse cursor / click frame; returns true if user moved/clicked
    public static bool StepMouseFrame(int padIdx) {
        bool active = false;
        double nx = 0, ny = 0;
        bool lDown = false, rDown = false, wheelUp = false, wheelDn = false;

        if (padIdx >= 0 && padIdx <= 3) {
            XINPUT_STATE st;
            if (XInputGetStateEx14((uint)padIdx, out st) == 0) {
                if (Math.Abs((int)st.Gamepad.sThumbRX) > 4500) nx = st.Gamepad.sThumbRX / 32767.0;
                if (Math.Abs((int)st.Gamepad.sThumbRY) > 4500) ny = -st.Gamepad.sThumbRY / 32767.0;
                ushort b = st.Gamepad.wButtons;
                lDown = (b & 0x1000) != 0; // A
                rDown = (b & 0x4000) != 0; // X
                wheelUp = (b & 0x0001) != 0; // DPad Up
                wheelDn = (b & 0x0002) != 0; // DPad Down
            }
        } else {
            uint n = Math.Min(joyGetNumDevs(), 16u);
            byte[] caps = new byte[728];
            JOYINFOEX ji = new JOYINFOEX { dwSize = 52, dwFlags = 0xFF };
            for (uint j = 0; j < n; j++) {
                if (joyGetPosEx(j, ref ji) != 0) continue;
                if (joyGetDevCapsW(j, caps, 728) != 0) continue;
                ushort vid = BitConverter.ToUInt16(caps, 0);
                if (vid != 0x054C && vid != 0x057E) continue;
                int rx = (int)ji.dwZpos - 32767;
                int ry = (int)ji.dwRpos - 32767;
                if (Math.Abs(rx) > 5000) nx = rx / 32767.0;
                if (Math.Abs(ry) > 5000) ny = ry / 32767.0;
                lDown = (ji.dwButtons & 0x0002u) != 0; // Cross / B
                rDown = (ji.dwButtons & 0x0001u) != 0; // Square / Y
                wheelUp = (ji.dwPOV == 0);
                wheelDn = (ji.dwPOV == 18000);
                break;
            }
        }

        if (nx != 0 || ny != 0) {
            double speed = 26.0;
            int dx = (int)Math.Round((nx * 0.35 + nx * nx * nx * 0.65) * speed);
            int dy = (int)Math.Round((ny * 0.35 + ny * ny * ny * 0.65) * speed);
            if (dx == 0 && nx != 0) dx = nx > 0 ? 1 : -1;
            if (dy == 0 && ny != 0) dy = ny > 0 ? 1 : -1;
            mouse_event(MOUSEEVENTF_MOVE, dx, dy, 0, UIntPtr.Zero);
            active = true;
        }
        if (lDown != prevLeftClick) {
            mouse_event(lDown ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
            prevLeftClick = lDown;
            active = true;
        }
        if (rDown != prevRightClick) {
            mouse_event(rDown ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP, 0, 0, 0, UIntPtr.Zero);
            prevRightClick = rDown;
            active = true;
        }
        if (wheelUp || wheelDn) {
            scrollTick++;
            if (scrollTick % 4 == 1) {
                mouse_event(MOUSEEVENTF_WHEEL, 0, 0, wheelUp ? 120 : -120, UIntPtr.Zero);
            }
            active = true;
        } else {
            scrollTick = 0;
        }
        return active;
    }

    public static void ResetMouseButtons() {
        if (prevLeftClick)  { mouse_event(MOUSEEVENTF_LEFTUP,  0, 0, 0, UIntPtr.Zero); prevLeftClick = false; }
        if (prevRightClick) { mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, UIntPtr.Zero); prevRightClick = false; }
    }

    public static bool HasSonyOrNintendoConnected() {
        RefreshJoyCacheIfNeeded(DateTime.UtcNow);
        return sonyOrNintendoSlots.Length > 0;
    }

    public static void SendAltF4() {
        try {
            keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
            keybd_event(VK_F4,   0, 0, UIntPtr.Zero);
            System.Threading.Thread.Sleep(45);
            keybd_event(VK_F4,   0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        } catch { }
    }

    public static void PulseRumble(int idx, int ms = 220) {
        if (idx < 0 || idx > 3) return;
        try {
            var on = new XINPUT_VIBRATION { wLeftMotorSpeed = 18000, wRightMotorSpeed = 24000 };
            XInputSetState14((uint)idx, ref on);
            System.Threading.Thread.Sleep(ms);
            var off = new XINPUT_VIBRATION { wLeftMotorSpeed = 0, wRightMotorSpeed = 0 };
            XInputSetState14((uint)idx, ref off);
        } catch { }
    }

    public static void TriggerReplaySaveAndDoublePulse(int idx) {
        try {
            keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
            keybd_event(VK_SHIFT,   0, 0, UIntPtr.Zero);
            keybd_event(VK_S,       0, 0, UIntPtr.Zero);
            System.Threading.Thread.Sleep(45);
            keybd_event(VK_S,       0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_SHIFT,   0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        } catch { }

        if (idx < 0 || idx > 3) return;
        try {
            var tap = new XINPUT_VIBRATION { wLeftMotorSpeed = 12000, wRightMotorSpeed = 32000 };
            var off = new XINPUT_VIBRATION { wLeftMotorSpeed = 0, wRightMotorSpeed = 0 };
            XInputSetState14((uint)idx, ref tap);
            System.Threading.Thread.Sleep(85);
            XInputSetState14((uint)idx, ref off);
            System.Threading.Thread.Sleep(65);
            XInputSetState14((uint)idx, ref tap);
            System.Threading.Thread.Sleep(95);
            XInputSetState14((uint)idx, ref off);
        } catch { }
    }
}
'@
if (-not ('GTUniversalPad' -as [type])) { Add-Type -TypeDefinition $code }

if ($TestOnce) {
    $pad = [GTUniversalPad]::PollControllerChord()
    Write-Host "Universal Controller v3 (Couch Toggle + Replay + Back+L3 Mouse + Alt+F4) poll ok (state = $pad)"
    exit 0
}

$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

function Test-IsOnTvNow {
    if (Test-Path -LiteralPath $stateFile) {
        return ((Get-Content -LiteralPath $stateFile -Raw -ErrorAction SilentlyContinue).Trim() -eq 'TV')
    }
    return $false
}

$holdTicks = 0
$lastGuidePad = 0
$replayTicks = 0
$mouseToggleTicks = 0
$quitTicks = 0
$mouseMode = $false
$mousePad = 0
$lastMouseUse = [DateTime]::UtcNow
$ds4Exe = Join-Path $gt 'DS4Windows\DS4Windows.exe'
$ds4Pause = Join-Path $gt 'ds4w-pause.flag'
$ds4CheckTicks = 0

while ($true) {
    # Every ~3 seconds (12 ticks), auto-start DS4Windows (-m) silently if a PS5/PS4/Switch Pro pad turned on (and ViGEmBus is installed)
    $ds4CheckTicks++
    if ($ds4CheckTicks -ge 12) {
        $ds4CheckTicks = 0
        if ([GTUniversalPad]::HasSonyOrNintendoConnected() -and (-not (Test-Path -LiteralPath $ds4Pause))) {
            $ds4Procs = [System.Diagnostics.Process]::GetProcessesByName('DS4Windows')
            $ds4Running = $ds4Procs.Length -gt 0
            foreach ($dp in $ds4Procs) { try { $dp.Dispose() } catch { } }
            if ((-not $ds4Running) -and (Test-Path -LiteralPath $ds4Exe) -and (Get-Service -Name 'ViGEmBus' -ErrorAction SilentlyContinue)) {
                Start-Process -FilePath $ds4Exe -ArgumentList '-m' -WorkingDirectory (Split-Path -Parent $ds4Exe)
                try { Add-Content -LiteralPath $log -Value ("{0}  Auto-started DS4Windows (-m) for PS5/PS4/Switch Pro Co-Op controller" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) -Encoding UTF8 } catch { }
            }
        }
    }

    $chord = [GTUniversalPad]::PollControllerChord()

    if ($mouseMode) {
        if ($chord -ge 20 -and $chord -le 24) {
            $mouseToggleTicks++
            if ($mouseToggleTicks -ge 22) { # ~0.35s at 16ms ticks
                $mouseMode = $false
                [GTUniversalPad]::ResetMouseButtons()
                [GTUniversalPad]::PulseRumble($mousePad, 120)
                try { Add-Content -LiteralPath $log -Value ("{0}  Couch Mouse Mode OFF" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) -Encoding UTF8 } catch { }
                Start-Sleep -Milliseconds 600
                $mouseToggleTicks = 0
                continue
            }
        } else {
            $mouseToggleTicks = 0
        }
        if ([GTUniversalPad]::StepMouseFrame($mousePad)) {
            $lastMouseUse = [DateTime]::UtcNow
        } elseif (([DateTime]::UtcNow - $lastMouseUse).TotalSeconds -gt 180) {
            $mouseMode = $false
            [GTUniversalPad]::ResetMouseButtons()
        }
        Start-Sleep -Milliseconds 16
        continue
    }

    if ($chord -ge 30) {
        $quitTicks++
        if ($quitTicks -eq 6) { # 1.5s hold of Back+Start+LB+RB -> Alt+F4
            $pIdx = $chord - 30
            [GTUniversalPad]::PulseRumble($pIdx, 260)
            [GTUniversalPad]::SendAltF4()
            try { Add-Content -LiteralPath $log -Value ("{0}  [XInput pad {1}] Back+Start+LB+RB -> Sent polite Alt+F4" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $pIdx) -Encoding UTF8 } catch { }
            Start-Sleep -Seconds 2
            $quitTicks = 0
        }
    } elseif ($chord -ge 20) {
        $quitTicks = 0
        $mouseToggleTicks++
        if ($mouseToggleTicks -eq 2) { # ~0.4s hold of Back+L3 -> Enter Couch Mouse Mode!
            $mousePad = $chord - 20
            $mouseMode = $true
            $lastMouseUse = [DateTime]::UtcNow
            [GTUniversalPad]::PulseRumble($mousePad, 160)
            try { Add-Content -LiteralPath $log -Value ("{0}  [Pad {1}] Back+L3 -> Couch Mouse Mode ON (Right Stick=Cursor, A=LeftClick, X=RightClick, DPad=Scroll)" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $mousePad) -Encoding UTF8 } catch { }
            Start-Sleep -Milliseconds 500
            $mouseToggleTicks = 0
        }
    } elseif ($chord -ge 10) {
        $quitTicks = 0; $mouseToggleTicks = 0; $holdTicks = 0
        $replayTicks++
        if ($replayTicks -eq 2) {
            $padIdx = $chord - 10
            [GTUniversalPad]::TriggerReplaySaveAndDoublePulse($padIdx)
            $srcName = if ($padIdx -eq 4) { "DualSense/SwitchPro" } else { "XInput pad $padIdx" }
            try { Add-Content -LiteralPath $log -Value ("{0}  [{1}] Replay chord -> Saved 90s HDR Instant Replay (Ctrl+Shift+S)" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $srcName) -Encoding UTF8 } catch { }
            Start-Sleep -Seconds 2
            $replayTicks = 0
        }
    } elseif ($chord -ge 0) {
        $quitTicks = 0; $mouseToggleTicks = 0; $replayTicks = 0
        $lastGuidePad = $chord
        $holdTicks++
        if ($holdTicks -eq 8) { [GTUniversalPad]::PulseRumble($lastGuidePad) }
    } else {
        $quitTicks = 0; $mouseToggleTicks = 0; $replayTicks = 0
        if ($holdTicks -ge 7 -and $holdTicks -le 18) {
            $srcName = if ($lastGuidePad -eq 4) { "DualSense/SwitchPro" } else { "XInput pad $lastGuidePad" }
            $onTv = Test-IsOnTvNow
            $pnFull = Get-Process -Name 'Playnite.FullscreenApp' -ErrorAction SilentlyContinue
            if ($onTv -or $pnFull) {
                try { Add-Content -LiteralPath $log -Value ("{0}  [{1}] 2s Home/PS/Guide release -> Switching back to 32-in Desk Mode" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $srcName) -Encoding UTF8 } catch { }
                if ($pnFull) { $pnFull | ForEach-Object { [void]$_.CloseMainWindow() }; Start-Sleep -Milliseconds 1500 }
                Start-Process -FilePath $ps -WindowStyle Hidden -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$couchScript`"", '-Mode', 'Desk', '-PowerOffTv') | Out-Null
            } else {
                $mediaOrGameOpen = (Test-Path -LiteralPath $gmState) -or [bool](Get-Process -Name 'mpc-hc64','mpc-hc','vlc','mpv','stremio','plex','kodi' -ErrorAction SilentlyContinue)
                if ($mediaOrGameOpen) {
                    try { Add-Content -LiteralPath $log -Value ("{0}  [{1}] 2s Home/PS/Guide release -> Moving active game/movie directly to 48-in LG OLED TV" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $srcName) -Encoding UTF8 } catch { }
                    Start-Process -FilePath $ps -WindowStyle Hidden -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$couchScript`"", '-Mode', 'TV') | Out-Null
                } else {
                    try { Add-Content -LiteralPath $log -Value ("{0}  [{1}] 2s Home/PS/Guide release -> Activating 48-in LG OLED Couch Console Mode + Playnite" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $srcName) -Encoding UTF8 } catch { }
                    Start-Process -FilePath $ps -WindowStyle Hidden -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$couchScript`"", '-Mode', 'TV', '-LaunchPlaynite', '-WaitAndRestore') | Out-Null
                }
            }
            Start-Sleep -Seconds 4
        }
        $holdTicks = 0
    }
    Start-Sleep -Milliseconds 250
}
