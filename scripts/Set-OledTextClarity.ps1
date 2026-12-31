<#
.SYNOPSIS
    Configures Windows 11 GDI + DirectWrite/WPF Font Smoothing for 3rd-Gen WOLED RGWB subpixels (ASUS XG32UCWMG):
    Eliminates LCD RGB ClearType red/cyan color fringing around white-on-dark text by enabling true high-contrast Grayscale AA live.
    Supports -Restore to revert back to stock LCD RGB ClearType immediately.
#>
param([switch]$Restore)
$ErrorActionPreference = 'Stop'

$code = @'
using System;
using System.Runtime.InteropServices;
public static class GTFontApi {
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);
}
'@
if (-not ('GTFontApi' -as [type])) { Add-Type -TypeDefinition $code }

$SPI_SETFONTSMOOTHING            = 0x004B
$SPI_SETFONTSMOOTHINGTYPE        = 0x200B
$SPI_SETFONTSMOOTHINGCONTRAST    = 0x200D
$SPIF_UPDATEINIFILE_AND_BROADCAST = 0x03

if ($Restore) {
    Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'FontSmoothing' -Value '2'
    Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'FontSmoothingType' -Value 2 -Type DWord
    Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'FontSmoothingGamma' -Value 0 -Type DWord
    Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'FontSmoothingOrientation' -Value 1 -Type DWord
    if (Test-Path 'HKCU:\Software\Microsoft\Avalon.Graphics\DISPLAY1') {
        Remove-Item -Path 'HKCU:\Software\Microsoft\Avalon.Graphics\DISPLAY1' -Recurse -Force -ErrorAction SilentlyContinue
    }
    [void][GTFontApi]::SystemParametersInfo($SPI_SETFONTSMOOTHING, 1, [IntPtr]::Zero, $SPIF_UPDATEINIFILE_AND_BROADCAST)
    [void][GTFontApi]::SystemParametersInfo($SPI_SETFONTSMOOTHINGTYPE, 0, [IntPtr]2, $SPIF_UPDATEINIFILE_AND_BROADCAST)
    Write-Host "Restored default LCD RGB ClearType font smoothing."
    exit 0
}

Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'FontSmoothing' -Value '2'
Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'FontSmoothingType' -Value 1 -Type DWord      # 1 = Standard Grayscale (fringe-free on RGWB WOLED)
Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'FontSmoothingGamma' -Value 1200 -Type DWord
Set-ItemProperty -Path 'HKCU:\Control Panel\Desktop' -Name 'FontSmoothingOrientation' -Value 0 -Type DWord # 0 = Flat / non-striped

$avPath = 'HKCU:\Software\Microsoft\Avalon.Graphics\DISPLAY1'
if (-not (Test-Path $avPath)) { New-Item -Path $avPath -Force | Out-Null }
Set-ItemProperty -Path $avPath -Name 'PixelStructure' -Value 0 -Type DWord   # 0 = Flat Grayscale in DirectWrite / WPF / Chromium
Set-ItemProperty -Path $avPath -Name 'ClearTypeLevel' -Value 0 -Type DWord   # 0% RGB subpixel color bleeding
Set-ItemProperty -Path $avPath -Name 'GammaLevel' -Value 1900 -Type DWord

[void][GTFontApi]::SystemParametersInfo($SPI_SETFONTSMOOTHING, 1, [IntPtr]::Zero, $SPIF_UPDATEINIFILE_AND_BROADCAST)
[void][GTFontApi]::SystemParametersInfo($SPI_SETFONTSMOOTHINGTYPE, 0, [IntPtr]1, $SPIF_UPDATEINIFILE_AND_BROADCAST)
[void][GTFontApi]::SystemParametersInfo($SPI_SETFONTSMOOTHINGCONTRAST, 0, [IntPtr]1200, $SPIF_UPDATEINIFILE_AND_BROADCAST)
Write-Host "Applied WOLED RGWB fringe-free Grayscale text smoothing live across GDI + DirectWrite!"
