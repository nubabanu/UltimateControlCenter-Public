<#
Sync-HdrPeakNits.ps1 - Unified 3-Tier HDR Peak-Nits Auto-Sync across ALL 201+ targets.
  4K240  -> 1200 nits (32" ASUS XG32UCWMG Gaming HDR, 100-nit headroom under 1300 ICC)
  FHD480 ->  500 nits (32" ASUS XG32UCWMG True Black 400, ~507 nits EDID — zero clipping)
  TV120  ->  800 nits (48" LG OLED48C17LB HGiG, 0-800-200 ICC)

Syncs: UE GameUserSettings.ini (incl. nested Steam\Saved & Saved\GDK + Lies of P),
       RenoDX ReShade.ini ([renodx-preset1] exact casing), Luma ReShade.ini ([Luma] ScenePeakWhite),
       MPC-VR HdrDisplayNits, and mpv target-peak.
Always skips running games and ReadOnly files.
#>
param(
    [ValidateSet('auto', '4K240', 'FHD480', 'TV120')]
    [string]$Target = 'auto',
    [int]$OverrideNits = 0,
    [switch]$Quiet
)

$ErrorActionPreference = 'Continue'
$gtDir = $PSScriptRoot
$cfgFile = Join-Path $gtDir 'hdr-nits-config.json'
$hdrInstalls = Join-Path $gtDir 'hdr-installs.json'
$logFile = Join-Path $gtDir 'monitor-mode.log'

function Write-NitsLog([string]$Msg) {
    try { Add-Content -LiteralPath $logFile -Value ("{0}  [HDR-Nits] {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Msg) -Encoding UTF8 } catch { }
    if (-not $Quiet) { Write-Host "[HDR-Nits] $Msg" }
}

$desk4k = 1200; $desk480 = 500; $tv800 = 800
if (Test-Path -LiteralPath $cfgFile) {
    try {
        $c = Get-Content -LiteralPath $cfgFile -Raw | ConvertFrom-Json
        if ($c.Desk32PeakNits)  { $desk4k  = [int]$c.Desk32PeakNits }
        if ($c.Desk480PeakNits) { $desk480 = [int]$c.Desk480PeakNits }
        if ($c.Tv48PeakNits)    { $tv800   = [int]$c.Tv48PeakNits }
    } catch { }
}

if ($Target -eq 'auto') {
    $actMode = if (Test-Path (Join-Path $gtDir 'active-display-mode.txt')) { (Get-Content (Join-Path $gtDir 'active-display-mode.txt') -Raw).Trim() } else { 'Desk' }
    if ($actMode -eq 'TV') {
        $Target = 'TV120'
    } else {
        $v = Get-CimInstance Win32_VideoController | Where-Object { $_.CurrentHorizontalResolution } | Select-Object -First 1
        if ($v -and $v.CurrentHorizontalResolution -eq 1920 -and $v.CurrentRefreshRate -ge 360) { $Target = 'FHD480' }
        elseif ($v -and $v.CurrentHorizontalResolution -eq 3840 -and $v.CurrentRefreshRate -le 144) { $Target = 'TV120' }
        else { $Target = '4K240' }
    }
}

$nits = if ($OverrideNits -gt 0) {
    [Math]::Clamp($OverrideNits, 400, 2000)
} else {
    switch ($Target) { 'FHD480' { $desk480 } 'TV120' { $tv800 } default { $desk4k } }
}
$label = switch ($Target) {
    'FHD480' { '32" XG32UCWMG 1080p 480Hz (True Black 400)' }
    'TV120'  { '48" LG C1 TV (HGiG)' }
    default  { '32" XG32UCWMG 4K 240Hz (Gaming HDR)' }
}
$nitsFloat = "$nits.000000"

$running = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
Get-Process -ErrorAction SilentlyContinue | ForEach-Object { if ($_.ProcessName) { [void]$running.Add($_.ProcessName) } }
$lopRunning = $running.Contains('LOP-Win64-Shipping') -or $running.Contains('LOP')

$ueUpdated = 0; $renoUpdated = 0; $lumaUpdated = 0; $vrUpdated = 0; $mpvUpdated = 0; $matched = 0
$skipped = New-Object System.Collections.Generic.List[string]
if ($lopRunning) { $skipped.Add('Lies of P') }

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Upsert-IniKey([string]$Text, [string]$Section, [string]$Key, [string]$Value) {
    $nl = if ($Text.Contains("`r`n")) { "`r`n" } else { "`n" }
    $lines = [System.Collections.Generic.List[string]]::new([string[]]($Text -split '\r?\n'))
    $hdr = "[$Section]"
    $sIdx = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i].Trim().Equals($hdr, [StringComparison]::OrdinalIgnoreCase)) { $sIdx = $i; break }
    }
    if ($sIdx -lt 0) {
        while ($lines.Count -gt 0 -and $lines[$lines.Count - 1] -eq '') { $lines.RemoveAt($lines.Count - 1) }
        if ($lines.Count -gt 0) { $lines.Add('') }
        $lines.Add($hdr)
        $lines.Add("$Key=$Value")
        $lines.Add('')
        return ($lines -join $nl)
    }
    $sEnd = $lines.Count
    for ($i = $sIdx + 1; $i -lt $lines.Count; $i++) {
        $t = $lines[$i].Trim()
        if ($t.StartsWith('[') -and $t.EndsWith(']')) { $sEnd = $i; break }
    }
    for ($i = $sIdx + 1; $i -lt $sEnd; $i++) {
        if ($lines[$i].TrimStart() -match ("^(?i)" + [regex]::Escape($Key) + "\s*=")) {
            $lines[$i] = "$Key=$Value"
            return ($lines -join $nl)
        }
    }
    $ins = $sEnd
    while ($ins -gt $sIdx + 1 -and [string]::IsNullOrWhiteSpace($lines[$ins - 1])) { $ins-- }
    $lines.Insert($ins, "$Key=$Value")
    return ($lines -join $nl)
}

# A) UE GameUserSettings.ini (All configured PcProfile game vaults + nested %LOCALAPPDATA%\*\Saved)
$uePaths = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$profPath = Join-Path $gtDir 'pc-profile.json'
if (Test-Path -LiteralPath $profPath) {
    try {
        $prof = Get-Content -LiteralPath $profPath -Raw | ConvertFrom-Json
        $vaultRoots = @($prof.PrimaryGameVault) + @($prof.ExtraGameVaults) | Where-Object { $_ -and $_.Length -gt 3 }
        foreach ($vr in $vaultRoots) {
            $expVr = ($vr -replace '(?i)\{GameToolsDir\}', $gtDir)
            if (-not (Test-Path -LiteralPath $expVr)) { continue }
            if ($prof.ArchiveFilmRoot -and $expVr.StartsWith(([IO.Path]::GetPathRoot($prof.ArchiveFilmRoot)), [StringComparison]::OrdinalIgnoreCase)) { continue }
            Get-ChildItem -LiteralPath $expVr -Directory -ErrorAction SilentlyContinue | ForEach-Object {
                foreach ($relIni in @(
                    'Saved\Config\WindowsNoEditor\GameUserSettings.ini',
                    'Saved\Config\Windows\GameUserSettings.ini',
                    'Saved\Config\WinGDK\GameUserSettings.ini',
                    "Lies of P\LiesofP\Saved\Config\WindowsNoEditor\GameUserSettings.ini",
                    "Lies of P\LiesofP\Saved\Config\WinGDK\GameUserSettings.ini"
                )) {
                    if ($lopRunning -and $_.Name -match 'Lies\s*Of\s*P') { continue }
                    $candIni = Join-Path $_.FullName $relIni
                    if (Test-Path -LiteralPath $candIni) { [void]$uePaths.Add($candIni) }
                }
            }
        }
    } catch { }
}
Get-ChildItem -LiteralPath $env:LOCALAPPDATA -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $fn = $_.Name
    if ($lopRunning -and $fn -ieq 'LiesofP') { return }
    $roots = @((Join-Path $_.FullName 'Saved'), (Join-Path $_.FullName 'Steam\Saved')) | Where-Object { Test-Path -LiteralPath $_ }
    if ($roots.Count -eq 0) { return }
    if ($running.Contains($fn) -or $running.Contains("$fn-Win64-Shipping")) { $skipped.Add($fn); return }
    foreach ($r in $roots) {
        Get-ChildItem -LiteralPath $r -Filter 'GameUserSettings.ini' -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
            [void]$uePaths.Add($_.FullName)
        }
    }
}
foreach ($p in $uePaths) {
    if (-not (Test-Path -LiteralPath $p)) { continue }
    $it = Get-Item -LiteralPath $p -ErrorAction SilentlyContinue
    if ($it -and $it.IsReadOnly) { continue }
    try {
        $raw = [System.IO.File]::ReadAllText($p)
        if ($raw -notmatch '(?m)^HDRDisplayOutputNits\s*=') { continue }
        $next = [regex]::Replace($raw, '(?m)^(HDRDisplayOutputNits\s*=)\s*\d+', "`${1}$nits")
        if ($next -ne $raw) { [System.IO.File]::WriteAllText($p, $next, $utf8NoBom); $ueUpdated++ } else { $matched++ }
    } catch { }
}

