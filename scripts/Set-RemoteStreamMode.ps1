<#
.SYNOPSIS
    Smart Moonlight / Sunshine Remote-Streaming Session Hook (20 Dec 2026).
    -Mode Start: Switches RX 6950 XT to whisper-quiet ~260W efficiency profile, dims desk Dynamic Lighting
                 to 15%, and enables desk XG32UCWMG Neo Proximity auto-blank protection while streaming remotely.
    -Mode Stop:  Restores full 347W (+20%) Max-FPS GPU profile, Desk OLED Mode, and Desktop Dynamic Lighting on disconnect.
#>
param(
    [ValidateSet('Start', 'Stop')]
    [string]$Mode = 'Start'
)
$ErrorActionPreference = 'Continue'
$gt = $PSScriptRoot
$gpuTool   = Join-Path $gt 'Set-GpuProfile.ps1'
$oledTool  = Join-Path $gt 'Set-OledMode.ps1'
$lightTool = Join-Path $gt 'Set-DynamicLighting.ps1'

if ($Mode -eq 'Start') {
    if (Test-Path -LiteralPath $gpuTool)   { try { & $gpuTool -Mode Quiet -NoWindow | Out-Null } catch { } }
    if (Test-Path -LiteralPath $lightTool) { try { & $lightTool -Mode Game | Out-Null } catch { } }
    if (Test-Path -LiteralPath $oledTool)  {
        try {
            & $oledTool -Mode Desktop -NoWindow | Out-Null
            & $oledTool -Mode ProximityOn -NoWindow | Out-Null
        } catch { }
    }
    exit 0
}

if ($Mode -eq 'Stop') {
    if (Test-Path -LiteralPath $gpuTool)   { try { & $gpuTool -Mode Tuned -NoWindow | Out-Null } catch { } }
    if (Test-Path -LiteralPath $lightTool) { try { & $lightTool -Mode Desktop | Out-Null } catch { } }
    if (Test-Path -LiteralPath $oledTool)  { try { & $oledTool -Mode Desktop -Async | Out-Null } catch { } }
    exit 0
}
