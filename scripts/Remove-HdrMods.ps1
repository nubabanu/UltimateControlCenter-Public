<#
.SYNOPSIS
    Removes the HDR mods (ReShade + RenoDX / Luma) that the audit of 2026-11-29 put into game folders.

.DESCRIPTION
    Reads hdr-installs.json (same folder; one JSON object per line, a copy of the install log).
    For every recorded game it
      - deletes exactly the files listed under "files_added" (nothing else),
      - removes the folders listed under "dirs_added" if they are empty afterwards,
      - restores every config file listed under "config_changes" from its backup
        (clears the read-only flag the install set, copies the backup back, checks it,
        then deletes that backup).
    A file whose content is no longer the one that was installed (for example because another
    tool has replaced dxgi.dll since) is left alone and listed, unless -Force is given.
    A running game is skipped. Files that ReShade writes itself on the first start
    (ReShade.ini, ReShade.log, ReShadePreset.ini) are only listed, unless -IncludeGenerated is given.

    Works in Windows PowerShell 5.1 and PowerShell 7. Needs no admin rights. Changes no Windows settings.
    Call of Duty: Black Ops (2010) is not part of this list: its folder was not touched by the HDR install.

.PARAMETER Game
    Optional name filter. Part of the name is enough ("Souls"); wildcards work ("*Shell*").
    Without it every recorded game is processed.

.PARAMETER IncludeGenerated
    Also delete ReShade.ini, ReShade.log and ReShadePreset.ini in the game folder, where these
    did not exist before the install.

.PARAMETER Force
    Also delete recorded files whose content changed since the install, and restore config
    backups over config files that changed since the install.

.PARAMETER WhatIf
    Only shows what would be removed or restored. Changes nothing.

.EXAMPLE
    .\Remove-HdrMods.ps1 -WhatIf
.EXAMPLE
    .\Remove-HdrMods.ps1 -Game "Mortal Shell"
.EXAMPLE
    .\Remove-HdrMods.ps1 -IncludeGenerated
