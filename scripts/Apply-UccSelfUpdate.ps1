param(
    [Parameter(Mandatory = $true)][int]$ParentPid,
    [Parameter(Mandatory = $true)][string]$StagedAppDir,
    [Parameter(Mandatory = $true)][string]$LiveAppDir,
    [Parameter(Mandatory = $true)][string]$RollbackDir,
    [int]$WatchdogSeconds = 0,
    [string]$HealthUrl = '',
    [string[]]$RelaunchArgs = @(),
    [string]$RelaunchArgsBase64 = '',
    [string]$ReportPath = '',
    [string]$ExecutableName = 'UltimateControlCenter.exe'
)

$ErrorActionPreference = 'Stop'

# Support lossless cross-process argument passing via -RelaunchArgsBase64 (UTF-8 JSON string array)
# because powershell.exe -File does not bind multi-token arrays to [string[]] parameters.
if (-not [string]::IsNullOrWhiteSpace($RelaunchArgsBase64)) {
    $decodedJson = [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String($RelaunchArgsBase64))
    $parsedArgs = $decodedJson | ConvertFrom-Json
    $RelaunchArgs = @($parsedArgs | ForEach-Object { [string]$_ })
}

function Start-TargetApp([string]$ExePath, [string]$WorkDir, [string[]]$ArgsList) {
    if (-not (Test-Path $ExePath)) { return $null }
    $isCmd = $ExePath.EndsWith('.cmd', [System.StringComparison]::OrdinalIgnoreCase) -or $ExePath.EndsWith('.bat', [System.StringComparison]::OrdinalIgnoreCase)
    if ($ArgsList -and $ArgsList.Count -gt 0) {
        $argStr = ($ArgsList | ForEach-Object {
            $s = [string]$_
            if ($s -match '\s') { '"' + ($s -replace '"', '\"') + '"' } else { $s }
        }) -join ' '
        if ($isCmd) {
            return Start-Process -FilePath $ExePath -WorkingDirectory $WorkDir -ArgumentList $argStr -WindowStyle Hidden -PassThru
        }
        return Start-Process -FilePath $ExePath -WorkingDirectory $WorkDir -ArgumentList $argStr -PassThru
    }
    if ($isCmd) {
        return Start-Process -FilePath $ExePath -WorkingDirectory $WorkDir -WindowStyle Hidden -PassThru
    }
    return Start-Process -FilePath $ExePath -WorkingDirectory $WorkDir -PassThru
}

