using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace UltimateControlCenter.Services;

public record ExecResult(int ExitCode, string StdOut, string StdErr, long ElapsedMs)
{
    public bool Ok => ExitCode == 0;
    public string Combined => string.IsNullOrWhiteSpace(StdErr) ? StdOut.Trim() : (StdOut.Trim() + "\n" + StdErr.Trim()).Trim();
}

public record ActivityLogEntry(string Time, string Category, string Title, string Detail, bool IsError);

public sealed partial class ProcessRunner
{
    public static string GameToolsDir => PcProfileManager.Current.GameToolsDir;
    public static string WorkspaceDir => PcProfileManager.Current.WorkspaceDir;
    public static string PsExe => UniversalPlatformResolver.SystemPowerShellExe;
    public static string DwcExe => PcProfileManager.Current.DwcExe;
    public static string LgTvCli => PcProfileManager.Current.LgTvCliExe;
    public static string FfprobeExe => PcProfileManager.Current.FfprobeExe;
    public static string FfmpegExe => PcProfileManager.Current.FfmpegExe;
    public static string YtDlpExe => PcProfileManager.Current.YtDlpExe;
    public static string MpvExe => PcProfileManager.Current.MpvExe;
    public static string VlcExe => PcProfileManager.Current.VlcExe;

    // Global I2C DDC/CI lock for ASUS XG32UCWMG so rapid UI slider/toggle changes never collide on the monitor scalar bus
    private readonly SemaphoreSlim _ddcLock = new(1, 1);
    private DateTime _lastDdcWriteUtc = DateTime.MinValue;

    private readonly ConcurrentQueue<ActivityLogEntry> _logs = new();

    public int LogCount => _logs.Count;

    public static string RedactSecrets(string? input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        string s = SecretKvRegex().Replace(input, "$1$2[REDACTED]");
        s = BearerRegex().Replace(s, "Bearer [REDACTED]");
        s = LongHexSecretRegex().Replace(s, "[REDACTED]");
        return s;
    }

