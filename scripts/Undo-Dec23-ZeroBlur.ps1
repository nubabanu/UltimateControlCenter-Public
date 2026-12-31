<#
.SYNOPSIS
    Rollback script for the Dec 23, 2026 Zero-Blur Overhaul
    (138 UE/Source/DOOM configs + 29 HKCU\Software registry blur keys + 14 uniquely backed-up My Games/Saved Games configs).
    Note: XComEngine.ini had a shared backup filename across XCOM EW & XCOM 2 Epic and is skipped automatically with a warning.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$GameToolsDir = '',
    [string]$AllBlursBackupDir = '',
    [string]$RegBlursBackupDir = '',
    [switch]$SkipRegistry
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($GameToolsDir)) {
    $GameToolsDir = $PSScriptRoot
}
if ([string]::IsNullOrWhiteSpace($AllBlursBackupDir)) {
    $AllBlursBackupDir = Join-Path $GameToolsDir 'backups\20261223-kill-all-blurs'
}
if ([string]::IsNullOrWhiteSpace($RegBlursBackupDir)) {
    $RegBlursBackupDir = Join-Path $GameToolsDir 'backups\20261223-kill-reg-blurs'
}

$restoredFiles = 0
$restoredReg = 0
$skipped = 0

# 1. Restore UE / Source / DOOM Eternal files
$allManifest = Join-Path $AllBlursBackupDir 'manifest.json'
if (Test-Path -LiteralPath $allManifest) {
    $parsed = Get-Content -LiteralPath $allManifest -Raw | ConvertFrom-Json
    $entries = if ($null -eq $parsed) { @() } elseif ($parsed -is [array]) { $parsed } else { @($parsed) }
    foreach ($e in $entries) {
        if (-not (Test-Path -LiteralPath $e.Backup)) { $skipped++; continue }
        if ($PSCmdlet.ShouldProcess($e.Original, 'Restore pre-zero-blur config')) {
            $parent = Split-Path -Parent $e.Original
            if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            if (Test-Path -LiteralPath $e.Original) {
                $it = Get-Item -LiteralPath $e.Original
                if ($it.IsReadOnly) { Set-ItemProperty -LiteralPath $e.Original -Name IsReadOnly -Value $false }
            }
            Copy-Item -LiteralPath $e.Backup -Destination $e.Original -Force
            $restoredFiles++
        }
    }
} else {
    Write-Warning "Zero-blur file manifest not found: $allManifest"
}

# 2. Restore My Games / Saved Games configs (non-colliding entries)
$regCfgManifest = Join-Path $RegBlursBackupDir 'reg_cfg_manifest.json'
if (Test-Path -LiteralPath $regCfgManifest) {
    $parsedCfg = Get-Content -LiteralPath $regCfgManifest -Raw | ConvertFrom-Json
    $entries = if ($null -eq $parsedCfg) { @() } elseif ($parsedCfg -is [array]) { $parsedCfg } else { @($parsedCfg) }
    foreach ($e in $entries) {
        if (-not (Test-Path -LiteralPath $e.Backup)) { $skipped++; continue }
        if ($PSCmdlet.ShouldProcess($e.Original, 'Restore pre-zero-blur user config')) {
            $parent = Split-Path -Parent $e.Original
            if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            Copy-Item -LiteralPath $e.Backup -Destination $e.Original -Force
            $restoredFiles++
        }
    }
    if (Test-Path -LiteralPath (Join-Path $RegBlursBackupDir 'Config_XComEngine.ini')) {
        Write-Warning 'Skipped Config_XComEngine.ini (ambiguous backup shared between XCOM EW & XCOM 2 Epic).'
    }
}

# 3. Restore HKCU\Software blur registry keys
$regJson = Join-Path $RegBlursBackupDir 'hkcu_blur_backup.json'
if (-not $SkipRegistry -and (Test-Path -LiteralPath $regJson)) {
    $parsedReg = Get-Content -LiteralPath $regJson -Raw | ConvertFrom-Json
    $regEntries = if ($null -eq $parsedReg) { @() } elseif ($parsedReg -is [array]) { $parsedReg } else { @($parsedReg) }
    foreach ($r in $regEntries) {
        $regPath = "HKCU:\$($r.path)"
        if ($PSCmdlet.ShouldProcess("$regPath :: $($r.name)", "Restore value -> $($r.old)")) {
            if (-not (Test-Path -LiteralPath $regPath)) { New-Item -Path $regPath -Force | Out-Null }
            $propType = if ($r.type -eq 1) { 'String' } else { 'DWord' }
            New-ItemProperty -LiteralPath $regPath -Name $r.name -Value $r.old -PropertyType $propType -Force | Out-Null
            $restoredReg++
        }
    }
}

Write-Host "Zero-Blur Rollback complete: files=$restoredFiles, registryKeys=$restoredReg, skipped=$skipped." -ForegroundColor Green
exit 0
