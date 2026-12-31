<#
.SYNOPSIS
    Offloads all non-game background launchers, Chromium/CEF web-helpers, EdgeWebView2 runtimes,
    Discord versions, and web browsers onto the Ryzen 5 7600X's integrated RDNA 2 iGPU (GpuPreference=1)
    via HKCU:\Software\Microsoft\DirectX\UserGpuPreferences (no admin rights needed).
    Keeps 100% of RX 6950 XT 16 GB VRAM and GPU queues dedicated to games and prevents Chromium 4K 240Hz DSC flashes.
#>
[CmdletBinding(SupportsShouldProcess=$true)]
param(
    [ValidateSet('Apply', 'Undo', 'Status')]
    [string]$Mode = 'Apply',
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$gt = $PSScriptRoot
$docsGt = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'GameTools'
$bkDir = Join-Path $docsGt 'backups\20261220-four-upgrades'
$bkJson = Join-Path $bkDir 'user_gpu_preferences_backup.json'
$regPath = 'HKCU:\Software\Microsoft\DirectX\UserGpuPreferences'

if (-not (Test-Path -LiteralPath $regPath)) {
    New-Item -Path $regPath -Force | Out-Null
}

# Candidate static paths + dynamic versioned globs (strictly UI/browser/webhelper binaries — never game binaries!)
$pf64 = $env:ProgramFiles
$pf86 = ${env:ProgramFiles(x86)}
$apoDir = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\EqualizerAPO' -ErrorAction SilentlyContinue).ConfigPath
if (-not $apoDir) { $apoDir = Join-Path $pf64 'EqualizerAPO\config' }

$staticCandidates = @(
    "$env:LOCALAPPDATA\Playnite\Playnite.DesktopApp.exe",
    "$env:LOCALAPPDATA\Playnite\Playnite.FullscreenApp.exe",
    "$env:LOCALAPPDATA\Playnite\Playnite.BrowserProcess.exe",
    (Join-Path $pf86 'Steam\bin\cef\cef.win64\steamwebhelper.exe'),
    (Join-Path $pf86 'Steam\bin\cef\cef.win7x64\steamwebhelper.exe'),
    (Join-Path $pf86 'Epic Games\Launcher\Engine\Binaries\Win64\EpicWebHelper.exe'),
    (Join-Path $pf86 'Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe'),
    (Join-Path $pf64 'Electronic Arts\EA Desktop\EA Desktop\EADesktop.exe'),
    (Join-Path $pf86 'Ubisoft\Ubisoft Game Launcher\UplayWebCore.exe'),
    (Join-Path $pf86 'GOG Galaxy\GalaxyClient.exe'),
    (Join-Path $pf86 'GOG Galaxy\GalaxyClientHelper.exe'),
    (Join-Path $pf86 'Microsoft\Edge\Application\msedge.exe'),
    (Join-Path $pf64 'Google\Chrome\Application\chrome.exe'),
    (Join-Path $pf64 'Mozilla Firefox\firefox.exe'),
    (Join-Path $pf64 'BraveSoftware\Brave-Browser\Application\brave.exe'),
    "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\Application\brave.exe",
    "$env:LOCALAPPDATA\Programs\Opera\opera.exe",
    "$env:LOCALAPPDATA\Programs\Opera GX\opera.exe",
    (Join-Path (Join-Path ([Environment]::GetFolderPath("MyDocuments")) "GameTools") "CapFrameX\CapFrameX.exe"),
    (Join-Path (Join-Path ([Environment]::GetFolderPath("MyDocuments")) "GameTools") "NucleusCoop\NucleusCoop.exe"),
    (Join-Path $apoDir 'HeSuVi\HeSuVi.exe')
)

# Never pin OBS Studio (obs64.exe) to an integrated iGPU — doing so breaks NVENC/AMF hardware encoding and zero-copy Desktop Duplication!
$neverPinToIgpu = @(
    (Join-Path $pf64 'obs-studio\bin\64bit\obs64.exe')
)

$targets = New-Object System.Collections.Generic.List[string]
foreach ($c in $staticCandidates) {
    if (Test-Path -LiteralPath $c) { $targets.Add($c) }
}
Get-ChildItem -Path "$env:LOCALAPPDATA\Discord\app-*\Discord.exe", "$pf86\Microsoft\EdgeWebView\Application\*\msedgewebview2.exe" -File -ErrorAction SilentlyContinue |
    ForEach-Object { $targets.Add($_.FullName) }

$k = Get-Item -LiteralPath $regPath

if ($Mode -eq 'Status') {
    foreach ($t in ($targets | Sort-Object -Unique)) {
        $v = $k.GetValue($t, '<not set>')
        Write-Host ("  {0} -> {1}" -f $t, $v)
    }
    exit 0
}

if ($Mode -eq 'Undo') {
    if (-not (Test-Path -LiteralPath $bkJson)) {
        if (-not $Quiet) { Write-Host 'No UserGpuPreferences backup found; nothing to undo.' -ForegroundColor Yellow }
        exit 0
    }
    $saved = Get-Content -LiteralPath $bkJson -Raw | ConvertFrom-Json
    foreach ($prop in $saved.added) {
        if ($PSCmdlet.ShouldProcess($prop, 'Remove UserGpuPreferences iGPU pin')) {
            Remove-ItemProperty -LiteralPath $regPath -Name $prop -ErrorAction SilentlyContinue
        }
    }
    foreach ($p in $saved.previous.PSObject.Properties) {
        if ($PSCmdlet.ShouldProcess($p.Name, "Restore UserGpuPreferences to $($p.Value)")) {
            Set-ItemProperty -LiteralPath $regPath -Name $p.Name -Type String -Value ([string]$p.Value)
        }
    }
    if (-not $Quiet) { Write-Host 'Restored UserGpuPreferences to pre-offload state.' -ForegroundColor Green }
    exit 0
}

# Mode = Apply: snapshot initial state once before modifying
if (-not (Test-Path -LiteralPath $bkJson) -and -not $WhatIfPreference) {
    New-Item -ItemType Directory -Path $bkDir -Force | Out-Null
    $prev = [ordered]@{}
    $added = New-Object System.Collections.Generic.List[string]
    foreach ($t in ($targets | Sort-Object -Unique)) {
        $cur = $k.GetValue($t, $null)
        if ($null -ne $cur) { $prev[$t] = [string]$cur }
        else { $added.Add($t) }
    }
    [ordered]@{ savedAt = (Get-Date).ToString('s'); previous = $prev; added = $added } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $bkJson -Encoding UTF8
}

$applied = 0
foreach ($obsExe in ($neverPinToIgpu | Select-Object -Unique)) {
    if ($k.GetValue($obsExe, $null) -eq 'GpuPreference=1;') {
        if ($PSCmdlet.ShouldProcess($obsExe, 'Unpin obs64.exe from iGPU so NVENC/AMF hardware encoder stays available')) {
            Remove-ItemProperty -LiteralPath $regPath -Name $obsExe -ErrorAction SilentlyContinue
        }
    }
}
foreach ($t in ($targets | Sort-Object -Unique)) {
    $cur = $k.GetValue($t, $null)
    if ($cur -ne 'GpuPreference=1;') {
        if ($PSCmdlet.ShouldProcess($t, 'Pin to Ryzen 7600X iGPU (GpuPreference=1;)')) {
            Set-ItemProperty -LiteralPath $regPath -Name $t -Type String -Value 'GpuPreference=1;'
            $applied++
        }
    }
}

if (-not $Quiet) {
    Write-Host ("  igpu offload  {0} launcher/browser/CEF executables pinned to Ryzen 7600X iGPU ({1} newly updated)" -f ($targets | Sort-Object -Unique).Count, $applied) -ForegroundColor DarkGray
}
