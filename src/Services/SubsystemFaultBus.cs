using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace UltimateControlCenter.Services;

public sealed class RuntimeFaultRecord
{
    public string Id { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public long LastSeenUtcTicks { get; set; }
    public string Subsystem { get; set; } = "";
    public string Operation { get; set; } = "";
    public string Severity { get; set; } = "warn"; // critical | warn
    public string ExceptionType { get; set; } = "";
    public string Message { get; set; } = "";
    public string StackSnippet { get; set; } = "";
    public string Hint { get; set; } = "";
    public string AutoFixAction { get; set; } = "";
    public int Count { get; set; } = 1;
    public bool Resolved { get; set; }
    public string ResolvedNote { get; set; } = "";
}

public sealed class AutoHealRecord
{
    public string Id { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public string Subsystem { get; set; } = "";
    public string Operation { get; set; } = "";
    public string Message { get; set; } = "";
}

/// <summary>
/// Central zero-dependency runtime fault bus + global exception trap.
/// Replaces silent catch{} blocks so background threads, audio engines, overlays,
/// watchers, hotkeys, and hardware adapters never fail invisibly.
/// </summary>
public static class SubsystemFaultBus
{
    private static readonly Lock LockObj = new();
    private static readonly List<RuntimeFaultRecord> Faults = new();
    private static readonly List<AutoHealRecord> AutoHeals = new();
    private static readonly ConcurrentDictionary<string, string> DedupIndex = new(StringComparer.OrdinalIgnoreCase);

    private static int _trapsInstalled;
    private static long _totalRecorded;
    private static long _totalAutoHealed;

    public static event Action<RuntimeFaultRecord>? OnFaultRecorded;
    public static event Action<AutoHealRecord>? OnAutoHealRecorded;

    private static readonly Regex UsersPathRx = new(@"(?i)([A-Z]:\\Users\\)([^\\/\r\n""']+)", RegexOptions.Compiled);
    private static readonly Regex TokenRx = new(@"(?i)(token|apikey|api_key|authorization|bearer|secret|password)\s*[=:]\s*([^\s&"",;]+)", RegexOptions.Compiled);

    public static bool IsBenignCancellationOrAbortedSocket(Exception? ex)
    {
        var cur = ex;
        int depth = 0;
        while (cur != null && depth++ < 8)
        {
            if (cur is OperationCanceledException or ObjectDisposedException)
                return true;
            if (cur is System.Net.Sockets.SocketException sock
                && sock.SocketErrorCode is System.Net.Sockets.SocketError.OperationAborted
                    or System.Net.Sockets.SocketError.ConnectionAborted
                    or System.Net.Sockets.SocketError.Interrupted)
            {
                return true;
            }
            cur = cur.InnerException;
        }
        return false;
    }

