<#
.SYNOPSIS
    Controls ASUS ROG Strix OLED XG32UCWMG internal hardware registers over DDC/CI (via signed ASUS dwc.exe)
    and optional per-monitor AMD ADL2 display white-point temperature (oled-color-temp.txt, e.g. 7500K crisp white):
      -Mode Game               : UniformBrightness=0 (1300-nit HDR), OuterDimming=0, GlobalDimming=0, ScreenDimming=0, Brightness=85, PowerIndicator=0, + optional ADL2 ColorTemp
      -Mode Desktop            : UniformBrightness=1 (SDR steady / HDR passthrough), OuterDimming=0, GlobalDimming=0, ScreenDimming=0, Brightness=85, PowerIndicator=1, + optional ADL2 ColorTemp
      -Mode Cinema             : Zero mid-playback flash — dims PowerIndicator=0 and ensures GlobalDimming=0 / ScreenDimming=0 (skip-if-unchanged)
      -Mode CoolWhite7500      : Saves 7500K to oled-color-temp.txt and applies on Desk OLED via AMD ADL2 (skips LG TV)
      -Mode ReferenceWhite6500 : Saves 6500K (D65 reference) to oled-color-temp.txt and applies on Desk OLED via AMD ADL2
      -Mode ProximityOn        : Hardware Neo Proximity Sensor ON (120 cm range, 10 min hardware auto-blank)
      -Mode ProximityOff       : Hardware Neo Proximity Sensor OFF (for watching movies from >1.2 m away)
      -Mode Status             : Reads live hardware register states from the monitor
#>
param(
    [ValidateSet('Game', 'Desktop', 'Cinema', 'CoolWhite7500', 'ReferenceWhite6500', 'ProximityOn', 'ProximityOff', 'Status')][string]$Mode = 'Status',
    [switch]$Async,
    [switch]$NoWindow,
    [switch]$WhatIf
)
$ErrorActionPreference = 'Continue'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$dwc = Join-Path $gt 'dwc\win-x64\dwc.exe'
$log = Join-Path $gt 'logs\oled-ddc.log'
$ctFile = Join-Path $gt 'oled-color-temp.txt'
if (-not (Test-Path -LiteralPath (Split-Path -Parent $log))) { New-Item -ItemType Directory -Path (Split-Path -Parent $log) -Force | Out-Null }

if ($Async -and -not $WhatIf) {
    $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    Start-Process -FilePath $ps -WindowStyle Hidden -ArgumentList @('-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-Mode', $Mode, '-NoWindow') | Out-Null
    Write-Host ("  oled ddc      XG32UCWMG switching to {0} profile in background" -f $Mode) -ForegroundColor DarkGray
    exit 0
}

