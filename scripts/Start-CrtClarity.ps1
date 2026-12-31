<#
Start-CrtClarity.ps1 - "CRT clarity on": switch the monitor to 1080p 480 Hz, then start ShaderBeam.

What it is for
  Some games are locked to 60 frames per second for good. ShaderBeam (github.com/mausimus/ShaderBeam, version 0.2.1, built on
  Blur Busters' CRT beam simulation) is a full-screen overlay that lies on top of the game and shows every 60 Hz frame the way
  a picture tube did: lit for a short moment only, in 8 steps per frame at 480 Hz. No frames are invented. The picture gets
  darker. This is the alternative to frame generation (Lossless Scaling) for fast 2D games.

  WARNING (from ShaderBeam's own README): "This app has the potential to create rapidly flashing images."
  If you are photosensitive, do not use it.

What the script does, in this order
  1. Checks that ShaderBeam is in the folder "ShaderBeam" next to this script and is not running already.
  2. First start only: shows the warning above and asks once whether to go on.
  3. Runs  Switch-MonitorMode.ps1 -Mode 480 -Quiet  (monitor to 1920x1080 at 480 Hz; games and RTSS limits follow as usual).
  4. Checks that Windows really shows 1920x1080 at 480 Hz. If it does not, you get a message and ShaderBeam is NOT started.
  5. Starts ShaderBeam.exe with its own folder as working folder (it reads ShaderBeam.ini and Shaders\ from there).

How to call it
  Start-CrtClarity.ps1            do it; messages in the console
  Start-CrtClarity.ps1 -Popup     the same, but problems and the first-start question come as a small window
                                  (this is what the Start-menu shortcut "CRT clarity on (480 Hz)" uses)
  Start-CrtClarity.ps1 -WhatIf    only show what would happen; nothing is switched, nothing is started
  Start-CrtClarity.ps1 -Yes       skip the first-start question

Keys inside ShaderBeam: Ctrl+Shift+B menu, Ctrl+Shift+G put it back on top of the game, Ctrl+Shift+A restart, Ctrl+Shift+Q quit.
Switch everything off again with Stop-CrtClarity.ps1 (Start menu > GameTools > "CRT clarity off").

One thing a script cannot do: AMD FreeSync must be off for ShaderBeam (its README: "Disable VRR ... ShaderBeam needs to run
at VSync"). Set it once in AMD Software: Gaming > add the program ShaderBeam.exe from the folder below > AMD FreeSync = Off.

Exit codes: 0 started (or already running, or -WhatIf) | 1 you answered No | 2 files missing | 3 the monitor switch failed
            4 Windows does not show 480 Hz | 5 ShaderBeam ended right after the start
Log: crt-clarity.log in this folder.
Written on 2026-11-30. ShaderBeam itself has not been started on this PC yet, so its effect here is untested.
#>
param(
    [switch]$WhatIf,
    [switch]$Popup,
    [switch]$Yes,
    [string]$ShaderBeamFolder,   # default: the folder "ShaderBeam" next to this script
    [string]$SwitchScript        # default: Switch-MonitorMode.ps1 next to this script
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $ShaderBeamFolder) { $ShaderBeamFolder = Join-Path $here 'ShaderBeam' }
if (-not $SwitchScript) { $SwitchScript = Join-Path $here 'Switch-MonitorMode.ps1' }
$exe = Join-Path $ShaderBeamFolder 'ShaderBeam.exe'
$shader = Join-Path $ShaderBeamFolder 'Shaders\CRTBeamSimulator.hlsl'
$ini = Join-Path $ShaderBeamFolder 'ShaderBeam.ini'
$confirmed = Join-Path $ShaderBeamFolder 'first-start-confirmed.txt'
$logFile = Join-Path $here 'crt-clarity.log'
$title = 'CRT clarity (ShaderBeam)'

function Write-ClarityLog([string]$Text) {
    if ($WhatIf) { return }
    try { Add-Content -LiteralPath $logFile -Value ("{0}  start: {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Text) -Encoding UTF8 } catch { }
}

function Say([string]$Text) {
    Write-Host $Text
    Write-ClarityLog $Text
}

# A problem: console line, log line and (with -Popup) a small window that stays until it is closed.
function Stop-WithMessage([string]$Text, [int]$Code) {
    Say $Text
    if ($Popup) {
        try { [void](New-Object -ComObject WScript.Shell).Popup($Text, 0, $title, 4096 + 48) } catch { }
    }
    exit $Code
}

function Get-WindowsMode {
    $v = Get-CimInstance Win32_VideoController | Where-Object { $_.CurrentHorizontalResolution } | Select-Object -First 1
    if ($v) {
        New-Object PSObject -Property @{ Width = [int]$v.CurrentHorizontalResolution; Height = [int]$v.CurrentVerticalResolution; Hz = [int]$v.CurrentRefreshRate }
    } else {
        New-Object PSObject -Property @{ Width = 0; Height = 0; Hz = 0 }
    }
}

function Format-Mode($m) { '{0}x{1} at {2} Hz' -f $m.Width, $m.Height, $m.Hz }

# ---- 1. files and state
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { Stop-WithMessage ("ShaderBeam.exe was not found in $ShaderBeamFolder. Nothing was switched or started.") 2 }
if (-not (Test-Path -LiteralPath $shader -PathType Leaf)) { Stop-WithMessage ("ShaderBeam's shader file is missing: $shader. Nothing was switched or started.") 2 }
if (-not (Test-Path -LiteralPath $SwitchScript -PathType Leaf)) { Stop-WithMessage ("The monitor switch script was not found: $SwitchScript. Nothing was switched or started.") 2 }

$running = @(Get-Process -Name 'ShaderBeam' -ErrorAction SilentlyContinue)
$modeNow = Get-WindowsMode

if ($WhatIf) {
    Write-Host 'WhatIf: nothing is switched and nothing is started.'
    Write-Host ("  ShaderBeam:            $exe")
    if (Test-Path -LiteralPath $ini) {
        $t = Get-Content -LiteralPath $ini -Raw
        $mt = if ($t -match '(?im)^\s*monitorType\s*=\s*(\d+)') { $Matches[1] } else { 'not set' }
        $sg = if ($t -match '(?im)^\s*shaderAdapterNo\s*=\s*(\d+)') { $Matches[1] } else { 'not set' }
        Write-Host ("  ShaderBeam.ini:        monitorType = $mt (1 = OLED), shaderAdapterNo = $sg (0 = first graphics card in its list, 1 = second)")
    } else {
        Write-Host '  ShaderBeam.ini:        not there (ShaderBeam would start with its defaults: monitor type LCD, first graphics card)'
    }
    Write-Host ("  ShaderBeam running:    " + $(if ($running.Count) { 'yes (the script would stop here and change nothing)' } else { 'no' }))
    Write-Host ("  Windows shows now:     " + (Format-Mode $modeNow))
    Write-Host ("  First-start question:  " + $(if ((Test-Path -LiteralPath $confirmed) -or $Yes) { 'already answered, would not be asked' } else { 'would be asked' }))
    Write-Host ("  Would run:             powershell -File `"$SwitchScript`" -Mode 480 -Quiet")
    Write-Host '  Would then check:      Windows shows 1920 wide at 470 Hz or more; if not, stop with a message'
    Write-Host ("  Would then start:      `"$exe`" (working folder $ShaderBeamFolder)")
    exit 0
}

if ($running.Count) {
    Say 'ShaderBeam is running already. Nothing changed. Ctrl+Shift+B shows its menu, Ctrl+Shift+G puts it on top of the game.'
    exit 0
}

# ---- 2. first start: the flashing-image warning, asked once
if (-not $Yes -and -not (Test-Path -LiteralPath $confirmed)) {
    $warn = "ShaderBeam can create rapidly flashing images (warning from its own README). If you are photosensitive, do not use it.`r`n`r`n" +
            "It is a full-screen overlay. Quit it at any time with Ctrl+Shift+Q, or with 'CRT clarity off' in the Start menu.`r`n`r`n" +
            'Switch the monitor to 1080p 480 Hz and start it now?'
    $answerYes = $false
    if ($Popup) {
        try { $answerYes = ((New-Object -ComObject WScript.Shell).Popup($warn, 0, $title, 4096 + 48 + 4 + 256) -eq 6) } catch { $answerYes = $false }
    } else {
        Write-Host $warn
        # In a session that cannot ask (powershell -NonInteractive) Read-Host fails: that counts as No.
        try { $answerYes = ((Read-Host 'Type yes to go on') -match '^(y|yes|j|ja)$') } catch { $answerYes = $false }
    }
    if (-not $answerYes) {
        Say 'Not confirmed. Nothing was switched or started.'
        exit 1
    }
    try { Set-Content -LiteralPath $confirmed -Value ("The flashing-image warning was shown and confirmed on {0}. Delete this file to be asked again." -f (Get-Date -Format 'yyyy-MM-dd HH:mm')) -Encoding ASCII } catch { }
}

# ---- 3. monitor to 1080p 480 Hz
$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
& $ps -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $SwitchScript -Mode 480 -Quiet | Out-Null
$switchCode = $LASTEXITCODE
if ($switchCode -ne 0) {
    $why = switch ($switchCode) {
        2 { 'the ASUS tool (dwc.exe) was not found' }
        3 { 'the monitor did not answer (is it the ASUS XG32UCWMG, switched on, on DisplayPort?)' }
        4 { 'the monitor was told to switch, but 1920x1080 did not appear in Windows within 25 seconds' }
        default { 'unknown reason' }
    }
    Stop-WithMessage ("The monitor did not switch to 1080p 480 Hz: $why (Switch-MonitorMode exit code $switchCode). ShaderBeam was NOT started. Details: monitor-mode.log.") 3
}

# ---- 4. does Windows really show 480 Hz?
$mode = Get-WindowsMode
foreach ($i in 1..5) {
    if ($mode.Width -eq 1920 -and $mode.Hz -ge 470) { break }
    Start-Sleep -Seconds 1
    $mode = Get-WindowsMode
}
if (-not ($mode.Width -eq 1920 -and $mode.Hz -ge 470)) {
    Stop-WithMessage ("The monitor did not switch: Windows shows " + (Format-Mode $mode) + ", not 1920x1080 at 480 Hz. ShaderBeam was NOT started.") 4
}

# ---- 5. start ShaderBeam (elevate CPU scheduling priority to High so 480 Hz 2.08 ms VBlanks never drop)
$p = Start-Process -FilePath $exe -WorkingDirectory $ShaderBeamFolder -PassThru
Start-Sleep -Seconds 3
if ($p.HasExited) {
    Stop-WithMessage ("ShaderBeam ended right after the start (exit code " + $p.ExitCode + "). The monitor is now in 1080p 480 Hz; 'CRT clarity off' switches it back to 4K.") 5
}
try { $p.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::High } catch { }
Say ("ShaderBeam started (process " + $p.Id + "), monitor at " + (Format-Mode $mode) + ". Ctrl+Shift+B menu, Ctrl+Shift+G on top, Ctrl+Shift+A restart, Ctrl+Shift+Q quit. AMD FreeSync must be off for ShaderBeam.exe (AMD Software).")
exit 0
