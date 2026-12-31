<#
.SYNOPSIS
    OLED Burn-In Shield v2 (Cinema, Browser Video, 48" LG TV & Shifter-Safe Idle Screen Blanker).

.DESCRIPTION
    Protects both the 32" ASUS XG32UCWMG WOLED and 48" LG OLED TV from static desktop/HUD burn-in
    while GUARANTEEING zero blackouts while watching films, YouTube/Netflix streams, or gaming:
      1) Win32 GetLastInputInfo (keyboard & mouse)
      2) XInputGetState packet deltas (Xbox, GameSir Cyclone 2, DS4Windows)
      3) WinMM joyGetPosEx button/stick deltas (native DualSense, DS4, Switch Pro — delta-only so the
         Thrustmaster TH8A H-Shifter parked statically in gear never blocks idle protection!)
      4) CoreAudio peak meter across Console & Multimedia endpoints (windowed OR fullscreen, headphones
         OR 48" LG TV HDMI) with a full 300-second (5-minute) quiet-scene hysteresis buffer
      5) Windows Kernel SystemExecutionState (ES_DISPLAY_REQUIRED) when any media player (MPC-HC, VLC,
         mpv, Stremio, Plex, Kodi) or web browser (Firefox, Chrome, Edge, Brave) is actively playing video
         — protecting even muted videos and WASAPI Exclusive / HDMI bitstreamed Dolby/DTS films!

    Default desktop idle threshold: 360 s (6 min) of true silence + zero input + no active video lock.
#>
param(
    [switch]$Stop,
    [switch]$Status,
    [switch]$TestNow,
    [int]$IdleSeconds = 360
)

$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$stopFile = Join-Path $dir 'oled-guard.stop'
$pidFile  = Join-Path $dir 'oled-guard.pid'
$logDir   = Join-Path $dir 'logs'
if (-not (Test-Path -LiteralPath $logDir)) { New-Item -ItemType Directory -Path $logDir -Force | Out-Null }
$logFile  = Join-Path $logDir 'oled-guard.log'

