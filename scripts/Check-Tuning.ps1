# Keeps the hardware tuning in place (task GameTools-TuningCheck: 3 min after log-on, every 30 min, 1 min after a display
# driver reset = event 4101):
#   GPU  - restores whichever profile the owner selected:
#          * Validated Max OC (default: 1165 mV, 2650/2450 MHz, VRAM 2248 MHz, power +20 %, performance fan curve)
#          * Quiet Efficiency (gpu-quiet.flag: 1110 mV, 2500/2300 MHz, VRAM 2248 MHz, power -8 %, quiet fan curve + zero-RPM)
#          * Stock AMD defaults (gpu-stock.flag: restore paused)
#   RAM  - 5600 MT/s (BIOS EXPO/XMP profile; lost after a BIOS update or a CMOS reset).
#   Plan - the tuned "Ausbalanciert" power plan is active (no core parking, aggressive boost, EPP 25).
param([switch]$Quiet)
$ErrorActionPreference = 'Continue'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$logDir = Join-Path $gt 'logs'; if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }
$log = Join-Path $logDir 'tuning-check.log'
$quietFlag = Join-Path $gt 'gpu-quiet.flag'
$stockFlag = Join-Path $gt 'gpu-stock.flag'
$isQuietProfile = (Test-Path -LiteralPath $quietFlag)
$profileXml = Join-Path $env:LOCALAPPDATA $(if ($isQuietProfile) { 'AMD\RadeonSoftware\tune-quiet-1055mV-2520-vram2360-power-8.xml' } else { 'AMD\RadeonSoftware\tune-final-1075mV-2718-vram2360-power20.xml' })
$balanced = '381b4222-f694-41f0-9685-ff5bb260df2e'
$ok = @(); $warn = @(); $fixed = @()

# GPU
$gr = $null; $graw = ''
if (Test-Path -LiteralPath $stockFlag) { $ok += 'GPU on AMD defaults by the owner''s choice (gpu-stock.flag) - restore paused' }
else {
    $profArg = if ($isQuietProfile) { 'Quiet' } else { 'Validated' }
    try { $graw = (& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $gt 'Restore-GpuTuning.ps1') -Profile $profArg | Select-Object -Last 1); $gr = $graw | ConvertFrom-Json } catch { }
}
if (Test-Path -LiteralPath $stockFlag) { }
elseif ($gr -and $gr.ok -and -not $gr.changed) {
    $ok += $(if ($isQuietProfile) { 'GPU tuning = Quiet Efficiency profile (2500/2300 MHz, 1110 mV, VRAM 2248, power -8 %, quiet fan curve)' } else { 'GPU tuning = validated Max OC profile (2650/2450 MHz, 1165 mV, VRAM 2248, power +20 %, fan curve)' })
}
elseif ($gr -and $gr.ok -and $gr.changed) { $fixed += "GPU tuning had been reset by AMD - $($gr.profile) profile written back ($(@($gr.diffs).Count) values, read back OK)" }
elseif ($gr -and $gr.driverMismatch) { $warn += "GPU auto-restore paused: $($gr.message). Re-validate a profile for the current driver or switch to Stock (Set-GpuProfile.ps1 -Mode Stock)." }
else { $warn += "GPU tuning could not be restored automatically: $(if ($gr) { $gr.message } else { $graw }). Fallback: AMD Software > Performance > Tuning > Import profile`n$profileXml" }

# RAM
$ram = @(Get-CimInstance Win32_PhysicalMemory -ErrorAction SilentlyContinue | ForEach-Object { [int]$_.ConfiguredClockSpeed })
if ($ram.Count -and ($ram | Measure-Object -Minimum).Minimum -ge 5600) { $ok += "RAM $($ram[0]) MT/s" }
elseif ($ram.Count) { $warn += "RAM runs at $(($ram | Measure-Object -Minimum).Minimum) MT/s instead of 5600 - the BIOS memory profile (EXPO/XMP) was reset (BIOS update or CMOS reset). Fix: BIOS > memory > EXPO/XMP profile 1 (5600), save, restart." }

# power plan - accept Ultimate Performance / High Performance (managed by UCC LockMaxPerformancePowerPlan) without fighting it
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

$line = '{0}  OK: {1}{2}{3}' -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), ($ok -join '; '), $(if ($fixed) { ' | FIXED: ' + ($fixed -join '; ') }), $(if ($warn) { ' | WARN: ' + (($warn | ForEach-Object { ($_ -split "`n")[0] }) -join '; ') })
Add-Content -LiteralPath $log -Value $line -Encoding UTF8
$line
if ($warn -and -not $Quiet) {
    $stateFile = Join-Path $logDir 'tuning-check.popup.txt'
    $key = (Get-Date).ToString('yyyy-MM-dd') + ' ' + (($warn | ForEach-Object { ($_ -split "`n")[0] }) -join ' | ')
    $last = ''; if (Test-Path -LiteralPath $stateFile) { $last = (Get-Content -LiteralPath $stateFile -Raw).Trim() }
    if ($last -ne $key) { Set-Content -LiteralPath $stateFile -Value $key -Encoding UTF8; [void](New-Object -ComObject WScript.Shell).Popup(($warn -join "`n`n"), 0, 'Tuning check (GameTools)', 48) }
}
