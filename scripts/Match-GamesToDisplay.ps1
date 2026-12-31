<#
.SYNOPSIS
    Matches the display-dependent settings of games (resolution, refresh rate, FPS cap)
    to the display mode that is active right now.

.DESCRIPTION
    Reads display_profiles.json (same folder). For every entry it changes ONE value in a
    game config file or in an HKCU game key, and only if
      - the entry is enabled,
      - the game is not running,
      - the target exists,
      - the current value is one of the values this tool knows for that key
        (the three profile values, or an "alsoKnown" value). Anything else is
        reported as "customised, left alone".
    Files are edited byte-exactly: only the value itself is replaced; encoding, line
    endings and formatting stay as they are. Before the first edit of a file a copy
    "<name>.bak-displaytool-original" is made once and never overwritten (not with
    -NoBackup). Original registry values are kept in registry-originals.json. Every
    change is listed with file, old and new value and appended to display-tool.log.

    RTSS frame caps: the per-game limits listed in
    SystemState\rtss-caps.json follow the profile too
    (for example 230 / 460 / 116). The RTSS profile folder needs admin rights, so this
    script only works out what has to change and then starts the scheduled task
    "GameTools-RtssCaps" with the profile name; the task runs the fixed admin script
    Set-RtssCaps.ps1 (no UAC prompt). Nothing is started when all limits are right.

.PARAMETER Profile
    auto (default), 4K240, FHD480 or TV120.
    auto: 1920x1080 at 360 Hz or more -> FHD480
          3840x2160 at 200 Hz or more -> 4K240
          3840x2160 at 100-144 Hz     -> TV120
          anything else               -> nothing is changed.

.PARAMETER WhatIf
    Shows what would be changed. Writes nothing (no files, no registry, no backups, no log)
    and does not start the RTSS task.

.PARAMETER NoBackup
    Makes no "<name>.bak-displaytool-original" copies in this run.

.PARAMETER NoRtss
    Leaves the RTSS frame caps alone in this run.

.PARAMETER Quiet
    Prints nothing (for use before every game start). The log is still written.

.NOTES
    Exit codes: 0 done, 1 error, 2 the active display mode fits no profile (nothing changed).
    Log: display-tool.log. A run that changes something is logged in full; a run with nothing
    to change is logged as one line. The log is cut back to its last megabyte when it passes 2 MB.

.EXAMPLE
    .\Match-GamesToDisplay.ps1
.EXAMPLE
    .\Match-GamesToDisplay.ps1 -Profile 4K240 -WhatIf
.EXAMPLE
    powershell.exe -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File Match-GamesToDisplay.ps1 -Profile auto -NoBackup -Quiet
