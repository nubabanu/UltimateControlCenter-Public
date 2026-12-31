<#
Apply-RtssGlobalAnd480Caps-Admin.ps1 - Universal Elevated 1-Click RTSS Display-Aware VRR Installer & Repairer.
  1. Installs universal any-Hz ($PSScriptRoot) Set-RtssCaps.ps1 into CommonDocuments\GameTools-System
     and mirrors to <GameTools>\SystemState\rtss (works on any drive letter and any Friend PC monitor Hz).
  2. Seeds <GameTools>\rtss-caps.json from bundled templates\rtss-caps.template.json when missing on Friend PCs,
     and links rtss-source-path.txt so per-game FPS cap changes inside UCC flow into RTSS with zero UAC prompts.
  3. Heals legacy Program Files\GameTools-Tune\fpswatch\Watch-GameSessions.ps1 log path if present.
  4. Registers/updates the GameTools-RtssCaps scheduled task and runs Set-RtssCaps.ps1 -Mode auto immediately!
#>
param(
    [switch]$Silent
)

$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Please run as Administrator (or click 1-Click Repair & Sync RTSS VRR inside Ultimate Control Center).' -ForegroundColor Red
    exit 1
}

$gtRoot = $PSScriptRoot
if ((Split-Path -Leaf $gtRoot) -ieq 'scripts') {
    $p1 = Split-Path -Parent $gtRoot
    if ((Split-Path -Leaf $p1) -ieq 'ControlCenter') { $gtRoot = Split-Path -Parent $p1 }
    elseif ((Split-Path -Leaf $p1) -ieq 'app') {
        $p2 = Split-Path -Parent $p1
        if ((Split-Path -Leaf $p2) -ieq 'ControlCenter') { $gtRoot = Split-Path -Parent $p2 }
        else { $gtRoot = $p1 }
    }
}

$pubSysDir = Join-Path ([Environment]::GetFolderPath('CommonDocuments')) 'GameTools-System'
$stateDir  = Join-Path $gtRoot 'SystemState'
$stateRtss = Join-Path $stateDir 'rtss'
New-Item -ItemType Directory -Path $pubSysDir, $stateDir, $stateRtss -Force | Out-Null

# Pick the freshest rtss-caps.json across root / SystemState / Public / bundled clean template (Friend PC first run!)
$tableCandidates = @(
    (Join-Path $gtRoot 'rtss-caps.json'),
    (Join-Path $stateDir 'rtss-caps.json'),
    (Join-Path $stateRtss 'rtss-caps.json'),
    (Join-Path $pubSysDir 'rtss-caps.json'),
    (Join-Path $PSScriptRoot 'templates\rtss-caps.template.json'),
    (Join-Path $gtRoot 'ControlCenter\scripts\templates\rtss-caps.template.json')
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }

if ($tableCandidates.Count -eq 0) {
    throw 'No rtss-caps.json or rtss-caps.template.json found to install.'
}

$bestTable = $tableCandidates | Sort-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } -Descending | Select-Object -First 1
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$pubTable = Join-Path $pubSysDir 'rtss-caps.json'
if (Test-Path -LiteralPath $pubTable) {
    Copy-Item -LiteralPath $pubTable -Destination (Join-Path $pubSysDir "rtss-caps.bak-$stamp.json") -Force
}

foreach ($destTable in @(
    (Join-Path $gtRoot 'rtss-caps.json'),
    (Join-Path $stateDir 'rtss-caps.json'),
    (Join-Path $stateRtss 'rtss-caps.json'),
    $pubTable
)) {
    if ($bestTable -ine $destTable) {
        Copy-Item -LiteralPath $bestTable -Destination $destTable -Force
    }
}

# Locate upgraded Set-RtssCaps.ps1
$setScriptCandidates = @(
    (Join-Path $PSScriptRoot 'Set-RtssCaps.ps1'),
    (Join-Path $gtRoot 'ControlCenter\scripts\Set-RtssCaps.ps1'),
    (Join-Path $stateRtss 'Set-RtssCaps.ps1')
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }

if ($setScriptCandidates.Count -eq 0) {
    throw 'Upgraded Set-RtssCaps.ps1 not found.'
}
$bestSetScript = $setScriptCandidates[0]
$pubSetScript  = Join-Path $pubSysDir 'Set-RtssCaps.ps1'

foreach ($destScript in @($pubSetScript, (Join-Path $stateRtss 'Set-RtssCaps.ps1'))) {
    if ($bestSetScript -ine $destScript) {
        Copy-Item -LiteralPath $bestSetScript -Destination $destScript -Force
    }
}

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $pubSysDir 'rtss-source-path.txt'), (Join-Path $gtRoot 'rtss-caps.json'), $utf8NoBom)

# Heal legacy Program Files\GameTools-Tune\fpswatch\Watch-GameSessions.ps1 log path if present
$fpsWatchScript = Join-Path $env:ProgramFiles 'GameTools-Tune\fpswatch\Watch-GameSessions.ps1'
if (Test-Path -LiteralPath $fpsWatchScript -PathType Leaf) {
    try {
        $fwRaw = [System.IO.File]::ReadAllText($fpsWatchScript)
        $targetLogDir = Join-Path $gtRoot 'logs'
        $fwNew = [regex]::Replace($fwRaw, "(?m)^\`$logDir\s*=\s*Join-Path\s+\`$env:USERPROFILE\s+'Documents\\GameTools\\logs'\s*\r?$", ("`$logDir = '$targetLogDir'"))
        if ($fwNew -cne $fwRaw) {
            [System.IO.File]::WriteAllText($fpsWatchScript, $fwNew, $utf8NoBom)
            New-Item -ItemType Directory -Path $targetLogDir -Force | Out-Null
            try {
                Stop-ScheduledTask -TaskName 'GameTools-FpsWatch' -ErrorAction SilentlyContinue | Out-Null
                Start-ScheduledTask -TaskName 'GameTools-FpsWatch' -ErrorAction SilentlyContinue | Out-Null
            } catch { }
        }
    } catch { }
}

# Ensure Scheduled Task GameTools-RtssCaps exists & points cleanly to $pubSetScript $(Arg0)
try {
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $taskArgs = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$pubSetScript`" `$(Arg0)"
    $existingTask = Get-ScheduledTask -TaskName 'GameTools-RtssCaps' -ErrorAction SilentlyContinue
    if (-not $existingTask) {
        $act = New-ScheduledTaskAction -Execute $psExe -Argument $taskArgs
        $prin = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive -RunLevel Highest
        $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew
        Register-ScheduledTask -TaskName 'GameTools-RtssCaps' -Action $act -Principal $prin -Settings $set -Force | Out-Null
    } else {
        $act = New-ScheduledTaskAction -Execute $psExe -Argument $taskArgs
        Set-ScheduledTask -TaskName 'GameTools-RtssCaps' -Action $act | Out-Null
    }
} catch {
    Write-Host ("Note updating scheduled task: " + $_.Exception.Message) -ForegroundColor Yellow
}

& (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -NoLogo -NoProfile -ExecutionPolicy Bypass -File $pubSetScript -Mode auto
$rc = $LASTEXITCODE
if (-not $Silent) {
    Write-Host 'Done! Universal RTSS Global + All Per-Game VRR Caps + PassiveWait=0 Precision Timing are live.' -ForegroundColor Green
    Read-Host 'Press Enter to close'
}
exit $rc
