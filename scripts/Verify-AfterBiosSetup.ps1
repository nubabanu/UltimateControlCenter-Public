<#
.SYNOPSIS
    Inspect the firmware and hardware Windows reports after a restart.
    This check does not change settings, select profiles or schedule a test.
#>
param([switch]$NoPause)
$ErrorActionPreference = 'Stop'
$failed = $false

function Read-UccInventory {
    param([string]$ClassName, [string[]]$Fields, [scriptblock]$Describe)
    try {
        $items = @(Get-CimInstance -ClassName $ClassName -Property $Fields -OperationTimeoutSec 5 -ErrorAction Stop)
        if (-not $items.Count) { throw 'No inventory rows were returned.' }
        foreach ($row in $items) { & $Describe $row }
    } catch {
        $script:failed = $true
        Write-Output "Unavailable - $ClassName"
    }
}

function Format-UccReading {
    param($Number,[string]$Unit)
    if ($Number -gt 0 -and $Number -ne 65535) { return "$Number $Unit" }
    return 'unknown'
}

Write-Output 'UCC hardware inventory after restart - read only'
Read-UccInventory Win32_BaseBoard Manufacturer,Product,Version {
    param($b)
    "Board - $($b.Manufacturer) $($b.Product) $($b.Version)"
}
Read-UccInventory Win32_BIOS Manufacturer,SMBIOSBIOSVersion,ReleaseDate {
    param($b)
    $date = if ($b.ReleaseDate) { ([datetime]$b.ReleaseDate).ToString('yyyy-MM-dd') } else { 'unknown date' }
    "Firmware - $($b.Manufacturer) $($b.SMBIOSBIOSVersion) - $date"
}
Read-UccInventory Win32_Processor Name,NumberOfCores,NumberOfLogicalProcessors {
    param($cpu)
    "CPU - $($cpu.Name) - $($cpu.NumberOfCores) cores, $($cpu.NumberOfLogicalProcessors) logical processors"
}
Read-UccInventory Win32_PhysicalMemory BankLabel,DeviceLocator,PartNumber,Capacity,ConfiguredClockSpeed,ConfiguredVoltage {
    param($m)
    $size = Format-UccReading ([math]::Round([double]$m.Capacity / 1GB,2)) 'GiB'
    $rate = Format-UccReading $m.ConfiguredClockSpeed 'MT/s'
    $voltage = Format-UccReading $m.ConfiguredVoltage 'mV'
    "RAM - $($m.BankLabel) $($m.DeviceLocator) - $($m.PartNumber) - $size, $rate, $voltage"
}
Read-UccInventory Win32_VideoController Name,DriverVersion,ConfigManagerErrorCode,CurrentHorizontalResolution,CurrentVerticalResolution,CurrentRefreshRate {
    param($g)
    $code = if ($null -eq $g.ConfigManagerErrorCode) { 'unknown' } else { $g.ConfigManagerErrorCode }
    "GPU - $($g.Name) - driver $($g.DriverVersion) - device code $code"
    if ($code -ne 0) { $script:failed = $true }
    if ($g.CurrentHorizontalResolution -and $g.CurrentVerticalResolution) {
        $rate = Format-UccReading $g.CurrentRefreshRate 'Hz'
        "Output - $($g.CurrentHorizontalResolution) x $($g.CurrentVerticalResolution), $rate"
    }
}
Write-Output 'Windows inventory alone cannot verify a memory profile, stability, CPU boost policy, or chassis fan settings.'
Write-Output 'Open Performance & Benchmarks > Live monitor for measurements and memory checks.'
if (-not $NoPause -and [Environment]::UserInteractive -and -not [Console]::IsInputRedirected) {
    Write-Host 'Press Enter to close.'
    [void][Console]::ReadLine()
}
if ($failed) { exit 1 }
exit 0
