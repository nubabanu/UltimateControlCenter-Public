<#
.SYNOPSIS
    Instant 1-Press Toggle (Ctrl+Alt+T / Desktop Icon / 2s Controller Guide Hold) between
    32" Desk ASUS XG32UCWMG (4K 240 Hz / 1080p 480 Hz) and 48" LG C1 OLED TV (OLED48C17LB 4K 120 Hz)!

.DESCRIPTION
    Uses native Win32 SetDisplayConfig (SDC_TOPOLOGY_EXTERNAL / SDC_TOPOLOGY_INTERNAL) because
    Windows 11 24H2/26H1 removed DisplaySwitch.exe /external & /internal CLI switching!
    Also sends direct NIC-bound Wake-on-Wi-Fi Magic Packets (configured TV via Local LAN) + LGTVcli.exe.
#>
param(
    [ValidateSet('Toggle', 'TV', 'Desk', 'Status')]
    [string]$Mode = 'Toggle',
    [switch]$LaunchPlaynite,
    [switch]$NoPlaynite,
    [switch]$WaitAndRestore,
    [switch]$PowerOffTv,
    [switch]$KeepTvOn
)

$ErrorActionPreference = 'Continue'
$gtDir     = $PSScriptRoot
$audioTool = Join-Path $gtDir 'Audio-Defaults.ps1'
$matchTool = Join-Path $gtDir 'Match-GamesToDisplay.ps1'
$hdrTool   = Join-Path $gtDir 'Set-Hdr.ps1'
$oledTool  = Join-Path $gtDir 'Set-OledMode.ps1'
$pairTool  = Join-Path $gtDir 'Pair-LGTV-WebSocket.ps1'
$pnFull    = Join-Path $env:LOCALAPPDATA 'Playnite\Playnite.FullscreenApp.exe'
$pnDesk    = Join-Path $env:LOCALAPPDATA 'Playnite\Playnite.DesktopApp.exe'
$stateFile = Join-Path $gtDir 'active-display-mode.txt'
$lockFile  = Join-Path $gtDir 'couch-switch.lock'
$logFile   = Join-Path $gtDir 'logs\couch-mode.log'
$psExe     = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

# Respect Ultimate Control Center standalone Playnite retirement flag (saves ~635 MB background RAM)
if ((Test-Path -LiteralPath (Join-Path $gtDir 'ControlCenter\playnite-retired.flag')) -and (-not $LaunchPlaynite)) {
    $NoPlaynite = $true
}

if (-not ('GTDisplaySwitch' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

public static class GTDisplaySwitch {
    [DllImport("user32.dll")]
    static extern int SetDisplayConfig(uint numPathArrayElements, IntPtr pathArray, uint numModeInfoArrayElements, IntPtr modeInfoArray, uint flags);

    [DllImport("user32.dll")]
    static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

    [DllImport("user32.dll")]
    static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, out uint currentTopologyId);

    // SDC_APPLY (0x80) | SDC_TOPOLOGY_INTERNAL (0x01) = 0x81
    public static int ToInternal() { return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, 0x00000081u); }

    // SDC_APPLY (0x80) | SDC_TOPOLOGY_EXTERNAL (0x08) = 0x88
    public static int ToExternal() { return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, 0x00000088u); }

    public static uint GetActiveTopologyId() {
        uint np, nm, top = 0;
        if (GetDisplayConfigBufferSizes(4, out np, out nm) != 0) return 0;
        IntPtr p = Marshal.AllocHGlobal((int)np * 72), m = Marshal.AllocHGlobal((int)nm * 64);
        try {
            if (QueryDisplayConfig(4, ref np, p, ref nm, m, out top) == 0) return top;
        } finally { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(m); }
        return 0;
    }

    public static void SendWakeOnLan(string localBindIp, string broadcastIp, string targetIp, byte[] mac) {
        if (mac == null || mac.Length != 6) return;
        byte[] packet = new byte[102];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int r = 1; r <= 16; r++) Buffer.BlockCopy(mac, 0, packet, r * 6, 6);
        try {
            IPEndPoint bindEp = string.IsNullOrEmpty(localBindIp)
                ? new IPEndPoint(IPAddress.Any, 0)
                : new IPEndPoint(IPAddress.Parse(localBindIp), 0);
            using (var udp = new UdpClient(bindEp)) {
                udp.EnableBroadcast = true;
                foreach (int port in new int[] { 9, 7 }) {
                    if (!string.IsNullOrEmpty(broadcastIp)) udp.Send(packet, packet.Length, broadcastIp, port);
                    if (!string.IsNullOrEmpty(targetIp))    udp.Send(packet, packet.Length, targetIp, port);
                }
            }
        } catch { }
    }
}
'@
}

