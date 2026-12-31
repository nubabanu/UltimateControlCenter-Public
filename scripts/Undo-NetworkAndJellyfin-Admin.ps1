<#
.SYNOPSIS
    Reverts Jellyfin Windows Firewall rules and restores prior Realtek 2.5GbE NIC settings.
#>
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit 0
}

foreach ($ruleName in @('GameTools - Jellyfin Cinema HTTP (LAN + Tailscale)', 'GameTools - Jellyfin Auto-Discovery (LAN)')) {
    Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
    Write-Host "[OK] Removed firewall rule: $ruleName" -ForegroundColor Green
}

$snapFile = Join-Path $PSScriptRoot 'backups\20261220-seven-upgrades\nic_admin_before.json'
if (Test-Path -LiteralPath $snapFile) {
    $snap = Get-Content -LiteralPath $snapFile -Raw | ConvertFrom-Json
    $nicName = [string]$snap.AdapterName
    if (Get-NetAdapter -Name $nicName -ErrorAction SilentlyContinue) {
        foreach ($prop in $snap.Advanced.PSObject.Properties) {
            Set-NetAdapterAdvancedProperty -Name $nicName -RegistryKeyword $prop.Name -RegistryValue ([string]$prop.Value) -NoRestart -ErrorAction SilentlyContinue
            Write-Host "[OK] Restored NIC $($prop.Name) -> $($prop.Value)" -ForegroundColor Green
        }
        $tcpIfKey = "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$($snap.InterfaceGuid)"
        if (Test-Path -LiteralPath $tcpIfKey) {
            if ($null -eq $snap.TcpAckFreq) { Remove-ItemProperty -LiteralPath $tcpIfKey -Name 'TcpAckFrequency' -ErrorAction SilentlyContinue }
            else { Set-ItemProperty -LiteralPath $tcpIfKey -Name 'TcpAckFrequency' -Type DWord -Value ([int]$snap.TcpAckFreq) }
            if ($null -eq $snap.TcpNoDelay) { Remove-ItemProperty -LiteralPath $tcpIfKey -Name 'TcpNoDelay' -ErrorAction SilentlyContinue }
            else { Set-ItemProperty -LiteralPath $tcpIfKey -Name 'TcpNoDelay' -Type DWord -Value ([int]$snap.TcpNoDelay) }
        }
        Restart-NetAdapter -Name $nicName
        Write-Host "[OK] Restored Realtek 2.5GbE adapter defaults." -ForegroundColor Green
    }
}
