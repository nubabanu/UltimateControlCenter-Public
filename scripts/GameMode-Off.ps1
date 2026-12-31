<#
.SYNOPSIS
    Game Mode OFF: starts the apps again that GameMode-On.ps1 closed, then clears the state file.

.DESCRIPTION
    Reads gamemode-state.json (same folder). Every recorded app is started again from the
    executable path that was recorded when it was closed (Store apps by their app id, with the
    recorded path as fallback). An app that is already running is left alone. Entries that do not
    belong to the known app list, or whose file is gone, are not started and are listed.
    Apps are started without admin rights and never ask for them.
    Afterwards the state file is emptied.

    Works in Windows PowerShell 5.1 and PowerShell 7. Needs no admin rights. Changes no settings.

.PARAMETER WhatIf
    Only shows what would be started. Starts nothing and leaves the state file as it is.
#>
[CmdletBinding()]
param(
    [switch]$WhatIf,
    [Parameter(DontShow = $true)][string]$StatePath
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$ToolDir = $PSScriptRoot
if (-not $StatePath) { $StatePath = Join-Path $ToolDir 'gamemode-state.json' }

# Only these apps may be started, and only from a path that fits (same list as in GameMode-On.ps1).
$Known = @{
    'Hydra'                      = @{ Names = @('Hydra.exe'); PathRegex = '\\Hydra\\Hydra\.exe$' }
    'Microsoft Copilot'          = @{ Names = @('copilotapp.exe'); PathRegex = '\\Microsoft\\Copilot\\'; Args = @('--no-startup-window') }
    'WhatsApp'                   = @{ Names = @('WhatsApp.Root.exe', 'WhatsApp.exe'); PathRegex = '\\WindowsApps\\5319275A\.WhatsAppDesktop_'; Aumids = @('5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App') }
    'Phone Link'                 = @{ Names = @('PhoneExperienceHost.exe', 'YourPhone.exe'); PathRegex = '\\WindowsApps\\Microsoft\.YourPhone_'; Aumids = @('Microsoft.YourPhone_8wekyb3d8bbwe!App') }
    'Microsoft Teams'            = @{ Names = @('ms-teams.exe', 'msteams.exe', 'Teams.exe'); PathRegex = '\\WindowsApps\\(MSTeams_|MicrosoftTeams_)|\\Microsoft\\Teams\\'; Aumids = @('MSTeams_8wekyb3d8bbwe!MSTeams', 'MicrosoftTeams_8wekyb3d8bbwe!MicrosoftTeams') }
    'Samsung Magician'           = @{ Names = @('SamsungMagician.exe'); PathRegex = '\\Samsung Magician\\' }
    'Cloudflare WARP (tray app)' = @{ Names = @('Cloudflare WARP.exe'); PathRegex = '\\Cloudflare WARP\\Cloudflare WARP\.exe$' }
    'Qobuz'                      = @{ Names = @('Qobuz.exe'); PathRegex = '\\Qobuz\\' }
    'BitTorrent Web'             = @{ Names = @('btweb.exe'); PathRegex = '\\BitTorrent Web\\'; Args = @('/MINIMIZED') }
    'OneDrive'                   = @{ Names = @('OneDrive.exe'); PathRegex = '\\Microsoft[ \\]OneDrive\\OneDrive\.exe$'; Args = @('/background') }
}

function Get-Field($obj, [string]$name) {
    if ($null -eq $obj) { return $null }
    $p = $obj.PSObject.Properties[$name]
    if ($p) { return $p.Value }
    return $null
}

$lines = @()         # summary lines: @(colour, text)
$started = 0

$entries = @()
$stateFound = Test-Path -LiteralPath $StatePath
if ($stateFound) {
    try {
        $state = Get-Content -LiteralPath $StatePath -Raw | ConvertFrom-Json
        $c = Get-Field $state 'closed'
        if ($c) { $entries = @($c) }
    } catch {
        $lines += , @('Yellow', '  state file    not readable; nothing started')
    }
}

$sessionId = (Get-Process -Id $PID).SessionId
$running = @(Get-CimInstance -ClassName Win32_Process | Where-Object { $_.SessionId -eq $sessionId })
# second safety net for -WhatIf: from here on, cmdlets that change things become no-ops
# (set only now, after the process list was read, so that loading the CIM module stays quiet)
if ($WhatIf) { $WhatIfPreference = $true }

foreach ($e in $entries) {
    $app = [string](Get-Field $e 'app')
    $restart = [string](Get-Field $e 'restart')
    $path = [string](Get-Field $e 'path')
    $aumid = [string](Get-Field $e 'aumid')

    if ($restart -eq 'OnDemand') { $lines += , @('DarkGray', ('  on demand     {0}  (Windows starts it by itself when it is opened)' -f $app)); continue }
    if ($restart -eq 'None')     { $lines += , @('DarkGray', ('  no restart    {0}  (starts by itself when needed)' -f $app)); continue }
    if (-not $Known.ContainsKey($app)) { $lines += , @('Yellow', ('  rejected      {0}  (not in the known app list)' -f $app)); continue }
    $def = $Known[$app]

    $isUp = @($running | Where-Object { ($def.Names -contains $_.Name) -and ((-not $_.ExecutablePath) -or ($_.ExecutablePath -match $def.PathRegex)) })
    if ($isUp.Count -gt 0) { $lines += , @('DarkGray', ('  already runs  {0}' -f $app)); continue }

    # Store app: start by app id (survives app updates); the recorded path is the fallback
    $useAumid = $false
    if (($restart -eq 'Aumid') -and $aumid -and $def.ContainsKey('Aumids') -and ($def.Aumids -contains $aumid)) { $useAumid = $true }

    $pathOk = $false
    if ($path) {
        $leaf = Split-Path -Leaf $path
        if (($def.Names -contains $leaf) -and ($path -match $def.PathRegex) -and (Test-Path -LiteralPath $path -PathType Leaf)) { $pathOk = $true }
    }

    if (-not $useAumid -and -not $pathOk) {
        $lines += , @('Yellow', ('  NOT started   {0}  (recorded path is missing or does not fit; start it by hand)' -f $app))
        continue
    }

    $startArgs = @()
    if ($def.ContainsKey('Args')) { $startArgs = $def.Args }

    if ($WhatIf) {
        if ($useAumid) { $lines += , @('White', ('  would start   {0}  (Store app {1})' -f $app, $aumid)) }
        else { $lines += , @('White', ('  would start   {0}  ({1} {2})' -f $app, $path, ($startArgs -join ' '))) }
        continue
    }

    try {
        if ($useAumid) {
            Start-Process -FilePath (Join-Path $env:SystemRoot 'explorer.exe') -ArgumentList ('shell:AppsFolder\' + $aumid)
        } else {
            $oldLayer = $env:__COMPAT_LAYER
            $env:__COMPAT_LAYER = 'RunAsInvoker'      # never trigger an admin prompt
            try {
                if ($startArgs.Count -gt 0) {
                    Start-Process -FilePath $path -ArgumentList $startArgs -WorkingDirectory (Split-Path -Parent $path) -WindowStyle Minimized
                } else {
                    Start-Process -FilePath $path -WorkingDirectory (Split-Path -Parent $path) -WindowStyle Minimized
                }
            } finally {
                $env:__COMPAT_LAYER = $oldLayer
            }
        }
        $started++
        $lines += , @('White', ('  started       {0}' -f $app))
    } catch {
        $lines += , @('Yellow', ('  NOT started   {0}  ({1})' -f $app, $_.Exception.Message))
    }
}

# let Windows Update download again (system task made once with admin rights)
$updateNote = 'would resume Windows Update downloads'
if (-not $WhatIf) {
    $updateNote = 'resume task not available; Windows Update left as it is'
    try {
        $t = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\schtasks.exe') -ArgumentList '/Run', '/TN', 'GameTools-UpdatesResume' -WindowStyle Hidden -Wait -PassThru
        if ($t.ExitCode -eq 0) { $updateNote = 'Windows Update downloads resumed' }
    } catch { }
}

# empty the state file (only after a real run)
if (-not $WhatIf -and $stateFound) {
    $empty = [pscustomobject][ordered]@{ schema = 1; updated = (Get-Date).ToString('s'); closed = @() }
    $json = $empty | ConvertTo-Json -Depth 4
    [System.IO.File]::WriteAllText($StatePath, $json, (New-Object System.Text.UTF8Encoding($false)))
}

$title = 'Game Mode OFF'
if ($WhatIf) { $title = 'Game Mode OFF  (WhatIf: nothing is started, state file is kept)' }
Write-Host ''
Write-Host $title -ForegroundColor Cyan
if (-not $stateFound) {
    Write-Host '  nothing to restore (no state file; GameMode-On.ps1 has not closed anything)'
} elseif ($entries.Count -eq 0 -and $lines.Count -eq 0) {
    Write-Host '  nothing to restore (state file is empty)'
}
foreach ($l in $lines) { Write-Host $l[1] -ForegroundColor $l[0] }
Write-Host ('  updates       {0}' -f $updateNote)
if (-not $WhatIf -and $stateFound) { Write-Host ('  state file    emptied ({0} app(s) started)' -f $started) -ForegroundColor DarkGray }
# Windows key back (the blocker was started by GameMode-On.ps1; owner's choice 30 Nov 2026)
$WinKeyTool = Join-Path $PSScriptRoot 'Block-WinKey.ps1'
if ((Test-Path -LiteralPath $WinKeyTool) -and -not $WhatIf) {
    try { & $WinKeyTool -Stop; Write-Host '  Windows key   working again' -ForegroundColor DarkGray } catch { }
}
Write-Host ''
# Ryzen 5 7600X CPU Affinity Shield off (restore launcher/CEF helpers to all 12 threads [0xFFF])
$AffinityTool = Join-Path $PSScriptRoot 'Set-CpuAffinityShield.ps1'
if (Test-Path -LiteralPath $AffinityTool) {
    try {
        if ($WhatIf) { & $AffinityTool -Mode Off -WhatIf }
        else { & $AffinityTool -Mode Off }
    } catch { }
}
Write-Host ''



# ASUS XG32UCWMG Hardware OLED Desktop Mode (UniformBrightness=1 anti-ABL, OuterDimming=0, LED=1)
$OledTool = Join-Path $PSScriptRoot 'Set-OledMode.ps1'
if (Test-Path -LiteralPath $OledTool) {
    try {
        if ($WhatIf) { & $OledTool -Mode Desktop -WhatIf }
        else { & $OledTool -Mode Desktop -Async }
    } catch { }
}
# Post-Session Rolling Save-Game Time Machine Snapshot -> D:\SaveBackups\Ludusavi
$SaveTool = Join-Path $PSScriptRoot 'Backup-GameSaves.ps1'
if (Test-Path -LiteralPath $SaveTool) {
    try {
        if ($WhatIf) { & $SaveTool -WhatIf }
        else { & $SaveTool -Async }
    } catch { }
}

# Restore Desktop Dynamic Lighting brightness & color
$LightTool = Join-Path $PSScriptRoot 'Set-DynamicLighting.ps1'
if (Test-Path -LiteralPath $LightTool) {
    try {
        if ($WhatIf) { & $LightTool -Mode Desktop -WhatIf }
        else { & $LightTool -Mode Desktop }
    } catch { }
}

# Unhide Thrustmaster Racing Wheel & Shifter on return to Desktop
$CoopTool = Join-Path $PSScriptRoot 'Sync-CoopControllers.ps1'
if (Test-Path -LiteralPath $CoopTool) {
    try {
        if ($WhatIf) { & $CoopTool -Phase GameStop -WhatIf }
        else { & $CoopTool -Phase GameStop }
    } catch { }
}

# Restore 4K 240 Hz if automatic esports 480 Hz mode switched the desk monitor
$Esports480Flag = Join-Path $PSScriptRoot 'mode480-auto-esports.flag'
$SwitchMonTool  = Join-Path $PSScriptRoot 'Switch-MonitorMode.ps1'
if ((Test-Path -LiteralPath $Esports480Flag) -and (Test-Path -LiteralPath $SwitchMonTool)) {
    if ($WhatIf) {
        Write-Host '  esports 480   would restore desk OLED back to 4K 240 Hz' -ForegroundColor DarkGray
    } else {
        try {
            Remove-Item -LiteralPath $Esports480Flag -Force -ErrorAction SilentlyContinue
            & $SwitchMonTool -Mode 4K -Quiet | Out-Null
            Write-Host '  esports 480   restored desk OLED to 4K 240 Hz' -ForegroundColor DarkGray
        } catch { }
    }
}
