<#
Switch-MonitorMode.ps1 - switch the ASUS XG32UCWMG between its two modes without touching the monitor's buttons,
then let the display tool set every game to the new mode.

  Switch-MonitorMode.ps1               toggle between the two modes
  Switch-MonitorMode.ps1 -Mode 480     1920x1080 at 480 Hz
  Switch-MonitorMode.ps1 -Mode 4K      3840x2160 at 240 Hz
  Switch-MonitorMode.ps1 -Mode Status  show the current mode, change nothing

  -NoGameUpdate   only switch the monitor; do not run Match-GamesToDisplay.ps1 afterwards
  -Quiet          no console output (the log is still written)

How: ASUS's own command-line tool (dwc\win-x64\dwc.exe, "ASUS Display Control CLI", signed by ASUSTeK) sets the monitor's
"Frame Rate Boost" over the display cable (DDC/CI). Windows then sees the other mode within a few seconds.
Tested on this PC on 2026-11-30: 4K 240 -> 1080p 480 -> 4K 240, HDR state kept. Needs no admin rights.
Log: monitor-mode.log in this folder.
#>
param(
    [ValidateSet('Toggle', '480', '4K', 'Status')]
    [string]$Mode = 'Toggle',
    [switch]$NoGameUpdate,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$dwc = Join-Path $PSScriptRoot 'dwc\win-x64\dwc.exe'
$logFile = Join-Path $PSScriptRoot 'monitor-mode.log'
$matchTool = Join-Path $PSScriptRoot 'Match-GamesToDisplay.ps1'

function Write-ModeLog([string]$Text) {
    try { Add-Content -LiteralPath $logFile -Value ("{0}  {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Text) -Encoding UTF8 } catch { }
    if (-not $Quiet) { Write-Host $Text }
}

function Get-WindowsMode {
    $v = Get-CimInstance Win32_VideoController | Where-Object { $_.CurrentHorizontalResolution } | Select-Object -First 1
    if ($v) { '{0}x{1} at {2} Hz' -f $v.CurrentHorizontalResolution, $v.CurrentVerticalResolution, $v.CurrentRefreshRate } else { 'unknown' }
}

function Get-Boost {
    # dwc prints e.g. "Monitor 1: 0" (0 = 4K 240, 1 = 1080p 480)
    $out = (& $dwc get FrameRateBoost 2>&1 | Out-String)
    if ($out -match 'Monitor\s+\d+:\s*([01])\b') { return [int]$Matches[1] }
    return $null
}

if (-not (Test-Path -LiteralPath $dwc)) { Write-ModeLog "ASUS tool not found: $dwc. Nothing changed."; exit 2 }

$now = Get-Boost
if ($null -eq $now) { Write-ModeLog 'The monitor did not answer (is it the ASUS XG32UCWMG, switched on, on DisplayPort?). Nothing changed.'; exit 3 }

if ($Mode -eq 'Status') {
    Write-ModeLog ("Monitor mode: {0}. Windows shows {1}." -f $(if ($now -eq 1) { '1080p 480 Hz' } else { '4K 240 Hz' }), (Get-WindowsMode))
    exit 0
}

$want = switch ($Mode) { '480' { 1 } '4K' { 0 } 'Toggle' { 1 - $now } }
$wantText = if ($want -eq 1) { '1080p 480 Hz' } else { '4K 240 Hz' }
$wantWidth = if ($want -eq 1) { 1920 } else { 3840 }
$wantMinHz = if ($want -eq 1) { 360 } else { 200 }
$wantProfile = if ($want -eq 1) { 'FHD480' } else { '4K240' }

if ($now -eq $want) {
    Write-ModeLog ("Monitor is already in {0} ({1})." -f $wantText, (Get-WindowsMode))
} else {
    $result = (& $dwc set FrameRateBoost $want 2>&1 | Out-String).Trim() -replace '\s+', ' '
    # Wait until Windows shows BOTH the target resolution AND refresh rate (XG32UCWMG transiently reports 4K@120 before negotiating 4K@240!).
    $ok = $false
    foreach ($i in 1..25) {
        Start-Sleep -Seconds 1
        $v = Get-CimInstance Win32_VideoController | Where-Object { $_.CurrentHorizontalResolution } | Select-Object -First 1
        if ($v -and $v.CurrentHorizontalResolution -eq $wantWidth -and $v.CurrentRefreshRate -ge $wantMinHz) {
            Start-Sleep -Seconds 2
            $ok = $true
            break
        }
    }
    Write-ModeLog ("Switched to {0}: {1}. Windows shows {2}{3}" -f $wantText, $result, (Get-WindowsMode), $(if ($ok) { '.' } else { ' (expected mode/Hz did not settle within 25 s).' }))
    if (-not $ok) { exit 4 }
}

if (-not $NoGameUpdate -and (Test-Path -LiteralPath $matchTool)) {
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    & $ps -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $matchTool -Profile $wantProfile -NoBackup -Quiet | Out-Null
    Write-ModeLog ("Games set to {0} (Match-GamesToDisplay, exit code {1})." -f $wantProfile, $LASTEXITCODE)
}

$compTool = Join-Path $PSScriptRoot 'Set-480HzCompetitiveMode.ps1'
if (Test-Path -LiteralPath $compTool) {
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $compState = if ($want -eq 1) { 'On' } else { 'Off' }
    & $ps -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $compTool -State $compState -Quiet | Out-Null
    Write-ModeLog ("480Hz Competitive Input & Shooter Profile -> {0} (exit code {1})." -f $compState, $LASTEXITCODE)
}

$nitsTool = Join-Path $PSScriptRoot 'Sync-HdrPeakNits.ps1'
if (Test-Path -LiteralPath $nitsTool) {
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $nitsTarget = if ($want -eq 1) { 'FHD480' } else { '4K240' }
    & $ps -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $nitsTool -Target $nitsTarget -Quiet | Out-Null
    Write-ModeLog ("3-Tier HDR Peak-Nits Sync -> {0} (exit code {1})." -f $nitsTarget, $LASTEXITCODE)
}
exit 0
