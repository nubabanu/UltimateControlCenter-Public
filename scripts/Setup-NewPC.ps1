<#
.SYNOPSIS
    Bootstraps Ultimate Control Center + GameTools scripts on a fresh Windows 10/11 PC.
    Idempotent and safe: supports -WhatIf to preview every action without touching the PC.
    Generates pc-profile.json using auto-detection (no personal paths/IPs/MACs hardcoded).
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$TargetDir = '',
    [string]$SourceScriptsDir = '',
    [switch]$InstallTools,
    [switch]$SkipShortcuts
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($TargetDir)) {
    $TargetDir = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'GameTools'
}
if ([string]::IsNullOrWhiteSpace($SourceScriptsDir)) {
    $SourceScriptsDir = Join-Path $PSScriptRoot 'scripts'
}

function Write-Step([string]$msg) { Write-Host "[Setup] $msg" -ForegroundColor Cyan }

Write-Step "Target GameTools dir: $TargetDir"
Write-Step "Source scripts dir:   $SourceScriptsDir"

# 1. Create standard directory layout
$dirs = @(
    $TargetDir,
    (Join-Path $TargetDir 'backups'),
    (Join-Path $TargetDir 'logs'),
    (Join-Path $TargetDir 'tools'),
    (Join-Path $TargetDir 'CoopSaveVault'),
    (Join-Path $TargetDir 'mpv-watch-later'),
    (Join-Path $TargetDir 'ReShadeAddons'),
    (Join-Path $TargetDir 'VideoShaders')
)
foreach ($d in $dirs) {
    if (-not (Test-Path -LiteralPath $d)) {
        if ($PSCmdlet.ShouldProcess($d, 'Create directory')) {
            New-Item -ItemType Directory -Path $d -Force | Out-Null
        }
    }
}

# 2. Deploy bundled PowerShell / CMD automation scripts (never overwrite user configs)
if (Test-Path -LiteralPath $SourceScriptsDir) {
    $scripts = Get-ChildItem -LiteralPath $SourceScriptsDir -File | Where-Object { $_.Extension -in '.ps1', '.cmd' }
    $copied = 0
    foreach ($s in $scripts) {
        $dst = Join-Path $TargetDir $s.Name
        if ($PSCmdlet.ShouldProcess($dst, 'Deploy script')) {
            Copy-Item -LiteralPath $s.FullName -Destination $dst -Force
            $copied++
        }
    }
    Write-Step "Scripts processed: $copied / $($scripts.Count)"

    $tplDir = Join-Path $SourceScriptsDir 'templates'
    if (Test-Path -LiteralPath $tplDir) {
        foreach ($tpl in Get-ChildItem -LiteralPath $tplDir -File) {
            $outName = $tpl.Name -replace '\.template\.', '.'
            $dst = Join-Path $TargetDir $outName
            if (-not (Test-Path -LiteralPath $dst)) {
                if ($PSCmdlet.ShouldProcess($dst, 'Seed default template config')) {
                    Copy-Item -LiteralPath $tpl.FullName -Destination $dst -Force
                }
            }
        }
    }
} else {
    Write-Warning "Scripts directory not found: $SourceScriptsDir"
}