#>
[CmdletBinding()]
param(
    [ValidateSet('auto', '4K240', 'FHD480', 'TV120')]
    [string]$Profile = 'auto',

    [switch]$WhatIf,

    [switch]$NoBackup,

    [switch]$NoRtss,

    [switch]$Quiet,

    # --- test hooks (hidden) ---
    # TestRoot: work on copies. X:\a\b is read/written as <TestRoot>\files\X\a\b,
    # registry values come from <TestRoot>\registry.json, state goes to <TestRoot>\state.
    [Parameter(DontShow = $true)][string]$TestRoot,
    [Parameter(DontShow = $true)][string]$ConfigPath,
    [Parameter(DontShow = $true)][string]$SimulateMode,
    [Parameter(DontShow = $true)][string[]]$SimulateRunning = @(),
    [Parameter(DontShow = $true)][switch]$PassThru,
    [Parameter(DontShow = $true)][switch]$PauseAtEnd
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$script:ProfileNames = @('4K240', 'FHD480', 'TV120')
$script:BackupSuffix = '.bak-displaytool-original'
$script:Latin1 = [System.Text.Encoding]::GetEncoding(28591)   # 1 byte <-> 1 char, lossless
$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$script:Lines = New-Object System.Collections.Generic.List[string]
$script:TestRootFull = $null
$script:FileCache = @{}
$script:MockRegistry = $null
$script:MockRegistryPath = $null

$script:RtssTodo = 0        # RTSS limits that had to change in this run
$script:RtssNote = 'not checked'

function Out-Line([string]$Text = '', [string]$Color = '') {
    $script:Lines.Add($Text)
    if ($Quiet) { return }
    if ($Color) { Write-Host $Text -ForegroundColor $Color } else { Write-Host $Text }
}

function Add-ToolLog([string]$File, [string]$Text) {
    # appends to display-tool.log; keeps the last megabyte once the file has passed 2 MB
    try {
        if ((Test-Path -LiteralPath $File -PathType Leaf) -and ((Get-Item -LiteralPath $File).Length -gt 2097152)) {
            $old = [System.IO.File]::ReadAllText($File)
            [System.IO.File]::WriteAllText($File, ('(older entries removed)' + "`r`n" + $old.Substring($old.Length - 1000000)), $script:Utf8NoBom)
        }
        [System.IO.File]::AppendAllText($File, $Text, $script:Utf8NoBom)
    } catch {
        if (-not $Quiet) { Write-Host ('The log could not be written: ' + $_.Exception.Message) -ForegroundColor Yellow }
    }
}

function Get-Prop($Object, [string]$Name, $Default = $null) {
    if ($null -eq $Object) { return $Default }
    $p = $Object.PSObject.Properties[$Name]
    if ($null -eq $p -or $null -eq $p.Value) { return $Default }
    return $p.Value
}

# ---------------------------------------------------------------- display mode
function Get-ActiveDisplayMode {
    if ($SimulateMode) {
        if ($SimulateMode -match '^(\d+)x(\d+)@(\d+)$') {
            return [pscustomobject]@{ Width = [int]$Matches[1]; Height = [int]$Matches[2]; Hz = [int]$Matches[3]; Source = 'simulated' }
        }
        return $null
    }
    try {
        if (-not ('DisplayToolNative.Mode' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace DisplayToolNative {
    public static class Mode {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettingsW(string deviceName, int modeNum, IntPtr devMode);
        // Current mode of the primary display: { width, height, refresh } or null.
        public static int[] Current() {
            IntPtr p = Marshal.AllocHGlobal(1024);
            try {
                for (int i = 0; i < 1024; i++) Marshal.WriteByte(p, i, 0);
                Marshal.WriteInt16(p, 68, (short)220);            // DEVMODEW.dmSize
                if (!EnumDisplaySettingsW(null, -1, p)) return null; // ENUM_CURRENT_SETTINGS
                return new int[] { Marshal.ReadInt32(p, 172), Marshal.ReadInt32(p, 176), Marshal.ReadInt32(p, 184) };
            } finally { Marshal.FreeHGlobal(p); }
        }
    }
}
'@
        }
        $m = [DisplayToolNative.Mode]::Current()
        if ($null -ne $m -and $m[0] -gt 0 -and $m[1] -gt 0 -and $m[2] -gt 1) {
            return [pscustomobject]@{ Width = $m[0]; Height = $m[1]; Hz = $m[2]; Source = 'Windows display API' }
        }
    } catch { }
    try {
        $vc = @(Get-CimInstance -ClassName Win32_VideoController -ErrorAction Stop |
                Where-Object { $_.CurrentHorizontalResolution -and $_.CurrentVerticalResolution -and $_.CurrentRefreshRate })
        $distinct = @($vc | ForEach-Object { '{0}x{1}@{2}' -f $_.CurrentHorizontalResolution, $_.CurrentVerticalResolution, $_.CurrentRefreshRate } | Sort-Object -Unique)
        if ($distinct.Count -eq 1) {
            return [pscustomobject]@{ Width = [int]$vc[0].CurrentHorizontalResolution; Height = [int]$vc[0].CurrentVerticalResolution; Hz = [int]$vc[0].CurrentRefreshRate; Source = 'WMI' }
        }
    } catch { }
    return $null
}

function Select-ProfileForMode($Mode) {
    if ($null -eq $Mode) { return $null }
    if ($Mode.Width -eq 1920 -and $Mode.Height -eq 1080 -and $Mode.Hz -ge 360) { return 'FHD480' }
    if ($Mode.Width -eq 3840 -and $Mode.Height -eq 2160 -and $Mode.Hz -ge 200) { return '4K240' }
    if ($Mode.Width -eq 3840 -and $Mode.Height -eq 2160 -and $Mode.Hz -ge 100 -and $Mode.Hz -le 144) { return 'TV120' }
    return $null
}

# ---------------------------------------------------------------- paths
# (Until 2026-11-30 every target on D: was refused here because that drive was faulty. D: has been repaired; the exclusion is gone.)
function Get-EffectivePath([string]$RealPath) {
    # Real run: unchanged. Test run: X:\a\b -> <TestRoot>\files\X\a\b
    if (-not $script:TestRootFull) { return $RealPath }
    if ($RealPath -match '^([A-Za-z]):\\(.+)$') {
        return (Join-Path (Join-Path $script:TestRootFull ('files\' + $Matches[1].ToUpperInvariant())) $Matches[2])
    }
    throw "path cannot be mapped into the test root: $RealPath"
}

function Resolve-TargetFile([string]$Target) {
    # returns the REAL path (before test mapping); throws with a short reason
    $p = [Environment]::ExpandEnvironmentVariables($Target)
    if ($p -match '%[A-Za-z_][A-Za-z0-9_]*%') { throw 'unknown environment variable in target' }
    $marker = '\<active.txt>\'
    $i = $p.IndexOf($marker)
    if ($i -ge 0) {
        $dir = $p.Substring(0, $i)
        $activeFile = Get-EffectivePath (Join-Path $dir 'active.txt')
        if (-not (Test-Path -LiteralPath $activeFile -PathType Leaf)) { throw 'target not found (no active.txt)' }
        $name = ([System.IO.File]::ReadAllText($activeFile)).Trim()
        if (-not $name -or $name -match '[\\/:*?"<>|]' -or $name -eq '.' -or $name -eq '..') { throw 'active.txt does not hold a usable profile name' }
        $p = $dir + '\' + $name + '\' + $p.Substring($i + $marker.Length)
    }
    if ($p -notmatch '^[A-Za-z]:\\') { throw 'target is not an absolute local path' }
    return $p
}

function Test-PathLeadsToD([string]$Path) {
    # A junction or symbolic link whose destination cannot be read is left alone. Returns a reason text or $null.
    # (The name is historical: links that lead to D: were refused too while that drive was faulty.)
    $p = $Path
    while ($p) {
        try {
            $attr = [System.IO.File]::GetAttributes($p)
            if ($attr -band [System.IO.FileAttributes]::ReparsePoint) {
                $targets = @(Get-Prop (Get-Item -LiteralPath $p -Force) 'Target' @())
                if ($targets.Count -eq 0) { return 'path goes through a link with an unknown destination, left alone' }
            }
        } catch { }
        $p = [System.IO.Path]::GetDirectoryName($p)
    }
    return $null
}

function Test-BytesEqual([byte[]]$A, [byte[]]$B) {
    if ($null -eq $A -or $null -eq $B) { return $false }
    if ($A.Length -ne $B.Length) { return $false }
    return ([System.Convert]::ToBase64String($A) -ceq [System.Convert]::ToBase64String($B))
}

# ---------------------------------------------------------------- file access
function Get-FileState([string]$EffectivePath) {
    if ($script:FileCache.ContainsKey($EffectivePath)) { return $script:FileCache[$EffectivePath] }
    $st = [pscustomobject]@{ Path = $EffectivePath; Bytes = $null; Bom = 0; Text = $null; Problem = $null; Edits = (New-Object System.Collections.ArrayList) }
    try {
        $item = Get-Item -LiteralPath $EffectivePath -Force
        $bytes = [System.IO.File]::ReadAllBytes($EffectivePath)
        $st.Bytes = $bytes
        if ($bytes.Length -ge 2 -and (($bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) -or ($bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF))) {
            $st.Problem = 'UTF-16 file, not supported'
        } elseif ([Array]::IndexOf($bytes, [byte]0) -ge 0) {
            $st.Problem = 'binary file (contains NUL bytes), not supported'
        } else {
            if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) { $st.Bom = 3 }
            $st.Text = $script:Latin1.GetString($bytes, $st.Bom, $bytes.Length - $st.Bom)
            if ($item.IsReadOnly) { $st.Problem = 'file is read-only, left alone' }
        }
    } catch {
        $st.Problem = 'cannot read file: ' + $_.Exception.Message
    }
    $script:FileCache[$EffectivePath] = $st
    return $st
}

function Find-ValueInText([string]$Text, $Entry) {
    # returns @( @{ Index; Length; Value }, ... ) for every place the key's value is found
    $opt = [System.Text.RegularExpressions.RegexOptions]::Multiline
    $fmt = [string]$Entry.format
    $key = [regex]::Escape([string]$Entry.key)
    $from = 0; $to = $Text.Length
    $pattern = $null
    switch ($fmt) {
        'ini' {
            $sep = [regex]::Escape([string](Get-Prop $Entry 'separator' '='))
            $pattern = '^[ \t]*' + $key + '[ \t]*' + $sep + '[ \t]*(?<v>[^\r\n]*?)[ \t]*\r?$'
            $section = Get-Prop $Entry 'section'
            if ($section) {
                $heads = [regex]::Matches($Text, '^[ \t]*\[' + [regex]::Escape([string]$section) + '\][ \t]*\r?$', $opt)
                if ($heads.Count -eq 0) { return , @() }
                if ($heads.Count -gt 1) { return , @('AMBIGUOUS-SECTION') }
                $from = $heads[0].Index + $heads[0].Length
                $next = [regex]::new('^[ \t]*\[', $opt).Match($Text, $from)
                if ($next.Success) { $to = $next.Index }
            }
        }
        'seta'      { $pattern = '^[ \t]*seta[ \t]+' + $key + '[ \t]+"(?<v>[^"\r\n]*)"' }
        'quoted'    { $pattern = '^[ \t]*' + $key + '[ \t]+"(?<v>[^"\r\n]*)"' }
        'keyvalues' { $pattern = '^[ \t]*"' + $key + '"[ \t]+"(?<v>[^"\r\n]*)"' }
        'spaced'    { $pattern = '^[ \t]*' + $key + '[ \t]+(?<v>[^\s"]+)' }
        'xml'       { $pattern = '<' + $key + '>(?<v>[^<\r\n]*)</' + $key + '>' }
        'json' {
            $pattern = '"' + $key + '"[ \t]*:[ \t]*(?:"(?<v>[^"\r\n]*)"|(?<v>-?[0-9]+(?:\.[0-9]+)?))'
            $after = Get-Prop $Entry 'after'
            if ($after) {
                $a = $Text.IndexOf([string]$after, [System.StringComparison]::Ordinal)
                if ($a -lt 0) { return , @() }
                if ($Text.IndexOf([string]$after, $a + 1, [System.StringComparison]::Ordinal) -ge 0) { return , @('AMBIGUOUS-ANCHOR') }
                $from = $a + ([string]$after).Length
            }
        }
        'regex'     { $pattern = [string](Get-Prop $Entry 'pattern' '') }
        default     { throw "unknown format '$fmt'" }
    }
    if (-not $pattern -or $pattern -notmatch '\(\?<v>') { throw 'pattern without a named group v' }
    $rx = [regex]::new($pattern, $opt)
    $found = @()
    $m = $rx.Match($Text, $from)
    while ($m.Success -and $m.Index -lt $to) {
        $g = $m.Groups['v']
        if ($g.Success -and ($g.Index + $g.Length) -le $to) {
            $found += , ([pscustomobject]@{ Index = $g.Index; Length = $g.Length; Value = $g.Value })
        }
        $m = $m.NextMatch()
    }
    return , $found
}

# ---------------------------------------------------------------- registry access (HKCU only)
function Split-RegTarget([string]$Target) {
    if ($Target -notmatch '^(?:HKCU|HKEY_CURRENT_USER)\\(.+)$') { throw 'only HKCU keys are allowed' }
    return $Matches[1]
}

function Read-RegValue([string]$Target, [string]$Name) {
    # returns $null (missing) or @{ Type; Value }
    $sub = Split-RegTarget $Target
    if ($script:TestRootFull) {
        $k = Get-Prop $script:MockRegistry ('HKCU\' + $sub)
        $v = Get-Prop $k $Name
        if ($null -eq $v) { return $null }
        return [pscustomobject]@{ Type = [string]$v.type; Value = $v.value }
    }
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($sub, $false)
    if ($null -eq $key) { return $null }
    try {
        if ($key.GetValueNames() -notcontains $Name) { return $null }
        return [pscustomobject]@{ Type = [string]$key.GetValueKind($Name); Value = $key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    } finally { $key.Close() }
}

function Write-RegDword([string]$Target, [string]$Name, [int]$Value) {
    $sub = Split-RegTarget $Target
    if ($script:TestRootFull) {
        $script:MockRegistry.PSObject.Properties['HKCU\' + $sub].Value.PSObject.Properties[$Name].Value.value = $Value
        [System.IO.File]::WriteAllText($script:MockRegistryPath, ($script:MockRegistry | ConvertTo-Json -Depth 6), $script:Utf8NoBom)
        return
    }
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($sub, $true)
    if ($null -eq $key) { throw 'registry key vanished' }
    try { $key.SetValue($Name, $Value, [Microsoft.Win32.RegistryValueKind]::DWord) } finally { $key.Close() }
}

function Save-RegOriginal([string]$StateDir, [string]$Target, [string]$Name, $Current) {
    # keeps the FIRST value ever seen for a registry value; never overwrites it
    $file = Join-Path $StateDir 'registry-originals.json'
    $map = [ordered]@{}
    if (Test-Path -LiteralPath $file) {
        $old = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        foreach ($p in $old.PSObject.Properties) { $map[$p.Name] = $p.Value }
    }
    $id = $Target + '\\' + $Name
    if ($map.Contains($id)) { return }
    $map[$id] = [ordered]@{ key = $Target; name = $Name; type = $Current.Type; value = $Current.Value; saved = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss') }
    [System.IO.File]::WriteAllText($file, ($map | ConvertTo-Json -Depth 5), $script:Utf8NoBom)
}

# ---------------------------------------------------------------- RTSS frame caps (through the admin task)
$gtMatchRoot = $PSScriptRoot
if ((Split-Path -Leaf $gtMatchRoot) -ieq 'scripts') {
    $p1 = Split-Path -Parent $gtMatchRoot
    if ((Split-Path -Leaf $p1) -ieq 'ControlCenter') { $gtMatchRoot = Split-Path -Parent $p1 }
}
$sysStateCandidates = @(
    (Join-Path $gtMatchRoot 'rtss-caps.json'),
    (Join-Path $gtMatchRoot 'SystemState\rtss-caps.json'),
    (Join-Path $gtMatchRoot 'SystemState\rtss\rtss-caps.json'),
    (Join-Path ([Environment]::GetFolderPath('CommonDocuments')) 'GameTools-System\rtss-caps.json')
)
$resolvedTable = $sysStateCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
$script:RtssTableFile = if ($resolvedTable) { $resolvedTable } else { Join-Path ([Environment]::GetFolderPath('CommonDocuments')) 'GameTools-System\rtss-caps.json' }
$script:RtssSysDir = Split-Path -Parent $script:RtssTableFile
$rtssRegDir = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\WOW6432Node\Unwinder\RTSS' -ErrorAction SilentlyContinue).InstallDir
$script:RtssProfDir = if ($rtssRegDir -and (Test-Path -LiteralPath $rtssRegDir)) { Join-Path $rtssRegDir 'Profiles' } else { Join-Path ${env:ProgramFiles(x86)} 'RivaTuner Statistics Server\Profiles' }
$script:RtssTask = 'GameTools-RtssCaps'

function Get-RtssPlan([string]$Chosen) {
    # Reads the cap table and the RTSS profiles (including Global + PassiveWait=0) and returns what
    # Set-RtssCaps.ps1 would do for this profile. $null: RTSS caps are not set up on this PC.
    $tableFile = $script:RtssTableFile
    if (-not (Test-Path -LiteralPath $tableFile -PathType Leaf)) { return $null }
    if (-not (Test-Path -LiteralPath $script:RtssProfDir -PathType Container)) { return $null }
    $table = Get-Content -LiteralPath $tableFile -Raw | ConvertFrom-Json
    $plan = New-Object System.Collections.ArrayList

    # 1. Check RTSS Global fallback VRR cap (230 / 460 / 116) & PassiveWait=0 precision timing
    $globalWant = switch ($Chosen) { 'FHD480' { 460 } 'TV120' { 116 } default { 230 } }
    $globalKnown = @(0, 116, 117, 120, 230, 236, 237, 240, 460, 470, 472, 477, 480)
    $globalPath = Join-Path $script:RtssProfDir 'Global'
    if (Test-Path -LiteralPath $globalPath -PathType Leaf) {
        $gItem = [pscustomobject]@{ Name = 'Global'; Game = 'RTSS Global Fallback (All Unlisted Games)'; Old = $null; New = [string]$globalWant; Status = 'unreadable' }
        [void]$plan.Add($gItem)
        try {
            $gText = [System.IO.File]::ReadAllText($globalPath, $script:Latin1)
            $gSec = [regex]::Match($gText, '(?ms)^\[Framerate\][ \t]*\r?\n(?<body>.*?)(?=^\[|\z)')
            if ($gSec.Success) {
                $gm = [regex]::Matches($gSec.Groups['body'].Value, '(?m)^Limit=(?<v>[0-9]{1,5})[ \t]*\r?$')
                $gpw = [regex]::Match($gSec.Groups['body'].Value, '(?m)^PassiveWait=(?<v>[0-9]+)[ \t]*\r?$')
                if ($gm.Count -eq 1) {
                    $gItem.Old = $gm[0].Groups['v'].Value
                    $pwNeedsFix = $gpw.Success -and ([int]$gpw.Groups['v'].Value -ne 0)
                    if ([regex]::IsMatch($gText, '(?m)^EnableHooking=0[ \t]*\r?$')) { $gItem.Status = 'excluded' }
                    elseif (([int]$gItem.Old -eq $globalWant) -and (-not $pwNeedsFix)) { $gItem.Status = 'correct' }
                    elseif ($globalKnown -notcontains [int]$gItem.Old) { $gItem.Status = 'customised' }
                    else { $gItem.Status = 'change' }
                }
            }
        } catch { }
    }

    # 2. Check per-game profiles & PassiveWait=0
    foreach ($c in @($table.caps)) {
        $file = [string]$c.file
        $want = [string](Get-Prop $c.limits $Chosen '')
        $item = [pscustomobject]@{ Name = ($file -replace '\.cfg$', ''); Game = [string]$c.game; Old = $null; New = $want; Status = 'unreadable' }
        [void]$plan.Add($item)
        if ($want -notmatch '^[0-9]{1,4}$') { continue }
        $known = @()
        foreach ($n in $script:ProfileNames) { $x = [string](Get-Prop $c.limits $n ''); if ($x -match '^[0-9]{1,4}$') { $known += [int]$x } }
        foreach ($x in @(Get-Prop $c 'alsoKnown' @())) { if (([string]$x) -match '^[0-9]{1,4}$') { $known += [int]$x } }
        $path = Join-Path $script:RtssProfDir $file
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { $item.Status = 'create'; continue }
        try { $text = [System.IO.File]::ReadAllText($path, $script:Latin1) } catch { continue }
        $section = [regex]::Match($text, '(?ms)^\[Framerate\][ \t]*\r?\n(?<body>.*?)(?=^\[|\z)')
        if (-not $section.Success) { continue }
        $m = [regex]::Matches($section.Groups['body'].Value, '(?m)^Limit=(?<v>[0-9]{1,5})[ \t]*\r?$')
        $pw = [regex]::Match($section.Groups['body'].Value, '(?m)^PassiveWait=(?<v>[0-9]+)[ \t]*\r?$')
        if ($m.Count -ne 1) { continue }
        $item.Old = $m[0].Groups['v'].Value
        $pwFix = $pw.Success -and ([int]$pw.Groups['v'].Value -ne 0)
        if ([regex]::IsMatch($text, '(?m)^EnableHooking=0[ \t]*\r?$')) { $item.Status = 'excluded'; continue }
        if (([int]$item.Old -eq [int]$want) -and (-not $pwFix)) { $item.Status = 'correct' }
        elseif (([int]$item.Old -ne [int]$want) -and ($known -notcontains [int]$item.Old)) { $item.Status = 'customised' }
        else { $item.Status = 'change' }
    }
    return , $plan
}

function Start-RtssTask([string]$Chosen) {
    # Starts the scheduled task with the profile name as its only argument. Returns $null, or the reason it failed.
    try {
        $svc = New-Object -ComObject Schedule.Service
        $svc.Connect()
        $task = $svc.GetFolder('\').GetTask($script:RtssTask)
        [void]$task.Run($Chosen)
        return $null
    } catch {
        return ('the scheduled task ' + $script:RtssTask + ' could not be started: ' + $_.Exception.Message)
    }
}

function Invoke-RtssStep([string]$Chosen) {
    if ($NoRtss) { return }
    if ($script:TestRootFull) { return }
    $plan = $null
    try { $plan = Get-RtssPlan $Chosen }
    catch { Out-Line ''; Out-Line ('RTSS FRAME CAPS: the cap table could not be read (' + $_.Exception.Message + '). Left as they are.') 'Yellow'; return }
    if ($null -eq $plan) { $script:RtssNote = 'not set up'; return }
    $todo = @($plan | Where-Object { $_.Status -eq 'change' -or $_.Status -eq 'create' })
    $script:RtssTodo = $todo.Count
    $script:RtssNote = '{0} correct' -f @($plan | Where-Object { $_.Status -eq 'correct' }).Count
    $problem = $null
    if ($todo.Count -gt 0 -and -not $WhatIf) {
        $problem = Start-RtssTask $Chosen
        if (-not $problem) {
            $deadline = (Get-Date).AddSeconds(20)
            $left = $todo
            do {
                Start-Sleep -Milliseconds 300
                try { $left = @(Get-RtssPlan $Chosen | Where-Object { $_.Status -eq 'change' -or $_.Status -eq 'create' }) } catch { }
            } while ($left.Count -gt 0 -and (Get-Date) -lt $deadline)
            if ($left.Count -gt 0) {
                $problem = 'the admin task did not finish within 20 seconds ({0} of {1} still open); see {2}\rtss-caps.log' -f $left.Count, $todo.Count, $script:RtssSysDir
            }
        }
    }
    $verb = 'CHANGED'
    if ($WhatIf) { $verb = 'WOULD CHANGE' } elseif ($problem) { $verb = 'NOT CHANGED' }
    $color = 'Green'; if ($problem) { $color = 'Yellow' }
    Out-Line ''
    Out-Line ('RTSS FRAME CAPS  {0}: {1}   already correct: {2}' -f $verb, $todo.Count, @($plan | Where-Object { $_.Status -eq 'correct' }).Count) $color
    foreach ($i in $todo) {
        if ($i.Status -eq 'create') { Out-Line ('  {0} ({1}): new RTSS profile, limit {2}' -f $i.Name, $i.Game, $i.New) }
        else { Out-Line ('  {0} ({1}): limit {2} -> {3}' -f $i.Name, $i.Game, $i.Old, $i.New) }
    }
    foreach ($i in @($plan | Where-Object { $_.Status -eq 'customised' })) { Out-Line ('  {0}: limit {1} is customised, left alone (table value would be {2})' -f $i.Name, $i.Old, $i.New) }
    foreach ($i in @($plan | Where-Object { $_.Status -eq 'excluded' })) { Out-Line ('  {0}: RTSS is switched off for this game in its profile, left alone' -f $i.Name) }
    foreach ($i in @($plan | Where-Object { $_.Status -eq 'unreadable' })) { Out-Line ('  {0}: profile or table value not readable, left alone' -f $i.Name) }
    if ($problem) { Out-Line ('  Not applied: ' + $problem) 'Yellow' }
}

function Invoke-CompanionDisplaySync([string]$Chosen) {
    if ($script:TestRootFull) { return }
    # 1. Sync Lossless Scaling Adaptive LSFG3 target FPS (230 on 4K240, 460 on FHD480, 116 on TV120)
    $lsTarget = switch ($Chosen) { '4K240' { '230' } 'FHD480' { '460' } 'TV120' { '116' } default { $null } }
    if ($lsTarget) {
        $lsPath = Join-Path $env:LOCALAPPDATA 'Lossless Scaling\Settings.xml'
        $lsRunning = [bool](Get-Process -Name 'Lossless' -ErrorAction SilentlyContinue)
        if ((Test-Path -LiteralPath $lsPath -PathType Leaf) -and (-not $lsRunning)) {
            try {
                $lsRaw = [System.IO.File]::ReadAllText($lsPath, $script:Utf8NoBom)
                $lsNew = [regex]::Replace($lsRaw, '<LSFG3Target>(?:230|460|116)</LSFG3Target>', "<LSFG3Target>$lsTarget</LSFG3Target>")
                if ($lsNew -cne $lsRaw) {
                    if (-not $WhatIf) { [System.IO.File]::WriteAllText($lsPath, $lsNew, $script:Utf8NoBom) }
                    Out-Line ("LOSSLESS SCALING  {0}: Adaptive LSFG3 target -> {1} FPS" -f $(if ($WhatIf) { 'WOULD CHANGE' } else { 'CHANGED' }), $lsTarget) 'Green'
                }
            } catch { }
        }
    }
    # 2. Sync MPC Video Renderer peak HDR luminance from configured hdr-nits-config.json / pc-profile.json (default 1200 / 500 / 800 nits)
    $nitsDesk4k = 1200; $nitsDesk480 = 500; $nitsTv = 800
    $hdrCfgCand = Join-Path $gtMatchRoot 'hdr-nits-config.json'
    if (Test-Path -LiteralPath $hdrCfgCand -PathType Leaf) {
        try {
            $hc = Get-Content -LiteralPath $hdrCfgCand -Raw | ConvertFrom-Json
            if ($hc.Desk32PeakNits -gt 100) { $nitsDesk4k = [int]$hc.Desk32PeakNits }
            if ($hc.Desk480PeakNits -gt 100) { $nitsDesk480 = [int]$hc.Desk480PeakNits }
            if ($hc.Tv48PeakNits -gt 100) { $nitsTv = [int]$hc.Tv48PeakNits }
        } catch { }
    }
    $vrNits = if ($Chosen -eq 'TV120') { $nitsTv } elseif ($Chosen -eq 'FHD480') { $nitsDesk480 } else { $nitsDesk4k }
    $vrReg = 'HKCU:\Software\MPC-BE Filters\MPC Video Renderer'
    if (Test-Path -LiteralPath $vrReg) {
        try {
            $curNits = (Get-ItemProperty -LiteralPath $vrReg -Name 'HdrDisplayNits' -ErrorAction SilentlyContinue).HdrDisplayNits
            if ($curNits -ne $vrNits) {
                if (-not $WhatIf) { Set-ItemProperty -LiteralPath $vrReg -Name 'HdrDisplayNits' -Value $vrNits -Type DWord }
                Out-Line ("MPC VIDEO RENDERER  {0}: HdrDisplayNits {1} -> {2} nits" -f $(if ($WhatIf) { 'WOULD CHANGE' } else { 'CHANGED' }), $curNits, $vrNits) 'Green'
            }
        } catch { }
    }
}

# ---------------------------------------------------------------- main
function Invoke-Main {
    $scriptDir = $PSScriptRoot
    if (-not $scriptDir) { $scriptDir = Split-Path -Parent $MyInvocation.ScriptName }
    $stateDir = $scriptDir
    if ($TestRoot) {
        $script:TestRootFull = (Resolve-Path -LiteralPath $TestRoot).ProviderPath.TrimEnd('\')
        $stateDir = Join-Path $script:TestRootFull 'state'
        if (-not (Test-Path -LiteralPath $stateDir)) { [void](New-Item -ItemType Directory -Path $stateDir) }
        $script:MockRegistryPath = Join-Path $script:TestRootFull 'registry.json'
        if (Test-Path -LiteralPath $script:MockRegistryPath) { $script:MockRegistry = Get-Content -LiteralPath $script:MockRegistryPath -Raw | ConvertFrom-Json }
        else { $script:MockRegistry = [pscustomobject]@{} }
    }
    $cfgFile = $ConfigPath
    if (-not $cfgFile) { $cfgFile = Join-Path $scriptDir 'display_profiles.json' }
    $logFile = Join-Path $stateDir 'display-tool.log'

    Out-Line ('Match games to monitor mode   ' + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) 'Cyan'

    if (-not (Test-Path -LiteralPath $cfgFile -PathType Leaf)) { Out-Line "ERROR: display_profiles.json not found next to the script. Nothing changed." 'Red'; return 1 }
    try { $cfg = Get-Content -LiteralPath $cfgFile -Raw | ConvertFrom-Json }
    catch { Out-Line ("ERROR: display_profiles.json cannot be read: " + $_.Exception.Message + " Nothing changed.") 'Red'; return 1 }
    $entries = @($cfg.entries)

    # ---- which profile
    $mode = Get-ActiveDisplayMode
    $modeText = 'unknown'
    if ($mode) { $modeText = '{0}x{1} @ {2} Hz ({3})' -f $mode.Width, $mode.Height, $mode.Hz, $mode.Source }
    $detected = Select-ProfileForMode $mode
    $chosen = $null
    foreach ($n in $script:ProfileNames) { if ($n -ieq $Profile) { $chosen = $n } }
    if ($Profile -ieq 'auto') {
        $chosen = $detected
        if (-not $chosen) {
            Out-Line "Active display mode: $modeText"
            if (-not $mode) { Out-Line 'The active display mode could not be read, so no profile was chosen. Nothing changed.' 'Yellow' }
            else { Out-Line 'This mode matches none of the profiles (FHD480: 1920x1080 at 360 Hz or more; 4K240: 3840x2160 at 200 Hz or more; TV120: 3840x2160 at 100-144 Hz). Nothing changed.' 'Yellow' }
            Out-Line 'To force a profile: Match-GamesToDisplay.ps1 -Profile 4K240 | FHD480 | TV120'
            if (-not $WhatIf) { Add-ToolLog $logFile (('{0}  display {1}: fits no profile, nothing changed' -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), $modeText) + "`r`n`r`n") }
            return 2
        }
        Out-Line "Active display mode: $modeText  ->  profile $chosen (auto)"
    } else {
        Out-Line "Active display mode: $modeText  ->  profile $chosen (chosen by parameter)"
        if ($detected -and $detected -ne $chosen) { Out-Line "Note: the active mode looks like $detected, but $chosen was requested." 'Yellow' }
    }
    $pv = Get-Prop $cfg.profiles $chosen
    if ($pv) { Out-Line ('Profile {0}: {1}x{2}, {3} Hz, FPS cap {4}' -f $chosen, $pv.width, $pv.height, $pv.refresh, $pv.fpsCap) }
    if ($WhatIf) { Out-Line 'WHATIF: nothing is written.' 'Yellow' }
    if ($script:TestRootFull) { Out-Line 'TEST RUN on copies (TestRoot).' 'Yellow' }

    # ---- running processes
    $running = @{}
    try { foreach ($p in Get-Process) { $running[$p.ProcessName.ToLowerInvariant()] = $true } } catch { }
    foreach ($s in $SimulateRunning) { if ($s) { $running[$s.ToLowerInvariant()] = $true } }

    # ---- pass 1: evaluate every entry
    $results = New-Object System.Collections.ArrayList
    foreach ($e in $entries) {
        $r = [pscustomobject]@{ Game = [string]$e.game; Key = [string]$e.key; Kind = [string](Get-Prop $e 'kind' ''); Target = [string]$e.target
            Status = ''; Reason = ''; Old = $null; New = $null; Path = $null; IsRegistry = $false; Entry = $e; Edit = $null; RegCurrent = $null }
        $label = Get-Prop $e 'section'
        if ($label) { $r.Key = '[' + $label + '] ' + $r.Key }
        [void]$results.Add($r)
        try {
            if (-not [bool](Get-Prop $e 'enabled' $true)) {
                $r.Status = 'skipped'; $r.Reason = 'disabled in display_profiles.json'
                continue
            }
            $new = Get-Prop $e.values $chosen
            if ($null -eq $new) { $r.Status = 'skipped'; $r.Reason = "no value for profile $chosen"; continue }
            $new = [string]$new
            if ($new -notmatch '^[\x20-\x7E]*$' -or $new -match '["<>]') { $r.Status = 'skipped'; $r.Reason = 'profile value contains characters this tool does not write'; continue }
            $known = @(); foreach ($n in $script:ProfileNames) { $x = Get-Prop $e.values $n; if ($null -ne $x) { $known += [string]$x } }
            foreach ($x in @(Get-Prop $e 'alsoKnown' @())) { $known += [string]$x }
            $r.New = $new

            $procHit = $null
            foreach ($pn in @(Get-Prop $e 'process' @())) { if ($pn -and $running.ContainsKey(([string]$pn).ToLowerInvariant())) { $procHit = [string]$pn } }
            if ($procHit) { $r.Status = 'skipped'; $r.Reason = "game is running ($procHit)"; continue }

            if ([string]$e.format -eq 'registry') {
                $r.IsRegistry = $true
                $cur = Read-RegValue ([string]$e.target) ([string]$e.key)
                if ($null -eq $cur) { $r.Status = 'skipped'; $r.Reason = 'target not found'; continue }
                if ($cur.Type -ne 'DWord') { $r.Status = 'skipped'; $r.Reason = "registry value has type $($cur.Type), expected DWord"; continue }
                if ($new -notmatch '^[0-9]{1,9}$') { $r.Status = 'skipped'; $r.Reason = 'profile value is not a number'; continue }
                $r.RegCurrent = $cur
                $r.Old = [string]$cur.Value
            } else {
                $real = Resolve-TargetFile ([string]$e.target)
                $path = Get-EffectivePath $real
                $r.Path = $path
                if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { $r.Status = 'skipped'; $r.Reason = 'target not found'; continue }
                if (-not $script:TestRootFull) {
                    $linkProblem = Test-PathLeadsToD $path
                    if ($linkProblem) { $r.Status = 'skipped'; $r.Reason = $linkProblem; continue }
                }
                $st = Get-FileState $path
                if ($null -eq $st.Text) { $r.Status = 'skipped'; $r.Reason = $st.Problem; continue }
                $hits = Find-ValueInText $st.Text $e
                if ($hits.Count -eq 1 -and $hits[0] -is [string]) { $r.Status = 'skipped'; $r.Reason = 'section or anchor found more than once (ambiguous)'; continue }
                if ($hits.Count -eq 0) { $r.Status = 'skipped'; $r.Reason = 'key not found in file'; continue }
                if ($hits.Count -gt 1) { $r.Status = 'skipped'; $r.Reason = "key found $($hits.Count) times (ambiguous)"; continue }
                $r.Old = [string]$hits[0].Value
                $r.Edit = [pscustomobject]@{ Index = $hits[0].Index; Length = $hits[0].Length; New = $new; Result = $r }
                if ($st.Problem -and $r.Old -cne $new) { $r.Status = 'skipped'; $r.Reason = $st.Problem; continue }
            }

            if ($r.Old -ceq $new) { $r.Status = 'correct'; continue }
            if ($known -cnotcontains $r.Old) { $r.Status = 'customised'; $r.Reason = 'customised, left alone'; continue }
            $r.Status = 'change'
            if (-not $r.IsRegistry) { [void]$st.Edits.Add($r.Edit) }
        } catch {
            $r.Status = 'skipped'; $r.Reason = $_.Exception.Message
        }
    }

    # ---- pass 2: apply
    $backupsMade = 0
    if (-not $WhatIf) {
        foreach ($st in @($script:FileCache.Values)) {
            if ($st.Edits.Count -eq 0) { continue }
            $edits = @($st.Edits | Sort-Object -Property Index)
            try {
                for ($i = 1; $i -lt $edits.Count; $i++) {
                    if ($edits[$i].Index -lt ($edits[$i - 1].Index + $edits[$i - 1].Length)) { throw 'two entries point at the same text' }
                }
                $text = $st.Text
                for ($i = $edits.Count - 1; $i -ge 0; $i--) {
                    $text = $text.Substring(0, $edits[$i].Index) + $edits[$i].New + $text.Substring($edits[$i].Index + $edits[$i].Length)
                }
                $body = $script:Latin1.GetBytes($text)
                $newBytes = New-Object byte[] ($st.Bom + $body.Length)
                [Array]::Copy($st.Bytes, 0, $newBytes, 0, $st.Bom)
                [Array]::Copy($body, 0, $newBytes, $st.Bom, $body.Length)

                # the file must still be what was analysed
                $now = [System.IO.File]::ReadAllBytes($st.Path)
                if (-not (Test-BytesEqual $now $st.Bytes)) { throw 'file changed while the tool was running' }

                $bak = $st.Path + $script:BackupSuffix
                if (-not $NoBackup -and -not (Test-Path -LiteralPath $bak)) {
                    [System.IO.File]::Copy($st.Path, $bak, $false)
                    $chk = [System.IO.File]::ReadAllBytes($bak)
                    if (-not (Test-BytesEqual $chk $st.Bytes)) { throw 'backup copy could not be verified' }
                    $backupsMade++
                }
                [System.IO.File]::WriteAllBytes($st.Path, $newBytes)
                $verify = [System.IO.File]::ReadAllBytes($st.Path)
                if (-not (Test-BytesEqual $verify $newBytes)) {
                    [System.IO.File]::WriteAllBytes($st.Path, $st.Bytes)
                    throw 'written file could not be verified, original content restored'
                }
                foreach ($ed in $edits) { $ed.Result.Status = 'changed' }
            } catch {
                foreach ($ed in $edits) { $ed.Result.Status = 'skipped'; $ed.Result.Reason = 'not written: ' + $_.Exception.Message }
            }
        }
        foreach ($r in $results) {
            if ($r.Status -ne 'change' -or -not $r.IsRegistry) { continue }
            try {
                Save-RegOriginal $stateDir $r.Target ([string]$r.Entry.key) $r.RegCurrent
                Write-RegDword $r.Target ([string]$r.Entry.key) ([int]$r.New)
                $back = Read-RegValue $r.Target ([string]$r.Entry.key)
                if ($null -eq $back -or [string]$back.Value -cne $r.New) { throw 'value could not be verified after writing' }
                $r.Status = 'changed'
            } catch {
                $r.Status = 'skipped'; $r.Reason = 'not written: ' + $_.Exception.Message
            }
        }
    }

    # ---- summary
    $verb = 'CHANGED'; $want = 'changed'
    if ($WhatIf) { $verb = 'WOULD CHANGE'; $want = 'change' }
    $changed = @($results | Where-Object { $_.Status -eq $want })
    $correct = @($results | Where-Object { $_.Status -eq 'correct' })
    $custom = @($results | Where-Object { $_.Status -eq 'customised' })
    $skipped = @($results | Where-Object { $_.Status -eq 'skipped' })

    Out-Line ''
    Out-Line ("{0}: {1}" -f $verb, $changed.Count) 'Green'
    foreach ($r in $changed) {
        $where = $r.Target
        if ($r.Path) { $where = $r.Path }
        Out-Line ('  {0}: {1}   {2} -> {3}   [{4}]' -f $r.Game, $r.Key, $r.Old, $r.New, $where)
    }
    Out-Line ("ALREADY CORRECT: {0}" -f $correct.Count) 'Green'
    if ($correct.Count -gt 0) {
        $names = @($correct | Group-Object -Property Game | ForEach-Object { '{0} ({1})' -f $_.Name, $_.Count })
        Out-Line ('  ' + ($names -join ', '))
    }
    Out-Line ("CUSTOMISED, LEFT ALONE: {0}" -f $custom.Count) 'Yellow'
    foreach ($r in $custom) { Out-Line ('  {0}: {1} = {2}   (profile value would be {3})' -f $r.Game, $r.Key, $r.Old, $r.New) }
    Out-Line ("SKIPPED: {0}" -f $skipped.Count) 'Yellow'
    foreach ($g in @($skipped | Group-Object -Property Game, Reason)) {
        $first = $g.Group[0]
        if ($g.Count -eq 1) { Out-Line ('  {0}: {1} - {2}' -f $first.Game, $first.Key, $first.Reason) }
        else { Out-Line ('  {0}: {1} settings - {2}' -f $first.Game, $g.Count, $first.Reason) }
    }
    if (-not $WhatIf) {
        if ($backupsMade -gt 0) { Out-Line ("Backups made now: {0} file(s) named <name>{1}" -f $backupsMade, $script:BackupSuffix) }
    }
    Invoke-RtssStep $chosen
    Invoke-CompanionDisplaySync $chosen
    $notes = @(Get-Prop $cfg 'followsDesktop' @()) + @(Get-Prop $cfg 'manualSteps' @())
    if ($notes.Count -gt 0) {
        Out-Line ''
        Out-Line 'NOT HANDLED BY THIS TOOL:'
        foreach ($n in $notes) { Out-Line ('  - ' + [string]$n) }
    }
    Out-Line ''
    Out-Line ('Undo: every change is listed above with file, old and new value (also in display-tool.log). Where a "<name>{0}" copy exists it can be copied back over its file; registry originals are in registry-originals.json; RTSS limits: run this tool again in the other monitor mode, or see rtss-caps.log in {1}.' -f $script:BackupSuffix, $script:RtssSysDir)

    if (-not $WhatIf) {
        $notWritten = @($skipped | Where-Object { $_.Reason -like 'not written*' }).Count
        if ($changed.Count -eq 0 -and $script:RtssTodo -eq 0 -and $notWritten -eq 0) {
            # nothing happened: one line is enough
            $how = 'chosen by parameter'; if ($Profile -ieq 'auto') { $how = 'auto' }
            Add-ToolLog $logFile (('{0}  profile {1} ({2}), display {3}: nothing to change ({4} correct, {5} customised, {6} skipped; RTSS limits: {7})' -f (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'), $chosen, $how, $modeText, $correct.Count, $custom.Count, $skipped.Count, $script:RtssNote) + "`r`n`r`n")
        } else {
            Add-ToolLog $logFile (($script:Lines -join "`r`n") + "`r`n`r`n")
        }
    }
    if ($PassThru) {
        $results | ForEach-Object { [pscustomobject]@{ Game = $_.Game; Key = $_.Key; Kind = $_.Kind; Target = $_.Target; Path = $_.Path; Status = $_.Status; Reason = $_.Reason; Old = $_.Old; New = $_.New } }
    }
    return 0
}

$exitCode = 1
try {
    $out = @(Invoke-Main)
    $exitCode = [int]$out[$out.Count - 1]
    if ($PassThru -and $out.Count -gt 1) { $out[0..($out.Count - 2)] }
} catch {
    Write-Host ('ERROR: ' + $_.Exception.Message + '  Nothing further was changed.') -ForegroundColor Red
    $exitCode = 1
} finally {
    if ($PauseAtEnd) {
        Write-Host ''
        Write-Host 'Press any key to close this window ...'
        try { [void][System.Console]::ReadKey($true) } catch { try { [void](Read-Host) } catch { } }
    }
}
exit $exitCode