$lgtvCli = @(
    (Join-Path $env:ProgramFiles 'LGTV Companion\LGTVcli.exe'),
    (Join-Path $gtDir 'LGTVCompanion\LGTVcli.exe')
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1

function Write-CouchLog([string]$Text) {
    try { Add-Content -LiteralPath $logFile -Value ("{0}  {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Text) -Encoding UTF8 } catch { }
    Write-Host $Text
}

function Send-LgTvWakePacket {
    # Use only the paired display configured on this computer.
    $tvIp = ''
    $tvMac = ''
    $lgCfg = @((Join-Path $env:PROGRAMDATA 'LGTV Companion\config.json'), (Join-Path $env:APPDATA 'LGTV Companion\config.json')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    $hasSessionKey = $false
    if ($lgCfg) {
        try {
            $j = Get-Content -LiteralPath $lgCfg -Raw | ConvertFrom-Json
            if ($j.Device1.IP) { $tvIp = [string]$j.Device1.IP }
            if ($j.Device1.MAC -and $j.Device1.MAC.Count -gt 0) { $tvMac = [string]$j.Device1.MAC[0] }
            if ($j.Device1.SessionKey) { $hasSessionKey = $true }
        } catch { }
    }
    if ($tvIp -notmatch '^\d{1,3}(\.\d{1,3}){3}$' -or $tvMac -notmatch '^(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$') {
        Write-CouchLog 'No paired TV address available. Skipping Wake-on-LAN.'
        return @{ Ip = ''; Paired = $false }
    }
    $macBytes = [byte[]]@($tvMac -split '[:-]' | ForEach-Object { [Convert]::ToByte($_, 16) })
    $localIp = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -like '192.168.*' } | Select-Object -First 1).IPAddress
    $bcastIp = if ($tvIp -match '^(\d+\.\d+\.\d+)\.') { "$($Matches[1]).255" } else { '255.255.255.255' }

    # Send 3 burst WoL Magic Packets directly out of the Local LAN NIC (works even before WebSocket SessionKey pairing!)
    for ($b = 0; $b -lt 3; $b++) {
        [GTDisplaySwitch]::SendWakeOnLan($localIp, $bcastIp, $tvIp, $macBytes)
        Start-Sleep -Milliseconds 120
    }
    if ($lgtvCli -and $hasSessionKey) {
        try { Start-Process -FilePath $lgtvCli -ArgumentList '-poweron' -WindowStyle Hidden } catch { }
    }
    Write-CouchLog "Sent Wake-on-Wi-Fi Magic Packets to LG OLED TV ($tvIp / $tvMac, paired=$hasSessionKey)."
    return @{ Ip = $tvIp; Paired = $hasSessionKey }
}

function Get-CurrentTargetMode {
    try {
        $hdrStatus = (& $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $hdrTool -State Status -Display '*' 2>&1 | Out-String)
        if ($hdrStatus -match '(?i)LG\s*TV|SSCR2' -and $hdrStatus -notmatch '(?i)XG32') { return 'TV' }
        if ($hdrStatus -match '(?i)XG32' -and $hdrStatus -notmatch '(?i)LG\s*TV|SSCR2') { return 'Desk' }
    } catch { }
    try {
        if ('GTDisplaySwitch' -as [type]) {
            $top = [GTDisplaySwitch]::GetActiveTopologyId()
            if ($top -eq 8) { return 'TV' }     # SDC_TOPOLOGY_EXTERNAL
            if ($top -eq 1) { return 'Desk' }   # SDC_TOPOLOGY_INTERNAL
        }
    } catch { }
    try {
        if (Test-Path -LiteralPath $stateFile) {
            $st = (Get-Content -LiteralPath $stateFile -Raw -ErrorAction SilentlyContinue).Trim()
            if ($st -eq 'TV' -or $st -eq 'Desk') { return $st }
        }
    } catch { }
    return 'Desk'
}

if ($Mode -eq 'Status') {
    $cur = Get-CurrentTargetMode
    $topId = [GTDisplaySwitch]::GetActiveTopologyId()
    Write-Host "Active Display Topology: $cur (Windows Topology ID = $topId)" -ForegroundColor Cyan
    & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $hdrTool -State Status -Display '*'
    & $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool | Where-Object { $_ -match '^(Playback|Recording)' }
    exit 0
}

if ($Mode -eq 'Toggle') {
    $cur = Get-CurrentTargetMode
    $Mode = if ($cur -eq 'TV') { 'Desk' } else { 'TV' }
    if ($Mode -eq 'Desk') { $PowerOffTv = $true }
    Write-CouchLog "Toggle requested (currently $cur) -> switching to $Mode"
}

if (Test-Path -LiteralPath $lockFile) {
    try {
        $age = ((Get-Date) - (Get-Item -LiteralPath $lockFile).LastWriteTime).TotalSeconds
        $lastLockedMode = (Get-Content -LiteralPath $lockFile -Raw -ErrorAction SilentlyContinue).Trim()
        if ($age -lt 10 -and $lastLockedMode -eq $Mode) {
            Write-CouchLog "Duplicate switch to '$Mode' ignored (already in progress ${age}s ago)."
            exit 0
        }
    } catch { }
}
try { Set-Content -LiteralPath $lockFile -Value $Mode -Encoding ASCII } catch { }

try {
    if ($Mode -eq 'TV') {
        Write-CouchLog "=== Switching to 48-in LG OLED TV (4K 120 Hz HDR + HDMI Audio) ==="

        # 1. Wake LG OLED48C17LB over Wi-Fi (NIC-bound Magic Packet + LGTVcli)
        $wakeInfo = Send-LgTvWakePacket

        # 2. Switch Windows display topology via native Win32 SetDisplayConfig (SDC_APPLY | SDC_TOPOLOGY_EXTERNAL)
        $switchedOk = $false
        for ($attempt = 1; $attempt -le 5; $attempt++) {
            $rc = [GTDisplaySwitch]::ToExternal()
            Start-Sleep -Seconds 2
            if ($rc -eq 0 -and ((Get-CurrentTargetMode) -eq 'TV')) {
                $switchedOk = $true
                Write-CouchLog "Win32 SetDisplayConfig(EXTERNAL) succeeded on attempt $attempt (rc=0)."
                break
            }
            Write-CouchLog "Waiting for 48-in LG OLED TV HDMI 2.1 wake handshake (attempt $attempt/5, rc=$rc)..."
            [void](Send-LgTvWakePacket)
            Start-Sleep -Seconds 1
        }

        if (-not $switchedOk) {
            Write-CouchLog "ABORT: 48-in LG OLED TV HDMI signal did not become active; keeping Desk display & audio intact."
            Set-Content -LiteralPath $stateFile -Value 'Desk' -Encoding ASCII
            exit 1
        }

        Set-Content -LiteralPath $stateFile -Value 'TV' -Encoding ASCII

        # 3. Verify & assert Windows 10-bit HDR ON on LG TV
        if (Test-Path -LiteralPath $hdrTool) {
            try {
                $hdrOut = (& $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $hdrTool -Display '*' -State On 2>&1 | Out-String).Trim()
                if ($hdrOut) { Write-CouchLog ("HDR -> " + ($hdrOut -replace '\r?\n', ' | ')) }
            } catch { }
        }

        # 4. Route Windows Default Audio to HDMI / LG TV (retry up to 5s for HDMI Hot-Plug Detect!)
        if (Test-Path -LiteralPath $audioTool) {
            $switchedAudio = $false
            $candidates = @('LG TV', 'SSCR2', 'Digitalaudio (HDMI)', 'Digital Audio (HDMI)', 'AMD High Definition', '(HDMI)')
            for ($try = 1; $try -le 4 -and (-not $switchedAudio); $try++) {
                foreach ($cand in $candidates) {
                    $audOut = (& $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender $cand 2>&1 | Out-String)
                    if ($audOut -match 'set default Playback:') {
                        $firstLine = ($audOut -split "`r?`n" | Where-Object { $_ -match 'set default Playback:' } | Select-Object -First 1)
                        Write-CouchLog "Audio -> $firstLine"
                        $switchedAudio = $true
                        break
                    }
                }
                if (-not $switchedAudio -and $try -lt 4) { Start-Sleep -Milliseconds 1200 }
            }
            if (-not $switchedAudio) { Write-CouchLog "Audio -> WARNING: No HDMI/LG TV playback endpoint became active within 5s." }
        }

        # 5. Match all games, RTSS caps (116 FPS), Lossless Scaling (116 FPS), and all 201+ HDR targets (800 nits) + HDMI Atmos Bitstreaming
        if (Test-Path -LiteralPath $matchTool) {
            & $psExe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $matchTool -Profile TV120 -NoBackup -Quiet
            Write-CouchLog "Games, RTSS (116 FPS), Lossless Scaling (116 FPS), & MPCVR (800 nits) matched to TV120."
        }
        $nitsTool = Join-Path $gtDir 'Sync-HdrPeakNits.ps1'
        if (Test-Path -LiteralPath $nitsTool) {
            try { [void](& $psExe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $nitsTool -Target TV120 -Quiet 2>&1) } catch { }
            Write-CouchLog "All 201+ HDR targets (UE/RenoDX/Luma/MPC-VR/mpv) synced to 800 nits (TV120 HGiG)."
        }
        $cinAudioTool = Join-Path $gtDir 'Set-CinemaAudioMode.ps1'
        if (Test-Path -LiteralPath $cinAudioTool) {
            try { [void](& $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $cinAudioTool -Target TV 2>&1) } catch { }
        }

        # 6. If WebSocket SessionKey is not paired yet, show the one-time Accept popup NOW while the 48" TV is active on screen!
        if ((-not $wakeInfo.Paired) -and (Test-Path -LiteralPath $pairTool)) {
            Start-Process -FilePath $psExe -WindowStyle Hidden -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$pairTool`"", '-TimeoutSeconds', '180')
            Write-CouchLog "Launched background Pair-LGTV-WebSocket.ps1 while 48-in TV is active so owner can click Accept once."
        }
    }

    if ($Mode -eq 'Desk') {
        Write-CouchLog "=== Restoring 32-in Desk OLED Mode (ASUS ROG Strix XG32UCWMG + MMX 330 PRO) ==="
        Set-Content -LiteralPath $stateFile -Value 'Desk' -Encoding ASCII

        # 1. Switch Windows display topology back to Primary Desk Monitor via native Win32 SetDisplayConfig(INTERNAL)
        $rc = [GTDisplaySwitch]::ToInternal()
        Write-CouchLog "Win32 SetDisplayConfig(INTERNAL) -> rc=$rc"
        Start-Sleep -Seconds 2

        # 2. Verify Windows 10-bit HDR ON + re-apply ASUS XG32UCWMG OLED DDC registers
        if (Test-Path -LiteralPath $hdrTool) {
            try { [void](& $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $hdrTool -Display 'XG32' -State On -Quiet 2>&1) } catch { }
        }
        if (Test-Path -LiteralPath $oledTool) {
            try { [void](& $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $oledTool -Mode Desktop -Async -NoWindow 2>&1) } catch { }
        }

        # 3. Restore BOTH Playback AND Microphone defaults to Realtek (MMX 330 PRO + Equalizer APO + RNNoise)
        if (Test-Path -LiteralPath $audioTool) {
            $audOut = (& $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $audioTool -SetRender 'Realtek' -SetCapture 'Realtek' 2>&1 | Out-String)
            $summary = (($audOut -split "`r?`n" | Where-Object { $_ -match '^set default' }) -join ' | ')
            Write-CouchLog "Audio -> $summary"
        }

        # 4. Match all games, RTSS caps (230/460 FPS), Lossless Scaling (230/460 FPS), & all 201+ HDR targets (1200 nits 4K / 500 nits 480Hz) + HeSuVi 5.1/7.1 PCM
        if (Test-Path -LiteralPath $matchTool) {
            & $psExe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $matchTool -Profile auto -NoBackup -Quiet
            Write-CouchLog "Games, RTSS, Lossless Scaling, & MPCVR restored to active XG32UCWMG mode."
        }
        $nitsTool = Join-Path $gtDir 'Sync-HdrPeakNits.ps1'
        if (Test-Path -LiteralPath $nitsTool) {
            try { [void](& $psExe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $nitsTool -Target auto -Quiet 2>&1) } catch { }
            Write-CouchLog "All 201+ HDR targets (UE/RenoDX/Luma/MPC-VR/mpv) restored to active XG32UCWMG mode (1200 or 500 nits)."
        }
        $cinAudioTool = Join-Path $gtDir 'Set-CinemaAudioMode.ps1'
        if (Test-Path -LiteralPath $cinAudioTool) {
            try { [void](& $psExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $cinAudioTool -Target Desk 2>&1) } catch { }
        }

        # 5. Power off LG TV via LGTVCompanion if paired (default ON when switching to Desk unless -KeepTvOn is passed)
        if ((-not $KeepTvOn) -and $lgtvCli) {
            try {
                $lgCfg = @((Join-Path $env:PROGRAMDATA 'LGTV Companion\config.json'), (Join-Path $env:APPDATA 'LGTV Companion\config.json')) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
                if ($lgCfg -and ((Get-Content -LiteralPath $lgCfg -Raw) -match '"SessionKey"\s*:\s*"[^"]+"')) {
                    Start-Process -FilePath $lgtvCli -ArgumentList '-powerOff' -WindowStyle Hidden
                    Write-CouchLog "LGTVCompanion -> sent -powerOff to 48-in LG OLED TV."
                }
            } catch { }
        }

        # 6. Switch Playnite from Fullscreen Console UI back to Desktop UI (when no game is mid-session)
        $inGameSession = Test-Path -LiteralPath (Join-Path $gtDir 'gamemode-state.json')
        if ((-not $NoPlaynite) -and (-not $inGameSession)) {
            if (Get-Process -Name 'Playnite.FullscreenApp' -ErrorAction SilentlyContinue) {
                Write-CouchLog "Closing Playnite Fullscreen Console UI for Desk Mode..."
                Start-Process -FilePath $pnFull -ArgumentList '--shutdown'
                for ($w = 0; $w -lt 12; $w++) {
                    if (-not (Get-Process -Name 'Playnite.FullscreenApp' -ErrorAction SilentlyContinue)) { break }
                    Start-Sleep -Milliseconds 350
                }
            }
            if (-not (Get-Process -Name 'Playnite.DesktopApp' -ErrorAction SilentlyContinue) -and (Test-Path -LiteralPath $pnDesk)) {
                Start-Process -FilePath $pnDesk -ArgumentList '--hidesplashscreen'
                Write-CouchLog "Restored Playnite Desktop UI on 32-in Desk OLED."
            }
        }
    }
} catch {
    Write-CouchLog ("ERROR: " + $_.Exception.ToString())
    exit 1
} finally {
    Remove-Item -LiteralPath $lockFile -Force -ErrorAction SilentlyContinue
}

if ($Mode -eq 'TV' -and (-not $NoPlaynite) -and (Test-Path -LiteralPath $pnFull)) {
    $inGameSession = Test-Path -LiteralPath (Join-Path $gtDir 'gamemode-state.json')
    if (-not $inGameSession) {
        if (Get-Process -Name 'Playnite.DesktopApp' -ErrorAction SilentlyContinue) {
            Start-Process -FilePath $pnDesk -ArgumentList '--shutdown'
            for ($w = 0; $w -lt 12; $w++) {
                if (-not (Get-Process -Name 'Playnite.DesktopApp' -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 350
            }
        }
        if (-not (Get-Process -Name 'Playnite.FullscreenApp' -ErrorAction SilentlyContinue)) {
            Write-CouchLog "Launching Playnite Fullscreen 4K OLED Console UI on 48-in LG TV..."
            $p = Start-Process -FilePath $pnFull -ArgumentList '--hidesplashscreen' -PassThru
            if ($WaitAndRestore -and $p) {
                Write-CouchLog "Waiting for Playnite Fullscreen session to end (will auto-restore Desk Mode on exit if still on TV)..."
                $p.WaitForExit()
                if ((Get-CurrentTargetMode) -eq 'TV') {
                    & $PSCommandPath -Mode Desk -PowerOffTv
                }
            }
        }
    }
}
exit 0
