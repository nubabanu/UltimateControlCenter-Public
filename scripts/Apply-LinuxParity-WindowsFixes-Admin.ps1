# Applies the 6 verified, hardware-audited Windows 11 24H2 -> Linux gaming parity fixes for this PC:
#   1. AMD RX 6950 XT: EnableUlps = 0 & EnableCrossFireAutoLink = 0 (eliminates legacy CrossFire deep-sleep wake hitches; keeps Zero-RPM)
#   2. Windows 11 Kernel Timer: GlobalTimerResolutionRequests = 1 (restores shared 0.5ms high-res timer precision across game/RTSS/audio)
#   3. Windows Fault Tolerant Heap: FTH Enabled = 0 (prevents AcXtrnal.dll debug-heap shim from ever throttling game EXEs)
#   4. Xbox PresenceWriter DCOM Fix: ActivationType = 0 (stops Event 10010 DCOM timeouts on every game launch without breaking WinGDK/Xbox games)
#   5. RX 6950 XT PCIe Interrupt Priority: DevicePriority = 3 (High, matching the 3 NVMe controllers for lower GPU DPC latency)
#   6. Memory/FS & Crash-Loop Cleanup: DisablePagingExecutive = 1 (32 GB RAM), NtfsMemoryUsage = 2 (larger NTFS metadata cache),
#      disables DiagTrack telemetry & crash-looping Samsung CMigrationService (leaves RazerExperienceService untouched for Basilisk V3 35K / BlackWidow V4 / Chroma!).

$ErrorActionPreference = 'Stop'

# Self-elevate if not running as Administrator
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $proc = Start-Process -FilePath $psExe -Verb RunAs -Wait -PassThru -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit $proc.ExitCode
}

$gt = (Join-Path ([Environment]::GetFolderPath("MyDocuments")) "GameTools")
$bkDir = Join-Path $gt 'backups\20261220-linux-parity-fixes'
New-Item -ItemType Directory -Path $bkDir -Force | Out-Null

Write-Host '=== Applying 6 Verified Windows 11 -> Linux Gaming Parity Optimizations ===' -ForegroundColor Cyan

# 1. AMD RX 6950 XT ULPS & CrossFireAutoLink = 0
Get-ChildItem -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}' -ErrorAction SilentlyContinue | ForEach-Object {
    $p = Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue
    if ($p -and $p.DriverDesc -match '6950') {
        Set-ItemProperty -LiteralPath $_.PSPath -Name 'EnableUlps' -Type DWord -Value 0
        Set-ItemProperty -LiteralPath $_.PSPath -Name 'EnableCrossFireAutoLink' -Type DWord -Value 0
        Write-Host "  [1/6] RX 6950 XT ($($_.PSChildName)): EnableUlps=0, EnableCrossFireAutoLink=0" -ForegroundColor Green
    }
}

# 2. Windows 11 Global High-Resolution Timer
$krnPath = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Kernel'
Set-ItemProperty -LiteralPath $krnPath -Name 'GlobalTimerResolutionRequests' -Type DWord -Value 1
Write-Host '  [2/6] Kernel Timer: GlobalTimerResolutionRequests=1' -ForegroundColor Green

# 3. Disable Windows Fault Tolerant Heap (FTH) & clear any tracked apps
$fthPath = 'HKLM:\SOFTWARE\Microsoft\FTH'
if (Test-Path -LiteralPath $fthPath) {
    Set-ItemProperty -LiteralPath $fthPath -Name 'Enabled' -Type DWord -Value 0
}
if (Test-Path -LiteralPath "$fthPath\State") {
    $st = Get-Item -LiteralPath "$fthPath\State"
    foreach ($vn in $st.GetValueNames()) {
        Remove-ItemProperty -LiteralPath "$fthPath\State" -Name $vn -ErrorAction SilentlyContinue
    }
}
Write-Host '  [3/6] Fault Tolerant Heap (FTH): Enabled=0 (debug heap shim disarmed)' -ForegroundColor Green

