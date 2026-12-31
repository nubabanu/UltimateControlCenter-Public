<#
.SYNOPSIS
    Ryzen 5 7600X 6-Core Thread-Affinity Shield for Game Mode.

.DESCRIPTION
    The AMD Ryzen 5 7600X has 6 physical cores / 12 threads (logical processors 0..11, mask 0x0FFF).
    While a game runs (-Mode On), ONLY leaf non-critical Chromium/CEF webhelper and peripheral UI
    processes are pinned to Core 5 (logical processors 10 & 11, mask 0x0C00) at BelowNormal priority,
    keeping Cores 0..4 (10 threads) free of CEF garbage collection and UI wakeups for the game engine.

    CRITICAL: Parent launcher processes that spawn games (Playnite.DesktopApp, Playnite.FullscreenApp,
    steam, EpicGamesLauncher, GalaxyClient, Battle.net, EADesktop, EALauncher) MUST stay on 0x0FFF
    because Windows CreateProcess inherits the parent process's ProcessorAffinity mask!
#>
[CmdletBinding()]
param(
    [ValidateSet('On', 'Off', 'Status')]
    [string]$Mode = 'On',
    [switch]$WhatIf
)

$ErrorActionPreference = 'Continue'
$AllThreadsMask = [IntPtr]0x0FFF   # Logical processors 0..11 (all 6 cores / 12 threads)
$ShieldCoreMask = [IntPtr]0x0C00   # Logical processors 10..11 (Core 5 only)

# Parent launchers that spawn games — must ALWAYS keep full 12-thread affinity (0x0FFF)
$ParentLaunchers = @(
    'Playnite.DesktopApp',
    'Playnite.FullscreenApp',
    'steam',
    'EpicGamesLauncher',
    'GalaxyClient',
    'Battle.net',
    'EALauncher',
    'EADesktop'
)

# Strictly leaf background Chromium/CEF webhelper & RGB UI processes that never spawn games
$TargetProcessNames = @(
    'steamwebhelper',
    'EpicWebHelper',
    'GalaxyClient Helper',
    'Playnite.BrowserProcess',
    'RazerAppEngine',
    'Razer Central',
    'RazerCortex',
    'lghub_system_tray',
    'sunshine'
)

if (-not $WhatIf -and $Mode -in @('On', 'Off')) {
    foreach ($parent in $ParentLaunchers) {
        Get-Process -Name $parent -ErrorAction SilentlyContinue | ForEach-Object {
            try { $_.ProcessorAffinity = $AllThreadsMask } catch { }
        }
    }
}

$changed = 0
$skipped = 0
$details = @()

foreach ($name in $TargetProcessNames) {
    $procs = @(Get-Process -Name $name -ErrorAction SilentlyContinue)
    foreach ($p in $procs) {
        if ($Mode -eq 'Status') {
            try {
                $details += ("{0} (PID {1}): Affinity=0x{2:X3}, Priority={3}" -f $p.ProcessName, $p.Id, $p.ProcessorAffinity.ToInt64(), $p.PriorityClass)
            } catch { }
            continue
        }
        if ($WhatIf) {
            $changed++
            continue
        }
        try {
            if ($Mode -eq 'On') {
                $p.ProcessorAffinity = $ShieldCoreMask
                $p.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal
            } else {
                $p.ProcessorAffinity = $AllThreadsMask
                $p.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::Normal
            }
            $changed++
        } catch {
            $skipped++
        }
    }
}

if ($Mode -eq 'Status') {
    if ($details.Count -eq 0) { Write-Output "No target launcher helpers running." }
    else { $details | ForEach-Object { Write-Output $_ } }
} elseif ($WhatIf) {
    if ($Mode -eq 'On') {
        Write-Host ("  cpu shield    would pin {0} leaf CEF/RGB helper(s) to Core 5 (threads 10-11, mask 0xC00)" -f $changed) -ForegroundColor DarkGray
    } else {
        Write-Host ("  cpu shield    would restore {0} leaf CEF/RGB helper(s) to all 12 threads (0xFFF)" -f $changed) -ForegroundColor DarkGray
    }
} else {
    if ($Mode -eq 'On') {
        Write-Host ("  cpu shield    pinned {0} leaf CEF/RGB helper(s) to Core 5 (0xC00; parent launchers & game on all 12 threads 0xFFF)" -f $changed) -ForegroundColor DarkGray
    } else {
        Write-Host ("  cpu shield    restored {0} leaf CEF/RGB helper(s) to all 12 threads (0xFFF)" -f $changed) -ForegroundColor DarkGray
    }
}
