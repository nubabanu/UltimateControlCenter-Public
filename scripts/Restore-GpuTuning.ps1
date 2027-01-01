# Automatic restores require exactly one explicit Quiet or Tuned selection.
# Set-GpuProfile.ps1 requests a new selection. Persist it only after readback.
# A pending Stock request pauses restores separately from the verified selection.
# -WhatIf previews a profile, -Defaults uses the driver table, -TestSet is manual.
param(
    [switch]$WhatIf,
    [switch]$Defaults,
    [switch]$SelectProfile,
    [switch]$FromAutomation,
    [switch]$IgnoreDriverMismatch,
    [ValidateSet('Auto', 'Validated', 'Quiet')][string]$Profile = 'Auto',
    [string[]]$TestSet
)
$ErrorActionPreference = 'Stop'
$gt = Split-Path -Parent $MyInvocation.MyCommand.Path
$pause = Join-Path $gt 'gpu-restore-paused.flag'
$effProfile = if ($Defaults) { 'Stock' } elseif ($TestSet) { 'Manual' } else { $Profile }
$flags = @{
    Stock = Join-Path $gt 'gpu-stock.flag'
    Validated = Join-Path $gt 'gpu-tuned.flag'
    Quiet = Join-Path $gt 'gpu-quiet.flag'
}
$written = $false
$selected = $false
$live = ''
function Out-R($ok, $changed, $msg, $diffs, $driverMismatch = $false) {
    [ordered]@{ ok = [bool]$ok; changed = [bool]$changed; profile = $effProfile; selected = $selected
        driverMismatch = [bool]$driverMismatch; message = $msg; diffs = @($diffs); readback = $live } |
        ConvertTo-Json -Compress -Depth 4
}
function Save-Selection {
    $desired = $flags[$effProfile]
    if (-not $desired) { throw 'No selection to save.' }
    $temp = Join-Path $gt ([IO.Path]::GetRandomFileName())
    try {
        # Create the chosen file first. If removing a stale file fails, conflicting
        # flags pause future automatic writes instead of selecting the old profile.
        [IO.File]::WriteAllText($temp, "Requested $effProfile at $((Get-Date).ToString('s')). Verify live settings separately.")
        if ([IO.File]::Exists($desired)) { [IO.File]::Replace($temp, $desired, [NullString]::Value) }
        else { [IO.File]::Move($temp, $desired) }
        foreach ($path in $flags.Values) { if ($path -ne $desired) { [IO.File]::Delete($path) } }
    } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}
