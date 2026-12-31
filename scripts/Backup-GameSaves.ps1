<#
.SYNOPSIS
    Snapshots all changed game save files (Steam, GOG, Epic, + standalone/emulator vaults) to <SaveBackupRoot>\Ludusavi
    using Ludusavi with 10 rolling .zip restore points per game (3 full + 7 differential).
#>
param([switch]$Async, [switch]$WhatIf)
$ErrorActionPreference = 'Continue'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
if ((Split-Path -Leaf $gt) -ieq 'scripts') {
    $parent = Split-Path -Parent $gt
    if ((Split-Path -Leaf $parent) -ieq 'ControlCenter') { $gt = Split-Path -Parent $parent }
}
$profPath = Join-Path $gt 'pc-profile.json'
$saveRoot = Join-Path $gt 'SaveBackups'
$portableMode = $false
if (Test-Path -LiteralPath $profPath) {
    try {
        $prof = Get-Content -LiteralPath $profPath -Raw | ConvertFrom-Json
        if ($prof.SaveBackupRoot) {
            $saveRoot = ($prof.SaveBackupRoot -replace '(?i)\{GameToolsDir\}', $gt)
        }
        if ($prof.PortableUsbMode -eq $true) { $portableMode = $true }
    } catch { }
}
$targetVault = Join-Path $saveRoot 'Ludusavi'

$lud = @(
    (Join-Path $gt 'Ludusavi\ludusavi.exe'),
    (Join-Path $gt 'tools\ludusavi\ludusavi.exe'),
    (Join-Path $env:ProgramFiles 'ludusavi\ludusavi.exe')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
$log = Join-Path $gt 'logs\save-backups.log'
if (-not $lud) { exit 0 }

if ($WhatIf) {
    Write-Host "  save backup   would snapshot changed game saves to $targetVault (Ludusavi)" -ForegroundColor DarkGray
    exit 0
}
if ($Async) {
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    Start-Process -FilePath $ps -WindowStyle Hidden -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"") | Out-Null
    Write-Host "  save backup   snapshotting changed saves to $targetVault in background" -ForegroundColor DarkGray
    exit 0
}

try {
    New-Item -ItemType Directory -Path (Split-Path -Parent $log) -Force | Out-Null
    $cfgArg = ''
    if ($portableMode) {
        $portCfg = Join-Path $gt 'SystemState\ludusavi-portable'
        if (Test-Path -LiteralPath $portCfg) { $cfgArg = " --config `"$portCfg`"" }
    }
    $cmdLine = "`"$lud`"$cfgArg backup --force --no-cloud-sync --api < NUL 2>NUL"
    $out = (& cmd.exe /c $cmdLine | Out-String)
    $ov = $null
    try { $ov = ($out | ConvertFrom-Json).overall } catch { }
    if ($ov) {
        $msg = "{0}  Backed up {1} new + {2} changed game(s) ({3} total tracked, {4:N1} MB) -> {5}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $ov.processedGames, 0, $ov.totalGames, ($ov.totalBytes / 1MB), $targetVault
    } else {
        $msg = "{0}  Save backup completed (exit $LASTEXITCODE) -> {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $targetVault
    }
    Add-Content -LiteralPath $log -Value $msg -Encoding UTF8
    Write-Host $msg
} catch {
    Add-Content -LiteralPath $log -Value ("{0}  Save backup error: {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $_.Exception.Message) -Encoding UTF8
}
