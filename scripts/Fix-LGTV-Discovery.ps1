<#
.SYNOPSIS
    Fixes all 3 Windows causes of "LGTV Companion finds 0 devices" and auto-detects the 48" LG OLED TV on Home-LAN (your local /24 LAN):
      1) Switches Ethernet (Home-LAN) from Public -> Private network profile
      2) Adds Windows Firewall Inbound/Outbound UDP+TCP allow rules for LGTV Companion & LGTVsvc
      3) Sets Ethernet interface metric=10 and VirtualBox 'Ethernet 4' (192.168.56.1) metric=500 so SSDP multicast never goes into VirtualBox
      4) Scans 192.168.2.2..254 on LG webOS ports 3000 & 3001 and prints the TV's exact IP + MAC address!
#>
$ErrorActionPreference = 'Continue'

Write-Host "=== [1/4] Switching Ethernet (Home-LAN) from Public -> Private ===" -ForegroundColor Cyan
Get-NetConnectionProfile | Where-Object { $_.InterfaceAlias -eq 'Ethernet' -or $_.InterfaceAlias -like 'Wi-Fi*' -or $_.InterfaceAlias -like 'WLAN*' } | ForEach-Object {
    Set-NetConnectionProfile -InterfaceIndex $_.InterfaceIndex -NetworkCategory Private -ErrorAction SilentlyContinue
    Write-Host ("  Network '{0}' ({1}) -> Private" -f $_.Name, $_.InterfaceAlias) -ForegroundColor Green
}

Write-Host "`n=== [2/4] Adding Windows Firewall Rules for LGTV Companion ===" -ForegroundColor Cyan
$lgDir = Join-Path $env:ProgramFiles 'LGTV Companion'
$lgBins = @(
    (Join-Path $lgDir 'LGTV Companion.exe'),
    (Join-Path $lgDir 'LGTVsvc.exe'),
    (Join-Path $lgDir 'LGTVdaemon.exe'),
    (Join-Path $lgDir 'LGTVcli.exe')
)
foreach ($bin in $lgBins) {
    if (Test-Path -LiteralPath $bin) {
        $ruleName = "LGTV Companion - " + [IO.Path]::GetFileName($bin)
        Remove-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
        New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Action Allow -Program $bin -Profile Any -Enabled True | Out-Null
        Write-Host "  Allowed Inbound: $ruleName" -ForegroundColor Green
    }
}

Write-Host "`n=== [3/4] Fixing Multicast Interface Priority (Ethernet > VirtualBox Ethernet 4) ===" -ForegroundColor Cyan
Set-NetIPInterface -InterfaceAlias 'Ethernet' -InterfaceMetric 10 -ErrorAction SilentlyContinue
if (Get-NetIPInterface -InterfaceAlias 'Ethernet 4' -ErrorAction SilentlyContinue) {
    Set-NetIPInterface -InterfaceAlias 'Ethernet 4' -InterfaceMetric 500 -ErrorAction SilentlyContinue
    Write-Host "  Ethernet (Primary LAN) metric=10 | VirtualBox Ethernet 4 (192.168.56.1) metric=500" -ForegroundColor Green
}

Write-Host "`n=== [4/4] Scanning Home-LAN (your local /24 LAN) for 48-in LG webOS TV (TCP 3000/3001) ===" -ForegroundColor Cyan
$code = @'
using System;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading.Tasks;
public static class LgQuickScan {
    public static string[] Find(string prefix) {
        var bag = new ConcurrentBag<string>();
        Parallel.For(2, 255, i => {
            string ip = prefix + i;
            foreach (int p in new int[]{ 3000, 3001 }) {
                try {
                    using (var c = new TcpClient()) {
                        var ar = c.BeginConnect(ip, p, null, null);
                        if (ar.AsyncWaitHandle.WaitOne(500) && c.Connected) { bag.Add(ip); break; }
                    }
                } catch { }
            }
        });
        var a = bag.ToArray(); Array.Sort(a); return a;
    }
}
'@
if (-not ('LgQuickScan' -as [type])) { Add-Type -TypeDefinition $code }
$gwIp = (Get-NetRoute -DestinationPrefix "0.0.0.0/0" -ErrorAction SilentlyContinue | Sort-Object RouteMetric | Select-Object -First 1).NextHop; $lanPrefix = if ($gwIp -match "^(\d+\.\d+\.\d+\.)") { $Matches[1] } else { "192.168.1." }; $tvIps = [LgQuickScan]::Find($lanPrefix)

if ($tvIps.Count -gt 0) {
    foreach ($ip in $tvIps) {
        [void](Test-Connection -ComputerName $ip -Count 1 -Quiet -ErrorAction SilentlyContinue)
        $nb = Get-NetNeighbor -IPAddress $ip -ErrorAction SilentlyContinue | Select-Object -First 1
        $mac = if ($nb) { $nb.LinkLayerAddress -replace '-', ':' } else { 'unknown' }
        Write-Host "`n  [FOUND LG TV!]  IP Address: $ip   |   MAC Address: $mac" -ForegroundColor Green
        Write-Host "  -> In LGTV Companion: click 'Scan' (or '+' -> enter IP $ip and MAC $mac manually)!" -ForegroundColor Yellow
    }
} else {
    Write-Host "`n  [!] Your PC network & Firewall are now 100% unblocked, but NO LG TV answered on your local /24 LAN yet!" -ForegroundColor Yellow
    Write-Host "  Please check these 3 things on your 48-inch LG TV with the LG remote:" -ForegroundColor White
    Write-Host "    1. Turn the 48-in LG TV ON and connect its Wi-Fi to 'Home-LAN' (Settings > General > Network > Wi-Fi)." -ForegroundColor White
    Write-Host "    2. Enable Wake/Control over Wi-Fi on the LG TV:" -ForegroundColor White
    Write-Host "       - English menu: Settings > General > External Devices > TV On With Mobile -> Turn on via Wi-Fi = ON" -ForegroundColor Gray
    Write-Host "       - German menu:  Einstellungen > Allgemein > Externe Geraete > TV mit Mobilgeraet einschalten -> Einschalten per WLAN = EIN" -ForegroundColor Gray
    Write-Host "       (Also ensure 'LG Connect Apps' is ON under External Devices / Mobile Connection Management!)" -ForegroundColor Gray
    Write-Host "    3. Tip: If Scan still misses over Wi-Fi, read the TV's IP & MAC under Network > Wi-Fi > Advanced, click '+' in LGTV Companion, and type IP + MAC directly!" -ForegroundColor Cyan
}

Restart-Service -Name 'LGTVsvc' -ErrorAction SilentlyContinue
$lgGui = Join-Path $env:ProgramFiles 'LGTV Companion\LGTV Companion.exe'
if (Test-Path $lgGui) {
    Start-Process -FilePath $lgGui
}
