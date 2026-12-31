<#
Set-Hdr.ps1 - switch Windows HDR on or off for a display, without opening Settings.

  Set-Hdr.ps1 -State Status              show every active display and its HDR state
  Set-Hdr.ps1 -State On                  HDR on  (default target: every active display whose name matches -Display)
  Set-Hdr.ps1 -State Off                 HDR off
  Set-Hdr.ps1 -State Toggle              flip it
  Set-Hdr.ps1 -State Restore             put back what the last On/Off/Toggle call found (used after a game ends)

  -Display <text>   part of the monitor name, default 'XG32' (the ASUS monitor). Use '*' for every display.
                    The TV is left alone by default: its HDR is always on.

Uses the same Windows call the Settings switch uses (DisplayConfigSetDeviceInfo). Needs no admin rights.
Works in Windows PowerShell 5.1 and PowerShell 7. Written 2026-11-30.
#>
param(
    [ValidateSet('Status', 'On', 'Off', 'Toggle', 'Restore')]
    [string]$State = 'Status',
    [string]$Display = 'XG32',
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$stateFile = Join-Path $PSScriptRoot 'hdr-last-state.json'
$logFile = Join-Path $PSScriptRoot 'hdr-switch.log'

if (-not ('GameTools.Hdr' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GameTools {
    public class HdrDisplay {
        public string Name;
        public uint AdapterLow; public int AdapterHigh; public uint TargetId;
        public bool Supported; public bool Enabled; public int BitsPerChannel; public string Mode;
        public bool WideColourSupported; public bool WideColourEnabled;      // Windows automatic colour management (SDR)
    }

    public static class Hdr {
        [StructLayout(LayoutKind.Sequential)] struct LUID { public uint LowPart; public int HighPart; }
        [StructLayout(LayoutKind.Sequential)] struct HEADER { public int type; public int size; public LUID adapterId; public uint id; }
        [StructLayout(LayoutKind.Sequential)] struct COLOR_INFO { public HEADER header; public uint value; public int colorEncoding; public int bitsPerColorChannel; }
        [StructLayout(LayoutKind.Sequential)] struct COLOR_INFO2 { public HEADER header; public uint value; public int colorEncoding; public uint bitsPerColorChannel; public int activeColorMode; }
        [StructLayout(LayoutKind.Sequential)] struct SET_STATE { public HEADER header; public uint value; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct TARGET_NAME {
            public HEADER header; public uint flags; public int outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
        }

        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref COLOR_INFO info);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int DisplayConfigGetDeviceInfo2(ref COLOR_INFO2 info);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] static extern int DisplayConfigGetDeviceName(ref TARGET_NAME info);
        [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref SET_STATE info);

        const int PATH_SIZE = 72, MODE_SIZE = 64;
        const uint QDC_ONLY_ACTIVE_PATHS = 2;

        public static List<HdrDisplay> List() {
            var result = new List<HdrDisplay>();
            uint nPaths, nModes;
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out nPaths, out nModes) != 0) return result;
            IntPtr paths = Marshal.AllocHGlobal((int)nPaths * PATH_SIZE), modes = Marshal.AllocHGlobal((int)nModes * MODE_SIZE);
            try {
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref nPaths, paths, ref nModes, modes, IntPtr.Zero) != 0) return result;
                var seen = new HashSet<string>();
                for (int i = 0; i < nPaths; i++) {
                    int o = i * PATH_SIZE + 20;
                    var d = new HdrDisplay();
                    d.AdapterLow = (uint)Marshal.ReadInt32(paths, o); d.AdapterHigh = Marshal.ReadInt32(paths, o + 4); d.TargetId = (uint)Marshal.ReadInt32(paths, o + 8);
                    if (!seen.Add(d.AdapterLow + ":" + d.AdapterHigh + ":" + d.TargetId)) continue;

                    var n = new TARGET_NAME(); n.header.type = 2; n.header.size = Marshal.SizeOf(typeof(TARGET_NAME));
                    n.header.adapterId.LowPart = d.AdapterLow; n.header.adapterId.HighPart = d.AdapterHigh; n.header.id = d.TargetId;
                    d.Name = DisplayConfigGetDeviceName(ref n) == 0 ? n.monitorFriendlyDeviceName : "(unknown)";

                    var c2 = new COLOR_INFO2(); c2.header.type = 14; c2.header.size = Marshal.SizeOf(typeof(COLOR_INFO2));
                    c2.header.adapterId.LowPart = d.AdapterLow; c2.header.adapterId.HighPart = d.AdapterHigh; c2.header.id = d.TargetId;
                    if (DisplayConfigGetDeviceInfo2(ref c2) == 0) {
                        d.Supported = (c2.value & 0x10) != 0;               // highDynamicRangeSupported
                        d.Enabled = (c2.value & 0x20) != 0;                 // highDynamicRangeUserEnabled
                        d.WideColourSupported = (c2.value & 0x40) != 0;     // wideColorSupported
                        d.WideColourEnabled = (c2.value & 0x80) != 0;       // wideColorUserEnabled
                        d.BitsPerChannel = (int)c2.bitsPerColorChannel;
                        d.Mode = c2.activeColorMode == 2 ? "HDR" : (c2.activeColorMode == 1 ? "wide colour (SDR)" : "SDR");
                    } else {
                        var c = new COLOR_INFO(); c.header.type = 9; c.header.size = Marshal.SizeOf(typeof(COLOR_INFO));
                        c.header.adapterId.LowPart = d.AdapterLow; c.header.adapterId.HighPart = d.AdapterHigh; c.header.id = d.TargetId;
                        if (DisplayConfigGetDeviceInfo(ref c) == 0) {
                            d.Supported = (c.value & 0x1) != 0; d.Enabled = (c.value & 0x2) != 0; d.BitsPerChannel = c.bitsPerColorChannel;
                            d.Mode = d.Enabled ? "HDR" : "SDR";
                        }
                    }
                    result.Add(d);
                }
            } finally { Marshal.FreeHGlobal(paths); Marshal.FreeHGlobal(modes); }
            return result;
        }

        // Returns 0 on success. Tries the Windows 11 24H2 call first, then the older one.
        public static int Set(HdrDisplay d, bool on) {
            var s = new SET_STATE(); s.header.size = Marshal.SizeOf(typeof(SET_STATE));
            s.header.adapterId.LowPart = d.AdapterLow; s.header.adapterId.HighPart = d.AdapterHigh; s.header.id = d.TargetId;
            s.value = on ? 1u : 0u;
            s.header.type = 16;                                             // DISPLAYCONFIG_DEVICE_INFO_SET_HDR_STATE
            int rc = DisplayConfigSetDeviceInfo(ref s);
            if (rc == 0) return 0;
            s.header.type = 10;                                             // DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE
            return DisplayConfigSetDeviceInfo(ref s);
        }
    }
}
'@
}