function Test-ProfileTable($table) {
    if ($table -isnot [array] -or $table.Length -ne 120) { return $false }
    foreach ($v in $table) {
        if (($v -isnot [int] -and $v -isnot [long]) -or $v -lt [int]::MinValue -or $v -gt [int]::MaxValue) { return $false }
    }
    if ($table[1] -le 0 -or $table[0] -lt $table[1] -or $table[8] -le 0 -or
        $table[37] -lt 400 -or $table[37] -gt 2000 -or $table[9] -lt -100 -or
        $table[9] -gt 100 -or $table[15] -notin 0,1) { return $false }
    for ($i = 19; $i -le 27; $i += 2) {
        if ($table[$i] -le 0 -or $table[$i] -gt 150 -or $table[$i+1] -lt 0 -or
            $table[$i+1] -gt 100 -or ($i -gt 19 -and $table[$i] -lt $table[$i-2])) { return $false }
    }
    return $true
}
$locked = $opened = $false
$gate = [Threading.Mutex]::new($false, 'Local\UCC_AdlProfileSelection')
try {
    try { $locked = $gate.WaitOne(1500) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { throw 'Another GPU request is in progress.' }
    if ($IgnoreDriverMismatch) { throw 'Driver checks cannot be skipped.' }
    if (($Defaults -and $TestSet) -or (($Defaults -or $TestSet) -and $Profile -ne 'Auto') -or
        ($SelectProfile -and ($TestSet -or $WhatIf -or $effProfile -eq 'Auto'))) { throw 'Conflicting GPU request.' }
    # Guard the automatic path under the same mutex as selection and readback.
    # Existing pauses block every automatic request, including an automatic return to Stock.
    if (-not $WhatIf -and (Test-Path -LiteralPath $pause) -and
        ($FromAutomation -or (-not $SelectProfile -and -not $Defaults -and -not $TestSet))) {
        throw 'GPU restore paused after a Stock request. Driver settings unverified. Select a profile manually to resume.'
    }
    if ($FromAutomation -and -not $Defaults -and -not $WhatIf) {
        $choices = @($flags.Keys | Where-Object { Test-Path -LiteralPath $flags[$_] -PathType Leaf })
        if ($choices.Count -ne 1 -or $choices[0] -eq 'Stock') { throw 'Automatic tuning requires a Quiet or Tuned selection.' }
    }
    if ($Defaults -and -not $WhatIf -and -not (Test-Path -LiteralPath $pause)) {
        try { [IO.File]::Open($pause, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write).Dispose() }
        catch { throw 'Could not pause automatic restore. No GPU change attempted. Check local storage.' }
    }
    if (-not $Defaults -and -not $TestSet -and -not $SelectProfile -and (-not $WhatIf -or $Profile -eq 'Auto')) {
        $choices = @($flags.Keys | Where-Object { Test-Path -LiteralPath $flags[$_] -PathType Leaf })
        if ($choices.Count -ne 1 -or $choices[0] -eq 'Stock') { throw 'GPU restore paused. Select exactly one tuning profile first.' }
        if ($Profile -ne 'Auto' -and $Profile -ne $choices[0]) { throw 'GPU restore skipped. The requested profile is not selected.' }
        $effProfile = $choices[0]
    }
    $model = 'AMD Radeon RX 6950 XT'
    $cards = @(Get-CimInstance Win32_VideoController -ErrorAction Stop | Where-Object {
        ([string]$_.Name).Trim() -eq $model
    })
    if ($cards.Count -ne 1 -or $cards[0].PNPDeviceID -notmatch '^PCI\\VEN_1002&DEV_73A5(?:&|\\)' -or
        $cards[0].Status -ne 'OK' -or $cards[0].ConfigManagerErrorCode -ne 0) {
        throw 'A single working AMD Radeon RX 6950 XT could not be identified.'
    }
    $driver = ([string]$cards[0].DriverVersion).Trim()
    if ($driver -notmatch '^[0-9]+(?:\.[0-9]+){3}$') { throw 'The installed graphics driver version is unavailable.' }
    if (-not $Defaults -and -not $TestSet) {
        $refFile = Join-Path $gt $(if ($effProfile -eq 'Quiet') { 'gpu-tuning-quiet.json' } else { 'gpu-tuning-validated.json' })
        $refInfo = [IO.FileInfo]::new($refFile)
        if (-not $refInfo.Exists -or $refInfo.Length -gt 65536 -or ($refInfo.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'A local GPU profile is missing or invalid.'
        }
        try { $saved = [IO.File]::ReadAllText($refFile) | ConvertFrom-Json -ErrorAction Stop }
        catch { throw 'The local GPU profile could not be read.' }
        if ($saved.gpu -isnot [string] -or $saved.gpu.Trim() -ne $model -or $saved.count -ne 120 -or
            -not (Test-ProfileTable $saved.table)) { throw 'The local GPU profile model or settings table is invalid.' }
        if ($saved.driver -isnot [string] -or $saved.driver.Trim() -cne $driver) {
            Out-R $false $false 'The saved driver version is missing or differs from the installed driver.' @() $true
            exit 2
        }
    }
$code = @'
using System; using System.Runtime.InteropServices;
public static class UccOd8Restore {
  public delegate IntPtr MallocCb(int size); static MallocCb keep = new MallocCb(s => Marshal.AllocHGlobal(s));
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Main_Control_Create(MallocCb cb, int e, out IntPtr ctx);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Main_Control_Destroy(IntPtr ctx);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr ctx, out int n);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Adapter_Active_Get(IntPtr ctx, int idx, out int a);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Overdrive_Caps(IntPtr ctx, int idx, out int s, out int e, out int v);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Overdrive8_Init_Setting_Get(IntPtr ctx, int idx, IntPtr s);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Overdrive8_Current_Setting_Get(IntPtr ctx, int idx, IntPtr s);
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Overdrive8_Setting_Set(IntPtr ctx, int idx, IntPtr set, IntPtr cur);
  public const int N = 120;
  static IntPtr ctx = IntPtr.Zero; public static int Adapter = -1;
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
  struct AdapterInfo {
    public int Size, Index;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Udid;
    public int Bus, Device, Function, Vendor;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Name;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string DisplayName;
    public int Present, Exists;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string DriverPath;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string DriverPathExt;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=256)] public string Pnp;
    public int OsDisplayIndex;
  }
  [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("atiadlxx.dll", CallingConvention=CallingConvention.Cdecl)] static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr ctx, [In, Out] AdapterInfo[] adapters, int size);
  public static bool Open() {
    Adapter = -1;
    if (ADL2_Main_Control_Create(keep, 1, out ctx) != 0 || ctx == IntPtr.Zero) return false;
    int n;
    if (ADL2_Adapter_NumberOfAdapters_Get(ctx, out n) != 0 || n < 1 || n > 64) return false;
    int size = Marshal.SizeOf(typeof(AdapterInfo));
    var all = new AdapterInfo[n];
    for (int i = 0; i < n; i++) all[i].Size = size;
    if (ADL2_Adapter_AdapterInfo_Get(ctx, all, n * size) != 0) return false;
    AdapterInfo first = new AdapterInfo();
    foreach (var card in all) {
      if (card.Present == 0 || (card.Vendor != 1002 && card.Vendor != 0x1002) ||
          !string.Equals((card.Name ?? "").Trim(), "AMD Radeon RX 6950 XT", StringComparison.OrdinalIgnoreCase)) continue;
      int active, supported, enabled, version;
      if (card.Index < 0 || card.Bus < 0 || card.Device < 0 || card.Function < 0 ||
          ADL2_Adapter_Active_Get(ctx, card.Index, out active) != 0) return false;
      if (active == 0) continue;
      if (ADL2_Overdrive_Caps(ctx, card.Index, out supported, out enabled, out version) != 0 || supported == 0 || version != 8) return false;
      if (Adapter == -1) { Adapter = card.Index; first = card; }
      else if (first.Bus != card.Bus || first.Device != card.Device || first.Function != card.Function) return false;
    }
    return Adapter != -1;
  }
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
    if (-not ('UccOd8Restore' -as [type])) { Add-Type -TypeDefinition $code }
    $opened = $true
    if (-not [UccOd8Restore]::Open()) { throw 'AMD Overdrive8 could not identify a unique supported active adapter.' }
    $cur = [UccOd8Restore]::Current()
    $init = [UccOd8Restore]::Init()
    if (-not $cur -or -not $init -or -not (Test-ProfileTable $cur)) { throw 'GPU driver settings are unavailable.' }
    $want = @{}
    if ($TestSet) {
        foreach ($p in $TestSet) {
            if ($p -notmatch '^([0-9]{1,3})=(-?[0-9]{1,10})$' -or [int]$Matches[1] -ge 120) { throw 'Invalid manual GPU setting.' }
            $want[[int]$Matches[1]] = [int]$Matches[2]
        }
    } else {
        for ($i = 0; $i -lt [UccOd8Restore]::N; $i++) {
            if ($Defaults -and $init[4 * $i] -eq 0) { continue }
            $value = if ($Defaults) { $init[4 * $i + 3] } else { [int]$saved.table[$i] }
            if ($cur[$i] -ne $value) { $want[$i] = $value }
        }
    }
    # This driver requires paired maximum and minimum clock requests.
    if ($want.ContainsKey(1) -and -not $want.ContainsKey(0)) { $want[0] = [int]$cur[0] }
    if ($want.ContainsKey(0) -and -not $want.ContainsKey(1)) { $want[1] = [int]$cur[1] }
    $diffs = @(); $ids = @(); $vals = @(); $bad = @()
    $expected = $cur.Clone()
    foreach ($i in ($want.Keys | Sort-Object)) {
        $fid = $init[4 * $i]; $mn = $init[4 * $i + 1]; $mx = $init[4 * $i + 2]
        $d = [ordered]@{ index = $i; now = $cur[$i]; want = $want[$i]; min = $mn; max = $mx }
        $factory = $want[$i] -eq $init[4 * $i + 3]
        if ($fid -eq 0 -or $mn -gt $mx -or (-not $factory -and ($want[$i] -lt $mn -or $want[$i] -gt $mx))) {
            $bad += $d
        } else { $ids += $i; $vals += $want[$i]; $expected[$i] = $want[$i] }
        $diffs += $d
    }
    if ($bad.Count -or -not (Test-ProfileTable $expected)) { Out-R $false $false 'Invalid or unsupported driver settings. Nothing written.' $diffs; exit 1 }
    $after = $cur
    if ($ids.Count -and -not $WhatIf) {
        $written = $true
        $rc = [UccOd8Restore]::Set([int[]]$ids, [int[]]$vals)
        Start-Sleep -Milliseconds 500
        $after = [UccOd8Restore]::Current()
        if ($rc -ne 0 -or -not $after) { throw 'The GPU write or readback failed. Verify the driver settings.' }
        for ($i = 0; $i -lt $expected.Length; $i++) {
            if ($after[$i] -ne $expected[$i]) { throw "Readback did not match at setting $i. Verify the driver settings." }
        }
    }
    $live = "max $($after[0]) MHz, min $($after[1]) MHz, $($after[37]) mV, VRAM $($after[8]) MHz, power limit $($after[9])%"
    if ($WhatIf) { Out-R $true $false "Preview only. $($ids.Count) differences for $effProfile." $diffs; exit 0 }
    if ($SelectProfile) {
        try {
            Save-Selection
            # An automated Stock selection created its own pause under the mutex.
            # Verified Stock now blocks retuning through gpu-stock.flag instead.
            if (-not $FromAutomation -or $Defaults) { [IO.File]::Delete($pause) }
            $selected = $true
        }
        catch { throw 'The GPU settings were verified but saving the restore policy failed. Check the selection flags.' }
    }
    Out-R $true $written "$effProfile settings verified against the driver ($($ids.Count) values written)." $diffs
} catch {
    Out-R $false $written $_.Exception.Message @()
    exit 1
} finally {
    if ($opened) { [UccOd8Restore]::Close() }
    if ($locked) { $gate.ReleaseMutex() }
    $gate.Dispose()
}
exit 0
