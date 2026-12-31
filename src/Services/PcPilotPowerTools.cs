using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace UltimateControlCenter.Services;

/// <summary>
/// Implements the 3 configurable Power-User Layer-1 tools for PC Pilot:
/// 1) pilot_recycle_file (safe recoverable Windows Recycle Bin deletion)
/// 2) pilot_registry_set_hkcu (HKCU-only registry write with UnifiedChangeLedger previous-value backup)
/// 3) pilot_run_powershell (validated via ValidatePowerShellCommandSafety + optional native UAC Verb="runas")
/// </summary>
public sealed class PcPilotPowerTools
{
    private static readonly Regex BlockedSecretPathRx = new(
        @"(?i)((?:^|[\\/])\.(?:ssh|aws|gnupg|kube)(?:[\\/]|$)|(?:^|[\\/])\.env(?:\.|$)|(?:^|[\\/])ntuser\.dat(?:\.|$)|(?:^|[\\/])hosts\.yml$|(?:^|[\\/])leveldb(?:[\\/]|$)|Login Data|Local State|Cookies|Web Data|key4\.db|logins\.json|id_rsa|id_ed25519|\.(?:pem|key|p12|pfx|kdbx)$|doppler|credentials\.json)",
        RegexOptions.Compiled);

    private static readonly Regex HardenedAdminBlockRx = new(
        @"(?i)(\b(System32|SysWOW64)\b|reg(?:\.exe)?\s+delete\s+[""']?(?:HKLM|HKEY_LOCAL_MACHINE)\b|Remove-Item[^;\r\n]*(?:HKLM|HKEY_LOCAL_MACHINE|System32|\\Users\\\*)|rmdir\s+/s\s+/q[^;\r\n]*(?:Windows|Users)|wmic\s+shadowcopy\s+delete|(?:^|\s)-e(?:nc(?:odedcommand)?|c)\b|FromBase64String\s*\(|Start-Process[^;\r\n]*-Verb\s+[""']?RunAs)",
        RegexOptions.Compiled);

    public const string ElevatedLauncherTaskName = "UCC_Elevated_Launcher";

    private readonly ProcessRunner _runner;
    private readonly object _adminCacheLock = new();
    private DateTime _adminCacheUtc = DateTime.MinValue;
    private bool _cachedTaskInstalled;
    private string _cachedTaskAction = "";

    public PcPilotPowerTools(ProcessRunner runner)
    {
        _runner = runner;
    }

    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    internal static bool ShouldUseRunAsVerb(bool requestedElevated, bool alreadyElevated)
        => requestedElevated && !alreadyElevated;

    internal static string BuildElevatedTaskRegistrationScript(string taskName, string exePath)
    {
        string safeTask = (taskName ?? ElevatedLauncherTaskName).Replace("'", "''");
        string safeExe = (exePath ?? "").Replace("'", "''");
        return string.Join("\r\n", new[]
        {
            "$ErrorActionPreference = 'Stop'",
            $"$taskName = '{safeTask}'",
            $"$exePath = '{safeExe}'",
            "$action = New-ScheduledTaskAction -Execute $exePath -Argument '--wait-existing-exit'",
            "$principal = New-ScheduledTaskPrincipal -UserId \"$env:USERDOMAIN\\$env:USERNAME\" -LogonType Interactive -RunLevel Highest",
            "$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)",
            "Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Settings $settings -Force | Out-Null",
            "Write-Output 'TASK_INSTALLED_OK'"
        });
    }