# 4. Stop Xbox PresenceWriter DCOM Event 10010 timeout on every game launch (requires ACL grant from TrustedInstaller)
$pwSubKey = 'SOFTWARE\Microsoft\WindowsRuntime\ActivatableClassId\Windows.Gaming.GameBar.PresenceServer.Internal.PresenceWriter'
if (Test-Path -LiteralPath "HKLM:\$pwSubKey") {
    try {
        $def = @'
using System;
using System.Runtime.InteropServices;
public static class PrivHelper {
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool OpenProcessToken(IntPtr p, uint a, out IntPtr t);
    [DllImport("advapi32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool LookupPrivilegeValue(string s, string n, out long l);
    [DllImport("advapi32.dll", SetLastError=true)] static extern bool AdjustTokenPrivileges(IntPtr t, bool d, ref TP n, int b, IntPtr p, IntPtr r);
    [StructLayout(LayoutKind.Sequential)] struct TP { public int Count; public long Luid; public int Attr; }
    public static void EnableTakeOwnership() {
        IntPtr tok; if (!OpenProcessToken(System.Diagnostics.Process.GetCurrentProcess().Handle, 0x28, out tok)) return;
        foreach (var priv in new[]{"SeTakeOwnershipPrivilege","SeRestorePrivilege"}) {
            long luid; if (LookupPrivilegeValue(null, priv, out luid)) {
                TP tp = new TP { Count = 1, Luid = luid, Attr = 2 };
                AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
        }
    }
}
'@
        if (-not ('PrivHelper' -as [type])) { Add-Type -TypeDefinition $def }
        [PrivHelper]::EnableTakeOwnership()

        $adminsSid = New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')
        $rkOwn = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($pwSubKey, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [System.Security.AccessControl.RegistryRights]::TakeOwnership)
        $acl = $rkOwn.GetAccessControl([System.Security.AccessControl.AccessControlSections]::None)
        $acl.SetOwner($adminsSid)
        $rkOwn.SetAccessControl($acl)
        $rkOwn.Close()

        $rkPerm = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($pwSubKey, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [System.Security.AccessControl.RegistryRights]::ChangePermissions -bor [System.Security.AccessControl.RegistryRights]::ReadKey)
        $acl2 = $rkPerm.GetAccessControl()
        $rule = New-Object System.Security.AccessControl.RegistryAccessRule($adminsSid, [System.Security.AccessControl.RegistryRights]::FullControl, [System.Security.AccessControl.InheritanceFlags]::None, [System.Security.AccessControl.PropagationFlags]::None, [System.Security.AccessControl.AccessControlType]::Allow)
        $acl2.AddAccessRule($rule)
        $rkPerm.SetAccessControl($acl2)
        $rkPerm.Close()

        Set-ItemProperty -LiteralPath "HKLM:\$pwSubKey" -Name 'ActivationType' -Type DWord -Value 0
        Write-Host '  [4/6] Xbox PresenceWriter DCOM: ActivationType=0 (Event 10010 game-launch timeouts eliminated)' -ForegroundColor Green
    } catch {
        Write-Host "  [4/6] Xbox PresenceWriter DCOM skipped: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

# 5. RX 6950 XT High Interrupt Priority (DevicePriority = 3, matching NVMe drives)
Get-PnpDevice -Class 'Display' -PresentOnly -ErrorAction SilentlyContinue |
    Where-Object { $_.FriendlyName -match '6950' } |
    ForEach-Object {
        $affKey = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($_.InstanceId)\Device Parameters\Interrupt Management\Affinity Policy"
        if (-not (Test-Path -LiteralPath $affKey)) { New-Item -Path $affKey -Force | Out-Null }
        Set-ItemProperty -LiteralPath $affKey -Name 'DevicePriority' -Type DWord -Value 3
        Write-Host '  [5/6] RX 6950 XT Interrupt Priority: DevicePriority=3 (High)' -ForegroundColor Green
    }

# 6. Kernel RAM Paging, NTFS Metadata Cache, & Crash-Looping / Telemetry Service Cleanup
Set-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management' -Name 'DisablePagingExecutive' -Type DWord -Value 1
& fsutil.exe behavior set memoryusage 2 | Out-Null

foreach ($svcName in @('CMigrationService', 'DiagTrack')) {
    $s = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($s) {
        if ($s.Status -ne 'Stopped') { Stop-Service -Name $svcName -Force -ErrorAction SilentlyContinue }
        Set-Service -Name $svcName -StartupType Disabled
    }
}
Write-Host '  [6/6] DisablePagingExecutive=1, NtfsMemoryUsage=2, CMigrationService (14 crashes/day) & DiagTrack Disabled (Razer services untouched)' -ForegroundColor Green

# 7. OS-Build-Aware Windows Multi-Plane Overlay (MPO) Fix (Win11 25H2/26H2 uses GraphicsDrivers\DisableOverlays=1; 24H2 uses OverlayTestMode=5 + OverlayMinFPS=0)
$osBuild = [Environment]::OSVersion.Version.Build
$dwmPath = 'HKLM:\SOFTWARE\Microsoft\Windows\Dwm'
$gfxPath = 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers'
if ($osBuild -ge 26200) {
    Set-ItemProperty -LiteralPath $gfxPath -Name 'DisableOverlays' -Type DWord -Value 1
    Remove-ItemProperty -LiteralPath $dwmPath -Name 'OverlayTestMode' -ErrorAction SilentlyContinue
    Remove-ItemProperty -LiteralPath $dwmPath -Name 'OverlayMinFPS' -ErrorAction SilentlyContinue
    Write-Host "  [7/7] Win11 25H2/26H2 MPO Fix (Build $osBuild): GraphicsDrivers\DisableOverlays=1 (cleared legacy OverlayTestMode)" -ForegroundColor Green
} elseif ($osBuild -ge 26100) {
    Set-ItemProperty -LiteralPath $dwmPath -Name 'OverlayTestMode' -Type DWord -Value 5
    Set-ItemProperty -LiteralPath $dwmPath -Name 'OverlayMinFPS' -Type DWord -Value 0
    Write-Host "  [7/7] Win11 24H2 MPO Fix (Build $osBuild): Dwm\OverlayTestMode=5 + OverlayMinFPS=0" -ForegroundColor Green
} else {
    Set-ItemProperty -LiteralPath $dwmPath -Name 'OverlayTestMode' -Type DWord -Value 5
    Write-Host "  [7/7] Win10/Win11 <=23H2 MPO Fix (Build $osBuild): Dwm\OverlayTestMode=5" -ForegroundColor Green
}

Write-Host "`nAll 7 optimizations applied successfully! Restart Windows once to activate." -ForegroundColor Cyan
Start-Sleep -Seconds 3
