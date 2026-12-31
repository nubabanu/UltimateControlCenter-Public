# Reverts all 6 changes made by Apply-LinuxParity-WindowsFixes-Admin.ps1 back to Windows/AMD defaults.
$ErrorActionPreference = 'Continue'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $proc = Start-Process -FilePath $psExe -Verb RunAs -Wait -PassThru -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit $proc.ExitCode
}

Get-ChildItem -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}' -ErrorAction SilentlyContinue | ForEach-Object {
    $p = Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue
    if ($p -and $p.DriverDesc -match '6950') {
        Set-ItemProperty -LiteralPath $_.PSPath -Name 'EnableUlps' -Type DWord -Value 1
        Set-ItemProperty -LiteralPath $_.PSPath -Name 'EnableCrossFireAutoLink' -Type DWord -Value 1
    }
}

Remove-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Kernel' -Name 'GlobalTimerResolutionRequests' -ErrorAction SilentlyContinue
Set-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\FTH' -Name 'Enabled' -Type DWord -Value 1 -ErrorAction SilentlyContinue

$pwKey = 'HKLM:\SOFTWARE\Microsoft\WindowsRuntime\ActivatableClassId\Windows.Gaming.GameBar.PresenceServer.Internal.PresenceWriter'
if (Test-Path -LiteralPath $pwKey) {
    Set-ItemProperty -LiteralPath $pwKey -Name 'ActivationType' -Type DWord -Value 1 -ErrorAction SilentlyContinue
}

Get-PnpDevice -Class 'Display' -PresentOnly -ErrorAction SilentlyContinue |
    Where-Object { $_.FriendlyName -match '6950' } |
    ForEach-Object {
        $affKey = "HKLM:\SYSTEM\CurrentControlSet\Enum\$($_.InstanceId)\Device Parameters\Interrupt Management\Affinity Policy"
        Remove-ItemProperty -LiteralPath $affKey -Name 'DevicePriority' -ErrorAction SilentlyContinue
    }

Set-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management' -Name 'DisablePagingExecutive' -Type DWord -Value 0 -ErrorAction SilentlyContinue
& fsutil.exe behavior set memoryusage 1 | Out-Null

Set-Service -Name 'CMigrationService' -StartupType Manual -ErrorAction SilentlyContinue
Set-Service -Name 'DiagTrack' -StartupType Automatic -ErrorAction SilentlyContinue

Write-Host 'Reverted all 6 Linux-parity Windows tweaks back to stock defaults. Restart Windows to take effect.' -ForegroundColor Yellow
Start-Sleep -Seconds 3
