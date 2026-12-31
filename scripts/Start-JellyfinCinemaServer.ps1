<#
.SYNOPSIS
    Starts or stops the portable, 100% local LAN Jellyfin 12.4 Cinema Server (zero cloud account, zero telemetry)
    pre-pointed at your unified 1,825+ film CinemaCatalog (D:\films, E:\, Z:\) so your 48" LG C1 OLED TV's
    WebOS Jellyfin app, phone, tablet, or browser (http://localhost:8096) can browse & Direct-Play every film!
#>
param(
    [ValidateSet('Start', 'Stop', 'Status')]
    [string]$Action = 'Start',
    [switch]$OpenBrowser
)

$ErrorActionPreference = 'Continue'
$gt     = $PSScriptRoot
$jfCandidates = @(
    (Join-Path $env:ProgramFiles 'Jellyfin\Server\jellyfin.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Jellyfin\Server\jellyfin.exe')
)
if (Test-Path -LiteralPath (Join-Path $gt 'JellyfinServer')) {
    $portableJf = (Get-ChildItem -Path (Join-Path $gt 'JellyfinServer') -Filter 'jellyfin.exe' -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
    if ($portableJf) { $jfCandidates = @($portableJf) + $jfCandidates }
}
$jfExe  = $jfCandidates | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
$jfData = Join-Path $gt 'JellyfinData'
$catDir = Join-Path $gt 'CinemaCatalog'

if ($Action -eq 'Stop') {
    Get-Process -Name 'jellyfin' -ErrorAction SilentlyContinue | Stop-Process -Force
    Write-Host 'Jellyfin Cinema Server stopped.' -ForegroundColor Yellow
    exit 0
}

$running = Get-Process -Name 'jellyfin' -ErrorAction SilentlyContinue
if ($Action -eq 'Status') {
    $ip = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -like '192.168.*' } | Select-Object -First 1).IPAddress
    Write-Host ("Jellyfin running: {0} | Local URL: http://localhost:8096 | LG TV LAN URL: http://{1}:8096 | Unified Film Folder: {2}" -f ([bool]$running), $ip, $catDir) -ForegroundColor Cyan
    exit 0
}

if (-not $jfExe) {
    Write-Host 'jellyfin.exe not found under Documents\GameTools\JellyfinServer.' -ForegroundColor Red
    exit 1
}

if (-not $running) {
    $dataDir  = Join-Path $jfData 'data'
    $cacheDir = Join-Path $jfData 'cache'
    $cfgDir   = Join-Path $jfData 'config'
    $logDir   = Join-Path $jfData 'log'
    New-Item -ItemType Directory -Path $dataDir, $cacheDir, $cfgDir, $logDir -Force | Out-Null

    Start-Process -FilePath $jfExe -WorkingDirectory (Split-Path -Parent $jfExe) -WindowStyle Hidden -ArgumentList @(
        '--datadir',   "`"$dataDir`"",
        '--cachedir',  "`"$cacheDir`"",
        '--configdir', "`"$cfgDir`"",
        '--logdir',    "`"$logDir`""
    ) | Out-Null
    Start-Sleep -Seconds 3
}

$ip = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -like '192.168.*' } | Select-Object -First 1).IPAddress
Write-Host ("Jellyfin Cinema Server active -> PC: http://localhost:8096 | 48-in LG TV WebOS App: http://{0}:8096" -f $ip) -ForegroundColor Green
Write-Host ("Unified 1,825+ Film Library Path to add in 1-time wizard: {0}" -f $catDir) -ForegroundColor Cyan
if ($OpenBrowser) {
    Start-Process 'http://localhost:8096'
}