# B) RenoDX & Luma ReShade.ini (all entries in hdr-installs.json)
$camelAddons = @('renodx-unityengine', 'renodx-bulletstormfullclip', 'renodx-p5r', 'renodx-teardown', 'renodx-lanoire')
if (Test-Path -LiteralPath $hdrInstalls) {
    Get-Content -LiteralPath $hdrInstalls -Encoding UTF8 | Where-Object { $_.Trim() } | ForEach-Object {
        try { $o = $_ | ConvertFrom-Json } catch { return }
        if (-not $o.installed) { return }
        $dir = [string]$o.exe_dir
        if (-not $dir -or -not (Test-Path -LiteralPath $dir)) { return }
        $exeStem = if ($o.exe) { [System.IO.Path]::GetFileNameWithoutExtension([string]$o.exe) } else { '' }
        if ($exeStem -and $running.Contains($exeStem)) { $skipped.Add([string]$o.game); return }

        $addons = @(Get-ChildItem -LiteralPath $dir -Filter '*.addon*' -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -notmatch '\.off' } | Select-Object -ExpandProperty Name)
        $mod = [string]$o.mod
        $isLuma = ($addons | Where-Object { $_ -like 'Luma*' }).Count -gt 0 -or ($mod -match '(?i)Luma')
        $isReno = ($addons | Where-Object { $_ -like 'renodx*' }).Count -gt 0 -or ((-not $isLuma) -and ($mod -match '(?i)RenoDX'))
        if (-not $isLuma -and -not $isReno) { return }

        $ri = Join-Path $dir 'ReShade.ini'
        $existed = Test-Path -LiteralPath $ri
        if ($existed -and (Get-Item -LiteralPath $ri).IsReadOnly) { return }
        try {
            $raw = if ($existed) { [System.IO.File]::ReadAllText($ri) } else { "[GENERAL]`r`nPresetPath=.\ReShadePreset.ini`r`n`r`n[INPUT]`r`nKeyOverlay=36,0,0,0`r`n`r`n[OVERLAY]`r`nTutorialProgress=4`r`n" }
            $next = [regex]::Replace($raw, '(?mi)^((?:toneMapPeakNits|ToneMapPeakNits|PeakNits|peak_nits|DisplayMaxNits|max_nits|ScenePeakWhite)\s*=\s*)\d+(?:\.\d+)?', {
                param($m)
                if ($m.Value.Contains('.')) { $m.Groups[1].Value + $nitsFloat } else { $m.Groups[1].Value + "$nits" }
            })
            if ($isLuma) {
                $next = Upsert-IniKey $next 'Luma' 'ScenePeakWhite' $nitsFloat
            } else {
                $prim = [string]($addons | Where-Object { $_ -like 'renodx*' } | Select-Object -First 1)
                $useCamel = ($camelAddons | Where-Object { $prim.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
                $keyName = if ($useCamel) { 'toneMapPeakNits' } else { 'ToneMapPeakNits' }
                $next = Upsert-IniKey $next 'renodx-preset1' $keyName $nitsFloat
            }
            if ((-not $existed) -or ($next -ne $raw)) {
                [System.IO.File]::WriteAllText($ri, $next, $utf8NoBom)
                if ($isLuma) { $lumaUpdated++ } else { $renoUpdated++ }
            } else {
                $matched++
            }
        } catch { }
    }
}

# C) MPC-VR HdrDisplayNits
try {
    $vrKey = 'HKCU:\Software\MPC-BE Filters\MPC Video Renderer'
    if (Test-Path -LiteralPath $vrKey) {
        $prev = (Get-ItemProperty -LiteralPath $vrKey -Name 'HdrDisplayNits' -ErrorAction SilentlyContinue).HdrDisplayNits
        if ($prev -ne $nits) {
            Set-ItemProperty -LiteralPath $vrKey -Name 'HdrDisplayNits' -Value $nits -Type DWord
            $vrUpdated = 1
        } else { $matched++ }
    }
} catch { }

# D) mpv target-peak
try {
    $mpvConf = Join-Path $env:APPDATA 'mpv\mpv.conf'
    if (Test-Path -LiteralPath $mpvConf) {
        $raw = [System.IO.File]::ReadAllText($mpvConf)
        $next = [regex]::Replace($raw, '(?m)^target-peak=\d+', "target-peak=$nits")
        if ($next -ne $raw) { [System.IO.File]::WriteAllText($mpvConf, $next, $utf8NoBom); $mpvUpdated = 1 } else { $matched++ }
    }
} catch { }

$totUpdated = $ueUpdated + $renoUpdated + $lumaUpdated + $vrUpdated + $mpvUpdated
try {
    $cfgObj = if (Test-Path -LiteralPath $cfgFile) { Get-Content -LiteralPath $cfgFile -Raw | ConvertFrom-Json } else { [pscustomobject]@{} }
    $cfgObj | Add-Member -NotePropertyName AutoSyncOnDisplaySwitch -NotePropertyValue $true -Force
    $cfgObj | Add-Member -NotePropertyName Desk32PeakNits -NotePropertyValue $desk4k -Force
    $cfgObj | Add-Member -NotePropertyName Desk480PeakNits -NotePropertyValue $desk480 -Force
    $cfgObj | Add-Member -NotePropertyName Tv48PeakNits -NotePropertyValue $tv800 -Force
    $cfgObj | Add-Member -NotePropertyName LastSyncedTarget -NotePropertyValue "$label ($nits nits)" -Force
    $cfgObj | Add-Member -NotePropertyName LastSyncedAt -NotePropertyValue (Get-Date -Format 'yyyy-MM-dd HH:mm') -Force
    $cfgObj | Add-Member -NotePropertyName LastSyncedFileCount -NotePropertyValue $totUpdated -Force
    [System.IO.File]::WriteAllText($cfgFile, ($cfgObj | ConvertTo-Json -Depth 6), $utf8NoBom)
} catch { }

$skipStr = if ($skipped.Count -gt 0) { " | Skipped running: $(($skipped | Select-Object -Unique) -join ', ')" } else { '' }
Write-NitsLog "$Target -> $nits nits ($label): updated $totUpdated (UE=$ueUpdated, RenoDX=$renoUpdated, Luma=$lumaUpdated, MPCVR=$vrUpdated, mpv=$mpvUpdated; $matched matched)$skipStr"
exit 0
