<#
.SYNOPSIS
    Switches MPC-HC64 Internal & External LAV Audio between:
      -Target Desk : Mixing=0 (discrete 5.1/7.1 uncompressed float PCM -> Equalizer APO HeSuVi 14-ch Dolby Atmos on MMX 330 PRO)
      -Target TV   : Mixing=0 + HDMI Bitstreaming ON (AC3, E-AC3 Atmos, TrueHD Atmos, DTS) straight to 48" LG C1 hardware decoder!
#>
param(
    [ValidateSet('Desk', 'TV')]
    [string]$Target = 'Desk'
)
$ErrorActionPreference = 'Continue'
$bit = if ($Target -eq 'TV') { 1 } else { 0 }

foreach ($key in @(
    'HKCU:\Software\MPC-HC\MPC-HC\Internal Filters\LAVAudio',
    'HKCU:\Software\LAV\Audio'
)) {
    if (-not (Test-Path -LiteralPath $key)) { New-Item -Path $key -Force | Out-Null }
    Set-ItemProperty -LiteralPath $key -Name 'Mixing'              -Type DWord -Value 0
    Set-ItemProperty -LiteralPath $key -Name 'Output51Legacy'     -Type DWord -Value 0
    Set-ItemProperty -LiteralPath $key -Name 'AutoAVSync'          -Type DWord -Value 1
    Set-ItemProperty -LiteralPath $key -Name 'SampleConvertDither' -Type DWord -Value 1
    Set-ItemProperty -LiteralPath $key -Name 'DRCEnabled'          -Type DWord -Value 0
    Set-ItemProperty -LiteralPath $key -Name 'Bitstreaming_ac3'    -Type DWord -Value $bit
    Set-ItemProperty -LiteralPath $key -Name 'Bitstreaming_eac3'   -Type DWord -Value $bit
    Set-ItemProperty -LiteralPath $key -Name 'Bitstreaming_truehd' -Type DWord -Value $bit
    Set-ItemProperty -LiteralPath $key -Name 'Bitstreaming_dts'    -Type DWord -Value $bit
    Set-ItemProperty -LiteralPath $key -Name 'Bitstreaming_dtshd'  -Type DWord -Value 0
}
Write-Host ("Cinema LAV Audio -> {0} (Discrete 5.1/7.1 Mixing=0, HDMI Atmos Bitstream={1})" -f $Target, $bit) -ForegroundColor DarkGray
