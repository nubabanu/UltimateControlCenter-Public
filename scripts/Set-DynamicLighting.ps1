<#
.SYNOPSIS
    OLED Dark-Room Anti-Reflection Bias Lighting Controller (Windows 11 Dynamic Lighting).
    -Mode Game:    Saves current Dynamic Lighting settings and dims peripherals to a subtle 15% warm
                   2700K ember bias glow (0xff2878e0) to eliminate glossy TrueBlack WOLED reflections.
    -Mode Desktop: Restores the user's exact pre-game Dynamic Lighting brightness, color, and effect.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateSet('Game', 'Desktop')]
    [string]$Mode = 'Game'
)
$ErrorActionPreference = 'Continue'

$regPath   = 'HKCU:\Software\Microsoft\Lighting'
$stateFile = Join-Path $PSScriptRoot 'lighting-prev.json'

if (-not (Test-Path -LiteralPath $regPath)) { exit 0 }

if ($Mode -eq 'Game') {
    if ($WhatIfPreference) {
        Write-Host '  oled lighting would dim Dynamic Lighting to 15% warm 2700K ember bias glow' -ForegroundColor DarkGray
        exit 0
    }
    if (-not (Test-Path -LiteralPath $stateFile)) {
        $cur = Get-ItemProperty -LiteralPath $regPath -ErrorAction SilentlyContinue
        $snap = [ordered]@{
            Brightness           = if ($null -ne $cur.Brightness) { [int]$cur.Brightness } else { 100 }
            UseSystemAccentColor = if ($null -ne $cur.UseSystemAccentColor) { [int]$cur.UseSystemAccentColor } else { 1 }
            EffectType           = if ($null -ne $cur.EffectType) { [int]$cur.EffectType } else { 0 }
            Color                = if ($null -ne $cur.Color) { [int]$cur.Color } else { [BitConverter]::ToInt32([BitConverter]::GetBytes(0xffd47800L), 0) }
        }
        $snap | ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8
    }
    # 0xAABBGGRR: AA=FF, BB=28 (40), GG=78 (120), RR=E0 (224) -> Warm 2700K Ember (#E07828) at 15% brightness
    $emberDword = [BitConverter]::ToInt32([BitConverter]::GetBytes(0xff2878e0L), 0)
    Set-ItemProperty -LiteralPath $regPath -Name 'Brightness' -Value 15 -Type DWord
    Set-ItemProperty -LiteralPath $regPath -Name 'UseSystemAccentColor' -Value 0 -Type DWord
    Set-ItemProperty -LiteralPath $regPath -Name 'EffectType' -Value 0 -Type DWord
    Set-ItemProperty -LiteralPath $regPath -Name 'Color' -Value $emberDword -Type DWord
    Write-Host '  oled lighting dimmed to 15% warm ember bias glow (anti-reflection on glossy WOLED)' -ForegroundColor DarkGray
    exit 0
}

if ($Mode -eq 'Desktop') {
    if ($WhatIfPreference) {
        Write-Host '  oled lighting would restore Desktop Dynamic Lighting brightness & color' -ForegroundColor DarkGray
        exit 0
    }
    if (Test-Path -LiteralPath $stateFile) {
        try {
            $prev = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
            Set-ItemProperty -LiteralPath $regPath -Name 'Brightness' -Value ([int]$prev.Brightness) -Type DWord
            Set-ItemProperty -LiteralPath $regPath -Name 'UseSystemAccentColor' -Value ([int]$prev.UseSystemAccentColor) -Type DWord
            Set-ItemProperty -LiteralPath $regPath -Name 'EffectType' -Value ([int]$prev.EffectType) -Type DWord
            Set-ItemProperty -LiteralPath $regPath -Name 'Color' -Value ([int]$prev.Color) -Type DWord
            Remove-Item -LiteralPath $stateFile -Force -ErrorAction SilentlyContinue
            Write-Host '  oled lighting restored Desktop Dynamic Lighting settings' -ForegroundColor DarkGray
        } catch { }
    }
    exit 0
}
