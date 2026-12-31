<#
.SYNOPSIS
    Smart Cinema Visual Profile Manager & Launcher for MPC-HC64 + MPC Video Renderer:
      -Profile Auto           : Inspects the video file (name, resolution tag, Criterion/Remux/UHD/DV tag, & file size):
                                * >= 7.5 GB or 2160p/4K/UHD/DV/REMUX/Criterion/SARTRE/WAC/MOC -> 'Reference35mm'
                                * Compressed YTS/WEBRip/BRRip/BDRip/720p/XviD/<7.5 GB          -> 'Restoration4K'
      -Profile Reference35mm  : Pure photochemical 35mm grain preservation (Jinc2m anti-ringing + 10-bit dither + native HDR/DoVi; no artificial edge sharpen)
      -Profile Restoration4K  : D3D11 SuperResolution (<1440p -> 4K) + DX11 OLED Debanding.hlsl + Adaptive sharpen.hlsl
      -Profile Cycle          : Cycles manually between Reference35mm and Restoration4K
    When -MoviePath is passed, applies the optimal profile, auto-discovers nested Subs\*\*.srt folders, and launches MPC-HC64 fullscreen!
#>
param(
    [ValidateSet('Auto', 'Reference35mm', 'Restoration4K', 'Cycle')]
    [string]$Profile = 'Auto',
    [string]$MoviePath = '',
    [string]$DubPath = '',
    [int64]$StartMs = -1,
    [switch]$NoPopup
)

$ErrorActionPreference = 'Stop'
$mpcAppPath = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\mpc-hc64.exe' -ErrorAction SilentlyContinue).'(default)'
$mpcExe = if ($mpcAppPath -and (Test-Path -LiteralPath $mpcAppPath)) { $mpcAppPath } else { Join-Path ${env:ProgramFiles(x86)} 'K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe' }
$mpcHcKey = 'HKCU:\Software\MPC-HC\MPC-HC\Settings'
$mpcvrKey = 'HKCU:\Software\MPC-BE Filters\MPC Video Renderer'
$stateF   = Join-Path $PSScriptRoot 'cinema-visual-mode.txt'

if ($Profile -eq 'Cycle') {
    $cur = if (Test-Path -LiteralPath $stateF) { (Get-Content -LiteralPath $stateF -Raw).Trim() } else { 'Restoration4K' }
    $Profile = if ($cur -eq 'Reference35mm') { 'Restoration4K' } else { 'Reference35mm' }
}

if ($Profile -eq 'Auto' -and $MoviePath -and (Test-Path -LiteralPath $MoviePath)) {
    $fi = Get-Item -LiteralPath $MoviePath
    $gb = $fi.Length / 1GB
    $full = $fi.FullName
    if ($gb -ge 7.5 -or $full -match '(?i)(2160p|\b4K\b|\bUHD\b|\bDV\b|DoVi|REMUX|Criterion|SARTRE|\bMOC\b|\bWAC\b|BFI)') {
        $Profile = 'Reference35mm'
    } else {
        $Profile = 'Restoration4K'
    }
} elseif ($Profile -eq 'Auto') {
    $Profile = 'Restoration4K'
}

if ($Profile -eq 'Reference35mm') {
    if (Test-Path -LiteralPath $mpcvrKey) {
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'VPScaling'         -Type DWord -Value 0
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'VPSuperResolution' -Type DWord -Value 0
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'Upscaling'         -Type DWord -Value 5  # Jinc2m anti-ringing
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'Dither'            -Type DWord -Value 1
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'TextureFormat'     -Type DWord -Value 16 # 16-bit Floating Point (FP16)
    }
    if (Test-Path -LiteralPath $mpcHcKey) {
        Set-ItemProperty -LiteralPath $mpcHcKey -Name 'Shaders11PreScale'  -Type String -Value ''
        Set-ItemProperty -LiteralPath $mpcHcKey -Name 'Shaders11PostScale' -Type String -Value ''
        Set-ItemProperty -LiteralPath $mpcHcKey -Name 'ToggleShader'       -Type DWord  -Value 0
        Set-ItemProperty -LiteralPath $mpcHcKey -Name 'ToggleShader11'     -Type DWord  -Value 0
    }
} else {
    if (Test-Path -LiteralPath $mpcvrKey) {
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'VPScaling'         -Type DWord -Value 1
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'VPSuperResolution' -Type DWord -Value 2  # <1440p -> 4K SuperRes
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'Upscaling'         -Type DWord -Value 5
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'Dither'            -Type DWord -Value 1
        Set-ItemProperty -LiteralPath $mpcvrKey -Name 'TextureFormat'     -Type DWord -Value 16 # 16-bit Floating Point (FP16)
    }
    if (Test-Path -LiteralPath $mpcHcKey) {
        Set-ItemProperty -LiteralPath $mpcHcKey -Name 'Shaders11PreScale'  -Type String -Value 'Debanding.hlsl|'
        Set-ItemProperty -LiteralPath $mpcHcKey -Name 'Shaders11PostScale' -Type String -Value 'Adaptive sharpen.hlsl|'
        Set-ItemProperty -LiteralPath $mpcHcKey -Name 'ToggleShader'       -Type DWord  -Value 1
        Set-ItemProperty -LiteralPath $mpcHcKey -Name 'ToggleShader11'     -Type DWord  -Value 1
    }
}
Set-Content -LiteralPath $stateF -Value $Profile -Encoding ASCII

if ($MoviePath -and (Test-Path -LiteralPath $MoviePath) -and (Test-Path -LiteralPath $mpcExe)) {
    $argsList = @("`"$MoviePath`"", '/play', '/fullscreen')
    if ($StartMs -ge 0) { $argsList += @('/start', "$StartMs") }
    if ($DubPath -and (Test-Path -LiteralPath $DubPath)) { $argsList += @('/dub', "`"$DubPath`"") }
    # Auto-attach nested Subs\<subfolder>\*.srt if deeper than 1 level
    $movieDir = Split-Path -Parent $MoviePath
    $subsDir = Join-Path $movieDir 'Subs'
    if (Test-Path -LiteralPath $subsDir) {
        $deepSubs = @(Get-ChildItem -LiteralPath $subsDir -Directory -ErrorAction SilentlyContinue |
            ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Filter '*.srt' -File -ErrorAction SilentlyContinue })
        $prefSub = $deepSubs | Where-Object { $_.Name -match '(?i)(ger|deu|german|eng|english)' -and $_.Name -notmatch '(?i)(sdh|\bhi\b)' } | Select-Object -First 1
        if (-not $prefSub) { $prefSub = $deepSubs | Where-Object { $_.Name -match '(?i)(ger|deu|german|eng|english)' } | Select-Object -First 1 }
        if ($prefSub) { $argsList += @('/sub', "`"$($prefSub.FullName)`"") }
    }
    $p = Start-Process -FilePath $mpcExe -ArgumentList $argsList -PassThru
    $p.WaitForExit()
    exit 0
}

$label = if ($Profile -eq 'Reference35mm') {
    'Reference 35mm Archival Mode (Jinc2m + 10-bit Dither; authentic celluloid film grain preserved)'
} else {
    '4K Restoration Mode (D3D11 SuperResolution + OLED Debanding + Adaptive Sharpen for compressed rips)'
}
Write-Host "Cinema Visual Profile -> $label" -ForegroundColor Cyan
if (-not $NoPopup) {
    try { [void](New-Object -ComObject WScript.Shell).Popup($label, 4, 'Cinema Visual Profile (GameTools)', 64) } catch { }
}
