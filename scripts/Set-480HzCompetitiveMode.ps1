<#
Set-480HzCompetitiveMode.ps1 - Live competitive 1080p @ 480 Hz optimization toggle (auto-invoked by Switch-MonitorMode.ps1 / Ctrl+Alt+F12).

  -State On     Applies live raw 1:1 mouse/keyboard settings (SystemParametersInfo, no reboot),
                checks USB selective suspend OFF, backs up & switches DOOM Eternal (DOOMEternalConfig.local)
                to 1920x1080 exclusive fullscreen with VSync/blur/grain/CA OFF (for 460 FPS VRR clarity),
                and writes mode480-competitive.flag.
  -State Off    Restores DOOM Eternal's exact 4K 240 Hz config from backup and removes mode480-competitive.flag.
  -State Status Reports current state without modifying anything.
#>
param(
    [ValidateSet('On', 'Off', 'Status')]
    [string]$State = 'Status',
    [switch]$Quiet
)

$ErrorActionPreference = 'Continue'
$gtDir   = $PSScriptRoot
if ((Split-Path -Leaf $gtDir) -ieq 'scripts') {
    $p1 = Split-Path -Parent $gtDir
    if ((Split-Path -Leaf $p1) -ieq 'ControlCenter') { $gtDir = Split-Path -Parent $p1 }
}
$flag    = Join-Path $gtDir 'mode480-competitive.flag'
$logFile = Join-Path $gtDir 'monitor-mode.log'
$doomCfg = Join-Path $env:USERPROFILE 'Saved Games\id Software\DOOMEternal\base\DOOMEternalConfig.local'
$doomBak = "$doomCfg.bak-4k240"

# Dynamically locate DOOM Eternal (& any configured competitive high-Hz roster game) across PcProfile game vaults
$vaults = [System.Collections.Generic.List[string]]::new()
$profFile = Join-Path $gtDir 'pc-profile.json'
if (Test-Path -LiteralPath $profFile) {
    try {
        $profObj = Get-Content -LiteralPath $profFile -Raw | ConvertFrom-Json
        if ($profObj.PrimaryGameVault) { $vaults.Add(($profObj.PrimaryGameVault -replace '(?i)\{GameToolsDir\}', $gtDir)) }
        foreach ($ev in @($profObj.ExtraGameVaults)) {
            if ($ev) { $vaults.Add(($ev -replace '(?i)\{GameToolsDir\}', $gtDir)) }
        }
    } catch { }
}
$doomReshadeIni = ''
foreach ($v in $vaults) {
    $cand = Join-Path $v 'DOOM Eternal\ReShade.ini'
    if (Test-Path -LiteralPath $cand) { $doomReshadeIni = $cand; break }
}

function Set-RenoDxPeakNits([string]$IniPath, [int]$Nits) {
    if (-not (Test-Path -LiteralPath $IniPath)) { return $false }
    $raw = Get-Content -LiteralPath $IniPath -Raw
    $val = "$Nits.000000"
    if ([regex]::IsMatch($raw, '(?mi)^ToneMapPeakNits\s*=\s*\d+(?:\.\d+)?')) {
        $next = [regex]::Replace($raw, '(?mi)^(ToneMapPeakNits\s*=\s*)\d+(?:\.\d+)?', "`${1}$val")
    } else {
        $nl = if ($raw.Contains("`r`n")) { "`r`n" } else { "`n" }
        $next = $raw.TrimEnd("`r", "`n") + $nl + $nl + '[renodx-preset1]' + $nl + "ToneMapPeakNits=$val" + $nl
    }
    if ($next -ne $raw) {
        [System.IO.File]::WriteAllText($IniPath, $next, (New-Object System.Text.UTF8Encoding($false)))
        return $true
    }
    return $false
}

