<#
.SYNOPSIS
    Smart Moonlight / Sunshine Remote-Streaming Session Hook (20 Dec 2026).
    Start and stop adjust local light and display modes. Preserve GPU tuning
    across remote sessions, including externally applied vendor settings.
#>
param(
    [ValidateSet('Start', 'Stop')]
    [string]$Mode = 'Start'
)
$ErrorActionPreference = 'Continue'
$gt = $PSScriptRoot
$oledTool  = Join-Path $gt 'Set-OledMode.ps1'
$lightTool = Join-Path $gt 'Set-DynamicLighting.ps1'

if ($Mode -eq 'Start') {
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
    if (Test-Path -LiteralPath $lightTool) { try { & $lightTool -Mode Desktop | Out-Null } catch { } }
    if (Test-Path -LiteralPath $oledTool)  { try { & $oledTool -Mode Desktop -Async | Out-Null } catch { } }
    exit 0
}