#>
[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'Medium')]
param(
    [Parameter(Position = 0)][string]$Game,
    [switch]$IncludeGenerated,
    [switch]$Force,
    [Parameter(DontShow = $true)][string]$LogPath
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

if (-not $LogPath) { $LogPath = Join-Path $PSScriptRoot 'hdr-installs.json' }
if (-not (Test-Path -LiteralPath $LogPath -PathType Leaf)) {
    Write-Host "Install list not found: $LogPath" -ForegroundColor Red
    exit 1
}

function Get-Prop($obj, [string]$name) {
    if ($null -eq $obj) { return $null }
    $p = $obj.PSObject.Properties[$name]
    if ($null -eq $p) { return $null }
    return $p.Value
}
function Get-Sha256([string]$path) {
    # .NET directly: Get-FileHash returns nothing under -WhatIf in Windows PowerShell 5.1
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

# ---- read the install list (JSON lines; a JSON array is accepted too) ------------------------
$records = @()
$raw = @(Get-Content -LiteralPath $LogPath -Encoding UTF8 | Where-Object { $_ -and $_.Trim() })
if ($raw.Count -gt 0 -and $raw[0].TrimStart().StartsWith('[')) {
    $records = @(($raw -join "`n") | ConvertFrom-Json)
} else {
    $n = 0
    foreach ($line in $raw) {
        $n++
        try { $records += ($line | ConvertFrom-Json) }
        catch { Write-Host "Line $n of the install list cannot be read and is ignored." -ForegroundColor Yellow }
    }
}
$records = @($records | Where-Object { (Get-Prop $_ 'installed') -eq $true })
if ($records.Count -eq 0) { Write-Host 'The install list contains no installed HDR mod.'; exit 0 }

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
$stats = @{ removed = 0; gone = 0; changed = 0; dirs = 0; restored = 0; skippedGames = 0; errors = 0; leftovers = 0 }

foreach ($r in $selected) {
    Write-Host ''
    Write-Host "== $($r.game)" -ForegroundColor Cyan
    $exeDir = [string](Get-Prop $r 'exe_dir')
    $exe = [string](Get-Prop $r 'exe')
    if (-not $exeDir) { Write-Host '   record has no exe_dir: skipped' -ForegroundColor Yellow; $stats.skippedGames++; continue }
    # 2026-11-30 (hdrpass): the rule "folder is on drive D: skipped" was removed here. It dated from the day D: was faulty;
    # D: is repaired and since tonight holds HDR mods recorded in hdr-installs.json (Thumper, Furi, RiME and others).

    if ($exe) {
        $procName = [IO.Path]::GetFileNameWithoutExtension($exe)
        if (@(Get-Process -Name $procName -ErrorAction SilentlyContinue).Count -gt 0) {
            Write-Host "   $exe is running: close the game and run this script again. Skipped." -ForegroundColor Yellow
            $stats.skippedGames++
            continue
        }
    }

    # recorded hashes by path
    $hashes = @{}
    $details = Get-Prop $r 'file_details'
    if ($details) { foreach ($d in @($details)) { $hashes[([string]$d.path).ToLowerInvariant()] = [string]$d.sha256 } }

    # ---- files ---------------------------------------------------------------------------
    $doomed = @{}
    foreach ($f in @(Get-Prop $r 'files_added')) {
        $f = [string]$f
        if (-not $f) { continue }
        if (-not (Test-Under $f $exeDir)) { Write-Host "   outside the game folder, ignored: $f" -ForegroundColor Yellow; $stats.errors++; continue }
        if (-not (Test-Path -LiteralPath $f -PathType Leaf)) { Write-Host "   already gone: $f"; $stats.gone++; $doomed[$f.ToLowerInvariant()] = $true; continue }
        $want = $hashes[$f.ToLowerInvariant()]
        if ($want -and -not $Force) {
            if ((Get-Sha256 $f) -ne $want) {
                Write-Host "   CHANGED since the install, left alone (use -Force to delete it anyway): $f" -ForegroundColor Yellow
                $stats.changed++
                continue
            }
        }
        $doomed[$f.ToLowerInvariant()] = $true
        if ($PSCmdlet.ShouldProcess($f, 'Delete file added by the HDR install')) {
            try { Remove-Item -LiteralPath $f -Force; Write-Host "   deleted: $f"; $stats.removed++ }
            catch { Write-Host "   could not delete $f : $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++; $doomed.Remove($f.ToLowerInvariant()) }
        }
    }

    # ---- folders (deepest first, only if nothing else is inside) ---------------------------
    $addedDirs = @(Get-Prop $r 'dirs_added' | Where-Object { $_ } | ForEach-Object { [string]$_ } | Sort-Object { $_.Length } -Descending)
    $addedDirSet = @{}
    foreach ($d in $addedDirs) { $addedDirSet[$d.TrimEnd('\').ToLowerInvariant()] = $true }
    foreach ($d in $addedDirs) {
        if (-not (Test-Under $d $exeDir)) { continue }
        if (-not (Test-Path -LiteralPath $d -PathType Container)) { continue }
        # What still counts as "something else": any folder the install did not create, and any file
        # that is still there (real run) or that this run would not delete (WhatIf).
        $foreign = @(Get-ChildItem -LiteralPath $d -Recurse -Force | Where-Object {
            if ($_.PSIsContainer) { -not $addedDirSet.ContainsKey($_.FullName.TrimEnd('\').ToLowerInvariant()) }
            elseif ($isWhatIf) { -not $doomed.ContainsKey($_.FullName.ToLowerInvariant()) }
            else { $true }
        })
        if ($foreign.Count -gt 0) {
            Write-Host "   folder kept, it still holds $($foreign.Count) item(s) that are not removed: $d" -ForegroundColor Yellow
            $stats.leftovers++
            continue
        }
        if ($PSCmdlet.ShouldProcess($d, 'Remove empty folder added by the HDR install')) {
            # non-recursive on purpose: fails instead of deleting if anything is still inside
            try { [IO.Directory]::Delete($d, $false); Write-Host "   removed folder: $d"; $stats.dirs++ }
            catch { Write-Host "   could not remove folder $d : $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
        }
    }

    # ---- config files ------------------------------------------------------------------
    foreach ($c in @(Get-Prop $r 'config_changes')) {
        if ($null -eq $c) { continue }
        $file = [string](Get-Prop $c 'file'); $backup = [string](Get-Prop $c 'backup')
        if (-not $file -or -not $backup) { continue }     # change was not applied at install time
        $before = [string](Get-Prop $c 'sha256_before'); $after = [string](Get-Prop $c 'sha256_after')
        if (-not (Test-Path -LiteralPath $backup -PathType Leaf)) { Write-Host "   backup is missing, config left as it is: $backup" -ForegroundColor Yellow; $stats.errors++; continue }
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { Write-Host "   config file is missing, nothing restored: $file" -ForegroundColor Yellow; $stats.errors++; continue }
        if ($before -and (Get-Sha256 $backup) -ne $before) { Write-Host "   backup is not the recorded one, config left as it is: $backup" -ForegroundColor Yellow; $stats.errors++; continue }
        $now = Get-Sha256 $file
        if ($after -and $now -ne $after -and $now -ne $before -and -not $Force) {
            Write-Host "   config CHANGED since the install, left alone (use -Force to put the backup back anyway): $file" -ForegroundColor Yellow
            $stats.changed++
            continue
        }
        if ($PSCmdlet.ShouldProcess($file, "Restore from backup $([IO.Path]::GetFileName($backup)) and clear the read-only flag")) {
            try {
                $item = Get-Item -LiteralPath $file -Force
                if ($item.IsReadOnly) { $item.IsReadOnly = $false }
                Copy-Item -LiteralPath $backup -Destination $file -Force
                $item = Get-Item -LiteralPath $file -Force
                if ($item.IsReadOnly) { $item.IsReadOnly = $false }
                if ($before -and (Get-Sha256 $file) -ne $before) { throw 'restored file does not match the backup' }
                Remove-Item -LiteralPath $backup -Force
                Write-Host "   restored: $file (backup removed)"
                $stats.restored++
            } catch { Write-Host "   could not restore $file : $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
        }
    }

    # ---- files ReShade wrote itself --------------------------------------------------------
    foreach ($g in @(Get-Prop $r 'generated_on_first_run')) {
        $g = [string]$g
        if (-not $g -or -not (Test-Under $g $exeDir)) { continue }
        if ([IO.Path]::GetFileName($g) -notin @('ReShade.ini', 'ReShade.log', 'ReShadePreset.ini')) { continue }
        if (-not (Test-Path -LiteralPath $g -PathType Leaf)) { continue }
        if ($IncludeGenerated) {
            if ($PSCmdlet.ShouldProcess($g, 'Delete file written by ReShade on first start')) {
                try { Remove-Item -LiteralPath $g -Force; Write-Host "   deleted: $g"; $stats.removed++ }
                catch { Write-Host "   could not delete $g : $($_.Exception.Message)" -ForegroundColor Red; $stats.errors++ }
            }
        } else {
            Write-Host "   left in place (written by ReShade itself; harmless; -IncludeGenerated deletes it): $g"
            $stats.leftovers++
        }
    }
}

Write-Host ''
if ($isWhatIf) { Write-Host 'WhatIf: nothing was changed.' -ForegroundColor Green }
Write-Host ("Games: {0} | files deleted: {1} | already gone: {2} | folders removed: {3} | configs restored: {4} | changed and left alone: {5} | left in place: {6} | games skipped: {7} | problems: {8}" -f `
    $selected.Count, $stats.removed, $stats.gone, $stats.dirs, $stats.restored, $stats.changed, $stats.leftovers, $stats.skippedGames, $stats.errors)
Write-Host 'Afterwards Windows Auto HDR can be switched back on for these games (Settings > System > Display > Graphics).'