function Write-CompLog([string]$Text) {
    try { Add-Content -LiteralPath $logFile -Value ("{0}  [480Hz-Comp] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Text) -Encoding UTF8 } catch { }
    if (-not $Quiet) { Write-Host "[480Hz-Comp] $Text" }
}

function Set-Cvar([string]$Text, [string]$Name, [string]$Value) {
    $pat = "(?m)^$([regex]::Escape($Name))\s+`"[^`"]*`""
    if ([regex]::IsMatch($Text, $pat)) {
        return [regex]::Replace($Text, $pat, "$Name `"$Value`"")
    }
    $nl = if ($Text.Contains("`r`n")) { "`r`n" } else { "`n" }
    return ($Text.TrimEnd("`r", "`n") + $nl + "$Name `"$Value`"" + $nl)
}

function Apply-RawMouseAndKeyboard {
    # Live Win32 SystemParametersInfo (takes effect immediately without sign-out)
    if (-not ('UccInputTune' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class UccInputTune {
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);
}
"@ | Out-Null
    }
    # Raw 1:1 mouse (zero Enhance Pointer Precision acceleration)
    Set-ItemProperty -Path 'HKCU:\Control Panel\Mouse' -Name 'MouseSpeed' -Value '0' -Type String
    Set-ItemProperty -Path 'HKCU:\Control Panel\Mouse' -Name 'MouseThreshold1' -Value '0' -Type String
    Set-ItemProperty -Path 'HKCU:\Control Panel\Mouse' -Name 'MouseThreshold2' -Value '0' -Type String
    [void][UccInputTune]::SystemParametersInfo(0x0004, 0, [int[]]@(0, 0, 0), 0x03) # SPI_SETMOUSE

    # Fastest keyboard repeat (Delay=0, Speed=31)
    Set-ItemProperty -Path 'HKCU:\Control Panel\Keyboard' -Name 'KeyboardDelay' -Value '0' -Type String
    Set-ItemProperty -Path 'HKCU:\Control Panel\Keyboard' -Name 'KeyboardSpeed' -Value '31' -Type String
    [void][UccInputTune]::SystemParametersInfo(0x0017, 0, [IntPtr]::Zero, 0x03)  # SPI_SETKEYBOARDDELAY = 0
    [void][UccInputTune]::SystemParametersInfo(0x000B, 31, [IntPtr]::Zero, 0x03) # SPI_SETKEYBOARDSPEED = 31

    # Disable StickyKeys / FilterKeys / ToggleKeys shortcuts so Shift/Ctrl spam never stalls input
    foreach ($k in @(
        'HKCU:\Control Panel\Accessibility\StickyKeys',
        'HKCU:\Control Panel\Accessibility\Keyboard Response',
        'HKCU:\Control Panel\Accessibility\ToggleKeys'
    )) {
        if (Test-Path -LiteralPath $k) {
            Set-ItemProperty -Path $k -Name 'Flags' -Value '2' -Type String
        }
    }

    # Ensure USB Selective Suspend stays OFF on active power scheme (no polling drops)
    try {
        powercfg /setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0 | Out-Null
        powercfg /setactive SCHEME_CURRENT | Out-Null
    } catch { }
}

if ($State -eq 'Status') {
    $on = Test-Path -LiteralPath $flag
    $ms = (Get-ItemProperty 'HKCU:\Control Panel\Mouse').MouseSpeed
    $kd = (Get-ItemProperty 'HKCU:\Control Panel\Keyboard').KeyboardDelay
    $ks = (Get-ItemProperty 'HKCU:\Control Panel\Keyboard').KeyboardSpeed
    $gtr = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\kernel' -Name 'GlobalTimerResolutionRequests' -ErrorAction SilentlyContinue).GlobalTimerResolutionRequests
    $dw = if (Test-Path $doomCfg) { (Select-String -Path $doomCfg -Pattern 'r_windowWidth' | Select-Object -First 1).Line } else { 'missing' }
    $rn = if (Test-Path $doomReshadeIni) { (Select-String -Path $doomReshadeIni -Pattern 'ToneMapPeakNits' | Select-Object -First 1).Line } else { 'missing' }
    Write-CompLog "Active=$on | MouseSpeed=$ms (0=raw) | KbdDelay=$kd KbdSpeed=$ks | GlobalTimer=$gtr | DOOM=$dw | $rn"
    exit 0
}

function Apply-ExtraShooterOptimizations([int]$TargetFps) {
    # STRAFTAT (Unity registry — skip if running)
    if (-not (Get-Process -Name 'STRAFTAT' -ErrorAction SilentlyContinue)) {
        try {
            reg.exe add "HKCU\Software\LemaitreBros\STRAFTAT" /v motionBlur_h4255461778 /t REG_DWORD /d 0 /f | Out-Null
            reg.exe add "HKCU\Software\LemaitreBros\STRAFTAT" /v useVsync_h2394040535 /t REG_DWORD /d 0 /f | Out-Null
            reg.exe add "HKCU\Software\LemaitreBros\STRAFTAT" /v targetFpsToggle_h1527795683 /t REG_DWORD /d 1 /f | Out-Null
            reg.exe add "HKCU\Software\LemaitreBros\STRAFTAT" /v targetFps_h1702173489 /t REG_DWORD /d $TargetFps /f | Out-Null
        } catch { }
    }
    # Prodeus (skip if running)
    $proCfg = Join-Path $env:USERPROFILE 'AppData\LocalLow\BoundingBoxSoftware\Prodeus\Settings\GameSettings.info'
    if ((Test-Path -LiteralPath $proCfg) -and (-not (Get-Process -Name 'Prodeus' -ErrorAction SilentlyContinue))) {
        try {
            $raw = [System.IO.File]::ReadAllText($proCfg)
            $nxt = [regex]::Replace($raw, '(?mi)^useVSync\s*=\s*\w+', 'useVSync=False')
            $nxt = [regex]::Replace($nxt, '(?mi)^targetFrameRate\s*=\s*\d+', "targetFrameRate=$TargetFps")
            if ($nxt -ne $raw) { [System.IO.File]::WriteAllText($proCfg, $nxt, (New-Object System.Text.UTF8Encoding($false))) }
        } catch { }
    }
    # AMID EVIL (skip if running)
    $aeCfg = Join-Path $env:LOCALAPPDATA 'AmidEvil\Saved\Config\WindowsNoEditor\GameUserSettings.ini'
    if ((Test-Path -LiteralPath $aeCfg) -and (-not (Get-Process -Name 'AmidEvil-Win64-Shipping' -ErrorAction SilentlyContinue))) {
        try {
            $raw = [System.IO.File]::ReadAllText($aeCfg)
            $nxt = [regex]::Replace($raw, '(?mi)^bUseVSync\s*=\s*\w+', 'bUseVSync=False')
            $nxt = [regex]::Replace($nxt, '(?mi)^FrameRateLimit\s*=\s*[\d\.]+', "FrameRateLimit=$TargetFps.000000")
            if ($nxt -ne $raw) { [System.IO.File]::WriteAllText($aeCfg, $nxt, (New-Object System.Text.UTF8Encoding($false))) }
        } catch { }
    }
}

$doomRunning = [bool](Get-Process -Name 'DOOMEternalx64vk' -ErrorAction SilentlyContinue)

if ($State -eq 'On') {
    Apply-RawMouseAndKeyboard
    Apply-ExtraShooterOptimizations 460
    $doomMsg = 'DOOM skipped (running)'
    if ((Test-Path -LiteralPath $doomCfg) -and (-not $doomRunning)) {
        if (-not (Test-Path -LiteralPath $doomBak)) {
            Copy-Item -LiteralPath $doomCfg -Destination $doomBak -Force
        }
        $raw = Get-Content -LiteralPath $doomCfg -Raw
        $next = $raw
        $next = Set-Cvar $next 'r_windowWidth' '1920'
        $next = Set-Cvar $next 'r_windowHeight' '1080'
        $next = Set-Cvar $next 'r_fullscreen' '2'          # Exclusive Fullscreen (lowest latency on id Tech 7)
        $next = Set-Cvar $next 'r_swapInterval' '0'        # VSync OFF (RTSS caps cleanly at 460 FPS VRR)
        $next = Set-Cvar $next 'r_motionBlur' '0'          # Zero motion blur for 480 Hz 2.08 ms MPRT
        $next = Set-Cvar $next 'r_chromaticAberration' '0' # Crisp 1080p edges
        $next = Set-Cvar $next 'r_filmGrain' '0'           # Clean visual clarity
        $next = Set-Cvar $next 'r_dof' '0'                 # No depth-of-field blur
        $next = Set-Cvar $next 'r_blurRadialScale' '0'
        [System.IO.File]::WriteAllText($doomCfg, $next, (New-Object System.Text.UTF8Encoding($false)))
        [void](Set-RenoDxPeakNits $doomReshadeIni 500)
        $doomMsg = 'DOOM -> 1920x1080 Exclusive FS, VSync/Blur/Grain/CA OFF, RenoDX ToneMapPeakNits=500 (True Black 400)'
    } elseif (-not $doomRunning) {
        [void](Set-RenoDxPeakNits $doomReshadeIni 500)
    }
    Set-Content -LiteralPath $flag -Value (Get-Date -Format 'o') -Encoding ASCII
    Write-CompLog "ON: Raw 1:1 Mouse + Max Kbd Repeat + Accessibility OFF + USB Suspend OFF | $doomMsg"
    exit 0
}

# -State Off (restore 4K 240 Hz desk defaults)
Apply-ExtraShooterOptimizations 230
$doomMsg = 'DOOM skipped (running)'
if (-not $doomRunning) {
    [void](Set-RenoDxPeakNits $doomReshadeIni 1200)
    if (Test-Path -LiteralPath $doomBak) {
        Copy-Item -LiteralPath $doomBak -Destination $doomCfg -Force
        $doomMsg = 'DOOM restored from .bak-4k240 (3840x2160 Exclusive FS, RenoDX ToneMapPeakNits=1200)'
    } elseif (Test-Path -LiteralPath $doomCfg) {
        $raw = Get-Content -LiteralPath $doomCfg -Raw
        $next = Set-Cvar (Set-Cvar (Set-Cvar $raw 'r_windowWidth' '3840') 'r_windowHeight' '2160') 'r_fullscreen' '2'
        [System.IO.File]::WriteAllText($doomCfg, $next, (New-Object System.Text.UTF8Encoding($false)))
        $doomMsg = 'DOOM -> 3840x2160 Exclusive FS, RenoDX ToneMapPeakNits=1200'
    }
}
if (Test-Path -LiteralPath $flag) { Remove-Item -LiteralPath $flag -Force -ErrorAction SilentlyContinue }
Write-CompLog "OFF (4K 240 Hz): $doomMsg"
exit 0