    public static string SanitizeSingleLine(string? input, int maxLen = 180)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        string s = RedactSecrets(input).Replace('\r', ' ').Replace('\n', ' ').Trim();
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        return s.Length > maxLen ? s[..maxLen] + "…" : s;
    }

    public void Log(string category, string title, string detail = "", bool isError = false)
    {
        string safeCat = SanitizeSingleLine(category, 28);
        if (string.IsNullOrEmpty(safeCat)) safeCat = "System";
        string safeTitle = SanitizeSingleLine(title, 180);
        string safeDetail = string.IsNullOrEmpty(detail) ? "" : RedactSecrets(detail.Trim());
        if (safeDetail.Length > 2500) safeDetail = safeDetail[..2500] + "\n…(truncated)";
        _logs.Enqueue(new ActivityLogEntry(DateTime.Now.ToString("HH:mm:ss"), safeCat, safeTitle, safeDetail, isError));
        while (_logs.Count > 500) _logs.TryDequeue(out _);
    }

    public IReadOnlyList<ActivityLogEntry> GetLogs() => _logs.Reverse().ToList();

    public void ClearLogs()
    {
        while (_logs.TryDequeue(out _)) { }
    }

    public async Task<ExecResult> RunProcessAsync(string fileName, IEnumerable<string> args, int timeoutMs = 45000, string? workingDir = null, bool logActivity = false, string? logTitle = null)
    {
        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDir ?? GameToolsDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        var sbLock = new Lock();
        var outSb = new StringBuilder();
        var errSb = new StringBuilder();
        var outClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var errClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) { outClosed.TrySetResult(true); return; }
            lock (sbLock) outSb.AppendLine(e.Data);
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) { errClosed.TrySetResult(true); return; }
            lock (sbLock) errSb.AppendLine(e.Data);
        };

        try
        {
            proc.Start();
            if (UniversalPlatformResolver.IsHeavyComputeWorkerBinary(fileName))
            {
                UniversalPlatformResolver.DisableProcessEcoQosAndBoost(
                    proc,
                    boostAboveNormal: !NativeAutomationWatchersService.IsAnyGameActiveStatic);
            }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await proc.WaitForExitAsync(cts.Token);
                // Drain async redirect callbacks before reading StringBuilders to prevent truncation / races
                await Task.WhenAny(Task.WhenAll(outClosed.Task, errClosed.Task), Task.Delay(750));
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                sw.Stop();
                string outStr, errStr;
                lock (sbLock) { outStr = outSb.ToString(); errStr = errSb.ToString(); }
                var resTimeout = new ExecResult(-1, outStr, $"Timed out after {timeoutMs} ms.\n" + errStr, sw.ElapsedMilliseconds);
                if (logActivity)
                {
                    Log("Process", logTitle ?? Path.GetFileName(fileName), resTimeout.Combined, true);
                    SubsystemFaultBus.RecordMessage("Helper Script", logTitle ?? Path.GetFileName(fileName),
                        $"Process timed out after {timeoutMs} ms.", "warn",
                        "Inspect exact script output in Activity Log or Self-Doctor.", "self_heal_app_caches");
                }
                return resTimeout;
            }

            sw.Stop();
            string finalOut, finalErr;
            lock (sbLock) { finalOut = outSb.ToString(); finalErr = errSb.ToString(); }
            var res = new ExecResult(proc.ExitCode, finalOut, finalErr, sw.ElapsedMilliseconds);
            if (logActivity)
            {
                Log("Process", logTitle ?? Path.GetFileName(fileName), res.Combined, !res.Ok);
                if (!res.Ok)
                {
                    string errSnippet = SanitizeSingleLine(string.IsNullOrWhiteSpace(finalErr) ? finalOut : finalErr, 220);
                    SubsystemFaultBus.RecordMessage("Helper Script", logTitle ?? Path.GetFileName(fileName),
                        $"Exit code {res.ExitCode}: {(string.IsNullOrEmpty(errSnippet) ? "Command failed." : errSnippet)}",
                        "warn", "A helper command returned a non-zero exit code. Review details in Activity Log / Self-Doctor.", "");
                }
            }
            return res;
        }
        catch (Exception ex)
        {
            sw.Stop();
            if (logActivity)
            {
                Log("Process", logTitle ?? Path.GetFileName(fileName), ex.Message, true);
                SubsystemFaultBus.Record("Helper Script", logTitle ?? Path.GetFileName(fileName), ex, "warn",
                    "Could not start helper executable/script. Verify companion binary path in System Setup.");
            }
            return new ExecResult(-2, "", ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public static string ResolveScriptPath(string scriptPath)
    {
        if (File.Exists(scriptPath)) return scriptPath;
        string name = Path.GetFileName(scriptPath);
        if (!string.IsNullOrEmpty(name))
        {
            bool isPlaybook = scriptPath.Contains("Playbook", StringComparison.OrdinalIgnoreCase);
            string[] candidates = isPlaybook
                ? new[]
                {
                    Path.Combine(AppContext.BaseDirectory, "scripts", "Playbook", name),
                    Path.Combine(AppContext.BaseDirectory, "scripts", name),
                    Path.Combine(WorkspaceDir, "scripts", "Playbook", name),
                    Path.Combine(WorkspaceDir, "scripts", name)
                }
                : new[]
                {
                    Path.Combine(AppContext.BaseDirectory, "scripts", name),
                    Path.Combine(AppContext.BaseDirectory, "scripts", "Playbook", name),
                    Path.Combine(WorkspaceDir, "scripts", name),
                    Path.Combine(WorkspaceDir, "scripts", "Playbook", name)
                };
            foreach (var c in candidates)
                if (File.Exists(c)) return c;
        }
        return scriptPath;
    }

    public Task<ExecResult> RunPsScriptAsync(string scriptPath, IEnumerable<string>? scriptArgs = null, int timeoutMs = 60000, bool logActivity = true, string? logTitle = null)
    {
        string resolved = ResolveScriptPath(scriptPath);
        var args = new List<string> { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", resolved };
        if (scriptArgs != null) args.AddRange(scriptArgs);
        return RunProcessAsync(PsExe, args, timeoutMs, Path.GetDirectoryName(resolved) ?? GameToolsDir, logActivity, logTitle ?? Path.GetFileName(resolved));
    }

    public async Task<ExecResult> RunPsCommandAsync(string psCode, int timeoutMs = 45000, bool logActivity = false, string? logTitle = null)
    {
        // Use a clean UTF-8 temp .ps1 file instead of base64 -EncodedCommand to avoid AV/AMSI false-positive heuristics!
        string tmpDir = Path.Combine(Path.GetTempPath(), "UCC-Scripts");
        Directory.CreateDirectory(tmpDir);
        string tmpFile = Path.Combine(tmpDir, $"ucc_ps_{Guid.NewGuid():N}.ps1");
        try
        {
            await File.WriteAllTextAsync(tmpFile, psCode ?? "", new UTF8Encoding(false));
            var args = new List<string> { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", tmpFile };
            return await RunProcessAsync(PsExe, args, timeoutMs, GameToolsDir, logActivity, logTitle ?? "PowerShell");
        }
        finally
        {
            try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
        }
    }

    public static string RunPsCommandSync(string psCode, int timeoutMs = 15000)
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "UCC-Scripts");
        Directory.CreateDirectory(tmpDir);
        string tmpFile = Path.Combine(tmpDir, $"ucc_ps_{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(tmpFile, psCode ?? "", new UTF8Encoding(false));
            var captured = Process.RunAndCaptureText(
                PsExe,
                ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", tmpFile],
                TimeSpan.FromMilliseconds(Math.Max(500, timeoutMs)));
            return captured.StandardOutput ?? "";
        }
        catch { return ""; }
        finally
        {
            try { if (File.Exists(tmpFile)) File.Delete(tmpFile); } catch { }
        }
    }

    public static void CleanupStaleTempScripts()
    {
        try
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "UCC-Scripts");
            if (!Directory.Exists(tmpDir)) return;
            var cutoff = DateTime.UtcNow.AddMinutes(-30);
            foreach (var f in Directory.EnumerateFiles(tmpDir, "ucc_ps_*.ps1"))
            {
                try { if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    public void StartElevatedPsScript(string scriptPath, string extraArgs = "")
    {
        string resolved = ResolveScriptPath(scriptPath);
        string argStr = $"-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"{resolved}\" {extraArgs}".Trim();
        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = PsExe,
            Arguments = argStr,
            Verb = "RunAs",
            UseShellExecute = true
        });
        Log("Admin", $"Launched UAC Elevated: {Path.GetFileName(scriptPath)}", argStr);
    }

    /// <summary>
    /// Exception-free .NET 11 kernel liveness check via SafeProcessHandle.TryOpen (zero ArgumentException throws on exited PIDs).
    /// </summary>
    public static bool IsProcessRunningFast(int pid)
    {
        if (pid <= 0) return false;
        if (pid == 4) return true;
        try
        {
            if (!SafeProcessHandle.TryOpen(pid, out SafeProcessHandle? handle))
                return false;

            using (handle)
            {
                if (handle.IsInvalid) return false;
                return !handle.TryWaitForExit(TimeSpan.Zero, out _);
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Protected or elevated live process exists in the kernel table; dead PIDs return false without throwing.
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Lightweight .NET 11 Process.RunAndCaptureTextAsync wrapper for short-lived non-streaming CLI probes.
    /// </summary>
    public static async Task<ExecResult> RunAndCaptureTextFastAsync(
        string fileName,
        IEnumerable<string>? args = null,
        int timeoutMs = 30000,
        string? workingDir = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = !string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir)
                ? workingDir
                : (Directory.Exists(GameToolsDir) ? GameToolsDir : AppContext.BaseDirectory),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (args != null)
        {
            foreach (var a in args) psi.ArgumentList.Add(a);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(250, timeoutMs));
        try
        {
            var captured = await Process.RunAndCaptureTextAsync(psi, timeoutCts.Token);
            sw.Stop();
            return new ExecResult(
                captured.ExitStatus.ExitCode,
                captured.StandardOutput ?? "",
                captured.StandardError ?? "",
                sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new ExecResult(-1, "", $"Timed out after {timeoutMs} ms.", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ExecResult(-2, "", ex.Message, sw.ElapsedMilliseconds);
        }
    }

    public static IReadOnlyList<string> SplitCommandLineArguments(string? rawArgs)
    {
        if (string.IsNullOrWhiteSpace(rawArgs))
            return Array.Empty<string>();

        List<string> tokens = [with(capacity: 6)];
        var cur = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < rawArgs.Length; i++)
        {
            char c = rawArgs[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (cur.Length > 0)
                {
                    tokens.Add(cur.ToString());
                    cur.Clear();
                }
                continue;
            }
            cur.Append(c);
        }
        if (cur.Length > 0)
            tokens.Add(cur.ToString());
        return tokens;
    }

    /// <summary>
    /// Zero-race .NET 11 game launcher using ProcessStartInfo.StartSuspended = true:
    /// applies CPU core affinity mask and priority class before instruction 1 executes, then resumes via SafeHandle.Resume().
    /// </summary>
    public static GameAffinityLaunchOutcome LaunchWithPreInstructionAffinity(
        string exePath,
        IEnumerable<string>? args = null,
        string? workingDir = null,
        nint? cpuAffinityMask = null,
        ProcessPriorityClass priority = ProcessPriorityClass.Normal)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return new AffinityNotRequestedOrLauncherStub(0, "", "Empty executable path");

        string resolvedWorkDir = !string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir)
            ? workingDir
            : (File.Exists(exePath) ? (Path.GetDirectoryName(exePath) ?? GameToolsDir) : GameToolsDir);

        bool isDirectExe = File.Exists(exePath)
            && exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !exePath.Contains("://", StringComparison.Ordinal);

        if (!isDirectExe)
        {
            string joinedArgs = args != null ? string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)) : "";
            using var shellProc = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = joinedArgs,
                WorkingDirectory = Directory.Exists(resolvedWorkDir) ? resolvedWorkDir : "",
                UseShellExecute = true
            });
            return new AffinityNotRequestedOrLauncherStub(shellProc?.Id ?? 0, Path.GetFileName(exePath), "Shell or protocol launcher target");
        }

        bool wantPreInstructionTuning = (cpuAffinityMask.HasValue && cpuAffinityMask.Value != 0)
            || priority != ProcessPriorityClass.Normal;

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = resolvedWorkDir,
            UseShellExecute = false,
            StartSuspended = wantPreInstructionTuning
        };
        if (args != null)
        {
            foreach (var a in args)
            {
                if (!string.IsNullOrEmpty(a))
                    psi.ArgumentList.Add(a);
            }
        }

        string exeName = Path.GetFileName(exePath);

        if (wantPreInstructionTuning)
        {
            try
            {
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    bool resumed = false;
                    try
                    {
                        nint effectiveMask = 0;
                        if (cpuAffinityMask.HasValue && cpuAffinityMask.Value != 0)
                        {
                            proc.ProcessorAffinity = cpuAffinityMask.Value;
                            effectiveMask = cpuAffinityMask.Value;
                        }
                        else
                        {
                            try { effectiveMask = proc.ProcessorAffinity; } catch { effectiveMask = 0; }
                        }

                        if (priority != ProcessPriorityClass.Normal)
                        {
                            proc.PriorityClass = priority;
                        }

                        proc.SafeHandle.Resume();
                        resumed = true;
                        return new PreInstructionSuspendedAffinityApplied(proc.Id, exeName, effectiveMask, priority);
                    }
                    finally
                    {
                        if (!resumed)
                        {
                            try { proc.SafeHandle.Resume(); }
                            catch { try { proc.Kill(); } catch { } }
                        }
                    }
                }
            }
            catch
            {
                // Graceful fallback to standard Process.Start below (e.g. manifest requiring UAC shell elevation)
            }
        }

        try
        {
            psi.StartSuspended = false;
            using var fallbackProc = Process.Start(psi);
            if (fallbackProc != null)
            {
                if (!wantPreInstructionTuning)
                    return new AffinityNotRequestedOrLauncherStub(fallbackProc.Id, exeName, "No custom pre-instruction affinity or priority requested");

                nint? appliedPostMask = null;
                var appliedPostPri = ProcessPriorityClass.Normal;
                try
                {
                    if (cpuAffinityMask.HasValue && cpuAffinityMask.Value != 0)
                    {
                        fallbackProc.ProcessorAffinity = cpuAffinityMask.Value;
                        appliedPostMask = cpuAffinityMask.Value;
                    }
                }
                catch { }
                try
                {
                    if (priority != ProcessPriorityClass.Normal)
                    {
                        fallbackProc.PriorityClass = priority;
                        appliedPostPri = priority;
                    }
                }
                catch { }
                return new PostLaunchAffinityApplied(fallbackProc.Id, exeName, appliedPostMask, appliedPostPri);
            }
        }
        catch
        {
            string joinedArgs = args != null ? string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)) : "";
            using var shellFallback = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = joinedArgs,
                WorkingDirectory = resolvedWorkDir,
                UseShellExecute = true
            });
            return new AffinityNotRequestedOrLauncherStub(shellFallback?.Id ?? 0, exeName, "Launched via ShellExecute fallback");
        }

        return new AffinityNotRequestedOrLauncherStub(0, exeName, "Process creation returned no handle");
    }

    public GameAffinityLaunchOutcome LaunchDetachedWithPreInstructionAffinity(
        string exePath,
        string rawArguments = "",
        string? workingDir = null,
        nint? cpuAffinityMask = null,
        ProcessPriorityClass priority = ProcessPriorityClass.Normal)
    {
        var parsedArgs = SplitCommandLineArguments(rawArguments);
        var outcome = LaunchWithPreInstructionAffinity(exePath, parsedArgs, workingDir, cpuAffinityMask, priority);
        Log("Launch", CSharp15DomainUnionFormatters.FormatAffinityLaunchOutcome(outcome), rawArguments);
        return outcome;
    }

    public void LaunchDetached(string fileName, string arguments = "", string? workingDir = null)
    {
        using var _ = Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDir ?? (File.Exists(fileName) ? Path.GetDirectoryName(fileName)! : GameToolsDir),
            UseShellExecute = true
        });
        Log("Launch", $"Opened {Path.GetFileName(fileName)}", arguments);
    }

    public async Task<int?> GetOledDdcAsync(string property)
    {
        if (!File.Exists(DwcExe)) return null;
        await _ddcLock.WaitAsync();
        try
        {
            var waitSinceWrite = DateTime.UtcNow - _lastDdcWriteUtc;
            if (waitSinceWrite.TotalMilliseconds < 250)
                await Task.Delay(250 - (int)waitSinceWrite.TotalMilliseconds);

            var res = await RunProcessAsync(DwcExe, new[] { "get", property }, 6000);
            var m = DdcMonitorValueRx().Match(res.StdOut);
            return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : null;
        }
        finally
        {
            _ddcLock.Release();
        }
    }

    public async Task<bool> SetOledDdcAsync(string property, int value)
    {
        if (!File.Exists(DwcExe)) return false;
        await _ddcLock.WaitAsync();
        try
        {
            var waitSinceWrite = DateTime.UtcNow - _lastDdcWriteUtc;
            if (waitSinceWrite.TotalMilliseconds < 560)
                await Task.Delay(560 - (int)waitSinceWrite.TotalMilliseconds);

            var res = await RunProcessAsync(DwcExe, new[] { "set", property, value.ToString() }, 8000);
            _lastDdcWriteUtc = DateTime.UtcNow;
            Log("OLED DDC", $"XG32UCWMG {property} -> {value}", res.Combined, !res.Ok);
            return res.Ok;
        }
        finally
        {
            _ddcLock.Release();
        }
    }

    [GeneratedRegex(@"(?i)\b(token|api_?key|access_?token|auth(?:orization)?|password|passwd|secret|client_?secret|cookie)\s*([:=])\s*([^&\s;""']+)")]
    private static partial Regex SecretKvRegex();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*")]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"\b[a-fA-F0-9]{32,}\b")]
    private static partial Regex LongHexSecretRegex();

    [GeneratedRegex(@"Monitor\s+\d+:\s*(-?\d+)")]
    private static partial Regex DdcMonitorValueRx();
}