# 3. Generate portable pc-profile.json if missing
$profilePath = Join-Path $TargetDir 'pc-profile.json'
if (-not (Test-Path -LiteralPath $profilePath)) {
    $userDir = $env:USERPROFILE
    $docsDir = [Environment]::GetFolderPath('MyDocuments')
    $steamPath = Join-Path ${env:ProgramFiles(x86)} 'Steam'
    try {
        $regSteam = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name 'SteamPath' -ErrorAction SilentlyContinue).SteamPath
        if ($regSteam) { $steamPath = $regSteam -replace '/', '\' }
    } catch {}

    $vaultCandidates = @(Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Name -ne 'C' } | ForEach-Object {
        (Join-Path "$($_.Name):\" 'Games'), (Join-Path "$($_.Name):\" 'Spiele')
    } | Where-Object { Test-Path -LiteralPath $_ })
    $primaryVault = if ($vaultCandidates.Count -gt 0) { $vaultCandidates[0] } else { Join-Path $userDir 'Games' }

    $filmRoots = @(Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Name -ne 'Z' } | ForEach-Object {
        (Join-Path "$($_.Name):\" 'Movies'), (Join-Path "$($_.Name):\" 'films')
    } | Where-Object { Test-Path -LiteralPath $_ })
    if ($filmRoots.Count -eq 0) { $filmRoots = @(Join-Path $userDir 'Videos\Movies') }

    $seriesRoots = @(Get-PSDrive -PSProvider FileSystem | ForEach-Object {
        (Join-Path "$($_.Name):\" 'Series'), (Join-Path "$($_.Name):\" 'TV')
    } | Where-Object { Test-Path -LiteralPath $_ })

    $profileObj = [ordered]@{
        SchemaVersion        = 1
        MachineName          = $env:COMPUTERNAME
        UserProfileDir       = $userDir
        GameToolsDir         = $TargetDir
        WorkspaceDir         = $PSScriptRoot
        DownloadsDir         = (Join-Path $userDir 'Downloads')
        PrimaryGameVault     = $primaryVault
        ExtraGameVaults      = @($vaultCandidates | Select-Object -Skip 1)
        PrimaryFilmDir       = $filmRoots[0]
        FilmRoots            = $filmRoots
        ArchiveFilmRoot      = ''
        SeriesRoots          = $seriesRoots
        DisableArchiveHddWake = $true
        SteamRoot            = $steamPath
        ActiveSteamUserId    = ''
        SpecialKOsdPath      = (Join-Path $docsDir 'My Mods\SpecialK\Global\osd.ini')
        LocalAiLauncherCmd   = (Join-Path $TargetDir 'LocalAI\llama-vulkan\Start-Llama-Vulkan-WebUI.cmd')
        DeskDisplayLabel     = 'Primary Desk Monitor'
        TvDisplayLabel       = 'Secondary TV'
        PeakNitsDesk4k       = 1000
        PeakNitsDesk480      = 500
        PeakNitsTv           = 800
        LgTvName             = ''
        LgTvIp               = ''
        LgTvMac              = ''
        BroadcastIp          = '255.255.255.255'
    }

    if ($PSCmdlet.ShouldProcess($profilePath, 'Write auto-detected pc-profile.json')) {
        $profileObj | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $profilePath -Encoding UTF8
    }
    Write-Step "Auto-detected profile ready: $profilePath"
} else {
    Write-Step "Keeping existing pc-profile.json: $profilePath"
}

# 4. Check external tool prerequisites (and optionally install via winget)
$checks = @(
    @{ Name = 'dotnet9'; Check = { [bool](Get-Command dotnet -ErrorAction SilentlyContinue) }; Winget = 'Microsoft.DotNet.DesktopRuntime.9' },
    @{ Name = 'ffmpeg';  Check = { [bool](Get-Command ffmpeg -ErrorAction SilentlyContinue) }; Winget = 'Gyan.FFmpeg' },
    @{ Name = 'yt-dlp';  Check = { [bool](Get-Command yt-dlp -ErrorAction SilentlyContinue) }; Winget = 'yt-dlp.yt-dlp' },
    @{ Name = 'mpv';     Check = { (Test-Path (Join-Path $env:ProgramFiles 'MPV Player\mpv.exe')) -or [bool](Get-Command mpv -ErrorAction SilentlyContinue) }; Winget = 'shinchiro.mpv' },
    @{ Name = '7-Zip';   Check = { (Test-Path (Join-Path $env:ProgramFiles '7-Zip\7z.exe')) -or [bool](Get-Command 7z -ErrorAction SilentlyContinue) }; Winget = '7zip.7zip' },
    @{ Name = 'RTSS';    Check = { Test-Path (Join-Path ${env:ProgramFiles(x86)} 'RivaTuner Statistics Server\RTSS.exe') }; Winget = 'Guru3D.RTSS' }
)
$missingTools = @()
foreach ($c in $checks) {
    $ok = & $c.Check
    if ($ok) {
        Write-Host "  [OK] $($c.Name)" -ForegroundColor Green
    } else {
        Write-Host "  [MISSING] $($c.Name) (winget id: $($c.Winget))" -ForegroundColor Yellow
        $missingTools += $c
    }
}

if ($InstallTools -and $missingTools.Count -gt 0) {
    $wg = Get-Command winget -ErrorAction SilentlyContinue
    if ($wg) {
        foreach ($m in $missingTools) {
            if ($PSCmdlet.ShouldProcess($m.Winget, 'Install via winget')) {
                & winget.exe install --id $m.Winget -e --accept-source-agreements --accept-package-agreements
            }
        }
    } else {
        Write-Warning 'winget is not available; install missing tools manually.'
    }
}

# 5. Optional Desktop shortcut if published exe exists
$exePath = Join-Path $PSScriptRoot 'app\UltimateControlCenter.exe'
if (-not $SkipShortcuts -and (Test-Path -LiteralPath $exePath)) {
    $lnkPath = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Ultimate Control Center.lnk'
    if ($PSCmdlet.ShouldProcess($lnkPath, 'Create Desktop shortcut')) {
        $ws = New-Object -ComObject WScript.Shell
        $sc = $ws.CreateShortcut($lnkPath)
        $sc.TargetPath = $exePath
        $sc.WorkingDirectory = Split-Path -Parent $exePath
        $sc.Description = 'Ultimate Control Center'
        $sc.Save()
    }
}

Write-Host 'Setup-NewPC complete! Run UltimateControlCenter.exe to launch (first run auto-completes pc-profile.json).' -ForegroundColor Green
exit 0