function Write-GuardLog([string]$Text) {
    try { Add-Content -LiteralPath $logFile -Value ("{0}  {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Text) -Encoding UTF8 } catch { }
}

if ($Status) {
    if (Test-Path -LiteralPath $pidFile) {
        $p = [int](Get-Content -LiteralPath $pidFile -Raw).Trim()
        $proc = Get-Process -Id $p -ErrorAction SilentlyContinue
        if ($proc -and $proc.ProcessName -match 'powershell|pwsh') {
            Write-Host "OLED Burn-In Shield v2: RUNNING (PID $p, desktop threshold ${IdleSeconds}s, cinema-safe)" -ForegroundColor Green
            exit 0
        }
    }
    Write-Host "OLED Burn-In Shield v2: STOPPED" -ForegroundColor Yellow
    exit 1
}

if ($Stop) {
    try { Set-Content -LiteralPath $stopFile -Value 'stop' -Encoding ASCII } catch { }
    if (Test-Path -LiteralPath $pidFile) {
        try {
            $p = [int](Get-Content -LiteralPath $pidFile -Raw).Trim()
            Start-Sleep -Milliseconds 1400
            $proc = Get-Process -Id $p -ErrorAction SilentlyContinue
            if ($proc -and $proc.ProcessName -match 'powershell|pwsh') {
                Stop-Process -Id $p -Force -ErrorAction SilentlyContinue
                Write-GuardLog "stopped by force (PID $p)"
            }
        } catch { }
        Remove-Item -LiteralPath $pidFile -Force -ErrorAction SilentlyContinue
    }
    Remove-Item -LiteralPath $stopFile -Force -ErrorAction SilentlyContinue
    Write-Host "OLED Burn-In Shield stopped." -ForegroundColor Cyan
    exit 0
}

if (-not $TestNow) {
    if (Test-Path -LiteralPath $pidFile) {
        try {
            $oldPid = [int](Get-Content -LiteralPath $pidFile -Raw).Trim()
            $oldProc = Get-Process -Id $oldPid -ErrorAction SilentlyContinue
            if ($oldProc -and $oldProc.ProcessName -match 'powershell|pwsh' -and $oldPid -ne $PID) {
                Write-GuardLog "already running (PID $oldPid); exiting duplicate start"
                exit 0
            }
        } catch { }
    }
    Remove-Item -LiteralPath $stopFile -Force -ErrorAction SilentlyContinue
    Set-Content -LiteralPath $pidFile -Value $PID -Encoding ASCII
}

$cs = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

public static class GTOledShield {
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct XINPUT_STATE {
        public uint dwPacketNumber;
        public ushort wButtons;
        public byte bLeftTrigger, bRightTrigger;
        public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOYINFOEX {
        public uint dwSize, dwFlags, dwXpos, dwYpos, dwZpos, dwRpos, dwUpos, dwVpos, dwButtons, dwButtonNumber, dwPOV, dwReserved1, dwReserved2;
    }

    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    static extern uint XInputGetState14(uint dwUserIndex, out XINPUT_STATE pState);
    [DllImport("winmm.dll")] static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);
    [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int InformationLevel, IntPtr lpInputBuffer, uint nInputBufferSize, out uint lpOutputBuffer, uint nOutputBufferSize);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom {}
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation {
        [PreserveSig] int GetPeakValue(out float pfPeak);
    }

    static uint[] lastPackets = new uint[4];
    static bool xinputInit = false;
    static bool[] xinputConnected = new bool[4];
    static DateTime lastXInputScan = DateTime.MinValue;
    static uint[] lastJoyButtons = new uint[16];
    static uint[] lastJoyX = new uint[16];
    static uint[] lastJoyY = new uint[16];
    static uint[] lastJoyPOV = new uint[16];
    static bool[] joyInit = new bool[16];
    static DateTime lastPadChange = DateTime.UtcNow;
    static DateTime lastAudioActive = DateTime.MinValue;
    static IAudioMeterInformation cachedMeter0 = null;
    static IAudioMeterInformation cachedMeter1 = null;
    static DateTime lastMeterRefresh = DateTime.MinValue;

    static readonly HashSet<string> MediaPlayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "mpc-hc64", "mpc-hc", "mpc-be64", "mpc-be", "vlc", "mpv", "mpvnet",
        "PotPlayerMini64", "PotPlayerMini", "stremio", "plex", "PlexMediaPlayer",
        "jellyfinmediaplayer", "kodi", "Video.UI", "wmplayer"
    };

    static readonly HashSet<string> Browsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "firefox", "chrome", "msedge", "brave", "opera", "vivaldi", "zen"
    };

    public static double GetKbmIdleSeconds() {
        LASTINPUTINFO lii = new LASTINPUTINFO();
        lii.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
        if (!GetLastInputInfo(ref lii)) return 0;
        uint now = (uint)Environment.TickCount;
        uint diff = unchecked(now - lii.dwTime);
        return diff / 1000.0;
    }

    public static double GetCombinedIdleSeconds() {
        try {
            DateTime nowUtc = DateTime.UtcNow;
            bool probeEmpty = !xinputInit || (nowUtc - lastXInputScan).TotalSeconds >= 6.0;
            if (probeEmpty) lastXInputScan = nowUtc;
            for (uint i = 0; i < 4; i++) {
                if (!probeEmpty && !xinputConnected[i]) continue;
                XINPUT_STATE st;
                if (XInputGetState14(i, out st) == 0) {
                    xinputConnected[i] = true;
                    if (!xinputInit) { lastPackets[i] = st.dwPacketNumber; }
                    else if (st.dwPacketNumber != lastPackets[i]) {
                        lastPackets[i] = st.dwPacketNumber;
                        lastPadChange = nowUtc;
                    }
                } else {
                    xinputConnected[i] = false;
                }
            }
            xinputInit = true;
        } catch { }

        // Delta-only WinMM check for native DualSense / DS4 / Switch Pro (ignores static H-shifter held in gear)
        try {
            JOYINFOEX ji = new JOYINFOEX();
            ji.dwSize = (uint)Marshal.SizeOf(typeof(JOYINFOEX));
            ji.dwFlags = 0xFF;
            for (uint j = 0; j < 8; j++) {
                if (joyGetPosEx(j, ref ji) == 0) {
                    if (!joyInit[j]) {
                        lastJoyButtons[j] = ji.dwButtons;
                        lastJoyX[j] = ji.dwXpos;
                        lastJoyY[j] = ji.dwYpos;
                        lastJoyPOV[j] = ji.dwPOV;
                        joyInit[j] = true;
                    } else {
                        bool moved = (ji.dwButtons != lastJoyButtons[j]) ||
                                     (ji.dwPOV != lastJoyPOV[j]) ||
                                     (Math.Abs((int)ji.dwXpos - (int)lastJoyX[j]) > 6500) ||
                                     (Math.Abs((int)ji.dwYpos - (int)lastJoyY[j]) > 6500);
                        if (moved) {
                            lastJoyButtons[j] = ji.dwButtons;
                            lastJoyX[j] = ji.dwXpos;
                            lastJoyY[j] = ji.dwYpos;
                            lastJoyPOV[j] = ji.dwPOV;
                            lastPadChange = DateTime.UtcNow;
                        }
                    }
                } else {
                    joyInit[j] = false;
                }
            }
        } catch { }

        double kbm = GetKbmIdleSeconds();
        double pad = (DateTime.UtcNow - lastPadChange).TotalSeconds;
        return Math.Min(kbm, pad);
    }

    public static bool IsDisplayRequiredByKernel() {
        try {
            uint state = 0;
            if (CallNtPowerInformation(16, IntPtr.Zero, 0, out state, 4) == 0) {
                return (state & 0x00000002u) != 0; // ES_DISPLAY_REQUIRED
            }
        } catch { }
        return false;
    }

    public static bool IsFullscreenOnAnyScreen() {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == GetDesktopWindow() || fg == GetShellWindow()) return false;
        RECT r;
        if (!GetWindowRect(fg, out r)) return false;
        foreach (var scr in Screen.AllScreens) {
            Rectangle b = scr.Bounds;
            if (r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom) return true;
        }
        return false;
    }

    public static bool IsVideoPlaybackHoldingDisplay() {
        bool kernelLock = IsDisplayRequiredByKernel();
        if (!kernelLock) return false;

        // If a dedicated media player is running and ES_DISPLAY_REQUIRED is active, video is actively playing
        // (MPC-HC, VLC, mpv, Plex, Stremio all release ES_DISPLAY_REQUIRED when paused/stopped).
        try {
            foreach (var p in Process.GetProcesses()) {
                string n = "";
                try { n = p.ProcessName; } catch { }
                finally { try { p.Dispose(); } catch { } }
                if (MediaPlayers.Contains(n)) return true;
            }
        } catch { }

        // If foreground window is a web browser (YouTube/Netflix/Disney+/Twitch) and ES_DISPLAY_REQUIRED is active:
        try {
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero) {
                uint pid = 0;
                GetWindowThreadProcessId(fg, out pid);
                if (pid != 0) {
                    using (var fgProc = Process.GetProcessById((int)pid)) {
                        if (Browsers.Contains(fgProc.ProcessName)) return true;
                    }
                }
            }
        } catch { }

        return false;
    }

    static void ReleaseMeter(ref IAudioMeterInformation meter) {
        if (meter != null) {
            try { Marshal.ReleaseComObject(meter); } catch { }
            meter = null;
        }
    }

    static IAudioMeterInformation ResolveEndpointMeter(IMMDeviceEnumerator en, int role) {
        IMMDevice dev = null;
        object obj = null;
        try {
            if (en.GetDefaultAudioEndpoint(0, role, out dev) != 0 || dev == null) return null;
            Guid iid = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
            if (dev.Activate(ref iid, 23, IntPtr.Zero, out obj) != 0 || obj == null) return null;
            return (IAudioMeterInformation)obj;
        } catch {
            if (obj != null) { try { Marshal.ReleaseComObject(obj); } catch { } }
            return null;
        } finally {
            if (dev != null) { try { Marshal.ReleaseComObject(dev); } catch { } }
        }
    }

    static void RefreshAudioMeters() {
        ReleaseMeter(ref cachedMeter0);
        ReleaseMeter(ref cachedMeter1);
        IMMDeviceEnumerator en = null;
        try {
            en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            cachedMeter0 = ResolveEndpointMeter(en, 0); // eConsole
            cachedMeter1 = ResolveEndpointMeter(en, 1); // eMultimedia
        } catch { }
        finally {
            if (en != null) { try { Marshal.ReleaseComObject(en); } catch { } }
        }
        lastMeterRefresh = DateTime.UtcNow;
    }

    static float ReadCachedPeak(ref IAudioMeterInformation meter) {
        if (meter == null) return 0f;
        try {
            float peak = 0f;
            int hr = meter.GetPeakValue(out peak);
            if (hr != 0) {
                ReleaseMeter(ref meter);
                lastMeterRefresh = DateTime.MinValue;
                return 0f;
            }
            return peak;
        } catch {
            ReleaseMeter(ref meter);
            lastMeterRefresh = DateTime.MinValue;
            return 0f;
        }
    }

    public static float GetAudioPeak() {
        try {
            if ((DateTime.UtcNow - lastMeterRefresh).TotalSeconds >= 15.0) {
                RefreshAudioMeters();
            }
            float p0 = ReadCachedPeak(ref cachedMeter0);
            float p1 = ReadCachedPeak(ref cachedMeter1);
            return Math.Max(p0, p1);
        } catch { return 0f; }
    }

    public static string RunPreview(int durationMs) {
        var forms = CreateCurtains(null);
        Cursor.Hide();
        var t = new Timer();
        t.Interval = durationMs;
        t.Tick += (s, e) => { t.Stop(); CloseCurtains(forms); Cursor.Show(); Application.ExitThread(); };
        t.Start();
        Application.Run();
        return "preview ok (" + forms.Count + " screen(s) blanked)";
    }

    static List<Form> CreateCurtains(Action onWake) {
        var list = new List<Form>();
        Point startPt = Cursor.Position;
        foreach (var scr in Screen.AllScreens) {
            var f = new Form();
            f.FormBorderStyle = FormBorderStyle.None;
            f.StartPosition = FormStartPosition.Manual;
            f.Bounds = scr.Bounds;
            f.BackColor = Color.Black;
            f.TopMost = true;
            f.ShowInTaskbar = false;
            f.KeyPreview = true;
            if (onWake != null) {
                f.KeyDown += (s, e) => onWake();
                f.MouseDown += (s, e) => onWake();
                f.MouseMove += (s, e) => {
                    Point cur = Cursor.Position;
                    if (Math.Abs(cur.X - startPt.X) > 3 || Math.Abs(cur.Y - startPt.Y) > 3) onWake();
                };
            }
            f.Show();
            list.Add(f);
        }
        return list;
    }

    static void CloseCurtains(List<Form> list) {
        foreach (var f in list) {
            try { f.Close(); f.Dispose(); } catch { }
        }
        list.Clear();
    }

    class HotkeyMessageWindow : Form {
        readonly Action onToggleTv;
        public HotkeyMessageWindow(Action onToggle) {
            onToggleTv = onToggle;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Minimized;
        }
        protected override void SetVisibleCore(bool value) {
            base.SetVisibleCore(false);
            if (!IsHandleCreated) CreateHandle();
        }
        protected override void WndProc(ref Message m) {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == 1) {
                if (onToggleTv != null) onToggleTv();
                return;
            }
            base.WndProc(ref m);
        }
    }

    public static string RunDaemon(string stopFile, int idleSec, string toggleScript, Action<string> log) {
        List<Form> curtains = new List<Form>();
        bool blanked = false;
        Action wake = () => {
            if (!blanked) return;
            blanked = false;
            CloseCurtains(curtains);
            Cursor.Show();
            log("wake: input detected; OLED curtain lifted");
        };

        DateTime lastHotkeyUtc = DateTime.MinValue;
        var hkWin = new HotkeyMessageWindow(() => {
            if ((DateTime.UtcNow - lastHotkeyUtc).TotalSeconds < 3.0) return;
            lastHotkeyUtc = DateTime.UtcNow;
            if (blanked) wake();
            try {
                if (!string.IsNullOrEmpty(toggleScript) && System.IO.File.Exists(toggleScript)) {
                    var psi = new ProcessStartInfo();
                    psi.FileName = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                    psi.Arguments = "-NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + toggleScript + "\" -Mode Toggle -PowerOffTv";
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    Process.Start(psi);
                    log("hotkey Ctrl+Alt+T -> triggered Switch-CouchTvMode.ps1 -Mode Toggle -PowerOffTv");
                }
            } catch (Exception ex) {
                log("hotkey error: " + ex.Message);
            }
        });
        IntPtr hkHandle = hkWin.Handle;
        // MOD_ALT (0x01) | MOD_CONTROL (0x02) | MOD_NOREPEAT (0x4000) = 0x4003, VK_T = 0x54
        bool hkOk = RegisterHotKey(hkHandle, 1, 0x4003u, 0x54u);
        log("global hotkey Ctrl+Alt+T registered=" + hkOk);

        var timer = new Timer();
        timer.Interval = 3000;
        timer.Tick += (s, e) => {
            if (System.IO.File.Exists(stopFile)) {
                if (blanked) wake();
                timer.Stop();
                Application.ExitThread();
                return;
            }
            double idle = GetCombinedIdleSeconds();
            float peak = GetAudioPeak();
            if (peak > 0.0012f) {
                lastAudioActive = DateTime.UtcNow;
            }

            if (blanked) {
                // Wake immediately on any KBM/controller input OR if audio/video resumes (e.g. remote control / next episode)
                if (idle < 1.2 || peak > 0.008f) {
                    wake();
                    timer.Interval = 3000;
                }
                return;
            }

            // 1. Never blank while audio is playing or within 300s (5 min) of audio (covers any quiet movie dialogue scene, windowed OR fullscreen!)
            double sinceAudio = (lastAudioActive == DateTime.MinValue) ? 999999.0 : (DateTime.UtcNow - lastAudioActive).TotalSeconds;
            if (sinceAudio < 300.0) return;

            // 2. Never blank while a media player or browser video holds ES_DISPLAY_REQUIRED (covers muted videos & HDMI bitstreaming!)
            if (IsVideoPlaybackHoldingDisplay()) return;

            // 3. True idle burn-in protection (6 min static silent desktop; 10 min silent paused fullscreen game)
            bool fs = IsFullscreenOnAnyScreen();
            int threshold = fs ? Math.Max(idleSec, 600) : idleSec;
            if (idle >= threshold) {
                blanked = true;
                curtains = CreateCurtains(wake);
                Cursor.Hide();
                timer.Interval = 300;
                log(string.Format("blank: idle {0:F0}s (fullscreen={1}, silenceSec={2:F0}, audioPeak={3:F4}); {4} screen(s) set to 0-nit RGB(0,0,0)", idle, fs, Math.Min(sinceAudio, 9999), peak, curtains.Count));
            }
        };
        GetCombinedIdleSeconds(); // prime XInput + DirectInput baselines
        timer.Start();
        try {
            Application.Run();
        } finally {
            ReleaseMeter(ref cachedMeter0);
            ReleaseMeter(ref cachedMeter1);
            try { UnregisterHotKey(hkHandle, 1); hkWin.Dispose(); } catch { }
        }
        return "stopped cleanly";
    }
}
'@

Add-Type -TypeDefinition $cs -ReferencedAssemblies @('System.Windows.Forms', 'System.Drawing')

if ($TestNow) {
    Write-GuardLog "test preview: 2.5 s 0-nit screen blank"
    $res = [GTOledShield]::RunPreview(2500)
    Write-Host $res -ForegroundColor Green
    exit 0
}

$toggleScript = Join-Path $dir 'Switch-CouchTvMode.ps1'
Write-GuardLog "started v2 (PID $PID, desktop threshold=${IdleSeconds}s, audio-hysteresis=300s, ES_DISPLAY_REQUIRED+DirectInput+CtrlAltT enabled)"
try {
    [void][GTOledShield]::RunDaemon($stopFile, $IdleSeconds, $toggleScript, [Action[string]]{ param($m) Write-GuardLog $m })
} finally {
    Remove-Item -LiteralPath $pidFile -Force -ErrorAction SilentlyContinue
    Write-GuardLog "exited (PID $PID)"
}