function Get-Ddc([string]$prop) {
    if (-not (Test-Path -LiteralPath $dwc)) { return $null }
    $o = (& $dwc get $prop 2>&1 | Out-String).Trim()
    Start-Sleep -Milliseconds 180
    if ($o -match 'Monitor\s+\d+:\s*(\d+)') { return [int]$Matches[1] }
    return $o
}
function Set-Ddc([string]$prop, [int]$val) {
    if (-not (Test-Path -LiteralPath $dwc)) { return }
    if ($WhatIf) { Write-Host "  [WhatIf] dwc.exe set $prop $val"; return }
    $cur = Get-Ddc $prop
    if (($cur -is [int]) -and $cur -eq $val) { return }
    [void](& $dwc set $prop $val 2>&1)
    Start-Sleep -Milliseconds 500
}
function Get-SavedDeskColorTemp {
    if (Test-Path -LiteralPath $ctFile) {
        $raw = ([System.IO.File]::ReadAllText($ctFile)).Trim()
        $parsed = 0
        if ([int]::TryParse($raw, [ref]$parsed) -and $parsed -ge 4000 -and $parsed -le 10000) {
            return $parsed
        }
    }
    return 0
}
function Set-AmdDeskColorTemp([int]$targetK) {
    if ($targetK -lt 4000 -or $targetK -gt 10000) { return 'skipped (no override)' }
    if ($WhatIf) { return "[WhatIf] ADL2 desk ColorTemp -> ${targetK}K" }
    try {
        if (-not ('UccOledAdl2.ColorTempHelper' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace UccOledAdl2 {
    public static class ColorTempHelper {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr AllocFn(int size);
        static IntPtr Alloc(int size) { return Marshal.AllocHGlobal(size); }
        static readonly AllocFn _alloc = Alloc;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public struct AdapterInfo {
            public int iSize, iAdapterIndex;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strUDID;
            public int iBusNumber, iDeviceNumber, iFunctionNumber, iVendorID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAdapterName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDisplayName;
            public int iPresent, iExist;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDriverPath;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strDriverPathExt;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strPNPString;
            public int iOSDisplayIndex;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct ADLDisplayID { public int logIdx, physIdx, logAdp, physAdp; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public struct ADLDisplayInfo {
            public ADLDisplayID id;
            public int ctrl;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string mfg;
            public int type, outType, conn, mask, val;
        }

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ADL2_Main_Control_Create(AllocFn cb, int enumConnected, out IntPtr ctx);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr ctx, IntPtr info, int size);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ADL2_Display_DisplayInfo_Get(IntPtr ctx, int adp, out int num, out IntPtr info, int force);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ADL2_Display_ColorTemperatureSource_Set(IntPtr ctx, int adp, int disp, int src);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ADL2_Display_Color_Get(IntPtr ctx, int adp, int disp, int colorType, out int cur, out int def, out int min, out int max, out int step);
        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)] static extern int ADL2_Display_Color_Set(IntPtr ctx, int adp, int disp, int colorType, int val);

        public static string ApplyToDeskMonitors(int kelvin) {
            IntPtr ctx;
            if (ADL2_Main_Control_Create(_alloc, 1, out ctx) != 0) return "adl2 unavailable";
            int applied = 0;
            int already = 0;
            try {
                int n;
                if (ADL2_Adapter_NumberOfAdapters_Get(ctx, out n) != 0 || n <= 0) return "no adapters";
                int aiSz = Marshal.SizeOf(typeof(AdapterInfo));
                IntPtr aiBuf = Marshal.AllocHGlobal(aiSz * n);
                try {
                    if (ADL2_Adapter_AdapterInfo_Get(ctx, aiBuf, aiSz * n) != 0) return "adapter info failed";
                    int diSz = Marshal.SizeOf(typeof(ADLDisplayInfo));
                    var seen = new System.Collections.Generic.HashSet<string>();
                    var busTried = new System.Collections.Generic.HashSet<int>();
                    for (int pass = 0; pass < 2; pass++) {
                        for (int i = 0; i < n; i++) {
                            var ai = (AdapterInfo)Marshal.PtrToStructure(IntPtr.Add(aiBuf, i * aiSz), typeof(AdapterInfo));
                            if (ai.iPresent == 0) continue;
                            bool isDiscrete = (ai.strAdapterName ?? "").IndexOf("Graphics", StringComparison.OrdinalIgnoreCase) < 0;
                            if (pass == 0 && !isDiscrete) continue;
                            if (pass == 1 && isDiscrete) continue;
                            if (!busTried.Add(ai.iBusNumber)) continue;
                            IntPtr subCtx;
                            if (ADL2_Main_Control_Create(_alloc, 1, out subCtx) != 0) continue;
                            try {
                                int num; IntPtr diPtr;
                                if (ADL2_Display_DisplayInfo_Get(subCtx, ai.iAdapterIndex, out num, out diPtr, 0) != 0) continue;
                                try {
                                    for (int j = 0; j < num; j++) {
                                        var di = (ADLDisplayInfo)Marshal.PtrToStructure(IntPtr.Add(diPtr, j * diSz), typeof(ADLDisplayInfo));
                                        if ((di.val & 3) != 3) continue; // connected (1) & mapped (2)
                                        if (di.id.logAdp < 0) continue;
                                        string dName = di.name ?? "";
                                        if (dName.IndexOf("TV", StringComparison.OrdinalIgnoreCase) >= 0 || dName.IndexOf("SSCR", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                        string key = di.id.logAdp + ":" + di.id.logIdx;
                                        if (!seen.Add(key)) continue;
                                        int cur, def, mn, mx, st;
                                        if (ADL2_Display_Color_Get(subCtx, di.id.logAdp, di.id.logIdx, 16, out cur, out def, out mn, out mx, out st) != 0) continue;
                                        if (cur == kelvin) { already++; continue; }
                                        ADL2_Display_ColorTemperatureSource_Set(subCtx, di.id.logAdp, di.id.logIdx, 64);
                                        if (ADL2_Display_Color_Set(subCtx, di.id.logAdp, di.id.logIdx, 16, kelvin) == 0) applied++;
                                    }
                                } finally { if (diPtr != IntPtr.Zero) Marshal.FreeHGlobal(diPtr); }
                            } finally { ADL2_Main_Control_Destroy(subCtx); }
                        }
                    }
                } finally { Marshal.FreeHGlobal(aiBuf); }
            } finally { ADL2_Main_Control_Destroy(ctx); }
            return string.Format("applied={0}, already={1} ({2}K)", applied, already, kelvin);
        }
    }
}
'@
        }
        return [UccOledAdl2.ColorTempHelper]::ApplyToDeskMonitors($targetK)
    } catch {
        return ('adl2 skipped: ' + $_.Exception.Message)
    }
}
function Show-Msg([string]$msg) {
    Write-Host $msg
    try { Add-Content -LiteralPath $log -Value ("{0}  [{1}] {2}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Mode, ($msg -replace '\r?\n', ' | ')) -Encoding UTF8 } catch { }
    if (-not $NoWindow -and ($Mode -in @('ProximityOn', 'ProximityOff', 'Status'))) {
        try { [void](New-Object -ComObject WScript.Shell).Popup($msg, 6, 'ASUS XG32UCWMG OLED Hardware Control', 64) } catch { }
    }
}

switch ($Mode) {
    'CoolWhite7500' {
        if (-not $WhatIf) { [System.IO.File]::WriteAllText($ctFile, '7500', (New-Object System.Text.UTF8Encoding($false))) }
        $ctRes = Set-AmdDeskColorTemp 7500
        Set-Ddc 'ColorTemp' 6
        Show-Msg ("Crisp 7500K cool white point saved & applied on desk OLED (TV untouched): " + $ctRes)
    }
    'ReferenceWhite6500' {
        if (-not $WhatIf) { [System.IO.File]::WriteAllText($ctFile, '6500', (New-Object System.Text.UTF8Encoding($false))) }
        $ctRes = Set-AmdDeskColorTemp 6500
        Set-Ddc 'ColorTemp' 5
        Show-Msg ("Reference 6500K (D65) white point saved & applied on desk OLED: " + $ctRes)
    }
    'Cinema' {
        Set-Ddc 'OledGlobalDimming' 0
        Set-Ddc 'OledScreenDimming' 0
        Set-Ddc 'PowerIndicator' 0
        Show-Msg 'Cinema Mode OLED registers applied: GlobalDimming=0, ScreenDimming=0, PowerIndicator=0 (zero mid-playback brightness flash).'
    }
    'Game' {
        Set-Ddc 'Brightness' 85
        Set-Ddc 'OledUniformBrightness' 0
        Set-Ddc 'OledOuterDimming' 0
        Set-Ddc 'OledGlobalDimming' 0
        Set-Ddc 'OledScreenDimming' 0
        Set-Ddc 'PowerIndicator' 0
        $wantK = Get-SavedDeskColorTemp
        $ctRes = if ($wantK -gt 0) { Set-AmdDeskColorTemp $wantK } else { 'default' }
        Show-Msg ("Game Mode OLED registers applied: Brightness=85, UniformBrightness=0 (1300-nit HDR), GlobalDimming=0, ScreenDimming=0, PowerIndicator=0 | ColorTemp: " + $ctRes)
    }
    'Desktop' {
        Set-Ddc 'Brightness' 85
        Set-Ddc 'OledUniformBrightness' 1
        Set-Ddc 'OledOuterDimming' 0
        Set-Ddc 'OledGlobalDimming' 0
        Set-Ddc 'OledScreenDimming' 0
        Set-Ddc 'PowerIndicator' 1
        $wantK = Get-SavedDeskColorTemp
        $ctRes = if ($wantK -gt 0) { Set-AmdDeskColorTemp $wantK } else { 'default' }
        Show-Msg ("Desktop Mode OLED registers applied: Brightness=85, UniformBrightness=1 (SDR steady / HDR passthrough), GlobalDimming=0, ScreenDimming=0, PowerIndicator=1 | ColorTemp: " + $ctRes)
    }
    'ProximityOn' {
        Set-Ddc 'ProximityDistance' 1
        Set-Ddc 'ProximityScreenOffTime' 10
        Show-Msg "ASUS Neo Proximity Sensor ENABLED:`nRange: Max 120 cm (1.2 m) | Timeout: 10 minutes.`nProtects OLED even on Lock Screen or BIOS."
    }
    'ProximityOff' {
        Set-Ddc 'ProximityDistance' 0
        Show-Msg "ASUS Neo Proximity Sensor DISABLED (Couch / Movie Mode > 1.2 m)."
    }
    'Status' {
        $br = Get-Ddc 'Brightness'
        $ct = Get-Ddc 'ColorTemp'
        $ub = Get-Ddc 'OledUniformBrightness'
        $od = Get-Ddc 'OledOuterDimming'
        $gd = Get-Ddc 'OledGlobalDimming'
        $sd = Get-Ddc 'OledScreenDimming'
        $ld = Get-Ddc 'OledLogoDetection'
        $pi = Get-Ddc 'PowerIndicator'
        $pd = Get-Ddc 'ProximityDistance'
        $pt = Get-Ddc 'ProximityScreenOffTime'
        $sk = Get-SavedDeskColorTemp
        Show-Msg ("ASUS XG32UCWMG Live Hardware Registers:`n  Brightness = $br | ColorTemp = $ct (Saved ADL2 Target: ${sk}K)`n  UniformBrightness = $ub | OuterDimming = $od | GlobalDimming = $gd | ScreenDimming = $sd | LogoDetection = $ld`n  PowerLED = $pi | ProximitySensor = $pd (1=120cm, 0=Off) @ $pt min")
    }
}
