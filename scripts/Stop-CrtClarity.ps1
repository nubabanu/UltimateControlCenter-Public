<#
Stop-CrtClarity.ps1 - "CRT clarity off": close ShaderBeam, then switch the monitor back to 4K 240 Hz.

What the script does, in this order
  1. Asks ShaderBeam to close the normal way (the same as closing its window; it saves its settings to ShaderBeam.ini).
     It waits up to 8 seconds. Only if ShaderBeam does not react at all, the process is ended by force (settings from that
     session are then not saved) and the message says so.
  2. Runs  Switch-MonitorMode.ps1 -Mode 4K -Quiet  (monitor to 3840x2160 at 240 Hz; games and RTSS limits follow as usual).
     This also happens when ShaderBeam was not running, so the shortcut always brings you back to 4K.

How to call it
  Stop-CrtClarity.ps1               do it; messages in the console
  Stop-CrtClarity.ps1 -Popup        the same, but problems come as a small window (used by the Start-menu shortcut "CRT clarity off")
  Stop-CrtClarity.ps1 -WhatIf       only show what would happen; nothing is closed, nothing is switched
  Stop-CrtClarity.ps1 -KeepMonitor  close ShaderBeam only, leave the monitor in the mode it is in

Inside ShaderBeam, Ctrl+Shift+Q quits it as well (the monitor then stays at 480 Hz until you switch it).

Exit codes: 0 done (or -WhatIf) | 2 switch script missing | 3 the monitor switch failed | 6 ShaderBeam could not be closed
Log: crt-clarity.log in this folder.
Written on 2026-11-30. Closing a running ShaderBeam with this script has not been tried on this PC yet.
#>
param(
    [switch]$WhatIf,
    [switch]$Popup,
    [switch]$KeepMonitor,
    [string]$SwitchScript        # default: Switch-MonitorMode.ps1 next to this script
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $SwitchScript) { $SwitchScript = Join-Path $here 'Switch-MonitorMode.ps1' }
$logFile = Join-Path $here 'crt-clarity.log'
$title = 'CRT clarity (ShaderBeam)'

function Write-ClarityLog([string]$Text) {
    if ($WhatIf) { return }
    try { Add-Content -LiteralPath $logFile -Value ("{0}  stop:  {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Text) -Encoding UTF8 } catch { }
}

function Say([string]$Text) {
    Write-Host $Text
    Write-ClarityLog $Text
}

function Show-Problem([string]$Text) {
    Say $Text
    if ($Popup) {
        try { [void](New-Object -ComObject WScript.Shell).Popup($Text, 0, $title, 4096 + 48) } catch { }
    }
}

function Get-WindowsMode {
    $v = Get-CimInstance Win32_VideoController | Where-Object { $_.CurrentHorizontalResolution } | Select-Object -First 1
    if ($v) { '{0}x{1} at {2} Hz' -f $v.CurrentHorizontalResolution, $v.CurrentVerticalResolution, $v.CurrentRefreshRate } else { 'unknown' }
}

# Small Windows helper: the visible top-level windows of one process, and "please close" (WM_CLOSE) for one window.
# Used only when .NET does not find ShaderBeam's main window by itself.
if (-not ('CrtClarityWindows' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class CrtClarityWindows {
    delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public static IntPtr[] VisibleWindows(int processId) {
        List<IntPtr> found = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == (uint)processId && IsWindowVisible(h)) { found.Add(h); }
            return true;
        }, IntPtr.Zero);
        return found.ToArray();
    }
    public static bool AskToClose(IntPtr hWnd) { return PostMessage(hWnd, 0x0010, IntPtr.Zero, IntPtr.Zero); }
}
'@
}

$running = @(Get-Process -Name 'ShaderBeam' -ErrorAction SilentlyContinue)

if ($WhatIf) {
    Write-Host 'WhatIf: nothing is closed and nothing is switched.'
    if ($running.Count) {
        foreach ($p in $running) {
            $wins = @([CrtClarityWindows]::VisibleWindows($p.Id))
            Write-Host ("  ShaderBeam running:    process {0}, {1} visible window(s); would be asked to close, wait up to 8 s" -f $p.Id, $wins.Count)
        }
    } else {
        Write-Host '  ShaderBeam running:    no (nothing to close)'
    }
    Write-Host ("  Windows shows now:     " + (Get-WindowsMode))
    if ($KeepMonitor) { Write-Host '  Monitor:               would be left as it is (-KeepMonitor)' }
    else { Write-Host ("  Would run:             powershell -File `"$SwitchScript`" -Mode 4K -Quiet" + $(if (-not (Test-Path -LiteralPath $SwitchScript -PathType Leaf)) { '   (NOT FOUND)' } else { '' })) }
    exit 0
}

# ---- 1. close ShaderBeam
$exitCode = 0
if (-not $running.Count) {
    Say 'ShaderBeam is not running.'
} else {
    foreach ($p in $running) {
        $asked = $false
        try { $p.Refresh(); if ($p.MainWindowHandle -ne [IntPtr]::Zero) { $asked = $p.CloseMainWindow() } } catch { }
        if (-not $asked) {
            foreach ($h in @([CrtClarityWindows]::VisibleWindows($p.Id))) { if ([CrtClarityWindows]::AskToClose($h)) { $asked = $true } }
        }
        $gone = $false
        try { $gone = $p.WaitForExit(8000) } catch { $gone = $p.HasExited }
        if ($gone) {
            Say ("ShaderBeam (process {0}) closed." -f $p.Id)
        } else {
            try { Stop-Process -Id $p.Id -Force -ErrorAction Stop; [void]$p.WaitForExit(5000) } catch { }
            $still = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
            if ($still) {
                Show-Problem ("ShaderBeam (process {0}) could not be closed. Press Ctrl+Shift+Q, or end ShaderBeam.exe in Task Manager." -f $p.Id)
                $exitCode = 6
            } else {
                Say ("ShaderBeam (process {0}) did not react and was ended by force; settings changed in this session were not saved." -f $p.Id)
            }
        }
    }
}

# ---- 2. monitor back to 4K 240 Hz
if ($KeepMonitor) {
    Say 'Monitor left as it is (-KeepMonitor).'
    exit $exitCode
}
if (-not (Test-Path -LiteralPath $SwitchScript -PathType Leaf)) {
    Show-Problem ("The monitor switch script was not found: $SwitchScript. The monitor was not switched; Windows shows " + (Get-WindowsMode) + '.')
    exit 2
}
$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
& $ps -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $SwitchScript -Mode 4K -Quiet | Out-Null
$switchCode = $LASTEXITCODE
if ($switchCode -ne 0) {
    $why = switch ($switchCode) {
        2 { 'the ASUS tool (dwc.exe) was not found' }
        3 { 'the monitor did not answer' }
        4 { 'the monitor was told to switch, but 3840x2160 did not appear in Windows within 25 seconds' }
        default { 'unknown reason' }
    }
    Show-Problem ("The monitor did not switch back to 4K 240 Hz: $why (Switch-MonitorMode exit code $switchCode). Windows shows " + (Get-WindowsMode) + '. Details: monitor-mode.log.')
    exit 3
}
Say ("Monitor back at " + (Get-WindowsMode) + '.')
exit $exitCode
