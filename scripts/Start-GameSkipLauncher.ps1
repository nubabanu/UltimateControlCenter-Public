<#
Start-GameSkipLauncher.ps1 - starts a game whose exe first shows its own small settings launcher, and presses that launcher's
start button by itself, so the game starts straight away.

Used by Playnite's Play button for: Manhunt (launcher window "Manhunt launcher", button "Play").
Hold SHIFT while the game starts to get the launcher as normal (to change resolution or display settings).
It only sends a click to the named button of the named window of the game it started; it changes no game file.
Written 2026-11-30 (main session). Works in Windows PowerShell 5.1 and PowerShell 7.

Example:
  powershell -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File Start-GameSkipLauncher.ps1 -Exe "D:\Games\Manhunt\Manhunt\manhunt.exe" -Window "Manhunt launcher" -Button "Play"
#>
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Window,
    [string]$Button = 'Play',
    [string]$Arguments = '',
    [int]$TimeoutSeconds = 30
)
$ErrorActionPreference = 'Stop'
$log = Join-Path $PSScriptRoot 'logs\skip-launcher.log'
function Write-Log([string]$m) { try { Add-Content -LiteralPath $log -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $m) -Encoding UTF8 } catch { } }
if (-not ('GTSkipLauncher' -as [type])) {
Add-Type @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class GTSkipLauncher {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc f, IntPtr l);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int k);
  static string Txt(IntPtr h) { var s = new StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
  public static IntPtr FindTop(int pid, string title) {
    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h) && Txt(h) == title) { found = h; return false; } return true; }, IntPtr.Zero);
    return found; }
  public static IntPtr FindButton(IntPtr parent, string text) {
    IntPtr found = IntPtr.Zero; string want = text.Replace("&", "");
    EnumChildWindows(parent, (h, l) => { var c = new StringBuilder(64); GetClassName(h, c, 64);
      if (c.ToString().Equals("Button", StringComparison.OrdinalIgnoreCase) && Txt(h).Replace("&", "").Equals(want, StringComparison.OrdinalIgnoreCase)) { found = h; return false; } return true; }, IntPtr.Zero);
    return found; }
}
"@
}
$dir = Split-Path -Parent $Exe
$p = if ($Arguments) { Start-Process -FilePath $Exe -ArgumentList $Arguments -WorkingDirectory $dir -PassThru } else { Start-Process -FilePath $Exe -WorkingDirectory $dir -PassThru }
Write-Log "started $Exe (pid $($p.Id))"
if (([GTSkipLauncher]::GetAsyncKeyState(0x10) -band 0x8000) -ne 0) { Write-Log 'SHIFT held: launcher left for the player'; return }
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while ((Get-Date) -lt $deadline -and -not $p.HasExited) {
    $w = [GTSkipLauncher]::FindTop($p.Id, $Window)
    if ($w -ne [IntPtr]::Zero) {
        Start-Sleep -Milliseconds 300
        $b = [GTSkipLauncher]::FindButton($w, $Button)
        if ($b -ne [IntPtr]::Zero) { [void][GTSkipLauncher]::SendMessage($b, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero); Write-Log "pressed '$Button' in '$Window'"; return }
    }
    Start-Sleep -Milliseconds 200
}
Write-Log "launcher window '$Window' not seen within $TimeoutSeconds s (or the game ended); nothing pressed"
