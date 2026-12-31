<#
.SYNOPSIS
    Pairs directly with LG webOS TV (${tvAddress}:3001 / 3000) over WebSocket without requiring admin service restart,
    saves the returned 32-char SessionKey into ProgramData\LGTV Companion\config.json, and enables Wake-on-Wi-Fi (-wol true)!
#>
param([int]$TimeoutSeconds = 180)
$ErrorActionPreference = 'Continue'
$cfgPath = Join-Path $env:ProgramData 'LGTV Companion\config.json'
$tvAddress = (Get-Content -LiteralPath $cfgPath -Raw -ErrorAction Stop | ConvertFrom-Json).Device1.IP
if ($tvAddress -notmatch '^\d{1,3}(\.\d{1,3}){3}$') { throw 'Set the TV address in LGTV Companion before pairing.' }
$logPath = (Join-Path $PSScriptRoot 'logs\lgtv-pair.log')

function Write-PairLog([string]$m) {
    $line = "{0}  {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m
    try { Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8 } catch { }
    Write-Host $line
}

[Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }

$regPayload = '{"type":"register","id":"register_0","payload":{"forcePairing":false,"pairingType":"PROMPT","manifest":{"manifestVersion":1,"permissions":["LAUNCH","LAUNCH_WEBAPP","APP_TO_APP","CLOSE","TEST_OPEN","TEST_PROTECTED","CONTROL_AUDIO","CONTROL_DISPLAY","CONTROL_INPUT_JOYSTICK","CONTROL_INPUT_MEDIA_RECORDING","CONTROL_INPUT_MEDIA_PLAYBACK","CONTROL_INPUT_TV","CONTROL_POWER","CONTROL_TV_SCREEN","READ_APP_STATUS","READ_CURRENT_CHANNEL","READ_INPUT_DEVICE_LIST","READ_NETWORK_STATE","READ_RUNNING_APPS","READ_TV_CHANNEL_LIST","WRITE_NOTIFICATION_TOAST","READ_POWER_STATE","READ_COUNTRY_INFO","READ_SETTINGS","CONTROL_INPUT_TEXT","CONTROL_MOUSE_AND_KEYBOARD","WRITE_SETTINGS","WRITE_NOTIFICATION_ALERT","READ_INSTALLED_APPS","READ_RUNNING_APPS","READ_UPDATE_INFO"]}}}'

$ws = New-Object System.Net.WebSockets.ClientWebSocket
$cts = New-Object System.Threading.CancellationTokenSource([TimeSpan]::FromSeconds($TimeoutSeconds))

$connected = $false
foreach ($uri in @("wss://${tvAddress}:3001/", "ws://${tvAddress}:3000/")) {
    try {
        $ws.Dispose()
        $ws = New-Object System.Net.WebSockets.ClientWebSocket
        $ws.ConnectAsync([Uri]$uri, $cts.Token).GetAwaiter().GetResult()
        if ($ws.State -eq [System.Net.WebSockets.WebSocketState]::Open) {
            Write-PairLog "Connected to LG OLED48C17LB at $uri"
            $connected = $true
            break
        }
    } catch {
        Write-PairLog "Connect $uri failed: $($_.Exception.Message)"
    }
}

if (-not $connected) {
    Write-PairLog "ERROR: Could not open WebSocket to ${tvAddress} (is TV turned on?)."
    exit 1
}

$bytes = [Text.Encoding]::UTF8.GetBytes($regPayload)
$seg = New-Object 'System.ArraySegment[byte]' -ArgumentList @(,$bytes)
$ws.SendAsync($seg, [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $cts.Token).GetAwaiter().GetResult()
Write-PairLog "Sent pairing prompt to 48-in LG OLED TV screen -> waiting up to ${TimeoutSeconds}s for Accept click..."

$buf = New-Object byte[] 16384
while ($ws.State -eq [System.Net.WebSockets.WebSocketState]::Open -and (-not $cts.IsCancellationRequested)) {
    try {
        $rseg = New-Object 'System.ArraySegment[byte]' -ArgumentList @(,$buf)
        $res = $ws.ReceiveAsync($rseg, $cts.Token).GetAwaiter().GetResult()
        if ($res.Count -le 0) { break }
        $msg = [Text.Encoding]::UTF8.GetString($buf, 0, $res.Count)
        Write-PairLog "TV reply: $msg"
        if ($msg -match '"client-key"\s*:\s*"([^"]+)"') {
            $key = $Matches[1]
            $raw = [IO.File]::ReadAllText($cfgPath)
            $raw = $raw -replace '"SessionKey"\s*:\s*"[^"]*"', "`"SessionKey`": `"$key`""
            [IO.File]::WriteAllText($cfgPath, $raw, (New-Object System.Text.UTF8Encoding($false)))
            Write-PairLog "SUCCESS! Saved SessionKey into $cfgPath!"
            try { $ws.CloseAsync([System.Net.WebSockets.WebSocketCloseStatus]::NormalClosure, 'done', [System.Threading.CancellationToken]::None).GetAwaiter().GetResult() } catch { }
            $lgCliExe = Join-Path $env:ProgramFiles 'LGTV Companion\LGTVcli.exe'
            if (Test-Path $lgCliExe) {
                $wolOut = (& $lgCliExe -wol true 2>&1 | Out-String).Trim()
                Write-PairLog "Enabled TV Wake-on-Wi-Fi (-wol true): $wolOut"
            }
            exit 0
        }
    } catch {
        Write-PairLog "Receive ended: $($_.Exception.Message)"
        break
    }
}
exit 2
