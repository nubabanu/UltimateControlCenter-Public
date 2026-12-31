# Reads the GPU tuning the AMD driver has ACTIVE right now (read only, AMD ADL Overdrive8, no admin):
# max / min core clock, voltage, VRAM clock, power limit %, fan settings. Compares with Validated Max OC (347W) and Quiet Efficiency (~260W).
#   .\Get-GpuTuning.ps1          -> readable lines + verdict
#   .\Get-GpuTuning.ps1 -Json    -> one JSON line
param([switch]$Json)
$code = @'
using System; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class GTAdl {
  public delegate IntPtr MallocCb(int size);
  static MallocCb keep = new MallocCb(s => Marshal.AllocHGlobal(s));
  [DllImport("atiadlxx.dll")] static extern int ADL2_Main_Control_Create(MallocCb cb, int enumConnected, out IntPtr ctx);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Adapter_Active_Get(IntPtr ctx, int idx, out int active);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Overdrive_Caps(IntPtr ctx, int idx, out int supported, out int enabled, out int version);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Overdrive8_Current_Setting_Get(IntPtr ctx, int idx, IntPtr setting);
  public static string Error = "";
  public static int[] Read() {
    IntPtr ctx; if (ADL2_Main_Control_Create(keep, 1, out ctx) != 0) { Error = "ADL not available"; return null; }
    try {
      int n; ADL2_Adapter_NumberOfAdapters_Get(ctx, out n);
      for (int i = 0; i < n; i++) {
        int act; if (ADL2_Adapter_Active_Get(ctx, i, out act) != 0 || act == 0) continue;
        int sup, en, ver; if (ADL2_Overdrive_Caps(ctx, i, out sup, out en, out ver) != 0 || sup == 0 || ver != 8) continue;
        int cnt = 120; IntPtr m = Marshal.AllocHGlobal(4 * (cnt + 1));
        try { for (int k = 0; k <= cnt; k++) Marshal.WriteInt32(m, 4 * k, 0); Marshal.WriteInt32(m, 0, cnt);
          if (ADL2_Overdrive8_Current_Setting_Get(ctx, i, m) != 0) continue;
          var r = new int[cnt]; Marshal.Copy(IntPtr.Add(m, 4), r, 0, cnt); return r; } finally { Marshal.FreeHGlobal(m); }
      }
      Error = "no adapter with Overdrive8"; return null;
    } finally { ADL2_Main_Control_Destroy(ctx); }
  }
}
'@
if (-not ('GTAdl' -as [type])) { Add-Type -TypeDefinition $code }
$s = [GTAdl]::Read()
if (-not $s) { $m = "could not read: $([GTAdl]::Error)"; if ($Json) { @{ ok = $false; message = $m } | ConvertTo-Json -Compress } else { $m }; exit 1 }
$r = [ordered]@{
    ok = $true; maxClockMHz = $s[0]; minClockMHz = $s[1]; voltageMv = $s[37]; vramMHz = $s[8]; powerPercent = $s[9]; zeroRpm = $s[15]
    fanCurve = ((0..4 | ForEach-Object { "{0}C {1}%" -f $s[19 + 2 * $_], $s[20 + 2 * $_] }) -join ', '); settings = (($s[0..40]) -join ',')
}
$r.validatedProfileActive = ($r.maxClockMHz -eq 2650 -and $r.voltageMv -eq 1165 -and $r.vramMHz -eq 2248 -and $r.powerPercent -eq 20)
$r.quietProfileActive = ($r.maxClockMHz -eq 2500 -and $r.voltageMv -eq 1110 -and $r.vramMHz -eq 2248 -and $r.powerPercent -eq -8)
if ($Json) { $r | ConvertTo-Json -Compress } else {
    "max clock {0} MHz | min {1} MHz | voltage {2} mV | VRAM {3} MHz | power limit {4:+0;-0;0} % | zero-RPM {5} | fan curve {6}" -f $r.maxClockMHz, $r.minClockMHz, $r.voltageMv, $r.vramMHz, $r.powerPercent, $r.zeroRpm, $r.fanCurve
    "validated Max OC (347W) active: $($r.validatedProfileActive) | Quiet Efficiency (~260W) active: $($r.quietProfileActive)"
    "raw: $($r.settings)"
}
