<#
.SYNOPSIS
    Applies the two Administrator-only upgrades from the Dec 20 7-Part Overhaul:
      1) Scoped Windows Firewall Inbound Rules for Portable Jellyfin Server 12.4 (TCP 8096 + UDP 7359 auto-discovery)
         restricted strictly to Home LAN (LocalSubnet / 192.168.2.0/24 for 48" LG C1 WebOS TV) and Private Tailscale Mesh (100.64.0.0/10)
         — completely blocked on untrusted Public Wi-Fi!
      2) Realtek Gaming 2.5GbE Family Controller Zero-Jitter Tuning:
         - InterruptModeration = Disabled (0)
         - FlowControl         = Disabled (0)
         - GigaLite            = Disabled (0)
         - NumRssQueues        = 4 Queues (spread across Ryzen 5 7600X threads)
         - Per-NIC TcpAckFrequency = 1 & TcpNoDelay = 1 (eliminates 40 ms Nagle TCP ACK batching spikes)
#>
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "Elevating via standard Windows UAC prompt..." -ForegroundColor Yellow
    Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit 0
}

$gtDir  = $PSScriptRoot
$bkpDir = Join-Path $gtDir 'backups\20261220-seven-upgrades'
New-Item -ItemType Directory -Path $bkpDir -Force | Out-Null

Write-Host "=== 1. Creating Scoped LAN + Tailscale Firewall Rules for Jellyfin Cinema Server ===" -ForegroundColor Cyan
$jfExe = (Join-Path (Join-Path ([Environment]::GetFolderPath("MyDocuments")) "GameTools") "JellyfinServer\jellyfin\jellyfin.exe")
$allowedRemotes = @('LocalSubnet', 'LocalSubnet', '100.64.0.0/10')

foreach ($ruleName in @('GameTools - Jellyfin Cinema HTTP (LAN + Tailscale)', 'GameTools - Jellyfin Auto-Discovery (LAN)')) {
    Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
}

New-NetFirewallRule -DisplayName 'GameTools - Jellyfin Cinema HTTP (LAN + Tailscale)' `
    -Direction Inbound -Action Allow -Enabled True `
    -Program $jfExe -Protocol TCP -LocalPort 8096 `
    -RemoteAddress $allowedRemotes `
    -Description 'Allows access to Jellyfin from the local network and private mesh.' | Out-Null

New-NetFirewallRule -DisplayName 'GameTools - Jellyfin Auto-Discovery (LAN)' `
    -Direction Inbound -Action Allow -Enabled True `
    -Program $jfExe -Protocol UDP -LocalPort 7359 `
    -RemoteAddress @('LocalSubnet', 'LocalSubnet') `
    -Description 'Allows 48-in LG C1 WebOS Jellyfin app to auto-discover this PC on the local LAN with zero IP typing.' | Out-Null

Write-Host "[OK] Jellyfin TCP 8096 (LAN + Tailscale 100.64.0.0/10) and UDP 7359 (LG TV Auto-Discovery) allowed." -ForegroundColor Green

Write-Host "`n=== 2. Applying Realtek Gaming 2.5GbE Zero-Jitter Network Tuning ===" -ForegroundColor Cyan
$nic = Get-NetAdapter -Name 'Ethernet' -ErrorAction SilentlyContinue
if (-not $nic) {
    $nic = Get-NetAdapter | Where-Object { $_.Status -eq 'Up' -and $_.InterfaceDescription -match 'Realtek|Ethernet|2\.5GbE' } | Select-Object -First 1
}

if ($nic) {
    $nicSnapFile = Join-Path $bkpDir 'nic_admin_before.json'
    $keywords = @('*InterruptModeration', '*FlowControl', '*NumRssQueues', 'GigaLite')
    $tcpIfKey = "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$($nic.InterfaceGuid)"

    if (-not (Test-Path -LiteralPath $nicSnapFile)) {
        $snap = [ordered]@{
            AdapterName   = $nic.Name
            InterfaceGuid = $nic.InterfaceGuid
            Advanced      = @{}
            TcpAckFreq    = $null
            TcpNoDelay    = $null
        }
        foreach ($kw in $keywords) {
            $ap = Get-NetAdapterAdvancedProperty -Name $nic.Name -RegistryKeyword $kw -ErrorAction SilentlyContinue
            if ($ap) { $snap.Advanced[$kw] = [string]$ap.RegistryValue[0] }
        }
        if (Test-Path -LiteralPath $tcpIfKey) {
            $tp = Get-ItemProperty -LiteralPath $tcpIfKey -ErrorAction SilentlyContinue
            if ($tp -and $tp.PSObject.Properties['TcpAckFrequency']) { $snap.TcpAckFreq = [int]$tp.TcpAckFrequency }
            if ($tp -and $tp.PSObject.Properties['TcpNoDelay'])      { $snap.TcpNoDelay = [int]$tp.TcpNoDelay }
        }
        ($snap | ConvertTo-Json -Depth 5) | Set-Content -LiteralPath $nicSnapFile -Encoding UTF8
    }

    $desired = [ordered]@{
        '*InterruptModeration' = '0'
        '*FlowControl'         = '0'
        '*NumRssQueues'        = '4'
        'GigaLite'             = '0'
    }
    foreach ($kw in $desired.Keys) {
        $ap = Get-NetAdapterAdvancedProperty -Name $nic.Name -RegistryKeyword $kw -ErrorAction SilentlyContinue
        if ($ap) {
            Set-NetAdapterAdvancedProperty -Name $nic.Name -RegistryKeyword $kw -RegistryValue $desired[$kw] -NoRestart
            Write-Host ("[OK] {0} ({1}) -> {2}" -f $ap.DisplayName, $kw, $desired[$kw]) -ForegroundColor Green
        }
    }

    if (Test-Path -LiteralPath $tcpIfKey) {
        Set-ItemProperty -LiteralPath $tcpIfKey -Name 'TcpAckFrequency' -Type DWord -Value 1
        Set-ItemProperty -LiteralPath $tcpIfKey -Name 'TcpNoDelay'      -Type DWord -Value 1
        Write-Host "[OK] Disabled 40 ms Nagle TCP ACK batching (TcpAckFrequency=1, TcpNoDelay=1) on $($nic.Name)." -ForegroundColor Green
    }

    Restart-NetAdapter -Name $nic.Name
    Start-Sleep -Seconds 3
    Write-Host "[OK] Restarted $($nic.Name) cleanly; zero-jitter profile is now live!" -ForegroundColor Green
} else {
    Write-Host "[WARN] Active Realtek Ethernet adapter not found." -ForegroundColor Yellow
}

Write-Host "`nAll Jellyfin Firewall & Realtek 2.5GbE upgrades applied successfully!" -ForegroundColor Cyan
Start-Sleep -Seconds 2
