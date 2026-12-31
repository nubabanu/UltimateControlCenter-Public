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

# Wait for the user-confirmed, graceful exit. Never replace files while UCC is active.
if ($ParentPid -gt 0) {
    $proc = Get-Process -Id $ParentPid -ErrorAction SilentlyContinue
    if ($proc) {
        $expectedBase = [System.IO.Path]::GetFileNameWithoutExtension($ExecutableName)
        if ($proc.ProcessName -ine $expectedBase) { throw 'Unexpected parent process. Update cancelled.' }
        if (-not $proc.WaitForExit(60000)) { throw 'UCC is still running. No files replaced.' }
    }
}

# 2. Preserve the entire live tree until the replacement passes the watchdog.
$LiveAppDir = [IO.Path]::GetFullPath($LiveAppDir).TrimEnd('\')
$RollbackDir = [IO.Path]::GetFullPath($RollbackDir).TrimEnd('\')
$nonce = [guid]::NewGuid().ToString('N')
$next = "$LiveAppDir.next-$nonce"
$old = "$LiveAppDir.saved-$nonce"
$backup = "$RollbackDir.next-$nonce"
$prior = "$RollbackDir.saved-$nonce"
$exe = Join-Path $LiveAppDir $ExecutableName
if (!$ReportPath -and $WatchdogSeconds -gt 0) { $ReportPath = Join-Path (Split-Path -Parent $LiveAppDir) 'rollback_report.json' }
$report = @{
    status = 'preparing'; reason = 'Preparing replacement'; watchdogSeconds = $WatchdogSeconds
    healthUrl = $HealthUrl; relaunchArgs = @($RelaunchArgs)
    launchedPid = $null; rollbackLaunchedPid = $null; timestampUtc = [DateTime]::UtcNow.ToString('o')
}
Write-UpdateReport $ReportPath $report
$launched = $null
$saved = $false
$installed = $false
try {
    $filesOnly = ($WatchdogSeconds -le 0 -and !(Test-Path -LiteralPath $exe -PathType Leaf) -and !(Test-Path -LiteralPath (Join-Path $StagedAppDir $ExecutableName) -PathType Leaf))
    if (!$filesOnly -and !(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Current executable missing.' }
    Copy-Item -LiteralPath $StagedAppDir -Destination $next -Recurse -Force
    if (!$filesOnly -and !(Test-Path -LiteralPath (Join-Path $next $ExecutableName) -PathType Leaf)) { throw 'Staged executable missing.' }
    $tools = Join-Path $LiveAppDir 'tools'
    if (Test-Path -LiteralPath $tools) {
        $dest = Join-Path $next 'tools'
        [IO.Directory]::CreateDirectory($dest) | Out-Null
        Get-ChildItem -LiteralPath $tools -Force | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $dest -Recurse -Force }
    }
    [IO.Directory]::CreateDirectory((Split-Path -Parent $RollbackDir)) | Out-Null
    Copy-Item -LiteralPath $LiveAppDir -Destination $backup -Recurse -Force
    [IO.Directory]::Move($LiveAppDir, $old)
    $saved = $true
    [IO.Directory]::Move($next, $LiveAppDir)
    $installed = $true
    $launched = Start-TargetApp $exe $LiveAppDir $RelaunchArgs
    if (!$filesOnly -and !$launched) { throw 'Updated app did not launch.' }
    $report.launchedPid = $launched.Id
    $healthy = !$HealthUrl
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $WatchdogSeconds) {
        if ($launched.HasExited) { throw 'Updated app exited early.' }
        if (!$healthy) { $healthy = Test-HealthUrlFast $HealthUrl }
        Start-Sleep -Milliseconds 250
    }
    if ($WatchdogSeconds -gt 0 -and ($launched.HasExited -or ($HealthUrl -and !(Test-HealthUrlFast $HealthUrl)) -or $launched.HasExited)) { throw 'Updated app failed startup checks.' }
    if (Test-Path -LiteralPath $RollbackDir) { [IO.Directory]::Move($RollbackDir, $prior) }
    try { [IO.Directory]::Move($backup, $RollbackDir) }
    catch {
        if (Test-Path -LiteralPath $prior) { [IO.Directory]::Move($prior, $RollbackDir) }
        throw
    }
    $report.status = 'promoted'
    $report.reason = if ($WatchdogSeconds -gt 0) { 'watchdog_healthy' } else { 'legacy_no_watchdog' }
} catch {
    $report.reason = $_.Exception.Message
    try {
        if ($launched -and !$launched.HasExited) {
            $launched.Kill()
            if (!$launched.WaitForExit(5000)) { throw 'Could not stop the replacement.' }
        }
        if ($installed) {
            # WebView helpers may briefly hold the working directory after exit.
            $release = [Diagnostics.Stopwatch]::StartNew()
            while ($true) {
                try { [IO.Directory]::Move($LiveAppDir, $next); break }
                catch [System.IO.IOException] {
                    if ($release.ElapsedMilliseconds -ge 5000 -or (Test-Path -LiteralPath $next)) { throw }
                    Start-Sleep -Milliseconds 150
                }
            }
        }
        if ($saved) { [IO.Directory]::Move($old, $LiveAppDir) }
        $restored = Start-TargetApp $exe $LiveAppDir $RelaunchArgs
        if (!$restored) { throw 'Previous application did not relaunch.' }
        $report.rollbackLaunchedPid = $restored.Id
        $report.status = 'rolled_back'
    } catch {
        $report.status = 'recovery_required'
        $report.reason += " $($_.Exception.Message) Check $LiveAppDir and $old."
    }
}
$report.timestampUtc = [DateTime]::UtcNow.ToString('o')
Write-UpdateReport $ReportPath $report
if ($report.status -eq 'recovery_required') { exit 1 }
# Clean up only unique scratch siblings after a successful promotion or restore.
foreach ($scratch in @($next, $old, $backup, $prior)) {
    if (!(Test-Path -LiteralPath $scratch)) { continue }
    $item = Get-Item -LiteralPath $scratch -Force
    if ($item.FullName -eq $scratch -and $item.Name.EndsWith($nonce) -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $item.FullName -Force -Recurse -ErrorAction SilentlyContinue
    }
}
exit 0
