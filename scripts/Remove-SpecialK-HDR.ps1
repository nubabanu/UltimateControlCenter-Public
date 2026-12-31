<#
.SYNOPSIS
    Removes Special K (the general HDR tool, used for games without an HDR mod of their own) from the game
    folders it was put into on 2026-11-30.

.DESCRIPTION
    Reads specialk-hdr-installs.json (same folder; one JSON object per line, a copy of the install log).
    For every recorded game it deletes exactly the two files that were added next to the game's exe:
        dxgi.dll           (Special K itself, renamed; only if it still is that file)
        default_dxgi.ini   (the pre-set HDR values)
    With -IncludeGenerated it also deletes what Special K wrote itself on its first start:
        dxgi.ini           (its settings for this game; only if the file really is a Special K configuration)
        logs\*.log         (its own log files; the folder goes too if nothing else is left in it)
    With -RestoreAutoHdr it puts the Windows Auto HDR entry of the exe back to what it was before the install.
    A file whose content is no longer the installed one is left alone and listed, unless -Force is given.
    A running game is skipped.

    Not touched: the game's own files, the RTSS profiles (they keep "UseDetours=1", which is harmless; changing them
    needs admin rights), and Special K's shared folder Documents\My Mods\SpecialK (delete it by hand once no game
    uses Special K any more).

    Works in Windows PowerShell 5.1 and PowerShell 7. Needs no admin rights.

.PARAMETER Game
    Optional name filter. Part of the name is enough ("Witness"); wildcards work ("Escape*").
    Without it every recorded game is processed.

.PARAMETER IncludeGenerated
    Also delete dxgi.ini and Special K's log files in the game folder.

.PARAMETER RestoreAutoHdr
    Also put the Auto HDR entry (HKCU\Software\Microsoft\DirectX\UserGpuPreferences) back to its old value.

.PARAMETER Force
    Also delete recorded files whose content changed since the install.

.PARAMETER WhatIf
    Only shows what would be removed. Changes nothing.

.EXAMPLE
    .\Remove-SpecialK-HDR.ps1 -WhatIf
.EXAMPLE
    .\Remove-SpecialK-HDR.ps1 -Game "Nex Machina" -IncludeGenerated -RestoreAutoHdr
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [Parameter(Position = 0)][string]$Game,
    [switch]$IncludeGenerated,
    [switch]$RestoreAutoHdr,
    [switch]$Force,
    [Parameter(DontShow = $true)][string]$LogPath
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if (-not $LogPath) { $LogPath = Join-Path $PSScriptRoot 'specialk-hdr-installs.json' }
if (-not (Test-Path -LiteralPath $LogPath -PathType Leaf)) {
    Write-Host "Install list not found: $LogPath" -ForegroundColor Red
    exit 1
}

# log files Special K 26.10 writes into <game folder>\logs
$SkLogNames = @('dxgi.log', 'modules.log', 'crash.log', 'dxgi_budget.log', 'eos.log', 'galaxy.log', 'game_output.log',
    'installer.log', 'platform.log', 'steam_api.log', 'textures.log', 'preloads.log', 'input.log')
$GpuKey = 'HKCU:\Software\Microsoft\DirectX\UserGpuPreferences'

function Get-Prop($obj, [string]$name) {
    if ($null -eq $obj) { return $null }
    $p = $obj.PSObject.Properties[$name]
    if ($null -eq $p) { return $null }
    return $p.Value
}
function Get-Sha256([string]$path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $fs = [IO.File]::OpenRead($path)
    try { return ([BitConverter]::ToString($sha.ComputeHash($fs)) -replace '-', '').ToLowerInvariant() }
    finally { $fs.Dispose(); $sha.Dispose() }
}
function Test-Under([string]$path, [string]$folder) {
    $root = $folder.TrimEnd('\') + '\'
    try { $full = [IO.Path]::GetFullPath($path) } catch { return $false }
    return $full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)
}
function Test-SpecialKIni([string]$path) {
    # true when the file is a Special K configuration (it always has sections named [SpecialK....])
    try {
        $bytes = [IO.File]::ReadAllBytes($path)
        if ($bytes.Length -gt 4MB) { return $false }
        $a = [Text.Encoding]::Unicode.GetString($bytes)
        $b = [Text.Encoding]::UTF8.GetString($bytes)
        return ($a.Contains('[SpecialK.') -or $b.Contains('[SpecialK.'))
    } catch { return $false }
}

