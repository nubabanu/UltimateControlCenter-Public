<#
.SYNOPSIS
    Removes OptiScaler 0.9.5 from the game folders it was put into by the audit of 2026-11-29.

.DESCRIPTION
    Reads optiscaler-installs.json (same folder; one JSON object per line, a copy of the install log).
    For every recorded game it
      - deletes exactly the files listed under "files_added" (nothing else),
      - removes the folders listed under "dirs_added" if they are empty afterwards,
      - restores every file listed under "backups" from its backup copy and then deletes that backup
        (the install of 2026-11-29 overwrote and edited no existing file, so this list is empty).
    A recorded file whose content is no longer the one that was installed (for example because another
    tool has replaced dxgi.dll since) is left alone and listed, unless -Force is given. The one exception
    is OptiScaler.ini: OptiScaler rewrites it when settings are saved in its overlay, so it is always removed.
    If the OptiScaler DLL was renamed by hand to another supported name (dxgi.dll, winmm.dll, d3d12.dll,
    version.dll, dbghelp.dll, wininet.dll, winhttp.dll, OptiScaler.asi, OptiScaler.dll) it is still found,
    but only when its content is identical to the installed file.
    A running game is skipped. Log files that OptiScaler writes itself (OptiScaler.log, fakenvapi.log,
    dlssg_to_fsr3.log) are only listed, unless -IncludeGenerated is given.

    Files of other tools in the same folders (ReShade's dxgi.dll, RenoDX add-ons, the games' own
    winmm.dll / libxess.dll / dbghelp.dll) are never touched.

    Works in Windows PowerShell 5.1 and PowerShell 7. Needs no admin rights. Changes no Windows settings
    and no registry entries.

.PARAMETER Game
    Optional name filter. Part of the name is enough ("Hitman"); wildcards work ("*Grail*").
    Without it every recorded game is processed.

.PARAMETER IncludeGenerated
    Also delete OptiScaler.log, fakenvapi.log and dlssg_to_fsr3.log in the game folder, where these
    did not exist before the install.

.PARAMETER Force
    Also delete recorded files whose content changed since the install.

.PARAMETER WhatIf
    Only shows what would be removed or restored. Changes nothing.

.EXAMPLE
    .\Remove-OptiScaler.ps1 -WhatIf
.EXAMPLE
    .\Remove-OptiScaler.ps1 -Game "Atomic Heart"
.EXAMPLE
    .\Remove-OptiScaler.ps1 -IncludeGenerated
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

if (-not $LogPath) { $LogPath = Join-Path $PSScriptRoot 'optiscaler-installs.json' }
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
function Test-GameRunning($rec) {
    $dir = [string](Get-Prop $rec 'exe_dir')
    $exe = [string](Get-Prop $rec 'exe')
    $base = [IO.Path]::GetFileNameWithoutExtension($exe)
    foreach ($p in @(Get-Process)) {
        $path = $null
        try { $path = $p.Path } catch { $path = $null }
        if ($path -and $dir -and $path.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase)) { return $p.ProcessName }
        if ($base -and ($p.ProcessName -ieq $base)) { return $p.ProcessName }
    }
    return $null
}

$ProxyNames = @('dxgi.dll', 'winmm.dll', 'd3d12.dll', 'version.dll', 'dbghelp.dll', 'wininet.dll', 'winhttp.dll', 'OptiScaler.asi', 'OptiScaler.dll')

# ---- read the install list -------------------------------------------------
$records = @()
$lineNo = 0
foreach ($line in [IO.File]::ReadAllLines($LogPath, [Text.Encoding]::UTF8)) {
    $lineNo++
    if (-not $line.Trim()) { continue }
    try { $records += ($line | ConvertFrom-Json) }
    catch { Write-Host "Line $lineNo of the install list is not valid JSON - skipped." -ForegroundColor Yellow }
}
$installed = @($records | Where-Object { (Get-Prop $_ 'installed') -eq $true -and @(Get-Prop $_ 'files_added').Count -gt 0 })
$notInstalled = @($records | Where-Object { (Get-Prop $_ 'installed') -ne $true })

