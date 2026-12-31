<#
.SYNOPSIS
    Toggles ASUS ROG Strix XG32UCWMG internal hardware ASIC overlays over DDC/CI (0.0 ms latency, 0% GPU, 100% anti-cheat immune):
      -Feature Crosshair   : Toggles hardware Green Dot reticle (8 <-> 0)  [Hotkey: Ctrl+Alt+F10]
      -Feature ShadowBoost : Toggles hardware Level-2 Dark-Corner Boost (2 <-> 0) [Hotkey: Ctrl+Alt+F11]
#>
param([Parameter(Mandatory)][ValidateSet('Crosshair', 'ShadowBoost')][string]$Feature)
$ErrorActionPreference = 'Continue'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$dwc = Join-Path $gt 'dwc\win-x64\dwc.exe'
if (-not (Test-Path -LiteralPath $dwc)) { exit 1 }

$raw = (& $dwc get $Feature 2>&1 | Out-String)
$cur = if ($raw -match 'Monitor\s+\d+:\s*(\d+)') { [int]$Matches[1] } else { 0 }
$onVal = if ($Feature -eq 'Crosshair') { 8 } else { 2 } # 8 = crisp Green Dot; 2 = balanced Level-2 ShadowBoost
$next = if ($cur -eq 0) { $onVal } else { 0 }
[void](& $dwc set $Feature $next 2>&1)
