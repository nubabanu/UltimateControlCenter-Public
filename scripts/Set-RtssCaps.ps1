<#
.SYNOPSIS
    Sets the RTSS frame-rate limit (Global + per-game profiles) and PassiveWait=0 precision pacing for ANY active display refresh rate.

.DESCRIPTION
    Universal drive-letter-free ($PSScriptRoot) RTSS VRR Frame-Pacing Synchronizer for Ultimate Control Center.
    Works on any PC, any resolution (1080p, 1440p, Ultrawide, 4K), and any refresh rate (60..540+ Hz).
    Invoked without UAC prompts via the scheduled task "GameTools-RtssCaps" (or elevated installer).

    Modes:
      - auto (default): detects active display mode -> 4K240 (230), FHD480 (460), TV120 (116), or VRR_<Hz>HZ (universal formula).
      - Explicit: 4K240 | FHD480 | TV120 | VRR_<50..1000>HZ | UNCAPPED_SAFE | UNCAPPED_ALL | CUSTOM_<1..1000>FPS.
    A 64 Hz VRR mode requires confirmation from the active physical display path.
    Use CUSTOM_64FPS for an intentional fixed cap independent of the display.
    Only confirmed writes are remembered, separately for Global and each profile.
    In the protected LastAppliedV1 key, DWORD -1 (0xffffffff) pins an existing
    limit. Remove its entry to re-evaluate the profile against legacy presets.
