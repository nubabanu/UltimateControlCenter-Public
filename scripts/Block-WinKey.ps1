<#
.SYNOPSIS
    Blocks only the Windows key (left and right) while a game runs, so it cannot throw you out of a fullscreen game.
    Alt+Tab, Alt+F4, Ctrl+Alt+Del and every other key keep working.

.DESCRIPTION
    Started hidden by GameMode-On.ps1 (Playnite runs it before every game) and stopped by GameMode-Off.ps1 (after the game).
    Owner's choice, 30 Nov 2026: "Yes, block Win key in games".
    It also ends by itself:
      - when the stop file winkey-block.stop appears (GameMode-Off.ps1 writes it), or this script runs with -Stop
      - when Playnite is no longer running
      - after 12 hours at most
      - when an anti-cheat program is running (EasyAntiCheat, BattlEye, Vanguard, FACEIT, EA AntiCheat, PunkBuster's in-game
        part PnkBstrB, nProtect, Xigncode): it never runs next to anti-cheat. PunkBuster's always-on service PnkBstrA (installed
        by an old game, runs all the time on this PC) is not counted, or the blocker could never start.
    Uses a standard Windows low-level keyboard hook (the same mechanism Razer Synapse's own Gaming Mode uses).
    No admin rights; changes no settings; nothing persists after it ends. Log: logs\winkey-block.log
    Note: in games that run as administrator, Windows does not let a normal program filter keys, so the key works there.

.EXAMPLE
    .\Block-WinKey.ps1          # start (hidden, by GameMode-On.ps1)
    .\Block-WinKey.ps1 -Stop    # stop
#>
param([switch]$Stop, [int]$MaxHours = 12)
$dir = $PSScriptRoot
$stopFile = Join-Path $dir 'winkey-block.stop'
$pidFile = Join-Path $dir 'winkey-block.pid'
$logDir = Join-Path $dir 'logs'; if (-not (Test-Path $logDir)) { New-Item -ItemType Directory $logDir | Out-Null }
$log = Join-Path $logDir 'winkey-block.log'
function Write-Log($t) { try { Add-Content -Path $log -Value ((Get-Date).ToString('yyyy-MM-dd HH:mm:ss') + '  ' + $t) } catch { } }

if ($Stop) {
    try { Set-Content -Path $stopFile -Value 'stop' } catch { }
    try {
        if (Test-Path $pidFile) {
            $p = [int](Get-Content $pidFile -Raw)
            $proc = Get-Process -Id $p -ErrorAction SilentlyContinue
            if ($proc) { Start-Sleep -Milliseconds 1500; $proc = Get-Process -Id $p -ErrorAction SilentlyContinue; if ($proc) { $proc.Kill(); Write-Log "stop: process $p ended by force" } }
        }
    } catch { }
    return
}

# one instance only
try {
    if (Test-Path $pidFile) {
        $old = [int](Get-Content $pidFile -Raw)
        $op = Get-Process -Id $old -ErrorAction SilentlyContinue
        if ($op -and $op.ProcessName -match 'powershell|pwsh') { Write-Log "start: already running ($old), nothing to do"; return }
    }
} catch { }
try { if (Test-Path $stopFile) { Remove-Item $stopFile -Force } } catch { }
Set-Content -Path $pidFile -Value $PID

$code = @'
using System; using System.Runtime.InteropServices; using System.Diagnostics; using System.Windows.Forms;
public static class GTWinKeyBlock {
  delegate IntPtr LLProc(int nCode, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll", SetLastError=true)] static extern IntPtr SetWindowsHookEx(int id, LLProc fn, IntPtr mod, uint tid);
  [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
  [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string n);
  static IntPtr hook = IntPtr.Zero; static LLProc proc = Callback; public static int Blocked = 0;
  static IntPtr Callback(int nCode, IntPtr w, IntPtr l) {
    if (nCode >= 0) { int vk = Marshal.ReadInt32(l); if (vk == 0x5B || vk == 0x5C) { Blocked++; return (IntPtr)1; } }
    return CallNextHookEx(hook, nCode, w, l);
  }
  static readonly string[] AntiCheat = { "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "BEService_x64", "vgc", "vgtray", "FACEIT", "faceitservice", "EAAntiCheat.GameService", "PnkBstrB", "GameMon", "xhunter1", "ACE-Tray" };
  public static string Run(string stopFile, int maxMinutes) {
    foreach (var n in AntiCheat) if (Process.GetProcessesByName(n).Length > 0) return "not started: anti-cheat running (" + n + ")";
    hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
    if (hook == IntPtr.Zero) return "hook failed, error " + Marshal.GetLastWin32Error();
    string why = "";
    var start = DateTime.Now; var t = new Timer(); t.Interval = 500;
    t.Tick += (s, e) => {
      if (System.IO.File.Exists(stopFile)) why = "stop file";
      else if (Process.GetProcessesByName("Playnite.DesktopApp").Length == 0 && Process.GetProcessesByName("Playnite.FullscreenApp").Length == 0) why = "Playnite not running";
      else if ((DateTime.Now - start).TotalMinutes > maxMinutes) why = "time limit";
      else foreach (var n in AntiCheat) if (Process.GetProcessesByName(n).Length > 0) { why = "anti-cheat started (" + n + ")"; break; }
      if (why != "") { t.Stop(); Application.ExitThread(); }
    };
    t.Start(); Application.Run(); UnhookWindowsHookEx(hook);
    return "ended: " + why + ", Windows key presses blocked: " + Blocked;
  }
}
'@
try {
    Add-Type -TypeDefinition $code -ReferencedAssemblies System.Windows.Forms
    Write-Log "start: blocking the Windows key (pid $PID)"
    $r = [GTWinKeyBlock]::Run($stopFile, $MaxHours * 60)
    Write-Log $r
} catch { Write-Log ("error: " + $_.Exception.Message) }
finally {
    try { if ((Test-Path $pidFile) -and ([int](Get-Content $pidFile -Raw)) -eq $PID) { Remove-Item $pidFile -Force } } catch { }
    try { if (Test-Path $stopFile) { Remove-Item $stopFile -Force } } catch { }
}
