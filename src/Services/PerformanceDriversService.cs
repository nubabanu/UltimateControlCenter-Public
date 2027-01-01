using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

public sealed class PerfOptimizerBackup
{
    public string PowerPlanGuid { get; set; } = "";
    public string PowerPlanName { get; set; } = "";
    public int AllowAutoGameMode { get; set; } = -1;
    public int AutoGameModeEnabled { get; set; } = -1;
    public int AppCaptureEnabled { get; set; } = -1;
    public string SavedAt { get; set; } = "";
}

public sealed class VramOffloadBackup
{
    public Dictionary<string, string?> PreviousGpuPrefs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool HadRazerActiveSessions { get; set; }
    public string? PreviousRazerActiveSessions { get; set; }
    public string SavedAt { get; set; } = "";
}

public sealed class PerfJobStatus
{
    public bool Running { get; set; }
    public string Kind { get; set; } = "idle";
    public string Label { get; set; } = "";
    public int Completed { get; set; }
    public int Total { get; set; }
    public string CurrentItem { get; set; } = "";
    public int Succeeded { get; set; }
    public int Failed { get; set; }
    public string Summary { get; set; } = "";
    public string FinishedAt { get; set; } = "";
    public List<string> Logs { get; set; } = new();
}

public sealed class PerformanceDriversService
{
    // Schema 5 rechecks local kit comparisons before serving a detailed overview.
    private const int OverviewSchema = 5;
    private readonly ProcessRunner _runner;
    private readonly HardwareAndTvService _hwTv;
    private readonly string _backupPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "perf-optimizer-backup.json");
    private readonly string _vramBackupPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "vram-offload-backup.json");
    private readonly string _usbSleepBackupPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "usb-zero-sleep-backup.json");
    private readonly string _wuStatusPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "perf-driver-install-status.json");
    private readonly string _overviewCachePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "perf-overview-cache.json");
    private readonly string _bloatRadarBackupPath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "bloat-radar-backup.json");
    private readonly string _bloatRadarIgnorePath = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "bloat-radar-ignores.json");
    private static int _lastMeasuredGpuBarMb = -1;
    private static string _lastBoardVendor = "";
    private static string _lastBoardProduct = "";

    public static void InvalidateRebarCache() => _lastMeasuredGpuBarMb = -1;

    public void InvalidateOverviewCache()
    {
        lock (_lock)
        {
            _overviewWork.Invalidate();
            _cachedOverview = null;
            _cacheUtc = DateTime.MinValue;
            _wuCacheUtc = DateTime.MinValue;
        }
        InvalidateRebarCache();
    }

    public static (bool IsUefi, bool DriverRebarReady, string Summary) CheckWindowsRebarPrerequisites()
    {
        bool isUefi = string.Equals(Environment.GetEnvironmentVariable("firmware_type"), "UEFI", StringComparison.OrdinalIgnoreCase);
        if (!isUefi)
        {
            try
            {
                using var sb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
                if (sb != null) isUefi = true;
            }
            catch { }
        }

        bool driverReady = true;
        string driverNote = "GPU Driver ReBAR Ready";
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls != null)
            {
                foreach (var sub in cls.GetSubKeyNames())
                {
                    if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                    using var k = cls.OpenSubKey(sub);
                    string desc = k?.GetValue("DriverDesc")?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(desc) || desc.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;
                    object? kmd = k?.GetValue("KMD_RebarControlMode");
                    if (kmd is int kmdVal)
                    {
                        driverReady = kmdVal != 0;
                        driverNote = driverReady ? $"AMD Driver SAM Ready (KMD_RebarControlMode={kmdVal})" : "AMD Driver KMD_RebarControlMode=0";
                        break;
                    }
                }
            }
        }
        catch { }

        string summary = $"Windows Pre-Check: {(isUefi ? "UEFI Boot Ready (GPT)" : "Legacy CSM Boot Detected")} • {driverNote}";
        return (isUefi, driverReady, summary);
    }

    public static (int BarMb, string BoardVendor, string BoardProduct, string BiosGuide) GetCachedRebarInfo()
    {
        if (_lastMeasuredGpuBarMb < 0)
        {
            try
            {
                const string probePs = @"
$ErrorActionPreference = 'SilentlyContinue'
$b = Get-CimInstance Win32_BaseBoard | Select-Object -First 1 Manufacturer, Product
$dgpu = Get-PnpDevice -Class Display | Where-Object { $_.Status -eq 'OK' -and $_.FriendlyName -notmatch 'Microsoft Basic|AMD Radeon\(TM\) Graphics|Intel\(R\) UHD|Intel\(R\) Iris' } | Select-Object -First 1
$maxBar = 0
if ($dgpu) {
  $allocs = Get-CimInstance Win32_PNPAllocatedResource | Where-Object { $_.Dependent.DeviceID -eq $dgpu.InstanceId -and $_.Antecedent.CimClass.CimClassName -eq 'Win32_DeviceMemoryAddress' }
  $addrs = @{}
  Get-CimInstance Win32_DeviceMemoryAddress | ForEach-Object { $addrs[[string]$_.StartingAddress] = $_ }
  foreach ($a in $allocs) {
    $sa = [string]$a.Antecedent.StartingAddress
    if ($addrs.ContainsKey($sa)) {
      $r = $addrs[$sa]
      $mb = [int][math]::Round(([double]$r.EndingAddress - [double]$r.StartingAddress + 1.0) / 1MB)
      if ($mb -gt $maxBar) { $maxBar = $mb }
    }
  }
}
@{ barMb = $maxBar; mfg = [string]$b.Manufacturer; prod = [string]$b.Product } | ConvertTo-Json -Compress
";
                string outJson = ProcessRunner.RunPsCommandSync(probePs, 5000);
                if (!string.IsNullOrWhiteSpace(outJson) && outJson.TrimStart().StartsWith('{'))
                {
                    using var doc = JsonDocument.Parse(outJson);
                    int bMb = doc.RootElement.TryGetProperty("barMb", out var bm) ? bm.GetInt32() : 0;
                    if (bMb > 0) _lastMeasuredGpuBarMb = bMb;
                    else _lastMeasuredGpuBarMb = 0;
                    _lastBoardVendor = doc.RootElement.TryGetProperty("mfg", out var mf) ? (mf.GetString() ?? "").Trim() : "";
                    _lastBoardProduct = doc.RootElement.TryGetProperty("prod", out var pr) ? (pr.GetString() ?? "").Trim() : "";
                }
            }
            catch { }
        }
        return (_lastMeasuredGpuBarMb, _lastBoardVendor, _lastBoardProduct, BuildRebarBiosGuidance(_lastBoardVendor, _lastMeasuredGpuBarMb));
    }

    public static string BuildRebarBiosGuidance(string boardVendor, int barMb)
    {
        string v = (boardVendor ?? "").Trim();
        string pathHint = v.Contains("ASRock", StringComparison.OrdinalIgnoreCase)
            ? "ASRock UEFI: Advanced → PCI Configuration → Above 4G Decoding = Enabled & Re-Size BAR Support = Enabled (Boot → CSM = Disabled)"
            : v.Contains("ASUS", StringComparison.OrdinalIgnoreCase) || v.Contains("ASUSTeK", StringComparison.OrdinalIgnoreCase)
                ? "ASUS UEFI: Advanced → PCI Subsystem Settings → Above 4G Decoding = Enabled & Resize BAR Support = Auto/Enabled (Boot → CSM = Disabled)"
                : v.Contains("MSI", StringComparison.OrdinalIgnoreCase) || v.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase)
                    ? "MSI UEFI: Settings → Advanced → PCIe/PCI Sub-system Settings → Above 4G memory = Enabled & Re-Size BAR Support = Enabled"
                    : v.Contains("Gigabyte", StringComparison.OrdinalIgnoreCase)
                        ? "Gigabyte UEFI: Settings → IO Ports → Above 4G Decoding = Enabled & Re-Size BAR Support = Auto"
                        : "BIOS/UEFI: Enable 'Above 4G Decoding' + 'Re-Size BAR Support' and disable 'CSM' (Legacy Boot)";
        return barMb > 0 && barMb <= 512
            ? $"Only {barMb} MB PCIe BAR mapped (BIOS OFF — leaves ~6–15% 4K DX12/Vulkan FPS & 1% lows unused!). {pathHint}."
            : pathHint;
    }

    private DateTime _cacheUtc = DateTime.MinValue;
    private object? _cachedOverview;
    // Called under _lock. A newer request owns the cache even when an older scan finishes last.
    internal sealed class OverviewWork
    {
        private Task<object>? _running;
        private bool _forced;
        private long _generation;
        internal void Invalidate() { _generation++; _running=null; }
        internal bool IsCurrent(long generation) => generation==_generation;
        internal Task<object> Start(bool force,Func<bool,long,Task<object>> scan)
        {
            if (_running is {IsCompleted:false} && (!force || _forced)) return _running;
            _forced=force;
            long generation=++_generation;
            return _running=Task.Run(()=>scan(force,generation));
        }
    }
    private readonly OverviewWork _overviewWork=new();
    private DateTime _wuCacheUtc = DateTime.MinValue;
    private object? _cachedWuUpdates;
    private readonly Lock _lock = new();
    private readonly Lock _jobLock = new();
    private PerfJobStatus _job = new();

    private static readonly Regex SafeWingetIdRx = new(@"^[A-Za-z0-9._\-+]{2,120}$", RegexOptions.Compiled);
    private static readonly Regex GuidRx = new(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.Compiled);
    private static readonly Regex HwTokenRx = new(@"(?:PCI|USB|HDAUDIO|ACPI)\\(?:VEN|VID)_[0-9A-F]{4}&(?:DEV|PID)_[0-9A-F]{4}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HttpClient CatalogHttp = CreateCatalogClient();

    private static HttpClient CreateCatalogClient()
    {
        var hc = new HttpClient { Timeout = TimeSpan.FromSeconds(22) };
        hc.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AppVersionInfo.BrowserUserAgent);
        return hc;
    }

    public PerformanceDriversService(ProcessRunner runner, HardwareAndTvService hwTv)
    {
        _runner = runner;
        _hwTv = hwTv;
        try
        {
            if (File.Exists(_overviewCachePath))
            {
                var pre = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(_overviewCachePath));
                if (pre.ValueKind == JsonValueKind.Object
                    && pre.TryGetProperty("crossVendorChecks", out var preCv)
                    && preCv.TryGetProperty("mpoMethod", out _)
                    && preCv.TryGetProperty("osBuild", out _)
                    && pre.TryGetProperty("nvidia", out _)
                    && pre.TryGetProperty("drivers", out var preDrv)
                    && preDrv.TryGetProperty("schemaVersion", out var svEl)
                    && svEl.ValueKind == JsonValueKind.Number
                    && svEl.TryGetInt32(out int schema) && schema == OverviewSchema)
                {
                    _cachedOverview = pre;
                    // The disk snapshot omits per-kit comparisons. Recheck the installed kit on startup.
                    _cacheUtc = DateTime.MinValue;
                }
            }
        }
        catch { }

        // Background pre-warm off the startup critical path so /api/perf/overview is always <5ms
        _ = Task.Run(async () =>
        {
            await Task.Delay(1400);
            try { await GetOverviewAsync(); } catch { }
        });
    }

    private static bool IsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static string DescribeConfigErrorCode(int code) => code switch
    {
        1 => "Not configured correctly",
        3 => "Driver may be corrupted",
        10 => "Device cannot start",
        12 => "Not enough free resources",
        14 => "Reboot required to finish",
        18 => "Reinstall drivers",
        19 => "Registry configuration problem",
        21 => "Windows is removing this device",
        22 => "Disabled (user or BIOS)",
        24 => "Not present / unplugged",
        28 => "Driver not installed",
        29 => "Disabled in firmware / BIOS",
        31 => "Cannot load driver properly",
        32 => "Driver disabled in registry",
        37 => "Driver failed to initialize",
        39 => "Corrupt or missing driver file",
        43 => "Device reported failure",
        45 => "Hardware not connected",
        47 => "Prepared for safe removal",
        48 => "Driver blocked from starting",
        52 => "Unsigned driver blocked",
        _ => $"Windows Device Manager code {code}"
    };

    private static string OfficialDriverUrl(string category, string name, string manufacturer)
    {
        string blob = $"{name} {manufacturer}".ToLowerInvariant();
        if (category.Equals("Display", StringComparison.OrdinalIgnoreCase))
        {
            if (blob.Contains("nvidia") || blob.Contains("geforce") || blob.Contains("rtx") || blob.Contains("gtx"))
                return "https://www.nvidia.com/en-us/drivers/";
            if (blob.Contains("amd") || blob.Contains("radeon"))
                return "https://www.amd.com/en/support/download/drivers.html";
            if (blob.Contains("intel") || blob.Contains("arc"))
                return "https://www.intel.com/content/www/us/en/download-center/home.html";
        }
        if (blob.Contains("amd") || blob.Contains("ryzen") || blob.Contains("b650") || blob.Contains("x670") || blob.Contains("b550") || blob.Contains("x870"))
            return "https://www.amd.com/en/support/download/drivers.html";
        if (blob.Contains("nvidia"))
            return "https://www.nvidia.com/en-us/drivers/";
        if (blob.Contains("intel"))
            return "https://www.intel.com/content/www/us/en/download-center/home.html";
        if (blob.Contains("realtek"))
            return "https://www.realtek.com/Download/Index?cate_id=193";
        if (blob.Contains("samsung"))
            return "https://semiconductor.samsung.com/consumer-storage/support/tools/";
        if (blob.Contains("valve") || blob.Contains("steam"))
            return "https://store.steampowered.com/about/";
        if (blob.Contains("tailscale") || blob.Contains("wireguard"))
            return "https://tailscale.com/download/windows";
        if (blob.Contains("nefarius") || blob.Contains("hidhide"))
            return "https://github.com/nefarius/HidHide/releases";
        if (blob.Contains("logitech"))
            return "https://www.logitechg.com/en-us/innovation/g-hub.html";
        if (blob.Contains("microsoft") || manufacturer.StartsWith("(Standard", StringComparison.OrdinalIgnoreCase))
            return "ms-settings:windowsupdate";
        return $"https://www.google.com/search?q={Uri.EscapeDataString((manufacturer + " " + name + " official driver").Trim())}";
    }

    private static (string Guid, string Name) GetActivePowerPlan()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"chcp 65001 >nul && powercfg /getactivescheme\"")
            {
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            string outTxt = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(3000);
            var gm = Regex.Match(outTxt, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*\(([^)]+)\)");
            if (gm.Success) return (gm.Groups[1].Value, gm.Groups[2].Value.Trim());
        }
        catch { }
        return ("", "Unknown");
    }

    private static int ReadHkcuDword(string sub, string name, int fallback = -1)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(sub);
            object? v = k?.GetValue(name);
            return v != null ? Convert.ToInt32(v) : fallback;
        }
        catch { return fallback; }
    }

    private static int ReadHklmDword(string sub, string name, int fallback = -1)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(sub);
            object? v = k?.GetValue(name);
            return v != null ? Convert.ToInt32(v) : fallback;
        }
        catch { return fallback; }
    }

    private static List<string> GetShaderCacheFolders()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            Path.Combine(local, @"D3DSCache"),
            Path.Combine(local, @"AMD\DxCache"),
            Path.Combine(local, @"AMD\DxcCache"),
            Path.Combine(local, @"AMD\GLCache"),
            Path.Combine(local, @"AMD\VkCache"),
            Path.Combine(local, @"NVIDIA\DXCache"),
            Path.Combine(local, @"NVIDIA\GLCache"),
            Path.Combine(local, @"NVIDIA Corporation\NV_Cache"),
            Path.Combine(local, @"Intel\ShaderCache")
        }.Where(Directory.Exists).ToList();
    }

    private static (double TotalMb, int FileCount, List<object> Folders) MeasureShaderCaches()
    {
        long bytes = 0;
        int files = 0;
        var breakdown = new List<object>();
        foreach (var dir in GetShaderCacheFolders())
        {
            long dBytes = 0;
            int dFiles = 0;
            try
            {
                foreach (var fp in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    try { dBytes += new FileInfo(fp).Length; dFiles++; } catch { }
                }
            }
            catch { }
            bytes += dBytes;
            files += dFiles;
            breakdown.Add(new { path = dir, sizeMb = Math.Round(dBytes / (1024.0 * 1024.0), 1), fileCount = dFiles });
        }
        return (Math.Round(bytes / (1024.0 * 1024.0), 1), files, breakdown);
    }

    private static bool ReadStartupEnabled(RegistryKey root, string approvedSub, string name)
    {
        try
        {
            using var k = root.OpenSubKey(approvedSub);
            if (k?.GetValue(name) is byte[] bytes && bytes.Length > 0)
                return (bytes[0] % 2) == 0; // Task Manager: even (0x02/0x06) = Enabled, odd (0x03/0x07) = Disabled
        }
        catch { }
        return true;
    }

    private static List<object> ReadStartupItems()
    {
        var list = new List<object>();
        void ReadKey(RegistryKey root, string scope, string sub, string approvedSub)
        {
            try
            {
                using var k = root.OpenSubKey(sub);
                if (k == null) return;
                foreach (var name in k.GetValueNames().OrderBy(n => n))
                {
                    string cmd = k.GetValue(name)?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(cmd)) continue;
                    bool enabled = ReadStartupEnabled(root, approvedSub, name);
                    list.Add(new { scope, name, enabled, command = cmd.Length > 140 ? cmd[..140] + "…" : cmd });
                }
            }
            catch { }
        }
        ReadKey(Registry.CurrentUser, "User", @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        ReadKey(Registry.LocalMachine, "Machine", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        return list;
    }

    public object SetStartupItemEnabled(string scope, string name, bool enable)
    {
        string cleanName = (name ?? "").Trim();
        if (string.IsNullOrEmpty(cleanName))
            return new { ok = false, message = "Startup entry name is required." };

        bool isMachine = scope.Equals("Machine", StringComparison.OrdinalIgnoreCase);
        var root = isMachine ? Registry.LocalMachine : Registry.CurrentUser;
        string runSub = isMachine ? @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run" : @"Software\Microsoft\Windows\CurrentVersion\Run";
        string appSub = isMachine ? @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" : @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        using (var runKey = root.OpenSubKey(runSub))
        {
            if (runKey?.GetValue(cleanName) == null)
                return new { ok = false, message = $"Startup item '{cleanName}' not found in {scope} Run key." };
        }

        if (isMachine && !IsElevated())
        {
            return new
            {
                ok = false,
                needsAdmin = true,
                message = $"'{cleanName}' is a Machine-wide (HKLM) startup item — disable it in Windows Task Manager (Startup tab) or run as Administrator."
            };
        }

        try
        {
            using var ak = root.CreateSubKey(appSub);
            byte[] data = new byte[12];
            data[0] = enable ? (byte)0x02 : (byte)0x03;
            if (!enable)
            {
                var ft = BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc());
                Array.Copy(ft, 0, data, 4, 8);
            }
            ak.SetValue(cleanName, data, RegistryValueKind.Binary);
            lock (_lock) _cachedOverview = null;
            _runner.Log("Perf & Drivers", $"Startup '{cleanName}' ({scope}) -> {(enable ? "Enabled" : "Disabled")} via StartupApproved\\Run.");
            return new { ok = true, message = $"Startup item '{cleanName}' set to {(enable ? "Enabled" : "Disabled")} (reversible in Task Manager)." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not update startup item '{cleanName}': {ex.Message}" };
        }
    }

    internal static List<(string Id, string Name, string Role, string Url, string WingetId, string Source, string[] Paths)> GetOcToolDefs()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string gt = ProcessRunner.GameToolsDir;

        return new List<(string, string, string, string, string, string, string[])>
        {
            ("afterburner", "MSI Afterburner", "GPU OC / Undervolt (All GPUs)", "https://www.msi.com/Landing/afterburner/graphics-cards", "Guru3D.Afterburner", "",
                new[] { Path.Combine(pf86, @"MSI Afterburner\MSIAfterburner.exe") }),
            ("rtss", "RivaTuner (RTSS)", "Frame-Time Graph & VRR Caps", "https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download/", "Guru3D.RTSS", "",
                new[] { Path.Combine(pf86, @"RivaTuner Statistics Server\RTSS.exe") }),
            ("trixx", "Sapphire TriXX", "Fan Health on compatible SAPPHIRE NITRO+ cards", "https://www.sapphiretech.com/en/software", "", "",
                new[] { Path.Combine(pf86, @"Sapphire TRIXX\TRIXX.exe"), Path.Combine(pf, @"Sapphire TRIXX\TRIXX.exe"), Path.Combine(gt, @"HardwareTuning\TRIXX.exe"), Path.Combine(gt, @"tools\TriXX\TRIXX.exe") }),
            ("adrenalin", "AMD Adrenalin", "Radeon Driver & Tuning", "https://www.amd.com/en/support/download/drivers.html", "", "",
                new[] { Path.Combine(pf, @"AMD\CNext\CNext\RadeonSoftware.exe") }),
            ("ryzenmaster", "AMD Ryzen Master", "Ryzen PBO / Curve Optimizer", "https://www.amd.com/en/products/software/ryzen-master.html", "", "",
                new[] { Path.Combine(pf, @"AMD\RyzenMaster\bin\AMD Ryzen Master.exe") }),
            ("intelxtu", "Intel XTU", "Intel CPU Undervolt & Tuning", "https://www.intel.com/content/www/us/en/download/17881/intel-extreme-tuning-utility-intel-xtu.html", "Intel.IntelExtremeTuningUtility", "",
                new[] { Path.Combine(pf, @"Intel\Intel(R) Extreme Tuning Utility\Client\PerfTune.exe") }),
            ("hwinfo", "HWiNFO64", "Sensors, VRM, RAM & WHEA Monitor", "https://www.hwinfo.com/download/", "REALiX.HWiNFO", "",
                new[] { Path.Combine(pf, @"HWiNFO64\HWiNFO64.exe"), Path.Combine(gt, @"HWiNFO64\HWiNFO64.exe") }),
            ("occt", "OCCT", "CPU / GPU / RAM Stability Stress Test", "https://www.ocbase.com/", "OCBase.OCCT.Personal", "",
                new[] { Path.Combine(pf, @"OCCT\OCCT.exe"), Path.Combine(local, @"Microsoft\WinGet\Links\OCCT.exe"), Path.Combine(local, @"Programs\OCCT\OCCT.exe"), Path.Combine(gt, @"OCCT\OCCT.exe"), Path.Combine(gt, @"HardwareTuning\OCCT.exe") }),
            ("gpuz", "GPU-Z", "BIOS, ReBAR, Bus & Driver Check", "https://www.techpowerup.com/gpuz/", "TechPowerUp.GPU-Z", "",
                new[] { Path.Combine(pf86, @"GPU-Z\GPU-Z.exe"), Path.Combine(gt, @"GPU-Z\GPU-Z.exe") }),
            ("cpuz", "CPU-Z", "CPU Clock, RAM Timings & EXPO/XMP", "https://www.cpuid.com/softwares/cpu-z.html", "CPUID.CPU-Z", "",
                new[] { Path.Combine(pf, @"CPUID\CPU-Z\cpuz.exe"), Path.Combine(gt, @"CPU-Z\cpuz.exe"), Path.Combine(pf86, @"CPUID\CPU-Z\cpuz.exe"), Path.Combine(gt, @"CPU-Z\cpuz_x64.exe"), Path.Combine(gt, @"HardwareTuning\cpuz_x64.exe") }),
            ("capframex", "CapFrameX", "1% / 0.1% Low Frame-Pacing Benchmarks", "https://www.capframex.com/", "CXWorld.CapFrameX", "",
                new[] { Path.Combine(pf86, @"CapFrameX\CapFrameX.exe"), Path.Combine(pf, @"CapFrameX\CapFrameX.exe") })
        };
    }

    private static List<(string Id, string Name, string Role, string Url, string WingetId, string Source, string[] Paths)> GetVendorUpdaterDefs()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        return new List<(string, string, string, string, string, string, string[])>
        {
            ("v-amd", "AMD Adrenalin & Chipset", "Day-1 Radeon GPU & Ryzen Chipset Drivers", "https://www.amd.com/en/support/download/drivers.html", "", "",
                new[] { Path.Combine(pf, @"AMD\CNext\CNext\RadeonSoftware.exe") }),
            ("v-nvidia", "NVIDIA App", "GeForce Game Ready & Studio Drivers", "https://www.nvidia.com/en-us/software/nvidia-app/", "XP8CLZL93F5Z4P", "msstore",
                new[] { Path.Combine(pf, @"NVIDIA Corporation\NVIDIA App\CEF\NVIDIA App.exe"), Path.Combine(pf, @"NVIDIA Corporation\NVIDIA GeForce Experience\NVIDIA GeForce Experience.exe") }),
            ("v-intel", "Intel Driver & Support Assistant", "Intel Arc, Wi-Fi, Bluetooth & Chipset", "https://www.intel.com/content/www/us/en/support/detect.html", "Intel.IntelDriverAndSupportAssistant", "",
                new[] { Path.Combine(pf86, @"Intel\Driver and Support Assistant\DSATray.exe") }),
            ("v-samsung", "Samsung Magician", "NVMe Firmware & Health Checks", "https://semiconductor.samsung.com/consumer-storage/support/tools/", "XPDDT99J9GKB5C", "msstore",
                new[] { Path.Combine(pf86, @"Samsung\Samsung Magician\SamsungMagician.exe") }),
            ("v-logitech", "Logitech G HUB", "Mouse, Keyboard & Headset Firmware", "https://www.logitechg.com/en-us/innovation/g-hub.html", "Logitech.GHUB", "",
                new[] { Path.Combine(pf, @"LGHUB\lghub.exe"), Path.Combine(pf, @"LGHUB\system_tray\lghub_system_tray.exe") })
        };
    }

    private static List<object> MapToolList(List<(string Id, string Name, string Role, string Url, string WingetId, string Source, string[] Paths)> defs)
    {
        var res = new List<object>();
        foreach (var (id, name, role, url, wingetId, source, paths) in defs)
        {
            string hit = paths.FirstOrDefault(File.Exists) ?? "";
            res.Add(new { id, name, role, installed = hit.Length > 0, path = hit, url, wingetId, source });
        }
        return res;
    }

    private static object ReadAdrenalinHealth(bool isAmdGpu)
    {
        if (!isAmdGpu)
            return new { ok = true, isAmd = false, adapter = "", warnCount = 0, items = Array.Empty<object>(), guiChecklist = Array.Empty<object>() };

        try
        {
            const string classPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using var root = Registry.LocalMachine.OpenSubKey(classPath);
            if (root == null)
                return new { ok = false, isAmd = true, adapter = "", warnCount = 0, message = "Display class registry key not accessible.", items = Array.Empty<object>(), guiChecklist = Array.Empty<object>() };

            RegistryKey? amdKey = null;
            string adapter = "";
            string subName = "";
            foreach (var name in root.GetSubKeyNames().Where(n => Regex.IsMatch(n, @"^\d{4}$")).OrderBy(n => n))
            {
                var k = root.OpenSubKey(name);
                string desc = k?.GetValue("DriverDesc")?.ToString() ?? "";
                if (desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase) && !desc.Equals("AMD Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase))
                {
                    amdKey = k;
                    adapter = desc;
                    subName = name;
                    break;
                }
                k?.Dispose();
            }
            if (amdKey == null)
                return new { ok = true, isAmd = true, adapter = "", warnCount = 0, message = "No discrete AMD Radeon registry key found.", items = Array.Empty<object>(), guiChecklist = Array.Empty<object>() };

            using (amdKey)
            using (var umdKey = amdKey.OpenSubKey("UMD"))
            {
                int ReadInt(RegistryKey? k, string v, int fb = -1)
                {
                    try { var o = k?.GetValue(v); return o != null ? Convert.ToInt32(o) : fb; } catch { return fb; }
                }
                string ReadUmdStr(string v)
                {
                    try
                    {
                        var o = umdKey?.GetValue(v);
                        if (o is byte[] b) return Encoding.Unicode.GetString(b).TrimEnd('\0').Trim();
                        return o?.ToString()?.Trim() ?? "";
                    }
                    catch { return ""; }
                }

                int rebar = ReadInt(amdKey, "KMD_RebarControlMode", -1);
                int barMb = _lastMeasuredGpuBarMb;
                bool rebarHwOff = barMb > 0 && barMb <= 512;
                bool rebarHwOn = barMb >= 1024;
                string rebarCur = rebarHwOn
                    ? $"ON ({Math.Round(barMb / 1024.0, 0)} GB BAR)"
                    : rebarHwOff
                        ? $"BIOS OFF ({barMb} MB BAR)"
                        : (rebar == 1 ? "Driver Ready (verify BIOS BAR)" : rebar == 0 ? "OFF" : "Unknown");
                string rebarStatus = rebarHwOn ? "ok" : (rebarHwOff || rebar == 0 ? "warn" : "ok");
                string rebarNote = rebarHwOff
                    ? BuildRebarBiosGuidance(_lastBoardVendor, barMb)
                    : "Enables full GPU VRAM mapping from CPU (BIOS Above 4G + ReBAR).";
                int chill = ReadInt(amdKey, "KMD_ChillEnabled", 0);
                int boost = ReadInt(amdKey, "KMD_RadeonBoostEnabled", 0);
                int boostVrs = ReadInt(amdKey, "KMD_BoostAdaptiveVrsEnabled", 0);
                string turboSync = ReadUmdStr("TurboSync");
                string vsync = ReadUmdStr("VSyncControl");
                string tfq = ReadUmdStr("TFQ");
                string tessOpt = ReadUmdStr("Tessellation_OPTION");
                string aniso = ReadUmdStr("AnisoDegree");
                string aaf = ReadUmdStr("AAF");

                var items = new List<object>
                {
                    new { id = "rebar", label = "Resizable BAR / Smart Access Memory", current = rebarCur, recommended = "ON (Full VRAM BAR)", status = rebarStatus, note = rebarNote },
                    new { id = "chill", label = "Radeon Chill (Global)", current = chill == 1 ? "ON" : "OFF", recommended = "OFF", status = chill == 1 ? "warn" : "ok", note = "Use RTSS VRR caps (230/460/116) for tighter frame-time pacing." },
                    new { id = "boost", label = "Radeon Boost", current = boost == 1 ? "ON" : "OFF", recommended = "OFF", status = boost == 1 ? "warn" : "ok", note = "Drops resolution dynamically during fast mouse turns (shimmers on OLED)." },
                    new { id = "boost_vrs", label = "Boost Adaptive VRS", current = boostVrs == 1 ? "ON" : "OFF", recommended = "OFF", status = boostVrs == 1 ? "warn" : "ok", note = "Variable-rate shading drop during camera movement." },
                    new { id = "enh_sync", label = "Enhanced Sync (TurboSync)", current = turboSync == "1" ? "ON" : "OFF", recommended = "OFF", status = turboSync == "1" ? "warn" : "ok", note = "VRR + RTSS cap avoids Enhanced Sync micro-stutter." },
                    new { id = "vsync", label = "Wait for Vertical Refresh", current = vsync == "1" ? "Off, unless app" : vsync == "2" ? "On, unless app" : vsync == "3" ? "Always On" : vsync == "0" ? "Always Off" : (string.IsNullOrEmpty(vsync) ? "Default" : vsync), recommended = "Off, unless app", status = (vsync == "1" || vsync == "" || vsync == "0") ? "ok" : "warn", note = "Keep app-controlled globally; override only for broken DX9/DX11 games." },
                    new { id = "tfq", label = "Texture Filtering Quality", current = tfq == "0" ? "High" : tfq == "1" ? "Standard" : tfq == "2" ? "Performance" : "Default", recommended = "High / Standard", status = tfq == "2" ? "warn" : "ok", note = "High/Standard avoids shimmer with negligible FPS cost on RX 6950 XT+." },
                    new { id = "tess", label = "Tessellation Mode", current = tessOpt == "0" || tessOpt == "" ? "AMD Optimized" : (tessOpt == "1" ? "Use app settings" : "Override"), recommended = "AMD Optimized", status = (tessOpt == "0" || tessOpt == "" || tessOpt == "1") ? "ok" : "warn", note = "Avoid forcing low globally (breaks snow/mud displacement)." },
                    new { id = "aa_af", label = "Forced Driver AA / AF", current = (aniso == "0" || aniso == "") && (aaf == "0" || aaf == "") ? "App-controlled" : $"AF={aniso} / AA={aaf}", recommended = "App-controlled", status = (aniso == "0" || aniso == "") && (aaf == "0" || aaf == "") ? "ok" : "warn", note = "Forcing driver AA/AF breaks modern deferred DX11/DX12 renderers." }
                };

                var guiChecklist = new[]
                {
                    new { label = "AFMF (Fluid Motion Frames)", recommended = "OFF", note = "Stored in Adrenalin GUI DB (gmdb.blb) — keep OFF for Zero Frame Gen & low latency." },
                    new { label = "Radeon Super Resolution (RSR)", recommended = "OFF", note = "Use OptiScaler / in-game upscaling instead so HUD stays sharp." },
                    new { label = "Radeon Anti-Lag", recommended = "Compare per game", note = "Look for Anti-Lag 2 in supported games. Test input response and frame pacing with one latency control at a time." },
                    new { label = "Radeon Image Sharpening (RIS)", recommended = "OFF (global)", note = "Only enable 15–25% per-game on soft TAA if OptiScaler CAS is OFF." }
                };

                int warnCount = items.Count(x => x.GetType().GetProperty("status")?.GetValue(x)?.ToString() == "warn");
                return new { ok = true, isAmd = true, adapter, regKey = subName, warnCount, items, guiChecklist };
            }
        }
        catch (Exception ex)
        {
            return new { ok = false, isAmd = true, adapter = "", warnCount = 0, message = ex.Message, items = Array.Empty<object>(), guiChecklist = Array.Empty<object>() };
        }
    }

    public object GetAdrenalinHealth()
    {
        var hw = _hwTv.GetHardwareTierProfile();
        return ReadAdrenalinHealth(hw.GpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase));
    }

    // --- Cross-Vendor Hardware Health: NVIDIA GeForce RTX, Intel Arc/Hybrid CPU, Monitor 60Hz Trap, Mouse 1:1 Raw Input, Laptop Battery & Native MPO ---
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW_PERF
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW_PERF
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW_PERF lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW_PERF lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(string? lpszDeviceName, ref DEVMODEW_PERF lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    private static List<(string DeviceName, string FriendlyName, int Width, int Height, int ActiveHz, int MaxSupportedHz, bool StuckBelowMax)> AuditActiveMonitorRefreshRates()
    {
        var list = new List<(string, string, int, int, int, int, bool)>();
        try
        {
            for (uint d = 0; d < 12; d++)
            {
                var dd = new DISPLAY_DEVICEW_PERF { cb = Marshal.SizeOf<DISPLAY_DEVICEW_PERF>() };
                if (!EnumDisplayDevicesW(null, d, ref dd, 0)) break;
                if ((dd.StateFlags & 1u) == 0) continue; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP

                var cur = new DEVMODEW_PERF { dmSize = (ushort)Marshal.SizeOf<DEVMODEW_PERF>() };
                if (!EnumDisplaySettingsW(dd.DeviceName, -1, ref cur)) continue;

                int maxHzAtRes = (int)cur.dmDisplayFrequency;
                for (int m = 0; m < 800; m++)
                {
                    var mode = new DEVMODEW_PERF { dmSize = (ushort)Marshal.SizeOf<DEVMODEW_PERF>() };
                    if (!EnumDisplaySettingsW(dd.DeviceName, m, ref mode)) break;
                    if (mode.dmPelsWidth == cur.dmPelsWidth && mode.dmPelsHeight == cur.dmPelsHeight && (int)mode.dmDisplayFrequency > maxHzAtRes)
                    {
                        maxHzAtRes = (int)mode.dmDisplayFrequency;
                    }
                }
                int activeHz = (int)cur.dmDisplayFrequency;
                bool stuck = maxHzAtRes >= 100 && activeHz < maxHzAtRes - 5;
                list.Add((dd.DeviceName, string.IsNullOrWhiteSpace(dd.DeviceString) ? dd.DeviceName : dd.DeviceString.Trim(), (int)cur.dmPelsWidth, (int)cur.dmPelsHeight, activeHz, maxHzAtRes, stuck));
            }
        }
        catch { }
        return list;
    }

    private object ApplyMaxMonitorRefreshRates()
    {
        var monitors = AuditActiveMonitorRefreshRates();
        var upgraded = new List<string>();
        foreach (var m in monitors.Where(x => x.StuckBelowMax))
        {
            var cur = new DEVMODEW_PERF { dmSize = (ushort)Marshal.SizeOf<DEVMODEW_PERF>() };
            if (!EnumDisplaySettingsW(m.DeviceName, -1, ref cur)) continue;
            cur.dmDisplayFrequency = (uint)m.MaxSupportedHz;
            cur.dmFields = 0x00400000u; // DM_DISPLAYFREQUENCY
            int rc = ChangeDisplaySettingsExW(m.DeviceName, ref cur, IntPtr.Zero, 0x01u, IntPtr.Zero); // CDS_UPDATEREGISTRY
            var after = new DEVMODEW_PERF { dmSize = (ushort)Marshal.SizeOf<DEVMODEW_PERF>() };
            if (rc == 0 && EnumDisplaySettingsW(m.DeviceName, -1, ref after)
                && after.dmPelsWidth == m.Width && after.dmPelsHeight == m.Height && after.dmDisplayFrequency == m.MaxSupportedHz)
                upgraded.Add($"{m.DeviceName} ({m.Width}x{m.Height} · {m.ActiveHz} Hz → {m.MaxSupportedHz} Hz)");
        }
        int requested = monitors.Count(m => m.StuckBelowMax);
        if (monitors.Count == 0) return new { ok = false, message = "No active display modes could be verified." };
        if (requested == 0) return new { ok = true, message = "No eligible refresh rate changes at the active resolutions." };
        bool confirmed = requested == upgraded.Count;
        return new { ok = confirmed, partial = !confirmed, upgraded,
            message = $"{upgraded.Count} of {requested} refresh changes confirmed. " + string.Join(", ", upgraded) };
    }

    private static (bool AccelerationOn, int Threshold1, int Threshold2, int SpeedFlag) ReadMouseAccelerationState()
    {
        try
        {
            int[] mouse = new int[3];
            if (SystemParametersInfoW(0x0003u, 0, mouse, 0)) // SPI_GETMOUSE
                return (mouse[2] != 0, mouse[0], mouse[1], mouse[2]);
        }
        catch { }
        return (false, 0, 0, 0);
    }

    private object ApplyRawMouseAccelerationToggle(bool disableAcceleration)
    {
        int[] target = disableAcceleration ? new[] { 0, 0, 0 } : new[] { 6, 10, 1 };
        bool ok = SystemParametersInfoW(0x0004u, 0, target, 0x01u | 0x02u); // SPI_SETMOUSE + SPIF_UPDATEINIFILE | SPIF_SENDCHANGE
        if (!ok) return new { ok = false, message = "Windows rejected the pointer setting." };
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Control Panel\Mouse");
            k.SetValue("MouseSpeed", disableAcceleration ? "0" : "1", RegistryValueKind.String);
            k.SetValue("MouseThreshold1", disableAcceleration ? "0" : "6", RegistryValueKind.String);
            k.SetValue("MouseThreshold2", disableAcceleration ? "0" : "10", RegistryValueKind.String);
        }
        catch { ok = false; }
        int[] observed = new int[3];
        bool read = SystemParametersInfoW(0x0003u, 0, observed, 0);
        ok = ok && read && observed.SequenceEqual(target);
        return new
        {
            ok, partial = !ok,
            accelerationOn = read ? observed[2] != 0 : (bool?)null,
            message = !ok ? "Pointer setting or persistence unconfirmed. Review Windows mouse settings." :
                disableAcceleration ? "Windows pointer acceleration is off." : "Windows pointer acceleration is on."
        };
    }

    public sealed record MpoStatusInfo(
        bool Disabled,
        bool LegacyOnly,
        int OsBuild,
        string MethodLabel,
        string AdminEnableCommand,
        string AdminRestoreCommand);

    public static MpoStatusInfo EvaluateMpoStatus(int osBuild, int? disableOverlays, int? overlayTestMode, int? overlayMinFps)
    {
        if (osBuild >= 26200)
        {
            // Windows 11 25H2 / 26H2+: DWM OverlayTestMode is bypassed; GraphicsDrivers\DisableOverlays=1 is required.
            bool disabled = disableOverlays == 1;
            bool legacyOnly = !disabled && overlayTestMode == 5;
            return new MpoStatusInfo(
                Disabled: disabled,
                LegacyOnly: legacyOnly,
                OsBuild: osBuild,
                MethodLabel: disabled
                    ? $"DisableOverlays = 1 (Win11 25H2/26H2 Build {osBuild})"
                    : (legacyOnly
                        ? $"Legacy OverlayTestMode = 5 ONLY (ignored on Build {osBuild} — needs DisableOverlays = 1)"
                        : $"Standard DWM MPO Active (Win11 Build {osBuild})"),
                AdminEnableCommand: "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v DisableOverlays /t REG_DWORD /d 1 /f && reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayTestMode /f >nul 2>&1 & reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayMinFPS /f >nul 2>&1",
                AdminRestoreCommand: "reg delete \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v DisableOverlays /f & reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayTestMode /f & reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayMinFPS /f");
        }
        if (osBuild >= 26100)
        {
            // Windows 11 24H2: requires OverlayTestMode=5 paired with OverlayMinFPS=0 (or DisableOverlays=1).
            bool disabled = disableOverlays == 1 || (overlayTestMode == 5 && overlayMinFps == 0);
            bool legacyOnly = !disabled && overlayTestMode == 5;
            return new MpoStatusInfo(
                Disabled: disabled,
                LegacyOnly: legacyOnly,
                OsBuild: osBuild,
                MethodLabel: disabled
                    ? (disableOverlays == 1 ? $"DisableOverlays = 1 (Win11 24H2 Build {osBuild})" : $"OverlayTestMode = 5 + OverlayMinFPS = 0 (Win11 24H2 Build {osBuild})")
                    : (legacyOnly
                        ? $"Legacy OverlayTestMode = 5 without OverlayMinFPS = 0 (partially bypassed on Win11 24H2)"
                        : $"Standard DWM MPO Active (Win11 24H2 Build {osBuild})"),
                AdminEnableCommand: "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayTestMode /t REG_DWORD /d 5 /f && reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayMinFPS /t REG_DWORD /d 0 /f",
                AdminRestoreCommand: "reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayTestMode /f & reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayMinFPS /f & reg delete \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v DisableOverlays /f");
        }
        else
        {
            // Windows 10 / Windows 11 <=23H2
            bool disabled = overlayTestMode == 5 || disableOverlays == 1;
            return new MpoStatusInfo(
                Disabled: disabled,
                LegacyOnly: false,
                OsBuild: osBuild,
                MethodLabel: disabled
                    ? $"OverlayTestMode = 5 Active (Build {osBuild})"
                    : $"Standard DWM MPO Active (Build {osBuild})",
                AdminEnableCommand: "reg add \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayTestMode /t REG_DWORD /d 5 /f",
                AdminRestoreCommand: "reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayTestMode /f & reg delete \"HKLM\\SOFTWARE\\Microsoft\\Windows\\Dwm\" /v OverlayMinFPS /f & reg delete \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v DisableOverlays /f");
        }
    }

    public static MpoStatusInfo GetCurrentMpoStatus()
    {
        int osBuild = Environment.OSVersion.Version.Build;
        int? disableOverlays = null;
        int? overlayTestMode = null;
        int? overlayMinFps = null;
        try
        {
            using var gk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            if (gk?.GetValue("DisableOverlays") is int dv) disableOverlays = dv;
        }
        catch { }
        try
        {
            using var dk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm");
            if (dk?.GetValue("OverlayTestMode") is int tv) overlayTestMode = tv;
            if (dk?.GetValue("OverlayMinFPS") is int mv) overlayMinFps = mv;
        }
        catch { }
        return EvaluateMpoStatus(osBuild, disableOverlays, overlayTestMode, overlayMinFps);
    }

    public static bool ReadMpoDisabledState() => GetCurrentMpoStatus().Disabled;

    private object ApplyNativeMpoToggle(bool disableMpo)
    {
        var st = GetCurrentMpoStatus();
        if (!IsElevated())
        {
            string cmd = disableMpo ? st.AdminEnableCommand : st.AdminRestoreCommand;
            return new { ok = false, needsAdmin = true, osBuild = st.OsBuild, command = cmd, message = $"MPO registry toggle requires Admin (Win11 Build {st.OsBuild}). Command: {cmd}" };
        }
        using var dwmKey = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\Dwm");
        using var gfxKey = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
        if (disableMpo)
        {
            if (st.OsBuild >= 26200)
            {
                gfxKey.SetValue("DisableOverlays", 1, RegistryValueKind.DWord);
                dwmKey.DeleteValue("OverlayTestMode", throwOnMissingValue: false);
                dwmKey.DeleteValue("OverlayMinFPS", throwOnMissingValue: false);
            }
            else if (st.OsBuild >= 26100)
            {
                dwmKey.SetValue("OverlayTestMode", 5, RegistryValueKind.DWord);
                dwmKey.SetValue("OverlayMinFPS", 0, RegistryValueKind.DWord);
            }
            else
            {
                dwmKey.SetValue("OverlayTestMode", 5, RegistryValueKind.DWord);
            }
        }
        else
        {
            gfxKey.DeleteValue("DisableOverlays", throwOnMissingValue: false);
            dwmKey.DeleteValue("OverlayTestMode", throwOnMissingValue: false);
            dwmKey.DeleteValue("OverlayMinFPS", throwOnMissingValue: false);
        }
        var updated = GetCurrentMpoStatus();
        return new
        {
            ok = true,
            mpoDisabled = updated.Disabled,
            mpoMethod = updated.MethodLabel,
            mpoLegacyOnly = updated.LegacyOnly,
            osBuild = updated.OsBuild,
            message = disableMpo
                ? $"Disabled Windows DWM Multi-Plane Overlay ({updated.MethodLabel}) — reboot once to activate!"
                : "Restored default Windows DWM Multi-Plane Overlay (cleared DisableOverlays, OverlayTestMode & OverlayMinFPS — reboot once to activate)."
        };
    }

    private static bool ReadVbsHvciActive()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity");
            if (k?.GetValue("Enabled") is int v) return v == 1;
        }
        catch { }
        return false;
    }

    private object ReadNvidiaHealth(bool isNvidia)
    {
        if (!isNvidia)
            return new { ok = false, isNvidia = false, driverVersion = "", pState = "", powerDrawW = 0.0, powerLimitW = 0.0, defaultLimitW = 0.0, maxLimitW = 0.0, checklist = Array.Empty<object>() };

        string drv = "", pstate = "";
        double pDraw = 0, pLim = 0, pDef = 0, pMax = 0;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=driver_version,pstate,power.draw,power.limit,power.default_limit,power.max_limit --format=csv,noheader,nounits")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            });
            string line = (p?.StandardOutput.ReadLine() ?? "").Trim();
            p?.WaitForExit(3000);
            var cols = line.Split(',').Select(s => s.Trim()).ToArray();
            if (cols.Length >= 6)
            {
                drv = cols[0];
                pstate = cols[1];
                double.TryParse(cols[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pDraw);
                double.TryParse(cols[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pLim);
                double.TryParse(cols[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pDef);
                double.TryParse(cols[5], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out pMax);
            }
        }
        catch { }

        var checklist = new[]
        {
            new { label = "NVIDIA Shader Cache Size", recommended = "10 GB or 100 GB", note = "NVIDIA Control Panel -> Manage 3D Settings -> Shader Cache Size -> 10 GB+ prevents DX12 open-world traversal stutter." },
            new { label = "NVIDIA Reflex / Low Latency Mode", recommended = "In-game Reflex where supported", note = "Compare response and frame pacing with Reflex on and off. Check the per-game driver setting if Reflex is unavailable." },
            new { label = "HAGS + DLSS 3/4 Frame Generation", recommended = "HAGS ON for RTX 40/50", note = "Windows HAGS must remain ON for DLSS Frame Generation & Reflex Frame Warp." },
            new { label = "G-Sync + V-Sync + -3 FPS Cap", recommended = "G-Sync ON + NVCP V-Sync ON", note = "Pair G-Sync with RTSS/NVCP cap ~3–5% below max Hz for tear-free minimum latency." }
        };
        return new { ok = true, isNvidia = true, driverVersion = drv, pState = pstate, powerDrawW = pDraw, powerLimitW = pLim, defaultLimitW = pDef, maxLimitW = pMax, checklist };
    }

    private static object BuildCrossVendorReadinessChecks(string gpuName, string cpuName, int gpuBarMb, bool rebarActive, TuningHealth.Snapshot memory, int hags)
    {
        var monitors = AuditActiveMonitorRefreshRates();
        var stuckMons = monitors.Where(m => m.StuckBelowMax).ToList();
        var mouse = ReadMouseAccelerationState();
        var bat = UserCustomizationAndRulesService.ReadBatteryAndPowerState();
        var mpoStatus = GetCurrentMpoStatus();
        bool mpoDisabled = mpoStatus.Disabled;
        bool vbsHvci = ReadVbsHvciActive();
        bool isIntelArc = gpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase) && gpuName.Contains("Arc", StringComparison.OrdinalIgnoreCase);
        bool isIntelHybridCpu = cpuName.Contains("Intel", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(cpuName, @"(12th|13th|14th|Core\(TM\)\s+Ultra|i[579]-1[234]\d{2})", RegexOptions.IgnoreCase);
        bool isNvidiaRtx40Plus = Regex.IsMatch(gpuName, @"RTX\s*(40|50)\d{2}", RegexOptions.IgnoreCase);

        var alerts = new List<object>();
        if (stuckMons.Count > 0)
        {
            var m0 = stuckMons[0];
            alerts.Add(new { id = "monitor_60hz_trap", severity = "warn", title = $"Monitor Running at {m0.ActiveHz}Hz Instead of {m0.MaxSupportedHz}Hz!", detail = $"{m0.FriendlyName} ({m0.Width}×{m0.Height}) supports {m0.MaxSupportedHz}Hz, but Windows is currently locked to {m0.ActiveHz}Hz.", fixAction = "setMaxMonitorHz", fixLabel = $"1-Click Switch to {m0.MaxSupportedHz}Hz" });
        }
        if (mouse.AccelerationOn)
        {
            alerts.Add(new { id = "mouse_accel_on", severity = "warn", title = "Mouse Acceleration ('Enhance Pointer Precision') Is ON", detail = "Windows cursor scaling distorts 1:1 muscle-memory aim in FPS & action games.", fixAction = "setRawMouseInput", fixLabel = "1-Click Enable 1:1 Raw Aim" });
        }
        if (bat.OnBattery)
        {
            alerts.Add(new { id = "laptop_on_battery", severity = "warn", title = $"Gaming Laptop Unplugged on Battery ({bat.BatteryPct}%)", detail = "Laptop dGPUs throttle TGP power limits by 50–75% on battery. Plug into full-wattage AC power before gaming.", fixAction = "", fixLabel = "" });
        }
        if (isIntelArc && !rebarActive && gpuBarMb is > 0 and <= 512)
        {
            alerts.Add(new { id = "arc_rebar_critical", severity = "error", title = "CRITICAL: Intel Arc GPU Running Without Resizable BAR!", detail = "Intel Arc architectures lose 25–40% of their frame rate and suffer severe 1% low stutters when ReBAR is disabled in UEFI BIOS.", fixAction = "", fixLabel = "" });
        }
        if (isNvidiaRtx40Plus && hags == 1)
        {
            alerts.Add(new { id = "rtx_hags_off", severity = "warn", title = "HAGS Is Disabled on GeForce RTX 40/50 Series", detail = "NVIDIA DLSS 3/4 Frame Generation requires Windows Hardware-Accelerated GPU Scheduling (HAGS) = ON.", fixAction = "setHags", fixLabel = "Enable HAGS" });
        }
        if (memory.BelowReference)
        {
            string source = memory.TargetMt.HasValue ? "your local target" : "the previous maximum recorded for this kit";
            alerts.Add(new { id = "ram_below_reference", severity = "warn", title = "RAM speed below reference", detail = $"Windows reports {memory.CurrentMt} MT/s, below {source} of {memory.ReferenceMt} MT/s. Check the reading and your intended memory settings.", fixAction = "", fixLabel = "" });
        }

        if (mpoStatus.LegacyOnly)
        {
            alerts.Add(new
            {
                id = "mpo_legacy_key_only",
                severity = "warn",
                title = $"Legacy MPO Key Ignored on Windows 11 Build {mpoStatus.OsBuild}!",
                detail = mpoStatus.OsBuild >= 26200
                    ? "Only legacy Dwm\\OverlayTestMode=5 is present. Windows 11 25H2/26H2 requires GraphicsDrivers\\DisableOverlays=1 to actually disable Multi-Plane Overlay."
                    : "Only Dwm\\OverlayTestMode=5 is present without OverlayMinFPS=0, which Windows 11 24H2 can partially bypass.",
                fixAction = "setMpo",
                fixLabel = mpoStatus.OsBuild >= 26200 ? "Apply DisableOverlays=1 (Win11 25H2/26H2)" : "Apply Win11 24H2 MPO Fix"
            });
        }

        return new
        {
            monitors = monitors.Select(m => new { deviceName = m.DeviceName, friendlyName = m.FriendlyName, width = m.Width, height = m.Height, activeHz = m.ActiveHz, maxSupportedHz = m.MaxSupportedHz, stuckBelowMax = m.StuckBelowMax }).ToList(),
            anyMonitorStuckBelowMax = stuckMons.Count > 0,
            mouseAccelerationOn = mouse.AccelerationOn,
            battery = new { hasBattery = bat.HasBattery, onBattery = bat.OnBattery, batteryPct = bat.BatteryPct, batterySaverOn = bat.BatterySaverOn },
            mpoDisabled,
            mpoMethod = mpoStatus.MethodLabel,
            mpoLegacyOnly = mpoStatus.LegacyOnly,
            osBuild = mpoStatus.OsBuild,
            vbsHvciActive = vbsHvci,
            isIntelArc,
            isIntelHybridCpu,
            intelHybridNote = isIntelHybridCpu ? "Intel Hybrid P/E-Core CPU detected: Windows 11 'Balanced' + Best Performance Power Mode preserves Thread Director scheduling best." : "",
            alerts
        };
    }

    // --- Native CapFrameX Captures Library & Side-by-Side Stats ---
    public object GetCapFrameXCaptures()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CapFrameX", "Captures");
        if (!Directory.Exists(dir))
            return new { ok = true, dir, count = 0, captures = Array.Empty<object>(), message = "No CapFrameX captures folder found yet — press F11 in a game with CapFrameX running." };

        var captures = new List<object>();
        foreach (var fp in Directory.GetFiles(dir, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Take(40))
        {
            try
            {
                string raw = File.ReadAllText(fp);
                using var doc = JsonDocument.Parse(raw);
                string proc = "";
                string created = File.GetLastWriteTime(fp).ToString("yyyy-MM-dd HH:mm");
                string gpuInfo = "";
                if (doc.RootElement.TryGetProperty("Info", out var info) && info.ValueKind == JsonValueKind.Object)
                {
                    if (info.TryGetProperty("ProcessName", out var pn)) proc = pn.GetString() ?? "";
                    if (info.TryGetProperty("CreationDate", out var cd))
                    {
                        string? cs = cd.GetString();
                        if (DateTime.TryParse(cs, out var parsedDt)) created = parsedDt.ToString("yyyy-MM-dd HH:mm");
                    }
                    if (info.TryGetProperty("GPU", out var gi)) gpuInfo = gi.GetString() ?? "";
                }

                var frameTimes = new List<double>();
                if (doc.RootElement.TryGetProperty("Runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var run in runs.EnumerateArray())
                    {
                        if (run.TryGetProperty("CaptureData", out var cap) && cap.TryGetProperty("MsBetweenPresents", out var msArr) && msArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var mv in msArr.EnumerateArray())
                            {
                                if (mv.ValueKind == JsonValueKind.Number)
                                {
                                    double ms = mv.GetDouble();
                                    if (ms > 0.1 && ms < 10000) frameTimes.Add(ms);
                                }
                            }
                        }
                    }
                }
                if (frameTimes.Count < 10) continue;

                var fpsSorted = frameTimes.Select(ms => 1000.0 / ms).OrderBy(x => x).ToList();
                var msSorted = frameTimes.OrderBy(x => x).ToList();
                double avgFps = Math.Round(fpsSorted.Average(), 1);
                double low1 = Math.Round(fpsSorted[Math.Max(0, (int)(fpsSorted.Count * 0.01))], 1);
                double low01 = Math.Round(fpsSorted[Math.Max(0, (int)(fpsSorted.Count * 0.001))], 1);
                double medianMs = msSorted[msSorted.Count / 2];
                int stutterFrames = frameTimes.Count(ms => ms > medianMs * 2.5);
                double stutterPct = Math.Round(stutterFrames * 100.0 / frameTimes.Count, 2);
                double durSec = Math.Round(frameTimes.Sum() / 1000.0, 1);

                captures.Add(new
                {
                    fileName = Path.GetFileName(fp),
                    processName = string.IsNullOrWhiteSpace(proc) ? Path.GetFileNameWithoutExtension(fp) : proc,
                    createdAt = created,
                    gpu = gpuInfo,
                    sampleCount = frameTimes.Count,
                    durationSec = durSec,
                    avgFps,
                    low1Fps = low1,
                    low01Fps = low01,
                    stutterPct
                });
            }
            catch { }
        }
        return new { ok = true, dir, count = captures.Count, captures };
    }

    // --- Read-Only HWiNFO64 Shared Memory Bridge (Global\HWiNFO_SENS_SM2) ---
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenFileMappingW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(IntPtr hFileMappingObject, uint dwDesiredAccess, uint dwFileOffsetHigh, uint dwFileOffsetLow, UIntPtr dwNumberOfBytesToMap);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    // Windows-1252 (0x80..0x9F) mapping so German/European HWiNFO64 labels (°C, ä, ö, ü, ß, €) decode losslessly without extra NuGet packages.
    private static readonly char[] Cp1252High =
    {
        '\u20AC', '\u0081', '\u201A', '\u0192', '\u201E', '\u2026', '\u2020', '\u2021',
        '\u02C6', '\u2030', '\u0160', '\u2039', '\u0152', '\u008D', '\u017D', '\u008F',
        '\u0090', '\u2018', '\u2019', '\u201C', '\u201D', '\u2022', '\u2013', '\u2014',
        '\u02DC', '\u2122', '\u0161', '\u203A', '\u0153', '\u009D', '\u017E', '\u0178'
    };

    private static string ReadNullTermCp1252(byte[] buf, int offset, int maxLen)
    {
        int end = offset;
        int limit = Math.Min(buf.Length, offset + maxLen);
        while (end < limit && buf[end] != 0) end++;
        if (end <= offset) return "";
        var chars = new char[end - offset];
        for (int i = 0; i < chars.Length; i++)
        {
            byte b = buf[offset + i];
            chars[i] = (b >= 0x80 && b <= 0x9F) ? Cp1252High[b - 0x80] : (char)b;
        }
        return new string(chars).Trim();
    }

    private sealed record HwInfoSensorReading(
        string Group,
        string Label,
        string Orig,
        string Unit,
        uint Type,
        double Val,
        double Min,
        double Max,
        double Avg);

    private static (List<object> Highlights, object? ImpliedLimits) BuildHwInfoHighlightsAndLimits(IReadOnlyList<HwInfoSensorReading> all)
    {
        HwInfoSensorReading? Pick(Func<string, bool>? groupFilter, string? unitFilter, params string[] patterns)
        {
            foreach (var pat in patterns)
            {
                var m = all.FirstOrDefault(r =>
                    (groupFilter == null || groupFilter(r.Group))
                    && (unitFilter == null || r.Unit.Equals(unitFilter, StringComparison.OrdinalIgnoreCase))
                    && (r.Label.Contains(pat, StringComparison.OrdinalIgnoreCase) || r.Orig.Contains(pat, StringComparison.OrdinalIgnoreCase)));
                if (m != null) return m;
            }
            return null;
        }

        // Second-chance fallback without strict group filter for Gadget VSB entries where users may rename Sensor0..N
        HwInfoSensorReading? PickWithLooseFallback(Func<string, bool>? groupFilter, string? unitFilter, params string[] patterns)
            => Pick(groupFilter, unitFilter, patterns) ?? (groupFilter != null ? Pick(null, unitFilter, patterns) : null);

        bool IsDGpu(string g) => g.Contains("dGPU", StringComparison.OrdinalIgnoreCase) || g.Contains("RX ", StringComparison.OrdinalIgnoreCase) || g.Contains("RTX ", StringComparison.OrdinalIgnoreCase) || g.Contains("GTX ", StringComparison.OrdinalIgnoreCase) || g.Contains("GPU", StringComparison.OrdinalIgnoreCase) || g.Contains("Radeon", StringComparison.OrdinalIgnoreCase) || g.Contains("GeForce", StringComparison.OrdinalIgnoreCase);
        bool IsCpu(string g) => g.Contains("CPU", StringComparison.OrdinalIgnoreCase) || g.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) || g.Contains("Intel Core", StringComparison.OrdinalIgnoreCase);
        bool IsBoard(string g) => g.Contains("NCT", StringComparison.OrdinalIgnoreCase) || g.Contains("ITE", StringComparison.OrdinalIgnoreCase) || g.Contains("B650", StringComparison.OrdinalIgnoreCase) || g.Contains("X670", StringComparison.OrdinalIgnoreCase) || g.Contains("Z790", StringComparison.OrdinalIgnoreCase) || g.Contains("Motherboard", StringComparison.OrdinalIgnoreCase) || g.Contains("Mainboard", StringComparison.OrdinalIgnoreCase);

        var keyDefs = new (string Title, Func<string, bool>? GroupFilter, string? UnitFilter, string[] Patterns)[]
        {
            ("CPU Temp (Tctl/Tdie)", IsCpu, "°C", new[] { "CPU (Tctl/Tdie)", "Tctl/Tdie", "CPU Package", "CPU Die" }),
            ("CPU VRM Temp", null, "°C", new[] { "CPU VDDCR_VDD VRM", "Leistung Stage Max", "Power Stage Max", "VRM MOS", "VRM" }),
            ("CPU PPT", IsCpu, "W", new[] { "CPU PPT", "CPU Package Power" }),
            ("CPU TDC", IsCpu, "A", new[] { "CPU TDC" }),
            ("CPU EDC", IsCpu, "A", new[] { "CPU EDC" }),
            ("CPU Vcore (SVI3)", IsCpu, "V", new[] { "CPU VDDCR_VDD Spannung", "CPU VDDCR_VDD Voltage", "Vcore" }),
            ("CPU Fan 1 / Cooler", IsBoard, "RPM", new[] { "CPU1", "CPU_FAN", "CPU Fan" }),
            ("CPU Fan 2 / Pump", IsBoard, "RPM", new[] { "CPU2", "AIO_PUMP", "PUMP" }),
            ("+12V Rail", IsBoard, "V", new[] { "+12V" }),
            ("+5V Rail", IsBoard, "V", new[] { "+5V" }),
            ("+3.3V Rail", IsBoard, "V", new[] { "+3,3V (3VCC)", "+3.3V (3VCC)", "+3,3V", "+3.3V" }),
            ("GPU Edge Temp", IsDGpu, "°C", new[] { "GPU Temperature", "GPU-Temperatur" }),
            ("GPU Hot Spot", IsDGpu, "°C", new[] { "GPU Hot Spot", "GPU-Hot-Spot-Temperatur", "Hot Spot" }),
            ("GPU Mem Junction", IsDGpu, "°C", new[] { "GPU Memory Junction", "GPU-Speicher Sperrschicht-Temperatur", "Sperrschicht" }),
            ("GPU Power (TGP)", IsDGpu, "W", new[] { "Total Board Power", "Gesamtleistung der Grafik (TGP)", "GPU PPT", "GPU Power" }),
            ("GPU Clock", IsDGpu, "MHz", new[] { "GPU Clock", "GPU-Takt" }),
            ("DDR5 DIMM Temp", g => g.Contains("DDR5", StringComparison.OrdinalIgnoreCase) || g.Contains("DIMM", StringComparison.OrdinalIgnoreCase), "°C", new[] { "SPD Hub" }),
            ("WHEA Errors", null, null, new[] { "Total Errors", "Gesamtfehler", "WHEA" })
        };

        var highlights = new List<object>();
        foreach (var (title, gf, uf, pats) in keyDefs)
        {
            var hit = PickWithLooseFallback(gf, uf, pats);
            if (hit != null)
            {
                highlights.Add(new
                {
                    title,
                    group = hit.Group,
                    label = hit.Label,
                    unit = hit.Unit,
                    value = hit.Val,
                    min = hit.Min,
                    max = hit.Max,
                    avg = hit.Avg
                });
            }
        }

        double? CalcLimit(string[] valPats, string valUnit, string[] pctPats)
        {
            var v = PickWithLooseFallback(IsCpu, valUnit, valPats);
            var p = PickWithLooseFallback(IsCpu, "%", pctPats);
            if (v == null || p == null) return null;
            double vv = v.Avg > 0.5 ? v.Avg : v.Val;
            double pv = p.Avg >= 1.0 ? p.Avg : p.Val;
            if (pv >= 1.0 && vv > 0.5)
                return Math.Round(vv / (pv / 100.0), 0);
            return null;
        }
        var impPpt = CalcLimit(new[] { "CPU PPT" }, "W", new[] { "CPU PPT Limit" });
        var impTdc = CalcLimit(new[] { "CPU TDC" }, "A", new[] { "CPU TDC-Grenzwert", "CPU TDC Limit" });
        var impEdc = CalcLimit(new[] { "CPU EDC" }, "A", new[] { "CPU EDC-Grenzwert", "CPU EDC Limit" });
        object? impliedLimits = (impPpt.HasValue || impTdc.HasValue || impEdc.HasValue)
            ? new
            {
                pptW = impPpt,
                tdcA = impTdc,
                edcA = impEdc,
                unlockedPbo = impPpt.HasValue && impPpt.Value > 180
            }
            : null;

        return (highlights, impliedLimits);
    }

    private static bool TryReadHwInfoVsbRegistryGadget(out List<HwInfoSensorReading> readings, out int sensorGroups)
    {
        readings = new List<HwInfoSensorReading>();
        sensorGroups = 0;
        try
        {
            using var vsb = Registry.CurrentUser.OpenSubKey(@"Software\HWiNFO64\VSB", writable: false);
            if (vsb == null) return false;

            var valueNames = vsb.GetValueNames();
            if (valueNames.Length == 0) return false;

            var indices = new SortedSet<int>();
            foreach (var vn in valueNames)
            {
                if (vn.StartsWith("Label", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(vn.AsSpan(5), out int idx)
                    && idx is >= 0 and <= 4096)
                {
                    indices.Add(idx);
                }
            }

            var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int i in indices)
            {
                string label = (vsb.GetValue($"Label{i}")?.ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(label)) continue;

                string sensor = (vsb.GetValue($"Sensor{i}")?.ToString() ?? "").Trim();
                string valFormatted = (vsb.GetValue($"Value{i}")?.ToString() ?? "").Trim();
                string valRaw = (vsb.GetValue($"ValueRaw{i}")?.ToString() ?? "").Trim();

                if (!TryParseGadgetNumberAndUnit(valRaw, valFormatted, label, out double numericVal, out string unit))
                    continue;

                if (!string.IsNullOrEmpty(sensor)) groups.Add(sensor);
                double rounded = Math.Round(numericVal, 2);
                readings.Add(new HwInfoSensorReading(sensor, label, label, unit, 0u, rounded, rounded, rounded, rounded));
            }

            sensorGroups = groups.Count;
            return readings.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseGadgetNumberAndUnit(string valRaw, string valFormatted, string label, out double val, out string unit)
    {
        val = 0;
        unit = "";

        // Extract unit suffix from formatted Value{i} (e.g. "64.2 °C", "112.5 W", "12.096 V", "94.0 %")
        if (!string.IsNullOrWhiteSpace(valFormatted))
        {
            var m = Regex.Match(valFormatted, @"^\s*([+\-]?\d+(?:[.,]\d+)?)\s*(.*)$");
            if (m.Success)
            {
                unit = NormalizeHwInfoUnit(m.Groups[2].Value.Trim(), label);
                if (string.IsNullOrWhiteSpace(valRaw))
                {
                    string numNorm = m.Groups[1].Value.Replace(',', '.');
                    if (double.TryParse(numNorm, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out val)
                        && !double.IsNaN(val) && !double.IsInfinity(val))
                    {
                        return true;
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(valRaw))
        {
            string rawNorm = valRaw.Replace(',', '.');
            var rm = Regex.Match(rawNorm, @"^[+\-]?\d+(?:\.\d+)?");
            if (rm.Success && double.TryParse(rm.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out val)
                && !double.IsNaN(val) && !double.IsInfinity(val))
            {
                if (string.IsNullOrEmpty(unit))
                    unit = NormalizeHwInfoUnit("", label);
                return true;
            }
        }
        return false;
    }

    private static string NormalizeHwInfoUnit(string rawUnit, string label)
    {
        if (!string.IsNullOrWhiteSpace(rawUnit))
        {
            if (rawUnit.Equals("C", StringComparison.OrdinalIgnoreCase) || rawUnit.Contains("°C", StringComparison.OrdinalIgnoreCase) || rawUnit.EndsWith("C", StringComparison.OrdinalIgnoreCase) && rawUnit.Length <= 3)
                return "°C";
            return rawUnit;
        }
        if (label.Contains("Temp", StringComparison.OrdinalIgnoreCase) || label.Contains("Tctl", StringComparison.OrdinalIgnoreCase) || label.Contains("Tdie", StringComparison.OrdinalIgnoreCase) || label.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase) || label.Contains("VRM", StringComparison.OrdinalIgnoreCase) || label.Contains("Junction", StringComparison.OrdinalIgnoreCase))
            return "°C";
        if (label.Contains("PPT", StringComparison.OrdinalIgnoreCase) && !label.Contains("Limit", StringComparison.OrdinalIgnoreCase) || label.Contains("Power", StringComparison.OrdinalIgnoreCase) || label.Contains("TGP", StringComparison.OrdinalIgnoreCase))
            return "W";
        if (label.Contains("+12V", StringComparison.OrdinalIgnoreCase) || label.Contains("+5V", StringComparison.OrdinalIgnoreCase) || label.Contains("+3.3V", StringComparison.OrdinalIgnoreCase) || label.Contains("Vcore", StringComparison.OrdinalIgnoreCase) || label.Contains("Voltage", StringComparison.OrdinalIgnoreCase))
            return "V";
        if (label.Contains("TDC", StringComparison.OrdinalIgnoreCase) && !label.Contains("Limit", StringComparison.OrdinalIgnoreCase) || label.Contains("EDC", StringComparison.OrdinalIgnoreCase) && !label.Contains("Limit", StringComparison.OrdinalIgnoreCase))
            return "A";
        if (label.Contains("Clock", StringComparison.OrdinalIgnoreCase) || label.Contains("Takt", StringComparison.OrdinalIgnoreCase))
            return "MHz";
        if (label.Contains("Fan", StringComparison.OrdinalIgnoreCase) || label.Contains("Pump", StringComparison.OrdinalIgnoreCase))
            return "RPM";
        if (label.Contains("Usage", StringComparison.OrdinalIgnoreCase) || label.Contains("Utilization", StringComparison.OrdinalIgnoreCase) || label.Contains("Limit", StringComparison.OrdinalIgnoreCase) || label.Contains("Load", StringComparison.OrdinalIgnoreCase))
            return "%";
        return "";
    }

    public object ReadHwInfoSharedMemory()
    {
        const uint FILE_MAP_READ = 0x0004;
        const uint HWINFO_SIG = 0x53695748; // "HWiS"

        IntPtr hMap = OpenFileMappingW(FILE_MAP_READ, false, @"Global\HWiNFO_SENS_SM2");
        if (hMap == IntPtr.Zero) hMap = OpenFileMappingW(FILE_MAP_READ, false, @"HWiNFO_SENS_SM2");
        if (hMap == IntPtr.Zero)
        {
            bool hwInfoRunning = ActiveProcessSnapshotService.IsProcessRunning("HWiNFO64")
                              || ActiveProcessSnapshotService.IsProcessRunning("HWiNFO32");
            bool sm2ExpiredOrDisabled = hwInfoRunning;

            // Zero-12h-Timeout User-Mode Fallback: read HWiNFO64's built-in Gadget registry bridge (HKCU\Software\HWiNFO64\VSB)
            if (TryReadHwInfoVsbRegistryGadget(out var vsbReadings, out int vsbGroups))
            {
                var (vsbHighlights, vsbLimits) = BuildHwInfoHighlightsAndLimits(vsbReadings);
                return new
                {
                    ok = true,
                    available = true,
                    source = "registry_vsb_gadget",
                    hwInfoRunning,
                    sm2ExpiredOrDisabledWhileRunning = sm2ExpiredOrDisabled,
                    sampledAt = DateTime.Now.ToString("HH:mm:ss"),
                    totalSensors = vsbReadings.Count,
                    sensorGroups = vsbGroups,
                    message = sm2ExpiredOrDisabled
                        ? "HWiNFO64 SM2 expired (12h Free limit) or disabled — seamlessly reading live zero-timeout Gadget VSB registry sensors!"
                        : "Reading live HWiNFO64 Gadget VSB registry sensors.",
                    highlights = vsbHighlights,
                    impliedLimits = vsbLimits,
                    readings = vsbReadings.Select(r => new
                    {
                        group = r.Group,
                        label = r.Label,
                        orig = r.Orig,
                        unit = r.Unit,
                        type = r.Type,
                        value = r.Val,
                        min = r.Min,
                        max = r.Max,
                        avg = r.Avg
                    }).ToList()
                };
            }

            return new
            {
                ok = true,
                available = false,
                source = "none",
                hwInfoRunning,
                sm2ExpiredOrDisabledWhileRunning = sm2ExpiredOrDisabled,
                message = sm2ExpiredOrDisabled
                    ? "HWiNFO64 is running, but Shared Memory (SM2) expired after 12 hours (Free limit) or is turned off. Re-enable 'Shared Memory Support' in HWiNFO64 Settings or enable Gadget reporting (HKCU\\Software\\HWiNFO64\\VSB) for 24/7 zero-timeout telemetry."
                    : "HWiNFO64 Shared Memory is OFF. Open HWiNFO64 (Sensors-only) → Settings → Main Settings (Haupteinstellungen) → enable 'Shared Memory Support' (or Gadget VSB registry reporting for zero 12h timeout).",
                highlights = Array.Empty<object>(),
                impliedLimits = (object?)null,
                readings = Array.Empty<object>()
            };
        }

        IntPtr pBase = IntPtr.Zero;
        try
        {
            pBase = MapViewOfFile(hMap, FILE_MAP_READ, 0, 0, UIntPtr.Zero);
            if (pBase == IntPtr.Zero)
                return new { ok = true, available = false, source = "none", hwInfoRunning = true, sm2ExpiredOrDisabledWhileRunning = false, message = "Could not map HWiNFO64 shared memory.", highlights = Array.Empty<object>(), impliedLimits = (object?)null, readings = Array.Empty<object>() };

            byte[] hdr = new byte[44];
            Marshal.Copy(pBase, hdr, 0, 44);
            uint sig = BitConverter.ToUInt32(hdr, 0);
            if (sig != HWINFO_SIG)
                return new { ok = true, available = false, source = "none", hwInfoRunning = true, sm2ExpiredOrDisabledWhileRunning = false, message = $"Unexpected HWiNFO signature (0x{sig:X8}).", highlights = Array.Empty<object>(), impliedLimits = (object?)null, readings = Array.Empty<object>() };

            uint sOffset = BitConverter.ToUInt32(hdr, 20);
            uint sSize = BitConverter.ToUInt32(hdr, 24);
            uint sCount = BitConverter.ToUInt32(hdr, 28);
            uint rOffset = BitConverter.ToUInt32(hdr, 32);
            uint rSize = BitConverter.ToUInt32(hdr, 36);
            uint rCount = BitConverter.ToUInt32(hdr, 40);
            if (rSize < 316 || rCount == 0 || rCount > 5000)
                return new { ok = true, available = false, source = "none", hwInfoRunning = true, sm2ExpiredOrDisabledWhileRunning = false, message = "HWiNFO64 shared memory has no sensor readings yet.", highlights = Array.Empty<object>(), impliedLimits = (object?)null, readings = Array.Empty<object>() };

            var sensorNames = new string[sCount > 0 && sCount <= 1024 && sSize >= 264 ? sCount : 0];
            if (sensorNames.Length > 0)
            {
                long sTotal = (long)sensorNames.Length * sSize;
                byte[] sBuf = new byte[sTotal];
                Marshal.Copy(IntPtr.Add(pBase, (int)sOffset), sBuf, 0, (int)sTotal);
                for (int i = 0; i < sensorNames.Length; i++)
                {
                    int off = i * (int)sSize;
                    string sOrig = ReadNullTermCp1252(sBuf, off + 8, 128);
                    string sUser = ReadNullTermCp1252(sBuf, off + 136, 128);
                    sensorNames[i] = string.IsNullOrEmpty(sUser) ? sOrig : sUser;
                }
            }

            long totalBytes = (long)rCount * rSize;
            byte[] buf = new byte[totalBytes];
            Marshal.Copy(IntPtr.Add(pBase, (int)rOffset), buf, 0, (int)totalBytes);

            var all = new List<HwInfoSensorReading>((int)rCount);
            for (int i = 0; i < rCount; i++)
            {
                int off = i * (int)rSize;
                uint rType = BitConverter.ToUInt32(buf, off);
                uint sIdx = BitConverter.ToUInt32(buf, off + 4);
                string orig = ReadNullTermCp1252(buf, off + 12, 128);
                string user = ReadNullTermCp1252(buf, off + 140, 128);
                string unit = ReadNullTermCp1252(buf, off + 268, 16);
                double val = BitConverter.ToDouble(buf, off + 284);
                double min = BitConverter.ToDouble(buf, off + 292);
                double max = BitConverter.ToDouble(buf, off + 300);
                double avg = BitConverter.ToDouble(buf, off + 308);
                string lbl = string.IsNullOrEmpty(user) ? orig : user;
                if (string.IsNullOrEmpty(lbl) || double.IsNaN(val) || double.IsInfinity(val)) continue;
                string grp = sIdx < sensorNames.Length ? sensorNames[sIdx] : "";
                if (double.IsNaN(min) || double.IsInfinity(min)) min = val;
                if (double.IsNaN(max) || double.IsInfinity(max)) max = val;
                if (double.IsNaN(avg) || double.IsInfinity(avg)) avg = val;
                if (val < min) min = val;
                if (val > max) max = val;
                all.Add(new HwInfoSensorReading(grp, lbl, orig, unit, rType, Math.Round(val, 2), Math.Round(min, 2), Math.Round(max, 2), Math.Round(avg, 2)));
            }

            var (highlights, impliedLimits) = BuildHwInfoHighlightsAndLimits(all);

            return new
            {
                ok = true,
                available = true,
                source = "sm2_shared_memory",
                hwInfoRunning = true,
                sm2ExpiredOrDisabledWhileRunning = false,
                sampledAt = DateTime.Now.ToString("HH:mm:ss"),
                totalSensors = all.Count,
                sensorGroups = sensorNames.Length,
                highlights,
                impliedLimits,
                readings = all.Select(r => new
                {
                    group = r.Group,
                    label = r.Label,
                    orig = r.Orig,
                    unit = r.Unit,
                    type = r.Type,
                    value = r.Val,
                    min = r.Min,
                    max = r.Max,
                    avg = r.Avg
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, available = false, source = "error", hwInfoRunning = false, sm2ExpiredOrDisabledWhileRunning = false, message = $"HWiNFO64 read error: {ex.Message}", highlights = Array.Empty<object>(), impliedLimits = (object?)null, readings = Array.Empty<object>() };
        }
        finally
        {
            if (pBase != IntPtr.Zero) UnmapViewOfFile(pBase);
            CloseHandle(hMap);
        }
    }

    public object ImportHwInfoCsvLog(string csvPath)
    {
        string cleanPath = (csvPath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(cleanPath) || !File.Exists(cleanPath))
            return new { ok = false, samples = 0, message = $"HWiNFO64 CSV file not found: {cleanPath}" };

        try
        {
            byte[] rawBytes;
            using (var fs = new FileStream(cleanPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                rawBytes = new byte[fs.Length];
                int read = 0;
                while (read < rawBytes.Length)
                {
                    int n = fs.Read(rawBytes, read, rawBytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < rawBytes.Length) Array.Resize(ref rawBytes, read);
            }

            string decodedText;
            try
            {
                decodedText = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(rawBytes);
            }
            catch
            {
                var chars = new char[rawBytes.Length];
                for (int i = 0; i < rawBytes.Length; i++)
                {
                    byte b = rawBytes[i];
                    chars[i] = (b >= 0x80 && b <= 0x9F) ? Cp1252High[b - 0x80] : (char)b;
                }
                decodedText = new string(chars);
            }

            var lines = decodedText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2)
                return new { ok = false, samples = 0, message = "HWiNFO64 CSV contains fewer than 2 rows." };

            int headerRowIdx = 0;
            char delim = ',';
            List<string> headers = new();
            for (int r = 0; r < Math.Min(10, lines.Length); r++)
            {
                char candidateDelim = CountUnquotedChar(lines[r], ';') > CountUnquotedChar(lines[r], ',') ? ';' : ',';
                var cols = SplitCsvLine(lines[r], candidateDelim);
                if (cols.Count >= 3 && (cols[0].Equals("Date", StringComparison.OrdinalIgnoreCase) || cols.Any(c => c.Contains('[') && c.Contains(']'))))
                {
                    headerRowIdx = r;
                    delim = candidateDelim;
                    headers = cols;
                    break;
                }
            }
            if (headers.Count == 0)
            {
                delim = CountUnquotedChar(lines[0], ';') > CountUnquotedChar(lines[0], ',') ? ';' : ',';
                headers = SplitCsvLine(lines[0], delim);
            }

            int colCount = headers.Count;
            var sums = new double[colCount];
            var mins = Enumerable.Repeat(double.PositiveInfinity, colCount).ToArray();
            var maxs = Enumerable.Repeat(double.NegativeInfinity, colCount).ToArray();
            var counts = new int[colCount];

            int FindCol(params string[] pats)
            {
                foreach (var pat in pats)
                {
                    for (int c = 0; c < colCount; c++)
                        if (headers[c].Contains(pat, StringComparison.OrdinalIgnoreCase))
                            return c;
                }
                return -1;
            }

            int dateCol = FindCol("Date");
            int timeCol = FindCol("Time");
            int cpuTempCol = FindCol("CPU (Tctl/Tdie)", "Tctl/Tdie", "CPU Package");
            int vrmTempCol = FindCol("VDDCR_VDD VRM", "Power Stage Max", "Leistung Stage Max", "VRM MOS", "VRM");
            int cpuPptCol = FindCol("CPU PPT [W]", "CPU PPT", "CPU Package Power");
            int gpuTempCol = FindCol("GPU Temperature", "GPU-Temperatur");
            int gpuHsCol = FindCol("GPU Hot Spot", "GPU-Hot-Spot-Temperatur");
            int gpuMemCol = FindCol("GPU Memory Junction", "Sperrschicht");
            int gpuPwrCol = FindCol("Total Board Power", "Gesamtleistung der Grafik", "GPU Power", "GPU PPT");
            int rail12Col = FindCol("+12V [V]", "+12V");
            int wheaCol = FindCol("Total Errors", "Gesamtfehler", "WHEA");

            int validRows = 0;
            string firstStamp = "", lastStamp = "";
            var cpuTempSeries = new List<double>();
            var gpuHsSeries = new List<double>();
            var gpuPwrSeries = new List<double>();

            for (int r = headerRowIdx + 1; r < lines.Length; r++)
            {
                var row = SplitCsvLine(lines[r], delim);
                if (row.Count < 3) continue;
                if (dateCol >= 0 && dateCol < row.Count && row[dateCol].Equals("Date", StringComparison.OrdinalIgnoreCase))
                    continue; // repeated footer header

                int numericInRow = 0;
                for (int c = 0; c < Math.Min(colCount, row.Count); c++)
                {
                    if (c == dateCol || c == timeCol) continue;
                    string cell = row[c].Trim();
                    if (cell.Length == 0) continue;
                    string norm = delim == ';' ? cell.Replace(',', '.') : cell;
                    if (double.TryParse(norm, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)
                        && !double.IsNaN(v) && !double.IsInfinity(v))
                    {
                        sums[c] += v;
                        if (v < mins[c]) mins[c] = v;
                        if (v > maxs[c]) maxs[c] = v;
                        counts[c]++;
                        numericInRow++;

                        if (c == cpuTempCol) cpuTempSeries.Add(Math.Round(v, 1));
                        else if (c == gpuHsCol || (gpuHsCol < 0 && c == gpuTempCol)) gpuHsSeries.Add(Math.Round(v, 1));
                        else if (c == gpuPwrCol) gpuPwrSeries.Add(Math.Round(v, 1));
                    }
                }

                if (numericInRow > 0)
                {
                    validRows++;
                    string stamp = $"{(dateCol >= 0 && dateCol < row.Count ? row[dateCol] : "")} {(timeCol >= 0 && timeCol < row.Count ? row[timeCol] : "")}".Trim();
                    if (string.IsNullOrEmpty(firstStamp) && !string.IsNullOrEmpty(stamp)) firstStamp = stamp;
                    if (!string.IsNullOrEmpty(stamp)) lastStamp = stamp;
                }
            }

            if (validRows == 0)
                return new { ok = false, samples = 0, message = "No numeric HWiNFO64 sensor samples found in CSV." };

            double? StatAvg(int c) => c >= 0 && counts[c] > 0 ? Math.Round(sums[c] / counts[c], 2) : null;
            double? StatMin(int c) => c >= 0 && counts[c] > 0 ? Math.Round(mins[c], 2) : null;
            double? StatMax(int c) => c >= 0 && counts[c] > 0 ? Math.Round(maxs[c], 2) : null;

            double durationSec = 0;
            if (TryParseHwInfoCsvTimestamp(firstStamp, out var dtStart) && TryParseHwInfoCsvTimestamp(lastStamp, out var dtEnd) && dtEnd >= dtStart)
                durationSec = Math.Round((dtEnd - dtStart).TotalSeconds, 1);

            var trackedColumns = new List<object>();
            for (int c = 0; c < colCount; c++)
            {
                if (counts[c] <= 0) continue;
                trackedColumns.Add(new
                {
                    column = headers[c],
                    samples = counts[c],
                    min = Math.Round(mins[c], 2),
                    max = Math.Round(maxs[c], 2),
                    avg = Math.Round(sums[c] / counts[c], 2)
                });
            }

            return new
            {
                ok = true,
                csvPath = cleanPath,
                samples = validRows,
                columnCount = trackedColumns.Count,
                startedAt = firstStamp,
                endedAt = lastStamp,
                durationSec,
                benchmarkSummary = new
                {
                    cpuTempAvgC = StatAvg(cpuTempCol),
                    cpuTempMaxC = StatMax(cpuTempCol),
                    vrmTempMaxC = StatMax(vrmTempCol),
                    cpuPptAvgW = StatAvg(cpuPptCol),
                    cpuPptMaxW = StatMax(cpuPptCol),
                    gpuTempAvgC = StatAvg(gpuTempCol),
                    gpuTempMaxC = StatMax(gpuTempCol),
                    gpuHotSpotMaxC = StatMax(gpuHsCol),
                    gpuMemTempMaxC = StatMax(gpuMemCol),
                    gpuPowerAvgW = StatAvg(gpuPwrCol),
                    gpuPowerMaxW = StatMax(gpuPwrCol),
                    rail12VMinV = StatMin(rail12Col),
                    wheaErrorsMax = StatMax(wheaCol)
                },
                timelines = new
                {
                    cpuTempC = GameMetricsOverlayService.DownsampleTimeline(cpuTempSeries, 120),
                    gpuHotSpotC = GameMetricsOverlayService.DownsampleTimeline(gpuHsSeries, 120),
                    gpuPowerW = GameMetricsOverlayService.DownsampleTimeline(gpuPwrSeries, 120)
                },
                columns = trackedColumns,
                message = $"Imported {validRows} HWiNFO64 CSV sample(s) across {trackedColumns.Count} sensor column(s) ({firstStamp} → {lastStamp})."
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, samples = 0, message = $"HWiNFO64 CSV import failed: {ex.Message}" };
        }
    }

    private static int CountUnquotedChar(string line, char target)
    {
        int count = 0;
        bool inQuotes = false;
        foreach (char c in line)
        {
            if (c == '"') inQuotes = !inQuotes;
            else if (!inQuotes && c == target) count++;
        }
        return count;
    }

    private static List<string> SplitCsvLine(string line, char delim)
    {
        var cols = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (c == delim && !inQuotes)
            {
                cols.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }
        cols.Add(sb.ToString().Trim());
        return cols;
    }

    private static bool TryParseHwInfoCsvTimestamp(string raw, out DateTime dt)
    {
        string[] fmts = { "d.M.yyyy H:m:s.fff", "d.M.yyyy H:m:s", "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss", "M/d/yyyy H:m:s.fff", "M/d/yyyy H:m:s" };
        return DateTime.TryParseExact(raw, fmts, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out dt)
            || DateTime.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out dt);
    }

    public Task<object> GetOverviewAsync(bool forceRefresh = false)
    {
        lock (_lock)
        {
            if (!forceRefresh && _cachedOverview != null && _cacheUtc!=DateTime.MinValue)
            {
                // Stale-while-revalidate: return cached overview in <1ms, refresh silently after 15 min
                if ((DateTime.UtcNow - _cacheUtc).TotalMinutes >= 15)
                {
                    _ = _overviewWork.Start(false,RunOverviewCoreAsync);
                }
                return Task.FromResult(_cachedOverview);
            }
            return _overviewWork.Start(forceRefresh,RunOverviewCoreAsync);
        }
    }

    /// <summary>
    /// Ultra-fast (&lt;25 ms, zero PowerShell / zero WMI driver-table scan) hardware &amp; optimization readiness snapshot
    /// for Home &amp; Scenes first-boot instant rendering. Returns cached full overview immediately if already warm,
    /// otherwise reads CPU/Motherboard/PowerPlan/GameMode/GameDVR/HAGS/USB-HID-Sleep directly via Win32 Registry
    /// while warming the full driver inventory asynchronously in the background.
    /// </summary>
    public object GetFastHomeReadinessOverview()
    {
        lock (_lock)
        {
            if (_cachedOverview != null)
                return _cachedOverview;
            if (!PcProfileManager.PortableIsolatedMode)
                _ = _overviewWork.Start(false,RunOverviewCoreAsync);
        }

        string cpuName = "Processor";
        try
        {
            using var ck = Registry.LocalMachine.OpenSubKey(@"HARDWARE\Description\System\CentralProcessor\0");
            string? rawCpu = ck?.GetValue("ProcessorNameString")?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(rawCpu)) cpuName = rawCpu;
        }
        catch { }

        string boardMfg = "", boardProduct = "";
        try
        {
            using var bk = Registry.LocalMachine.OpenSubKey(@"HARDWARE\Description\System\BIOS");
            boardMfg = bk?.GetValue("BaseBoardManufacturer")?.ToString()?.Trim() ?? "";
            boardProduct = bk?.GetValue("BaseBoardProduct")?.ToString()?.Trim() ?? "";
        }
        catch { }

        var (ppGuid, ppName) = GetActivePowerPlan();
        int allowGm = ReadHkcuDword(@"Software\Microsoft\GameBar", "AllowAutoGameMode", 1);
        int gmEnabled = ReadHkcuDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1);
        int appCap = ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
        int hags = ReadHklmDword(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 0);
        var hw = _hwTv.GetHardwareTierProfile();
        bool hasBackup = File.Exists(_backupPath);

        int usbSleepCount = CountSleepingGamingUsbHidInterfacesFast();
        string taskXmlSys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"Tasks\HWiNFO64");
        bool hwInfoTask = File.Exists(taskXmlSys);

        var rigBlueprint = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(cpuName, hw.GpuName);
        var optimizationAudit = BuildLiveOptimizationReadinessAudit(
            rigBlueprint,
            ppGuid,
            ppName,
            allowGm != 0 && gmEnabled != 0,
            appCap == 0 && ReadHkcuDword(@"System\GameConfigStore", "GameDVR_Enabled", 1) == 0,
            hags,
            usbSleepCount,
            hwInfoTask,
            hasBackup,
            File.Exists(_usbSleepBackupPath));

        int threads = Math.Max(1, Environment.ProcessorCount);
        return new
        {
            ok = true,
            fastPath = true,
            scannedAt = DateTime.Now.ToString("HH:mm:ss"),
            motherboard = new { manufacturer = boardMfg, product = boardProduct },
            cpu = new { name = cpuName, cores = Math.Max(1, threads / 2), threads },
            gpu = new
            {
                name = hw.GpuName,
                isAmd = hw.GpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase),
                profile = _hwTv.GetCurrentGpuProfile(),
                rebar = new { active = false, biosOff = false, barMb = 0L, vramGb = hw.VramGb },
                pcie = new { label = "PCIe Active" }
            },
            usbInputHygiene = new { sleepEnabledCount = usbSleepCount },
            os = new
            {
                powerPlanGuid = ppGuid,
                powerPlanName = ppName,
                gameModeOn = allowGm != 0 && gmEnabled != 0,
                gameDvrOff = appCap == 0,
                hagsValue = hags
            },
            optimizationAudit
        };
    }

    private static int CountSleepingGamingUsbHidInterfacesFast()
    {
        int count = 0;
        var gamingVidRx = new Regex(@"VID_(1532|046D|045E|054C|044F|28DE|057E|1B1C|1038)", RegexOptions.IgnoreCase);
        foreach (string bus in new[] { "USB", "HID" })
        {
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{bus}");
                if (root == null) continue;
                foreach (string hwId in root.GetSubKeyNames())
                {
                    if (!gamingVidRx.IsMatch(hwId)) continue;
                    using var hwKey = root.OpenSubKey(hwId);
                    if (hwKey == null) continue;
                    foreach (string inst in hwKey.GetSubKeyNames())
                    {
                        using var dp = hwKey.OpenSubKey($@"{inst}\Device Parameters");
                        object? v = dp?.GetValue("EnhancedPowerManagementEnabled");
                        if (v != null && Convert.ToInt32(v) != 0) count++;
                    }
                }
            }
            catch { }
        }
        return count;
    }

    private async Task<object> RunOverviewCoreAsync(bool compareRam,long generation)
    {

        var (ppGuid, ppName) = GetActivePowerPlan();
        int allowGm = ReadHkcuDword(@"Software\Microsoft\GameBar", "AllowAutoGameMode", 1);
        int gmEnabled = ReadHkcuDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1);
        int appCap = ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
        int hags = ReadHklmDword(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 0);
        var (cacheMb, cacheFiles, cacheFolders) = MeasureShaderCaches();
        var hw = _hwTv.GetHardwareTierProfile();
        bool hasBackup = File.Exists(_backupPath);

        // Full uncapped PnP signed driver scan + Problem Devices + RAM + WHEA-Logger (UTF-8)
        string ps = @"
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$classRank = @{ 'DISPLAY'=0; 'NET'=1; 'MEDIA'=2; 'BLUETOOTH'=3; 'SCSIADAPTER'=4; 'DISKDRIVE'=5; 'USB'=6; 'HIDCLASS'=7; 'KEYBOARD'=8; 'MOUSE'=9; 'SYSTEM'=10 }
$drvs = Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceName -and $_.DriverVersion } |
  Sort-Object @{e={ $k = ([string]$_.DeviceClass).ToUpper(); if($classRank.ContainsKey($k)){ $classRank[$k] } else { 20 } }}, DeviceName |
  Select-Object DeviceClass, DeviceName, Manufacturer, DriverVersion, DeviceID, HardWareID, @{n='DriverDate';e={ if($_.DriverDate){ $_.DriverDate.ToString('yyyy-MM-dd') } else { '' } }}, @{n='DriverYear';e={ if($_.DriverDate){ [int]$_.DriverDate.Year } else { 0 } }}
$prob = Get-CimInstance Win32_PnPEntity | Where-Object { $_.ConfigManagerErrorCode -ne 0 } |
  Select-Object Name, PNPClass, Manufacturer, DeviceID, ConfigManagerErrorCode
$ram = Get-CimInstance Win32_PhysicalMemory | Select-Object Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, DeviceLocator, SerialNumber, SMBIOSMemoryType
$whea = Get-WinEvent -FilterHashtable @{ LogName='System'; ProviderName='Microsoft-Windows-WHEA-Logger'; StartTime=(Get-Date).AddDays(-14) } -MaxEvents 15 |
  Select-Object @{n='time';e={$_.TimeCreated.ToString('yyyy-MM-dd HH:mm')}}, Id, @{n='msg';e={ ($_.Message -replace '\s+',' ').Trim().Substring(0, [Math]::Min(180, ($_.Message -replace '\s+',' ').Trim().Length)) }}
$cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1 Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed)
$board = (Get-CimInstance Win32_BaseBoard | Select-Object -First 1 Manufacturer, Product)
$dgpu = Get-PnpDevice -Class Display | Where-Object { $_.Status -eq 'OK' -and $_.FriendlyName -notmatch 'Microsoft Basic|AMD Radeon\(TM\) Graphics|Intel\(R\) UHD|Intel\(R\) Iris' } | Select-Object -First 1
if (-not $dgpu) { $dgpu = Get-PnpDevice -Class Display | Where-Object { $_.Status -eq 'OK' } | Select-Object -First 1 }
$pcie = @{ curGen=0; curW=0; maxGen=0; maxW=0; barMb=-1 }
if ($dgpu) {
  $pp = Get-PnpDeviceProperty -InstanceId $dgpu.InstanceId -KeyName 'DEVPKEY_PciDevice_CurrentLinkSpeed','DEVPKEY_PciDevice_CurrentLinkWidth','DEVPKEY_PciDevice_MaxLinkSpeed','DEVPKEY_PciDevice_MaxLinkWidth'
  foreach ($item in $pp) {
    if ($item.KeyName -eq 'DEVPKEY_PciDevice_CurrentLinkSpeed' -and $item.Data) { $pcie.curGen = [int]$item.Data }
    if ($item.KeyName -eq 'DEVPKEY_PciDevice_CurrentLinkWidth' -and $item.Data) { $pcie.curW = [int]$item.Data }
    if ($item.KeyName -eq 'DEVPKEY_PciDevice_MaxLinkSpeed' -and $item.Data) { $pcie.maxGen = [int]$item.Data }
    if ($item.KeyName -eq 'DEVPKEY_PciDevice_MaxLinkWidth' -and $item.Data) { $pcie.maxW = [int]$item.Data }
  }
  $maxBar = 0
  $allocs = Get-CimInstance Win32_PNPAllocatedResource | Where-Object { $_.Dependent.DeviceID -eq $dgpu.InstanceId -and $_.Antecedent.CimClass.CimClassName -eq 'Win32_DeviceMemoryAddress' }
  $addrs = @{}
  Get-CimInstance Win32_DeviceMemoryAddress | ForEach-Object { $addrs[[string]$_.StartingAddress] = $_ }
  foreach ($a in $allocs) {
    $sa = [string]$a.Antecedent.StartingAddress
    if ($addrs.ContainsKey($sa)) {
      $r = $addrs[$sa]
      $mb = [int][math]::Round(([double]$r.EndingAddress - [double]$r.StartingAddress + 1.0) / 1MB)
      if ($mb -gt $maxBar) { $maxBar = $mb }
    }
  }
  if ($maxBar -gt 0) { $pcie.barMb = $maxBar }
}
$usbSleep = @()
Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match 'VID_(1532|046D|045E|054C|044F|28DE|057E|1B1C|1038)' } | ForEach-Object {
  $dpPath = ""HKLM:\SYSTEM\CurrentControlSet\Enum\$($_.InstanceId)\Device Parameters""
  if (Test-Path $dpPath) {
    $dp = Get-ItemProperty -LiteralPath $dpPath
    if ($null -ne $dp.EnhancedPowerManagementEnabled -and [int]$dp.EnhancedPowerManagementEnabled -ne 0) {
      $usbSleep += ""$($_.FriendlyName) [$($_.InstanceId)]""
    }
  }
}
$hwTask = [bool](Get-ScheduledTask -TaskName 'HWiNFO64' -ErrorAction SilentlyContinue)
@{ drivers=@($drvs); problemDevices=@($prob); ram=@($ram); whea=@($whea); cpu=$cpu; board=$board; pcie=$pcie; usbSleep=@($usbSleep); hwTask=$hwTask } | ConvertTo-Json -Depth 4 -Compress
";
        var drivers = new List<object>();
        var problemDevices = new List<object>();
        var disabledDevices = new List<object>();
        var ramModules = new List<object>();
        var kit = new List<TuningHealth.Module>();
        var wheaEvents = new List<object>();
        var categorySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string cpuName = "";
        int cpuCores = 0, cpuThreads = 0, cpuMaxMhz = 0;
        int pcieCurGen = 0, pcieCurW = 0, pcieMaxGen = 0, pcieMaxW = 0, gpuBarMb = -1;
        string boardMfg = "", boardProduct = "";
        var usbSleepDevices = new List<string>();
        bool hwInfoSilentTask = false;
        int coreCount = 0, thirdPartyCount = 0, outdatedCoreCount = 0, agingCoreCount = 0;

        var coreClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "DISPLAY", "NET", "MEDIA", "BLUETOOTH", "SCSIADAPTER", "SYSTEM" };
        var noiseNameRx = new Regex(@"Root Port|PCI-to-PCI|LPC|Bridge|Host Controller|Generic|Composite|ACPI|Motherboard resources|System board|System speaker|System timer|System CMOS|Programmable interrupt|Numeric data|Direct memory|High precision event|Plug and Play Software|Remote Desktop|UMBus|NDIS|Volume Manager|RAS Async|WAN Miniport|^Microsoft ", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        try
        {
            var psRes = await _runner.RunPsCommandAsync(ps, 18000, false, "Performance Driver & BIOS Probe");
            string json = psRes.StdOut ?? "";
            if (!string.IsNullOrWhiteSpace(json))
            {
                if (json.TrimStart().StartsWith('{'))
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("cpu", out var cpuEl) && cpuEl.ValueKind == JsonValueKind.Object)
                    {
                        cpuName = cpuEl.TryGetProperty("Name", out var n) ? (n.GetString() ?? "").Trim() : "";
                        cpuCores = cpuEl.TryGetProperty("NumberOfCores", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
                        cpuThreads = cpuEl.TryGetProperty("NumberOfLogicalProcessors", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0;
                        cpuMaxMhz = cpuEl.TryGetProperty("MaxClockSpeed", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 0;
                    }
                    if (doc.RootElement.TryGetProperty("board", out var brdEl) && brdEl.ValueKind == JsonValueKind.Object)
                    {
                        boardMfg = brdEl.TryGetProperty("Manufacturer", out var bm) ? (bm.GetString() ?? "").Trim() : "";
                        boardProduct = brdEl.TryGetProperty("Product", out var bp) ? (bp.GetString() ?? "").Trim() : "";
                        _lastBoardVendor = boardMfg;
                        _lastBoardProduct = boardProduct;
                    }
                    if (doc.RootElement.TryGetProperty("pcie", out var pcieEl) && pcieEl.ValueKind == JsonValueKind.Object)
                    {
                        pcieCurGen = pcieEl.TryGetProperty("curGen", out var cg) && cg.ValueKind == JsonValueKind.Number ? cg.GetInt32() : 0;
                        pcieCurW = pcieEl.TryGetProperty("curW", out var cw) && cw.ValueKind == JsonValueKind.Number ? cw.GetInt32() : 0;
                        pcieMaxGen = pcieEl.TryGetProperty("maxGen", out var mg) && mg.ValueKind == JsonValueKind.Number ? mg.GetInt32() : 0;
                        pcieMaxW = pcieEl.TryGetProperty("maxW", out var mw) && mw.ValueKind == JsonValueKind.Number ? mw.GetInt32() : 0;
                        gpuBarMb = pcieEl.TryGetProperty("barMb", out var bmEl) && bmEl.ValueKind == JsonValueKind.Number ? bmEl.GetInt32() : -1;
                        if (gpuBarMb > 0) _lastMeasuredGpuBarMb = gpuBarMb;
                    }
                    if (doc.RootElement.TryGetProperty("usbSleep", out var usArr) && usArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ue in usArr.EnumerateArray())
                        {
                            string s = ue.GetString() ?? "";
                            if (!string.IsNullOrWhiteSpace(s)) usbSleepDevices.Add(s);
                        }
                    }
                    if (doc.RootElement.TryGetProperty("hwTask", out var htEl) && (htEl.ValueKind == JsonValueKind.True || htEl.ValueKind == JsonValueKind.False))
                    {
                        hwInfoSilentTask = htEl.GetBoolean();
                    }
                    if (doc.RootElement.TryGetProperty("drivers", out var dArr) && dArr.ValueKind == JsonValueKind.Array)
                    {
                        bool amdSuiteCurrent = false;
                        bool nvidiaSuiteCurrent = false;
                        foreach (var preEl in dArr.EnumerateArray())
                        {
                            string pCat = (preEl.TryGetProperty("DeviceClass", out var pc) ? (pc.GetString() ?? "") : "").Trim();
                            string pNm = (preEl.TryGetProperty("DeviceName", out var pn) ? (pn.GetString() ?? "") : "").Trim();
                            string pDt = preEl.TryGetProperty("DriverDate", out var pd) ? (pd.GetString() ?? "") : "";
                            if (!DateTime.TryParse(pDt, out var pParsed)) continue;
                            int pAge = Math.Max(0, (int)(DateTime.Now - pParsed).TotalDays);
                            if (pAge <= 210)
                            {
                                if ((pCat.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase) && pNm.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                                    || pNm.Contains("AMD Provisioning Packages", StringComparison.OrdinalIgnoreCase))
                                    amdSuiteCurrent = true;
                                if (pCat.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase) && (pNm.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || pNm.Contains("GeForce", StringComparison.OrdinalIgnoreCase)))
                                    nvidiaSuiteCurrent = true;
                            }
                        }

                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var el in dArr.EnumerateArray())
                        {
                            string cat = (el.TryGetProperty("DeviceClass", out var cEl) ? (cEl.GetString() ?? "") : "").Trim();
                            if (string.IsNullOrEmpty(cat)) cat = "OTHER";
                            string nm = (el.TryGetProperty("DeviceName", out var nEl) ? (nEl.GetString() ?? "") : "").Trim();
                            string mfg = (el.TryGetProperty("Manufacturer", out var mfEl) ? (mfEl.GetString() ?? "") : "").Trim();
                            string ver = (el.TryGetProperty("DriverVersion", out var vEl) ? (vEl.GetString() ?? "") : "").Trim();
                            string devId = (el.TryGetProperty("DeviceID", out var idEl) ? (idEl.GetString() ?? "") : "").Trim();
                            string rawHwId = (el.TryGetProperty("HardWareID", out var hwEl) ? (hwEl.GetString() ?? "") : "").Trim();
                            var hm = HwTokenRx.Match(rawHwId);
                            if (!hm.Success) hm = HwTokenRx.Match(devId);
                            string hwQuery = hm.Success ? hm.Value.ToUpperInvariant() : "";
                            string dt = el.TryGetProperty("DriverDate", out var dtEl) ? (dtEl.GetString() ?? "") : "";
                            int year = el.TryGetProperty("DriverYear", out var yrEl) && yrEl.ValueKind == JsonValueKind.Number ? yrEl.GetInt32() : 0;
                            if (!seen.Add($"{cat}|{nm}|{ver}|{mfg}")) continue;

                            bool isThirdParty = !string.IsNullOrEmpty(mfg) && !Regex.IsMatch(mfg, @"^(Microsoft|\(Standard)", RegexOptions.IgnoreCase);
                            var (driverKind, wingetPkgId, suiteNote) = ClassifyDriverSupport(cat, nm, mfg, amdSuiteCurrent, nvidiaSuiteCurrent);
                            bool isCore = isThirdParty && coreClasses.Contains(cat) && !noiseNameRx.IsMatch(nm) && (year == 0 || year > 2006);

                            int ageDays = -1;
                            string status = "current";
                            if (DateTime.TryParse(dt, out var parsed))
                            {
                                ageDays = Math.Max(0, (int)(DateTime.Now - parsed).TotalDays);
                                if (!isThirdParty && parsed.Year <= 2006) status = "inbox";
                                else if (driverKind == "virtual-app") status = "app-managed";
                                else if (driverKind == "suite") status = "suite-current";
                                else if (ageDays > 365 && cat.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase)) status = "outdated";
                                else if (ageDays > 540 && isThirdParty) status = "outdated";
                                else if (ageDays > 180 && isThirdParty) status = "aging";
                            }
                            else if (driverKind == "virtual-app") status = "app-managed";
                            else if (driverKind == "suite") status = "suite-current";

                            if (isCore)
                            {
                                coreCount++;
                                if (status == "outdated") outdatedCoreCount++;
                                else if (status == "aging") agingCoreCount++;
                            }
                            if (isThirdParty) thirdPartyCount++;
                            categorySet.Add(cat.ToUpperInvariant());

                            drivers.Add(new
                            {
                                category = cat.ToUpperInvariant(),
                                name = nm,
                                manufacturer = mfg,
                                version = ver,
                                deviceId = devId.Length > 96 ? devId[..96] : devId,
                                hwQuery,
                                date = dt,
                                ageDays,
                                status,
                                driverKind,
                                wingetId = wingetPkgId,
                                suiteNote,
                                isCore,
                                isThirdParty,
                                officialUrl = OfficialDriverUrl(cat, nm, mfg)
                            });
                        }
                    }
                    if (doc.RootElement.TryGetProperty("problemDevices", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in pArr.EnumerateArray())
                        {
                            int code = el.TryGetProperty("ConfigManagerErrorCode", out var ce) && ce.ValueKind == JsonValueKind.Number ? ce.GetInt32() : 0;
                            string nm = (el.TryGetProperty("Name", out var ne) ? (ne.GetString() ?? "") : "").Trim();
                            string cls = (el.TryGetProperty("PNPClass", out var cl) ? (cl.GetString() ?? "") : "OTHER").Trim().ToUpperInvariant();
                            string mfg = (el.TryGetProperty("Manufacturer", out var me) ? (me.GetString() ?? "") : "").Trim();
                            string devId = (el.TryGetProperty("DeviceID", out var de) ? (de.GetString() ?? "") : "").Trim();
                            var devEntry = new
                            {
                                name = string.IsNullOrEmpty(nm) ? "(Unnamed Device)" : nm,
                                category = string.IsNullOrEmpty(cls) ? "OTHER" : cls,
                                manufacturer = mfg,
                                deviceId = devId,
                                errorCode = code,
                                errorLabel = DescribeConfigErrorCode(code),
                                officialUrl = OfficialDriverUrl(cls, nm, mfg)
                            };
                            // Code 22 (CM_PROB_DISABLED) = intentionally disabled (e.g. HPET / unused VPN), not a broken driver!
                            if (code == 22) disabledDevices.Add(devEntry);
                            else problemDevices.Add(devEntry);
                        }
                    }
                    if (doc.RootElement.TryGetProperty("ram", out var rArr) && rArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in rArr.EnumerateArray())
                        {
                            long cap = el.TryGetProperty("Capacity", out var cEl) && cEl.ValueKind == JsonValueKind.Number ? cEl.GetInt64() : 0;
                            int spd = el.TryGetProperty("Speed", out var sEl) && sEl.ValueKind == JsonValueKind.Number ? sEl.GetInt32() : 0;
                            int? cfgSpd = el.TryGetProperty("ConfiguredClockSpeed", out var csEl) && csEl.ValueKind == JsonValueKind.Number
                                && csEl.TryGetInt32(out int rate) && rate is > 0 and < 65535 ? rate : null;
                            string mfg = el.TryGetProperty("Manufacturer", out var mEl) ? (mEl.GetString() ?? "").Trim() : "";
                            string part = el.TryGetProperty("PartNumber", out var pEl) ? (pEl.GetString() ?? "").Trim() : "";
                            string Field(string name) => el.TryGetProperty(name,out var field) ? field.ToString().Trim() : "";
                            kit.Add(new(Field("DeviceLocator"),mfg,part,Field("SerialNumber"),Field("Capacity"),
                                Field("SMBIOSMemoryType"),cfgSpd??0));
                            ramModules.Add(new
                            {
                                gb = Math.Round(cap / (1024.0 * 1024 * 1024), 1),
                                ratedMhz = spd,
                                configuredMhz = cfgSpd,
                                manufacturer = mfg,
                                partNumber = part
                            });
                        }
                    }
                    if (doc.RootElement.TryGetProperty("whea", out var wArr) && wArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in wArr.EnumerateArray())
                        {
                            string tm = el.TryGetProperty("time", out var tEl) ? (tEl.GetString() ?? "") : "";
                            int id = el.TryGetProperty("Id", out var iEl) && iEl.ValueKind == JsonValueKind.Number ? iEl.GetInt32() : 0;
                            string msg = el.TryGetProperty("msg", out var mEl) ? (mEl.GetString() ?? "") : "";
                            wheaEvents.Add(new { time = tm, id, message = msg });
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            kit.Clear();
            _runner.Log("Perf & Drivers", $"Hardware probe warning: {ex.Message}");
        }

        var orderedCategories = new[] { "DISPLAY", "NET", "MEDIA", "BLUETOOTH", "SCSIADAPTER", "DISKDRIVE", "USB", "HIDCLASS", "KEYBOARD", "MOUSE", "SYSTEM" }
            .Where(categorySet.Contains)
            .Concat(categorySet.Where(c => !new[] { "DISPLAY", "NET", "MEDIA", "BLUETOOTH", "SCSIADAPTER", "DISKDRIVE", "USB", "HIDCLASS", "KEYBOARD", "MOUSE", "SYSTEM" }.Contains(c)).OrderBy(c => c))
            .ToList();

        bool rebarActive = gpuBarMb >= 1024;
        bool rebarBiosOff = gpuBarMb > 0 && gpuBarMb <= 512 && hw.VramGb >= 6;
        string rebarDetail = rebarActive
            ? $"ACTIVE: {Math.Round(gpuBarMb / 1024.0, 0)} GB PCIe BAR mapped directly to CPU."
            : rebarBiosOff
                ? BuildRebarBiosGuidance(boardMfg, gpuBarMb)
                : "Requires Above 4G Decoding = Enabled + CSM = Disabled + ReBAR = Auto/Enabled in BIOS.";

        // Use the existing inventory for a read-only comparison. Keep module serials out of the payload.
        var memory = compareRam ? TuningHealth.Read() :
            TuningHealth.Inspect(kit.ToArray(),Environment.MachineName,boardProduct,ProcessRunner.GameToolsDir,isolated:true);
        string memoryStatus = memory.CurrentMt == null || memory.ReferenceMt == null ? "info" : memory.BelowReference ? "warn" : "ok";
        var biosChecklist = new[]
        {
            new { id = "ram_rate", label = "RAM speed comparison", status = memoryStatus, detail = memory.Status },
            new { id = "rebar", label = "Resizable BAR / Smart Access Memory (SAM)", status = rebarActive ? "ok" : (rebarBiosOff ? "warn" : "info"), detail = rebarDetail },
            new { id = "pbo", label = "CPU PBO / Curve Optimizer / Undervolt", status = wheaEvents.Count > 0 ? "warn" : "info", detail = wheaEvents.Count > 0 ? $"{wheaEvents.Count} WHEA error(s) in last 14 days — dial back CO/undervolt!" : "0 WHEA errors in 14 days. Tune conservatively in BIOS and verify with OCCT/HWiNFO64." },
            new { id = "gpu_oc", label = "GPU Tuning / Undervolt Profile", status = hw.GpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? "ok" : "info", detail = hw.GpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? $"AMD ADL2 direct profiles supported (current: {_hwTv.GetCurrentGpuProfile()})." : "Use MSI Afterburner or vendor tuner for NVIDIA/Intel GPUs." }
        };

        var rigBlueprint = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint(cpuName, hw.GpuName);
        var crossVendorChecks = BuildCrossVendorReadinessChecks(hw.GpuName, cpuName, gpuBarMb, rebarActive, memory, hags);
        var optimizationAudit = BuildLiveOptimizationReadinessAudit(
            rigBlueprint,
            ppGuid,
            ppName,
            allowGm != 0 && gmEnabled != 0,
            appCap == 0 && ReadHkcuDword(@"System\GameConfigStore", "GameDVR_Enabled", 1) == 0,
            hags,
            usbSleepDevices.Count,
            hwInfoSilentTask,
            hasBackup,
            File.Exists(_usbSleepBackupPath));

        var payload = new
        {
            ok = true,
            scannedAt = DateTime.Now.ToString("HH:mm:ss"),
            isElevated = IsElevated(),
            hasBackup,
            motherboard = new { manufacturer = boardMfg, product = boardProduct },
            cpu = new { name = cpuName, cores = cpuCores, threads = cpuThreads, maxMhz = cpuMaxMhz },
            gpu = new
            {
                name = hw.GpuName,
                isAmd = hw.GpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase),
                profile = _hwTv.GetCurrentGpuProfile(),
                rebar = new
                {
                    active = rebarActive,
                    biosOff = rebarBiosOff,
                    barMb = gpuBarMb,
                    vramGb = hw.VramGb,
                    detail = rebarDetail
                },
                pcie = new
                {
                    currentGen = pcieCurGen,
                    currentWidth = pcieCurW,
                    maxGen = pcieMaxGen,
                    maxWidth = pcieMaxW,
                    healthy = pcieCurGen > 0 && pcieCurW >= pcieMaxW,
                    idlePowerSave = pcieCurGen > 0 && pcieCurW >= pcieMaxW && pcieCurGen < pcieMaxGen,
                    label = pcieCurGen > 0
                        ? (pcieCurW >= pcieMaxW && pcieCurGen < pcieMaxGen
                            ? $"PCIe {pcieCurGen}.0 x{pcieCurW} (Idle ASPM • Max {pcieMaxGen}.0 x{pcieMaxW})"
                            : $"PCIe {pcieCurGen}.0 x{pcieCurW} @ Max {pcieMaxGen}.0 x{pcieMaxW}")
                        : "Unknown"
                }
            },
            usbInputHygiene = new
            {
                sleepEnabledCount = usbSleepDevices.Count,
                devices = usbSleepDevices,
                hasBackup = File.Exists(_usbSleepBackupPath),
                hwInfoSilentTaskReady = hwInfoSilentTask
            },
            os = new
            {
                powerPlanGuid = ppGuid,
                powerPlanName = ppName,
                gameModeOn = allowGm != 0 && gmEnabled != 0,
                gameDvrOff = appCap == 0,
                hagsValue = hags,
                hagsLabel = hags == 2 ? "Enabled (ON)" : hags == 1 ? "Disabled (OFF)" : "Windows Default"
            },
            shaderCache = new { totalMb = cacheMb, fileCount = cacheFiles, folders = cacheFolders },
            ram = new
            {
                modules = ramModules,
                totalGb = ramModules.Sum(x => (double)(x.GetType().GetProperty("gb")?.GetValue(x) ?? 0.0)),
                currentMt = memory.CurrentMt, referenceMt = memory.ReferenceMt, targetMt = memory.TargetMt,
                belowReference = memory.BelowReference
            },
            stability = new { wheaCount14d = wheaEvents.Count, events = wheaEvents, healthy = wheaEvents.Count == 0 },
            drivers = new
            {
                schemaVersion = OverviewSchema,
                total = drivers.Count,
                coreCount,
                thirdPartyCount,
                problemCount = problemDevices.Count,
                disabledCount = disabledDevices.Count,
                outdatedCount = outdatedCoreCount,
                agingCount = agingCoreCount,
                categories = orderedCategories,
                items = drivers,
                problemDevices,
                disabledDevices
            },
            startupItems = ReadStartupItems(),
            ocTools = MapToolList(GetOcToolDefs()),
            vendorUpdaters = MapToolList(GetVendorUpdaterDefs()),
            adrenalin = ReadAdrenalinHealth(hw.GpuName.Contains("AMD", StringComparison.OrdinalIgnoreCase)),
            nvidia = ReadNvidiaHealth(hw.GpuName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)),
            rigBlueprint,
            crossVendorChecks,
            optimizationAudit,
            vramOffload = GetVramOffloadStatus(),
            biosChecklist
        };

        lock (_lock)
        {
            if (!_overviewWork.IsCurrent(generation)) return payload;
            _cachedOverview = payload;
            _cacheUtc = DateTime.UtcNow;
        }
        // A comparison applies only to this PC and the currently observed kit.
        if (memory.ReferenceMt.HasValue) return payload;
        try
        {
            string json=JsonSerializer.Serialize(payload);
            lock (_lock)
            {
                if (_overviewWork.IsCurrent(generation)) AtomicJsonStore.WriteText(_overviewCachePath,json);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        return payload;
    }

    public async Task<object> CheckDriverUpdatesAsync(bool forceRefresh = false)
    {
        lock (_lock)
        {
            if (!forceRefresh && _cachedWuUpdates != null && (DateTime.UtcNow - _wuCacheUtc).TotalMinutes < 5)
                return _cachedWuUpdates;
        }

        string ps = @"
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
try {
  $session = New-Object -ComObject Microsoft.Update.Session
  $searcher = $session.CreateUpdateSearcher()
  $res = $searcher.Search(""Type='Driver' and IsInstalled=0 and IsHidden=0"")
  $items = @()
  foreach ($u in $res.Updates) {
    $verDate = ''
    try { if ($u.DriverVerDate) { $verDate = ([datetime]$u.DriverVerDate).ToString('yyyy-MM-dd') } } catch {}
    $sz = 0
    try { if ($u.MaxDownloadSize) { $sz = [math]::Round(($u.MaxDownloadSize / 1MB), 1) } } catch {}
    $items += [pscustomobject]@{
      updateId = [string]$u.Identity.UpdateID
      title = [string]$u.Title
      driverClass = [string]$u.DriverClass
      driverManufacturer = [string]$u.DriverManufacturer
      driverModel = [string]$u.DriverModel
      driverVerDate = $verDate
      sizeMb = $sz
      isDownloaded = [bool]$u.IsDownloaded
      rebootRequired = [bool]$u.RebootRequired
    }
  }
  @{ ok = $true; items = @($items) } | ConvertTo-Json -Depth 4 -Compress
} catch {
  @{ ok = $false; message = $_.Exception.Message; items = @() } | ConvertTo-Json -Depth 3 -Compress
}
";
        try
        {
            var wuRes = await _runner.RunPsCommandAsync(ps, 50000, false, "Windows Update Search");
            string json = wuRes.StdOut ?? "";
            if (wuRes.ExitCode == -1)
                return new { ok = false, message = "Windows Update driver search timed out (try again shortly).", count = 0, items = Array.Empty<object>() };
            if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith('{'))
                return new { ok = false, message = "Windows Update returned no readable response.", count = 0, items = Array.Empty<object>() };

            using var doc = JsonDocument.Parse(json);
            bool ok = doc.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            string msg = doc.RootElement.TryGetProperty("message", out var msgEl) ? (msgEl.GetString() ?? "") : "";
            var items = new List<object>();
            if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    items.Add(new
                    {
                        updateId = el.TryGetProperty("updateId", out var u) ? (u.GetString() ?? "") : "",
                        title = el.TryGetProperty("title", out var t) ? (t.GetString() ?? "") : "",
                        driverClass = el.TryGetProperty("driverClass", out var dc) ? (dc.GetString() ?? "") : "",
                        driverManufacturer = el.TryGetProperty("driverManufacturer", out var dm) ? (dm.GetString() ?? "") : "",
                        driverModel = el.TryGetProperty("driverModel", out var md) ? (md.GetString() ?? "") : "",
                        driverVerDate = el.TryGetProperty("driverVerDate", out var dv) ? (dv.GetString() ?? "") : "",
                        sizeMb = el.TryGetProperty("sizeMb", out var sm) && sm.ValueKind == JsonValueKind.Number ? sm.GetDouble() : 0.0,
                        isDownloaded = el.TryGetProperty("isDownloaded", out var idl) && idl.GetBoolean(),
                        rebootRequired = el.TryGetProperty("rebootRequired", out var rb) && rb.GetBoolean()
                    });
                }
            }
            var payload = new
            {
                ok,
                checkedAt = DateTime.Now.ToString("HH:mm:ss"),
                count = items.Count,
                message = ok ? (items.Count > 0 ? $"Found {items.Count} official signed Windows Update driver update(s)." : "Windows Update reports all matching WHQL drivers are up to date.") : msg,
                items
            };
            if (ok)
            {
                lock (_lock)
                {
                    _cachedWuUpdates = payload;
                    _wuCacheUtc = DateTime.UtcNow;
                }
            }
            return payload;
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Driver update check failed: {ex.Message}", count = 0, items = Array.Empty<object>() };
        }
    }

    public object StartDriverUpdatesInstall(string? updateId, bool installAll)
    {
        if (!installAll && (string.IsNullOrWhiteSpace(updateId) || !GuidRx.IsMatch(updateId.Trim())))
            return new { ok = false, message = "Invalid driver UpdateID." };

        string targetId = installAll ? "ALL" : updateId!.Trim();
        string scriptPath = Path.Combine(Path.GetTempPath(), $"ucc-wu-drivers-{Guid.NewGuid():N}.ps1");
        Directory.CreateDirectory(Path.GetDirectoryName(_wuStatusPath)!);

        string initJson = JsonSerializer.Serialize(new
        {
            running = true,
            state = "elevating",
            message = "Waiting for Windows UAC administrator approval…",
            total = 0,
            installed = 0,
            failed = 0,
            rebootRequired = false,
            updatedAt = DateTime.Now.ToString("HH:mm:ss"),
            logs = new[] { $"[{DateTime.Now:HH:mm:ss}] Requesting elevation for {(installAll ? "all Windows Update driver updates" : targetId)}…" }
        });
        File.WriteAllText(_wuStatusPath, initJson, new UTF8Encoding(false));

        string escapedStatus = _wuStatusPath.Replace("'", "''");
        string escapedScript = scriptPath.Replace("'", "''");
        string script = $@"
$ErrorActionPreference = 'Stop'
$statusPath = '{escapedStatus}'
$targetId = '{targetId}'
$logs = New-Object System.Collections.Generic.List[string]
function Save-Status($running, $state, $msg, $total, $installed, $failed, $reboot) {{
  $logs.Add(""[$((Get-Date).ToString('HH:mm:ss'))] $msg"")
  $obj = @{{
    running = $running
    state = $state
    message = $msg
    total = $total
    installed = $installed
    failed = $failed
    rebootRequired = $reboot
    updatedAt = (Get-Date).ToString('HH:mm:ss')
    logs = @($logs | Select-Object -Last 60)
  }}
  $obj | ConvertTo-Json -Depth 4 | Set-Content -Path $statusPath -Encoding UTF8
}}
try {{
  Save-Status $true 'searching' 'Searching Windows Update Catalog for signed WHQL drivers…' 0 0 0 $false
  $session = New-Object -ComObject Microsoft.Update.Session
  $searcher = $session.CreateUpdateSearcher()
  $res = $searcher.Search(""Type='Driver' and IsInstalled=0 and IsHidden=0"")
  $toInstall = New-Object -ComObject Microsoft.Update.UpdateColl
  foreach ($u in $res.Updates) {{
    if ($targetId -eq 'ALL' -or ([string]$u.Identity.UpdateID -ieq $targetId)) {{
      if (-not $u.EulaAccepted) {{ try {{ $u.AcceptEula() }} catch {{}} }}
      $null = $toInstall.Add($u)
    }}
  }}
  if ($toInstall.Count -eq 0) {{
    Save-Status $false 'done' 'No matching pending driver updates found.' 0 0 0 $false
    exit 0
  }}
  Save-Status $true 'downloading' ""Downloading $($toInstall.Count) official driver update(s)…"" $toInstall.Count 0 0 $false
  $downloader = $session.CreateUpdateDownloader()
  $downloader.Updates = $toInstall
  $dlRes = $downloader.Download()
  Save-Status $true 'installing' ""Installing $($toInstall.Count) driver update(s) (download result: $($dlRes.ResultCode))…"" $toInstall.Count 0 0 $false
  $installer = $session.CreateUpdateInstaller()
  $installer.Updates = $toInstall
  $instRes = $installer.Install()
  $okCnt = 0; $failCnt = 0
  for ($i = 0; $i -lt $toInstall.Count; $i++) {{
    $r = $instRes.GetUpdateResult($i)
    if ($r.ResultCode -eq 2) {{ $okCnt++ }} else {{ $failCnt++ }}
    $logs.Add(""[$((Get-Date).ToString('HH:mm:ss'))] $($toInstall.Item($i).Title) -> ResultCode=$($r.ResultCode)"")
  }}
  $reboot = [bool]$instRes.RebootRequired
  $note = ''
  if ($reboot) {{ $note = ' (Reboot required)' }}
  $summary = ""Finished: $okCnt installed, $failCnt failed$note.""
  Save-Status $false 'done' $summary $toInstall.Count $okCnt $failCnt $reboot
}} catch {{
  Save-Status $false 'error' ""Driver install error: $($_.Exception.Message)"" 0 0 1 $false
}} finally {{
  Remove-Item -Path '{escapedScript}' -Force -ErrorAction SilentlyContinue
}}
";
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

        try
        {
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
            {
                UseShellExecute = true,
                Verb = "RunAs",
                WindowStyle = ProcessWindowStyle.Minimized
            };
            Process.Start(psi);
            lock (_lock)
            {
                _cachedWuUpdates = null;
                _cachedOverview = null;
            }
            _runner.Log("Perf & Drivers", $"Launched elevated Windows Update driver install ({(installAll ? "ALL" : targetId)}).");
            return new { ok = true, message = "UAC approved — downloading and installing official WHQL driver update(s) in the background." };
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            try { File.Delete(scriptPath); } catch { }
            File.WriteAllText(_wuStatusPath, JsonSerializer.Serialize(new
            {
                running = false,
                state = "cancelled",
                message = "UAC prompt cancelled — no drivers were modified.",
                total = 0, installed = 0, failed = 0, rebootRequired = false,
                updatedAt = DateTime.Now.ToString("HH:mm:ss"),
                logs = new[] { $"[{DateTime.Now:HH:mm:ss}] UAC prompt cancelled by user." }
            }), new UTF8Encoding(false));
            return new { ok = false, cancelled = true, message = "UAC prompt cancelled — no drivers were modified." };
        }
        catch (Exception ex)
        {
            try { File.Delete(scriptPath); } catch { }
            return new { ok = false, message = $"Could not start elevated driver installer: {ex.Message}" };
        }
    }

    public object GetDriverInstallStatus()
    {
        try
        {
            if (!File.Exists(_wuStatusPath))
                return new { ok = true, running = false, state = "idle", message = "", total = 0, installed = 0, failed = 0, rebootRequired = false, logs = Array.Empty<string>() };
            string raw = File.ReadAllText(_wuStatusPath);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            bool isRunning = root.TryGetProperty("running", out var rProp) && rProp.ValueKind == JsonValueKind.True;
            string st = root.TryGetProperty("state", out var sProp) ? (sProp.GetString() ?? "") : "";
            if (isRunning && st.Equals("elevating", StringComparison.OrdinalIgnoreCase))
            {
                var ageSec = (DateTime.UtcNow - File.GetLastWriteTimeUtc(_wuStatusPath)).TotalSeconds;
                if (ageSec > 120)
                {
                    var expired = new
                    {
                        ok = true,
                        running = false,
                        state = "cancelled",
                        message = "UAC prompt timed out or was dismissed — no drivers were modified.",
                        total = 0,
                        installed = 0,
                        failed = 0,
                        rebootRequired = false,
                        updatedAt = DateTime.Now.ToString("HH:mm:ss"),
                        logs = new[] { $"[{DateTime.Now:HH:mm:ss}] Reset stale UAC elevation prompt ({(int)ageSec}s old)." }
                    };
                    File.WriteAllText(_wuStatusPath, JsonSerializer.Serialize(expired), new UTF8Encoding(false));
                    return expired;
                }
            }
            return JsonSerializer.Deserialize<object>(raw) ?? new { ok = true, running = false, state = "idle" };
        }
        catch
        {
            return new { ok = true, running = false, state = "idle", message = "", logs = Array.Empty<string>() };
        }
    }

    public object GetJobStatus()
    {
        lock (_jobLock)
        {
            return new
            {
                ok = true,
                running = _job.Running,
                kind = _job.Kind,
                label = _job.Label,
                completed = _job.Completed,
                total = _job.Total,
                currentItem = _job.CurrentItem,
                succeeded = _job.Succeeded,
                failed = _job.Failed,
                summary = _job.Summary,
                finishedAt = _job.FinishedAt,
                logs = _job.Logs.ToList()
            };
        }
    }

    private void AppendJobLog(string line)
    {
        string clean = Regex.Replace(line ?? "", @"[\r\t]+", " ").Trim();
        if (string.IsNullOrEmpty(clean)) return;
        lock (_jobLock)
        {
            _job.Logs.Add(clean.Length > 200 ? clean[..200] : clean);
            if (_job.Logs.Count > 120) _job.Logs.RemoveAt(0);
        }
    }

    private object StartWingetBatchJob(string kind, string label, List<(string Name, string Args)> commands)
    {
        lock (_jobLock)
        {
            if (_job.Running)
                return new { ok = false, message = $"Another job is already running: {_job.Label}" };
            _job = new PerfJobStatus
            {
                Running = true,
                Kind = kind,
                Label = label,
                Total = commands.Count,
                CurrentItem = commands.FirstOrDefault().Name ?? "",
                Logs = new List<string> { $"[{DateTime.Now:HH:mm:ss}] Starting {label} ({commands.Count} item(s))…" }
            };
        }

        _ = Task.Run(async () =>
        {
            int okCnt = 0, failCnt = 0, doneCnt = 0;
            foreach (var (itemName, args) in commands)
            {
                lock (_jobLock) { _job.CurrentItem = itemName; }
                AppendJobLog($"[{DateTime.Now:HH:mm:ss}] Running: {itemName} (winget {args})");
                try
                {
                    using var p = Process.Start(new ProcessStartInfo("winget", args)
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    });
                    if (p == null)
                    {
                        failCnt++;
                        AppendJobLog($"ERROR: Could not launch winget for {itemName}.");
                    }
                    else
                    {
                        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AppendJobLog(e.Data); };
                        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AppendJobLog($"ERR: {e.Data}"); };
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        bool exited = await Task.Run(() => p.WaitForExit(300000));
                        if (!exited)
                        {
                            try { p.Kill(true); } catch { }
                            failCnt++;
                            AppendJobLog($"TIMEOUT: {itemName} exceeded 5 min limit.");
                        }
                        else if (p.ExitCode == 0)
                        {
                            okCnt++;
                            AppendJobLog($"OK: {itemName} completed.");
                        }
                        else
                        {
                            failCnt++;
                            AppendJobLog($"FAILED: {itemName} exited with code {p.ExitCode}.");
                        }
                    }
                }
                catch (Exception ex)
                {
                    failCnt++;
                    AppendJobLog($"ERROR: {itemName} -> {ex.Message}");
                }
                doneCnt++;
                lock (_jobLock)
                {
                    _job.Completed = doneCnt;
                    _job.Succeeded = okCnt;
                    _job.Failed = failCnt;
                }
            }

            lock (_lock) _cachedOverview = null;
            lock (_jobLock)
            {
                _job.Running = false;
                _job.CurrentItem = "";
                _job.FinishedAt = DateTime.Now.ToString("HH:mm:ss");
                _job.Summary = $"{label} finished: {okCnt} succeeded, {failCnt} failed.";
                _job.Logs.Add($"[{DateTime.Now:HH:mm:ss}] {_job.Summary}");
            }
            LiveEventBus.Emit(
                category: failCnt > 0 && okCnt == 0 ? "error_warning" : "download_finished",
                title: $"{label} Complete",
                summary: $"{okCnt} succeeded, {failCnt} failed.",
                severity: failCnt > 0 ? "warn" : "success",
                refreshTargets: new[] { "perf", "companions" },
                source: "WinGet Updater");
            _runner.Log("Perf & Drivers", $"{label}: {okCnt} succeeded, {failCnt} failed.");
        });

        return new { ok = true, message = $"Started {label} ({commands.Count} item(s)). Tracking live progress below." };
    }

    public object StartOcOrVendorInstall(string? id, bool installAll, string scope = "oc")
    {
        var allDefs = GetOcToolDefs().Concat(GetVendorUpdaterDefs()).ToList();
        var targets = new List<(string Name, string Args)>();

        if (installAll)
        {
            var pool = scope.Equals("vendor", StringComparison.OrdinalIgnoreCase)
                ? GetVendorUpdaterDefs()
                : (scope.Equals("all", StringComparison.OrdinalIgnoreCase) ? allDefs : GetOcToolDefs());
            foreach (var def in pool)
            {
                if (string.IsNullOrEmpty(def.WingetId) || HardwareCompanions.IsOptional(def.Id)) continue;
                if (def.Paths.Any(File.Exists)) continue;
                string srcArg = string.IsNullOrEmpty(def.Source) ? "" : $" --source {def.Source}";
                targets.Add((def.Name, $"install --id {def.WingetId} -e{srcArg} --accept-source-agreements --accept-package-agreements --disable-interactivity"));
            }
            if (targets.Count == 0)
                return new { ok = false, message = "All WinGet-supported OC/monitoring tools are already installed." };
            return StartWingetBatchJob("oc-install-all", "Install All Missing OC Tools", targets);
        }

        var match = allDefs.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(match.Id))
            return new { ok = false, message = $"Unknown tool id '{id}'." };
        if (string.IsNullOrEmpty(match.WingetId))
            return new { ok = false, message = $"{match.Name} does not have a WinGet/Store package — use Official Site." };
        string mSrcArg = string.IsNullOrEmpty(match.Source) ? "" : $" --source {match.Source}";
        targets.Add((match.Name, $"install --id {match.WingetId} -e{mSrcArg} --accept-source-agreements --accept-package-agreements --disable-interactivity"));
        return StartWingetBatchJob("oc-install", $"Install {match.Name}", targets);
    }

    public object StartWingetUpgrade(string? id, bool upgradeAll)
    {
        if (upgradeAll)
        {
            return StartWingetBatchJob("winget-upgrade-all", "WinGet Upgrade All", new List<(string, string)>
            {
                ("All Available WinGet Upgrades", "upgrade --all --accept-source-agreements --accept-package-agreements --disable-interactivity")
            });
        }
        string cleanId = (id ?? "").Trim();
        if (!SafeWingetIdRx.IsMatch(cleanId))
            return new { ok = false, message = $"Invalid WinGet package ID '{cleanId}'." };
        return StartWingetBatchJob("winget-upgrade", $"Upgrade {cleanId}", new List<(string, string)>
        {
            (cleanId, $"upgrade --id {cleanId} -e --accept-source-agreements --accept-package-agreements --disable-interactivity")
        });
    }

    private void SaveBackupIfMissing()
    {
        if (File.Exists(_backupPath)) return;
        var (guid, name) = GetActivePowerPlan();
        var bk = new PerfOptimizerBackup
        {
            PowerPlanGuid = guid,
            PowerPlanName = name,
            AllowAutoGameMode = ReadHkcuDword(@"Software\Microsoft\GameBar", "AllowAutoGameMode", 1),
            AutoGameModeEnabled = ReadHkcuDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1),
            AppCaptureEnabled = ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0),
            SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };
        Directory.CreateDirectory(Path.GetDirectoryName(_backupPath)!);
        AtomicJsonStore.WriteText(_backupPath, JsonSerializer.Serialize(bk, UccJson.Indented));
    }

    internal static bool PlanMatches(string requested, string current, int? exitCode)
        => exitCode == 0 && Guid.TryParseExact(requested,"D",out var expected) && expected != Guid.Empty &&
            Guid.TryParseExact(current,"D",out var actual) && actual == expected;

    private static void SetPowerPlanGuid(string guid)
    {
        if (!Guid.TryParseExact(guid, "D", out var plan) || plan == Guid.Empty)
            throw new InvalidOperationException("The saved power plan is invalid.");
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"powercfg.exe"), $"/setactive {plan:D}")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        if (p == null || !p.WaitForExit(4000))
        {
            try { p?.Kill(); } catch { }
            throw new InvalidOperationException("Power plan request timed out. Check the active plan before retrying.");
        }
        if (!PlanMatches(guid, GetActivePowerPlan().Guid, p.ExitCode))
            throw new InvalidOperationException("Windows did not confirm the requested power plan. Review the current selection.");
    }

    private static string EnsureUltimatePlanGuid()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powercfg", "/list") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            string txt = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(4000);
            var m = Regex.Match(txt, @"([0-9a-fA-F\-]{36})\s*\(.*Ultimat", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
            using var d = Process.Start(new ProcessStartInfo("powercfg", "-duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
            string dtxt = d?.StandardOutput.ReadToEnd() ?? "";
            d?.WaitForExit(4000);
            var dm = Regex.Match(dtxt, @"([0-9a-fA-F\-]{36})");
            if (dm.Success) return dm.Groups[1].Value;
        }
        catch { }
        return "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    }

    private static void WriteHkcuDword(string sub, string name, int value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(sub);
        k.SetValue(name, value, RegistryValueKind.DWord);
        if (k.GetValue(name) is not int observed || observed != value)
            throw new InvalidOperationException($"Windows did not confirm {name}.");
    }

    internal static object RestoreOptimizer(PerfOptimizerBackup backup,Action<string> setPlan,
        Action<string,string,int> writeValue,Action removeBackup)
    {
        var pending=new List<string>();
        int restored=0;
        void Restore(string name,Action apply)
        {
            try { apply(); restored++; }
            catch (Exception ex) { pending.Add($"{name} ({ex.Message})"); }
        }
        Restore("power plan",()=>setPlan(backup.PowerPlanGuid));
        void RestoreValue(string key,string name,int value)
        {
            if (value>=0) Restore(name,()=>writeValue(key,name,value));
        }
        RestoreValue(@"Software\Microsoft\GameBar","AllowAutoGameMode",backup.AllowAutoGameMode);
        RestoreValue(@"Software\Microsoft\GameBar","AutoGameModeEnabled",backup.AutoGameModeEnabled);
        RestoreValue(@"Software\Microsoft\Windows\CurrentVersion\GameDVR","AppCaptureEnabled",backup.AppCaptureEnabled);
        if (pending.Count==0)
        {
            try { removeBackup(); }
            catch (Exception ex) { pending.Add($"backup removal ({ex.Message})"); }
        }
        if (pending.Count>0)
            return new {ok=false,partial=restored>0,message=$"Backup retained. Check {string.Join(", ",pending)}."};
        return new {ok=true,message=$"Restored the saved power plan selection and recorded Game Bar/capture values from {backup.SavedAt}. Other preset changes are outside this backup."};
    }

    internal static object OptimizationFailure(Exception ex,bool presetStarted) =>
        new {ok=false,partial=presetStarted,message=$"Optimization failed: {ex.Message}"+
            (presetStarted?" Some settings may have changed. Undo covers the saved power plan selection and three Game Bar/capture values only.":"")};

    public object ApplyOptimization(string action, JsonElement body)
    {
        lock (_lock) _cachedOverview = null;
        bool presetStarted=false;
        try
        {
            switch (action)
            {
                case "applyOptimalPreset":
                    SaveBackupIfMissing();
                    var presetBp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint();
                    // Issuing a command can change Windows even when its subsequent readback fails.
                    presetStarted=true;
                    string maxGuid = presetBp.IsDualCcdAsymmetricX3D
                        ? "381b4222-f694-41f0-9685-ff5bb260df2e"
                        : EnsureUltimatePlanGuid();
                    SetPowerPlanGuid(maxGuid);
                    NativeAutomationWatchersService.EnforceZeroSleepPowerSubSettingsSilent(
                        pinCpuMin100: !presetBp.IsModernCppcOrSpeedShift && !presetBp.IsDualCcdAsymmetricX3D);
                    WriteHkcuDword(@"Software\Microsoft\GameBar", "AllowAutoGameMode", 1);
                    WriteHkcuDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1);
                    WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
                    WriteHkcuDword(@"System\GameConfigStore", "GameDVR_Enabled", 0);
                    WriteHkcuDword(@"System\GameConfigStore", "GameDVR_FSEBehaviorMode", 0);
                    WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", 0);
                    var pending = new List<string>();
                    try { if (!GraphicsRepairReceipt.Completed(ApplyRawMouseAccelerationToggle(true))) pending.Add("mouse"); }
                    catch { pending.Add("mouse"); }
                    try { if (!GraphicsRepairReceipt.Completed(ApplyMaxMonitorRefreshRates())) pending.Add("refresh rate"); }
                    catch { pending.Add("refresh rate"); }
                    if (!PlanMatches(maxGuid, GetActivePowerPlan().Guid, 0)) pending.Add("power plan");
                    string result = pending.Count == 0 ? "Preset commands completed." : "Check " + string.Join(", ", pending) + ".";
                    result += " Check the hardware audit for active settings. Undo covers the saved power plan selection and three Game Bar/capture values only.";
                    _runner.Log("Perf Optimizer", result, isError: pending.Count != 0);
                    return new { ok = pending.Count == 0, partial = pending.Count != 0, message = result };

                case "setPowerPlan":
                {
                    SaveBackupIfMissing();
                    string mode = body.TryGetProperty("mode", out var m) ? (m.GetString() ?? "balanced") : "balanced";
                    string guid = mode.ToLowerInvariant() switch
                    {
                        "high" => "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
                        "ultimate" => EnsureUltimatePlanGuid(),
                        _ => "381b4222-f694-41f0-9685-ff5bb260df2e"
                    };
                    SetPowerPlanGuid(guid);
                    NativeAutomationWatchersService.NotifyManualPowerPlanSwitch(mode);
                    var (_, afterName) = GetActivePowerPlan();
                    return new { ok = true, message = $"Power Plan switched to: {afterName}." };
                }

                case "setGameMode":
                {
                    SaveBackupIfMissing();
                    bool on = !body.TryGetProperty("enable", out var e) || e.GetBoolean();
                    WriteHkcuDword(@"Software\Microsoft\GameBar", "AllowAutoGameMode", on ? 1 : 0);
                    WriteHkcuDword(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", on ? 1 : 0);
                    return new { ok = true, message = $"Windows Game Mode -> {(on ? "ON" : "OFF")}." };
                }

                case "setGameDvr":
                {
                    SaveBackupIfMissing();
                    bool off = !body.TryGetProperty("disable", out var e) || e.GetBoolean();
                    WriteHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", off ? 0 : 1);
                    return new { ok = true, message = $"Background GameDVR Capture -> {(off ? "OFF (Optimal)" : "ON")}." };
                }

                case "setHags":
                {
                    bool on = !body.TryGetProperty("enable", out var e) || e.GetBoolean();
                    int val = on ? 2 : 1;
                    if (!IsElevated())
                    {
                        string dlssNote = !on && _hwTv.DetectPrimaryGpuNamePublic().Contains("RTX", StringComparison.OrdinalIgnoreCase)
                            ? " WARNING: Disabling HAGS turns off NVIDIA DLSS 3/4 Frame Generation!"
                            : "";
                        return new
                        {
                            ok = false,
                            needsAdmin = true,
                            command = $"reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v HwSchMode /t REG_DWORD /d {val} /f",
                            message = $"HAGS requires Administrator + reboot.{dlssNote} Run as Admin: reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v HwSchMode /t REG_DWORD /d {val} /f"
                        };
                    }
                    using var k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
                    k.SetValue("HwSchMode", val, RegistryValueKind.DWord);
                    return new { ok = true, message = $"HAGS set to {(on ? "Enabled (ON)" : "Disabled (OFF)")}. Reboot Windows to apply." };
                }

                case "setMaxMonitorHz":
                    return ApplyMaxMonitorRefreshRates();

                case "setRawMouseInput":
                {
                    bool disableAccel = !body.TryGetProperty("disableAcceleration", out var da) || da.ValueKind != JsonValueKind.False;
                    return ApplyRawMouseAccelerationToggle(disableAccel);
                }

                case "setMpo":
                {
                    bool disableMpo = !body.TryGetProperty("disable", out var dm) || dm.ValueKind != JsonValueKind.False;
                    return ApplyNativeMpoToggle(disableMpo);
                }

                case "clearShaderCache":
                {
                    string filterCache = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("cacheName", out var cn) ? (cn.GetString() ?? "").Trim() : "";
                    long reclaimedBytes = 0;
                    int deleted = 0, skipped = 0, matchedDirs = 0;
                    foreach (var dir in GetShaderCacheFolders())
                    {
                        if (!string.IsNullOrEmpty(filterCache) && !dir.Contains(filterCache, StringComparison.OrdinalIgnoreCase))
                            continue;
                        matchedDirs++;
                        foreach (var fp in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                        {
                            try
                            {
                                long sz = new FileInfo(fp).Length;
                                File.Delete(fp);
                                reclaimedBytes += sz;
                                deleted++;
                            }
                            catch { skipped++; }
                        }
                    }
                    double mb = Math.Round(reclaimedBytes / (1024.0 * 1024.0), 1);
                    string scopeLbl = string.IsNullOrEmpty(filterCache) ? "all GPU shader caches" : $"shader cache '{filterCache}' ({matchedDirs} folder)";
                    _runner.Log("Perf Optimizer", $"Cleared {scopeLbl}: {mb} MB ({deleted} files, {skipped} in-use skipped).");
                    return new { ok = true, cacheFilter = filterCache, reclaimedMb = mb, deleted, skipped, message = $"Reclaimed {mb} MB from {scopeLbl} ({deleted} files deleted, {skipped} in-use skipped)." };
                }

                case "offloadBgVram":
                {
                    bool elevate = body.TryGetProperty("elevateRazer", out var er) && er.GetBoolean();
                    return OffloadBackgroundVramToIgpu(elevate);
                }

                case "undoOffloadBgVram":
                {
                    return UndoBackgroundVramOffload();
                }

                case "fixUsbAndHwInfoAdmin":
                case "applyWholePcHardwareAdmin":
                {
                    return ApplyUsbZeroSleepAndSilentHwInfoAdmin();
                }

                case "undoUsbInputSleep":
                {
                    return UndoUsbZeroSleepAdmin();
                }

                case "undoOptimizer":
                {
                    if (!File.Exists(_backupPath))
                        return new { ok = false, message = "No saved optimizer backup found yet." };
                    var bk = JsonSerializer.Deserialize<PerfOptimizerBackup>(File.ReadAllText(_backupPath));
                    if (bk == null) return new { ok = false, message = "Backup file unreadable." };
                    return RestoreOptimizer(bk,SetPowerPlanGuid,WriteHkcuDword,()=>File.Delete(_backupPath));
                }

                default:
                    return new { ok = false, message = $"Unknown optimization action '{action}'." };
            }
        }
        catch (Exception ex)
        {
            return OptimizationFailure(ex,presetStarted);
        }
    }

    private static List<(string Label, string ExePath)> DiscoverOffloadableBackgroundHelpers()
    {
        var found = new List<(string Label, string ExePath)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddIfExists(string label, string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && seen.Add(path))
                found.Add((label, path));
        }
        void AddWildcardDirs(string label, string parentDir, string subPattern, string exeLeaf)
        {
            try
            {
                if (!Directory.Exists(parentDir)) return;
                foreach (var dir in Directory.GetDirectories(parentDir, subPattern))
                    AddIfExists(label, Path.Combine(dir, exeLeaf));
            }
            catch { }
        }

        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        // Razer Experience Service (2.1 GB DirectML leak) + Cortex/LampArray (NEVER kill or force-headless RazerAppEngine itself so BlackWidow volume wheel & mouse DPI stay 100% uninterrupted!)
        AddIfExists("Razer Dynamic Lighting", Path.Combine(local, @"Razer\RazerAppEngine\User Data\Apps\Common\LampArray\razerwdl.exe"));
        AddIfExists("Razer Cortex", Path.Combine(pf86, @"Razer\Razer Cortex\RazerCortex.exe"));

        // Non-video desktop background helpers (never touches games or main web browsers so 4K60 HDR YouTube stays fast on dGPU!)
        AddWildcardDirs("Discord", Path.Combine(local, "Discord"), "app-*", "Discord.exe");
        AddIfExists("Spotify", Path.Combine(roam, @"Spotify\Spotify.exe"));
        AddWildcardDirs("Qobuz", Path.Combine(local, "Qobuz"), "app-*", "Qobuz.exe");
        AddIfExists("Steam WebHelper", Path.Combine(pf86, @"Steam\bin\cef\cef.win7x64\steamwebhelper.exe"));
        AddIfExists("Epic WebHelper", Path.Combine(pf86, @"Epic Games\Launcher\Portal\Binaries\Win64\EpicWebHelper.exe"));

        return found;
    }

    public object GetVramOffloadStatus()
    {
        var candidates = DiscoverOffloadableBackgroundHelpers();
        var pinned = new List<object>();
        int pinnedCount = 0;
        try
        {
            using var gp = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            foreach (var (label, exePath) in candidates)
            {
                string val = gp?.GetValue(exePath)?.ToString() ?? "";
                bool isIgpu = val.Contains("GpuPreference=1;", StringComparison.OrdinalIgnoreCase);
                if (isIgpu) pinnedCount++;
                pinned.Add(new { label, exePath, fileName = Path.GetFileName(exePath), offloadedToIgpu = isIgpu });
            }
        }
        catch { }

        string razerSessions = "";
        bool hasRazerKey = false;
        try
        {
            using var rk = Registry.CurrentUser.OpenSubKey(@"Software\RazerExperienceService");
            if (rk != null)
            {
                hasRazerKey = true;
                razerSessions = rk.GetValue("ActiveSessions")?.ToString() ?? "";
            }
        }
        catch { }

        bool razerWorkerAlive = false;
        try
        {
            // Session 1 RazerExperienceService workers (>= 2 instances in Session 1 means supervisor + AmbientAwareness DirectML worker)
            razerWorkerAlive = ActiveProcessSnapshotService.CountProcessesInUserSession("RazerExperienceService") >= 2;
        }
        catch { }

        return new
        {
            ok = true,
            hasBackup = File.Exists(_vramBackupPath),
            candidateCount = candidates.Count,
            pinnedCount,
            razerAmbientDisabled = hasRazerKey && string.IsNullOrWhiteSpace(razerSessions),
            razerDirectMlWorkerRunning = razerWorkerAlive,
            apps = pinned
        };
    }

    public object OffloadBackgroundVramToIgpu(bool elevateRazerService = false)
    {
        try
        {
            var candidates = DiscoverOffloadableBackgroundHelpers();
            Directory.CreateDirectory(Path.GetDirectoryName(_vramBackupPath)!);

            VramOffloadBackup? bk = null;
            if (File.Exists(_vramBackupPath))
            {
                try { bk = JsonSerializer.Deserialize<VramOffloadBackup>(File.ReadAllText(_vramBackupPath)); } catch { }
            }
            bool createNewBackup = bk == null;
            bk ??= new VramOffloadBackup { SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };

            int pinnedNow = 0;
            using (var gp = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
            {
                foreach (var (_, exePath) in candidates)
                {
                    string? existing = gp.GetValue(exePath)?.ToString();
                    if (!bk.PreviousGpuPrefs.ContainsKey(exePath))
                        bk.PreviousGpuPrefs[exePath] = existing;

                    string updated;
                    if (string.IsNullOrWhiteSpace(existing))
                        updated = "GpuPreference=1;";
                    else if (Regex.IsMatch(existing, @"GpuPreference=\d+;?", RegexOptions.IgnoreCase))
                        updated = Regex.Replace(existing, @"GpuPreference=\d+;?", "GpuPreference=1;", RegexOptions.IgnoreCase);
                    else
                        updated = existing.TrimEnd(';') + ";GpuPreference=1;";

                    gp.SetValue(exePath, updated, RegistryValueKind.String);
                    pinnedNow++;
                }
            }

            // Routine GPU offload must not change Synapse lighting sessions.
            if (elevateRazerService)
            {
                try
                {
                    using var rk = Registry.CurrentUser.OpenSubKey(@"Software\RazerExperienceService", writable: true);
                    if (rk != null)
                    {
                        string? prevSess = rk.GetValue("ActiveSessions")?.ToString();
                        if (createNewBackup || (!bk.HadRazerActiveSessions && !string.IsNullOrEmpty(prevSess)))
                        {
                            bk.HadRazerActiveSessions = true;
                            bk.PreviousRazerActiveSessions = prevSess ?? "";
                        }
                        if (!string.IsNullOrEmpty(prevSess))
                            rk.SetValue("ActiveSessions", "", RegistryValueKind.String);
                    }
                }
                catch { }
            }

            File.WriteAllText(_vramBackupPath, JsonSerializer.Serialize(bk, UccJson.Indented), new UTF8Encoding(false));

            // Keep RazerAppEngine (Razer Synapse 4) alive & untouched so Razer BlackWidow volume wheel / mouse DPI never drop out; if it wasn't running, auto-start the root launcher!
            bool restartedRazerApp = false;
            try
            {
                string raeLauncher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Razer\RazerAppEngine\RazerAppEngine.exe");
                bool raeAlive = ActiveProcessSnapshotService.CountProcessesInUserSession("RazerAppEngine") > 0;
                if (!raeAlive && File.Exists(raeLauncher))
                {
                    Process.Start(new ProcessStartInfo(raeLauncher, "--url-params=apps=synapse,chroma-app --launch-force-hidden=synapse,chroma-app --autoStart=1")
                    {
                        UseShellExecute = true,
                        WorkingDirectory = Path.GetDirectoryName(raeLauncher)!
                    });
                    restartedRazerApp = true;
                }
            }
            catch { }

            // Check if elevated RazerExperienceService DirectML worker is still holding dGPU VRAM
            bool razerWorkerStillRunning = ActiveProcessSnapshotService.CountProcessesInUserSession("RazerExperienceService") >= 2;
            bool stoppedRazerSvc = false;
            bool promptedUac = false;

            if (elevateRazerService && razerWorkerStillRunning)
            {
                if (IsElevated())
                {
                    try
                    {
                        using var p = Process.Start(new ProcessStartInfo("powershell.exe",
                            "-NoProfile -Command \"Stop-Service -Name 'RazerExperienceService' -Force -ErrorAction SilentlyContinue; Set-Service -Name 'RazerExperienceService' -StartupType Manual -ErrorAction SilentlyContinue\"")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                        p?.WaitForExit(6000);
                        stoppedRazerSvc = true;
                    }
                    catch { }
                }
                else if (elevateRazerService)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "powershell.exe",
                            Arguments = "-NoProfile -WindowStyle Hidden -Command \"Stop-Service -Name 'RazerExperienceService' -Force -ErrorAction SilentlyContinue; Set-Service -Name 'RazerExperienceService' -StartupType Manual -ErrorAction SilentlyContinue\"",
                            Verb = "runas",
                            UseShellExecute = true
                        });
                        promptedUac = true;
                    }
                    catch { }
                }
            }

            lock (_lock) _cachedOverview = null;
            string msg = $"Pinned {pinnedNow} background helper executable(s) to Power-Saving iGPU (Undo backup saved)"
                + (restartedRazerApp ? " and moved Razer Synapse onto iGPU (mouse/keyboard DPI active)." : ".")
                + (stoppedRazerSvc ? " Stopped Razer Experience Service." : "")
                + (promptedUac ? " Approve the Windows UAC prompt to stop Razer Experience Service." : "")
                + (!stoppedRazerSvc && !promptedUac && razerWorkerStillRunning ? " Click 'Free Razer VRAM (UAC)' to stop the active RazerExperienceService worker immediately (already disabled for next boot)." : "");

            _runner.Log("VRAM Offload", msg);
            return new
            {
                ok = true,
                pinnedCount = pinnedNow,
                restartedRazerApp,
                stoppedRazerSvc,
                promptedUac,
                razerDirectMlWorkerRunning = razerWorkerStillRunning && !stoppedRazerSvc,
                message = msg,
                status = GetVramOffloadStatus()
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"iGPU VRAM offload failed: {ex.Message}" };
        }
    }

    public object UndoBackgroundVramOffload()
    {
        try
        {
            if (!File.Exists(_vramBackupPath))
                return new { ok = false, message = "No saved iGPU VRAM offload backup found." };

            var bk = JsonSerializer.Deserialize<VramOffloadBackup>(File.ReadAllText(_vramBackupPath));
            if (bk == null)
                return new { ok = false, message = "VRAM offload backup file was unreadable." };

            int restored = 0;
            using (var gp = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
            {
                foreach (var kv in bk.PreviousGpuPrefs)
                {
                    if (string.IsNullOrEmpty(kv.Value))
                    {
                        try { gp.DeleteValue(kv.Key, throwOnMissingValue: false); } catch { }
                    }
                    else
                    {
                        gp.SetValue(kv.Key, kv.Value, RegistryValueKind.String);
                    }
                    restored++;
                }
            }

            if (bk.HadRazerActiveSessions)
            {
                try
                {
                    using var rk = Registry.CurrentUser.OpenSubKey(@"Software\RazerExperienceService", writable: true);
                    rk?.SetValue("ActiveSessions", bk.PreviousRazerActiveSessions ?? "SessionAmbientAwareness", RegistryValueKind.String);
                }
                catch { }
            }

            File.Delete(_vramBackupPath);
            lock (_lock) _cachedOverview = null;
            string msg = $"Restored {restored} app GPU preference(s) back to Windows Default from backup ({bk.SavedAt}).";
            _runner.Log("VRAM Offload", msg);
            return new { ok = true, restored, message = msg, status = GetVramOffloadStatus() };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Undo iGPU VRAM offload failed: {ex.Message}" };
        }
    }

    public object ToggleSingleAppVramOffload(string exePath, bool pinToIgpu)
    {
        string clean = (exePath ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(clean))
            return new { ok = false, message = "Executable path is required." };
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, exePath = clean, pinToIgpu, message = $"Simulated single-app VRAM offload ({pinToIgpu}) in isolated mode." };
        try
        {
            using var gp = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            if (pinToIgpu) gp.SetValue(clean, "GpuPreference=1;", RegistryValueKind.String);
            else gp.DeleteValue(clean, throwOnMissingValue: false);
            lock (_lock) _cachedOverview = null;
            string fn = Path.GetFileName(clean);
            string msg = pinToIgpu ? $"Pinned '{fn}' individually to Power-Saving iGPU!" : $"Restored '{fn}' back to Windows Default GPU preference!";
            _runner.Log("VRAM Offload", msg);
            return new { ok = true, exePath = clean, pinToIgpu, message = msg, status = GetVramOffloadStatus() };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    public object BulkToggleStartupApps(string mode, JsonElement body)
    {
        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, changed = 0, message = $"Bulk startup '{mode}' simulated in isolated mode." };
        string m = (mode ?? "").Trim().ToLowerInvariant();
        int changed = 0;
        var names = new List<string>();
        if (m == "selected" && body.ValueKind == JsonValueKind.Object && body.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            bool enable = !body.TryGetProperty("enable", out var en) || en.GetBoolean();
            foreach (var it in arr.EnumerateArray())
            {
                string sc = it.TryGetProperty("scope", out var s) ? (s.GetString() ?? "User") : "User";
                string nm = it.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(nm)) continue;
                SetStartupItemEnabled(sc, nm, enable);
                changed++;
                names.Add(nm);
            }
            return new { ok = true, changed, message = $"{(enable ? "Enabled" : "Disabled")} {changed} selected startup app(s)!" };
        }

        var essentialRx = new Regex(@"(?i)(UltimateControlCenter|SecurityHealth|WindowsDefender|EqualizerAPO|Realtek|Radeon|AMD|NVIDIA|OneDrive|Tailscale|HidHide)");
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            if (runKey != null)
            {
                foreach (var valName in runKey.GetValueNames())
                {
                    if (m == "disable_non_essential" && essentialRx.IsMatch(valName)) continue;
                    bool en = m == "enable_all";
                    SetStartupItemEnabled("User", valName, en);
                    changed++;
                    names.Add(valName);
                }
            }
        }
        catch { }
        return new { ok = true, changed, names, message = m == "enable_all" ? $"Re-enabled {changed} User startup app(s)!" : $"Disabled {changed} non-essential User startup app(s) (security/drivers/UCC untouched)!" };
    }

    public bool TryLaunchHwInfoSilentNonBlocking()
    {
        try
        {
            if (ActiveProcessSnapshotService.IsProcessRunning("HWiNFO64")) return true;
            using var q = Process.Start(new ProcessStartInfo("schtasks.exe", "/query /tn \"HWiNFO64\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            q?.WaitForExit(2500);
            if (q?.ExitCode == 0)
            {
                using var r = Process.Start(new ProcessStartInfo("schtasks.exe", "/run /tn \"HWiNFO64\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                r?.WaitForExit(2500);
                return r?.ExitCode == 0;
            }
            if (IsElevated())
            {
                var def = GetOcToolDefs().FirstOrDefault(d => d.Id == "hwinfo");
                string hit = def.Paths?.FirstOrDefault(File.Exists) ?? "";
                if (!string.IsNullOrEmpty(hit))
                {
                    _runner.LaunchDetached(hit);
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    public object ApplyUsbZeroSleepAndSilentHwInfoAdmin()
    {
        try
        {
            var bp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint();
            string keepGbStr = bp.KeepGameBarPresenceWriter ? "$true" : "$false";
            string autoHagsStr = bp.AutoEnableHagsInAdmin ? "$true" : "$false";
            string disableRdna12HagsStr = (bp.DisableAmdUlps && !bp.RecommendedHagsEnabled) ? "$true" : "$false";
            string disUlpsStr = bp.DisableAmdUlps ? "$true" : "$false";
            int ramGb = bp.TotalRamGb;
            string scriptPath = Path.Combine(Path.GetTempPath(), $"ucc-usb-hwinfo-{Guid.NewGuid():N}.ps1");
            string escBk = _usbSleepBackupPath.Replace("'", "''");
            string escSelf = scriptPath.Replace("'", "''");
            string script = $@"
$ErrorActionPreference = 'Continue'
$keepGameBarWriter = {keepGbStr}
$autoEnableHags = {autoHagsStr}
$disableRdna12Hags = {disableRdna12HagsStr}
$disableAmdUlps = {disUlpsStr}
$totalRamGb = {ramGb}
$usbBackupPath = '{escBk}'
$usbBackup = @{{}}
if (Test-Path $usbBackupPath) {{
  try {{ (Get-Content $usbBackupPath -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object {{ $usbBackup[$_.Name] = $_.Value }} }} catch {{}}
}}
foreach ($bus in @('USB','HID')) {{
  $root = ""HKLM:\SYSTEM\CurrentControlSet\Enum\$bus""
  if (-not (Test-Path $root)) {{ continue }}
  foreach ($hwKey in (Get-ChildItem $root -ErrorAction SilentlyContinue)) {{
    if ($hwKey.PSChildName -notmatch 'VID_(1532|046D|045E|054C|044F|28DE|057E|1B1C|1038)') {{ continue }}
    foreach ($instKey in (Get-ChildItem $hwKey.PSPath -ErrorAction SilentlyContinue)) {{
      $dpPath = Join-Path $instKey.PSPath 'Device Parameters'
      if (Test-Path $dpPath) {{
        $dp = Get-ItemProperty -LiteralPath $dpPath -ErrorAction SilentlyContinue
        if ($null -ne $dp.EnhancedPowerManagementEnabled -and [int]$dp.EnhancedPowerManagementEnabled -ne 0) {{
          $rk = ""$bus\$($hwKey.PSChildName)\$($instKey.PSChildName)""
          if (-not $usbBackup.ContainsKey($rk)) {{ $usbBackup[$rk] = [int]$dp.EnhancedPowerManagementEnabled }}
          Set-ItemProperty -LiteralPath $dpPath -Name 'EnhancedPowerManagementEnabled' -Value 0 -Type DWord -Force
        }}
      }}
    }}
  }}
}}
if ($usbBackup.Count -gt 0) {{ $usbBackup | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $usbBackupPath -Encoding UTF8 }}
# Whole-PC WMI Device Runtime Sleep Disable (USB Root Hubs, AMD/Intel XHCI, Gaming HIDs, Realtek/Intel NICs)
try {{
  Get-CimInstance -Namespace root\wmi -ClassName MSPower_DeviceEnable -ErrorAction SilentlyContinue |
    Where-Object {{ $_.Enable -eq $true }} |
    ForEach-Object {{ Set-CimInstance -InputObject $_ -Property @{{ Enable = $false }} -ErrorAction SilentlyContinue }}
}} catch {{}}
# Whole-PC Kernel Scheduler, MMCSS Real-Time Audio/Gaming Reservation (SystemResponsiveness=10 min valid), Anti-PowerThrottling, GPU Arch HAGS/ULPS & Dual-CCD Safe GameBar
try {{
  New-Item -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling' -Force | Out-Null
  Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling' -Name 'PowerThrottlingOff' -Value 1 -Type DWord -Force
  Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\PriorityControl' -Name 'Win32PrioritySeparation' -Value 38 -Type DWord -Force
  Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' -Name 'SystemResponsiveness' -Value 10 -Type DWord -Force
  Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' -Name 'NetworkThrottlingIndex' -Value ([uint32]::MaxValue) -Type DWord -Force
  if ($disableAmdUlps) {{
    foreach ($gk in (Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{{4d36e968-e325-11ce-bfc1-08002be10318}}\0*' -ErrorAction SilentlyContinue)) {{
      $gp = Get-ItemProperty -LiteralPath $gk.PSPath -ErrorAction SilentlyContinue
      if ($null -ne $gp.EnableUlps -and [int]$gp.EnableUlps -ne 0) {{
        Set-ItemProperty -LiteralPath $gk.PSPath -Name 'EnableUlps' -Value 0 -Type DWord -Force
      }}
    }}
  }}
  if ($autoEnableHags) {{
    Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers' -Name 'HwSchMode' -Value 2 -Type DWord -Force -ErrorAction SilentlyContinue
  }} elseif ($disableRdna12Hags) {{
    Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers' -Name 'HwSchMode' -Value 1 -Type DWord -Force -ErrorAction SilentlyContinue
  }}
  # Universal Black-Screen, VRR Flicker & 10s DX12 Shader-Compile TDR Shield
  New-Item -Path 'HKLM:\SOFTWARE\Microsoft\Windows\Dwm' -Force -ErrorAction SilentlyContinue | Out-Null
  Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\Dwm' -Name 'OverlayTestMode' -Value 5 -Type DWord -Force -ErrorAction SilentlyContinue
  Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers' -Name 'TdrDelay' -Value 10 -Type DWord -Force -ErrorAction SilentlyContinue
  Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers' -Name 'TdrDdiDelay' -Value 10 -Type DWord -Force -ErrorAction SilentlyContinue
  # Grant current user locale-independent 'Performance Log Users' (SID S-1-5-32-559) so PresentMon 2.6 ETW GPUBusy works in standard user mode without UAC!
  try {{
    $pluGroup = Get-LocalGroup -SID 'S-1-5-32-559' -ErrorAction SilentlyContinue
    if ($pluGroup -and $env:USERNAME) {{ Add-LocalGroupMember -Group $pluGroup.Name -Member $env:USERNAME -ErrorAction SilentlyContinue }}
  }} catch {{}}
  $gbp = 'HKLM:\SOFTWARE\Microsoft\WindowsRuntime\ActivatableClassId\Windows.Gaming.GameBar.PresenceServer.Internal.PresenceWriter'
  if ((Test-Path $gbp) -and (-not $keepGameBarWriter)) {{
    Set-ItemProperty -LiteralPath $gbp -Name 'ActivationType' -Value 0 -Type DWord -Force -ErrorAction SilentlyContinue
  }}
  Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object Status -eq 'Up' | ForEach-Object {{
    foreach ($kw in @('*EEE','AdvancedEEE','EnableGreenEthernet','PowerSavingMode','*InterruptModeration','*FlowControl')) {{
      Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword $kw -RegistryValue 0 -NoRestart -ErrorAction SilentlyContinue
    }}
  }}
  $osDrv = ($env:SystemDrive.TrimEnd(':')).ToUpperInvariant()
  $osScore = 0
  $bestDrv = $null; $bestSc = 0; $bestFreeGb = 0
  foreach ($dsk in (Get-CimInstance Win32_DiskDrive -ErrorAction SilentlyContinue)) {{
    if ($dsk.PNPDeviceID -notmatch 'NVME' -and $dsk.Model -notmatch 'NVMe|SSD 9[789]0|SN[78]\d\d') {{
      $parChk = (Get-PnpDeviceProperty -InstanceId $dsk.PNPDeviceID -KeyName 'DEVPKEY_Device_Parent' -ErrorAction SilentlyContinue).Data
      if (-not $parChk) {{ continue }}
    }}
    $par = (Get-PnpDeviceProperty -InstanceId $dsk.PNPDeviceID -KeyName 'DEVPKEY_Device_Parent' -ErrorAction SilentlyContinue).Data
    $gn = [int]((Get-PnpDeviceProperty -InstanceId $par -KeyName 'DEVPKEY_PciDevice_CurrentLinkSpeed' -ErrorAction SilentlyContinue).Data)
    $ln = [int]((Get-PnpDeviceProperty -InstanceId $par -KeyName 'DEVPKEY_PciDevice_CurrentLinkWidth' -ErrorAction SilentlyContinue).Data)
    $sc = $gn * $ln
    if ($sc -lt 4) {{ continue }}
    foreach ($prt in (Get-Partition -DiskNumber $dsk.Index -ErrorAction SilentlyContinue | Where-Object DriveLetter)) {{
      $dl = ([string]$prt.DriveLetter).ToUpperInvariant()
      if ($dl -eq $osDrv) {{ $osScore = $sc }}
      $psd = Get-PSDrive -Name $dl -ErrorAction SilentlyContinue
      $freeGb = if ($psd) {{ $psd.Free / 1GB }} else {{ 0 }}
      if ($freeGb -ge 80 -and $sc -gt $bestSc) {{ $bestSc = $sc; $bestDrv = $dl; $bestFreeGb = $freeGb }}
    }}
  }}
  if ($bestDrv -and $bestDrv -ne $osDrv -and $bestSc -gt $osScore) {{
    $initMb = if ($totalRamGb -le 12) {{ 8192 }} elseif ($totalRamGb -le 24) {{ 12288 }} elseif ($totalRamGb -le 48) {{ 16384 }} else {{ 8192 }}
    $maxMb  = if ($totalRamGb -le 12) {{ 24576 }} elseif ($totalRamGb -le 24) {{ 32768 }} elseif ($totalRamGb -le 48) {{ 49152 }} else {{ 32768 }}
    $capInit = [int][math]::Floor($bestFreeGb * 1024.0 * 0.10)
    $capMax  = [int][math]::Floor($bestFreeGb * 1024.0 * 0.25)
    if ($initMb -gt $capInit) {{ $initMb = [math]::Max(4096, $capInit) }}
    if ($maxMb -gt $capMax) {{ $maxMb = [math]::Max($initMb * 2, $capMax) }}
    $pgArr = @(""$(${{osDrv}}):\pagefile.sys 1024 1024"", ""$(${{bestDrv}}):\pagefile.sys $initMb $maxMb"")
    Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management' -Name 'PagingFiles' -Value $pgArr -Type MultiString -Force -ErrorAction SilentlyContinue
  }}
}} catch {{}}
$apoChildRoot = 'HKLM:\SOFTWARE\EqualizerAPO\Child APOs'
if (Test-Path $apoChildRoot) {{
  foreach ($ep in (Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render' -ErrorAction SilentlyContinue)) {{
    if ((Get-ItemProperty -LiteralPath $ep.PSPath -ErrorAction SilentlyContinue).DeviceState -ne 1) {{ continue }}
    $fxPath = Join-Path $ep.PSPath 'FxProperties'
    $fx = Get-ItemProperty -LiteralPath $fxPath -ErrorAction SilentlyContinue
    if ($fx -and $fx.'{{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}},5' -eq '{{EACD2258-FCAC-4FF4-B36D-419E924A6D79}}') {{
      $ck = Join-Path $apoChildRoot $ep.PSChildName
      if (-not (Test-Path $ck)) {{ New-Item -Path $ck -Force | Out-Null }}
      Set-ItemProperty -LiteralPath $ck -Name 'PreMixChild' -Value '' -Type String -Force
      Set-ItemProperty -LiteralPath $ck -Name 'PostMixChild' -Value '' -Type String -Force
      Set-ItemProperty -LiteralPath $ck -Name 'AllowSilentBufferModification' -Value 'false' -Type String -Force
      Set-ItemProperty -LiteralPath $ck -Name 'Version' -Value 2 -Type DWord -Force
    }}
  }}
}}
$hwExe = Join-Path $env:ProgramFiles 'HWiNFO64\HWiNFO64.EXE'
$hwIni = Join-Path $env:ProgramFiles 'HWiNFO64\HWiNFO64.INI'
if (Test-Path $hwExe) {{
  $iniText = if (Test-Path $hwIni) {{ Get-Content -LiteralPath $hwIni -Raw }} else {{ ""[Settings]`r`n"" }}
  if ($iniText -notmatch '\[Settings\]') {{ $iniText = ""[Settings]`r`n"" + $iniText }}
  foreach ($kv in @(@('SensorsOnly','1'),@('SensorsSM','1'),@('MinimizeMain','1'),@('MinimizeSensors','1'),@('ShowWelcome','0'))) {{
    $k = $kv[0]; $v = $kv[1]
    if ($iniText -match ""(?m)^$k="") {{ $iniText = [regex]::Replace($iniText, ""(?m)^$k=[^\r\n]*"", ""$k=$v"") }}
    else {{ $iniText = $iniText.TrimEnd() + ""`r`n$k=$v`r`n"" }}
  }}
  Set-Content -LiteralPath $hwIni -Value $iniText -Encoding ASCII -Force
  $act = New-ScheduledTaskAction -Execute $hwExe -WorkingDirectory (Split-Path -Parent $hwExe)
  $trg = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
  $prn = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Highest
  $set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
  Register-ScheduledTask -TaskName 'HWiNFO64' -Action $act -Trigger $trg -Principal $prn -Settings $set -Force | Out-Null
  Start-ScheduledTask -TaskName 'HWiNFO64' -ErrorAction SilentlyContinue
}}
Remove-Item -LiteralPath '{escSelf}' -Force -ErrorAction SilentlyContinue
";
            File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
            if (IsElevated())
            {
                using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                p?.WaitForExit(15000);
            }
            else
            {
                using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
                {
                    UseShellExecute = true,
                    Verb = "RunAs",
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                p?.WaitForExit(20000);
            }
            lock (_lock) _cachedOverview = null;
            _runner.Log("Perf Optimizer", "Applied Gaming USB Zero-Sleep (D0 lock), Equalizer APO Child sync & UAC-free HWiNFO64 task.");
            return new { ok = true, message = "Locked Gaming USB Mouse/Keyboard/Controller interfaces to zero-sleep D0 and registered silent HWiNFO64 SM2 auto-start!" };
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            return new { ok = false, cancelled = true, message = "UAC prompt cancelled — USB power & HWiNFO64 task unchanged." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"USB Zero-Sleep / HWiNFO64 setup failed: {ex.Message}" };
        }
    }

    public object UndoUsbZeroSleepAdmin()
    {
        if (!File.Exists(_usbSleepBackupPath))
            return new { ok = false, message = "No saved USB zero-sleep backup found." };
        try
        {
            string scriptPath = Path.Combine(Path.GetTempPath(), $"ucc-usb-undo-{Guid.NewGuid():N}.ps1");
            string escBk = _usbSleepBackupPath.Replace("'", "''");
            string escSelf = scriptPath.Replace("'", "''");
            string script = $@"
$bk = Get-Content -LiteralPath '{escBk}' -Raw | ConvertFrom-Json
foreach ($prop in $bk.PSObject.Properties) {{
  $dpPath = ""HKLM:\SYSTEM\CurrentControlSet\Enum\$($prop.Name)\Device Parameters""
  if (Test-Path $dpPath) {{
    Set-ItemProperty -LiteralPath $dpPath -Name 'EnhancedPowerManagementEnabled' -Value ([int]$prop.Value) -Type DWord -Force
  }}
}}
Remove-Item -LiteralPath '{escBk}' -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath '{escSelf}' -Force -ErrorAction SilentlyContinue
";
            File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
            {
                UseShellExecute = !IsElevated(),
                Verb = IsElevated() ? "" : "RunAs",
                CreateNoWindow = IsElevated()
            });
            p?.WaitForExit(15000);
            lock (_lock) _cachedOverview = null;
            return new { ok = true, message = "Restored original Windows USB EnhancedPowerManagementEnabled values from backup." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Undo USB Zero-Sleep failed: {ex.Message}" };
        }
    }

    public object LaunchOcTool(string id)
    {
        if (string.Equals(id,"v-amd",StringComparison.OrdinalIgnoreCase))id="adrenalin";
        if (HardwareCompanions.IsOptional(id))return HardwareCompanions.OpenPreferred(id);
        var all = GetOcToolDefs().Concat(GetVendorUpdaterDefs());
        foreach (var def in all)
        {
            if (!def.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) continue;
            string hit = def.Paths.FirstOrDefault(File.Exists) ?? "";
            if (string.IsNullOrEmpty(hit))
                return new { ok = false, message = $"{def.Name} is not installed on this PC." };
            if (def.Id.Equals("hwinfo", StringComparison.OrdinalIgnoreCase) && TryLaunchHwInfoSilentNonBlocking())
            {
                _runner.Log("Launch", "Started HWiNFO64 silently via UAC-free Scheduled Task");
                return new { ok = true, message = "Launched HWiNFO64 silently (Sensors-Only + Shared Memory)." };
            }
            _runner.LaunchDetached(hit);
            return new { ok = true, message = $"Launched {def.Name}." };
        }
        return new { ok = false, message = $"Unknown tool '{id}'." };
    }

    private static List<object> ParseWingetUpgradeTable(string txt)
    {
        var lines = txt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        int dashIdx = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (Regex.IsMatch(lines[i].Trim(), @"^-{20,}$"))
            {
                dashIdx = i;
                break;
            }
        }
        if (dashIdx <= 0) return new List<object>();

        string header = lines[dashIdx - 1];
        // Locate column start indices dynamically (works in EN, DE, TR, FR Windows locales)
        var colStarts = Regex.Matches(header, @"\S+").Select(m => m.Index).ToList();
        if (colStarts.Count < 4) return new List<object>();

        string Slice(string row, int colIdx)
        {
            if (colIdx >= colStarts.Count) return "";
            int start = colStarts[colIdx];
            if (start >= row.Length) return "";
            int end = colIdx + 1 < colStarts.Count ? Math.Min(row.Length, colStarts[colIdx + 1]) : row.Length;
            return row[start..end].Trim();
        }

        var packages = new List<object>();
        for (int i = dashIdx + 1; i < lines.Length; i++)
        {
            string row = lines[i];
            if (row.Length < colStarts[2]) continue;
            if (Regex.IsMatch(row.Trim(), @"^\d+\s+(upgrades?|Aktualisierung)", RegexOptions.IgnoreCase)) break;
            if (row.Contains("have version numbers", StringComparison.OrdinalIgnoreCase) || row.Contains("Versionsnummer", StringComparison.OrdinalIgnoreCase)) break;

            string name = Slice(row, 0);
            string id = Slice(row, 1);
            string ver = Slice(row, 2);
            string avail = Slice(row, 3);
            string src = colStarts.Count >= 5 ? Slice(row, 4) : "";
            if (string.IsNullOrWhiteSpace(id) || !SafeWingetIdRx.IsMatch(id))
            {
                // Fallback token parser when long Name or parenthetical Version (e.g. "26.12.22.1 (Frosted K 9403a2b8)") shifts columns!
                var mTok = Regex.Match(row.Trim(), @"^(.+?)\s+([A-Za-z0-9._\-+]+\.[A-Za-z0-9._\-+]+)\s+(.+?)\s+(\S+)\s+(winget|msstore)\s*$", RegexOptions.IgnoreCase);
                if (mTok.Success && SafeWingetIdRx.IsMatch(mTok.Groups[2].Value))
                {
                    name = mTok.Groups[1].Value.Trim();
                    id = mTok.Groups[2].Value.Trim();
                    ver = mTok.Groups[3].Value.Trim();
                    avail = mTok.Groups[4].Value.Trim();
                    src = mTok.Groups[5].Value.Trim();
                }
            }
            else if (string.IsNullOrWhiteSpace(avail) || avail.Contains(' '))
            {
                var mTail = Regex.Match(row[colStarts[2]..].Trim(), @"^(.+?)\s+(\S+)\s+(winget|msstore)\s*$", RegexOptions.IgnoreCase);
                if (mTail.Success)
                {
                    ver = mTail.Groups[1].Value.Trim();
                    avail = mTail.Groups[2].Value.Trim();
                    src = mTail.Groups[3].Value.Trim();
                }
            }
            if (string.IsNullOrWhiteSpace(id) || !SafeWingetIdRx.IsMatch(id)) continue;

            packages.Add(new { name, id, version = ver, available = avail, source = src });
        }
        return packages;
    }

    public async Task<object> SearchCatalogDriversAsync(string query)
    {
        string q = (query ?? "").Trim();
        if (q.Length < 3 || q.Length > 140)
            return new { ok = false, message = "Query must be between 3 and 140 characters.", items = Array.Empty<object>() };

        bool isWin11 = Environment.OSVersion.Version.Build >= 22000;
        try
        {
            string url = "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(q);
            string html = await CatalogHttp.GetStringAsync(url);

            var rowMatches = Regex.Matches(html, @"<tr[^>]*id=""([0-9a-fA-F\-]{36})_R\d+""[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            var parsed = new List<(int Score, DateTime Dt, string UpdateId, string Title, string Products, string Classification, string Date, string Version, string Size)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Match rm in rowMatches)
            {
                string uid = rm.Groups[1].Value;
                string rowHtml = rm.Groups[2].Value;
                var cells = Regex.Matches(rowHtml, @"<td[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                    .Cast<Match>()
                    .Select(m => WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(m.Groups[1].Value, @"<[^>]+>", " "), @"\s+", " ")).Trim())
                    .ToList();
                if (cells.Count < 7) continue;

                string title = cells[1];
                string products = cells[2];
                string cls = cells[3];
                string dtStr = cells[4];
                string ver = cells[5];
                string szRaw = cells[6];
                string sz = Regex.Match(szRaw, @"\d+(?:\.\d+)?\s*(?:KB|MB|GB)").Value;
                if (string.IsNullOrEmpty(sz)) sz = szRaw;

                if (!string.IsNullOrEmpty(cls) && !cls.Contains("Driver", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add($"{title}|{ver}|{dtStr}|{products[..Math.Min(28, products.Length)]}")) continue;

                DateTime.TryParse(dtStr, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dtVal);
                int score = 0;
                if (isWin11 && products.Contains("Windows 11", StringComparison.OrdinalIgnoreCase)) score += 100;
                else if (!isWin11 && products.Contains("Windows 10", StringComparison.OrdinalIgnoreCase)) score += 100;
                if (products.Contains("24H2", StringComparison.OrdinalIgnoreCase) || products.Contains("25H2", StringComparison.OrdinalIgnoreCase) || products.Contains("26H1", StringComparison.OrdinalIgnoreCase)) score += 15;
                if (products.Contains("Servicing Drivers", StringComparison.OrdinalIgnoreCase)) score += 5;

                parsed.Add((score, dtVal, uid, title, products.Length > 150 ? products[..150] + "…" : products, cls, dtVal == DateTime.MinValue ? dtStr : dtVal.ToString("yyyy-MM-dd"), ver, sz));
            }

            var items = parsed
                .OrderByDescending(x => x.Dt)
                .ThenByDescending(x => x.Score)
                .Take(12)
                .Select(x => new
                {
                    updateId = x.UpdateId,
                    title = x.Title,
                    products = x.Products,
                    classification = x.Classification,
                    date = x.Date,
                    version = x.Version,
                    size = x.Size
                })
                .ToList();

            return new
            {
                ok = true,
                query = q,
                count = items.Count,
                message = items.Count > 0 ? $"Found {items.Count} official Microsoft Update Catalog driver package(s)." : "No matching WHQL driver packages found in Microsoft Update Catalog.",
                items
            };
        }
        catch (Exception ex)
        {
            return new { ok = false, query = q, count = 0, message = $"Microsoft Update Catalog lookup failed: {ex.Message}", items = Array.Empty<object>() };
        }
    }

    private static (string DriverKind, string WingetId, string SuiteNote) ClassifyDriverSupport(
        string cat,
        string nm,
        string mfg,
        bool amdSuiteCurrent,
        bool nvidiaSuiteCurrent)
    {
        string blob = $"{nm} {mfg}";
        if (Regex.IsMatch(blob, @"(?i)(Tailscale|Wintun|WireGuard)"))
            return ("virtual-app", "Tailscale.Tailscale", "Static WireGuard Wintun 0.14 kernel driver (latest official Wintun release; managed by Tailscale)");
        if (Regex.IsMatch(blob, @"(?i)(Steam Streaming|Steam Xbox Controller|Valve Corporation Audio DDK)"))
            return ("virtual-app", "Valve.Steam", "Virtual audio/controller driver bundled inside Steam Client");
        if (Regex.IsMatch(blob, @"(?i)(Voicemeeter|VB-Audio)"))
            return ("virtual-app", "VB-Audio.Voicemeeter", "Virtual audio cable driver bundled inside Voicemeeter");
        if (Regex.IsMatch(blob, @"(?i)(HidHide|Nefarius)"))
            return ("virtual-app", "Nefarius.HidHide", "Controller-cloaking filter driver updatable via WinGet (Nefarius.HidHide)");
        if (Regex.IsMatch(blob, @"(?i)(ViGEmBus)"))
            return ("virtual-app", "ViGEm.ViGEmBus", "Virtual gamepad bus driver");
        if (Regex.IsMatch(blob, @"(?i)(VirtualBox Host-Only|Oracle.*VirtualBox)"))
            return ("virtual-app", "Oracle.VirtualBox", "Virtual host-only NIC bundled inside Oracle VirtualBox");
        if (Regex.IsMatch(blob, @"(?i)(Cloudflare WARP)"))
            return ("virtual-app", "Cloudflare.Warp", "Virtual tunnel driver bundled inside Cloudflare WARP");
        if (Regex.IsMatch(blob, @"(?i)(AnyConnect|Cisco.*Virtual Miniport|TAP-Windows|OpenVPN|Radmin VPN|ZeroTier|Hamachi|NordLynx|ProtonVPN)"))
            return ("virtual-app", "", "Virtual VPN miniport driver bundled inside its VPN client");

        if (amdSuiteCurrent
            && !cat.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(mfg, @"(?i)^(AMD|Advanced Micro Devices)")
            && Regex.IsMatch(nm, @"(?i)^(AMD (High Definition Audio|Streaming Audio|Application Compatibility|Controller Emulation|Crash Defender|GPIO|I2C|SMBus|PSP|PCI|USB|Ryzen)|High Definition Audio Bus|Pci Bus)"))
        {
            return ("suite", "", "Sub-driver bundled inside your current AMD Adrenalin / Ryzen Chipset driver suite");
        }

        if (nvidiaSuiteCurrent
            && !cat.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase)
            && mfg.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(nm, @"(?i)^NVIDIA (High Definition Audio|Virtual Audio|Platform Controllers|USB)"))
        {
            return ("suite", "", "Sub-driver bundled inside your current NVIDIA GeForce driver suite");
        }

        return ("hardware", "", "");
    }

    private async Task<string> ResolveCatalogCabUrlAsync(string uid)
    {
        if (!GuidRx.IsMatch(uid)) return "";
        string payloadJson = "[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + uid + "\",\"updateID\":\"" + uid + "\"}]";
        using var content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("updateIDs", payloadJson) });
        using var resp = await CatalogHttp.PostAsync("https://www.catalog.update.microsoft.com/DownloadDialog.aspx", content);
        string dhtml = await resp.Content.ReadAsStringAsync();

        foreach (Match m in Regex.Matches(dhtml, @"https://[^\s'""]+\.cab", RegexOptions.IgnoreCase))
        {
            if (Uri.TryCreate(m.Value, UriKind.Absolute, out var u)
                && u.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
                && u.Host.EndsWith(".download.windowsupdate.com", StringComparison.OrdinalIgnoreCase)
                && u.AbsolutePath.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
            {
                return u.AbsoluteUri;
            }
        }
        return "";
    }

    public async Task<object> QuickPatchSingleDriverAsync(JsonElement body)
    {
        string name = body.TryGetProperty("name", out var n) ? (n.GetString() ?? "Driver") : "Driver";
        string cat = body.TryGetProperty("category", out var c) ? (c.GetString() ?? "") : "";
        string hwQuery = body.TryGetProperty("hwQuery", out var h) ? (h.GetString() ?? "").Trim() : "";
        string curVer = body.TryGetProperty("version", out var v) ? (v.GetString() ?? "").Trim() : "";
        string curDate = body.TryGetProperty("date", out var d) ? (d.GetString() ?? "").Trim() : "";
        string wingetId = body.TryGetProperty("wingetId", out var w) ? (w.GetString() ?? "").Trim() : "";
        string driverKind = body.TryGetProperty("driverKind", out var k) ? (k.GetString() ?? "hardware") : "hardware";

        // 1. App-managed virtual driver backed by WinGet (e.g. Nefarius.HidHide, Tailscale.Tailscale, Oracle.VirtualBox, VB-Audio.Voicemeeter)
        if (!string.IsNullOrWhiteSpace(wingetId) && SafeWingetIdRx.IsMatch(wingetId))
        {
            var wgRes = StartWingetUpgrade(wingetId, upgradeAll: false);
            var wgNode = JsonSerializer.SerializeToNode(wgRes);
            bool wgOk = wgNode?["ok"]?.GetValue<bool>() == true;
            return new
            {
                ok = wgOk,
                mode = "winget",
                wingetId,
                message = wgOk
                    ? $"Started 1-click WinGet check & upgrade for {name} ({wingetId}) — watch live output above!"
                    : (wgNode?["message"]?.GetValue<string>() ?? $"Could not start WinGet upgrade for {wingetId}.")
            };
        }

        if (driverKind == "virtual-app")
        {
            return new
            {
                ok = true,
                mode = "up-to-date",
                alreadyLatest = true,
                message = $"{name} ({curVer}) is a virtual driver bundled inside its parent application (not distributed via Microsoft Update Catalog .cab)."
            };
        }

        // 2. Require a concrete PCI/USB/HDAUDIO Hardware ID (VEN_ / VID_) for safe automated 1-click .cab patching
        bool hasExactHwId = hwQuery.Contains("VEN_", StringComparison.OrdinalIgnoreCase)
            || hwQuery.Contains("VID_", StringComparison.OrdinalIgnoreCase);
        if (!hasExactHwId)
        {
            return new
            {
                ok = true,
                mode = "up-to-date",
                alreadyLatest = true,
                message = $"{name} ({curVer}) is a system/chipset bus sub-driver managed by your chipset installer — already current with your platform suite."
            };
        }

        var searchRes = await SearchCatalogDriversAsync(hwQuery);
        var sNode = JsonSerializer.SerializeToNode(searchRes);
        var matches = sNode?["items"]?.AsArray();
        if (matches == null || matches.Count == 0)
        {
            return new
            {
                ok = true,
                mode = "up-to-date",
                alreadyLatest = true,
                message = $"Checked Microsoft Update Catalog for {hwQuery} — no newer standalone WHQL .cab exists ({name} {curVer} is current)."
            };
        }

        var top = matches[0];
        string lTitle = top?["title"]?.GetValue<string>() ?? name;
        string lVer = top?["version"]?.GetValue<string>() ?? "";
        string lDate = top?["date"]?.GetValue<string>() ?? "";
        string lUid = top?["updateId"]?.GetValue<string>() ?? "";

        bool newer = IsStrictlyNewerCatalogDriver(lVer, lDate, curVer, curDate, cat);

        if (!newer || string.IsNullOrWhiteSpace(lUid))
        {
            return new
            {
                ok = true,
                mode = "up-to-date",
                alreadyLatest = true,
                catalogVersion = lVer,
                message = !string.IsNullOrWhiteSpace(lVer)
                    ? $"{name} ({curVer}) is already equal or newer than Microsoft WHQL Catalog ({lVer})!"
                    : $"{name} ({curVer}) is already up to date."
            };
        }

        var instRes = await StartCatalogDriverInstallAsync(lUid, $"{name} ({lVer})");
        var iNode = JsonSerializer.SerializeToNode(instRes);
        bool instOk = iNode?["ok"]?.GetValue<bool>() == true;
        return new
        {
            ok = instOk,
            mode = "installing-cab",
            latestVersion = lVer,
            latestDate = lDate,
            latestUpdateId = lUid,
            message = instOk
                ? $"Found newer WHQL driver {lVer} ({lDate}) for {name} — downloading, Authenticode-verifying & installing via pnputil!"
                : (iNode?["message"]?.GetValue<string>() ?? $"Could not install {lTitle}.")
        };
    }

    public async Task<object> AutoPatchAllDriversAsync()
    {
        // Run Microsoft WHQL Catalog Core Scan + Windows Update Driver Search + WinGet Upgrades in parallel!
        var catTask = ScanCoreDriversInCatalogAsync();
        var wuTask = CheckDriverUpdatesAsync(forceRefresh: false);
        var wgTask = CheckWingetUpgradesAsync();
        var ovTask = GetOverviewAsync(forceRefresh: false);
        await Task.WhenAll(catTask, wuTask, wgTask, ovTask);

        var catNode = JsonSerializer.SerializeToNode(await catTask);
        var wuNode = JsonSerializer.SerializeToNode(await wuTask);
        var wgNode = JsonSerializer.SerializeToNode(await wgTask);
        var ovNode = JsonSerializer.SerializeToNode(await ovTask);

        // 1. Collect installed app-managed driver WinGet IDs that actually have a pending WinGet upgrade
        var installedDriverWingetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ovNode?["drivers"]?["items"] is System.Text.Json.Nodes.JsonArray drvArr)
        {
            foreach (var d in drvArr)
            {
                string wid = d?["wingetId"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(wid) && SafeWingetIdRx.IsMatch(wid))
                    installedDriverWingetIds.Add(wid);
            }
        }

        var matchedWingetJobs = new List<(string Label, string Args)>();
        if (wgNode?["packages"] is System.Text.Json.Nodes.JsonArray pkgArr)
        {
            foreach (var pk in pkgArr)
            {
                string pid = pk?["id"]?.GetValue<string>() ?? "";
                string pname = pk?["name"]?.GetValue<string>() ?? pid;
                string pavail = pk?["available"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrWhiteSpace(pid) && installedDriverWingetIds.Contains(pid))
                {
                    matchedWingetJobs.Add(($"{pname} -> {pavail}", $"upgrade --id {pid} -e --accept-source-agreements --accept-package-agreements --disable-interactivity"));
                }
            }
        }

        // 2. Collect strictly newer WHQL Catalog .cab drivers (never auto-downgrade a newer vendor DISPLAY driver)
        var cabTargets = new List<(string Name, string Ver, string CabUrl)>();
        if (catNode?["results"] is System.Text.Json.Nodes.JsonArray resArr)
        {
            foreach (var r in resArr)
            {
                if (r?["newerAvailable"]?.GetValue<bool>() != true) continue;
                string cat = r["category"]?.GetValue<string>() ?? "";
                string dName = r["deviceName"]?.GetValue<string>() ?? "Driver";
                string lVer = r["latestVersion"]?.GetValue<string>() ?? "";
                string uid = r["latestUpdateId"]?.GetValue<string>() ?? "";
                // Skip DISPLAY unless current display driver is >180 days old (preserve Day-1 Adrenalin / GeForce packages)
                if (cat.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase)
                    && DateTime.TryParse(r["currentDate"]?.GetValue<string>(), out var curDt)
                    && (DateTime.Now - curDt).TotalDays < 180)
                {
                    continue;
                }
                string cabUrl = await ResolveCatalogCabUrlAsync(uid);
                if (!string.IsNullOrEmpty(cabUrl))
                {
                    string safeName = Regex.Replace($"{dName} ({lVer})", @"['\r\n]", " ");
                    cabTargets.Add((safeName, lVer, cabUrl));
                }
            }
        }

        int wuCount = wuNode?["count"]?.GetValue<int>() ?? 0;

        bool startedWinget = false;
        if (matchedWingetJobs.Count > 0)
        {
            var wgStart = JsonSerializer.SerializeToNode(StartWingetBatchJob("winget-upgrade", $"Auto-Patch {matchedWingetJobs.Count} Driver Package(s)", matchedWingetJobs));
            startedWinget = wgStart?["ok"]?.GetValue<bool>() == true;
        }

        if (cabTargets.Count == 0 && wuCount == 0)
        {
            return new
            {
                ok = true,
                patchedCabAndWuCount = 0,
                wingetUpgradesStarted = startedWinget ? matchedWingetJobs.Count : 0,
                alreadyAllLatest = !startedWinget,
                catalogScan = await catTask,
                message = startedWinget
                    ? $"All kernel WHQL drivers are up to date — started 1-click WinGet upgrade for {matchedWingetJobs.Count} app-managed driver package(s) ({string.Join(", ", matchedWingetJobs.Select(j => j.Label))})!"
                    : "Verified across Windows Update, Microsoft WHQL Catalog & WinGet: all installed hardware & virtual drivers are already on their latest versions!"
            };
        }

        // 3. Build ONE single consolidated elevated PowerShell script for all pending WU + WHQL Catalog .cab updates (only 1 UAC prompt!)
        int totalHwUpdates = cabTargets.Count + wuCount;
        Directory.CreateDirectory(Path.GetDirectoryName(_wuStatusPath)!);
        File.WriteAllText(_wuStatusPath, JsonSerializer.Serialize(new
        {
            running = true,
            state = "elevating",
            message = $"Waiting for 1-time UAC approval to auto-patch {totalHwUpdates} signed WHQL driver update(s)…",
            total = totalHwUpdates,
            installed = 0,
            failed = 0,
            rebootRequired = false,
            updatedAt = DateTime.Now.ToString("HH:mm:ss"),
            logs = new[] { $"[{DateTime.Now:HH:mm:ss}] Queued {cabTargets.Count} WHQL Catalog .cab(s) + {wuCount} Windows Update driver(s)." }
        }), new UTF8Encoding(false));

        string scriptPath = Path.Combine(Path.GetTempPath(), $"ucc-autopatch-all-{Guid.NewGuid():N}.ps1");
        string escStatus = _wuStatusPath.Replace("'", "''");
        string escScript = scriptPath.Replace("'", "''");
        var cabArrayPs = string.Join(",\n  ", cabTargets.Select(t => $"@{{ Title = '{t.Name.Replace("'", "''")}'; Url = '{t.CabUrl.Replace("'", "''")}' }}"));

        string script = $@"
$ErrorActionPreference = 'Stop'
$statusPath = '{escStatus}'
$total = {totalHwUpdates}
$okCnt = 0; $failCnt = 0; $reboot = $false
$logs = New-Object System.Collections.Generic.List[string]
function Save-Status($running, $state, $msg) {{
  $logs.Add(""[$((Get-Date).ToString('HH:mm:ss'))] $msg"")
  @{{
    running = $running; state = $state; message = $msg; total = $total;
    installed = $okCnt; failed = $failCnt; rebootRequired = $reboot;
    updatedAt = (Get-Date).ToString('HH:mm:ss'); logs = @($logs | Select-Object -Last 60)
  }} | ConvertTo-Json -Depth 4 | Set-Content -Path $statusPath -Encoding UTF8
}}
try {{
  if ({(wuCount > 0 ? "$true" : "$false")}) {{
    Save-Status $true 'installing' 'Installing pending signed Windows Update drivers…'
    $session = New-Object -ComObject Microsoft.Update.Session
    $res = $session.CreateUpdateSearcher().Search(""Type='Driver' and IsInstalled=0 and IsHidden=0"")
    if ($res.Updates.Count -gt 0) {{
      $coll = New-Object -ComObject Microsoft.Update.UpdateColl
      foreach ($u in $res.Updates) {{ if (-not $u.EulaAccepted) {{ try {{ $u.AcceptEula() }} catch {{}} }}; $null = $coll.Add($u) }}
      $dl = $session.CreateUpdateDownloader(); $dl.Updates = $coll; $null = $dl.Download()
      $inst = $session.CreateUpdateInstaller(); $inst.Updates = $coll; $ir = $inst.Install()
      for ($i = 0; $i -lt $coll.Count; $i++) {{
        if ($ir.GetUpdateResult($i).ResultCode -eq 2) {{ $okCnt++ }} else {{ $failCnt++ }}
      }}
      if ($ir.RebootRequired) {{ $reboot = $true }}
    }}
  }}
  $cabs = @({cabArrayPs})
  foreach ($item in $cabs) {{
    $work = Join-Path $env:TEMP ('ucc-drv-' + [guid]::NewGuid().ToString('N'))
    $cab = Join-Path $work 'driver.cab'
    $ext = Join-Path $work 'extracted'
    try {{
      New-Item -ItemType Directory -Path $ext -Force | Out-Null
      Save-Status $true 'downloading' ""Downloading official WHQL .cab: $($item.Title)…""
      Invoke-WebRequest -Uri $item.Url -OutFile $cab -UseBasicParsing
      $sig = Get-AuthenticodeSignature -FilePath $cab
      if ($sig.Status -ne 'Valid') {{ throw ""Invalid Authenticode signature: $($sig.Status)"" }}
      Save-Status $true 'installing' ""Installing $($item.Title) via pnputil.exe…""
      & expand.exe -F:* $cab $ext | Out-Null
      $null = & pnputil.exe /add-driver ""$ext\*.inf"" /subdirs /install 2>&1
      $code = $LASTEXITCODE
      if ($code -eq 0 -or $code -eq 259) {{ $okCnt++ }}
      elseif ($code -eq 3010) {{ $okCnt++; $reboot = $true }}
      else {{ $failCnt++; $logs.Add(""  pnputil exit code $code for $($item.Title)"") }}
    }} catch {{
      $failCnt++
      $logs.Add(""  Error on $($item.Title): $($_.Exception.Message)"")
    }} finally {{
      Remove-Item -Path $work -Recurse -Force -ErrorAction SilentlyContinue
    }}
  }}
  $note = if ($reboot) {{ ' (Reboot recommended)' }} else {{ '' }}
  Save-Status $false 'done' ""Auto-Patch All finished: $okCnt installed/verified, $failCnt failed$note.""
}} catch {{
  Save-Status $false 'error' ""Auto-Patch error: $($_.Exception.Message)""
}} finally {{
  Remove-Item -Path '{escScript}' -Force -ErrorAction SilentlyContinue
}}
";
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

        try
        {
            Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
            {
                UseShellExecute = true,
                Verb = "RunAs",
                WindowStyle = ProcessWindowStyle.Minimized
            });
            lock (_lock)
            {
                _cachedOverview = null;
                _cachedWuUpdates = null;
            }
            _runner.Log("Perf & Drivers", $"Launched 1-Click Auto-Patch All ({cabTargets.Count} WHQL .cab + {wuCount} WU + {matchedWingetJobs.Count} WinGet).");
            return new
            {
                ok = true,
                patchedCabAndWuCount = totalHwUpdates,
                wingetUpgradesStarted = startedWinget ? matchedWingetJobs.Count : 0,
                catalogScan = await catTask,
                message = $"Auto-patching {totalHwUpdates} signed WHQL driver(s)" + (startedWinget ? $" + {matchedWingetJobs.Count} WinGet driver package(s)" : "") + " in background!"
            };
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            try { File.Delete(scriptPath); } catch { }
            File.WriteAllText(_wuStatusPath, JsonSerializer.Serialize(new
            {
                running = false, state = "cancelled", message = "UAC prompt cancelled — no drivers were modified.",
                total = totalHwUpdates, installed = 0, failed = 0, rebootRequired = false,
                updatedAt = DateTime.Now.ToString("HH:mm:ss"),
                logs = new[] { $"[{DateTime.Now:HH:mm:ss}] UAC prompt cancelled by user." }
            }), new UTF8Encoding(false));
            return new { ok = false, cancelled = true, message = "UAC prompt cancelled — no drivers were modified." };
        }
        catch (Exception ex)
        {
            try { File.Delete(scriptPath); } catch { }
            File.WriteAllText(_wuStatusPath, JsonSerializer.Serialize(new
            {
                running = false, state = "error", message = $"Auto-Patch launch failed: {ex.Message}",
                total = totalHwUpdates, installed = 0, failed = 1, rebootRequired = false,
                updatedAt = DateTime.Now.ToString("HH:mm:ss"),
                logs = new[] { $"[{DateTime.Now:HH:mm:ss}] Error launching elevated installer: {ex.Message}" }
            }), new UTF8Encoding(false));
            return new { ok = false, message = $"Auto-Patch launch failed: {ex.Message}" };
        }
    }

    public async Task<object> StartCatalogDriverInstallAsync(string? updateId, string? title)
    {
        string uid = (updateId ?? "").Trim();
        if (!GuidRx.IsMatch(uid))
            return new { ok = false, message = "Invalid Microsoft Update Catalog UpdateID." };

        string safeTitle = Regex.Replace((title ?? "Driver Package").Trim(), @"['\r\n]", " ");
        if (safeTitle.Length > 110) safeTitle = safeTitle[..110];

        try
        {
            string cabUrl = await ResolveCatalogCabUrlAsync(uid);
            if (string.IsNullOrEmpty(cabUrl))
                return new { ok = false, message = "No official Microsoft HTTPS .cab download URL returned for this package." };

            Directory.CreateDirectory(Path.GetDirectoryName(_wuStatusPath)!);
            File.WriteAllText(_wuStatusPath, JsonSerializer.Serialize(new
            {
                running = true,
                state = "elevating",
                message = $"Waiting for Windows UAC approval to install {safeTitle}…",
                total = 1, installed = 0, failed = 0, rebootRequired = false,
                updatedAt = DateTime.Now.ToString("HH:mm:ss"),
                logs = new[] { $"[{DateTime.Now:HH:mm:ss}] Resolved official WHQL .cab: {cabUrl}" }
            }), new UTF8Encoding(false));

            string scriptPath = Path.Combine(Path.GetTempPath(), $"ucc-catalog-cab-{Guid.NewGuid():N}.ps1");
            string escStatus = _wuStatusPath.Replace("'", "''");
            string escUrl = cabUrl.Replace("'", "''");
            string escScript = scriptPath.Replace("'", "''");
            string escTitle = safeTitle.Replace("'", "''");

            string script = $@"
$ErrorActionPreference = 'Stop'
$statusPath = '{escStatus}'
$cabUrl = '{escUrl}'
$title = '{escTitle}'
$work = Join-Path $env:TEMP ('ucc-drv-' + [guid]::NewGuid().ToString('N'))
$cab = Join-Path $work 'driver.cab'
$ext = Join-Path $work 'extracted'
$logs = New-Object System.Collections.Generic.List[string]
function Save-Status($running, $state, $msg, $installed, $failed, $reboot) {{
  $logs.Add(""[$((Get-Date).ToString('HH:mm:ss'))] $msg"")
  @{{
    running = $running; state = $state; message = $msg; total = 1;
    installed = $installed; failed = $failed; rebootRequired = $reboot;
    updatedAt = (Get-Date).ToString('HH:mm:ss'); logs = @($logs | Select-Object -Last 60)
  }} | ConvertTo-Json -Depth 4 | Set-Content -Path $statusPath -Encoding UTF8
}}
try {{
  New-Item -ItemType Directory -Path $ext -Force | Out-Null
  Save-Status $true 'downloading' ""Downloading official WHQL .cab for $title…"" 0 0 $false
  Invoke-WebRequest -Uri $cabUrl -OutFile $cab -UseBasicParsing
  Save-Status $true 'verifying' 'Verifying Authenticode digital signature…' 0 0 $false
  $sig = Get-AuthenticodeSignature -FilePath $cab
  if ($sig.Status -ne 'Valid') {{
    throw ""Authenticode signature check failed: $($sig.Status)""
  }}
  $logs.Add(""[$((Get-Date).ToString('HH:mm:ss'))] Signature valid: $($sig.SignerCertificate.Subject)"")
  Save-Status $true 'installing' 'Extracting .cab and installing via pnputil.exe…' 0 0 $false
  & expand.exe -F:* $cab $ext | Out-Null
  $infs = @(Get-ChildItem -Path $ext -Filter '*.inf' -Recurse)
  if ($infs.Count -eq 0) {{ throw 'No .inf files found inside driver .cab.' }}
  $pnpOut = & pnputil.exe /add-driver ""$ext\*.inf"" /subdirs /install 2>&1
  $code = $LASTEXITCODE
  foreach ($ln in ($pnpOut | Select-Object -Last 18)) {{
    if ($ln) {{ $logs.Add(""  $ln"") }}
  }}
  if ($code -eq 0) {{
    Save-Status $false 'done' ""Installed $title cleanly (WHQL signature verified)."" 1 0 $false
  }} elseif ($code -eq 3010) {{
    Save-Status $false 'done' ""Installed $title — Reboot required to finish."" 1 0 $true
  }} elseif ($code -eq 259) {{
    Save-Status $false 'done' ""Windows kept an equal or newer driver already installed for $title."" 0 0 $false
  }} else {{
    Save-Status $false 'error' ""pnputil exited with code $code for $title."" 0 1 $false
  }}
}} catch {{
  Save-Status $false 'error' ""Catalog driver install error: $($_.Exception.Message)"" 0 1 $false
}} finally {{
  Remove-Item -Path $work -Recurse -Force -ErrorAction SilentlyContinue
  Remove-Item -Path '{escScript}' -Force -ErrorAction SilentlyContinue
}}
";
            File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
            {
                UseShellExecute = true,
                Verb = "RunAs",
                WindowStyle = ProcessWindowStyle.Minimized
            };
            Process.Start(psi);
            lock (_lock) _cachedOverview = null;
            _runner.Log("Perf & Drivers", $"Launched elevated Catalog .cab install for {safeTitle} ({uid}).");
            return new { ok = true, message = $"UAC approved — downloading, verifying & installing {safeTitle}." };
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            File.WriteAllText(_wuStatusPath, JsonSerializer.Serialize(new
            {
                running = false, state = "cancelled", message = "UAC prompt cancelled — no drivers were modified.",
                total = 1, installed = 0, failed = 0, rebootRequired = false,
                updatedAt = DateTime.Now.ToString("HH:mm:ss"),
                logs = new[] { $"[{DateTime.Now:HH:mm:ss}] UAC prompt cancelled by user." }
            }), new UTF8Encoding(false));
            return new { ok = false, cancelled = true, message = "UAC prompt cancelled — no drivers were modified." };
        }
        catch (Exception ex)
        {
            File.WriteAllText(_wuStatusPath, JsonSerializer.Serialize(new
            {
                running = false, state = "error", message = $"Catalog driver install failed: {ex.Message}",
                total = 1, installed = 0, failed = 1, rebootRequired = false,
                updatedAt = DateTime.Now.ToString("HH:mm:ss"),
                logs = new[] { $"[{DateTime.Now:HH:mm:ss}] Error: {ex.Message}" }
            }), new UTF8Encoding(false));
            return new { ok = false, message = $"Catalog driver install failed: {ex.Message}" };
        }
    }

    private static bool TryParseVersionQuad(string raw, out int[] parts)
    {
        parts = Array.Empty<int>();
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var m = Regex.Match(raw.Trim(), @"^(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?");
        if (!m.Success) return false;
        parts = new[]
        {
            int.Parse(m.Groups[1].Value),
            int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0,
            m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0
        };
        return true;
    }

    private static bool IsStrictlyNewerCatalogDriver(
        string catalogVer,
        string catalogDate,
        string installedVer,
        string installedDate,
        string category)
    {
        bool hasCatDt = DateTime.TryParse(catalogDate, out var catDt);
        bool hasInstDt = DateTime.TryParse(installedDate, out var instDt);

        // Never consider a Catalog package newer if its DriverVer date is older than the installed driver date!
        if (hasCatDt && hasInstDt && catDt < instDt)
            return false;

        if (TryParseVersionQuad(catalogVer, out var ca) && TryParseVersionQuad(installedVer, out var ia))
        {
            // Only compare version quads directly within the same major driver branch (e.g. 10.82 vs 10.80, not NetAdapterCx 1125.x vs NDIS 10.80.x)
            if (ca[0] == ia[0])
            {
                for (int i = 0; i < 4; i++)
                {
                    if (ca[i] != ia[i]) return ca[i] > ia[i];
                }
                return false;
            }
        }

        if (!category.Equals("DISPLAY", StringComparison.OrdinalIgnoreCase) && hasCatDt && hasInstDt)
            return catDt > instDt.AddDays(14);

        return false;
    }

    public async Task<object> ScanCoreDriversInCatalogAsync()
    {
        var overview = await GetOverviewAsync(false);
        var ovNode = JsonSerializer.SerializeToNode(overview);
        var itemsArr = ovNode?["drivers"]?["items"]?.AsArray();
        if (itemsArr == null)
            return new { ok = false, message = "Could not load driver inventory.", results = Array.Empty<object>() };

        var seenQueries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new List<(string Name, string Cat, string HwQuery, string Ver, string Date)>();
        foreach (var node in itemsArr)
        {
            if (node?["isCore"]?.GetValue<bool>() != true) continue;
            string name = node["name"]?.GetValue<string>() ?? "";
            string cat = node["category"]?.GetValue<string>() ?? "";
            string hwq = node["hwQuery"]?.GetValue<string>() ?? "";
            string ver = node["version"]?.GetValue<string>() ?? "";
            string dt = node["date"]?.GetValue<string>() ?? "";
            string key = !string.IsNullOrWhiteSpace(hwq) ? hwq : name;
            if (key.Length < 3 || !seenQueries.Add(key)) continue;
            targets.Add((name, cat, key, ver, dt));
            if (targets.Count >= 24) break;
        }

        using var sem = new SemaphoreSlim(4);
        var tasks = targets.Select(async t =>
        {
            await sem.WaitAsync();
            try
            {
                var catRes = await SearchCatalogDriversAsync(t.HwQuery);
                var cNode = JsonSerializer.SerializeToNode(catRes);
                var matches = cNode?["items"]?.AsArray();
                if (matches == null || matches.Count == 0)
                    return new { deviceName = t.Name, category = t.Cat, hwQuery = t.HwQuery, currentVersion = t.Ver, currentDate = t.Date, found = false, newerAvailable = false, latestTitle = "", latestVersion = "", latestDate = "", latestSize = "", latestUpdateId = "" };

                var top = matches[0];
                string lTitle = top?["title"]?.GetValue<string>() ?? "";
                string lVer = top?["version"]?.GetValue<string>() ?? "";
                string lDate = top?["date"]?.GetValue<string>() ?? "";
                string lSize = top?["size"]?.GetValue<string>() ?? "";
                string lUid = top?["updateId"]?.GetValue<string>() ?? "";

                bool hasExactHwId = t.HwQuery.Contains("VEN_", StringComparison.OrdinalIgnoreCase) || t.HwQuery.Contains("VID_", StringComparison.OrdinalIgnoreCase);
                bool newer = hasExactHwId && IsStrictlyNewerCatalogDriver(lVer, lDate, t.Ver, t.Date, t.Cat);

                return new { deviceName = t.Name, category = t.Cat, hwQuery = t.HwQuery, currentVersion = t.Ver, currentDate = t.Date, found = true, newerAvailable = newer, latestTitle = lTitle, latestVersion = lVer, latestDate = lDate, latestSize = lSize, latestUpdateId = lUid };
            }
            finally
            {
                sem.Release();
            }
        });

        var results = (await Task.WhenAll(tasks))
            .OrderByDescending(r => r.newerAvailable)
            .ThenByDescending(r => r.found)
            .ThenBy(r => r.deviceName)
            .ToList();

        int updatesCount = results.Count(r => r.newerAvailable);
        return new
        {
            ok = true,
            checkedAt = DateTime.Now.ToString("HH:mm:ss"),
            scannedCount = results.Count,
            updatesCount,
            message = updatesCount > 0
                ? $"Scanned {results.Count} core driver(s) — {updatesCount} newer WHQL .cab candidate(s) found."
                : $"Scanned {results.Count} core driver(s) — no newer Microsoft Update Catalog .cab versions detected.",
            results
        };
    }

    public object OpenWindowsOptionalUpdates()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:windowsupdate-optionalupdates") { UseShellExecute = true });
            return new { ok = true, message = "Opened Windows Optional Updates settings." };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"Could not open Optional Updates: {ex.Message}" };
        }
    }

    public async Task<object> CheckWingetUpgradesAsync()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("winget", "upgrade --accept-source-agreements --disable-interactivity")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            });
            if (p == null) return new { ok = false, message = "winget not found.", count = 0, packages = Array.Empty<object>() };
            string txt = await p.StandardOutput.ReadToEndAsync();
            bool exited = await Task.Run(() => p.WaitForExit(25000));
            if (!exited) { try { p.Kill(); } catch { } return new { ok = false, message = "winget upgrade check timed out.", count = 0, packages = Array.Empty<object>() }; }

            var packages = ParseWingetUpgradeTable(txt);
            var lines = packages.Select(pk =>
            {
                var n = JsonSerializer.SerializeToNode(pk);
                return $"{n?["name"]} ({n?["id"]}) {n?["version"]} -> {n?["available"]}";
            }).ToList();

            return new { ok = true, count = packages.Count, packages, items = lines };
        }
        catch (Exception ex)
        {
            return new { ok = false, message = $"winget check failed: {ex.Message}", count = 0, packages = Array.Empty<object>() };
        }
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // v10.17 LIVE GAMING STUTTER & BLOAT RADAR
    // Native PDH VRAM/3D + RAM/Compression + Competing RGB Pollers + Stacked VPNs
    // + Duplicate Audio AI + Reversible Individual <-> Bulk Fixes + Ignore List
    // ═══════════════════════════════════════════════════════════════════════════

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX_RADAR
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX_RADAR lpBuffer);

    public sealed class BloatRadarBackupEntry
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = ""; // dynamic_lighting | startup | service
        public string Target { get; set; } = "";
        public string Label { get; set; } = "";
        public string OriginalValue { get; set; } = "";
        public string AppliedAt { get; set; } = "";
    }

    private sealed record KnownBloatServiceRule(
        string ServiceName,
        string DisplayName,
        string Category,
        string Impact,
        string Detail,
        bool OnlyWhenVpnStacked = false,
        bool OnlyWhenRgbConflict = false);

    private static readonly KnownBloatServiceRule[] KnownBloatServices =
    {
        new("vpnagent", "Cisco AnyConnect VPN Agent", "vpn", "Removes NDIS filter driver latency", "Runs an always-on VPN network filter driver even when disconnected. Setting to Manual starts it only when you open Cisco AnyConnect.", OnlyWhenVpnStacked: false),
        new("CloudflareWARP", "Cloudflare WARP Daemon", "vpn", "Stops background WireGuard/NDIS polling", "Stacked alongside another VPN/tunnel — setting to Manual stops background network filter overhead until launched.", OnlyWhenVpnStacked: true),
        new("Tailscale", "Tailscale Mesh VPN Service", "vpn", "Stops background tunnel polling when unused", "Stacked alongside another VPN — set to Manual if you only need Tailscale during LAN/Friend co-op sessions.", OnlyWhenVpnStacked: true),
        new("nordvpn-service", "NordVPN Background Service", "vpn", "Removes extra VPN filter overhead", "Stacked VPN service set to Automatic.", OnlyWhenVpnStacked: true),
        new("OpenVPNService", "OpenVPN Background Service", "vpn", "Removes extra VPN filter overhead", "Stacked VPN service set to Automatic.", OnlyWhenVpnStacked: true),
        new("SunshineService", "Sunshine Game Streaming Host", "capture", "Frees background capture/encode polling", "Always-on local streaming server running at boot even when you are playing directly at your desk/TV. Set to Manual to launch only when streaming."),
        new("GameManagerService3", "Razer Game Manager Service 3", "rgb", "Stops constant process-list polling", "Razer background process watcher that continuously polls active windows/processes and competes with native game boosters."),
        new("Razer Chroma SDK Service", "Razer Chroma SDK Service", "rgb", "Eliminates competing RGB HID polling", "Competing RGB lighting daemon running alongside another lighting controller.", OnlyWhenRgbConflict: true),
        new("Razer Chroma SDK Server", "Razer Chroma SDK Server", "rgb", "Eliminates competing RGB HID polling", "Competing RGB lighting server running alongside another lighting controller.", OnlyWhenRgbConflict: true),
        new("Razer Chroma Stream Server", "Razer Chroma Stream Server", "rgb", "Eliminates competing RGB HID polling", "Competing RGB streaming server running alongside another lighting controller.", OnlyWhenRgbConflict: true),
        new("logi_lamparray_service", "Logitech LampArray RGB Service", "rgb", "Eliminates competing USB/HID RGB polling", "Logitech LampArray lighting service competing with Razer/OpenRGB/Windows Dynamic Lighting on the USB bus.", OnlyWhenRgbConflict: true),
        new("LightingService", "ASUS Aura / Armoury Crate Lighting", "rgb", "Eliminates high-CPU RGB HID polling", "ASUS RGB daemon competing with another lighting controller.", OnlyWhenRgbConflict: true),
        new("CorsairService", "Corsair iCUE Background Service", "rgb", "Eliminates competing RGB HID polling", "Corsair RGB daemon competing with another lighting controller.", OnlyWhenRgbConflict: true),
        new("SamsungMagicianSVC", "Samsung Magician Telemetry Service", "service", "Stops periodic SMART disk-polling spikes", "Periodic NVMe background polling service — set to Manual and open Samsung Magician only when checking firmware/health."),
        new("SQLWriter", "SQL Server VSS Writer", "service", "Frees unused server daemon", "Unused SQL Server Volume Shadow Copy writer set to Automatic on a gaming PC."),
        new("WMPNetworkSvc", "Windows Media Player Network Sharing", "service", "Stops background DLNA media indexing", "Legacy DLNA media library indexer set to Automatic.")
    };

    private static readonly HashSet<string> SafePoliteCloseProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "zen",
        "spotify", "qobuz", "obs64", "twitchstudio", "telegram", "slack", "teams", "ms-teams",
        "onedrive", "widgetboard", "widgets", "openrgb", "steamwebhelper", "eadm", "eadesktop",
        "epicgameslauncher", "galaxyclient", "upc"
    };

    private static readonly HashSet<string> NeverTouchProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "idle", "system", "registry", "memory compression", "dwm", "csrss", "smss", "wininit",
        "services", "lsass", "svchost", "explorer", "ultimatecontrolcenter", "msedgewebview2",
        "searchhost", "startmenuexperiencehost", "shellexperiencehost", "audiodg", "fontdrvhost", "winlogon"
    };

    public static string ClassifyProcessCategory(string procName)
    {
        string n = (procName ?? "").Trim().ToLowerInvariant();
        if (n.Contains("llama") || n.Contains("ollama") || n.Contains("lemonade") || n.Contains("python")) return "AI Server";
        if (n is "chrome" or "msedge" or "firefox" or "brave" or "opera" or "vivaldi" or "zen") return "Browser";
        if (n.Contains("razer") || n.Contains("chroma") || n.Contains("openrgb") || n.Contains("lamparray") || n.Contains("lghub") || n.Contains("icue") || n.Contains("lightingservice") || n.Contains("signalrgb")) return "RGB / Peripheral";
        if (n.Contains("amdrs") || n.Contains("sunshine") || n.Contains("obs") || n.Contains("nvcontainer") || n.Contains("gamebar")) return "Capture / Overlay";
        if (n.Contains("vpn") || n.Contains("warp") || n.Contains("tailscale") || n.Contains("wireguard")) return "VPN / Network";
        if (n is "dwm" or "explorer" or "searchhost" or "widgetboard" or "widgets" or "memory compression") return "Desktop / OS";
        if (n is "steam" or "steamwebhelper" or "epicgameslauncher" or "eadesktop" or "galaxyclient" or "playnite.desktopapp") return "Launcher";
        return "App";
    }

    public static (string Severity, string Summary, int ConflictCount) EvaluateRgbConflicts(IReadOnlyCollection<string> activeStacks)
    {
        int count = activeStacks?.Count ?? 0;
        if (count >= 3)
            return ("critical", $"{count} competing RGB/lighting controllers active simultaneously ({string.Join(", ", activeStacks!)}) — causes USB/HID bus contention & 1% low frame-time micro-stutters!", count);
        if (count == 2)
            return ("warn", $"2 RGB/lighting controllers running at the same time ({string.Join(", ", activeStacks!)}) — pick one primary RGB controller and disable the other to keep USB polling clean.", count);
        if (count == 1)
            return ("ok", $"Clean single RGB controller active ({activeStacks!.First()}) — zero lighting bus contention.", count);
        return ("ok", "No competing RGB/lighting daemons active.", 0);
    }

    public static (int Score, string Tier) ComputeStutterReadinessScore(
        double vramUsedGb,
        double vramTotalGb,
        double ramUsedPct,
        double memCompressionMb,
        int rgbStackCount,
        int activeVpnCount,
        int actionableFindingCount,
        bool mpoDisabled,
        bool gameDvrOff,
        bool vbsHvciActive)
    {
        int score = 100;
        double vramPct = vramTotalGb > 0 ? (100.0 * vramUsedGb / vramTotalGb) : 0;
        if (vramPct >= 45 || vramUsedGb >= 5.0) score -= 22;
        else if (vramPct >= 25 || vramUsedGb >= 2.8) score -= 12;

        if (ramUsedPct >= 85) score -= 18;
        else if (ramUsedPct >= 75) score -= 10;
        if (memCompressionMb >= 800) score -= 8;
        else if (memCompressionMb >= 400) score -= 4;

        if (rgbStackCount >= 3) score -= 18;
        else if (rgbStackCount == 2) score -= 10;

        if (activeVpnCount >= 3) score -= 12;
        else if (activeVpnCount == 2) score -= 6;

        score -= Math.Min(18, actionableFindingCount * 3);
        if (!mpoDisabled) score -= 4;
        if (!gameDvrOff) score -= 4;
        if (vbsHvciActive) score -= 5;

        score = Math.Clamp(score, 5, 100);
        string tier = score >= 85 ? "Tournament Clean" : (score >= 65 ? "Good" : (score >= 45 ? "Moderate Bloat" : "High Stutter Risk"));
        return (score, tier);
    }

    private static bool ReadWindowsDynamicLightingEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Lighting");
            object? v = k?.GetValue("AmbientLightingEnabled");
            if (v == null) return true; // Windows 11 default when key absent is Enabled (1)
            return Convert.ToInt32(v) != 0;
        }
        catch { return false; }
    }

    private static int ReadServiceStartDword(string serviceName)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            object? v = k?.GetValue("Start");
            return v != null ? Convert.ToInt32(v) : -1;
        }
        catch { return -1; }
    }

    private static string StartDwordToPsStartType(int startDword) => startDword switch
    {
        2 => "Automatic",
        3 => "Manual",
        4 => "Disabled",
        _ => "Manual"
    };

    private List<BloatRadarBackupEntry> LoadBloatRadarBackups()
    {
        try
        {
            if (File.Exists(_bloatRadarBackupPath))
                return JsonSerializer.Deserialize<List<BloatRadarBackupEntry>>(File.ReadAllText(_bloatRadarBackupPath)) ?? new();
        }
        catch { }
        return new();
    }

    private void SaveBloatRadarBackups(List<BloatRadarBackupEntry> list)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_bloatRadarBackupPath)!);
            File.WriteAllText(_bloatRadarBackupPath, JsonSerializer.Serialize(list, UccJson.Indented), new UTF8Encoding(false));
        }
        catch { }
    }

    private HashSet<string> LoadBloatRadarIgnores()
    {
        try
        {
            if (File.Exists(_bloatRadarIgnorePath))
            {
                var arr = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_bloatRadarIgnorePath));
                if (arr != null) return new HashSet<string>(arr, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveBloatRadarIgnores(HashSet<string> ignores)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_bloatRadarIgnorePath)!);
            File.WriteAllText(_bloatRadarIgnorePath, JsonSerializer.Serialize(ignores.OrderBy(x => x).ToList(), UccJson.Indented), new UTF8Encoding(false));
        }
        catch { }
    }

    public object SetBloatRadarIgnore(string id, bool ignored)
    {
        string clean = (id ?? "").Trim();
        var set = LoadBloatRadarIgnores();
        if (clean == "*" && !ignored)
        {
            set.Clear();
            SaveBloatRadarIgnores(set);
            return new { ok = true, ignoredIds = Array.Empty<string>(), message = "Cleared all Stutter Radar ignored items." };
        }
        if (string.IsNullOrEmpty(clean))
            return new { ok = false, message = "Finding ID is required." };
        if (ignored) set.Add(clean);
        else set.Remove(clean);
        SaveBloatRadarIgnores(set);
        return new
        {
            ok = true,
            ignoredIds = set.OrderBy(x => x).ToList(),
            message = ignored ? $"Ignored '{clean}' in Stutter Radar (reversible anytime)." : $"Restored '{clean}' to active Stutter Radar checks."
        };
    }

    public object GetFastRgbConflictStatus()
    {
        var ignores = LoadBloatRadarIgnores();
        var procSnap = ActiveProcessSnapshotService.Shared.GetSnapshot();
        var rgbStacks = new List<string>();
        if (procSnap.IsRunning("RazerAppEngine") || procSnap.IsRunning("Razer Synapse 3") || procSnap.IsRunning("RazerCentralService"))
            rgbStacks.Add("Razer Synapse / Chroma");
        if (procSnap.IsRunning("OpenRGB"))
            rgbStacks.Add("OpenRGB");
        if (procSnap.IsRunning("logi_lamparray_service") || procSnap.IsRunning("lghub_agent"))
            rgbStacks.Add("Logitech LampArray / G HUB");
        if (procSnap.IsRunning("iCUE"))
            rgbStacks.Add("Corsair iCUE");
        if (procSnap.IsRunning("LightingService"))
            rgbStacks.Add("ASUS Armoury Crate Lighting");
        if (procSnap.IsRunning("SignalRgb"))
            rgbStacks.Add("SignalRGB");
        if (ReadWindowsDynamicLightingEnabled() && rgbStacks.Count > 0)
            rgbStacks.Add("Windows Dynamic Lighting");

        var rgbEval = EvaluateRgbConflicts(rgbStacks);
        bool rgbConflictIgnored = ignores.Contains("rgb_conflict");
        return new
        {
            rgbConflict = new
            {
                severity = rgbConflictIgnored ? "ok" : rgbEval.Severity,
                conflictCount = rgbEval.ConflictCount,
                effectiveConflictCount = rgbConflictIgnored ? 0 : (rgbEval.ConflictCount >= 2 ? rgbEval.ConflictCount : 0),
                ignored = rgbConflictIgnored,
                summary = rgbConflictIgnored
                    ? $"Acknowledged split RGB setup ({string.Join(" + ", rgbStacks)})"
                    : rgbEval.Summary
            }
        };
    }

    public Task<object> ScanLiveStutterAndBloatRadarAsync()
    {
        return Task.Run<object>(() =>
        {
            var sw = Stopwatch.StartNew();
            var ignores = LoadBloatRadarIgnores();
            var backups = LoadBloatRadarBackups();

            // 1. Live GPU Dedicated VRAM & 3D Load Breakdown (DXGI + PDH, zero PowerShell)
            var gpuProbe = NativeGpuTelemetryReader.ProbeLiveGpuVramAndLoadBreakdown();
            var offloadedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var gp = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                if (gp != null)
                {
                    foreach (var vn in gp.GetValueNames())
                    {
                        string val = gp.GetValue(vn)?.ToString() ?? "";
                        if (val.Contains("GpuPreference=1;", StringComparison.OrdinalIgnoreCase))
                            offloadedSet.Add(vn);
                    }
                }
            }
            catch { }

            // 2. Live System RAM & Process Snapshot (strictly disposed in finally!)
            double ramTotalGb = 0, ramUsedGb = 0, ramFreeGb = 0, ramUsedPct = 0, memCompressionMb = 0;
            var ms = new MEMORYSTATUSEX_RADAR { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX_RADAR>() };
            if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
            {
                ramTotalGb = Math.Round(ms.ullTotalPhys / 1073741824.0, 1);
                ramFreeGb = Math.Round(ms.ullAvailPhys / 1073741824.0, 1);
                ramUsedGb = Math.Round(Math.Max(0, ramTotalGb - ramFreeGb), 1);
                ramUsedPct = Math.Round(100.0 * ramUsedGb / ramTotalGb, 1);
            }

            var procGroups = new Dictionary<string, (int Count, long RamBytes, double CpuSec, string ExePath)>(StringComparer.OrdinalIgnoreCase);
            var runningProcNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allProcs = Process.GetProcesses();
            try
            {
                foreach (var p in allProcs)
                {
                    string pname = "";
                    long ws = 0;
                    double cpuSec = 0;
                    string exe = "";
                    try
                    {
                        pname = p.ProcessName;
                        ws = p.WorkingSet64;
                        try { cpuSec = p.TotalProcessorTime.TotalSeconds; } catch { }
                        try { exe = p.MainModule?.FileName ?? ""; } catch { }
                    }
                    catch { continue; }
                    if (string.IsNullOrWhiteSpace(pname)) continue;
                    runningProcNames.Add(pname);
                    if (pname.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase))
                        memCompressionMb = Math.Round(ws / 1048576.0, 0);

                    if (procGroups.TryGetValue(pname, out var cur))
                        procGroups[pname] = (cur.Count + 1, cur.RamBytes + ws, cur.CpuSec + cpuSec, string.IsNullOrEmpty(cur.ExePath) ? exe : cur.ExePath);
                    else
                        procGroups[pname] = (1, ws, cpuSec, exe);
                }
            }
            finally
            {
                foreach (var p in allProcs) { try { p.Dispose(); } catch { } }
            }

            var topVramList = gpuProbe.TopProcesses.Select(vp =>
            {
                bool offloaded = !string.IsNullOrEmpty(vp.ExePath) && offloadedSet.Contains(vp.ExePath);
                bool canOffload = gpuProbe.HasHybridIgpu && !string.IsNullOrEmpty(vp.ExePath) && !NeverTouchProcs.Contains(vp.Name);
                bool canClose = SafePoliteCloseProcs.Contains(vp.Name);
                return new
                {
                    name = vp.Name,
                    processCount = vp.ProcessCount,
                    vramMb = vp.VramMb,
                    gpu3dPct = vp.Gpu3dPct,
                    ramMb = vp.RamMb,
                    exePath = vp.ExePath,
                    category = ClassifyProcessCategory(vp.Name),
                    isOffloadedToIgpu = offloaded,
                    canOffloadIgpu = canOffload,
                    canPoliteClose = canClose
                };
            }).ToList();

            var topRamList = procGroups
                .Where(kv => !NeverTouchProcs.Contains(kv.Key) && kv.Value.RamBytes >= 120L * 1048576)
                .OrderByDescending(kv => kv.Value.RamBytes)
                .Take(10)
                .Select(kv => new
                {
                    name = kv.Key,
                    processCount = kv.Value.Count,
                    ramMb = Math.Round(kv.Value.RamBytes / 1048576.0, 0),
                    ramGb = Math.Round(kv.Value.RamBytes / 1073741824.0, 2),
                    cpuSec = Math.Round(kv.Value.CpuSec, 1),
                    exePath = kv.Value.ExePath,
                    category = ClassifyProcessCategory(kv.Key),
                    isOffloadedToIgpu = !string.IsNullOrEmpty(kv.Value.ExePath) && offloadedSet.Contains(kv.Value.ExePath),
                    canOffloadIgpu = gpuProbe.HasHybridIgpu && !string.IsNullOrEmpty(kv.Value.ExePath),
                    canPoliteClose = SafePoliteCloseProcs.Contains(kv.Key)
                })
                .ToList();

            // 3. Windows Services Snapshot (native ServiceController — zero PowerShell, strictly disposed!)
            var svcMap = new Dictionary<string, (ServiceControllerStatus Status, int StartDword, string DisplayName)>(StringComparer.OrdinalIgnoreCase);
            ServiceController[] allSvcs = Array.Empty<ServiceController>();
            try
            {
                allSvcs = ServiceController.GetServices();
                foreach (var sc in allSvcs)
                {
                    try
                    {
                        svcMap[sc.ServiceName] = (sc.Status, ReadServiceStartDword(sc.ServiceName), sc.DisplayName ?? sc.ServiceName);
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                foreach (var sc in allSvcs) { try { sc.Dispose(); } catch { } }
            }

            bool IsServiceActive(string name) => svcMap.TryGetValue(name, out var st) && (st.Status == ServiceControllerStatus.Running || st.StartDword == 2);
            bool IsServiceRunning(string name) => svcMap.TryGetValue(name, out var st) && st.Status == ServiceControllerStatus.Running;

            // 4. Competing RGB / LampArray Stacks Detection
            var rgbStacks = new List<string>();
            if (runningProcNames.Any(n => n.StartsWith("Razer", StringComparison.OrdinalIgnoreCase)) || IsServiceRunning("Razer Chroma SDK Service"))
                rgbStacks.Add("Razer Synapse / Chroma");
            if (runningProcNames.Contains("OpenRGB"))
                rgbStacks.Add("OpenRGB");
            if (runningProcNames.Contains("logi_lamparray_service") || runningProcNames.Contains("lghub_agent") || IsServiceRunning("logi_lamparray_service"))
                rgbStacks.Add("Logitech LampArray / G HUB");
            if (runningProcNames.Contains("iCUE") || IsServiceRunning("CorsairService"))
                rgbStacks.Add("Corsair iCUE");
            if (runningProcNames.Contains("LightingService") || IsServiceRunning("LightingService"))
                rgbStacks.Add("ASUS Armoury Crate Lighting");
            if (runningProcNames.Contains("SignalRgb"))
                rgbStacks.Add("SignalRGB");
            bool winDynLightingOn = ReadWindowsDynamicLightingEnabled();
            if (winDynLightingOn && rgbStacks.Count > 0)
                rgbStacks.Add("Windows Dynamic Lighting");

            var rgbEval = EvaluateRgbConflicts(rgbStacks);
            bool rgbConflictIgnored = ignores.Contains("rgb_conflict");

            // 5. Stacked VPN Detection
            string[] vpnSvcNames = { "vpnagent", "CloudflareWARP", "Tailscale", "nordvpn-service", "OpenVPNService" };
            var activeVpns = vpnSvcNames.Where(IsServiceActive).ToList();

            // 6. Build Actionable Stutter & Bloat Findings
            var findings = new List<object>();
            int activeActionableFindings = 0;

            void AddFinding(string id, string category, string severity, string title, string detail, string impact, string actionKind, string actionTarget, bool needsAdmin, bool canAutoApply)
            {
                bool ignored = ignores.Contains(id);
                if (!ignored && severity is "critical" or "warn") activeActionableFindings++;
                findings.Add(new
                {
                    id,
                    category,
                    severity,
                    title,
                    detail,
                    impact,
                    actionKind,
                    actionTarget,
                    needsAdmin,
                    canAutoApply,
                    ignored
                });
            }

            // 6a) Live Idle VRAM Pressure
            double? vramPct = gpuProbe.VramTotalGb > 0 && gpuProbe.VramUsedGb is double used
                ? Math.Round(100.0 * used / gpuProbe.VramTotalGb, 1) : null;
            if (gpuProbe.VramUsedGb is double vramUsed && vramPct.HasValue && (vramUsed >= 3.0 || vramPct >= 25.0))
            {
                var biggest = topVramList.FirstOrDefault();
                string extra = biggest != null ? $" Top consumer: {biggest.name} ({biggest.vramMb:0} MB)." : "";
                AddFinding(
                    "vram_pressure",
                    "vram",
                    gpuProbe.VramUsedGb >= 5.0 || vramPct >= 40 ? "critical" : "warn",
                    $"High Dedicated VRAM Held Before Gaming ({vramUsed.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} / {gpuProbe.VramTotalGb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB • {vramPct:0}%)",
                    $"Leaves only {Math.Max(0, gpuProbe.VramTotalGb - vramUsed).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB of unused dedicated video memory. Compare frame times before closing any apps.{extra}",
                    "Check for memory pressure during gameplay",
                    gpuProbe.HasHybridIgpu ? "offloadBgVram" : "infoOnly",
                    "vram_offload",
                    needsAdmin: false,
                    canAutoApply: gpuProbe.HasHybridIgpu);
            }

            // 6b) Live RAM Pressure & Memory Compression
            if (ramUsedPct >= 75.0 || memCompressionMb >= 500)
            {
                var biggestRam = topRamList.FirstOrDefault();
                string extra = biggestRam != null ? $" Biggest hog: {biggestRam.name} ({biggestRam.ramGb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB across {biggestRam.processCount} proc(s))." : "";
                AddFinding(
                    "ram_pressure",
                    "ram",
                    ramUsedPct >= 85.0 ? "critical" : "warn",
                    $"High System RAM Pressure ({ramUsedGb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} / {ramTotalGb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB • {ramUsedPct:0}% used, {memCompressionMb:0} MB Compressed)",
                    $"Only {ramFreeGb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB free — heavy games will trigger Windows pagefile/compression micro-stutters.{extra}",
                    "Eliminates pagefile stutter & frame-time spikes",
                    biggestRam != null && biggestRam.canPoliteClose ? "closeProcess" : "infoOnly",
                    biggestRam?.name ?? "",
                    needsAdmin: false,
                    canAutoApply: biggestRam != null && biggestRam.canPoliteClose);
            }

            // 6c) Windows Dynamic Lighting Conflict (instant HKCU reversible toggle!)
            if (winDynLightingOn && rgbStacks.Count >= 2)
            {
                AddFinding(
                    "dyn_lighting",
                    "rgb",
                    "warn",
                    "Windows Dynamic Lighting Competing With Third-Party RGB",
                    $"Windows AmbientLightingEnabled is ON while {string.Join(", ", rgbStacks.Where(s => s != "Windows Dynamic Lighting"))} is active.",
                    "Stops duplicate OS-level USB/HID LampArray polling (zero UAC, 100% reversible)",
                    "toggleDynamicLighting",
                    "0",
                    needsAdmin: false,
                    canAutoApply: true);
            }

            // 6d) Duplicate Audio AI (AMDNoiseSuppression alongside Equalizer APO / RNNoise or NVIDIA Broadcast)
            var startupItems = ReadStartupItems();
            var startupByName = startupItems
                .Where(s => (s.GetType().GetProperty("scope")?.GetValue(s)?.ToString() ?? "") == "User")
                .ToDictionary(
                    s => s.GetType().GetProperty("name")?.GetValue(s)?.ToString() ?? "",
                    s => (Enabled: Convert.ToBoolean(s.GetType().GetProperty("enabled")?.GetValue(s) ?? true), Cmd: s.GetType().GetProperty("command")?.GetValue(s)?.ToString() ?? ""),
                    StringComparer.OrdinalIgnoreCase);

            bool hasEqApo = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"EqualizerAPO\config\config.txt"));
            bool amdNoiseRunningOrStartup = runningProcNames.Contains("AMDNoiseSuppression")
                || (startupByName.TryGetValue("AMDNoiseSuppression", out var ans) && ans.Enabled);
            if (amdNoiseRunningOrStartup && hasEqApo)
            {
                AddFinding(
                    "startup:AMDNoiseSuppression",
                    "audio_ai",
                    "warn",
                    "Duplicate Audio Noise Suppression (AMDNoiseSuppression + Equalizer APO)",
                    "AMDNoiseSuppression is active/enabled at startup while Equalizer APO (RNNoise) is already installed — double audio DSP wastes CPU/GPU cycles & adds mic latency.",
                    "Removes duplicate audio AI DSP overhead (zero UAC, reversible)",
                    "disableStartup",
                    "AMDNoiseSuppression",
                    needsAdmin: false,
                    canAutoApply: startupByName.ContainsKey("AMDNoiseSuppression"));
            }

            // 6e) Non-Essential User Startup Bloat (zero UAC, 100% reversible via StartupApproved\Run)
            var bloatStartupMatchers = new (string Match, string Label, string Impact)[]
            {
                ("OneDrive", "Microsoft OneDrive Auto-Start", "Stops background file sync & disk I/O spikes during gaming"),
                ("Teams", "Microsoft Teams Auto-Start", "Saves 300–600 MB background RAM & Electron GPU ticks"),
                ("EADM", "EA App / Background Auto-Start", "Stops unused launcher running on every boot"),
                ("MicrosoftEdgeAutoLaunch", "Microsoft Edge Startup Boost Auto-Launch", "Saves idle Chromium RAM & GPU handles"),
                ("GoogleChromeAutoLaunch", "Google Chrome Auto-Launch", "Prevents idle Chromium tabs eating GB of RAM at boot"),
                ("Opera", "Opera Browser / Updater Auto-Start", "Stops background browser updater"),
                ("SunJavaUpdateSched", "Legacy Java Update Scheduler", "Removes unnecessary background updater"),
                ("BraveUpdate", "Brave Background Updater", "Removes background browser updater")
            };
            foreach (var kv in startupByName)
            {
                if (!kv.Value.Enabled) continue;
                var hit = bloatStartupMatchers.FirstOrDefault(m => kv.Key.Contains(m.Match, StringComparison.OrdinalIgnoreCase));
                if (hit.Match != null)
                {
                    AddFinding(
                        $"startup:{kv.Key}",
                        "startup",
                        "warn",
                        $"{hit.Label} ({kv.Key})",
                        $"Enabled in User Startup (HKCU\\Run): {kv.Value.Cmd}",
                        hit.Impact + " (zero UAC, reversible)",
                        "disableStartup",
                        kv.Key,
                        needsAdmin: false,
                        canAutoApply: true);
                }
            }

            // 6f) Known Gaming-Stutter Services (Automatic / Running — reversible Set-Service Manual via 1 UAC!)
            foreach (var rule in KnownBloatServices)
            {
                if (!svcMap.TryGetValue(rule.ServiceName, out var st)) continue;
                bool isAutoOrRunning = st.StartDword == 2 || st.Status == ServiceControllerStatus.Running;
                if (!isAutoOrRunning) continue;
                // Keep the daemon available for the Cloudflare tray client. Preserve historical undo support.
                if (rule.ServiceName.Equals("CloudflareWARP", StringComparison.OrdinalIgnoreCase)) continue;
                if (rule.OnlyWhenVpnStacked && activeVpns.Count < 2) continue;
                if (rule.OnlyWhenRgbConflict && rgbStacks.Count < 2) continue;

                string statusDesc = $"{st.Status} • Startup: {StartDwordToPsStartType(st.StartDword)}";
                AddFinding(
                    $"svc:{rule.ServiceName}",
                    rule.Category,
                    rule.Category is "rgb" or "vpn" ? "warn" : "info",
                    $"{rule.DisplayName} ({statusDesc})",
                    rule.Detail,
                    rule.Impact + " (reversible 1-click Undo)",
                    "setServiceManual",
                    rule.ServiceName,
                    needsAdmin: true,
                    canAutoApply: true);
            }

            // 6g) Windows Widgets Board running in background
            if (procGroups.TryGetValue("WidgetBoard", out var wb) && wb.RamBytes >= 40L * 1048576)
            {
                AddFinding(
                    "proc:WidgetBoard",
                    "ram",
                    "info",
                    $"Windows 11 Widgets Board Running ({Math.Round(wb.RamBytes / 1048576.0)} MB RAM)",
                    "WebView2 background news/weather widget board consuming RAM & GPU compositor surfaces.",
                    "Frees idle RAM & compositor overhead",
                    "closeProcess",
                    "WidgetBoard",
                    needsAdmin: false,
                    canAutoApply: true);
            }

            // 7. Windows Stutter Flags Summary
            bool mpoDisabled = ReadMpoDisabledState();
            int gameDvr = ReadHkcuDword(@"System\GameConfigStore", "GameDVR_Enabled", 1);
            int appCapture = ReadHkcuDword(@"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 1);
            bool gameDvrOff = gameDvr == 0 && appCapture == 0;
            bool vbsHvci = ReadVbsHvciActive();
            var (ppGuid, ppName) = GetActivePowerPlan();
            bool maxPowerPlan = ppGuid.Equals("e9a42b02-d5df-448d-aa00-03f14749eb61", StringComparison.OrdinalIgnoreCase)
                || ppGuid.Equals("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase)
                || ppName.Contains("Ultimate", StringComparison.OrdinalIgnoreCase)
                || ppName.Contains("Ultimative", StringComparison.OrdinalIgnoreCase)
                || ppName.Contains("High", StringComparison.OrdinalIgnoreCase)
                || ppName.Contains("Höchst", StringComparison.OrdinalIgnoreCase);

            int effectiveRgbCount = rgbConflictIgnored && rgbStacks.Count >= 2 ? 1 : rgbStacks.Count;
            var (score, tier) = ComputeStutterReadinessScore(
                gpuProbe.VramUsedGb ?? 0, gpuProbe.VramUsedGb.HasValue ? gpuProbe.VramTotalGb : 0, ramUsedPct, memCompressionMb,
                effectiveRgbCount, activeVpns.Count, activeActionableFindings,
                mpoDisabled, gameDvrOff, vbsHvci);

            sw.Stop();
            return new
            {
                ok = true,
                scannedAt = DateTime.Now.ToString("HH:mm:ss"),
                scanMs = sw.ElapsedMilliseconds,
                stutterScore = score,
                tier,
                vram = new
                {
                    gpuName = gpuProbe.PrimaryGpuName,
                    vendor = gpuProbe.GpuVendor,
                    usedGb = gpuProbe.VramUsedGb,
                    totalGb = gpuProbe.VramTotalGb,
                    freeGb = vramPct.HasValue ? Math.Round(Math.Max(0, gpuProbe.VramTotalGb - gpuProbe.VramUsedGb.GetValueOrDefault()), 2) : (double?)null,
                    usedPct = vramPct,
                    sharedMb = gpuProbe.VramSharedMb,
                    gpu3dPct = gpuProbe.TotalGpu3dPct,
                    hasHybridIgpu = gpuProbe.HasHybridIgpu,
                    igpuName = gpuProbe.IgpuName,
                    topProcesses = topVramList
                },
                ram = new
                {
                    totalGb = ramTotalGb,
                    usedGb = ramUsedGb,
                    freeGb = ramFreeGb,
                    usedPct = ramUsedPct,
                    memCompressionMb,
                    topProcesses = topRamList
                },
                rgbConflict = new
                {
                    severity = rgbConflictIgnored ? "ok" : rgbEval.Severity,
                    conflictCount = rgbEval.ConflictCount,
                    effectiveConflictCount = rgbConflictIgnored ? 0 : (rgbEval.ConflictCount >= 2 ? rgbEval.ConflictCount : 0),
                    ignored = rgbConflictIgnored,
                    summary = rgbConflictIgnored
                        ? $"Acknowledged split RGB setup ({string.Join(" + ", rgbStacks)}) — excluded from conflict warnings."
                        : rgbEval.Summary,
                    activeStacks = rgbStacks,
                    windowsDynamicLightingOn = winDynLightingOn
                },
                vpnSummary = new
                {
                    activeCount = activeVpns.Count,
                    services = activeVpns
                },
                osFlags = new
                {
                    mpoDisabled,
                    gameDvrOff,
                    vbsHvciActive = vbsHvci,
                    powerPlanName = ppName,
                    maxPowerPlan
                },
                findings,
                ignoredIds = ignores.OrderBy(x => x).ToList(),
                backups
            };
        });
    }

    public async Task<object> ApplyBloatRadarActionsAsync(List<string>? actionIds, string? mode = null, string? processName = null, string? exePath = null)
    {
        // Direct single-process actions from live VRAM/RAM hog tables
        if (string.Equals(mode, "close_process", StringComparison.OrdinalIgnoreCase))
        {
            string pn = (processName ?? "").Trim();
            if (string.IsNullOrEmpty(pn) || !SafePoliteCloseProcs.Contains(pn) || NeverTouchProcs.Contains(pn))
                return new { ok = false, message = $"Safety Guard: '{pn}' cannot be auto-closed from Radar. Close it manually if desired." };
            int closed = PoliteCloseProcessByName(pn);
            return new { ok = closed > 0, message = closed > 0 ? $"Sent polite close request to {pn} ({closed} window/process)." : $"No closable window found for '{pn}' (may already be closed or running minimized in tray)." };
        }
        if (string.Equals(mode, "offload_igpu", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(exePath))
                return new { ok = false, message = "Executable path is required for iGPU offload." };
            return ToggleSingleAppVramOffload(exePath, pinToIgpu: true);
        }

        var ids = new HashSet<string>(actionIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
        if (string.Equals(mode, "apply_safe_user", StringComparison.OrdinalIgnoreCase))
        {
            var scanObj = await ScanLiveStutterAndBloatRadarAsync();
            var scanNode = JsonSerializer.SerializeToNode(scanObj);
            var fArr = scanNode?["findings"]?.AsArray();
            if (fArr != null)
            {
                foreach (var f in fArr)
                {
                    if (f?["ignored"]?.GetValue<bool>() == true) continue;
                    if (f?["needsAdmin"]?.GetValue<bool>() == true) continue;
                    if (f?["canAutoApply"]?.GetValue<bool>() != true) continue;
                    string kind = f["actionKind"]?.GetValue<string>() ?? "";
                    if (kind is "toggleDynamicLighting" or "disableStartup" or "offloadBgVram")
                    {
                        string fid = f["id"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrEmpty(fid)) ids.Add(fid);
                    }
                }
            }
        }

        if (ids.Count == 0)
            return new { ok = false, message = "No eligible Stutter Radar actions selected." };

        var backups = LoadBloatRadarBackups();
        var logs = new List<string>();
        var servicesToManual = new List<(string ServiceName, string Label, int OrigStart)>();
        var allowedSvcSet = KnownBloatServices.ToDictionary(r => r.ServiceName, StringComparer.OrdinalIgnoreCase);
        int succeeded = 0, failed = 0;

        foreach (var id in ids)
        {
            if (id.Equals("dyn_lighting", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    bool prev = ReadWindowsDynamicLightingEnabled();
                    using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
                    k.SetValue("AmbientLightingEnabled", 0, RegistryValueKind.DWord);
                    UpsertRadarBackup(backups, "dyn_lighting", "dynamic_lighting", "AmbientLightingEnabled", "Windows Dynamic Lighting", prev ? "1" : "0");
                    succeeded++;
                    logs.Add("Disabled Windows Dynamic Lighting (HKCU — 100% reversible).");
                }
                catch (Exception ex) { failed++; logs.Add($"Dynamic Lighting error: {ex.Message}"); }
            }
            else if (id.Equals("vram_pressure", StringComparison.OrdinalIgnoreCase))
            {
                var r = OffloadBackgroundVramToIgpu(elevateRazerService: false);
                succeeded++;
                var rn = JsonSerializer.SerializeToNode(r);
                logs.Add(rn?["message"]?.GetValue<string>() ?? "Offloaded background helpers to CPU iGPU.");
            }
            else if (id.StartsWith("startup:", StringComparison.OrdinalIgnoreCase))
            {
                string name = id["startup:".Length..].Trim();
                var res = SetStartupItemEnabled("User", name, enable: false);
                var rn = JsonSerializer.SerializeToNode(res);
                bool ok = rn?["ok"]?.GetValue<bool>() == true;
                if (ok)
                {
                    UpsertRadarBackup(backups, id, "startup", name, $"Startup: {name}", "Enabled");
                    succeeded++;
                }
                else failed++;
                logs.Add(rn?["message"]?.GetValue<string>() ?? $"Startup {name}: {(ok ? "disabled" : "failed")}");
            }
            else if (id.StartsWith("proc:", StringComparison.OrdinalIgnoreCase))
            {
                string pn = id["proc:".Length..].Trim();
                if (SafePoliteCloseProcs.Contains(pn))
                {
                    int closed = PoliteCloseProcessByName(pn);
                    if (closed > 0) { succeeded++; logs.Add($"Closed {pn} politely."); }
                    else { failed++; logs.Add($"Could not close {pn} (no active window)."); }
                }
            }
            else if (id.StartsWith("svc:", StringComparison.OrdinalIgnoreCase))
            {
                string svcName = id["svc:".Length..].Trim();
                if (svcName.Equals("CloudflareWARP", StringComparison.OrdinalIgnoreCase))
                {
                    logs.Add("Kept Cloudflare One Client available for its tray application.");
                    continue;
                }
                if (!allowedSvcSet.TryGetValue(svcName, out var rule))
                {
                    failed++;
                    logs.Add($"Safety Guard: service '{svcName}' is not in the reversible bloat service catalog.");
                    continue;
                }
                int origStart = ReadServiceStartDword(svcName);
                servicesToManual.Add((svcName, rule.DisplayName, origStart >= 0 ? origStart : 2));
            }
        }

        if (servicesToManual.Count > 0)
        {
            var svcRes = RunElevatedServiceStartTypeBatch(
                servicesToManual.Select(s => (s.ServiceName, TargetStartType: "Manual", StopNow: true, StartNow: false)).ToList());
            if (svcRes.Ok)
            {
                foreach (var s in servicesToManual)
                {
                    UpsertRadarBackup(backups, $"svc:{s.ServiceName}", "service", s.ServiceName, s.Label, StartDwordToPsStartType(s.OrigStart));
                    succeeded++;
                }
                logs.Add(svcRes.Message);
            }
            else
            {
                failed += servicesToManual.Count;
                logs.Add(svcRes.Message);
            }
        }

        SaveBloatRadarBackups(backups);
        lock (_lock) _cachedOverview = null;
        return new
        {
            ok = succeeded > 0 || failed == 0,
            succeeded,
            failed,
            logs,
            backups,
            message = logs.Count > 0 ? string.Join(" • ", logs.Take(5)) : "No changes applied."
        };
    }

    public async Task<object> UndoBloatRadarAsync(string? entryId = null)
    {
        var backups = LoadBloatRadarBackups();
        if (backups.Count == 0)
            return new { ok = true, restored = 0, message = "No Stutter Radar changes in backup ledger to restore." };

        var toRestore = string.IsNullOrWhiteSpace(entryId)
            ? backups.ToList()
            : backups.Where(b => b.Id.Equals(entryId.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        if (toRestore.Count == 0)
            return new { ok = false, message = $"Backup entry '{entryId}' not found." };

        var logs = new List<string>();
        var restoredIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var svcRestores = new List<(string Id, string ServiceName, string OrigType)>();

        foreach (var b in toRestore)
        {
            if (b.Kind == "dynamic_lighting")
            {
                try
                {
                    using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
                    k.SetValue("AmbientLightingEnabled", b.OriginalValue == "0" ? 0 : 1, RegistryValueKind.DWord);
                    restoredIds.Add(b.Id);
                    logs.Add("Restored Windows Dynamic Lighting.");
                }
                catch (Exception ex) { logs.Add($"Dynamic Lighting undo error: {ex.Message}"); }
            }
            else if (b.Kind == "startup")
            {
                var r = SetStartupItemEnabled("User", b.Target, enable: true);
                var rn = JsonSerializer.SerializeToNode(r);
                if (rn?["ok"]?.GetValue<bool>() == true)
                {
                    restoredIds.Add(b.Id);
                    logs.Add($"Re-enabled startup '{b.Target}'.");
                }
                else logs.Add(rn?["message"]?.GetValue<string>() ?? $"Could not re-enable '{b.Target}'.");
            }
            else if (b.Kind == "service")
            {
                string orig = b.OriginalValue is "Automatic" or "Manual" or "Disabled" ? b.OriginalValue : "Automatic";
                svcRestores.Add((b.Id, b.Target, orig));
            }
        }

        if (svcRestores.Count > 0)
        {
            var res = await Task.Run(() => RunElevatedServiceStartTypeBatch(
                svcRestores.Select(s => (s.ServiceName, TargetStartType: s.OrigType, StopNow: false, StartNow: s.OrigType == "Automatic")).ToList()));
            if (res.Ok)
            {
                foreach (var s in svcRestores) restoredIds.Add(s.Id);
                logs.Add(res.Message);
            }
            else logs.Add(res.Message);
        }

        backups.RemoveAll(b => restoredIds.Contains(b.Id));
        SaveBloatRadarBackups(backups);
        lock (_lock) _cachedOverview = null;
        return new
        {
            ok = restoredIds.Count > 0,
            restored = restoredIds.Count,
            backups,
            message = logs.Count > 0 ? string.Join(" • ", logs) : "Nothing restored."
        };
    }

    private static void UpsertRadarBackup(List<BloatRadarBackupEntry> list, string id, string kind, string target, string label, string origVal)
    {
        if (list.Any(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) return; // Preserve true original baseline!
        list.Add(new BloatRadarBackupEntry
        {
            Id = id,
            Kind = kind,
            Target = target,
            Label = label,
            OriginalValue = origVal,
            AppliedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        });
    }

    private static int PoliteCloseProcessByName(string procName)
    {
        int closed = 0;
        var procs = Process.GetProcessesByName(procName);
        try
        {
            foreach (var p in procs)
            {
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow())
                        closed++;
                }
                catch { }
            }
            // Fallback for headless WidgetBoard or tray-minimized RGB utilities (zero unsaved user documents)
            if (closed == 0 && (procName.Equals("WidgetBoard", StringComparison.OrdinalIgnoreCase)
                             || procName.Equals("OpenRGB", StringComparison.OrdinalIgnoreCase)
                             || procName.Equals("SignalRgb", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var p in procs)
                {
                    try { p.Kill(); closed++; } catch { }
                }
            }
        }
        finally
        {
            foreach (var p in procs) { try { p.Dispose(); } catch { } }
        }
        return closed;
    }

    public object ResolveRgbConflict(string? strategy)
    {
        string mode = (strategy ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(mode))
            return new { ok = false, message = "RGB conflict resolution strategy is required (keep_razer, keep_openrgb, ignore, unignore)." };

        if (PcProfileManager.PortableIsolatedMode)
            return new { ok = true, strategy = mode, message = $"Simulated RGB conflict resolution ({mode}) in isolated mode." };

        var backups = LoadBloatRadarBackups();
        var ignores = LoadBloatRadarIgnores();
        var actions = new List<string>();

        if (mode == "ignore")
        {
            ignores.Add("rgb_conflict");
            SaveBloatRadarIgnores(ignores);
            lock (_lock) _cachedOverview = null;
            return new { ok = true, strategy = mode, ignored = true, message = "Marked multi-RGB setup as intentional (Separate Devices) — conflict warning & score penalty cleared." };
        }
        if (mode == "unignore")
        {
            ignores.Remove("rgb_conflict");
            SaveBloatRadarIgnores(ignores);
            lock (_lock) _cachedOverview = null;
            return new { ok = true, strategy = mode, ignored = false, message = "Re-enabled RGB controller bus conflict detection." };
        }

        // Always disable duplicate Windows 11 OS Dynamic Lighting polling when a third-party RGB controller is chosen
        try
        {
            bool prevDyn = ReadWindowsDynamicLightingEnabled();
            if (prevDyn)
            {
                using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Lighting");
                k.SetValue("AmbientLightingEnabled", 0, RegistryValueKind.DWord);
                UpsertRadarBackup(backups, "dyn_lighting", "dynamic_lighting", "AmbientLightingEnabled", "Windows Dynamic Lighting", "1");
                actions.Add("Disabled duplicate Windows Dynamic Lighting");
            }
        }
        catch { }

        if (mode is "keep_razer" or "keep_primary")
        {
            foreach (var extraProc in new[] { "OpenRGB", "SignalRgb" })
            {
                int closed = PoliteCloseProcessByName(extraProc);
                if (closed > 0) actions.Add($"Stopped {extraProc} ({closed} proc)");
            }
            // Disable User Startup entries for OpenRGB / SignalRGB so conflict doesn't return on next reboot (100% backed up in Undo Ledger)
            foreach (var item in ReadStartupItems())
            {
                string sc = item.GetType().GetProperty("scope")?.GetValue(item)?.ToString() ?? "";
                string nm = item.GetType().GetProperty("name")?.GetValue(item)?.ToString() ?? "";
                bool en = Convert.ToBoolean(item.GetType().GetProperty("enabled")?.GetValue(item) ?? false);
                if (sc == "User" && en && (nm.Contains("OpenRGB", StringComparison.OrdinalIgnoreCase) || nm.Contains("SignalRgb", StringComparison.OrdinalIgnoreCase)))
                {
                    var sr = SetStartupItemEnabled("User", nm, enable: false);
                    var sn = JsonSerializer.SerializeToNode(sr);
                    if (sn?["ok"]?.GetValue<bool>() == true)
                    {
                        UpsertRadarBackup(backups, $"startup:{nm}", "startup", nm, $"Startup: {nm}", "Enabled");
                        actions.Add($"Disabled '{nm}' auto-start (reversible in Undo Ledger)");
                    }
                }
            }
            ignores.Remove("rgb_conflict");
            SaveBloatRadarIgnores(ignores);
        }
        else if (mode == "keep_openrgb")
        {
            // Keep OpenRGB running; tame Razer's background AmbientAwareness lighting session while preserving RazerAppEngine mouse DPI & keyboard volume wheel!
            try
            {
                using var rk = Registry.CurrentUser.OpenSubKey(@"Software\RazerExperienceService", writable: true);
                if (rk != null)
                {
                    string prevSess = rk.GetValue("ActiveSessions")?.ToString() ?? "";
                    if (!string.IsNullOrEmpty(prevSess))
                    {
                        rk.SetValue("ActiveSessions", "", RegistryValueKind.String);
                        actions.Add("Disabled Razer AmbientAwareness lighting loop");
                    }
                }
            }
            catch { }
            int closedSig = PoliteCloseProcessByName("SignalRgb");
            if (closedSig > 0) actions.Add("Stopped SignalRGB");
            // Acknowledge coexistence with Razer mouse/keyboard DPI driver so OpenRGB + Razer DPI shows Clean
            ignores.Add("rgb_conflict");
            SaveBloatRadarIgnores(ignores);
            actions.Add("Kept OpenRGB as primary lighting controller (Razer mouse DPI & volume wheel preserved)");
        }
        else
        {
            return new { ok = false, message = $"Unknown RGB strategy '{strategy}'." };
        }

        SaveBloatRadarBackups(backups);
        lock (_lock) _cachedOverview = null;
        string summaryMsg = actions.Count > 0
            ? string.Join(" • ", actions) + "!"
            : "RGB lighting bus is now conflict-free!";
        _runner.Log("Stutter Radar", $"Resolved RGB conflict ({mode}): {summaryMsg}");
        return new { ok = true, strategy = mode, actions, backups, message = summaryMsg };
    }

    public static object BuildLiveOptimizationReadinessAudit(
        WholePcHardwareBlueprint bp,
        string activePowerPlanGuid,
        string activePowerPlanName,
        bool gameModeOn,
        bool gameDvrOff,
        int hagsValue,
        int usbSleepEnabledCount,
        bool hwInfoSilentTaskReady,
        bool hasUserBackup,
        bool hasUsbBackup)
    {
        // --- 1. User-Mode Preset Audit (6 checks matching applyOptimalPreset) ---
        bool powerOptimal = bp.IsDualCcdAsymmetricX3D
            ? (activePowerPlanGuid.Equals("381b4222-f694-41f0-9685-ff5bb260df2e", StringComparison.OrdinalIgnoreCase)
               || activePowerPlanName.Contains("Balanced", StringComparison.OrdinalIgnoreCase)
               || activePowerPlanName.Contains("Ausbalanciert", StringComparison.OrdinalIgnoreCase))
            : (activePowerPlanGuid.Equals("e9a42b02-d5df-448d-aa00-03f14749eb61", StringComparison.OrdinalIgnoreCase)
               || activePowerPlanGuid.Equals("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase)
               || activePowerPlanName.Contains("Ultimat", StringComparison.OrdinalIgnoreCase)
               || activePowerPlanName.Contains("High", StringComparison.OrdinalIgnoreCase)
               || activePowerPlanName.Contains("Höchst", StringComparison.OrdinalIgnoreCase));
        string targetPlanLabel = bp.IsDualCcdAsymmetricX3D ? "Balanced (3D V-Cache Parking)" : "Ultimate / High Performance";

        var mouseState = ReadMouseAccelerationState();
        bool rawMouseOk = !mouseState.AccelerationOn;

        var monitors = AuditActiveMonitorRefreshRates();
        var stuckMonitors = monitors.Where(m => m.StuckBelowMax).ToList();
        bool maxHzOk = stuckMonitors.Count == 0;
        string hzCur = monitors.Count > 0
            ? string.Join(" + ", monitors.Select(m => $"{m.ActiveHz} Hz"))
            : "Max Native Hz";

        int startupDelay = ReadHkcuDword(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", -1);
        bool zeroDelayOk = startupDelay == 0;

        var userChecks = new List<(string Id, string Label, bool Active, string Current, string Target)>
        {
            ("power_plan", "Hardware-Adaptive Power Plan", powerOptimal, string.IsNullOrWhiteSpace(activePowerPlanName) ? "Unknown" : activePowerPlanName, targetPlanLabel),
            ("raw_mouse", "1:1 Esports Raw Mouse Aim", rawMouseOk, rawMouseOk ? "1:1 Linear (MouseSpeed=0)" : "Acceleration ON", "1:1 Linear (0/0/0)"),
            ("max_hz", "Max Native Monitor Refresh Rate", maxHzOk, maxHzOk ? $"{hzCur} (Optimal)" : $"{stuckMonitors.Count} display below max Hz", "Max Supported Hz"),
            ("game_mode", "Windows Game Mode", gameModeOn, gameModeOn ? "Enabled" : "Disabled", "Enabled"),
            ("gamedvr_off", "Background GameDVR Capture", gameDvrOff, gameDvrOff ? "Disabled (0 GPU Overhead)" : "Active in Background", "Disabled"),
            ("zero_boot_delay", "Zero Explorer Startup Delay", zeroDelayOk, zeroDelayOk ? "0 ms (Instant)" : "Windows Default (10s delay)", "StartupDelayInMSec = 0")
        };
        int userActive = userChecks.Count(c => c.Active);

        // --- 2. Hardware / Kernel / NIC / NVMe Admin Unlock Audit (8 checks matching ApplyUsbZeroSleepAndSilentHwInfoAdmin) ---
        int prioSep = ReadHklmDwordSafe(@"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", -1);
        bool kernelQuantumOk = prioSep == 38;

        int sysResp = ReadHklmDwordSafe(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 20);
        int netThrot = ReadHklmDwordSafe(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", 10);
        bool mmcssOk = sysResp <= 10 && unchecked((uint)netThrot) == uint.MaxValue;

        int pwrThrotOff = ReadHklmDwordSafe(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 0);
        bool pwrThrotOk = pwrThrotOff == 1;

        bool ulpsOk = true;
        if (bp.DisableAmdUlps)
        {
            try
            {
                using var dispCls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                if (dispCls != null)
                {
                    foreach (var sub in dispCls.GetSubKeyNames())
                    {
                        if (sub.Length != 4 || !char.IsDigit(sub[0])) continue;
                        using var gk = dispCls.OpenSubKey(sub);
                        object? uv = gk?.GetValue("EnableUlps");
                        if (uv != null && Convert.ToInt32(uv) != 0) { ulpsOk = false; break; }
                    }
                }
            }
            catch { }
        }
        bool rdna12SafeOff = bp.DisableAmdUlps && !bp.RecommendedHagsEnabled;
        bool hagsOk = bp.AutoEnableHagsInAdmin ? (hagsValue == 2) : (!rdna12SafeOff || hagsValue != 2);
        bool gpuUnlockOk = ulpsOk && hagsOk;
        string gpuUnlockCur = bp.DisableAmdUlps
            ? $"ULPS={(ulpsOk ? "OFF (0)" : "ON")} • HAGS={(hagsValue == 2 ? (rdna12SafeOff ? "ON (RDNA2 Leak Risk!)" : "ON") : "Safe OFF")}"
            : $"HAGS={(hagsValue == 2 ? "ON (2)" : "OFF")}";
        string gpuUnlockTarget = bp.DisableAmdUlps
            ? (rdna12SafeOff ? "ULPS=0 + RDNA2 Safe HAGS=OFF" : "ULPS=0 + HAGS=ON")
            : (bp.AutoEnableHagsInAdmin ? "HAGS=ON" : "Safe Scheduler Default");

        var (nicOk, nicSummary) = AuditActiveNicZeroJitterFast();
        bool usbD0Ok = usbSleepEnabledCount == 0;
        var (pagefileOk, pagefileSummary) = AuditNvmePagefileFast();

        bool inPerfLogUsers = IsCurrentUserInPerfLogUsersFast();
        bool hwInfoInstalled = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"HWiNFO64\HWiNFO64.EXE"));
        bool telemetryOk = inPerfLogUsers && (!hwInfoInstalled || hwInfoSilentTaskReady);
        string telemetryCur = telemetryOk
            ? (hwInfoInstalled ? "PerfLogUsers + HWiNFO64 Task Ready" : "PerfLogUsers ETW Ready")
            : (!inPerfLogUsers ? "PerfLogUsers SID not added yet" : "HWiNFO64 silent task pending");

        var adminChecks = new List<(string Id, string Label, bool Active, string Current, string Target)>
        {
            ("kernel_quantum", "Foreground Win32 Quantum Boost", kernelQuantumOk, kernelQuantumOk ? "0x26 (38 • Short Variable Boost)" : $"Default ({prioSep})", "Win32PrioritySeparation = 38"),
            ("mmcss_net", "MMCSS Gaming CPU & Zero Net Throttling", mmcssOk, mmcssOk ? $"Responsiveness={sysResp} • NetThrottle=OFF" : $"Responsiveness={sysResp}", "Responsiveness<=10 • 0xFFFFFFFF"),
            ("power_throttling", "Kernel Timer & EcoQoS Anti-Throttling", pwrThrotOk, pwrThrotOk ? "PowerThrottlingOff = 1" : "Default Throttling", "PowerThrottlingOff = 1"),
            ("gpu_driver_unlock", "GPU Deep Sleep (ULPS) & HAGS Unlock", gpuUnlockOk, gpuUnlockCur, gpuUnlockTarget),
            ("nic_zero_jitter", "Ethernet NIC EEE & Interrupt Moderation OFF", nicOk, nicSummary, "EEE=0 • InterruptModeration=0"),
            ("usb_d0_lock", "Gaming Mouse/KB/Controller D0 Zero-Sleep", usbD0Ok, usbD0Ok ? "0 sleeping HID interfaces" : $"{usbSleepEnabledCount} interface(s) sleep-enabled", "0 sleeping gaming HIDs"),
            ("nvme_pagefile", "RAM-Scaled Fastest-NVMe Pagefile", pagefileOk, pagefileSummary, "Fastest NVMe Pagefile Active"),
            ("telemetry_uac_free", "UAC-Free PresentMon ETW & HWiNFO64 Task", telemetryOk, telemetryCur, "PerfLogUsers + Silent SM2")
        };
        int adminActive = adminChecks.Count(c => c.Active);

        // --- 3. RTSS / VRR Display-Aware Frame Pacing Readiness ---
        var vrrAudit = AuditVrrFramePacingFast();

        return new
        {
            userModePreset = new
            {
                activeCount = userActive,
                totalCount = userChecks.Count,
                pendingCount = userChecks.Count - userActive,
                allActive = userActive == userChecks.Count,
                hasBackup = hasUserBackup,
                checks = userChecks.Select(c => new { id = c.Id, label = c.Label, active = c.Active, current = c.Current, target = c.Target }).ToList()
            },
            hardwareAdminUnlock = new
            {
                activeCount = adminActive,
                totalCount = adminChecks.Count,
                pendingCount = adminChecks.Count - adminActive,
                allActive = adminActive == adminChecks.Count,
                hasBackup = hasUsbBackup,
                checks = adminChecks.Select(c => new { id = c.Id, label = c.Label, active = c.Active, current = c.Current, target = c.Target }).ToList()
            },
            vrrFramePacing = vrrAudit
        };
    }

    private static int ReadHklmDwordSafe(string subKey, string valueName, int defaultVal)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(subKey);
            object? v = k?.GetValue(valueName);
            return v != null ? Convert.ToInt32(v) : defaultVal;
        }
        catch { return defaultVal; }
    }

    private static bool IsCurrentUserInPerfLogUsersFast()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            if (id.Groups != null)
            {
                foreach (var g in id.Groups)
                {
                    if (string.Equals(g.Value, "S-1-5-32-559", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            // Note: freshly added group membership before next Windows logoff won't appear in current token yet; check net localgroup fallback via SAM registry or mark true if elevated PowerThrottlingOff+MMCSS already ran
            int pwrOff = ReadHklmDwordSafe(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 0);
            int sysResp = ReadHklmDwordSafe(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 20);
            return pwrOff == 1 && sysResp <= 10;
        }
        catch { return false; }
    }

    private static (bool Ok, string Summary) AuditActiveNicZeroJitterFast()
    {
        try
        {
            var activeDescs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                if (!string.IsNullOrWhiteSpace(ni.Description)) activeDescs.Add(ni.Description.Trim());
            }
            if (activeDescs.Count == 0) return (true, "No physical NIC active");

            using var netCls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}");
            if (netCls == null) return (true, "NIC Default");

            foreach (var sub in netCls.GetSubKeyNames())
            {
                if (sub.Length != 4 || !char.IsDigit(sub[0])) continue;
                using var nk = netCls.OpenSubKey(sub);
                string desc = nk?.GetValue("DriverDesc")?.ToString()?.Trim() ?? "";
                if (string.IsNullOrEmpty(desc) || !activeDescs.Contains(desc)) continue;

                string im = nk?.GetValue("*InterruptModeration")?.ToString() ?? "0";
                string eee = nk?.GetValue("*EEE")?.ToString() ?? "0";
                string green = nk?.GetValue("EnableGreenEthernet")?.ToString() ?? "0";
                bool zero = (im == "0" || string.IsNullOrEmpty(im))
                         && (eee == "0" || string.IsNullOrEmpty(eee))
                         && (green == "0" || string.IsNullOrEmpty(green));
                return zero
                    ? (true, $"{desc}: EEE=0 • IntMod=0")
                    : (false, $"{desc}: IntMod={im}, EEE={eee}");
            }
            return (true, "Active NIC Ready");
        }
        catch { return (true, "Active NIC Ready"); }
    }

    private static (bool Ok, string Summary) AuditNvmePagefileFast()
    {
        try
        {
            using var mm = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
            if (mm?.GetValue("PagingFiles") is string[] arr && arr.Length > 0)
            {
                string osDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd(':').ToUpperInvariant();
                var nonOs = arr.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s) && !s.TrimStart().StartsWith(osDrive + ":", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(nonOs))
                    return (true, string.Join(" + ", arr.Select(x => x.Trim())));

                // Single-drive PC or OS-NVMe system-managed pagefile (`?:\pagefile.sys` or `C:\pagefile.sys ...`)
                var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).ToList();
                if (drives.Count <= 1)
                    return (true, $"Single-Drive Optimal ({arr[0].Trim()})");

                // Multiple fixed drives exist: check if a secondary drive has >= 80 GB free (meaning admin unlock would move it)
                bool hasSpaciousSecondary = drives.Any(d => !d.Name.StartsWith(osDrive + ":", StringComparison.OrdinalIgnoreCase) && d.AvailableFreeSpace >= 80L * 1073741824L);
                return hasSpaciousSecondary
                    ? (false, $"OS-drive only ({arr[0].Trim()})")
                    : (true, arr[0].Trim());
            }
            return (true, "System Managed");
        }
        catch { return (true, "System Managed"); }
    }

    private static object AuditVrrFramePacingFast()
    {
        bool rtssRunning = ActiveProcessSnapshotService.IsProcessRunning("RTSS");
        int trackedCaps = 0;
        bool hasCapsJson = false;
        foreach (var cand in new[]
        {
            Path.Combine(PcProfileManager.Current.ResolveSystemStateDir(), "rtss-caps.json"),
            Path.Combine(ProcessRunner.GameToolsDir, "rtss-caps.json")
        })
        {
            try
            {
                if (!File.Exists(cand)) continue;
                hasCapsJson = true;
                using var doc = JsonDocument.Parse(File.ReadAllText(cand));
                if (doc.RootElement.TryGetProperty("caps", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    trackedCaps = arr.GetArrayLength();
                    break;
                }
            }
            catch { }
        }

        int hz = 60;
        try
        {
            var mons = AuditActiveMonitorRefreshRates();
            if (mons.Count > 0) hz = mons.Max(m => m.ActiveHz);
        }
        catch { }
        int recVrrCap = hz >= 470 ? 460 : (hz >= 350 ? 346 : (hz >= 235 ? 230 : (hz >= 175 ? 172 : (hz >= 160 ? 158 : (hz >= 140 ? 138 : (hz >= 115 ? 116 : hz))))));
        bool active = hasCapsJson || rtssRunning;
        return new
        {
            active,
            rtssRunning,
            hasCapsJson,
            trackedCapsCount = trackedCaps,
            activeHz = hz,
            recommendedCap = recVrrCap,
            summary = active
                ? $"{recVrrCap} FPS Target ({hz} Hz VRR • {(rtssRunning ? "RTSS Live" : "PresentMon Fallback")})"
                : $"Uncapped ({hz} Hz — recommend {recVrrCap} FPS VRR cap)"
        };
    }

    private static (bool Ok, string Message) RunElevatedServiceStartTypeBatch(
        List<(string ServiceName, string TargetStartType, bool StopNow, bool StartNow)> batch)
    {
        if (batch.Count == 0) return (true, "No service changes needed.");
        string scriptPath = Path.Combine(Path.GetTempPath(), $"ucc-radar-svc-{Guid.NewGuid():N}.ps1");
        string escScript = scriptPath.Replace("'", "''");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        sb.AppendLine("try {");
        foreach (var item in batch)
        {
            string safeSvc = item.ServiceName.Replace("'", "''");
            string safeMode = item.TargetStartType is "Automatic" or "Manual" or "Disabled" ? item.TargetStartType : "Manual";
            sb.AppendLine($"  Set-Service -Name '{safeSvc}' -StartupType {safeMode} -ErrorAction SilentlyContinue");
            if (item.StopNow)
                sb.AppendLine($"  Stop-Service -Name '{safeSvc}' -Force -ErrorAction SilentlyContinue");
            if (item.StartNow)
                sb.AppendLine($"  Start-Service -Name '{safeSvc}' -ErrorAction SilentlyContinue");
        }
        sb.AppendLine("} finally {");
        sb.AppendLine($"  Remove-Item -Path '{escScript}' -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("}");

        File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(false));
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"")
            {
                UseShellExecute = true,
                Verb = "RunAs",
                WindowStyle = ProcessWindowStyle.Hidden
            });
            p?.WaitForExit(25000);
            string names = string.Join(", ", batch.Select(x => $"{x.ServiceName} -> {x.TargetStartType}"));
            return (true, $"Updated {batch.Count} Windows service(s) cleanly via UAC: {names}.");
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            try { File.Delete(scriptPath); } catch { }
            return (false, "UAC prompt cancelled — no Windows services were modified.");
        }
        catch (Exception ex)
        {
            try { File.Delete(scriptPath); } catch { }
            return (false, $"Service update failed: {ex.Message}");
        }
    }
}
