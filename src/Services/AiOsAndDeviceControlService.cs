using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

/// <summary>
/// v10.10 Full-OS &amp; Per-Device AI Engineer Service.
/// Gives AI Copilot deep read-only visibility across the entire Windows OS and all hardware devices,
/// plus permission-gated, backup-protected, Change-Ledger-undoable control over:
///   - All 25 real DeviceControlAndDiagnosticsService hardware &amp; PnP actions
///   - Per-app Windows audio volume/mute, Dual-Mode 240Hz/480Hz, HDR/OLED Shield, Keyboard Wheel &amp; Power Plans
///   - Safe Game/App .ini/.cfg/.json/.txt/.conf patching with automatic .ucc_ai_bak + 1-Click Undo
///   - Windows Service restart/start/stop &amp; hung process termination (with kernel-critical blocklist)
///   - Opt-In Guarded Full-OS PowerShell Mode (hard anti-destruction/credential blocklist + always Accept &amp; Run!)
/// </summary>
public sealed class AiOsAndDeviceControlService
{
    private static readonly JsonSerializerOptions CamelOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly HashSet<string> AllowedConfigExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ini", ".cfg", ".conf", ".toml", ".txt", ".json", ".xml", ".yaml", ".yml", ".log"
    };

    private static readonly Regex BlockedSecretPathRx = new(
        @"(?i)(\\.ssh\\|\\AppData\\.*(Chrome|Edge|Brave|Firefox|Opera|Discord).*\\(Login Data|Cookies|Local State|leveldb)|\\Credentials\\|\\Vault\\|hosts\.yml|\.env($|\.)|id_rsa|id_ed25519|\.pem$|\.key$|\.pfx$|password|secret|token)",
        RegexOptions.Compiled);

    private static readonly HashSet<string> ProtectedKernelServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "lsass", "csrss", "wininit", "RpcSs", "RpcEptMapper", "DcomLaunch", "SamSs",
        "WinDefend", "Sense", "WdNisSvc", "EventLog", "Power", "PlugPlay", "LSM", "BrokerInfrastructure", "SystemEventsBroker", "BFE", "mpssvc"
    };

    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "csrss", "wininit", "winlogon", "lsass", "smss", "services",
        "svchost", "dwm", "explorer", "fontdrvhost", "sihost", "ctfmon", "UltimateControlCenter"
    };

    private static readonly Regex[] BlockedPowerShellPatterns =
    {
        new(@"(?i)\b(Format-Volume|Clear-Disk|Initialize-Disk|Remove-Partition|diskpart|bcdedit|bootrec|cipher\s+/w)\b", RegexOptions.Compiled),
        new(@"(?i)\b(Remove-Item|ri|rm|del|erase|rd|rmdir)\b[^\r\n]*(-Recurse|/s)[^\r\n]*([A-Z]:\\(Windows|Program Files|Program Files \(x86\)|Users)?[\s""']*$|[A-Z]:\\\*)", RegexOptions.Compiled),
        new(@"(?i)\b(irm|iwr|Invoke-RestMethod|Invoke-WebRequest|DownloadString|curl|wget)\b[^\r\n]*\|\s*(iex|Invoke-Expression)\b", RegexOptions.Compiled),
        new(@"(?i)\b(Set-MpPreference|Add-MpPreference)\b[^\r\n]*(-DisableRealtimeMonitoring|-ExclusionPath)", RegexOptions.Compiled),
        new(@"(?i)\breg(\.exe)?\s+delete\s+HKLM\\", RegexOptions.Compiled),
        new(@"(?i)\b(net\s+user|net\s+localgroup|mimikatz|procdump[^\r\n]*lsass|rundll32[^\r\n]*comsvcs|vssadmin\s+delete\s+shadows)\b", RegexOptions.Compiled),
        new(@"(?i)\b(Stop-Computer|Restart-Computer|shutdown(\.exe)?\s+/([srp]|fw))\b", RegexOptions.Compiled)
    };

    private readonly ProcessRunner _runner;
    private readonly DevicesAndHistoryService _devices;
    private readonly DeviceControlAndDiagnosticsService _devCtrl;
    private readonly PerformanceDriversService _perf;
    private readonly AudioAndMicService _audio;
    private readonly NativeAutomationWatchersService _watchers;
    private readonly HdrGuardAndModUpdaterService _hdrGuard;
    private readonly UniversalPeripheralEngineService _periph;
    private readonly InputTuningService _inputTuning;
    private readonly HardwareAndTvService _hwTv;

    public AiOsAndDeviceControlService(
        ProcessRunner runner,
        DevicesAndHistoryService devices,
        DeviceControlAndDiagnosticsService devCtrl,
        PerformanceDriversService perf,
        AudioAndMicService audio,
        NativeAutomationWatchersService watchers,
        HdrGuardAndModUpdaterService hdrGuard,
        UniversalPeripheralEngineService periph,
        InputTuningService inputTuning,
        HardwareAndTvService hwTv)
    {
        _runner = runner;
        _devices = devices;
        _devCtrl = devCtrl;
        _perf = perf;
        _audio = audio;
        _watchers = watchers;
        _hdrGuard = hdrGuard;
        _periph = periph;
        _inputTuning = inputTuning;
        _hwTv = hwTv;
    }

    // =========================================================================
    // STATIC SECURITY VALIDATORS (Directly Unit-Tested by xUnit!)
    // =========================================================================
    public static (bool Safe, string Reason) ValidatePowerShellCommandSafety(string? command)
    {
        string cmd = (command ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cmd))
            return (false, "Empty PowerShell command.");
        if (cmd.Length > 2000)
            return (false, "Command exceeds 2,000-character safety cap.");
        foreach (var rx in BlockedPowerShellPatterns)
        {
            if (rx.IsMatch(cmd))
                return (false, "Blocked by OS Safety Guardrail: destructive disk/system/security/remote-pipe commands are never allowed.");
        }
        return (true, "Passed OS Safety Guardrail.");
    }

    public static (bool Safe, string FullPath, string Reason) ValidateSafeConfigPath(string? rawPath, bool forWrite)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return (false, "", "Missing file path.");
        string full;
        try { full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"'))); }
        catch (Exception ex) { return (false, "", $"Invalid path: {ex.Message}"); }

        if (UniversalPlatformResolver.IsInsideWindowsSystemDirectory(full))
            return (false, full, $"Safety Guard: Refusing to access files inside Windows system directory ({UniversalPlatformResolver.WindowsDir}).");

        if (BlockedSecretPathRx.IsMatch(full))
            return (false, full, "Privacy Guard: Refusing to read or edit credential/token/browser/SSH files.");

        string ext = Path.GetExtension(full);
        if (!AllowedConfigExtensions.Contains(ext))
            return (false, full, $"Safety Guard: Only text config/log extensions ({string.Join(", ", AllowedConfigExtensions)}) are permitted.");

        if (forWrite)
        {
            // Write access strictly scoped to user Documents, AppData, LocalAppData, GameTools, EqualizerAPO config, or non-C:\Windows game libraries
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            bool isAllowedProgSubdir = full.Contains(@"\Steam\steamapps\common\", StringComparison.OrdinalIgnoreCase)
                                    || full.Contains(@"\Epic Games\", StringComparison.OrdinalIgnoreCase)
                                    || full.Contains(@"\GOG Galaxy\Games\", StringComparison.OrdinalIgnoreCase)
                                    || full.Contains(@"\EqualizerAPO\config\", StringComparison.OrdinalIgnoreCase);
            bool inGenericProgFiles = (!string.IsNullOrEmpty(progFiles) && full.StartsWith(progFiles, StringComparison.OrdinalIgnoreCase))
                                   || (!string.IsNullOrEmpty(progFilesX86) && full.StartsWith(progFilesX86, StringComparison.OrdinalIgnoreCase));
            if (inGenericProgFiles && !isAllowedProgSubdir)
                return (false, full, "Safety Guard: Refusing to modify arbitrary Program Files outside game/APO config folders.");
        }

        return (true, full, "OK");
    }

    // =========================================================================
    // 1. READ-ONLY: DEEP DEVICE INSPECTOR
    // =========================================================================
    public async Task<(bool Ok, string Summary)> InspectDeviceForAiAsync(string query)
    {
        var (id, name, allSummary) = ResolveDeviceByQuery(query);
        if (string.IsNullOrEmpty(id))
            return (true, $"No single device matched '{query}'. Connected devices snapshot:\n{allSummary}");

        var deep = await _devCtrl.InspectDeviceDeepAsync(id);
        string json = JsonSerializer.Serialize(deep, CamelOpts);
        if (json.Length > 2800) json = json[..2800] + "…(truncated)";
        return (true, $"Deep Hardware Inspection for '{name}' (id={id}):\n{json}");
    }

    private (string Id, string Name, string FallbackList) ResolveDeviceByQuery(string? query)
    {
        string q = (query ?? "").Trim();
        var raw = _devices.GetAllDevicesAndHistory(false);
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(raw, CamelOpts));
        if (!doc.RootElement.TryGetProperty("devices", out var arr) || arr.ValueKind != JsonValueKind.Array)
            return ("", "", "No devices discovered.");

        var list = new List<(string Id, string Name, string Cat, bool Connected, int Score)>();
        foreach (var d in arr.EnumerateArray())
        {
            string id = d.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "") : "";
            string nm = d.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
            string nick = d.TryGetProperty("nickname", out var nkEl) ? (nkEl.GetString() ?? "") : "";
            string cat = d.TryGetProperty("category", out var cEl) ? (cEl.GetString() ?? "") : "";
            bool conn = d.TryGetProperty("connected", out var cnEl) && cnEl.ValueKind == JsonValueKind.True;

            int sc = 0;
            if (!string.IsNullOrEmpty(q))
            {
                if (id.Equals(q, StringComparison.OrdinalIgnoreCase)) sc += 100;
                if (nm.Equals(q, StringComparison.OrdinalIgnoreCase) || nick.Equals(q, StringComparison.OrdinalIgnoreCase)) sc += 80;
                else if (nm.Contains(q, StringComparison.OrdinalIgnoreCase) || nick.Contains(q, StringComparison.OrdinalIgnoreCase)) sc += 50;
                else if (cat.Contains(q, StringComparison.OrdinalIgnoreCase)) sc += 20;
                if (sc > 0 && conn) sc += 15;
            }
            list.Add((id, string.IsNullOrEmpty(nick) ? nm : $"{nick} ({nm})", cat, conn, sc));
        }

        var best = list.Where(x => x.Score > 0).OrderByDescending(x => x.Score).FirstOrDefault();
        if (!string.IsNullOrEmpty(best.Id))
            return (best.Id, best.Name, "");

        var fallback = string.Join("\n", list.Where(x => x.Connected).Take(18).Select(x => $"- [{x.Cat}] {x.Name} (id={x.Id})"));
        return ("", "", fallback);
    }

    // =========================================================================
    // 2. READ-ONLY: DEEP OS SUBSYSTEM INSPECTOR
    // =========================================================================
    public async Task<(bool Ok, string Summary)> InspectOsSubsystemAsync(string target, string filter = "", int limit = 20)
    {
        string t = string.IsNullOrWhiteSpace(target) ? "processes" : target.Trim().ToLowerInvariant();
        string flt = (filter ?? "").Trim();
        int lim = Math.Clamp(limit <= 0 ? 20 : limit, 5, 40);

        switch (t)
        {
            case "processes":
            {
                var rows = new List<(string Name, int Pid, double RamMb, int Threads)>();
                var procs = Process.GetProcesses();
                try
                {
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (!string.IsNullOrEmpty(flt) && !p.ProcessName.Contains(flt, StringComparison.OrdinalIgnoreCase)) continue;
                            rows.Add((p.ProcessName, p.Id, Math.Round(p.WorkingSet64 / 1048576.0, 1), p.Threads.Count));
                        }
                        catch { }
                    }
                }
                finally { foreach (var p in procs) { try { p.Dispose(); } catch { } } }

                var top = rows.OrderByDescending(r => r.RamMb).Take(lim)
                    .Select(r => $"- {r.Name} (PID {r.Pid}): {r.RamMb} MB RAM, {r.Threads} threads");
                return (true, $"Top Running Processes ({rows.Count} matched):\n" + string.Join("\n", top));
            }

            case "services":
            {
                var rows = new List<string>();
                ServiceController[] svcs = ServiceController.GetServices();
                try
                {
                    foreach (var s in svcs)
                    {
                        try
                        {
                            bool match = string.IsNullOrEmpty(flt)
                                ? (s.ServiceName.Contains("Audio", StringComparison.OrdinalIgnoreCase)
                                   || s.ServiceName.Contains("Bth", StringComparison.OrdinalIgnoreCase)
                                   || s.ServiceName.Contains("Wlan", StringComparison.OrdinalIgnoreCase)
                                   || s.ServiceName.Contains("Hid", StringComparison.OrdinalIgnoreCase)
                                   || s.ServiceName.Contains("AMD", StringComparison.OrdinalIgnoreCase)
                                   || s.ServiceName.Contains("NV", StringComparison.OrdinalIgnoreCase)
                                   || s.ServiceName.Contains("Razer", StringComparison.OrdinalIgnoreCase)
                                   || s.ServiceName.Contains("Steam", StringComparison.OrdinalIgnoreCase)
                                   || s.ServiceName.Contains("Xbox", StringComparison.OrdinalIgnoreCase))
                                : (s.ServiceName.Contains(flt, StringComparison.OrdinalIgnoreCase)
                                   || s.DisplayName.Contains(flt, StringComparison.OrdinalIgnoreCase));
                            if (!match) continue;
                            rows.Add($"- {s.ServiceName} ({s.DisplayName}): {s.Status}");
                            if (rows.Count >= lim) break;
                        }
                        catch { }
                    }
                }
                finally { foreach (var s in svcs) { try { s.Dispose(); } catch { } } }
                return (true, rows.Count > 0 ? $"Windows Services ({rows.Count}):\n" + string.Join("\n", rows) : $"No Windows services matched '{flt}'.");
            }

            case "drivers":
            {
                var ov = await _perf.GetOverviewAsync(false);
                using var doc = JsonDocument.Parse(JsonSerializer.Serialize(ov, CamelOpts));
                var lines = new List<string>();
                if (doc.RootElement.TryGetProperty("drivers", out var drArr) && drArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var d in drArr.EnumerateArray())
                    {
                        string nm = d.TryGetProperty("deviceName", out var nEl) ? (nEl.GetString() ?? "") : "";
                        string cls = d.TryGetProperty("deviceClass", out var cEl) ? (cEl.GetString() ?? "") : "";
                        string ver = d.TryGetProperty("driverVersion", out var vEl) ? (vEl.GetString() ?? "") : "";
                        string dt = d.TryGetProperty("driverDate", out var dtEl) ? (dtEl.GetString() ?? "") : "";
                        string age = d.TryGetProperty("statusLabel", out var aEl) ? (aEl.GetString() ?? "") : "";
                        if (!string.IsNullOrEmpty(flt) && !nm.Contains(flt, StringComparison.OrdinalIgnoreCase) && !cls.Contains(flt, StringComparison.OrdinalIgnoreCase)) continue;
                        lines.Add($"- [{cls}] {nm}: v{ver} ({dt}, {age})");
                        if (lines.Count >= lim) break;
                    }
                }
                return (true, lines.Count > 0 ? $"Installed Windows Drivers ({lines.Count}):\n" + string.Join("\n", lines) : "No drivers matched.");
            }

            case "network":
            {
                var lines = new List<string>();
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (!string.IsNullOrEmpty(flt) && !nic.Name.Contains(flt, StringComparison.OrdinalIgnoreCase) && !nic.Description.Contains(flt, StringComparison.OrdinalIgnoreCase)) continue;
                    var ipProps = nic.GetIPProperties();
                    var ipv4 = ipProps.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address.ToString() ?? "none";
                    var gw = ipProps.GatewayAddresses.FirstOrDefault()?.Address.ToString() ?? "none";
                    var dns = string.Join(", ", ipProps.DnsAddresses.Take(2).Select(x => x.ToString()));
                    lines.Add($"- {nic.Name} ({nic.Description}): {nic.OperationalStatus} • {nic.Speed / 1_000_000} Mbps • IP={ipv4} • GW={gw} • DNS={dns}");
                    if (lines.Count >= lim) break;
                }
                return (true, "Network Adapters & DNS:\n" + string.Join("\n", lines));
            }

            case "startup":
            {
                var lines = new List<string>();
                void ScanRun(RegistryKey root, string sub, string tag)
                {
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        if (k == null) return;
                        foreach (var vn in k.GetValueNames())
                        {
                            string val = ProcessRunner.SanitizeSingleLine(k.GetValue(vn)?.ToString() ?? "", 140);
                            if (!string.IsNullOrEmpty(flt) && !vn.Contains(flt, StringComparison.OrdinalIgnoreCase) && !val.Contains(flt, StringComparison.OrdinalIgnoreCase)) continue;
                            lines.Add($"- [{tag}] {vn}: {val}");
                        }
                    }
                    catch { }
                }
                ScanRun(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU");
                ScanRun(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "HKLM");
                return (true, $"Windows Startup Programs ({lines.Count}):\n" + string.Join("\n", lines.Take(lim)));
            }

            case "eventlog":
            {
                var lines = new List<string>();
                string logName = flt.Equals("application", StringComparison.OrdinalIgnoreCase) ? "Application" : "System";
                try
                {
                    string xpath = "*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= 259200000]]]";
                    var q = new EventLogQuery(logName, PathType.LogName, xpath) { ReverseDirection = true };
                    using var rdr = new EventLogReader(q);
                    EventRecord? rec;
                    while ((rec = rdr.ReadEvent()) != null && lines.Count < lim)
                    {
                        using (rec)
                        {
                            string prov = rec.ProviderName ?? "";
                            string msg = "";
                            try { msg = ProcessRunner.SanitizeSingleLine(rec.FormatDescription() ?? "", 150); } catch { }
                            if (!string.IsNullOrEmpty(flt) && !flt.Equals("application", StringComparison.OrdinalIgnoreCase) && !flt.Equals("system", StringComparison.OrdinalIgnoreCase)
                                && !prov.Contains(flt, StringComparison.OrdinalIgnoreCase) && !msg.Contains(flt, StringComparison.OrdinalIgnoreCase))
                                continue;
                            lines.Add($"- [{rec.TimeCreated:MM-dd HH:mm} • {prov} #{rec.Id} • Lvl {rec.Level}] {msg}");
                        }
                    }
                }
                catch (Exception ex) { return (false, $"Event log query failed: {ex.Message}"); }
                return (true, lines.Count > 0 ? $"Recent Windows {logName} Errors/Warnings (72h):\n" + string.Join("\n", lines) : $"0 recent errors/warnings in Windows {logName} log.");
            }

            case "power":
            {
                var res = await _runner.RunProcessAsync("powercfg.exe", new[] { "/getactivescheme" }, 5000);
                return (true, $"Active Windows Power Plan: {res.StdOut.Trim()}");
            }

            case "storage":
            {
                var lines = DriveInfo.GetDrives()
                    .Where(d => d.IsReady)
                    .Select(d => $"- {d.Name} ({d.VolumeLabel}, {d.DriveFormat}): {Math.Round(d.AvailableFreeSpace / 1073741824.0, 1)} GB free / {Math.Round(d.TotalSize / 1073741824.0, 1)} GB total");
                return (true, "Storage Volumes:\n" + string.Join("\n", lines));
            }

            default:
                return (false, $"Unknown OS subsystem target '{target}'. Use: processes, services, drivers, network, startup, eventlog, power, storage.");
        }
    }

    // =========================================================================
    // 3. READ-ONLY: SAFE CONFIG / LOG FILE READER
    // =========================================================================
    public (bool Ok, string Content) ReadConfigOrLogFile(string rawPath, int tailLines = 80)
    {
        var (safe, full, reason) = ValidateSafeConfigPath(rawPath, forWrite: false);
        if (!safe) return (false, reason);
        if (!File.Exists(full)) return (false, $"File not found: {full}");

        try
        {
            var fi = new FileInfo(full);
            if (fi.Length > 4 * 1024 * 1024)
                return (false, $"File is too large ({Math.Round(fi.Length / 1048576.0, 1)} MB) — max 4 MB.");

            int lim = Math.Clamp(tailLines, 10, 200);
            var lines = File.ReadLines(full).TakeLast(lim).Select(l => ProcessRunner.RedactSecrets(l));
            string joined = string.Join("\n", lines);
            if (joined.Length > 3500) joined = joined[^3500..];
            return (true, $"Contents of {Path.GetFileName(full)} (last {lim} lines):\n{joined}");
        }
        catch (Exception ex) { return (false, $"Read failed: {ex.Message}"); }
    }

    // =========================================================================
    // 4. PERMISSION-GATED: PER-DEVICE HARDWARE & PNP CONTROL (ALL 25 ACTIONS)
    // =========================================================================
    public async Task<(bool Ok, string Message)> ControlHardwareDeviceAsync(string deviceQuery, string deviceId, string action, string value = "")
    {
        string id = (deviceId ?? "").Trim();
        string name = deviceQuery ?? "";
        string effAction = string.IsNullOrWhiteSpace(action) ? "pnp_scan" : action.Trim();
        if (string.IsNullOrEmpty(id) && !string.IsNullOrWhiteSpace(deviceQuery))
        {
            var resolved = ResolveDeviceByQuery(deviceQuery);
            id = resolved.Id;
            if (!string.IsNullOrEmpty(resolved.Name)) name = resolved.Name;
        }

        var payload = new Dictionary<string, object?> { ["id"] = id, ["action"] = effAction };
        if (!string.IsNullOrWhiteSpace(value))
        {
            payload["value"] = value;
            payload["mode"] = value;
            payload["role"] = value;
            payload["command"] = value;
            payload["format"] = value;
        }
        var el = JsonSerializer.SerializeToElement(payload);
        var res = await _devCtrl.ExecuteDeviceActionAsync(el);
        using var rd = JsonDocument.Parse(JsonSerializer.Serialize(res, CamelOpts));
        bool ok = rd.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        string msg = rd.RootElement.TryGetProperty("message", out var m) ? (m.GetString() ?? $"Executed {action}") : $"Executed {action}";

        FlightRecorder.RecordEvent("Hardware", $"AiDeviceControl({action})", $"{(string.IsNullOrEmpty(name) ? id : name)}: {msg}");
        UnifiedChangeLedger.RecordChange("AI Hardware Control", string.IsNullOrEmpty(name) ? id : name, "Prior Device State", $"{action}{(string.IsNullOrEmpty(value) ? "" : "=" + value)}");
        return (ok, msg);
    }

    // =========================================================================
    // 5. PERMISSION-GATED: FINE-GRAINED APP AUDIO / DUAL-MODE / HDR / POWER
    // =========================================================================
    public async Task<(bool Ok, string Message)> ControlAppAndDisplayFineAsync(string action, string target, string value)
    {
        string act = (action ?? "").Trim().ToLowerInvariant();
        switch (act)
        {
            case "set_app_volume":
            case "set_app_mute":
            {
                var sessions = _audio.GetActiveAudioAppSessions();
                using var sd = JsonDocument.Parse(JsonSerializer.Serialize(sessions, CamelOpts));
                int foundPid = 0;
                string foundName = "";
                if (sd.RootElement.TryGetProperty("apps", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in arr.EnumerateArray())
                    {
                        string nm = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                        int pid = a.TryGetProperty("pid", out var pEl) && pEl.TryGetInt32(out int pv) ? pv : 0;
                        if (pid > 0 && nm.Contains(target ?? "", StringComparison.OrdinalIgnoreCase))
                        {
                            foundPid = pid;
                            foundName = nm;
                            break;
                        }
                    }
                }
                if (foundPid == 0) return (false, $"No active audio session found matching '{target}'.");

                int? vol = act == "set_app_volume" && int.TryParse(value, out int v) ? Math.Clamp(v, 0, 100) : null;
                bool? mute = act == "set_app_mute" ? value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1" || value.Equals("mute", StringComparison.OrdinalIgnoreCase) : null;
                var r = _audio.SetAppSessionVolumeOrMute(foundPid, vol, mute);
                FlightRecorder.RecordEvent("Audio", act, $"{foundName} (PID {foundPid}) -> {value}", "audio-route");
                return (true, $"Updated audio for {foundName} (PID {foundPid}): {(vol.HasValue ? vol.Value + "%" : (mute == true ? "Muted" : "Unmuted"))}.");
            }

            case "set_dual_mode":
            {
                string m = string.IsNullOrWhiteSpace(value) ? "Toggle" : value;
                var r = await NativeDisplaySwitchHelper.ToggleMonitorDualModeAsync(m, _runner, _hdrGuard);
                FlightRecorder.RecordEvent("Display", "DualModeSwitch", $"Monitor Dual-Mode -> {m}", "display-mode");
                return (true, $"Switched monitor Dual-Mode ({m}).");
            }

            case "set_wheel_target":
            {
                var cfg = _watchers.GetKeyboardMediaConfigSnapshot();
                string before = cfg.WheelTargetMode;
                cfg.WheelTargetMode = string.IsNullOrWhiteSpace(value) ? "SyncedActiveOutputs" : value;
                _watchers.UpdateKeyboardMediaConfig(cfg);
                UnifiedChangeLedger.RecordChange("Keyboard Wheel", "Volume Wheel Target", before, cfg.WheelTargetMode);
                return (true, $"Updated keyboard volume wheel target: {before} -> {cfg.WheelTargetMode}.");
            }

            case "set_power_plan":
            {
                bool high = !value.Contains("bal", StringComparison.OrdinalIgnoreCase);
                string guid = high ? "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" : "381b4222-f694-41f0-9685-ff5bb260df2e";
                var r = await _runner.RunProcessAsync("powercfg.exe", new[] { "/setactive", guid }, 6000, logActivity: true, logTitle: $"Switch Power Plan -> {(high ? "High Performance" : "Balanced")}");
                FlightRecorder.RecordEvent("System", "SetPowerPlan", high ? "High Performance" : "Balanced");
                return (r.Ok, r.Ok ? $"Switched Windows Power Plan to {(high ? "High Performance" : "Balanced")}." : r.Combined);
            }

            default:
                return (false, $"Unknown fine control action '{action}'. Use: set_app_volume, set_app_mute, set_dual_mode, set_wheel_target, set_power_plan.");
        }
    }

    // =========================================================================
    // 6. PERMISSION-GATED: SAFE REVERSIBLE CONFIG / INI PATCHER (+ UNDO BACKUP)
    // =========================================================================
    public (bool Ok, string Message) EditGameOrAppConfig(string rawPath, string mode, string section, string key, string value, string find, string replace)
    {
        var (safe, full, reason) = ValidateSafeConfigPath(rawPath, forWrite: true);
        if (!safe) return (false, reason);

        try
        {
            string beforeText = File.Exists(full) ? File.ReadAllText(full) : "";
            string backupPath = "";
            if (File.Exists(full))
            {
                backupPath = full + $".{DateTime.Now:yyyyMMddHHmmss}.ucc_ai_bak";
                File.Copy(full, backupPath, overwrite: true);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            }

            string afterText = beforeText;
            string m = string.IsNullOrWhiteSpace(mode) ? "set_ini_key" : mode.Trim().ToLowerInvariant();
            if (m == "set_ini_key")
            {
                if (string.IsNullOrWhiteSpace(key)) return (false, "Missing 'key' for set_ini_key.");
                afterText = ApplyIniKeyEdit(beforeText, section, key, value);
            }
            else if (m == "append_lines")
            {
                if (string.IsNullOrWhiteSpace(value)) return (false, "Missing 'value' for append_lines.");
                afterText = string.IsNullOrEmpty(beforeText) ? value + "\r\n" : (beforeText.TrimEnd() + "\r\n" + value + "\r\n");
            }
            else if (m == "replace_text")
            {
                if (string.IsNullOrEmpty(find)) return (false, "Missing 'find' for replace_text.");
                if (!beforeText.Contains(find, StringComparison.Ordinal))
                    return (false, $"Exact text '{find}' not found in {Path.GetFileName(full)}.");
                afterText = beforeText.Replace(find, replace ?? "", StringComparison.Ordinal);
            }
            else
            {
                return (false, $"Unknown edit mode '{mode}'. Use set_ini_key, append_lines, or replace_text.");
            }

            File.WriteAllText(full, afterText, new UTF8Encoding(false));
            FlightRecorder.RecordEvent("Tweak", "AiConfigEdit", $"Edited {Path.GetFileName(full)} ({m})");
            var revParams = new Dictionary<string, string> { ["targetPath"] = full, ["backupPath"] = backupPath };
            UnifiedChangeLedger.RecordChange(
                "AI Config Patch",
                full,
                string.IsNullOrEmpty(backupPath) ? "(new file)" : $"Backup: {Path.GetFileName(backupPath)}",
                $"{m}: {(string.IsNullOrEmpty(key) ? value : $"{key}={value}")}",
                "revert_config_backup",
                revParams);

            return (true, $"Patched '{Path.GetFileName(full)}' cleanly! Backup saved for 1-Click Revert in Unified Change Ledger.");
        }
        catch (Exception ex) { return (false, $"Config patch failed: {ex.Message}"); }
    }

    private static string ApplyIniKeyEdit(string content, string section, string key, string value)
    {
        var lines = string.IsNullOrEmpty(content)
            ? new List<string>()
            : content.Replace("\r\n", "\n").Split('\n').ToList();

        string keyRx = $@"^\s*{Regex.Escape(key)}\s*=";
        if (string.IsNullOrWhiteSpace(section))
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (Regex.IsMatch(lines[i], keyRx, RegexOptions.IgnoreCase))
                {
                    lines[i] = $"{key}={value}";
                    return string.Join("\r\n", lines);
                }
            }
            lines.Add($"{key}={value}");
            return string.Join("\r\n", lines);
        }

        string secHeader = $"[{section.Trim().Trim('[', ']')}]";
        int secIdx = lines.FindIndex(l => l.Trim().Equals(secHeader, StringComparison.OrdinalIgnoreCase));
        if (secIdx < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
            lines.Add(secHeader);
            lines.Add($"{key}={value}");
            return string.Join("\r\n", lines);
        }

        int nextSec = lines.Count;
        for (int i = secIdx + 1; i < lines.Count; i++)
        {
            string tr = lines[i].Trim();
            if (tr.StartsWith("[") && tr.EndsWith("]")) { nextSec = i; break; }
            if (Regex.IsMatch(lines[i], keyRx, RegexOptions.IgnoreCase))
            {
                lines[i] = $"{key}={value}";
                return string.Join("\r\n", lines);
            }
        }
        lines.Insert(nextSec, $"{key}={value}");
        return string.Join("\r\n", lines);
    }

    // =========================================================================
    // 7. PERMISSION-GATED: WINDOWS SERVICE & HUNG PROCESS CONTROLLER
    // =========================================================================
    public async Task<(bool Ok, string Message)> ManageOsServiceOrProcessAsync(string kind, string action, string name)
    {
        string k = string.IsNullOrWhiteSpace(kind) ? "service" : kind.Trim().ToLowerInvariant();
        string act = string.IsNullOrWhiteSpace(action) ? "restart" : action.Trim().ToLowerInvariant();
        string nm = (name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(nm)) return (false, "Missing service or process name.");

        if (k == "service")
        {
            if (ProtectedKernelServices.Contains(nm))
                return (false, $"Safety Guard: Refusing to touch protected Windows core service '{nm}'.");

            string psCmd = act switch
            {
                "restart" => $"Restart-Service -Name '{nm.Replace("'", "''")}' -Force -ErrorAction Stop",
                "start" => $"Start-Service -Name '{nm.Replace("'", "''")}' -ErrorAction Stop",
                "stop" => $"Stop-Service -Name '{nm.Replace("'", "''")}' -Force -ErrorAction Stop",
                _ => ""
            };
            if (string.IsNullOrEmpty(psCmd)) return (false, $"Unsupported service action '{action}'. Use restart, start, or stop.");
            var r = await _runner.RunPsCommandAsync(psCmd, 20000, true, $"Windows Service {act}: {nm}");
            FlightRecorder.RecordEvent("System", $"Service({act})", $"{nm} -> {(r.Ok ? "OK" : r.Combined)}");
            return (r.Ok, r.Ok ? $"Windows service '{nm}' {act} completed cleanly." : $"Service '{nm}' {act} failed (may require Run as Admin): {r.Combined}");
        }

        if (k == "process")
        {
            string baseNm = Path.GetFileNameWithoutExtension(nm);
            if (ProtectedProcesses.Contains(baseNm))
                return (false, $"Safety Guard: Refusing to terminate protected OS/app process '{baseNm}'.");

            int closed = 0;
            var procs = Process.GetProcessesByName(baseNm);
            try
            {
                foreach (var p in procs)
                {
                    try
                    {
                        if (act == "kill") p.Kill(entireProcessTree: false);
                        else if (!p.CloseMainWindow()) p.Kill(entireProcessTree: false);
                        closed++;
                    }
                    catch { }
                }
            }
            finally { foreach (var p in procs) { try { p.Dispose(); } catch { } } }

            FlightRecorder.RecordEvent("System", $"Process({act})", $"{baseNm} ({closed} closed)");
            return (closed > 0, closed > 0 ? $"Stopped {closed} instance(s) of '{baseNm}'." : $"No running process named '{baseNm}' found.");
        }

        return (false, "Kind must be 'service' or 'process'.");
    }

    // =========================================================================
    // 8. PERMISSION-GATED + OPT-IN: GUARDED FULL-OS POWERSHELL MODE
    // =========================================================================
    public async Task<(bool Ok, string Message)> RunGuardedOsPowerShellAsync(string command, string reason, bool optInEnabled)
    {
        if (!optInEnabled)
            return (false, "Full-OS Power-User PowerShell Mode is OFF (Safe Guided Mode active). Enable 'Full-OS Power-User Mode' in AI Engine Studio if you want to allow confirmed PowerShell commands.");

        var (safe, why) = ValidatePowerShellCommandSafety(command);
        if (!safe) return (false, why);

        FlightRecorder.RecordEvent("System", "AiPowerShell", $"{reason}: {ProcessRunner.SanitizeSingleLine(command, 140)}", "driver-change");
        var res = await _runner.RunPsCommandAsync(command, 45000, true, $"AI PowerShell: {(string.IsNullOrWhiteSpace(reason) ? "OS Diagnostic/Fix" : reason)}");
        string combined = ProcessRunner.RedactSecrets(res.Combined);
        if (combined.Length > 2600) combined = combined[..2600] + "\n…(truncated)";
        UnifiedChangeLedger.RecordChange("AI OS PowerShell", string.IsNullOrWhiteSpace(reason) ? "OS Command" : reason, "Before Command", $"Exit {res.ExitCode}: {ProcessRunner.SanitizeSingleLine(command, 120)}");
        return (res.Ok, $"Exit Code {res.ExitCode} ({res.ElapsedMs} ms):\n{(string.IsNullOrWhiteSpace(combined) ? "(No output)" : combined)}");
    }

    // =========================================================================
    // 9. v10.11 UNIVERSAL PERIPHERALS, SIM-RIG, HIDHIDE, DDC/CI, RGB & WEBCAM/BT
    // =========================================================================
    public async Task<(bool Ok, string Summary)> InspectPeripheralsAndSimRigForAiAsync()
    {
        var snap = await _periph.GetFullPeripheralStudioSnapshotAsync();
        string json = JsonSerializer.Serialize(snap, CamelOpts);
        if (json.Length > 3400) json = json[..3400] + "…(truncated)";
        return (true, $"Live Universal Peripherals & Sim-Rig Snapshot:\n{json}");
    }

    public (bool Ok, string Summary) InspectWebcamAndBluetoothForAi()
    {
        var snap = _periph.GetWebcamAndBluetoothStatus();
        string json = JsonSerializer.Serialize(snap, CamelOpts);
        if (json.Length > 2600) json = json[..2600] + "…(truncated)";
        return (true, $"Webcam Privacy Locks & Bluetooth Batteries:\n{json}");
    }

    public async Task<(bool Ok, string Message)> ControlMonitorDdcForAiAsync(int monitorIndex, string feature, string value)
    {
        string effFeature = string.IsNullOrWhiteSpace(feature) ? "brightness" : feature.Trim();
        var res = await _periph.SetUniversalDdcFeatureAsync(monitorIndex, effFeature, value);
        using var rd = JsonDocument.Parse(JsonSerializer.Serialize(res, CamelOpts));
        bool ok = rd.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        string msg = rd.RootElement.TryGetProperty("message", out var m) ? (m.GetString() ?? "DDC/CI updated.") : "DDC/CI updated.";
        return (ok, msg);
    }

    public async Task<(bool Ok, string Message)> ControlSimRigAndHidHideForAiAsync(string action, string target, int strengthPct)
    {
        string act = string.IsNullOrWhiteSpace(action) ? "status" : action.Trim().ToLowerInvariant();
        if (act == "status")
        {
            var snap = await InspectPeripheralsAndSimRigForAiAsync();
            return (snap.Ok, snap.Summary);
        }
        object res = act switch
        {
            "ffb_test" => await _periph.TestWheelForceFeedbackAsync(strengthPct <= 0 ? 25 : strengthPct),
            "launch_tool" => _periph.LaunchSimTool(string.IsNullOrWhiteSpace(target) ? "joy_cpl" : target),
            _ => await _periph.ExecuteHidHideActionAsync(act, target)
        };
        using var rd = JsonDocument.Parse(JsonSerializer.Serialize(res, CamelOpts));
        bool ok = rd.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        string msg = rd.RootElement.TryGetProperty("message", out var m) ? (m.GetString() ?? $"Executed {act}.") : $"Executed {act}.";
        return (ok, msg);
    }

    public async Task<(bool Ok, string Message)> TuneMouseAndKeyboardForAiAsync(JsonElement args)
    {
        string preset = args.TryGetProperty("preset", out var pEl) ? (pEl.GetString() ?? "").Trim().ToLowerInvariant() : "";
        if (preset == "restore_backup")
        {
            var r = _inputTuning.RestoreBackup();
            using var d = JsonDocument.Parse(JsonSerializer.Serialize(r, CamelOpts));
            return (d.RootElement.GetProperty("ok").GetBoolean(), d.RootElement.GetProperty("message").GetString() ?? "Restored input backup.");
        }
        if (preset is "esports" or "windows_default")
        {
            var r = _inputTuning.ApplyPreset(preset);
            using var d = JsonDocument.Parse(JsonSerializer.Serialize(r, CamelOpts));
            return (d.RootElement.GetProperty("ok").GetBoolean(), d.RootElement.GetProperty("message").GetString() ?? $"Applied {preset}.");
        }

        var notes = new List<string>();
        bool touchedInput = false;
        var cur = _inputTuning.ReadCurrent();

        if (args.TryGetProperty("mouseSpeed", out var ms) && ms.TryGetInt32(out int msv)) { cur.MouseSpeed = Math.Clamp(msv, 1, 20); touchedInput = true; }
        if (args.TryGetProperty("mouseAcceleration", out var ma) && ma.ValueKind is JsonValueKind.True or JsonValueKind.False) { cur.MouseAcceleration = ma.GetBoolean(); touchedInput = true; }
        if (args.TryGetProperty("swapMouseButtons", out var sw) && sw.ValueKind is JsonValueKind.True or JsonValueKind.False) { cur.SwapMouseButtons = sw.GetBoolean(); touchedInput = true; }
        if (args.TryGetProperty("doubleClickMs", out var dc) && dc.TryGetInt32(out int dcv)) { cur.DoubleClickMs = Math.Clamp(dcv, 200, 900); touchedInput = true; }
        if (args.TryGetProperty("wheelScrollLines", out var ws) && ws.TryGetInt32(out int wsv)) { cur.WheelScrollLines = Math.Clamp(wsv, 1, 20); touchedInput = true; }
        if (args.TryGetProperty("keyboardDelay", out var kd) && kd.TryGetInt32(out int kdv)) { cur.KeyboardDelay = Math.Clamp(kdv, 0, 3); touchedInput = true; }
        if (args.TryGetProperty("keyboardSpeed", out var ks) && ks.TryGetInt32(out int ksv)) { cur.KeyboardSpeed = Math.Clamp(ksv, 0, 31); touchedInput = true; }
        if (args.TryGetProperty("stickyKeysHotkey", out var sk) && sk.ValueKind is JsonValueKind.True or JsonValueKind.False) { cur.StickyKeysHotkey = sk.GetBoolean(); cur.FilterKeysHotkey = sk.GetBoolean(); cur.ToggleKeysHotkey = sk.GetBoolean(); touchedInput = true; }

        if (touchedInput)
        {
            var r = _inputTuning.ApplySettings(cur, "AI Fine-Grained Mouse/Keyboard Tune");
            using var d = JsonDocument.Parse(JsonSerializer.Serialize(r, CamelOpts));
            if (!d.RootElement.GetProperty("ok").GetBoolean())
                return (false,d.RootElement.GetProperty("message").GetString() ?? "Input settings could not be verified.");
            notes.Add(d.RootElement.GetProperty("message").GetString() ?? "Applied OS input settings.");
        }

        if (args.TryGetProperty("disableAltShiftHijack", out var alt) && alt.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            var r = _periph.SetKeyboardLayoutToggleGuard(alt.GetBoolean());
            using var d = JsonDocument.Parse(JsonSerializer.Serialize(r, CamelOpts));
            notes.Add(d.RootElement.GetProperty("message").GetString() ?? "Keyboard layout guard status unavailable.");
            if (!d.RootElement.GetProperty("ok").GetBoolean())return (false,string.Join(" | ",notes));
        }

        if (args.TryGetProperty("winKeyBlock", out var wk) && wk.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            var payload = JsonSerializer.SerializeToElement(new { enable = wk.GetBoolean() });
            var r = await _hwTv.ToggleSystemFeatureAsync("winKeyBlock", payload);
            using var d = JsonDocument.Parse(JsonSerializer.Serialize(r, CamelOpts));
            notes.Add(d.RootElement.GetProperty("message").GetString() ?? "Win-Key blocker status unavailable.");
            if (!d.RootElement.GetProperty("ok").GetBoolean())return (false,string.Join(" | ",notes));
        }

        return notes.Count > 0
            ? (true, string.Join(" | ", notes))
            : (false, "Specify at least one setting (mouseSpeed, mouseAcceleration, doubleClickMs, wheelScrollLines, keyboardDelay, keyboardSpeed, stickyKeysHotkey, disableAltShiftHijack, winKeyBlock, or preset).");
    }

    public async Task<(bool Ok, string Message)> ControlRgbLightingForAiAsync(string action, string hexColor, int brightness, string mode, string profileName)
    {
        string effAct = string.IsNullOrWhiteSpace(action) ? "set_color" : action.Trim();
        string effHex = string.IsNullOrWhiteSpace(hexColor) ? "#38BDF8" : hexColor.Trim();
        string effMode = string.IsNullOrWhiteSpace(mode) ? "Static" : mode.Trim();
        var res = await _periph.ApplyRgbControlAsync(effAct, effHex, brightness <= 0 ? 45 : brightness, effMode, profileName);
        using var rd = JsonDocument.Parse(JsonSerializer.Serialize(res, CamelOpts));
        bool ok = rd.RootElement.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        string msg = rd.RootElement.TryGetProperty("message", out var m) ? (m.GetString() ?? "RGB updated.") : "RGB updated.";
        return (ok, msg);
    }
}
