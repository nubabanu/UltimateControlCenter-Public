# Measures how bright the screen really is while Windows HDR is on, to prove that a game outputs HDR.
# ffmpeg's ddagrab (Desktop Duplication) captures the composed desktop as RGBA half floats (scRGB: 1.0 = 80 nits).
# SDR content (desktop, SDR games) never goes above Windows' SDR white level; HDR output does (highlights 400-1000 nits).
#   .\Measure-HdrScreen.ps1                 -> one frame now: SDR white, peak nits, 99.9 % nits, share above SDR white
#   .\Measure-HdrScreen.ps1 -Frames 5 -Json -> 5 frames 1 s apart, JSON line with the brightest result
# Written 1 Dec 2026 (Mortal Shell II writes no log, so its HDR was proven from the picture). Read only, no admin.
param([int]$Frames = 1, [int]$Output = 0, [switch]$Json)
$ff = @(Get-Command ffmpeg -ErrorAction SilentlyContinue | ForEach-Object Source) + @(Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter ffmpeg.exe -Depth 4 -ErrorAction SilentlyContinue | ForEach-Object FullName) | Select-Object -First 1
if (-not $ff) { 'ffmpeg not found'; exit 1 }
$code = @'
using System; using System.IO; using System.Runtime.InteropServices;
public static class GTHdrMeasure {
  [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint Low; public int High; }
  [StructLayout(LayoutKind.Sequential)] public struct PATH_SOURCE { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct PATH_TARGET { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation; public uint scaling; public uint refreshNum; public uint refreshDen; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct PATH_INFO { public PATH_SOURCE sourceInfo; public PATH_TARGET targetInfo; public uint flags; }
  [StructLayout(LayoutKind.Sequential)] public struct MODE_INFO { public uint infoType; public uint id; public LUID adapterId; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)] public byte[] info; }
  [StructLayout(LayoutKind.Sequential)] public struct HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }
  [StructLayout(LayoutKind.Sequential)] public struct SDR_WHITE { public HEADER header; public uint level; }
  [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint np, out uint nm);
  [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint np, [Out] PATH_INFO[] p, ref uint nm, [Out] MODE_INFO[] m, IntPtr topo);
  [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SDR_WHITE r);
  public static double SdrWhiteNits() {   // first active monitor; SDRWhiteLevel 1000 = 80 nits
    uint np, nm; GetDisplayConfigBufferSizes(2, out np, out nm); var p = new PATH_INFO[np]; var m = new MODE_INFO[nm];
    if (QueryDisplayConfig(2, ref np, p, ref nm, m, IntPtr.Zero) != 0 || np == 0) return 0;
    var s = new SDR_WHITE(); s.header.type = 11; s.header.size = (uint)Marshal.SizeOf(typeof(SDR_WHITE)); s.header.adapterId = p[0].targetInfo.adapterId; s.header.id = p[0].targetInfo.id;
    return DisplayConfigGetDeviceInfo(ref s) == 0 ? s.level / 1000.0 * 80.0 : 0; }
  static float Half(ushort h) { int s = (h >> 15) & 1, e = (h >> 10) & 31, f = h & 1023; float v; if (e == 0) v = (float)(f / 1024.0 * Math.Pow(2, -14)); else if (e == 31) v = 0; else v = (float)((1 + f / 1024.0) * Math.Pow(2, e - 15)); return s == 1 ? -v : v; }
  // returns peak nits, 99.9th percentile nits, share of pixels above the given nits
  public static double[] Stats(string raw, double above) {
    byte[] b = File.ReadAllBytes(raw); int n = b.Length / 8; if (n == 0) return new double[] { 0, 0, 0 };
    int[] hist = new int[4001]; double peak = 0; long over = 0;
    for (int i = 0; i < n; i++) { int o = i * 8; float r = Half(BitConverter.ToUInt16(b, o)), g = Half(BitConverter.ToUInt16(b, o + 2)), bl = Half(BitConverter.ToUInt16(b, o + 4));
      double y = (0.2126 * r + 0.7152 * g + 0.0722 * bl) * 80.0; if (y < 0) y = 0; if (y > peak) peak = y; if (y > above) over++; int k = (int)Math.Min(4000, y); hist[k]++; }
    long acc = 0, lim = (long)(n * 0.999); double p999 = 0; for (int k = 0; k <= 4000; k++) { acc += hist[k]; if (acc >= lim) { p999 = k; break; } }
    return new double[] { peak, p999, (double)over / n };
  }
}
'@
if (-not ('GTHdrMeasure' -as [type])) { Add-Type -TypeDefinition $code }
$sdr = [GTHdrMeasure]::SdrWhiteNits()
$tmp = Join-Path $env:TEMP ("hdrmeasure-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $tmp | Out-Null
$best = $null
try {
    for ($i = 0; $i -lt $Frames; $i++) {
        $raw = Join-Path $tmp "f$i.raw"
        & $ff -hide_banner -loglevel error -y -f lavfi -i "ddagrab=output_idx=$($Output):output_fmt=rgbaf16:draw_mouse=0:framerate=10,hwdownload,format=rgbaf16le" -frames:v 1 -f rawvideo $raw 2>&1 | Out-Null
        if (-not (Test-Path $raw) -or (Get-Item $raw).Length -eq 0) { continue }
        $s = [GTHdrMeasure]::Stats($raw, [Math]::Max(1, $sdr) * 1.25)
        $r = [ordered]@{ sdrWhiteNits = [math]::Round($sdr); peakNits = [math]::Round($s[0]); p999Nits = [math]::Round($s[1]); shareAboveSdrWhite = [math]::Round($s[2], 5) }
        if (-not $best -or $r.peakNits -gt $best.peakNits) { $best = $r }
        Remove-Item $raw -Force
        if ($i -lt $Frames - 1) { Start-Sleep -Seconds 1 }
    }
} finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
if (-not $best) { if ($Json) { '{"ok":false,"message":"capture failed (Windows HDR off, or no access to the desktop)"}' } else { 'capture failed (Windows HDR off, or no access to the desktop)' }; exit 1 }
$best.hdrOutput = ($best.peakNits -gt [Math]::Max(1, $best.sdrWhiteNits) * 1.5 -and $best.shareAboveSdrWhite -gt 0.0005)
if ($Json) { $best | ConvertTo-Json -Compress } else { "SDR white {0} nits | peak {1} nits | 99.9 % {2} nits | above SDR white: {3:P2} | HDR picture: {4}" -f $best.sdrWhiteNits, $best.peakNits, $best.p999Nits, $best.shareAboveSdrWhite, $best.hdrOutput }
