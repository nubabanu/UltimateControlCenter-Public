# Puts the selected GPU tuning back when the AMD driver has reset it (driver crash / timeout, unexpected shutdown, driver update).
# Profiles:
#   Validated (default): gpu-tuning-validated.json (max 2718 MHz, min 2500 MHz, VRAM 2360 MHz, power +20 %, 1075 mV, performance fan curve).
#   Quiet              : gpu-tuning-quiet.json     (max 2520 MHz, min 2350 MHz, VRAM 2360 MHz, power -8 %, 1055 mV, quiet fan curve + zero-RPM).
# Only entries that differ are written, each checked against the driver's own allowed range first; afterwards the table is
# read back and compared. No admin needed (AMD ADL, same interface AMD Software uses).
#   .\Restore-GpuTuning.ps1                     restore active profile (Quiet if gpu-quiet.flag exists, else Validated)
#   .\Restore-GpuTuning.ps1 -Profile Quiet      restore Quiet Efficiency (~260W) profile
#   .\Restore-GpuTuning.ps1 -Profile Validated  restore Max Overclock (347W) profile
#   .\Restore-GpuTuning.ps1 -WhatIf             only show what differs
#   .\Restore-GpuTuning.ps1 -Defaults           write AMD's factory defaults - used by Set-GpuProfile.ps1 -Mode Stock
#   .\Restore-GpuTuning.ps1 -TestSet 9=19       (testing only) write single entries
param(
    [switch]$WhatIf,
    [switch]$Defaults,
    [switch]$IgnoreDriverMismatch,
    [ValidateSet('Auto', 'Validated', 'Quiet')][string]$Profile = 'Auto',
    [string[]]$TestSet
)
$ErrorActionPreference = 'Stop'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$effProfile = if ($Profile -ne 'Auto') { $Profile } elseif (Test-Path -LiteralPath (Join-Path $gt 'gpu-quiet.flag')) { 'Quiet' } else { 'Validated' }
$refFile = Join-Path $gt $(if ($effProfile -eq 'Quiet') { 'gpu-tuning-quiet.json' } else { 'gpu-tuning-validated.json' })
function Out-R($ok, $changed, $msg, $diffs, $driverMismatch = $false) { [ordered]@{ ok = [bool]$ok; changed = [bool]$changed; profile = $effProfile; driverMismatch = [bool]$driverMismatch; message = $msg; diffs = @($diffs) } | ConvertTo-Json -Compress -Depth 4 }
if (-not $Defaults -and -not $TestSet -and -not $IgnoreDriverMismatch -and (Test-Path -LiteralPath $refFile)) {
    try {
        $refChk = Get-Content -LiteralPath $refFile -Raw | ConvertFrom-Json
        $liveDrv = (Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'RX 6950 XT' } | Select-Object -First 1).DriverVersion
        if ($refChk.driver -and $liveDrv -and ($refChk.driver -ne $liveDrv)) {
            Out-R $false $false "driver mismatch: $effProfile profile was saved for AMD driver $($refChk.driver), live driver is $liveDrv - skipped to prevent instability" @() $true
            exit 2
        }
    } catch { }
}
$code = @'
using System; using System.Runtime.InteropServices;
public static class GTOd8 {
  public delegate IntPtr MallocCb(int size); static MallocCb keep = new MallocCb(s => Marshal.AllocHGlobal(s));
  [DllImport("atiadlxx.dll")] static extern int ADL2_Main_Control_Create(MallocCb cb, int e, out IntPtr ctx);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Adapter_Active_Get(IntPtr ctx, int idx, out int a);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Overdrive_Caps(IntPtr ctx, int idx, out int s, out int e, out int v);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Overdrive8_Init_Setting_Get(IntPtr ctx, int idx, IntPtr s);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Overdrive8_Current_Setting_Get(IntPtr ctx, int idx, IntPtr s);
  [DllImport("atiadlxx.dll")] static extern int ADL2_Overdrive8_Setting_Set(IntPtr ctx, int idx, IntPtr set, IntPtr cur);
  public const int N = 120;
  static IntPtr ctx = IntPtr.Zero; public static int Adapter = -1;
  public static bool Open() {
    if (ADL2_Main_Control_Create(keep, 1, out ctx) != 0) return false;
    int n; ADL2_Adapter_NumberOfAdapters_Get(ctx, out n);
    for (int i = 0; i < n; i++) { int a, s, e, v; if (ADL2_Adapter_Active_Get(ctx, i, out a) != 0 || a == 0) continue; if (ADL2_Overdrive_Caps(ctx, i, out s, out e, out v) != 0 || s == 0 || v != 8) continue; Adapter = i; return true; }
    return false; }
  public static void Close() { if (ctx != IntPtr.Zero) ADL2_Main_Control_Destroy(ctx); ctx = IntPtr.Zero; }
  public static int[] Current() { IntPtr m = Marshal.AllocHGlobal(4 * (N + 1));
    try { for (int k = 0; k <= N; k++) Marshal.WriteInt32(m, 4 * k, 0); Marshal.WriteInt32(m, 0, N); if (ADL2_Overdrive8_Current_Setting_Get(ctx, Adapter, m) != 0) return null; var r = new int[N]; Marshal.Copy(IntPtr.Add(m, 4), r, 0, N); return r; } finally { Marshal.FreeHGlobal(m); } }
  // per index: feature id, min, max, default (4 ints)
  public static int[] Init() { IntPtr m = Marshal.AllocHGlobal(8 + 16 * N);
    try { for (int k = 0; k < 2 + 4 * N; k++) Marshal.WriteInt32(m, 4 * k, 0); Marshal.WriteInt32(m, 0, N); if (ADL2_Overdrive8_Init_Setting_Get(ctx, Adapter, m) != 0) return null; var r = new int[4 * N]; Marshal.Copy(IntPtr.Add(m, 8), r, 0, 4 * N); return r; } finally { Marshal.FreeHGlobal(m); } }
  public static int Set(int[] ids, int[] vals) { IntPtr s = Marshal.AllocHGlobal(4 + 12 * N), c = Marshal.AllocHGlobal(4 * (N + 1));
    try { for (int k = 0; k < 1 + 3 * N; k++) Marshal.WriteInt32(s, 4 * k, 0); Marshal.WriteInt32(s, 0, N);
      for (int k = 0; k <= N; k++) Marshal.WriteInt32(c, 4 * k, 0); Marshal.WriteInt32(c, 0, N);
      if (ADL2_Overdrive8_Current_Setting_Get(ctx, Adapter, c) != 0) return -1000;
      for (int j = 0; j < ids.Length; j++) { int o = 4 + 12 * ids[j]; Marshal.WriteInt32(s, o, vals[j]); Marshal.WriteInt32(s, o + 4, 1); }
      return ADL2_Overdrive8_Setting_Set(ctx, Adapter, s, c); } finally { Marshal.FreeHGlobal(s); Marshal.FreeHGlobal(c); } }
}
'@
if (-not ('GTOd8' -as [type])) { Add-Type -TypeDefinition $code }
if (-not [GTOd8]::Open()) { Out-R $false $false 'AMD driver (ADL Overdrive8) not available' @(); exit 1 }
try {
    $cur = [GTOd8]::Current(); $init = [GTOd8]::Init()
    if (-not $cur -or -not $init) { Out-R $false $false 'could not read the tuning from the driver' @(); exit 1 }
    $want = @{}
    if ($TestSet) { foreach ($p in $TestSet) { $a = $p -split '='; $want[[int]$a[0]] = [int]$a[1] } }
    elseif ($Defaults) { for ($i = 0; $i -lt [GTOd8]::N; $i++) { if ($init[4 * $i] -ne 0 -and $cur[$i] -ne $init[4 * $i + 3]) { $want[$i] = $init[4 * $i + 3] } } }
    else {
        $ref = Get-Content -LiteralPath $refFile -Raw | ConvertFrom-Json
        for ($i = 0; $i -lt [GTOd8]::N; $i++) { if ($cur[$i] -ne [int]$ref.table[$i]) { $want[$i] = [int]$ref.table[$i] } }
    }
    # RDNA 2 SMU requires GFXCLK_FMAX (0) and GFXCLK_FMIN (1) to be submitted together when either changes
    if ($want.ContainsKey(1) -and -not $want.ContainsKey(0)) { $want[0] = [int]$cur[0] }
    if ($want.ContainsKey(0) -and -not $want.ContainsKey(1)) { $want[1] = [int]$cur[1] }
    $diffs = @(); $ids = @(); $vals = @(); $bad = @()
    foreach ($i in ($want.Keys | Sort-Object)) {
        $fid = $init[4 * $i]; $mn = $init[4 * $i + 1]; $mx = $init[4 * $i + 2]
        $d = [ordered]@{ index = $i; now = $cur[$i]; want = $want[$i]; min = $mn; max = $mx }
        if ($fid -eq 0 -or $want[$i] -lt $mn -or $want[$i] -gt $mx) { $bad += $d } else { $ids += $i; $vals += $want[$i] }
        $diffs += $d
    }
    if (-not $diffs.Count) { Out-R $true $false $(if ($Defaults) { 'GPU is already on AMD defaults - nothing to do' } else { "tuning is the $effProfile profile - nothing to do" }) @(); exit 0 }
    if ($bad.Count) { Out-R $false $false "not written: $($bad.Count) value(s) outside what this driver allows (new driver layout?)" $diffs; exit 1 }
    if ($WhatIf) { Out-R $true $false "would write $($ids.Count) value(s) for $effProfile" $diffs; exit 0 }
    $rc = [GTOd8]::Set([int[]]$ids, [int[]]$vals)
    Start-Sleep -Milliseconds 500
    $after = [GTOd8]::Current()
    $still = @(for ($j = 0; $j -lt $ids.Count; $j++) { if ($after[$ids[$j]] -ne $vals[$j]) { "index $($ids[$j]) is $($after[$ids[$j]]) (wanted $($vals[$j]))" } })
    if ($rc -ne 0 -or $still.Count) { Out-R $false $true "write rc=$rc; not taken: $($still -join ', ')" $diffs; exit 1 }
    Out-R $true $true "wrote $($ids.Count) value(s) for $effProfile, read back OK" $diffs
} finally { [GTOd8]::Close() }
