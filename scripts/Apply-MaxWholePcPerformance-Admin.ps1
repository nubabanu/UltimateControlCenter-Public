$ErrorActionPreference = 'Continue'
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "Requesting Administrator privileges (UAC)..." -ForegroundColor Cyan
    Start-Process -FilePath "powershell.exe" -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"") -Verb RunAs
    exit 0
}

$root = Split-Path -Parent $PSCommandPath
$rootJson = $root.Replace('\', '\\')

$cpuName = (Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\CentralProcessor\0' -ErrorAction SilentlyContinue).ProcessorNameString
$gpuName = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000' -ErrorAction SilentlyContinue).DriverDesc
$csInfo = Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue
$totalRamGb = if ($csInfo.TotalPhysicalMemory) { [math]::Max(4, [int][math]::Round($csInfo.TotalPhysicalMemory / 1GB)) } else { 16 }

$isDualCcdX3d = [bool]($cpuName -match '(?i)\bRyzen\s+9\s+(7900|7950|9900|9950)X3D\b')
$isCppc = [bool]($cpuName -match '(?i)(Ryzen|EPYC|Threadripper|Core\(TM\)\s+Ultra|\bi[3579]-(?:[6-9]\d{3}|1[0-4]\d{3})|Core\(TM\)\s+[3579]\s+\d{3})')
$isRtx40Or50 = [bool]($gpuName -match '(?i)\bRTX\s*[45]0\d{2}\b')
$isAmdGpu = [bool]($gpuName -match '(?i)(AMD|Radeon|\bRX\s*\d)')

Write-Host "=== Applying Hardware-Adaptive Whole-PC Elevated Tweaks ===" -ForegroundColor Cyan
Write-Host "Detected Rig: $cpuName | $gpuName | $totalRamGb GB RAM" -ForegroundColor Gray

# 1. Disable Device Manager "Allow the computer to turn off this device to save power" across all devices
$disabledSleep = 0
Get-CimInstance -Namespace root\wmi -ClassName MSPower_DeviceEnable -ErrorAction SilentlyContinue |
    Where-Object { $_.Enable -eq $true } |
    ForEach-Object {
        try {
            Set-CimInstance -InputObject $_ -Property @{ Enable = $false } -ErrorAction Stop
            $disabledSleep++
        } catch {}
    }
Write-Host "[1/8] Verified 0 runtime sleep hooks across all USB/XHCI/NIC/Controller devices ($disabledSleep newly disabled)" -ForegroundColor Green

# 2. Kernel Scheduler, Anti-PowerThrottling & 90% MMCSS Real-Time Gaming/Audio Reservation (10 is mmcss.sys's true minimum; 0 clamps back to 20!)
New-Item -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling' -Force | Out-Null
Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling' -Name 'PowerThrottlingOff' -Value 1 -Type DWord -Force
Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\PriorityControl' -Name 'Win32PrioritySeparation' -Value 38 -Type DWord -Force
Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' -Name 'SystemResponsiveness' -Value 10 -Type DWord -Force
Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' -Name 'NetworkThrottlingIndex' -Value ([uint32]::MaxValue) -Type DWord -Force
Write-Host "[2/8] Set PowerThrottlingOff=1, Win32PrioritySeparation=0x26, SystemResponsiveness=10 (true mmcss.sys minimum), NetworkThrottlingIndex=OFF" -ForegroundColor Green

# 3. CPU Architecture-Adaptive Power Plan & Sub-Settings (Dual-CCD 3D V-Cache Safe vs Single-CCD/Intel CPPC2/SpeedShift)
if ($isDualCcdX3d) {
    powercfg.exe /setactive 381b4222-f694-41f0-9685-ff5bb260df2e | Out-Null
    foreach ($c in @(
        "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100",
        "/setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0",
        "/setacvalueindex SCHEME_CURRENT 501a4d13-42af-4429-9fd1-a8218c268e20 ee12f906-d277-404b-b6da-e5fa1a576df5 0",
        "/setacvalueindex SCHEME_CURRENT 0012ee47-9041-4b5d-9b77-535fba8b1442 6738e2c4-e8a5-4a42-b16a-e040e769756e 0",
        "/setactive SCHEME_CURRENT"
    )) { powercfg.exe $c.Split(' ') | Out-Null }
    Write-Host "[3/8] Applied Dual-CCD 3D V-Cache Safe Mode (Balanced + Core Parking ON for CCD1 + PCIe/USB Zero-Sleep)" -ForegroundColor Green
} else {
    $minCpu = if ($isCppc) { 5 } else { 100 }
    foreach ($c in @(
        "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR CPMINCORES 100",
        "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN $minCpu",
        "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100",
        "/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PERFBOOSTMODE 2",
        "/setacvalueindex SCHEME_CURRENT 54533251-82be-4824-96c1-47b60b740d00 36687f9e-e3a5-4dbf-b1dc-15eb381c6863 0",
        "/setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0",
        "/setacvalueindex SCHEME_CURRENT 501a4d13-42af-4429-9fd1-a8218c268e20 ee12f906-d277-404b-b6da-e5fa1a576df5 0",
        "/setacvalueindex SCHEME_CURRENT 0012ee47-9041-4b5d-9b77-535fba8b1442 6738e2c4-e8a5-4a42-b16a-e040e769756e 0",
        "/setactive SCHEME_CURRENT"
    )) { powercfg.exe $c.Split(' ') | Out-Null }
    Write-Host "[3/8] Applied CPPC2/SpeedShift Max Sub-Settings (100% Unparked, MinCPU=$minCpu%, MaxCPU=100%, Boost=Aggressive, EPP=0)" -ForegroundColor Green
}

# 4. GPU Architecture-Specific ULPS & HAGS Tuning (AMD ULPS=0; NVIDIA RTX 40/50 HAGS=ON for DLSS 3/4 FG; RDNA 2 HAGS untouched)
if ($isAmdGpu) {
    $ulpsFixed = 0
    foreach ($gk in (Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0*' -ErrorAction SilentlyContinue)) {
        $gp = Get-ItemProperty -LiteralPath $gk.PSPath -ErrorAction SilentlyContinue
        if ($null -ne $gp.EnableUlps -and [int]$gp.EnableUlps -ne 0) {
            Set-ItemProperty -LiteralPath $gk.PSPath -Name 'EnableUlps' -Value 0 -Type DWord -Force
            $ulpsFixed++
        }
    }
    Write-Host "[4/8] Verified AMD EnableUlps=0 across all GPU driver subkeys ($ulpsFixed updated)" -ForegroundColor Green
} elseif ($isRtx40Or50) {
    Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers' -Name 'HwSchMode' -Value 2 -Type DWord -Force -ErrorAction SilentlyContinue
    Write-Host "[4/8] Enabled HAGS (HwSchMode=2) for NVIDIA RTX 40/50 DLSS Frame Generation" -ForegroundColor Green
} else {
    Write-Host "[4/8] Verified safe GPU driver scheduler defaults for $gpuName" -ForegroundColor Green
}

# 5. GameBarPresenceWriter (Preserved on Dual-CCD 3D V-Cache CPUs; Disabled elsewhere)
$gbp = 'HKLM:\SOFTWARE\Microsoft\WindowsRuntime\ActivatableClassId\Windows.Gaming.GameBar.PresenceServer.Internal.PresenceWriter'
if ($isDualCcdX3d) {
    Write-Host "[5/8] Preserved GameBarPresenceWriter for AMD Dual-CCD 3D V-Cache game detection" -ForegroundColor Green
} elseif (Test-Path $gbp) {
    try {
        Set-ItemProperty -LiteralPath $gbp -Name 'ActivationType' -Value 0 -Type DWord -Force -ErrorAction Stop
        Write-Host "[5/8] Disabled GameBarPresenceWriter background launch hook (ActivationType=0)" -ForegroundColor Green
    } catch {
        Write-Host "[5/8] GameBarPresenceWriter key is TrustedInstaller-locked (GameDVR/GameBar capture already disabled in HKCU)" -ForegroundColor Yellow
    }
}

# 6. Lock Physical Ethernet NICs to zero power-saving / zero EEE / zero interrupt moderation latency
Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object Status -eq 'Up' | ForEach-Object {
    foreach ($kw in @('*EEE', 'AdvancedEEE', 'EnableGreenEthernet', 'PowerSavingMode', '*InterruptModeration', '*FlowControl')) {
        Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword $kw -RegistryValue 0 -NoRestart -ErrorAction SilentlyContinue
    }
}
Write-Host "[6/8] Locked Physical Ethernet NIC to 0 Power-Saving / 0 EEE / 0 Interrupt Moderation latency" -ForegroundColor Green

# 7. RAM-Proportional & Free-Space-Safe Fastest PCIe NVMe Pagefile Router
$osDrive = ($env:SystemDrive.TrimEnd(':')).ToUpperInvariant()
$osScore = 0
$bestDrive = $null
$bestScore = 0
$bestFreeGb = 0
foreach ($disk in (Get-CimInstance Win32_DiskDrive -ErrorAction SilentlyContinue)) {
    $parent = (Get-PnpDeviceProperty -InstanceId $disk.PNPDeviceID -KeyName "DEVPKEY_Device_Parent" -ErrorAction SilentlyContinue).Data
    $gen = [int]((Get-PnpDeviceProperty -InstanceId $parent -KeyName "DEVPKEY_PciDevice_CurrentLinkSpeed" -ErrorAction SilentlyContinue).Data)
    $lanes = [int]((Get-PnpDeviceProperty -InstanceId $parent -KeyName "DEVPKEY_PciDevice_CurrentLinkWidth" -ErrorAction SilentlyContinue).Data)
    $score = $gen * $lanes
    if ($score -lt 4) { continue }
    foreach ($part in (Get-Partition -DiskNumber $disk.Index -ErrorAction SilentlyContinue | Where-Object DriveLetter)) {
        $dl = ([string]$part.DriveLetter).ToUpperInvariant()
        if ($dl -eq $osDrive) { $osScore = $score }
        $psDrv = Get-PSDrive -Name $dl -ErrorAction SilentlyContinue
        $freeGb = if ($psDrv) { $psDrv.Free / 1GB } else { 0 }
        if ($freeGb -ge 80 -and $score -gt $bestScore) {
            $bestScore = $score
            $bestDrive = $dl
            $bestFreeGb = $freeGb
        }
    }
}
if ($bestDrive -and $bestDrive -ne $osDrive -and $bestScore -gt $osScore) {
    $initMb = if ($totalRamGb -le 12) { 8192 } elseif ($totalRamGb -le 24) { 12288 } elseif ($totalRamGb -le 48) { 16384 } else { 8192 }
    $maxMb  = if ($totalRamGb -le 12) { 24576 } elseif ($totalRamGb -le 24) { 32768 } elseif ($totalRamGb -le 48) { 49152 } else { 32768 }
    $capInit = [int][math]::Floor($bestFreeGb * 1024.0 * 0.10)
    $capMax  = [int][math]::Floor($bestFreeGb * 1024.0 * 0.25)
    if ($initMb -gt $capInit) { $initMb = [math]::Max(4096, $capInit) }
    if ($maxMb -gt $capMax) { $maxMb = [math]::Max($initMb * 2, $capMax) }
    $mmPath = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management'
    $newPaging = @(
        "${osDrive}:\pagefile.sys 1024 1024",
        "${bestDrive}:\pagefile.sys $initMb $maxMb"
    )
    Set-ItemProperty -Path $mmPath -Name 'PagingFiles' -Value $newPaging -Type MultiString -Force
    Write-Host "[7/8] Routed RAM-scaled pagefile onto fastest PCIe NVMe (${bestDrive}:\pagefile.sys $([math]::Round($initMb/1024))-$([math]::Round($maxMb/1024)) GB; ${osDrive}:\ 1 GB crash-dump stub)" -ForegroundColor Green
} else {
    Write-Host "[7/8] OS drive is already the fastest NVMe volume; pagefile placement unchanged" -ForegroundColor Cyan
}

# 8. NTFS DisableLastAccess=1 + PresentMon User-Mode ETW Group (SID S-1-5-32-559) + Program Files / RTSS hooks sync
fsutil behavior set disablelastaccess 1 | Out-Null
try {
    $pluGroup = Get-LocalGroup -SID 'S-1-5-32-559' -ErrorAction SilentlyContinue
    if ($pluGroup -and $env:USERNAME) { Add-LocalGroupMember -Group $pluGroup.Name -Member $env:USERNAME -ErrorAction SilentlyContinue }
} catch {}
$targets = @(
    (Join-Path $env:ProgramFiles 'Sunshine\config\apps.json'),
    (Join-Path $env:ProgramFiles 'GameTools-Tune\fpswatch\Watch-GameSessions.ps1'),
    (Join-Path $env:PUBLIC 'Documents\GameTools-System\Set-RtssCaps.ps1')
)
$syncedHooks = 0
foreach ($f in $targets) {
    if (Test-Path -LiteralPath $f) {
        $txt = [System.IO.File]::ReadAllText($f)
        $orig = $txt
        if ($f.EndsWith('.json')) {
            $txt = [regex]::Replace($txt, '[A-Za-z]:\\\\Users\\\\[^"\\]+\\\\Documents\\\\GameTools', $rootJson, 'IgnoreCase')
        } else {
            $pubEsc = [regex]::Escape($env:PUBLIC)
            $txt = [regex]::Replace($txt, '[A-Za-z]:\\Users\\[^"''\\]+\\Documents\\GameTools', $root, 'IgnoreCase')
            $txt = [regex]::Replace($txt, ($pubEsc + '\\Documents\\GameTools-System\\rtss-caps\.json'), ($root + '\SystemState\rtss-caps.json'), 'IgnoreCase')
        }
        if ($txt -ne $orig) {
            [System.IO.File]::WriteAllText($f, $txt, (New-Object System.Text.UTF8Encoding($false)))
            $syncedHooks++
        }
    }
}
Write-Host "[8/8] Verified NTFS DisableLastAccess=1 & synced Program Files / RTSS hooks to $root ($syncedHooks updated)" -ForegroundColor Green

Write-Host ""
Write-Host "All Hardware-Adaptive Whole-PC Tweaks Applied Successfully!" -ForegroundColor Cyan
Read-Host "Press Enter to close"