function Write-UpdateReport([string]$Path, [hashtable]$Obj) {
    if ([string]::IsNullOrWhiteSpace($Path)) { return }
    try {
        $parent = Split-Path -Parent $Path
        if ($parent -and -not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        $json = $Obj | ConvertTo-Json -Depth 5
        [System.IO.File]::WriteAllText($Path, $json, (New-Object System.Text.UTF8Encoding($false)))
    } catch {}
}

function Test-HealthUrlFast([string]$Url) {
    try {
        $uri = [System.Uri]$Url
        $tcp = New-Object System.Net.Sockets.TcpClient
        try {
            $iar = $tcp.BeginConnect($uri.Host, $uri.Port, $null, $null)
            if (-not $iar.AsyncWaitHandle.WaitOne(250, $false)) { return $false }
            $tcp.EndConnect($iar)
        } finally {
            try { $tcp.Close() } catch {}
        }
        $resp = Invoke-WebRequest -Uri $Url -TimeoutSec 2 -UseBasicParsing -ErrorAction Stop
        return ($resp.StatusCode -eq 200)
    } catch {
        return $false
    }
}

function Clear-DirExceptTools([string]$DirPath) {
    if (-not (Test-Path $DirPath)) { return }
    Get-ChildItem -Path $DirPath -Force -ErrorAction SilentlyContinue | ForEach-Object {
        if ($_.Name -ieq 'tools') { return }
        Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# 1. Wait cleanly for parent process to exit (only if ParentPid > 0 and matches expected process name!)
if ($ParentPid -gt 0) {
    try {
        $proc = Get-Process -Id $ParentPid -ErrorAction SilentlyContinue
        $expectedBase = [System.IO.Path]::GetFileNameWithoutExtension($ExecutableName)
        if ($proc -and ($proc.ProcessName -ieq $expectedBase -or $ExecutableName -ieq 'UltimateControlCenter.exe' -and $proc.ProcessName -ieq 'UltimateControlCenter')) {
            $null = $proc.CloseMainWindow()
            if (-not $proc.WaitForExit(6000)) {
                & taskkill.exe /PID $ParentPid /T /F 2>$null | Out-Null
                Start-Sleep -Milliseconds 800
            }
        }
    } catch {}
}

# 2. Preserve user-local tools folder inside app\ if present
$toolsKeep = $null
$liveTools = Join-Path $LiveAppDir 'tools'
if (Test-Path $liveTools) {
    $toolsKeep = Join-Path ([System.IO.Path]::GetDirectoryName($LiveAppDir)) '_ucc_update_tools_keep'
    if (Test-Path $toolsKeep) { Remove-Item $toolsKeep -Recurse -Force -ErrorAction Stop }
    Copy-Item $liveTools $toolsKeep -Recurse -Force
}

# 3. Backup current live app directory for 1-click / watchdog rollback (never nest into existing folder)
if (Test-Path $RollbackDir) { Remove-Item $RollbackDir -Recurse -Force -ErrorAction Stop }
if (Test-Path $LiveAppDir) {
    Copy-Item $LiveAppDir $RollbackDir -Recurse -Force
} else {
    New-Item -ItemType Directory -Path $LiveAppDir -Force | Out-Null
}

# 4. Replace binaries cleanly (remove stale files from previous builds, never touch ControlCenter\*.json, pc-profile.json, or saves!)
Clear-DirExceptTools $LiveAppDir
Copy-Item (Join-Path $StagedAppDir '*') $LiveAppDir -Recurse -Force

# 5. Restore preserved tools folder contents cleanly (without nesting)
if ($toolsKeep -and (Test-Path $toolsKeep)) {
    New-Item -ItemType Directory -Path $liveTools -Force | Out-Null
    Copy-Item (Join-Path $toolsKeep '*') $liveTools -Recurse -Force
}

# 6. Relaunch updated binary (preserving optional RelaunchArgs)
$exe = Join-Path $LiveAppDir $ExecutableName
$launched = Start-TargetApp $exe $LiveAppDir $RelaunchArgs

# Legacy 4-parameter path: cleanup toolsKeep and exit immediately (100% backward-compatible for friend updates)
if ($WatchdogSeconds -le 0) {
    if ($toolsKeep -and (Test-Path $toolsKeep)) { Remove-Item $toolsKeep -Recurse -Force -ErrorAction SilentlyContinue }
    if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
        Write-UpdateReport $ReportPath @{
            status = 'promoted'
            reason = 'legacy_no_watchdog'
            launchedPid = if ($launched) { $launched.Id } else { $null }
            rollbackLaunchedPid = $null
            watchdogSeconds = 0
            healthUrl = $HealthUrl
            relaunchArgs = @($RelaunchArgs)
            timestampUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        }
    }
    exit 0
}

# 7. Single-owner crash-watchdog monitoring the FULL $WatchdogSeconds window (catches delayed startup crashes!)
$effectiveReport = if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
    $ReportPath
} else {
    Join-Path ([System.IO.Path]::GetDirectoryName($LiveAppDir)) 'rollback_report.json'
}

$healthy = $false
$everPassedHealth = $false
$failReason = ''
if (-not $launched) {
    $failReason = "Executable not found or failed to launch: $exe"
} else {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $WatchdogSeconds) {
        try { $launched.Refresh() } catch {}
        if ($launched.HasExited) {
            $failReason = "Promoted process exited early with exit code $($launched.ExitCode) after $([math]::Round($sw.Elapsed.TotalSeconds, 2))s."
            $healthy = $false
            break
        }
        if (-not [string]::IsNullOrWhiteSpace($HealthUrl)) {
            if (Test-HealthUrlFast $HealthUrl) {
                $everPassedHealth = $true
            }
        }
        Start-Sleep -Milliseconds 200
    }
    if ([string]::IsNullOrEmpty($failReason)) {
        try { $launched.Refresh() } catch {}
        if ($launched.HasExited) {
            $failReason = "Promoted process exited at end of watchdog window (code $($launched.ExitCode))."
            $healthy = $false
        } elseif ([string]::IsNullOrWhiteSpace($HealthUrl)) {
            $healthy = $true
        } elseif ($everPassedHealth -and (Test-HealthUrlFast $HealthUrl)) {
            $healthy = $true
        } else {
            $failReason = "Health probe $HealthUrl was not healthy through the full ${WatchdogSeconds}s watchdog window."
            $healthy = $false
        }
    }
}

if ($healthy) {
    if ($toolsKeep -and (Test-Path $toolsKeep)) { Remove-Item $toolsKeep -Recurse -Force -ErrorAction SilentlyContinue }
    Write-UpdateReport $effectiveReport @{
        status = 'promoted'
        reason = 'watchdog_healthy'
        launchedPid = $launched.Id
        rollbackLaunchedPid = $null
        watchdogSeconds = $WatchdogSeconds
        healthUrl = $HealthUrl
        relaunchArgs = @($RelaunchArgs)
        timestampUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    exit 0
}

# Automatic Rollback Path
if ($launched) {
    try { & taskkill.exe /PID $launched.Id /T /F 2>$null | Out-Null } catch {}
    Start-Sleep -Milliseconds 500
}

if (Test-Path $RollbackDir) {
    Clear-DirExceptTools $LiveAppDir
    Copy-Item (Join-Path $RollbackDir '*') $LiveAppDir -Recurse -Force
}
if ($toolsKeep -and (Test-Path $toolsKeep)) {
    New-Item -ItemType Directory -Path $liveTools -Force | Out-Null
    Copy-Item (Join-Path $toolsKeep '*') $liveTools -Recurse -Force
    Remove-Item $toolsKeep -Recurse -Force -ErrorAction SilentlyContinue
}

$rbProc = Start-TargetApp $exe $LiveAppDir $RelaunchArgs
Write-UpdateReport $effectiveReport @{
    status = 'rolled_back'
    reason = $failReason
    launchedPid = if ($launched) { $launched.Id } else { $null }
    rollbackLaunchedPid = if ($rbProc) { $rbProc.Id } else { $null }
    watchdogSeconds = $WatchdogSeconds
    healthUrl = $HealthUrl
    relaunchArgs = @($RelaunchArgs)
    timestampUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
}
exit 0
