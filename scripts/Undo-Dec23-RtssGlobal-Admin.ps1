<#
.SYNOPSIS
    Elevated rollback script for Apply-RtssGlobalAnd480Caps-Admin.ps1.
    Restores the latest rtss-caps.bak-*.json and RTSS Profiles\Global backup (Global.bak-*.cfg),
    then re-runs Set-RtssCaps.ps1 -Mode auto. Supports -WhatIf safely without Admin rights.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$SysDir = '',
    [string]$GlobalProfilePath = '',
    [switch]$SkipApply
)
if (-not $SysDir) {
    $gtRoot = $PSScriptRoot
    if ((Split-Path -Leaf $gtRoot) -ieq 'scripts') {
        $p1 = Split-Path -Parent $gtRoot
        if ((Split-Path -Leaf $p1) -ieq 'ControlCenter') { $gtRoot = Split-Path -Parent $p1 }
    }
    $cand = Join-Path $gtRoot 'SystemState\rtss'
    $SysDir = if (Test-Path -LiteralPath $cand) { $cand } else { Join-Path ([Environment]::GetFolderPath('CommonDocuments')) 'GameTools-System' }
}
if (-not $GlobalProfilePath) {
    $rtssReg = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\WOW6432Node\Unwinder\RTSS' -ErrorAction SilentlyContinue).InstallDir
    $rtssBase = if ($rtssReg -and (Test-Path -LiteralPath $rtssReg)) { $rtssReg } else { Join-Path ${env:ProgramFiles(x86)} 'RivaTuner Statistics Server' }
    $GlobalProfilePath = Join-Path $rtssBase 'Profiles\Global'
}

$ErrorActionPreference = 'Stop'
$isWhatIf = [bool]$WhatIfPreference
if (-not $isWhatIf -and -not $SkipApply) {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        Write-Host 'Please run Undo-Dec23-RtssGlobal-Admin.ps1 elevated (UAC) to restore system RTSS files.' -ForegroundColor Red
        exit 1
    }
}

$capsDst = Join-Path $SysDir 'rtss-caps.json'
$latestCapsBak = Get-ChildItem -LiteralPath $SysDir -Filter 'rtss-caps.bak-*.json' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
$latestGlobalBak = Get-ChildItem -LiteralPath $SysDir -Filter 'Global.bak-*.cfg' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

$restored = 0
if ($latestCapsBak) {
    if ($PSCmdlet.ShouldProcess($capsDst, "Restore from $($latestCapsBak.Name)")) {
        Copy-Item -LiteralPath $latestCapsBak.FullName -Destination $capsDst -Force
        $restored++
    }
} else {
    Write-Host "No rtss-caps.bak-*.json backup found in $SysDir (Apply-RtssGlobalAnd480Caps-Admin.ps1 has not created one yet)." -ForegroundColor Yellow
}

if ($latestGlobalBak) {
    if ($PSCmdlet.ShouldProcess($GlobalProfilePath, "Restore from $($latestGlobalBak.Name)")) {
        Copy-Item -LiteralPath $latestGlobalBak.FullName -Destination $GlobalProfilePath -Force
        $restored++
    }
} else {
    Write-Host "No Global.bak-*.cfg backup found in $SysDir (Global profile untouched by Apply script yet)." -ForegroundColor Yellow
}

if (-not $SkipApply -and $restored -gt 0) {
    $setScript = Join-Path $SysDir 'Set-RtssCaps.ps1'
    if (Test-Path -LiteralPath $setScript) {
        if ($PSCmdlet.ShouldProcess($setScript, 'Re-apply restored RTSS caps (-Mode auto)')) {
            & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $setScript -Mode auto
        }
    }
}

Write-Host "RTSS Global Rollback check complete ($restored item(s) restored)." -ForegroundColor Green
exit 0