    internal static bool DoesTaskActionMatchCurrentExe(string? taskActionLine, string? currentExePath)
    {
        if (string.IsNullOrWhiteSpace(taskActionLine) || string.IsNullOrWhiteSpace(currentExePath))
            return false;
        string expected = Path.GetFullPath(currentExePath.Trim().Trim('"'));
        string trimmed = taskActionLine.Trim();
        string extracted;
        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            int endQ = trimmed.IndexOf('"', 1);
            extracted = endQ > 1 ? trimmed[1..endQ] : trimmed.Trim('"');
        }
        else
        {
            int sp = trimmed.IndexOf(' ');
            extracted = sp > 0 ? trimmed[..sp] : trimmed;
        }
        try
        {
            return string.Equals(Path.GetFullPath(extracted), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    internal static (bool Safe, string Reason) ValidatePilotPowerShellSafety(string? command)
    {
        var (baseSafe, baseWhy) = AiOsAndDeviceControlService.ValidatePowerShellCommandSafety(command);
        if (!baseSafe) return (false, baseWhy);
        if (HardenedAdminBlockRx.IsMatch(command ?? ""))
            return (false, "Blocked by Admin Safety Floor: system-directory wipe, quoted HKLM deletion, shadow-copy deletion, nested encoded payloads, and nested RunAs elevation are refused.");
        return (true, "Passed PC Pilot PowerShell Safety Floor.");
    }

    internal static string BuildElevatedWrapperScript(string command, string tempOutPath)
    {
        string safeOut = (tempOutPath ?? "").Replace("'", "''");
        return string.Join("\r\n", new[]
        {
            "$ErrorActionPreference = 'Stop'",
            "try {",
            "    & {",
            command,
            $"    }} *>&1 | Out-File -FilePath '{safeOut}' -Encoding UTF8",
            "    if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }",
            "    exit 0",
            "} catch {",
            $"    ($_ | Out-String) | Out-File -FilePath '{safeOut}' -Append -Encoding UTF8",
            "    exit 1",
            "}"
        });
    }

    public (bool IsElevated, bool ZeroUacTaskInstalled) GetAdminModeStatus(bool forceRefresh = false)
    {
        bool elevated = IsCurrentProcessElevated();
        lock (_adminCacheLock)
        {
            if (!forceRefresh && (DateTime.UtcNow - _adminCacheUtc).TotalSeconds < 45)
                return (elevated, _cachedTaskInstalled);
        }

        bool taskExists = false;
        string taskAction = "";
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{ElevatedLauncherTaskName}\" /FO LIST /V",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            });
            if (p != null)
            {
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(2000);
                taskExists = p.HasExited && p.ExitCode == 0;
                if (taskExists)
                {
                    foreach (string line in stdout.Split('\n'))
                    {
                        if (line.Contains("Task To Run:", StringComparison.OrdinalIgnoreCase)
                            || line.Contains("Auszuführende Aufgabe:", StringComparison.OrdinalIgnoreCase))
                        {
                            int colon = line.IndexOf(':');
                            if (colon >= 0) taskAction = line[(colon + 1)..].Trim();
                            break;
                        }
                    }
                }
            }
        }
        catch { }

