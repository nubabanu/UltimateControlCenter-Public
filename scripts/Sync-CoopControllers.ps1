<#
.SYNOPSIS
    Zero-Click Multi-Controller Co-Op & Sim-Rig Synchronizer:
      1) Auto-starts DS4Windows silently (-m) when any PS5 DualSense, PS4 DS4 (054C), or Switch Pro (057E)
         controller is connected (once ViGEmBus driver is installed) so Player 2/3/4 join as clean XInput pads!
      2) Configures HidHide (once installed) to:
         - Whitelist DS4Windows.exe, PowerShell GameTools daemons, and GameSir Connect
         - Hide Thrustmaster Wheel & TH8A Shifter (VID_044F) during non-racing / Co-Op games so they never
           steal Player 1/2 controller slots, and UNHIDE them automatically for Racing Sims & Desktop!
         - Hide raw Sony/Nintendo DirectInput duplicates while DS4Windows is active (zero double-input!)
         - Hide GameSir Cyclone 2's duplicate secondary HID interface (IG_01) while keeping Xbox XInput (IG_00) active!
#>
param(
    [ValidateSet('GameStart', 'GameStop', 'CheckPads')]
    [string]$Phase = 'GameStart',
    [string]$GameName = '',
    [switch]$WhatIf
)

$ErrorActionPreference = 'Continue'
$gt      = $PSScriptRoot
$ds4Exe  = Join-Path $gt 'DS4Windows\DS4Windows.exe'
$hhReg   = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\Nefarius Software Solutions e.U.\HidHide' -ErrorAction SilentlyContinue).Path
$hhCli   = if ($hhReg -and (Test-Path -LiteralPath (Join-Path $hhReg 'x64\HidHideCLI.exe'))) { Join-Path $hhReg 'x64\HidHideCLI.exe' } else { Join-Path $env:ProgramFiles 'Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe' }
$pauseF  = Join-Path $gt 'ds4w-pause.flag'
$logFile = Join-Path $gt 'logs\coop-controllers.log'

function Write-CoopLog([string]$msg) {
    try { Add-Content -LiteralPath $logFile -Value ("{0}  [{1}] {2}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Phase, $msg) -Encoding UTF8 } catch { }
}

# 1. Detect connected controllers
$pnp = @(Get-PnpDevice -PresentOnly -Class 'HIDClass','XboxComposite','XnaComposite' -ErrorAction SilentlyContinue)
$hasSonyOrNintendo = [bool]($pnp | Where-Object { $_.InstanceId -match '(?i)VID_(054C|057E)' })
$vigemInstalled    = [bool](Get-Service -Name 'ViGEmBus' -ErrorAction SilentlyContinue)

# Auto-wake DS4Windows silently if Sony/Nintendo pad is present and ViGEmBus is installed
$ds4Running = [bool](Get-Process -Name 'DS4Windows' -ErrorAction SilentlyContinue)
if ($hasSonyOrNintendo -and $vigemInstalled -and (-not $ds4Running) -and (-not (Test-Path -LiteralPath $pauseF))) {
    if ($WhatIf) {
        Write-Host '  coop pads     would auto-start DS4Windows silently (-m) for Sony/Nintendo controller' -ForegroundColor DarkGray
    } elseif (Test-Path -LiteralPath $ds4Exe) {
        Start-Process -FilePath $ds4Exe -ArgumentList '-m' -WorkingDirectory (Split-Path -Parent $ds4Exe)
        $ds4Running = $true
        Write-CoopLog "Auto-started DS4Windows (-m) for connected Sony/Nintendo controller."
    }
}

if ($Phase -eq 'CheckPads') { exit 0 }

# 2. Smart HidHide Device Cloaking (if HidHideCLI is installed)
if (-not (Test-Path -LiteralPath $hhCli)) { exit 0 }

$racingProcs = @('BeamNG.drive.x64', 'BeamNG.drive', 'acs', 'acs_x86', 'AssettoCorsa', 'Content Manager', 'F1_25', 'ASN_App_PcDx9_Final', 'TaxiLife-Win64-Shipping')
$isRacing = ($GameName -match '(?i)(BeamNG|Assetto Corsa|F1 25|Sonic.*Racing|Taxi Life|Forza|Dirt|WRC|Project CARS)')
if (-not $isRacing) {
    foreach ($rp in $racingProcs) {
        if ([Diagnostics.Process]::GetProcessesByName($rp).Length -gt 0) { $isRacing = $true; break }
    }
}

if ($WhatIf) {
    Write-Host ("  coop hidhide  would sync HidHide (racing={0}, ds4w={1})" -f $isRacing, $ds4Running) -ForegroundColor DarkGray
    exit 0
}

try {
    # Ensure essential apps are whitelisted so DS4Windows & GameTools always see raw hardware
    $whitelist = @(
        $ds4Exe,
        (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\gamesir_connect\gamesir_connect.exe')
    )
    foreach ($app in $whitelist) {
        if (Test-Path -LiteralPath $app) { [void](& $hhCli --app-reg "$app" 2>&1) }
    }

    # Query HidHide's exact device instance list JSON
    $devOut = (& $hhCli --dev-gaming 2>&1 | Out-String)
    $instancePaths = [regex]::Matches($devOut, '"deviceInstancePath"\s*:\s*"([^"]+)"') | ForEach-Object { $_.Groups[1].Value -replace '\\\\', '\' }

    foreach ($inst in $instancePaths) {
        # Thrustmaster Wheel & TH8A Shifter (VID_044F): hide in non-racing games, unhide in racing games & on GameStop!
        if ($inst -match '(?i)VID_044F') {
            if ($Phase -eq 'GameStart' -and (-not $isRacing)) {
                [void](& $hhCli --dev-hide "$inst" 2>&1)
            } else {
                [void](& $hhCli --dev-unhide "$inst" 2>&1)
            }
        }
        # Raw Sony (054C) & Nintendo (057E) pads: hide ONLY while DS4Windows is running (prevents Co-Op double-input!)
        elseif ($inst -match '(?i)VID_(054C|057E)') {
            if ($ds4Running) { [void](& $hhCli --dev-hide "$inst" 2>&1) }
            else             { [void](& $hhCli --dev-unhide "$inst" 2>&1) }
        }
        # GameSir Cyclone 2 secondary non-XInput HID interface (IG_01): hide duplicate DirectInput while keeping IG_00 XInput untouched!
        elseif ($inst -match '(?i)VID_3537.*IG_01') {
            if ($Phase -eq 'GameStart') { [void](& $hhCli --dev-hide "$inst" 2>&1) }
            else                        { [void](& $hhCli --dev-unhide "$inst" 2>&1) }
        }
    }

    if ($Phase -eq 'GameStart') {
        [void](& $hhCli --cloak-on 2>&1)
        Write-CoopLog "HidHide active (racing=$isRacing, ds4w=$ds4Running, game='$GameName')."
    } elseif ($Phase -eq 'GameStop' -and (-not $ds4Running)) {
        [void](& $hhCli --cloak-off 2>&1)
    }
} catch {
    Write-CoopLog "HidHide sync warning: $($_.Exception.Message)"
}
