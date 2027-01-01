# Keeps the hardware tuning in place (task GameTools-TuningCheck: 3 min after log-on, every 30 min, 1 min after a display
# driver reset = event 4101):
#   GPU  - no automatic tuning without one explicit gpu-quiet.flag or gpu-tuned.flag.
#          gpu-stock.flag pauses restore. It does not verify active driver settings.
#   RAM  - compare against the highest observed speed on this PC and kit. No BIOS changes.
#          -RamOnly skips GPU and power actions and shows the kit-specific filenames.
#          Put a single integer MT/s target in ram-target-<kit>.txt beside this script.
#          Remove the target to use history. Delete logs\ram-baseline-<kit>.txt to relearn.
#          -ShowWarnings opts in to a brief popup once per incident. -Quiet suppresses it.
#   Plan - the tuned "Ausbalanciert" power plan is active (no core parking, aggressive boost, EPP 25).
param([switch]$Quiet, [switch]$RamOnly, [switch]$ShowWarnings)
$ErrorActionPreference = 'Continue'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$logDir = Join-Path $gt 'logs'; if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }
$log = Join-Path $logDir 'tuning-check.log'
$quietFlag = Join-Path $gt 'gpu-quiet.flag'
$stockFlag = Join-Path $gt 'gpu-stock.flag'
$pauseFlag = Join-Path $gt 'gpu-restore-paused.flag'
$tunedFlag = Join-Path $gt 'gpu-tuned.flag'
$balanced = '381b4222-f694-41f0-9685-ff5bb260df2e'
$ok = @(); $warn = @(); $fixed = @()

# GPU. The restore helper independently rechecks selection, hardware and driver.
$gpuFailed = $false
if (-not $RamOnly) {
    try {
        if (Test-Path -LiteralPath $pauseFlag -ErrorAction Stop) {
            throw 'Automatic GPU restore paused after a Stock request. Driver settings unverified. Select a profile manually to resume.'
        }
        $choices = @($stockFlag, $quietFlag, $tunedFlag | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf -ErrorAction Stop })
        if ($choices.Count -gt 1) { throw 'Conflicting GPU selections. Choose one profile to continue.' }
        if (-not $choices.Count) { $ok += 'GPU restore paused (no profile selected), active driver settings unverified' }
        elseif ($choices[0] -eq $stockFlag) { $ok += 'GPU restore paused (gpu-stock.flag), active driver settings unverified' }
        else {
            $profileArg = if ($choices[0] -eq $quietFlag) { 'Quiet' } else { 'Validated' }
            $tool = Join-Path $gt 'Restore-GpuTuning.ps1'
            if (-not (Get-Command -Name $tool -CommandType ExternalScript -ErrorAction Stop).Parameters.ContainsKey('SelectProfile')) {
                throw 'Update the GPU restore helper first.'
            }
            $raw = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $tool -Profile $profileArg | Select-Object -Last 1
            $code = $LASTEXITCODE
            $reply = $raw | ConvertFrom-Json -ErrorAction Stop
            if ($code -ne 0 -or $reply.ok -isnot [bool] -or -not $reply.ok -or $reply.profile -ne $profileArg -or -not $reply.readback) {
                if ($reply.message -and -not $reply.ok) { throw $reply.message }
                throw 'Unable to verify driver settings.'
            }
            if ($reply.changed) { $fixed += "GPU $($reply.message)" }
            else { $ok += "GPU $($reply.message)" }
        }
    } catch {
        $gpuFailed = $true
        $warn += "GPU restore not verified. $($_.Exception.Message)"
    }
}

# Keep kit identity and locking consistent with TuningHealth. Do not record DIMM serials.
function Get-RamKitId($Modules) {
    [string[]]$keys = foreach ($module in $Modules) {
        ($module.DeviceLocator, $module.Manufacturer, $module.PartNumber, $module.SerialNumber, $module.Capacity, $module.SMBIOSMemoryType |
            ForEach-Object { ([string]$_).Trim().ToUpperInvariant() }) -join '|'
    }
    [Array]::Sort($keys, [StringComparer]::Ordinal)
    $identity = ([string]$env:COMPUTERNAME).Trim().ToUpperInvariant() + "`n" + ($keys -join "`n")
    $hash = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes($identity)), 0, 8).Replace('-', '').ToLowerInvariant() }
    finally { $hash.Dispose() }
}
function ConvertTo-RamRate([string]$Text) {
    $value = $Text.Trim()
    if ($value -match '^[0-9]{1,5}$' -and [int]$value -ge 1 -and [int]$value -le 65534) { [int]$value }
}
function Read-RamRateFile([string]$Path) {
    if ([IO.FileInfo]::new($Path).Length -le 32) { ConvertTo-RamRate ([IO.File]::ReadAllText($Path)) }
}