$records = @()
$raw = @(Get-Content -LiteralPath $LogPath -Encoding UTF8 | Where-Object { $_ -and $_.Trim() })
$n = 0
foreach ($line in $raw) {
    $n++
    try { $records += ($line | ConvertFrom-Json) }
    catch { Write-Host "Line $n of the install list cannot be read and is ignored." -ForegroundColor Yellow }
}
$records = @($records | Where-Object { (Get-Prop $_ 'installed') -eq $true })
if ($records.Count -eq 0) { Write-Host 'The install list contains no Special K install.'; exit 0 }

if ($Game) {
    if ($Game -match '[\*\?]') { $pattern = $Game } else { $pattern = '*' + [System.Management.Automation.WildcardPattern]::Escape($Game) + '*' }
    $selected = @($records | Where-Object { $_.game -like $pattern })
    if ($selected.Count -eq 0) {
        Write-Host "No recorded game matches '$Game'. Recorded games:" -ForegroundColor Yellow
        $records | ForEach-Object { Write-Host "  $($_.game)" }
        exit 1
    }
} else {
    $selected = $records
}

$isWhatIf = [bool]$WhatIfPreference
$stats = @{ removed = 0; gone = 0; changed = 0; dirs = 0; registry = 0; skippedGames = 0; errors = 0; leftovers = 0 }