        lock (_adminCacheLock)
        {
            _cachedTaskInstalled = taskExists;
            _cachedTaskAction = taskAction;
            _adminCacheUtc = DateTime.UtcNow;
        }
        return (elevated, taskExists);
    }

    private void InvalidateAdminCache()
    {
        lock (_adminCacheLock) _adminCacheUtc = DateTime.MinValue;
    }

    public async Task<(bool Ok, string Message)> InstallZeroUacAdminTaskAsync(CancellationToken ct = default)
    {
        string exePath = Environment.ProcessPath ?? "";
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, "Could not locate current UltimateControlCenter executable path.");

        string script = BuildElevatedTaskRegistrationScript(ElevatedLauncherTaskName, exePath);
        var res = await RunPowerShellScriptWithOptionalElevationAsync(
            script,
            elevated: true,
            reason: "Install Zero-UAC Elevated Launcher Task",
            ct: ct);

        InvalidateAdminCache();
        var (_, installed) = GetAdminModeStatus(forceRefresh: true);
        bool ok = res.Ok && installed && res.Message.Contains("TASK_INSTALLED_OK", StringComparison.Ordinal);
        return ok
            ? (true, "Installed official Windows Highest-Privilege launcher task (UCC_Elevated_Launcher). Future elevated launches will have zero UAC popups.")
            : (false, $"Failed to verify Zero-UAC launcher task installation: {res.Message}");
    }

    public async Task<(bool Ok, string Message)> RemoveZeroUacAdminTaskAsync(CancellationToken ct = default)
    {
        string script = $"Unregister-ScheduledTask -TaskName '{ElevatedLauncherTaskName}' -Confirm:$false -ErrorAction Stop; Write-Output 'TASK_REMOVED_OK'";
        var res = await RunPowerShellScriptWithOptionalElevationAsync(
            script,
            elevated: true,
            reason: "Remove Zero-UAC Elevated Launcher Task",
            ct: ct);
        InvalidateAdminCache();
        var (_, stillInstalled) = GetAdminModeStatus(forceRefresh: true);
        return !stillInstalled
            ? (true, "Removed Zero-UAC Elevated Launcher Task cleanly.")
            : (false, $"Could not remove Zero-UAC launcher task: {res.Message}");
    }

    public (bool Ok, string Message, bool WillExitCurrent) RelaunchUccElevated()
    {
        if (IsCurrentProcessElevated())
            return (true, "Ultimate Control Center is already running with full Administrator rights.", false);

        string exePath = Environment.ProcessPath ?? "";
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, "Could not resolve current UltimateControlCenter executable.", false);

        var (_, taskInstalled) = GetAdminModeStatus(forceRefresh: true);
        string registeredAction;
        lock (_adminCacheLock) registeredAction = _cachedTaskAction;
        bool taskMatchesCurrentExe = taskInstalled && DoesTaskActionMatchCurrentExe(registeredAction, exePath);

        try
        {
            if (taskMatchesCurrentExe)
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Run /TN \"{ElevatedLauncherTaskName}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (p != null)
                {
                    p.WaitForExit(3000);
                    if (p.HasExited && p.ExitCode == 0)
                    {
                        ScheduleGracefulHandoffExit();
                        return (true, "Relaunching Ultimate Control Center elevated via Zero-UAC task...", true);
                    }
                }
            }

            // Fallback: 1-click native Windows UAC prompt for this session
            var started = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = "--wait-existing-exit",
                UseShellExecute = true,
                Verb = "runas"
            });
            if (started == null)
                return (false, "Failed to start elevated process.", false);

            ScheduleGracefulHandoffExit();
            return (true, "Relaunching Ultimate Control Center as Administrator...", true);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "UAC elevation cancelled by user.", false);
        }
        catch (Exception ex)
        {
            return (false, $"Elevated relaunch failed: {ex.Message}", false);
        }
    }

    private static void ScheduleGracefulHandoffExit()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(350);
            try { System.Windows.Forms.Application.Exit(); } catch { }
            await Task.Delay(1200);
            Environment.Exit(0);
        });
    }

    public static (bool Safe, string NormalizedPath, string Reason) ValidateRecyclePath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return (false, "", "Missing file or directory path.");

        string full;
        try
        {
            full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"')));
        }
        catch (Exception ex)
        {
            return (false, "", $"Invalid path: {ex.Message}");
        }

        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return (false, full, "Refused: cannot recycle a drive root.");

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');
        if (!string.IsNullOrEmpty(userProfile) && string.Equals(full.TrimEnd('\\', '/'), userProfile, StringComparison.OrdinalIgnoreCase))
            return (false, full, "Safety Floor: refusing to recycle the entire user profile root directory.");

        if (UniversalPlatformResolver.IsInsideWindowsSystemDirectory(full))
            return (false, full, "Safety Floor: refusing to delete files inside Windows system directory.");

        string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\', '/');
        string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd('\\', '/');
        bool IsUnderDir(string path, string dir)
            => !string.IsNullOrEmpty(dir)
               && (string.Equals(path.TrimEnd('\\', '/'), dir, StringComparison.OrdinalIgnoreCase)
                   || path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase));

        if (IsUnderDir(full, progFiles) || IsUnderDir(full, progFilesX86))
        {
            return (false, full, "Safety Floor: refusing to recycle files inside Program Files.");
        }

        if (BlockedSecretPathRx.IsMatch(full))
            return (false, full, "Privacy Floor: refusing to access credential, browser-vault, or SSH key paths.");

        return (true, full, "OK");
    }

    public static (bool Safe, string SubKey, string Reason) ValidateHkcuPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return (false, "", "Missing registry path.");

        string cleaned = rawPath.Trim().Trim('"').Replace('/', '\\').TrimStart('\\');
        string upper = cleaned.ToUpperInvariant();

        if (upper.StartsWith(@"HKLM\", StringComparison.Ordinal)
            || upper.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.Ordinal)
            || upper.StartsWith(@"HKCR\", StringComparison.Ordinal)
            || upper.StartsWith(@"HKEY_CLASSES_ROOT\", StringComparison.Ordinal)
            || upper.StartsWith(@"HKU\", StringComparison.Ordinal)
            || upper.StartsWith(@"HKEY_USERS\", StringComparison.Ordinal)
            || upper.StartsWith(@"HKCC\", StringComparison.Ordinal)
            || upper.StartsWith(@"HKEY_CURRENT_CONFIG\", StringComparison.Ordinal))
        {
            return (false, "", "Safety Floor: only HKCU (HKEY_CURRENT_USER) registry paths are permitted.");
        }

        string subKey = cleaned;
        if (upper.StartsWith(@"HKCU\", StringComparison.Ordinal))
            subKey = cleaned[5..];
        else if (upper.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.Ordinal))
            subKey = cleaned[18..];

        subKey = subKey.TrimStart('\\');
        if (string.IsNullOrWhiteSpace(subKey))
            return (false, "", "Registry subkey path under HKCU cannot be empty.");

        if (subKey.Contains("..", StringComparison.Ordinal))
            return (false, "", "Invalid registry path traversal segment.");

        // Protect Windows startup Run/RunOnce/StartupApproved/Winlogon/Policies & protocol/shell Software\Classes keys
        string[] blockedHkcuPrefixes =
        {
            @"Software\Microsoft\Windows\CurrentVersion\Policies",
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
            @"Software\Microsoft\Windows\CurrentVersion\RunServices",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved",
            @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon",
            @"Software\Classes"
        };
        foreach (string prefix in blockedHkcuPrefixes)
        {
            if (subKey.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                || subKey.StartsWith(prefix + @"\", StringComparison.OrdinalIgnoreCase))
                return (false, "", $"Safety Floor: refusing to modify protected Windows persistence/handler key '{prefix}'.");
        }

        return (true, subKey, "OK");
    }

    public async Task<(bool Ok, string Message)> ExecutePowerToolAsync(
        string toolName,
        Dictionary<string, JsonElement> args,
        PcPilotConfig cfg,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        string tool = (toolName ?? "").Trim().ToLowerInvariant();

        return tool switch
        {
            "pilot_recycle_file" => ExecuteRecycleFile(args),
            "pilot_registry_set_hkcu" => ExecuteRegistrySetHkcu(args),
            "pilot_run_powershell" => await ExecutePowerShellAsync(args, cfg, ct),
            _ => (false, $"Unknown power tool '{toolName}'.")
        };
    }

    private static (bool Ok, string Message) ExecuteRecycleFile(Dictionary<string, JsonElement> args)
    {
        string rawPath = GetStringArg(args, "path");
        var (safe, fullPath, reason) = ValidateRecyclePath(rawPath);
        if (!safe) return (false, reason);

        try
        {
            if (File.Exists(fullPath))
            {
                FileSystem.DeleteFile(fullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                UnifiedChangeLedger.RecordChange("PC Pilot Recycle", Path.GetFileName(fullPath), fullPath, "Moved to Windows Recycle Bin");
                return (true, $"Moved file '{fullPath}' to Windows Recycle Bin.");
            }
            if (Directory.Exists(fullPath))
            {
                FileSystem.DeleteDirectory(fullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                UnifiedChangeLedger.RecordChange("PC Pilot Recycle", Path.GetFileName(fullPath), fullPath, "Moved folder to Windows Recycle Bin");
                return (true, $"Moved directory '{fullPath}' to Windows Recycle Bin.");
            }
            return (false, $"Path not found: '{fullPath}'.");
        }
        catch (Exception ex)
        {
            return (false, $"Recycle failed: {ex.Message}");
        }
    }

    private static (bool Ok, string Message) ExecuteRegistrySetHkcu(Dictionary<string, JsonElement> args)
    {
        string rawPath = GetStringArg(args, "path");
        string name = GetStringArg(args, "name");
        string rawVal = GetStringArg(args, "value");
        string kindStr = GetStringArg(args, "valueKind");

        var (safe, subKey, reason) = ValidateHkcuPath(rawPath);
        if (!safe) return (false, reason);

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            if (key == null) return (false, $"Could not open or create HKCU\\{subKey}.");

            object? rawPrev = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            bool prevExisted = rawPrev != null;
            string prevKind = prevExisted ? key.GetValueKind(name).ToString() : "";
            string before = prevExisted ? (rawPrev?.ToString() ?? "") : "<unset>";
            RegistryValueKind kind = kindStr.Trim().ToLowerInvariant() switch
            {
                "dword" => RegistryValueKind.DWord,
                "qword" => RegistryValueKind.QWord,
                "expandstring" => RegistryValueKind.ExpandString,
                _ => RegistryValueKind.String
            };

            object typedValue = kind switch
            {
                RegistryValueKind.DWord => int.TryParse(rawVal, out int dv) ? dv : throw new FormatException($"Invalid DWord value '{rawVal}'."),
                RegistryValueKind.QWord => long.TryParse(rawVal, out long qv) ? qv : throw new FormatException($"Invalid QWord value '{rawVal}'."),
                _ => rawVal
            };

            key.SetValue(name, typedValue, kind);
            var revertParams = new Dictionary<string, string>
            {
                ["subKey"] = subKey,
                ["name"] = name,
                ["existed"] = prevExisted ? "true" : "false",
                ["prevKind"] = prevKind,
                ["prevValue"] = prevExisted ? before : ""
            };
            UnifiedChangeLedger.RecordChange("PC Pilot Registry", $@"HKCU\{subKey} -> {name}", before, $"{rawVal} ({kind})", "pilot_registry_restore", revertParams);
            return (true, $@"Updated HKCU\{subKey} [{name}] = {rawVal} ({kind}). Previous value saved in Change Ledger.");
        }
        catch (Exception ex)
        {
            return (false, $"Registry write failed: {ex.Message}");
        }
    }

    public static (bool Ok, string Message) RestoreHkcuRegistryFromLedger(Dictionary<string, string>? revertParams)
    {
        if (revertParams == null || !revertParams.TryGetValue("subKey", out string? subKey) || string.IsNullOrWhiteSpace(subKey))
            return (false, "Missing HKCU registry revert parameters.");

        var (safe, cleanSubKey, why) = ValidateHkcuPath($@"HKCU\{subKey}");
        if (!safe) return (false, why);

        string name = revertParams.TryGetValue("name", out string? n) ? (n ?? "") : "";
        bool existed = revertParams.TryGetValue("existed", out string? ex) && ex.Equals("true", StringComparison.OrdinalIgnoreCase);
        string prevKindStr = revertParams.TryGetValue("prevKind", out string? pk) ? (pk ?? "") : "";
        string prevVal = revertParams.TryGetValue("prevValue", out string? pv) ? (pv ?? "") : "";

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(cleanSubKey, writable: true);
            if (key == null) return (true, $@"HKCU\{cleanSubKey} no longer exists (nothing to restore).");

            if (!existed)
            {
                key.DeleteValue(name, throwOnMissingValue: false);
                return (true, $@"Removed HKCU\{cleanSubKey} [{name}] (restored to unset state).");
            }

            RegistryValueKind kind = Enum.TryParse<RegistryValueKind>(prevKindStr, true, out var parsed)
                ? parsed
                : RegistryValueKind.String;
            object typedValue = kind switch
            {
                RegistryValueKind.DWord => int.TryParse(prevVal, out int dv) ? dv : 0,
                RegistryValueKind.QWord => long.TryParse(prevVal, out long qv) ? qv : 0L,
                _ => prevVal
            };
            key.SetValue(name, typedValue, kind);
            return (true, $@"Restored HKCU\{cleanSubKey} [{name}] = {prevVal} ({kind}).");
        }
        catch (Exception ex2)
        {
            return (false, $"Registry revert failed: {ex2.Message}");
        }
    }

    private async Task<(bool Ok, string Message)> ExecutePowerShellAsync(
        Dictionary<string, JsonElement> args,
        PcPilotConfig cfg,
        CancellationToken ct)
    {
        string command = GetStringArg(args, "command");
        string reason = GetStringArg(args, "reason");
        bool elevated = GetBoolArg(args, "elevated");

        var (safe, why) = ValidatePilotPowerShellSafety(command);
        if (!safe) return (false, why);

        if (elevated && !cfg.AllowElevatedRunAsPowerShell)
            return (false, "Blocked: elevated UAC PowerShell is disabled in PC Pilot settings.");

        FlightRecorder.RecordEvent("System", "PcPilotPowerShell", $"{reason}: {ProcessRunner.SanitizeSingleLine(command, 140)}", "driver-change");

        return await RunPowerShellScriptWithOptionalElevationAsync(
            command,
            elevated: elevated,
            reason: string.IsNullOrWhiteSpace(reason) ? "Automation Step" : reason,
            ct: ct);
    }

    private async Task<(bool Ok, string Message)> RunPowerShellScriptWithOptionalElevationAsync(
        string command,
        bool elevated,
        string reason,
        CancellationToken ct)
    {
        bool alreadyElevated = IsCurrentProcessElevated();
        if (!ShouldUseRunAsVerb(elevated, alreadyElevated))
        {
            var res = await _runner.RunPsCommandAsync(command, 45000, true, $"PC Pilot PowerShell: {reason}");
            string combined = ProcessRunner.RedactSecrets(res.Combined);
            if (combined.Length > 2400) combined = combined[..2400] + "\n…(truncated)";
            string scopeTag = alreadyElevated ? "PC Pilot Admin PowerShell" : "PC Pilot PowerShell";
            UnifiedChangeLedger.RecordChange(scopeTag, reason, "Before Command", $"Exit {res.ExitCode}: {ProcessRunner.SanitizeSingleLine(command, 120)}");
            return (res.Ok, $"Exit Code {res.ExitCode} ({res.ElapsedMs} ms{(alreadyElevated ? ", inherited Admin — 0 UAC" : "")}):\n{(string.IsNullOrWhiteSpace(combined) ? "(No output)" : combined)}");
        }

        // Elevated execution via clean UTF-8 temp .ps1 file + native Windows UAC Verb="runas" (NEVER -EncodedCommand!)
        string id = Guid.NewGuid().ToString("N")[..10];
        string tempPs1 = Path.Combine(Path.GetTempPath(), $"ucc-pilot-uac-{id}.ps1");
        string tempOut = Path.Combine(Path.GetTempPath(), $"ucc-pilot-uac-{id}.log");
        try
        {
            string wrapped = BuildElevatedWrapperScript(command, tempOut);
            await File.WriteAllTextAsync(tempPs1, wrapped, new UTF8Encoding(false), ct);

            var psi = new ProcessStartInfo
            {
                FileName = UniversalPlatformResolver.SystemPowerShellExe,
                Arguments = $"-NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{tempPs1}\"",
                UseShellExecute = true,
                Verb = "runas"
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return (false, "Could not start elevated PowerShell process.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            string output = File.Exists(tempOut)
                ? ProcessRunner.RedactSecrets(await File.ReadAllTextAsync(tempOut, ct))
                : "";
            if (output.Length > 2400) output = output[..2400] + "\n…(truncated)";

            UnifiedChangeLedger.RecordChange("PC Pilot Elevated PowerShell", reason, "Before Command", $"Exit {proc.ExitCode}: {ProcessRunner.SanitizeSingleLine(command, 120)}");
            return (proc.ExitCode == 0, $"Elevated Exit Code {proc.ExitCode}:\n{(string.IsNullOrWhiteSpace(output) ? "(No output)" : output)}");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Elevated PowerShell cancelled at Windows UAC prompt by user.");
        }
        catch (Exception ex)
        {
            return (false, $"Elevated PowerShell error: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tempPs1)) File.Delete(tempPs1); } catch { }
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
        }
    }

    private static string GetStringArg(Dictionary<string, JsonElement> args, string key)
    {
        if (!args.TryGetValue(key, out var el)) return "";
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? "",
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => el.ToString(),
            _ => ""
        };
    }

    private static bool GetBoolArg(Dictionary<string, JsonElement> args, string key)
    {
        if (!args.TryGetValue(key, out var el)) return false;
        if (el.ValueKind == JsonValueKind.True) return true;
        if (el.ValueKind == JsonValueKind.String)
            return el.GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;
        return false;
    }
}