#>
param(
    [string]$Mode = 'auto',
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$SysDir = $PSScriptRoot
if (-not $SysDir) { $SysDir = Split-Path -Parent $MyInvocation.MyCommand.Path }

$rtssReg = $null
try { $rtssReg = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\WOW6432Node\Unwinder\RTSS' -ErrorAction SilentlyContinue).InstallDir } catch { }
$RtssDir = if ($rtssReg -and (Test-Path -LiteralPath $rtssReg)) { $rtssReg } else { Join-Path ${env:ProgramFiles(x86)} 'RivaTuner Statistics Server' }
$RequireElevation = $true

$ProfDir = Join-Path $RtssDir 'Profiles'
$LocalTableFile = Join-Path $SysDir 'rtss-caps.json'
$SourcePtrFile = Join-Path $SysDir 'rtss-source-path.txt'
$StateSubKey = 'SOFTWARE\UltimateControlCenter\RtssCaps\LastAppliedV1'
$LogFile = Join-Path $SysDir 'rtss-caps.log'
$ModeNames = @('4K240', 'FHD480', 'TV120')
# Legacy first-run defaults only. A common frame rate alone is not evidence
# that UCC set it, and per-game profiles have their own migration values.
$StandardGlobalKnown = @(0, 116, 230, 460)
$Latin1 = [System.Text.Encoding]::GetEncoding(28591)
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$Multi = [System.Text.RegularExpressions.RegexOptions]::Multiline
$Lines = New-Object System.Collections.Generic.List[string]

function Say([string]$Text) { $script:Lines.Add($Text); Write-Output $Text }

function Write-Log {
    if ($WhatIf) { return }
    try {
        $stamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        $text = ($script:Lines | ForEach-Object { $stamp + '  ' + $_ }) -join "`r`n"
        if ((Test-Path -LiteralPath $LogFile) -and ((Get-Item -LiteralPath $LogFile).Length -gt 524288)) {
            $old = [System.IO.File]::ReadAllText($LogFile)
            [System.IO.File]::WriteAllText($LogFile, $old.Substring($old.Length - 262144), $Utf8NoBom)
        }
        [System.IO.File]::AppendAllText($LogFile, $text + "`r`n", $Utf8NoBom)
    } catch { }
}

function Stop-Run([int]$Code, [string]$Text) {
    Say $Text
    Write-Log
    exit $Code
}

function Get-UniversalVrrCap([int]$Hz) {
    if ($Hz -le 0) { return 230 }
    if ($Hz -lt 75) { return $Hz }
    if ($Hz -ge 119 -and $Hz -le 121) { return 116 }
    if ($Hz -ge 239 -and $Hz -le 241) { return 230 }
    if ($Hz -ge 479 -and $Hz -le 481) { return 460 }
    return [int][Math]::Round($Hz * (230.0 / 240.0))
}

function Resolve-GlobalCapForMode([string]$ChosenMode) {
    switch ($ChosenMode) {
        'FHD480'        { return 460 }
        'TV120'         { return 116 }
        '4K240'         { return 230 }
        'UNCAPPED_SAFE' { return 0 }
        'UNCAPPED_ALL'  { return 0 }
    }
    if ($ChosenMode -cmatch '^VRR_([0-9]{2,4})HZ$') {
        return (Get-UniversalVrrCap ([int]$Matches[1]))
    }
    if ($ChosenMode -cmatch '^CUSTOM_([0-9]{1,4})FPS$') {
        return [Math]::Min(1000, [Math]::Max(0, [int]$Matches[1]))
    }
    return 230
}

function Get-ActiveMode {
    try {
        if (-not ('GameToolsRtssNative.Mode' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace GameToolsRtssNative {
    public static class Mode {
        // QDC_ONLY_ACTIVE_PATHS, without virtual-mode indices. Only the primary
        // source (desktop origin) can corroborate EnumDisplaySettingsW(null).
        [StructLayout(LayoutKind.Explicit, Size = 72)]
        struct PathInfo {
            [FieldOffset(12)] public uint sourceIndex;
            [FieldOffset(48)] public uint numerator;
            [FieldOffset(52)] public uint denominator;
            [FieldOffset(60)] public int available;
        }
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        struct ModeInfo {
            [FieldOffset(0)] public uint type;
            [FieldOffset(16)] public uint width;
            [FieldOffset(20)] public uint height;
            [FieldOffset(28)] public int x;
            [FieldOffset(32)] public int y;
        }
        [DllImport("user32.dll")]
        static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")]
        static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] PathInfo[] pathInfo,
            ref uint modes, [Out] ModeInfo[] modeInfo, IntPtr topology);
        public static double PrimaryRate(int width, int height) {
            uint np, nm;
            if (GetDisplayConfigBufferSizes(2, out np, out nm) != 0 || np == 0 || nm == 0) return 0;
            PathInfo[] paths = new PathInfo[np];
            ModeInfo[] modes = new ModeInfo[nm];
            if (QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return 0;
            double rate = 0;
            for (int i = 0; i < np; i++) {
                PathInfo path = paths[i];
                if (path.sourceIndex >= nm) continue;
                ModeInfo source = modes[path.sourceIndex];
                if (source.type != 1 || source.x != 0 || source.y != 0 ||
                    source.width != width || source.height != height) continue;
                if (path.available == 0 || path.denominator == 0) return 0;
                double current = (double)path.numerator / path.denominator;
                if (current <= 0 || (rate > 0 && Math.Abs(rate-current) > 0.5)) return 0;
                rate = current;
            }
            return rate;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettingsW(string deviceName, int modeNum, IntPtr devMode);
        public static int[] Current() {
            IntPtr p = Marshal.AllocHGlobal(1024);
            try {
                for (int i = 0; i < 1024; i++) Marshal.WriteByte(p, i, 0);
                Marshal.WriteInt16(p, 68, (short)220);
                if (!EnumDisplaySettingsW(null, -1, p)) return null;
                return new int[] { Marshal.ReadInt32(p, 172), Marshal.ReadInt32(p, 176), Marshal.ReadInt32(p, 184) };
            } finally { Marshal.FreeHGlobal(p); }
        }
    }
}
'@
        }
        $m = [GameToolsRtssNative.Mode]::Current()
        if ($null -ne $m -and $m[0] -gt 0 -and $m[1] -gt 0 -and $m[2] -gt 1) { return $m }
    } catch { }
    return $null
}

function Select-ModeName($m) {
    if ($null -eq $m) { return $null }
    if ($m[0] -eq 1920 -and $m[1] -eq 1080 -and $m[2] -ge 360) { return 'FHD480' }
    if ($m[0] -eq 3840 -and $m[1] -eq 2160 -and $m[2] -ge 200) { return '4K240' }
    if ($m[0] -eq 3840 -and $m[1] -eq 2160 -and $m[2] -ge 100 -and $m[2] -le 144) { return 'TV120' }
    if ($m[2] -ge 50 -and $m[2] -le 1000) { return ('VRR_{0}HZ' -f $m[2]) }
    return $null
}

function Get-RtssPrimaryRate([int]$Width, [int]$Height) {
    return [GameToolsRtssNative.Mode]::PrimaryRate($Width, $Height)
}

function Test-RtssDisplayMode([string]$ChosenMode) {
    # A watcher also passes a detected token as an explicit task argument.
    # Never trust a transient Windows 64 Hz placeholder without corroboration.
    if ($ChosenMode -cnotmatch '^VRR_0*64HZ$') { return $true }
    try {
        $active = Get-ActiveMode
        if ($null -eq $active -or $active[2] -ne 64) { return $false }
        $rate = Get-RtssPrimaryRate $active[0] $active[1]
        return ($rate -ge 63.5 -and $rate -lt 64.5)
    } catch { return $false }
}

function Open-RtssState([bool]$ReadOnly) {
    # Both task bitnesses share the same admin-owned key. A preview never creates it.
    $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey(
        [Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        if ($ReadOnly) { return $machine.OpenSubKey($StateSubKey, $false) }
        return $machine.CreateSubKey($StateSubKey)
    } finally { $machine.Dispose() }
}

function Test-RtssManagedLimit($State, [string]$FileName, [int]$Limit, $Known) {
    # Once UCC has written a profile, an external change is a user override,
    # even when the new value happens to be another common preset.
    if ($null -ne $State) {
        $last = $State.GetValue($FileName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        if ($null -ne $last) {
            # DWORD -1 is an explicit pin. Invalid state also fails closed.
            return ($last -is [int] -and $last -ge 0 -and $last -le 1000 -and
                $State.GetValueKind($FileName) -eq [Microsoft.Win32.RegistryValueKind]::DWord -and $last -eq $Limit)
        }
    }
    # Migration only: never add the previous custom cap of *another* profile.
    return ($Known -contains $Limit)
}

function Get-Section([string]$Text, [string]$Name) {
    $heads = [regex]::Matches($Text, '^\[' + [regex]::Escape($Name) + '\][ \t]*\r?$', $Multi)
    if ($heads.Count -ne 1) { return $null }
    $from = $heads[0].Index + $heads[0].Length
    $to = $Text.Length
    $next = [regex]::new('^\[', $Multi).Match($Text, $from)
    if ($next.Success) { $to = $next.Index }
    return @($from, $to)
}

function Find-Value([string]$Text, [string]$Section, [string]$Key) {
    $range = Get-Section $Text $Section
    if ($null -eq $range) { return $null }
    $rx = [regex]::new('^' + [regex]::Escape($Key) + '=(?<v>[0-9]{1,5})[ \t]*\r?$', $Multi)
    $found = @()
    $m = $rx.Match($Text, $range[0])
    while ($m.Success -and $m.Index -lt $range[1]) { $found += , $m.Groups['v']; $m = $m.NextMatch() }
    if ($found.Count -ne 1) { return $null }
    return $found[0]
}

function Read-Profile([string]$Path) {
    $p = [pscustomobject]@{
        Bytes = $null; Text = $null; Limit = $null; LimitGroup = $null
        PassiveWait = $null; PassiveWaitGroup = $null; Problem = $null; Hooking = $true
    }
    try {
        $bytes = [System.IO.File]::ReadAllBytes($Path)
        if ($bytes.Length -gt 65536) { $p.Problem = 'file is larger than an RTSS profile'; return $p }
        if ([Array]::IndexOf($bytes, [byte]0) -ge 0) { $p.Problem = 'file is not plain text'; return $p }
        $p.Bytes = $bytes
        $p.Text = $Latin1.GetString($bytes)
        $g = Find-Value $p.Text 'Framerate' 'Limit'
        if ($null -eq $g) { $p.Problem = 'no single Limit= line in [Framerate]'; return $p }
        $p.LimitGroup = $g
        $p.Limit = [int]$g.Value
        $pw = Find-Value $p.Text 'Framerate' 'PassiveWait'
        if ($null -ne $pw) {
            $p.PassiveWaitGroup = $pw
            $p.PassiveWait = [int]$pw.Value
        }
        $d = Find-Value $p.Text 'Framerate' 'LimitDenominator'
        if ($null -ne $d -and [int]$d.Value -ne 1) { $p.Problem = 'fractional limit (LimitDenominator is not 1)'; return $p }
        $h = Find-Value $p.Text 'Hooking' 'EnableHooking'
        if ($null -ne $h -and [int]$h.Value -eq 0) { $p.Hooking = $false }
    } catch {
        $p.Problem = 'cannot read: ' + $_.Exception.Message
    }
    return $p
}

function Get-NewBytes($Prof, [int]$Limit, [int]$WantPassiveWait = 0) {
    $edits = @(, @($Prof.LimitGroup.Index, $Prof.LimitGroup.Length, [string]$Limit))
    if ($null -ne $Prof.PassiveWaitGroup -and $Prof.PassiveWait -ne $WantPassiveWait) {
        $edits += , @($Prof.PassiveWaitGroup.Index, $Prof.PassiveWaitGroup.Length, [string]$WantPassiveWait)
    }
    $range = Get-Section $Prof.Text 'Info'
    if ($null -ne $range) {
        $rx = [regex]::new('^Timestamp=(?<v>[^\r\n]*?)[ \t]*\r?$', $Multi)
        $m = $rx.Match($Prof.Text, $range[0])
        if ($m.Success -and $m.Index -lt $range[1] -and -not $m.NextMatch().Success) {
            $edits += , @($m.Groups['v'].Index, $m.Groups['v'].Length, (Get-Date).ToString('dd-MM-yyyy, HH:mm:ss'))
        }
    }
    $text = $Prof.Text
    foreach ($e in @($edits | Sort-Object -Property { $_[0] } -Descending)) {
        $text = $text.Substring(0, $e[0]) + $e[2] + $text.Substring($e[0] + $e[1])
    }
    return , $Latin1.GetBytes($text)
}

function Test-Same([byte[]]$A, [byte[]]$B) {
    if ($null -eq $A -or $null -eq $B -or $A.Length -ne $B.Length) { return $false }
    return ([System.Convert]::ToBase64String($A) -ceq [System.Convert]::ToBase64String($B))
}

function Write-ManagedProfile($State, [string]$Path, $Original, [byte[]]$Bytes, [int]$Limit) {
    if ($WhatIf -or $null -eq $State) { throw 'writable cap state is required' }
    if ($null -eq $Original) {
        $fs = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write)
        try { $fs.Write($Bytes, 0, $Bytes.Length) } finally { $fs.Close() }
    } else {
        if (-not (Test-Same ([IO.File]::ReadAllBytes($Path)) $Original.Bytes)) {
            throw 'file changed while this script was running'
        }
        [IO.File]::WriteAllBytes($Path, $Bytes)
    }
    try {
        $back = Read-Profile $Path
        if ($back.Problem -or $back.Limit -ne $Limit -or -not (Test-Same $back.Bytes $Bytes)) {
            throw 'written profile could not be verified'
        }
        $State.SetValue([IO.Path]::GetFileName($Path), $Limit, [Microsoft.Win32.RegistryValueKind]::DWord)
    } catch {
        # Restore only our own bytes. Never undo a concurrent RTSS or user edit.
        if (Test-Same ([IO.File]::ReadAllBytes($Path)) $Bytes) {
            if ($null -eq $Original) { [IO.File]::Delete($Path) }
            else { [IO.File]::WriteAllBytes($Path, $Original.Bytes) }
        }
        throw
    }
}

function Resolve-PerGameTarget($LimitsMap, [string]$ChosenMode, [int]$GlobalVrrCap) {
    if ($ChosenMode -ceq 'UNCAPPED_ALL') {
        return 0
    }
    $c240 = [int]$LimitsMap['4K240']
    $c480 = [int]$LimitsMap['FHD480']
    $c120 = [int]$LimitsMap['TV120']
    $maxPreset = [Math]::Max($c240, [Math]::Max($c480, $c120))
    if ($ChosenMode -ceq 'UNCAPPED_SAFE') {
        if ($maxPreset -gt 0 -and $maxPreset -lt 460) { return $maxPreset }
        return 0
    }
    if ($LimitsMap.ContainsKey($ChosenMode)) {
        return [int]$LimitsMap[$ChosenMode]
    }
    if ($GlobalVrrCap -eq 0) { return 0 }
    if ($c240 -eq 0 -and $c480 -eq 0) { return 0 }
    if ($maxPreset -gt 0 -and $maxPreset -lt 460) {
        return [Math]::Min($GlobalVrrCap, $maxPreset)
    }
    return $GlobalVrrCap
}

function Parse-ValidatedRows([string]$CandidateFile, [string]$ChosenMode, [int]$GlobalVrrCap) {
    $rawJson = Get-Content -LiteralPath $CandidateFile -Raw
    $table = $rawJson | ConvertFrom-Json
    if ([int]$table.schema -ne 1) { throw 'unknown schema' }
    $parsed = @()
    foreach ($c in @($table.caps)) {
        $file = [string]$c.file
        if ($file -cnotmatch '^[A-Za-z0-9][A-Za-z0-9 ._\-]{0,80}\.exe\.cfg$') { throw "profile name not allowed: $file" }
        $limits = @{}
        foreach ($n in $ModeNames) {
            $v = $c.limits.PSObject.Properties[$n]
            if ($null -eq $v -or ([string]$v.Value) -notmatch '^[0-9]{1,4}$') { throw "limit for $n missing or not a number in $file" }
            if ([int]$v.Value -gt 1000) { throw "limit above 1000 in $file" }
            $limits[$n] = [int]$v.Value
        }
        $known = @($limits.Values)
        $ak = $c.PSObject.Properties['alsoKnown']
        if ($null -ne $ak) {
            foreach ($x in @($ak.Value)) {
                if (([string]$x) -match '^[0-9]{1,4}$') { $known += [int]$x }
                else { throw "alsoKnown entry is not a number in $file" }
            }
        }
        $wantVal = Resolve-PerGameTarget -LimitsMap $limits -ChosenMode $ChosenMode -GlobalVrrCap $GlobalVrrCap
        $parsed += , ([pscustomobject]@{ File = $file; Game = [string]$c.game; Want = $wantVal; Known = $known })
    }
    if (@($parsed | Group-Object -Property File | Where-Object { $_.Count -gt 1 }).Count -gt 0) { throw 'a profile is listed twice' }
    return , $parsed
}

function Send-Reload {
    if (-not (Get-Process -Name 'RTSS' -ErrorAction SilentlyContinue)) { return 'RTSS is not running; nothing to notify' }
    if (-not [Environment]::Is64BitProcess) { return 'not a 64-bit PowerShell; running games keep their old limit until they are restarted' }
    $dll = Join-Path $RtssDir 'RTSSHooks64.dll'
    if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { return 'RTSSHooks64.dll not found; running games keep their old limit until they are restarted' }
    try {
        if (-not ('GameToolsRtssNative.Hooks' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace GameToolsRtssNative {
    public static class Hooks {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void VoidProc();
        public static string UpdateProfiles(string dllPath) {
            IntPtr h = LoadLibraryW(dllPath);
            if (h == IntPtr.Zero) return "library could not be loaded (error " + Marshal.GetLastWin32Error() + ")";
            IntPtr f = GetProcAddress(h, "UpdateProfiles");
            if (f == IntPtr.Zero) return "function UpdateProfiles not found";
            VoidProc call = (VoidProc)Marshal.GetDelegateForFunctionPointer(f, typeof(VoidProc));
            call();
            return "ok";
        }
    }
}
'@
        }
        $r = [GameToolsRtssNative.Hooks]::UpdateProfiles($dll)
        if ($r -eq 'ok') { return 'running games were told to reload their profile (RTSS UpdateProfiles)' }
        return 'reload signal failed: ' + $r + '; running games keep their old limit until they are restarted'
    } catch {
        return 'reload signal failed: ' + $_.Exception.Message + '; running games keep their old limit until they are restarted'
    }
}

# ------------------------------------------------------------------ arguments
if ($Mode -ceq '$(Arg0)') { $Mode = 'auto' }
if ($args.Count -gt 0) { Stop-Run 4 'Refused: unexpected extra arguments. Allowed: auto, 4K240, FHD480, TV120, VRR_<Hz>HZ, UNCAPPED_SAFE, UNCAPPED_ALL or CUSTOM_<N>FPS (and -WhatIf).' }
if ($Mode -cnotmatch '^(auto|4K240|FHD480|TV120|VRR_[0-9]{2,4}HZ|UNCAPPED_SAFE|UNCAPPED_ALL|CUSTOM_[0-9]{1,4}FPS)$') {
    $shown = ($Mode -replace '[^A-Za-z0-9_]', '?')
    if ($shown.Length -gt 28) { $shown = $shown.Substring(0, 28) }
    Stop-Run 4 ("Refused: unknown mode name '" + $shown + "'. Allowed: auto, 4K240, FHD480, TV120, VRR_<Hz>HZ, UNCAPPED_SAFE, UNCAPPED_ALL or CUSTOM_<N>FPS.")
}

$elevated = $false
try { $elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) } catch { }
if (-not $WhatIf -and $RequireElevation -and -not $elevated) {
    Stop-Run 3 'Not run: this needs admin rights. Start the scheduled task GameTools-RtssCaps instead, or add -WhatIf to only look.'
}

$chosen = $Mode
if ($Mode -ceq 'auto') {
    $m = Get-ActiveMode
    $chosen = Select-ModeName $m
    if (-not $chosen) {
        $t = 'unknown'
        if ($m) { $t = '{0}x{1} @ {2} Hz' -f $m[0], $m[1], $m[2] }
        Stop-Run 2 ("RTSS caps: the active display mode ($t) fits none of the profiles. Nothing changed.")
    }
}
if (-not (Test-RtssDisplayMode $chosen)) {
    Stop-Run 2 "RTSS caps: cannot confirm $chosen on the active display. Limits unchanged. Use CUSTOM_64FPS for an intentional fixed cap."
}
$globalWant = Resolve-GlobalCapForMode $chosen
$head = "RTSS caps for $chosen (Global VRR target = $globalWant FPS, PassiveWait = 0)"
if ($Mode -ceq 'auto') { $head += ' (auto)' }
if ($WhatIf) { $head += '  WHATIF: nothing is written' }
Say $head

# ------------------------------------------------------------------ table
if (-not (Test-Path -LiteralPath $ProfDir -PathType Container)) { Stop-Run 1 'RTSS profile folder not found. Nothing changed.' }

$rows = $null
if (Test-Path -LiteralPath $SourcePtrFile -PathType Leaf) {
    try {
        $extCandidate = ([System.IO.File]::ReadAllText($SourcePtrFile)).Trim()
        if ($extCandidate -and (Test-Path -LiteralPath $extCandidate -PathType Leaf)) {
            $rows = Parse-ValidatedRows -CandidateFile $extCandidate -ChosenMode $chosen -GlobalVrrCap $globalWant
            if (-not $WhatIf -and ($extCandidate -ine $LocalTableFile)) {
                try { Copy-Item -LiteralPath $extCandidate -Destination $LocalTableFile -Force } catch { }
            }
        }
    } catch {
        Say ('  note: external rtss-caps.json failed validation (' + $_.Exception.Message + '); falling back to local table.')
        $rows = $null
    }
}
if ($null -eq $rows) {
    if (-not (Test-Path -LiteralPath $LocalTableFile -PathType Leaf)) { Stop-Run 1 'rtss-caps.json not found next to the script. Nothing changed.' }
    try {
        $rows = Parse-ValidatedRows -CandidateFile $LocalTableFile -ChosenMode $chosen -GlobalVrrCap $globalWant
    } catch {
        Stop-Run 1 ('rtss-caps.json is not usable: ' + $_.Exception.Message + ' Nothing changed.')
    }
}

# ------------------------------------------------------------------ work: 1) Global fallback VRR cap + PassiveWait=0
try {
    $capState = Open-RtssState ([bool]$WhatIf)
    if (-not $WhatIf -and $null -eq $capState) { throw 'could not open the machine key' }
} catch {
    Stop-Run 1 ('RTSS caps: cannot read protected cap state. Limits unchanged. ' + $_.Exception.Message)
}
try {
$changed = 0; $created = 0; $correct = 0; $custom = 0; $failed = 0
$verb = 'changed'; if ($WhatIf) { $verb = 'would change' }
$verbNew = 'created'; if ($WhatIf) { $verbNew = 'would create' }

$globalPath = Join-Path $ProfDir 'Global'
$globalProf = $null
if (Test-Path -LiteralPath $globalPath -PathType Leaf) {
    try {
        $gp = Read-Profile $globalPath
        if (-not $gp.Problem -and $gp.Hooking) {
            $managed = Test-RtssManagedLimit $capState 'Global' $gp.Limit $StandardGlobalKnown
            $needGlobalLimit = $managed -and ($gp.Limit -ne $globalWant)
            $needGlobalPw = $managed -and ($null -ne $gp.PassiveWait) -and ($gp.PassiveWait -ne 0)
            if ($needGlobalLimit -or $needGlobalPw) {
                if (-not $WhatIf) {
                    $newG = Get-NewBytes $gp $globalWant 0
                    Write-ManagedProfile $capState $globalPath $gp $newG $globalWant
                }
                Say ("  {0}  Global: limit {1} -> {2} (PassiveWait {3} -> 0)" -f $verb, $gp.Limit, $globalWant, $(if ($null -ne $gp.PassiveWait) { $gp.PassiveWait } else { 0 }))
                $changed++
            } elseif ($gp.Limit -eq $globalWant) {
                $correct++
            } else {
                Say ("  customised  Global: limit is {0} (table value would be {1}), left alone" -f $gp.Limit, $globalWant)
                $custom++
            }
        }
        $globalProf = Read-Profile $globalPath
    } catch {
        Say ("  FAILED      Global: {0}" -f $_.Exception.Message)
        $failed++
    }
}

# ------------------------------------------------------------------ work: 2) Per-game profiles + PassiveWait=0
foreach ($r in $rows) {
    $path = Join-Path $ProfDir $r.File
    $name = $r.File.Substring(0, $r.File.Length - 4)
    try {
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $p = Read-Profile $path
            if ($p.Problem) { Say ("  left alone  {0}: {1}" -f $name, $p.Problem); $custom++; continue }
            if (-not $p.Hooking) { Say ("  left alone  {0}: RTSS is switched off for this game in its profile, a limit would have no effect" -f $name); $custom++; continue }
            $pwNeedsFix = ($null -ne $p.PassiveWait) -and ($p.PassiveWait -ne 0)
            if ($p.Limit -eq $r.Want -and -not $pwNeedsFix) { $correct++; continue }
            if (-not (Test-RtssManagedLimit $capState $r.File $p.Limit $r.Known)) { Say ("  customised  {0}: limit is {1} (table value would be {2}), left alone" -f $name, $p.Limit, $r.Want); $custom++; continue }
            if (-not $WhatIf) {
                $new = Get-NewBytes $p $r.Want 0
                Write-ManagedProfile $capState $path $p $new $r.Want
            }
            Say ("  {0}  {1}: limit {2} -> {3} (PassiveWait=0)" -f $verb, $name, $p.Limit, $r.Want)
            $changed++
        } else {
            if ($null -eq $globalProf) { $globalProf = Read-Profile $globalPath }
            if ($globalProf.Problem) { throw ('profile is missing and the Global profile cannot be used as a template: ' + $globalProf.Problem) }
            if (-not $globalProf.Hooking) { throw 'profile is missing and RTSS is switched off in the Global profile' }
            if (-not $WhatIf) {
                $new = Get-NewBytes $globalProf $r.Want 0
                Write-ManagedProfile $capState $path $null $new $r.Want
            }
            Say ("  {0}  {1}: new profile with limit {2} (copy of Global, PassiveWait=0)" -f $verbNew, $name, $r.Want)
            $created++
        }
    } catch {
        Say ("  FAILED      {0}: {1}" -f $name, $_.Exception.Message)
        $failed++
    }
}

} finally {
    if ($null -ne $capState) { $capState.Dispose() }
}

# ------------------------------------------------------------------ work: 3) Media player exclusions (stop RTSSHooks64.dll from hooking 10-bit HDR video swapchains)
$mediaExclusions = @(
    'mpv.exe.cfg',
    'vlc.exe.cfg',
    'mpc-hc64.exe.cfg',
    'mpc-hc.exe.cfg',
    'mpc-be64.exe.cfg',
    'kodi.exe.cfg',
    'PotPlayerMini64.exe.cfg',
    'JellyfinMediaPlayer.exe.cfg'
)
$mediaBody = "[Hooking]`r`nEnableHooking=0`r`n[OSD]`r`nEnableOSD=0`r`n[Framerate]`r`nLimit=0`r`n"
foreach ($mf in $mediaExclusions) {
    $mp = Join-Path $ProfDir $mf
    try {
        $needWrite = $true
        if (Test-Path -LiteralPath $mp -PathType Leaf) {
            $curTxt = $Latin1.GetString([System.IO.File]::ReadAllBytes($mp))
            if ($curTxt -match '(?m)^EnableHooking\s*=\s*0[ \t]*\r?$') { $needWrite = $false }
        }
        if ($needWrite) {
            if (-not $WhatIf) {
                [System.IO.File]::WriteAllBytes($mp, $Latin1.GetBytes($mediaBody))
            }
            Say ("  {0}  {1}: media-player exclusion (EnableHooking=0, EnableOSD=0, Limit=0)" -f $verbNew, $mf)
            $created++
        }
    } catch {
        Say ("  FAILED      {0}: {1}" -f $mf, $_.Exception.Message)
        $failed++
    }
}

$sum = "  result: {0} {1}, {2} {3}, {4} already correct, {5} left alone, {6} failed" -f $changed, $verb, $created, $verbNew, $correct, $custom, $failed
Say $sum
if (-not $WhatIf -and ($changed + $created) -gt 0) { Say ('  ' + (Send-Reload)) }
Write-Log
if ($failed -gt 0) { exit 1 }
exit 0