    public static void InstallGlobalTraps()
    {
        if (Interlocked.Exchange(ref _trapsInstalled, 1) != 0) return;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown AppDomain unhandled exception");
            Record("Process Runtime", "AppDomain.UnhandledException", ex, "critical",
                "An unhandled exception escaped on a worker thread. Review stack trace in Self-Doctor.", "self_heal_app_caches");
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try { e.SetObserved(); } catch { }
            var flat = e.Exception?.Flatten();
            if (flat != null && flat.InnerExceptions.Count > 0 && flat.InnerExceptions.All(IsBenignCancellationOrAbortedSocket))
                return;
            var inner = flat?.InnerExceptions.FirstOrDefault(ex => !IsBenignCancellationOrAbortedSocket(ex))
                        ?? flat?.InnerExceptions.FirstOrDefault()
                        ?? (Exception?)e.Exception
                        ?? new Exception("Unobserved Task exception");
            if (IsBenignCancellationOrAbortedSocket(inner))
                return;
            Record("Background Task", "TaskScheduler.UnobservedTaskException", inner, "warn",
                "A background Task threw an unhandled exception (safely observed so the app stayed online).", "self_heal_app_caches");
        };

        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) =>
            {
                Record("WinForms UI", "Application.ThreadException", e.Exception, "critical",
                    "A Windows desktop UI/overlay thread threw an unhandled exception.", "self_heal_app_caches");
            };
        }
        catch
        {
            // Headless / test host without WinForms loop initialized yet
        }
    }

    public static RuntimeFaultRecord Record(
        string subsystem,
        string operation,
        Exception ex,
        string severity = "warn",
        string hint = "",
        string autoFixAction = "")
    {
        string exType = ex.GetType().Name;
        string msg = string.IsNullOrWhiteSpace(ex.Message) ? exType : ex.Message.Trim();
        string stack = ExtractShortStack(ex);
        return RecordCore(subsystem, operation, severity, exType, msg, stack, hint, autoFixAction);
    }

    public static RuntimeFaultRecord RecordMessage(
        string subsystem,
        string operation,
        string message,
        string severity = "warn",
        string hint = "",
        string autoFixAction = "")
    {
        return RecordCore(subsystem, operation, severity, "RuntimeDiagnostic", message?.Trim() ?? "Unknown fault", "", hint, autoFixAction);
    }

    private static RuntimeFaultRecord RecordCore(
        string subsystem,
        string operation,
        string severity,
        string exType,
        string message,
        string stackSnippet,
        string hint,
        string autoFixAction)
    {
        string sub = string.IsNullOrWhiteSpace(subsystem) ? "Core" : subsystem.Trim();
        string op = string.IsNullOrWhiteSpace(operation) ? "Operation" : operation.Trim();
        string sev = string.Equals(severity, "critical", StringComparison.OrdinalIgnoreCase) ? "critical" : "warn";
        string msg = message.Length > 340 ? message[..340] + "…" : message;
        long nowTicks = DateTime.UtcNow.Ticks;
        string nowStr = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        string dedupKey = $"{sub}|{op}|{exType}|{msg}";

        RuntimeFaultRecord result;
        bool isNewOrEscalated = false;

        lock (LockObj)
        {
            Interlocked.Increment(ref _totalRecorded);

            RuntimeFaultRecord? existing = null;
            if (DedupIndex.TryGetValue(dedupKey, out var existingId))
                existing = Faults.FirstOrDefault(f => f.Id == existingId);

            if (existing != null && !existing.Resolved && (nowTicks - existing.LastSeenUtcTicks) < TimeSpan.FromMinutes(10).Ticks)
            {
                existing.Count++;
                existing.Timestamp = nowStr;
                existing.LastSeenUtcTicks = nowTicks;
                if (sev == "critical" && existing.Severity != "critical")
                {
                    existing.Severity = "critical";
                    isNewOrEscalated = true;
                }
                result = existing;
            }
            else
            {
                result = new RuntimeFaultRecord
                {
                    Id = Guid.NewGuid().ToString("N")[..10],
                    Timestamp = nowStr,
                    LastSeenUtcTicks = nowTicks,
                    Subsystem = sub,
                    Operation = op,
                    Severity = sev,
                    ExceptionType = exType,
                    Message = msg,
                    StackSnippet = stackSnippet,
                    Hint = hint ?? "",
                    AutoFixAction = autoFixAction ?? "",
                    Count = 1,
                    Resolved = false
                };
                Faults.Insert(0, result);
                DedupIndex[dedupKey] = result.Id;
                isNewOrEscalated = true;

                while (Faults.Count > 120)
                    Faults.RemoveAt(Faults.Count - 1);
            }
        }

        if (isNewOrEscalated)
        {
            try { OnFaultRecorded?.Invoke(result); } catch { }
        }
        return result;
    }

    public static AutoHealRecord RecordAutoHeal(string subsystem, string operation, string message)
    {
        var rec = new AutoHealRecord
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Subsystem = string.IsNullOrWhiteSpace(subsystem) ? "Watchdog" : subsystem.Trim(),
            Operation = string.IsNullOrWhiteSpace(operation) ? "AutoHeal" : operation.Trim(),
            Message = message?.Trim() ?? ""
        };
        lock (LockObj)
        {
            Interlocked.Increment(ref _totalAutoHealed);
            AutoHeals.Insert(0, rec);
            while (AutoHeals.Count > 60)
                AutoHeals.RemoveAt(AutoHeals.Count - 1);
        }
        try { OnAutoHealRecorded?.Invoke(rec); } catch { }
        return rec;
    }

    public static int ResolveBySubsystem(string subsystem, string? operation = null, string resolvedNote = "Verified healthy by live self-test")
    {
        int resolved = 0;
        lock (LockObj)
        {
            foreach (var f in Faults)
            {
                if (f.Resolved) continue;
                if (!f.Subsystem.Equals(subsystem, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(operation) && !f.Operation.Equals(operation, StringComparison.OrdinalIgnoreCase)) continue;
                f.Resolved = true;
                f.ResolvedNote = resolvedNote;
                resolved++;
            }
        }
        return resolved;
    }

    public static bool ResolveById(string id, string resolvedNote = "Marked resolved by user")
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (LockObj)
        {
            var f = Faults.FirstOrDefault(x => x.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (f == null) return false;
            f.Resolved = true;
            f.ResolvedNote = resolvedNote;
            return true;
        }
    }

    public static bool DismissById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (LockObj)
        {
            int removed = Faults.RemoveAll(x => x.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                foreach (var kv in DedupIndex.Where(kv => kv.Value.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase)).ToList())
                    DedupIndex.TryRemove(kv.Key, out _);
            }
            return removed > 0;
        }
    }

    public static void ClearAll(bool unresolvedToo = true)
    {
        lock (LockObj)
        {
            if (unresolvedToo)
            {
                Faults.Clear();
                DedupIndex.Clear();
            }
            else
            {
                Faults.RemoveAll(f => f.Resolved);
            }
        }
    }

    public static int GetUnresolvedCount(bool criticalOnly = false)
    {
        lock (LockObj)
        {
            return Faults.Count(f => !f.Resolved && (!criticalOnly || f.Severity == "critical"));
        }
    }

    public static List<RuntimeFaultRecord> GetUnresolvedSnapshot()
    {
        lock (LockObj)
        {
            return Faults.Where(f => !f.Resolved).Select(CloneFault).ToList();
        }
    }

    public static object GetSnapshot(bool includeResolved = true, bool sanitize = false)
    {
        lock (LockObj)
        {
            var items = (includeResolved ? Faults : Faults.Where(f => !f.Resolved))
                .Select(f => sanitize ? SanitizeFault(f) : CloneFault(f))
                .ToList();
            var heals = AutoHeals
                .Select(h => sanitize
                    ? new AutoHealRecord { Id = h.Id, Timestamp = h.Timestamp, Subsystem = h.Subsystem, Operation = h.Operation, Message = SanitizeText(h.Message) }
                    : new AutoHealRecord { Id = h.Id, Timestamp = h.Timestamp, Subsystem = h.Subsystem, Operation = h.Operation, Message = h.Message })
                .ToList();

            int unresolved = Faults.Count(f => !f.Resolved);
            int critical = Faults.Count(f => !f.Resolved && f.Severity == "critical");

            return new
            {
                ok = true,
                trapsInstalled = Volatile.Read(ref _trapsInstalled) == 1,
                unresolvedCount = unresolved,
                criticalCount = critical,
                totalRecorded = Interlocked.Read(ref _totalRecorded),
                totalAutoHealed = Interlocked.Read(ref _totalAutoHealed),
                faults = items,
                autoHeals = heals
            };
        }
    }

    public static string SanitizeText(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        string s = raw;
        s = UsersPathRx.Replace(s, "$1<USER>");
        string user = Environment.UserName ?? "";
        if (user.Length >= 2)
            s = Regex.Replace(s, Regex.Escape(user), "<USER>", RegexOptions.IgnoreCase);
        string machine = Environment.MachineName ?? "";
        if (machine.Length >= 3)
            s = Regex.Replace(s, Regex.Escape(machine), "<PC>", RegexOptions.IgnoreCase);
        s = TokenRx.Replace(s, "$1=<REDACTED>");
        return s;
    }

    private static RuntimeFaultRecord CloneFault(RuntimeFaultRecord f) => new()
    {
        Id = f.Id,
        Timestamp = f.Timestamp,
        LastSeenUtcTicks = f.LastSeenUtcTicks,
        Subsystem = f.Subsystem,
        Operation = f.Operation,
        Severity = f.Severity,
        ExceptionType = f.ExceptionType,
        Message = f.Message,
        StackSnippet = f.StackSnippet,
        Hint = f.Hint,
        AutoFixAction = f.AutoFixAction,
        Count = f.Count,
        Resolved = f.Resolved,
        ResolvedNote = f.ResolvedNote
    };

    private static RuntimeFaultRecord SanitizeFault(RuntimeFaultRecord f)
    {
        var c = CloneFault(f);
        c.Message = SanitizeText(c.Message);
        c.StackSnippet = SanitizeText(c.StackSnippet);
        c.Hint = SanitizeText(c.Hint);
        c.ResolvedNote = SanitizeText(c.ResolvedNote);
        return c;
    }

    private static string ExtractShortStack(Exception ex)
    {
        string raw = ex.StackTrace ?? "";
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Take(4);
        string joined = string.Join(" | ", lines);
        return joined.Length > 380 ? joined[..380] + "…" : joined;
    }
}
