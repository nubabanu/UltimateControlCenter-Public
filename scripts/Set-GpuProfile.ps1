# Restore an explicit preference and commit its flag only after driver verification.
# -Mode Stock pauses subsequent restores. Status is always read-only.
param([ValidateSet('Stock', 'Quiet', 'Tuned', 'Status')][string]$Mode = 'Status', [switch]$NoWindow, [switch]$FromAutomation)
$ErrorActionPreference = 'Stop'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$pause = Join-Path $gt 'gpu-restore-paused.flag'
$log = Join-Path $gt 'logs\tuning-check.log'
function Show([string]$text, [int]$icon) {
    $text
    if (-not $NoWindow) {
        try { [void](New-Object -ComObject WScript.Shell).Popup($text, 8, 'GPU profile (GameTools)', $icon) } catch { }
    }
}

$failed = $false
try {
    $tool = Join-Path $gt 'Restore-GpuTuning.ps1'
    if (-not (Get-Command -Name $tool -CommandType ExternalScript).Parameters.ContainsKey('FromAutomation')) {
        throw 'Update the GPU restore helper before switching profiles.'
    }
    $params = switch ($Mode) {
        'Status' { '-Defaults'; '-WhatIf' }
        'Stock'  { '-Defaults'; '-SelectProfile' }
        'Quiet'  { '-Profile'; 'Quiet'; '-SelectProfile' }
        'Tuned'  { '-Profile'; 'Validated'; '-SelectProfile' }
    }
    if ($FromAutomation) { $params = @($params) + '-FromAutomation' }
    $raw = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $tool @params | Select-Object -Last 1
    $code = $LASTEXITCODE
    $reply = $raw | ConvertFrom-Json -ErrorAction Stop
    if ($code -ne 0 -or $reply.ok -isnot [bool] -or -not $reply.ok -or -not $reply.readback) {
        if ($reply.message -and -not $reply.ok) { throw $reply.message }
        throw 'Could not verify the GPU request with the driver.'
    }
    if ($Mode -eq 'Status') {
        $choices = @('stock','quiet','tuned' | Where-Object { Test-Path -LiteralPath (Join-Path $gt "gpu-$_.flag") -PathType Leaf })
        $policy = if (Test-Path -LiteralPath $pause) { 'Automatic restore paused after a Stock request. Recovery unconfirmed.' }
                  elseif ($choices.Count -gt 1) { 'Restore paused due to conflicting selections.' }
                  elseif (-not $choices.Count) { 'Restore paused. No profile selected.' }
                  elseif ($choices[0] -eq 'stock') { 'Restore paused by the Stock selection.' }
                  else { "Restore preference: $($choices[0])." }
        $text = "Driver readback: $($reply.readback). $policy"
    } else {
        $expected = if ($Mode -eq 'Tuned') { 'Validated' } else { $Mode }
        if ($reply.profile -ne $expected -or $reply.selected -isnot [bool] -or -not $reply.selected) {
            throw 'The profile selection could not be verified.'
        }
        $policy = if ($Mode -eq 'Stock') { 'Automatic restore paused.' } else { "Restore preference: $Mode." }
        $text = "$($reply.message) $($reply.readback). $policy"
    }
} catch {
    $failed = $true
    $text = "GPU $Mode request failed. $($_.Exception.Message)"
    if ($Mode -eq 'Stock') {
        # A missing helper or launch failure must also stop the next scheduled restore.
        try {
            if (-not (Test-Path -LiteralPath $pause)) {
                [IO.File]::Open($pause, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write).Dispose()
            }
            $text += ' Automatic restore paused. Driver settings unverified.'
        } catch { $text += ' Could not persist the restore pause. Check local storage.' }
    }
}
if ($Mode -ne 'Status') {
    try {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $log))
        Add-Content -LiteralPath $log -Value ("{0}  SWITCH: {1}" -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), $text) -Encoding UTF8
    } catch { $text += ' The local log could not be updated.' }
}
if ($failed) { Show $text 48; exit 1 }
Show $text 64
exit 0