function Write-HdrLog([string]$Text) {
    try { Add-Content -LiteralPath $logFile -Value ("{0}  {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Text) -Encoding UTF8 } catch { }
    if (-not $Quiet) { Write-Host $Text }
}

$all = [GameTools.Hdr]::List()
if ($State -eq 'Status') {
    foreach ($d in $all) {
        $text = if (-not $d.Supported) { 'HDR not supported' } elseif ($d.Enabled) { 'HDR on' } else { 'HDR off' }
        $acm = if (-not $d.WideColourSupported) { 'not offered' } elseif ($d.WideColourEnabled) { 'on' } else { 'off' }
        Write-Host ("{0,-22} {1,-18} now showing: {2}, {3} bit | automatic colour management for normal content: {4}" -f $d.Name, $text, $d.Mode, $d.BitsPerChannel, $acm)
    }
    return
}

if ($State -eq 'Restore') {
    if (-not (Test-Path -LiteralPath $stateFile)) { Write-HdrLog 'Restore: nothing saved, nothing to do.'; return }
    $saved = @(Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json)
    foreach ($s in $saved) {
        $d = $all | Where-Object { $_.Name -eq $s.Name -and $_.TargetId -eq [uint32]$s.TargetId } | Select-Object -First 1
        if (-not $d) { Write-HdrLog ("Restore: display '{0}' is not active now, skipped." -f $s.Name); continue }
        if ($d.Enabled -ne [bool]$s.Enabled) {
            $rc = [GameTools.Hdr]::Set($d, [bool]$s.Enabled)
            Write-HdrLog ("Restore: {0} back to HDR {1} (result {2})" -f $d.Name, $(if ($s.Enabled) { 'on' } else { 'off' }), $rc)
        }
    }
    Remove-Item -LiteralPath $stateFile -Force -ErrorAction SilentlyContinue
    return
}

$targets = @($all | Where-Object { $Display -eq '*' -or $_.Name -like "*$Display*" })
if ($targets.Count -eq 0 -and $Display -eq 'XG32') {
    $targets = @($all | Where-Object { $_.Supported })
}
if ($targets.Count -eq 0) { Write-HdrLog ("No active display matches '{0}' (active: {1}). Nothing changed." -f $Display, (($all | ForEach-Object Name) -join ', ')); return }

# Remember what was found, once: a second On call while a game runs must not overwrite the saved state.
if (-not (Test-Path -LiteralPath $stateFile)) {
    $targets | ForEach-Object { [pscustomobject]@{ Name = $_.Name; TargetId = $_.TargetId; Enabled = $_.Enabled } } |
        ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $stateFile -Encoding UTF8
}

foreach ($d in $targets) {
    if (-not $d.Supported) { Write-HdrLog ("{0}: HDR not supported, skipped." -f $d.Name); continue }
    $want = switch ($State) { 'On' { $true } 'Off' { $false } 'Toggle' { -not $d.Enabled } }
    if ($d.Enabled -eq $want) { Write-HdrLog ("{0}: HDR already {1}." -f $d.Name, $(if ($want) { 'on' } else { 'off' })); continue }
    $rc = [GameTools.Hdr]::Set($d, $want)
    Start-Sleep -Milliseconds 1500
    $after = [GameTools.Hdr]::List() | Where-Object { $_.Name -eq $d.Name -and $_.TargetId -eq $d.TargetId } | Select-Object -First 1
    Write-HdrLog ("{0}: HDR {1} -> {2} (result {3}, read back: {4})" -f $d.Name, $(if ($d.Enabled) { 'on' } else { 'off' }), $(if ($want) { 'on' } else { 'off' }), $rc, $(if ($after -and $after.Enabled) { 'on' } else { 'off' }))
}