try {
    $modules = @(Get-CimInstance Win32_PhysicalMemory -ErrorAction Stop)
    $rates = @($modules | ForEach-Object { ConvertTo-RamRate $_.ConfiguredClockSpeed })
    if (-not $modules.Count -or $rates.Count -ne $modules.Count) {
        $warn += 'RAM speed unavailable for one or more modules. History unchanged.'
    } else {
        $currentMt = [int]($rates | Measure-Object -Minimum).Minimum
        $kitId = Get-RamKitId $modules
        $baselineFile = Join-Path $logDir "ram-baseline-$kitId.txt"
        $targetFile = Join-Path $gt "ram-target-$kitId.txt"
        if ($RamOnly) { $ok += "RAM files: ram-target-$kitId.txt, logs\ram-baseline-$kitId.txt" }
        $gate = [Threading.Mutex]::new($false, "Local\UCC_RamBaseline_$kitId")
        $locked = $false
        try {
            try { $locked = $gate.WaitOne(1000) } catch [Threading.AbandonedMutexException] { $locked = $true }
            if (-not $locked) { throw 'RAM history busy' }
            $baselineMt = $targetMt = $null
            if ([IO.File]::Exists($targetFile)) {
                $targetMt = Read-RamRateFile $targetFile
                if (-not $targetMt) { $warn += "Ignored invalid ram-target-$kitId.txt. Use one integer in MT/s." }
            }
            $hasBaseline = [IO.File]::Exists($baselineFile)
            if ($hasBaseline) { $baselineMt = Read-RamRateFile $baselineFile }
            if ($hasBaseline -and -not $baselineMt) {
                $warn += "Invalid RAM history. Remove logs\ram-baseline-$kitId.txt to relearn."
            } elseif (-not $hasBaseline -or $currentMt -gt $baselineMt) {
                $temp = Join-Path $logDir ([IO.Path]::GetRandomFileName())
                try {
                    [IO.File]::WriteAllText($temp, [string]$currentMt, [Text.Encoding]::ASCII)
                    if ($hasBaseline) { [IO.File]::Replace($temp, $baselineFile, [NullString]::Value) }
                    else { [IO.File]::Move($temp, $baselineFile) }
                    $baselineMt = $currentMt
                } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
            }
        } finally {
            if ($locked) { $gate.ReleaseMutex() }
            $gate.Dispose()
        }
        $expectedMt = if ($targetMt) { $targetMt } else { $baselineMt }
        $source = if ($targetMt) { 'local target' } else { 'observed baseline' }
        if ($expectedMt -and $currentMt -lt $expectedMt) {
            $warn += "RAM runs at $currentMt MT/s, below the $source of $expectedMt MT/s (kit $kitId). Verify the reading and your intended memory settings."
        } elseif ($expectedMt) {
            $ok += "RAM $currentMt MT/s ($source $expectedMt MT/s, kit $kitId)"
        } else { $ok += "RAM $currentMt MT/s (no comparison available)" }
    }
} catch { $warn += 'RAM speed or local history unavailable. Check access and retry.' }

# power plan - accept Ultimate Performance / High Performance (managed by UCC LockMaxPerformancePowerPlan) without fighting it
if (-not $RamOnly) {
$ultimate = 'e9a42b02-d5df-448d-aa00-03f14749eb61'
$high = '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c'
$saver = 'a1841308-3541-4fab-bc81-f71556f20b4a'
$act = "$(powercfg /getactivescheme)"
if ($act -match $ultimate -or $act -match $high) {
    $label = ($act -replace '.*\((.*)\).*', '$1').Trim()
    $ok += "power plan '$label' (max performance)"
    $checkBalanced = $false
}
elseif ($act -match $saver) {
    $old = ($act -replace '.*\((.*)\).*', '$1')
    & powercfg /setactive $balanced
    if ("$(powercfg /getactivescheme)" -match $balanced) { $fixed += "power plan '$old' -> Ausbalanciert (tuned) switched back" } else { $warn += "power plan is '$old' and could not be switched back to Ausbalanciert" }
    $checkBalanced = $true
}
else {
    $checkBalanced = $true
}
if ($checkBalanced) {
function Get-PlanValue($sub, $set) { $o = powercfg /qh $balanced $sub $set 2>$null; $v = (($o | Select-String 'Wechselstromeinstellung|AC Power Setting Index' | Select-Object -First 1).Line -replace '.*:\s*', '').Trim(); if ($v) { [Convert]::ToInt32($v, 16) } else { $null } }
$park = Get-PlanValue '54533251-82be-4824-96c1-47b60b740d00' '0cc5b647-c1df-4637-891a-dec35c318583'
$boost = Get-PlanValue '54533251-82be-4824-96c1-47b60b740d00' 'be337238-0d82-4146-a960-4f3749d470c7'
$epp = Get-PlanValue '54533251-82be-4824-96c1-47b60b740d00' '36687f9e-e3a5-4dbf-b1dc-15eb381c6863'
if ($park -eq 100 -and $boost -eq 2 -and $epp -eq 25) { $ok += 'power plan tuned (no core parking, aggressive boost, EPP 25)' }
else { $warn += "power plan values changed: core parking min $park % (want 100), boost mode $boost (want 2), EPP $epp (want 25)" }
}
}

$line = '{0}  OK: {1}{2}{3}' -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), ($ok -join '; '), $(if ($fixed) { ' | FIXED: ' + ($fixed -join '; ') }), $(if ($warn) { ' | WARN: ' + (($warn | ForEach-Object { ($_ -split "`n")[0] }) -join '; ') })
if ($RamOnly) { $line; return }
Add-Content -LiteralPath $log -Value $line -Encoding UTF8
$line
$stateFile = Join-Path $logDir 'tuning-check.popup.txt'
if (-not $warn) {
    if (Test-Path -LiteralPath $stateFile) { Remove-Item -LiteralPath $stateFile -ErrorAction SilentlyContinue }
} elseif ($ShowWarnings -and -not $Quiet) {
    $key = ($warn | ForEach-Object { ($_ -split "`n")[0] } | Sort-Object -Unique) -join ' | '
    $last = ''
    if (Test-Path -LiteralPath $stateFile) { $last = "$(Get-Content -LiteralPath $stateFile -Raw -ErrorAction SilentlyContinue)".Trim() }
    if ($last -ne $key) {
        try {
            [void](New-Object -ComObject WScript.Shell).Popup(($warn -join "`n`n"), 8, 'Tuning check (GameTools)', 48)
            Set-Content -LiteralPath $stateFile -Value $key -Encoding UTF8
        } catch { }
    }
}
if ($gpuFailed) { exit 1 }
exit 0