foreach ($r in $selected) {
    Write-Host ''
    Write-Host "== $($r.game)" -ForegroundColor Cyan
    $exeDir = [string](Get-Prop $r 'exe_dir')
    $exePath = [string](Get-Prop $r 'exe_to_start')
    if (-not $exeDir) { Write-Host '   record has no exe_dir: skipped' -ForegroundColor Yellow; $stats.skippedGames++; continue }

    $running = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
            $p = $null; try { $p = $_.Path } catch { }
            $p -and $p.StartsWith($exeDir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) })
    if ($running.Count -gt 0) {
        Write-Host "   a program is running from this folder ($(($running | ForEach-Object { $_.Name } | Select-Object -Unique) -join ', ')): close the game and run this script again. Skipped." -ForegroundColor Yellow
        $stats.skippedGames++
        continue
    }

    $hashes = @{}
    foreach ($d in @(Get-Prop $r 'file_details')) { if ($d) { $hashes[([string]$d.path).ToLowerInvariant()] = [string]$d.sha256 } }

    # ---- the two installed files --------------------------------------------------------------
    foreach ($f in @(Get-Prop $r 'files_added')) {
        $f = [string]$f
        if (-not $f) { continue }
        if (-not (Test-Under $f $exeDir)) { Write-Host "   outside the game folder, ignored: $f" -ForegroundColor Yellow; $stats.errors++; continue }
        if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { Write-Host "   already gone: $f"; $stats.gone++; continue }
        $want = $hashes[$f.ToLowerInvariant()]
        if ($want -and -not $Force) {
            if ((Get-Sha256 $f) -ne $want) {
                Write-Host "   CHANGED since the install, left alone (use -Force to delete it anyway): $f" -ForegroundColor Yellow
                $stats.changed++
                continue
            }
        }
        if ($PSCmdlet.ShouldProcess($f, 'Delete file added by the Special K install')) {
            try { Remove-Item -LiteralPath $f -Force; Write-Host "   deleted: $f"; $stats.removed++ }
            catch { Write-Host "   could not delete $f : $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
        }
    }

    # ---- what Special K wrote itself ----------------------------------------------------------
    $ini = Join-Path $exeDir 'dxgi.ini'
    if (Test-Path -LiteralPath $ini -PathType Leaf) {
        if (-not (Test-SpecialKIni $ini)) {
            Write-Host "   left in place (not a Special K configuration): $ini" -ForegroundColor Yellow
            $stats.leftovers++
        } elseif ($IncludeGenerated) {
            if ($PSCmdlet.ShouldProcess($ini, 'Delete configuration written by Special K')) {
                try { Remove-Item -LiteralPath $ini -Force; Write-Host "   deleted: $ini"; $stats.removed++ }
                catch { Write-Host "   could not delete $ini : $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
            }
        } else {
            Write-Host "   left in place (Special K's settings; harmless without dxgi.dll; -IncludeGenerated deletes it): $ini"
            $stats.leftovers++
        }
    }
    $logs = Join-Path $exeDir 'logs'
    if (Test-Path -LiteralPath $logs -PathType Container) {
        $mine = @(Get-ChildItem -LiteralPath $logs -File -Force | Where-Object { $SkLogNames -contains $_.Name.ToLowerInvariant() })
        if ($IncludeGenerated) {
            foreach ($m in $mine) {
                if ($PSCmdlet.ShouldProcess($m.FullName, 'Delete log file written by Special K')) {
                    try { Remove-Item -LiteralPath $m.FullName -Force; Write-Host "   deleted: $($m.FullName)"; $stats.removed++ }
                    catch { Write-Host "   could not delete $($m.FullName) : $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
                }
            }
            $mineSet = @{}; foreach ($m in $mine) { $mineSet[$m.FullName.ToLowerInvariant()] = $true }
            $rest = @(Get-ChildItem -LiteralPath $logs -Recurse -Force | Where-Object { -not ($isWhatIf -and $mineSet.ContainsKey($_.FullName.ToLowerInvariant())) })
            $existedBefore = (Get-Prop $r 'logs_dir_existed_before') -eq $true
            if ($rest.Count -eq 0 -and -not $existedBefore) {
                if ($PSCmdlet.ShouldProcess($logs, 'Remove empty logs folder created by Special K')) {
                    try { [IO.Directory]::Delete($logs, $false); Write-Host "   removed folder: $logs"; $stats.dirs++ }
                    catch { Write-Host "   could not remove folder $logs : $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
                }
            } elseif ($existedBefore) {
                Write-Host "   folder kept (it was there before the install and holds the game's own files): $logs"
            } elseif ($rest.Count -gt 0) {
                Write-Host "   folder kept, it still holds $($rest.Count) item(s) this script does not know: $logs" -ForegroundColor Yellow
                $stats.leftovers++
            }
        } elseif ($mine.Count -gt 0) {
            Write-Host "   left in place ($($mine.Count) log file(s) of Special K; -IncludeGenerated deletes them): $logs"
            $stats.leftovers++
        }
    }

    # ---- Windows Auto HDR entry ---------------------------------------------------------------
    foreach ($c in @(Get-Prop $r 'registry_changes')) {
        if ($null -eq $c) { continue }
        $name = [string](Get-Prop $c 'value_name'); $old = Get-Prop $c 'old'; $new = [string](Get-Prop $c 'new')
        if (-not $name) { continue }
        $now = $null
        try { $pp = (Get-ItemProperty -LiteralPath $GpuKey -ErrorAction Stop).PSObject.Properties[$name]; if ($pp) { $now = [string]$pp.Value } } catch { }
        if (-not $RestoreAutoHdr) {
            if ($null -ne $now -and $now -eq $new) { Write-Host "   Auto HDR stays switched off for this exe (-RestoreAutoHdr puts the old entry back)" }
            continue
        }
        if ($null -eq $now) { Write-Host '   Auto HDR entry is already gone'; continue }
        if ($now -ne $new) { Write-Host "   Auto HDR entry was changed since the install ('$now'), left alone" -ForegroundColor Yellow; $stats.leftovers++; continue }
        if ($null -eq $old) {
            if ($PSCmdlet.ShouldProcess("$name (Auto HDR entry)", 'Remove the entry added by the install')) {
                try { Remove-ItemProperty -LiteralPath $GpuKey -Name $name; Write-Host '   Auto HDR entry removed (Windows default applies again)'; $stats.registry++ }
                catch { Write-Host "   could not remove the Auto HDR entry: $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
            }
        } else {
            if ($PSCmdlet.ShouldProcess("$name (Auto HDR entry)", "Set back to '$old'")) {
                try { Set-ItemProperty -LiteralPath $GpuKey -Name $name -Value ([string]$old); Write-Host "   Auto HDR entry set back to '$old'"; $stats.registry++ }
                catch { Write-Host "   could not set the Auto HDR entry back: $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
            }
        }
    }
}

Write-Host ''
if ($isWhatIf) { Write-Host 'WhatIf: nothing was changed.' -ForegroundColor Green }
Write-Host ("Games: {0} | files deleted: {1} | already gone: {2} | folders removed: {3} | Auto HDR entries restored: {4} | changed and left alone: {5} | left in place: {6} | games skipped: {7} | problems: {8}" -f `
    $selected.Count, $stats.removed, $stats.gone, $stats.dirs, $stats.registry, $stats.changed, $stats.leftovers, $stats.skippedGames, $stats.errors)
$shared = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'My Mods\SpecialK'
if (Test-Path -LiteralPath $shared) { Write-Host "Special K's shared folder is left alone: $shared (delete it by hand when no game uses Special K any more)." }
Write-Host 'The RTSS profiles of these games keep "UseDetours=1" (harmless). The games no longer need Windows HDR switched on: take them out of the HDR tag in Playnite.'