if ($Game) {
    $pattern = $Game
    if ($pattern -notmatch '[\*\?]') { $pattern = "*$pattern*" }
    $selected = @($installed | Where-Object { [string](Get-Prop $_ 'game') -like $pattern })
    if ($selected.Count -eq 0) {
        Write-Host "No installed game matches '$Game'. Recorded games:" -ForegroundColor Yellow
        foreach ($r in $installed) { Write-Host ("  " + (Get-Prop $r 'game')) }
        foreach ($r in $notInstalled) { Write-Host ("  " + (Get-Prop $r 'game') + "  (OptiScaler was not installed there)") }
        exit 1
    }
}
else { $selected = $installed }

$isWhatIf = [bool]$WhatIfPreference
if ($isWhatIf) { Write-Host 'Preview only (-WhatIf): nothing is changed.' -ForegroundColor Cyan }

$totalRemoved = 0; $totalLeft = 0; $totalGone = 0; $totalSkippedGames = 0

foreach ($rec in $selected) {
    $name = [string](Get-Prop $rec 'game')
    $exeDir = [string](Get-Prop $rec 'exe_dir')
    Write-Host ''
    Write-Host "=== $name" -ForegroundColor White
    Write-Host "    $exeDir"

    $run = Test-GameRunning $rec
    if ($run) {
        Write-Host "    SKIPPED: the game is running ($run). Close it and run this script again." -ForegroundColor Yellow
        $totalSkippedGames++
        continue
    }

    # recorded hashes
    $hashes = @{}
    foreach ($d in @(Get-Prop $rec 'file_details')) {
        if ($null -eq $d) { continue }
        $hashes[([string](Get-Prop $d 'path')).ToLowerInvariant()] = [string](Get-Prop $d 'sha256')
    }
    $proxyPath = [string](Get-Prop $rec 'proxy_dll_path')

    # ---- files that the install added ---------------------------------------
    foreach ($f in @(Get-Prop $rec 'files_added')) {
        $path = [string]$f
        if (-not $path) { continue }
        $want = $hashes[$path.ToLowerInvariant()]
        $leaf = Split-Path -Leaf $path
        $target = $null

        if (Test-Path -LiteralPath $path -PathType Leaf) {
            if ($leaf -ieq 'OptiScaler.ini') { $target = $path }
            elseif (-not $want) { $target = $path }
            elseif ((Get-Sha256 $path) -eq $want) { $target = $path }
            elseif ($Force) { $target = $path; Write-Host "    changed since the install, removed because of -Force: $leaf" -ForegroundColor Yellow }
            else {
                Write-Host "    LEFT ALONE (content differs from what was installed; -Force removes it): $path" -ForegroundColor Yellow
                $totalLeft++
                continue
            }
        }
        elseif ($proxyPath -and ($path -ieq $proxyPath) -and $want -and (Test-Path -LiteralPath $exeDir -PathType Container)) {
            # the OptiScaler DLL may have been renamed by hand to another supported name
            foreach ($n in $ProxyNames) {
                $alt = Join-Path $exeDir $n
                if (($alt -ine $path) -and (Test-Path -LiteralPath $alt -PathType Leaf)) {
                    if ((Get-Item -LiteralPath $alt -Force).Length -eq [int64](Get-Prop (@(Get-Prop $rec 'file_details') | Where-Object { ([string](Get-Prop $_ 'path')) -ieq $path } | Select-Object -First 1) 'size')) {
                        if ((Get-Sha256 $alt) -eq $want) { $target = $alt; Write-Host "    the OptiScaler DLL was renamed to $n (same content as installed)" -ForegroundColor Yellow; break }
                    }
                }
            }
            if (-not $target) { Write-Host "    already gone: $path"; $totalGone++; continue }
        }
        else { Write-Host "    already gone: $path"; $totalGone++; continue }

        if ($PSCmdlet.ShouldProcess($target, 'Delete file added by the OptiScaler install')) {
            $item = Get-Item -LiteralPath $target -Force
            if ($item.IsReadOnly) { $item.IsReadOnly = $false }
            Remove-Item -LiteralPath $target -Force
            Write-Host "    removed: $target"
        }
        $totalRemoved++
    }

    # ---- log files written by OptiScaler itself -------------------------------
    foreach ($gfile in @(Get-Prop $rec 'generated_at_runtime')) {
        $gp = [string]$gfile
        if (-not $gp -or -not (Test-Path -LiteralPath $gp -PathType Leaf)) { continue }
        if ($IncludeGenerated) {
            if ($PSCmdlet.ShouldProcess($gp, 'Delete log file written by OptiScaler')) {
                Remove-Item -LiteralPath $gp -Force
                Write-Host "    removed: $gp"
            }
            $totalRemoved++
        }
        else { Write-Host "    kept (written by OptiScaler itself; -IncludeGenerated removes it): $gp" -ForegroundColor DarkGray }
    }

    # ---- folders that the install created --------------------------------------
    foreach ($d in @(Get-Prop $rec 'dirs_added')) {
        $dp = [string]$d
        if (-not $dp -or -not (Test-Path -LiteralPath $dp -PathType Container)) { continue }
        $left = @(Get-ChildItem -LiteralPath $dp -Force)
        if ($isWhatIf) {
            $recorded = @(@(Get-Prop $rec 'files_added') | Where-Object { ([string]$_).StartsWith($dp + '\', [StringComparison]::OrdinalIgnoreCase) })
            if ($left.Count -le $recorded.Count) { [void]$PSCmdlet.ShouldProcess($dp, 'Remove folder created by the OptiScaler install (empty after the deletions above)') }
            else { Write-Host "    folder would be kept (contains other files): $dp" -ForegroundColor Yellow }
        }
        elseif ($left.Count -eq 0) {
            if ($PSCmdlet.ShouldProcess($dp, 'Remove empty folder created by the OptiScaler install')) {
                Remove-Item -LiteralPath $dp -Force
                Write-Host "    removed folder: $dp"
            }
        }
        else { Write-Host "    folder kept (not empty): $dp" -ForegroundColor Yellow }
    }

    # ---- backups of files the install overwrote or edited (none on 2026-11-29) --
    foreach ($b in @(Get-Prop $rec 'backups')) {
        if ($null -eq $b) { continue }
        $orig = [string](Get-Prop $b 'original')
        $bak = [string](Get-Prop $b 'backup')
        if (-not $orig -or -not $bak) { continue }
        if (-not (Test-Path -LiteralPath $bak -PathType Leaf)) { Write-Host "    backup not found, nothing restored: $bak" -ForegroundColor Yellow; continue }
        if ($PSCmdlet.ShouldProcess($orig, "Restore from backup $bak")) {
            if (Test-Path -LiteralPath $orig -PathType Leaf) {
                $oi = Get-Item -LiteralPath $orig -Force
                if ($oi.IsReadOnly) { $oi.IsReadOnly = $false }
            }
            Copy-Item -LiteralPath $bak -Destination $orig -Force
            if ((Get-Sha256 $orig) -ne (Get-Sha256 $bak)) { throw "Restore check failed for $orig - the backup $bak was kept." }
            Remove-Item -LiteralPath $bak -Force
            Write-Host "    restored: $orig"
        }
    }

    $arg = Get-Prop $rec 'launch_argument_needed'
    if ($arg) { Write-Host "    note: the launch argument $arg was only needed for OptiScaler; remove it from your own shortcuts or launcher entry if you added it there." -ForegroundColor DarkGray }
}

Write-Host ''
$verb = 'removed'
if ($isWhatIf) { $verb = 'would be removed' }
Write-Host ("Done. Files {0}: {1}; already gone: {2}; left alone because changed: {3}; games skipped because running: {4}." -f $verb, $totalRemoved, $totalGone, $totalLeft, $totalSkippedGames)
if (-not $Game -and $notInstalled.Count) {
    foreach ($r in $notInstalled) { Write-Host ("Not installed, nothing to remove: " + (Get-Prop $r 'game')) -ForegroundColor DarkGray }
}
Write-Host 'After removal the games start exactly as before the install; a game that was set to DLSS may fall back to its own default upscaler.'
