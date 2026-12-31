# Weekly drive health watch (set up 2026-11-30). Reads the health counters of the NVMe drives (C:, D:, K:) and warns with a
# message box only when something changed for the worse: new unreadable spots ("media errors"), a critical warning from the
# drive, or little spare area left. D: (Fanxiang S500PRO) failed once in November 2026 and carries 276 old media errors:
# a higher number means new damage -> move what matters off that drive. Log: logs\drive_health.txt next to this script.
param([switch]$Quiet)
$ErrorActionPreference = 'SilentlyContinue'
$here = $PSScriptRoot; $logDir = Join-Path $here 'logs'; New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$log = Join-Path $logDir 'drive_health.txt'; $baseFile = Join-Path $here 'drive_health_baseline.json'
$base = @{}; if (Test-Path -LiteralPath $baseFile) { (Get-Content -LiteralPath $baseFile -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $base[$_.Name] = [long]$_.Value } }
$warn = @(); $lines = @()
foreach ($d in Get-PhysicalDisk | Where-Object BusType -eq 'NVMe' | Sort-Object { [int]$_.DeviceId }) {
  $out = (& (Join-Path $here 'Get-NvmeHealth.ps1') -Disk ([int]$d.DeviceId) 2>&1 | Out-String)
  $letters = (Get-Partition -DiskNumber ([int]$d.DeviceId) | Where-Object DriveLetter | ForEach-Object { "$($_.DriveLetter):" }) -join ' '
  if ($out -notmatch 'media errors (\d+)') { $lines += "$letters $($d.FriendlyName): health could not be read"; continue }
  $media = [long]$Matches[1]
  $crit = if ($out -match 'critical warning 0x([0-9A-Fa-f]+)') { [Convert]::ToInt32($Matches[1], 16) } else { 0 }
  $spare = if ($out -match 'available spare (\d+) %') { [int]$Matches[1] } else { 100 }
  $temp = if ($out -match 'temperature (\d+) C') { [int]$Matches[1] } else { 0 }
  $key = "$($d.SerialNumber)".Trim()
  $lines += "$letters $($d.FriendlyName): media errors $media, critical warning $crit, spare $spare %, $temp C"
  if ($base.ContainsKey($key) -and $media -gt $base[$key]) { $warn += "$letters $($d.FriendlyName): unreadable spots rose from $($base[$key]) to $media. New damage: move important files off this drive." }
  if ($crit -ne 0) { $warn += "$letters $($d.FriendlyName): the drive reports a critical warning (code $crit)." }
  if ($spare -lt 20) { $warn += "$letters $($d.FriendlyName): only $spare % spare area left." }
  if (-not $base.ContainsKey($key)) { $base[$key] = $media }
}
($base | ConvertTo-Json) | Set-Content -LiteralPath $baseFile -Encoding utf8
"$(Get-Date -Format 'yyyy-MM-dd HH:mm')  " + ($lines -join ' | ') + $(if ($warn) { '  WARNING: ' + ($warn -join ' ') } else { '  ok' }) | Out-File -LiteralPath $log -Append -Encoding utf8
$lines; if ($warn) { $warn | ForEach-Object { "WARNING: $_" }; if (-not $Quiet) { [void](New-Object -ComObject WScript.Shell).Popup(($warn -join "`n`n"), 0, 'Drive health warning (GameTools)', 48) } } else { 'ok: nothing changed for the worse' }
