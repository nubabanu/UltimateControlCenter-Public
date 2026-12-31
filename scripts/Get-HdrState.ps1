# Shows per monitor whether Windows HDR ("Use HDR" / advanced color) is supported and switched on. Read only, no admin.
#   .\Get-HdrState.ps1            -> one line per active monitor
#   (.\Get-HdrState.ps1 -Object)  -> objects (Name, Supported, Enabled, BitsPerColor)
# Written 1 Dec 2026 for the HDR checks of game tests (Unreal's own HDR only switches on when Windows HDR is on).
param([switch]$Object)
$code = @'
using System; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class GTHdr {
  [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint Low; public int High; }
  [StructLayout(LayoutKind.Sequential)] public struct PATH_SOURCE { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct PATH_TARGET { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation; public uint scaling; public uint refreshNum; public uint refreshDen; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct PATH_INFO { public PATH_SOURCE sourceInfo; public PATH_TARGET targetInfo; public uint flags; }
  [StructLayout(LayoutKind.Sequential)] public struct MODE_INFO { public uint infoType; public uint id; public LUID adapterId; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)] public byte[] info; }
  [StructLayout(LayoutKind.Sequential)] public struct HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }
  [StructLayout(LayoutKind.Sequential)] public struct ADV_COLOR { public HEADER header; public uint value; public uint colorEncoding; public uint bitsPerColorChannel; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct TARGET_NAME { public HEADER header; public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath; }
  [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint np, out uint nm);
  [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint np, [Out] PATH_INFO[] p, ref uint nm, [Out] MODE_INFO[] m, IntPtr topo);
  [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref ADV_COLOR r);
  [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TARGET_NAME r);
  public static List<string[]> Query() {
    var res = new List<string[]>(); uint np, nm; GetDisplayConfigBufferSizes(2, out np, out nm);
    var p = new PATH_INFO[np]; var m = new MODE_INFO[nm]; if (QueryDisplayConfig(2, ref np, p, ref nm, m, IntPtr.Zero) != 0) return res;
    for (int i = 0; i < np; i++) {
      var a = new ADV_COLOR(); a.header.type = 9; a.header.size = (uint)Marshal.SizeOf(typeof(ADV_COLOR)); a.header.adapterId = p[i].targetInfo.adapterId; a.header.id = p[i].targetInfo.id;
      var n = new TARGET_NAME(); n.header.type = 2; n.header.size = (uint)Marshal.SizeOf(typeof(TARGET_NAME)); n.header.adapterId = p[i].targetInfo.adapterId; n.header.id = p[i].targetInfo.id;
      DisplayConfigGetDeviceInfo(ref n); if (DisplayConfigGetDeviceInfo(ref a) != 0) continue;
      res.Add(new [] { n.monitorFriendlyDeviceName, ((a.value & 1) != 0).ToString(), ((a.value & 2) != 0).ToString(), a.bitsPerColorChannel.ToString() });
    }
    return res;
  }
}
'@
if (-not ('GTHdr' -as [type])) { Add-Type -TypeDefinition $code }
$rows = foreach ($r in [GTHdr]::Query()) { [pscustomobject]@{ Name = $r[0]; Supported = [bool]::Parse($r[1]); Enabled = [bool]::Parse($r[2]); BitsPerColor = [int]$r[3] } }
if ($Object) { $rows } else { foreach ($x in $rows) { "{0}: HDR supported={1}, on={2}, {3} bit per colour" -f $x.Name, $x.Supported, $x.Enabled, $x.BitsPerColor } }
