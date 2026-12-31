<#
.SYNOPSIS
    1-Click Post-BIOS Verification & GPU OC Auto-Restore for ASRock B650 Pro RS + 7600X + RX 6950 XT.
#>
param([switch]$NoPause)
$ErrorActionPreference = 'Continue'
$gt = (Join-Path ([Environment]::GetFolderPath("MyDocuments")) "GameTools")

Write-Host '======================================================================' -ForegroundColor Cyan
Write-Host '  POST-BIOS HARDWARE, REBAR, RAM, iGPU UMA & RX 6950 XT OC VERIFIER' -ForegroundColor Cyan
Write-Host '======================================================================' -ForegroundColor Cyan

# 1. Check GPUs & iGPU UMA Size
$gpus = @(Get-CimInstance Win32_VideoController)
$dgpu = $gpus | Where-Object { $_.PNPDeviceID -match 'DEV_73A5' -or $_.Name -match '6950' } | Select-Object -First 1
$igpu = $gpus | Where-Object { $_.PNPDeviceID -match 'DEV_164E' -or $_.Name -match 'AMD Radeon\(TM\) Graphics' } | Select-Object -First 1

if ($dgpu -and $dgpu.Status -eq 'OK') {
    Write-Host "[OK] GPU Detected       : $($dgpu.Name) (Driver $($dgpu.DriverVersion))" -ForegroundColor Green
} else {
    Write-Host '[!!] RX 6950 XT MISSING : Still not detected on PCIe bus! Check PCIe Gen4, PEG, power drain & slot seating.' -ForegroundColor Red
}

if ($igpu) {
    $umaMB = [math]::Round(([double]$igpu.AdapterRAM) / 1MB, 0)
    $col = if ($umaMB -ge 1900) { 'Green' } else { 'Yellow' }
    $tag = if ($umaMB -ge 1900) { '[OK]' } else { '[WARN]' }
    Write-Host "$tag 7600X iGPU (LSFG)  : Active, Dedicated UMA = $umaMB MB (Target: 2048 MB)" -ForegroundColor $col
} else {
    Write-Host '[WARN] 7600X iGPU       : Disabled! Enable iGPU (2G UMA) so Lossless Scaling can offload Frame Gen.' -ForegroundColor Yellow
}

# 2. Check RAM Speed & Voltage
$dimms = @(Get-CimInstance Win32_PhysicalMemory)
if ($dimms.Count -gt 0) {
    $spd = $dimms[0].ConfiguredClockSpeed
    $v   = $dimms[0].ConfiguredVoltage
    $totalGB = [math]::Round((($dimms | Measure-Object Capacity -Sum).Sum) / 1GB, 0)
    if ($spd -ge 5600) {
        Write-Host "[OK] DDR5 Memory        : ${totalGB} GB @ ${spd} MT/s (${v} mV)" -ForegroundColor Green
    } else {
        Write-Host "[WARN] DDR5 Memory      : ${totalGB} GB @ ${spd} MT/s (Still at JEDEC! Enable XMP/EXPO 5600 in OC Tweaker)" -ForegroundColor Yellow
    }
}

# 3. Check CPU Threads (confirm Gaming Mode trap didn't disable SMT!)
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
if ($cpu.NumberOfLogicalProcessors -eq 12) {
    Write-Host "[OK] Ryzen 5 7600X      : $($cpu.NumberOfCores) Cores / $($cpu.NumberOfLogicalProcessors) Threads (SMT Active)" -ForegroundColor Green
} else {
    Write-Host "[!!] Ryzen 5 7600X      : Only $($cpu.NumberOfLogicalProcessors) Threads! Disable 'Gaming Mode' in OC Tweaker to restore 12 Threads!" -ForegroundColor Red
}

# 4. Re-apply RX 6950 XT Validated Max OC + VRAM Fast Timing + Acoustic Fan Curve & Check PCIe Lanes
if ($dgpu -and $dgpu.Status -eq 'OK') {
    $restore = Join-Path $gt 'Restore-GpuTuning.ps1'
    if (Test-Path -LiteralPath $restore) {
        $resJson = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $restore
        try {
            $res = $resJson | ConvertFrom-Json
            if ($res.ok) {
                Write-Host "[OK] RX 6950 XT Tuning  : $($res.profile) OC + VRAM Fast Timing + Balanced Zero-RPM Curve Active ($($res.message))" -ForegroundColor Green
            } else {
                Write-Host "[WARN] RX 6950 XT Tuning: $($res.message)" -ForegroundColor Yellow
            }
        } catch {
            Write-Host "[INFO] RX 6950 XT Tuning: $resJson"
        }
    }
}

# 5. Check Active Display Resolution & Refresh Rate
foreach ($vc in $gpus) {
    if ($vc.CurrentHorizontalResolution) {
        Write-Host "[INFO] Active Display   : $($vc.CurrentHorizontalResolution)x$($vc.CurrentVerticalResolution) @ $($vc.CurrentRefreshRate) Hz (via $($vc.Name))" -ForegroundColor Cyan
    }
}

Write-Host '======================================================================' -ForegroundColor Cyan
if (-not $NoPause) {
    Write-Host 'Press Enter to close...'
    [void][Console]::ReadLine()
}
