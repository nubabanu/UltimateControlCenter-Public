using System.Text;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed class FlightRecorderEvent
{
    public string Id { get; set; } = "";
    public long UnixSec { get; set; }
    public string LocalTime { get; set; } = "";
    public string Category { get; set; } = ""; // GPU | LLM | Game | Display | Audio | Tweak | Repair | System
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public string RiskTag { get; set; } = ""; // "" | high-power | audio-route | display-mode | driver-change | game-mod
}

public sealed class CrashCorrelationResult
{
    public string EventTime { get; set; } = "";
    public string EventSummary { get; set; } = "";
    public string Verdict { get; set; } = "";
    public string SuggestedFixAction { get; set; } = "";
    public string SuggestedFixLabel { get; set; } = "";
    public List<FlightRecorderEvent> PrecedingEvents { get; set; } = new();
}

public sealed class ChangeLedgerEntry
{
    public string Id { get; set; } = "";
    public string Timestamp { get; set; } = "";
    public string Feature { get; set; } = "";
    public string Target { get; set; } = "";
    public string BeforeValue { get; set; } = "";
    public string AfterValue { get; set; } = "";
    public string RevertAction { get; set; } = "";
    public Dictionary<string, string> RevertParams { get; set; } = new();
    public bool Reverted { get; set; }
    public string RevertedAt { get; set; } = "";
}

/// <summary>
/// Rolling 7-day lightweight Black-Box Flight Recorder (ControlCenter\flight-recorder.jsonl).
/// Records major hardware/GPU/LLM/Audio/Display/Game state transitions so any Windows crash,
/// Event 6008 / KP41 reboot, GPU TDR 4101, or WHEA fault is automatically correlated with the
/// exact 90 seconds of PC activity that triggered it — 100% deterministically with zero LLM.
/// </summary>
public static class FlightRecorder
{
    private static readonly Lock LockObj = new();
    private static readonly List<FlightRecorderEvent> Events = new();
    private static bool _loaded;
    private static string FilePath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "flight-recorder.jsonl");

    private static void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            long cutoff = DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeSeconds();
            foreach (var line in File.ReadLines(FilePath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var ev = JsonSerializer.Deserialize<FlightRecorderEvent>(line);
                    if (ev != null && ev.UnixSec >= cutoff)
                        Events.Add(ev);
                }
                catch { }
            }
            if (Events.Count > 1500)
                Events.RemoveRange(0, Events.Count - 1500);
        }
        catch { }
    }

    public static FlightRecorderEvent RecordEvent(string category, string action, string detail, string riskTag = "")
    {
        var ev = new FlightRecorderEvent
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            UnixSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            LocalTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Category = string.IsNullOrWhiteSpace(category) ? "System" : category.Trim(),
            Action = string.IsNullOrWhiteSpace(action) ? "Event" : action.Trim(),
            Detail = ProcessRunner.SanitizeSingleLine(detail, 240),
            RiskTag = riskTag ?? ""
        };

        lock (LockObj)
        {
            EnsureLoadedLocked();
            Events.Add(ev);
            if (Events.Count > 1500)
                Events.RemoveRange(0, Events.Count - 1500);

            if (!PcProfileManager.PortableIsolatedMode)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    string line = JsonSerializer.Serialize(ev) + "\n";
                    File.AppendAllText(FilePath, line, new UTF8Encoding(false));
                }
                catch { }
            }
        }
        return ev;
    }

    public static List<FlightRecorderEvent> GetRecentEvents(int maxCount = 80, bool sanitize = false)
    {
        lock (LockObj)
        {
            EnsureLoadedLocked();
            return Events
                .TakeLast(Math.Clamp(maxCount, 1, 500))
                .Reverse()
                .Select(e => sanitize ? SanitizeEvent(e) : CloneEvent(e))
                .ToList();
        }
    }

    public static CrashCorrelationResult CorrelateAroundTimestamp(DateTime eventLocalTime, string eventSummary, int windowBeforeSec = 90, int windowAfterSec = 15)
    {
        long targetUnix = new DateTimeOffset(eventLocalTime).ToUnixTimeSeconds();
        List<FlightRecorderEvent> nearby;
        lock (LockObj)
        {
            EnsureLoadedLocked();
            nearby = Events
                .Where(e => e.UnixSec >= targetUnix - windowBeforeSec && e.UnixSec <= targetUnix + windowAfterSec)
                .OrderBy(e => e.UnixSec)
                .Select(CloneEvent)
                .ToList();
        }

        string verdict = "";
        string fixAct = "";
        string fixLbl = "";

        bool hasDenseLlm = nearby.Any(e => e.Category.Equals("LLM", StringComparison.OrdinalIgnoreCase) && e.RiskTag == "high-power");
        bool hasGpuOc = nearby.Any(e => e.Category.Equals("GPU", StringComparison.OrdinalIgnoreCase) && e.Detail.Contains("Tuned", StringComparison.OrdinalIgnoreCase));
        var gameEv = nearby.LastOrDefault(e => e.Category.Equals("Game", StringComparison.OrdinalIgnoreCase));
        var dispEv = nearby.LastOrDefault(e => e.Category.Equals("Display", StringComparison.OrdinalIgnoreCase));
        var audEv = nearby.LastOrDefault(e => e.Category.Equals("Audio", StringComparison.OrdinalIgnoreCase));

        if (hasDenseLlm && (eventSummary.Contains("41") || eventSummary.Contains("6008") || eventSummary.Contains("Power")))
        {
            verdict = "Exact match: A large Dense LLM loaded within 90s before this power reset (PSU transient spike risk). Keep Dense-LLM PSU Guard enabled & GPU on Quiet.";
            fixAct = "gpu_safe_quiet";
            fixLbl = "Switch GPU to Safe Quiet Profile";
        }
        else if (hasGpuOc && (eventSummary.Contains("4101") || eventSummary.Contains("TDR") || eventSummary.Contains("WHEA")))
        {
            verdict = "Exact match: GPU switched to Tuned/OC right before this GPU TDR/WHEA reset. Step down GPU clocks/power limit.";
            fixAct = "gpu_safe_and_clear_shaders";
            fixLbl = "Switch GPU to Safe Quiet + Clear Shaders";
        }
        else if (gameEv != null)
        {
            verdict = $"Correlated with game activity '{gameEv.Detail}' ({gameEv.LocalTime}) right before the event. Run 1-Click Game Preflight to check DLLs/configs.";
            fixAct = "run_library_preflight";
            fixLbl = "Run Game Preflight Scanner";
        }
        else if (dispEv != null)
        {
            verdict = $"Correlated with display switch '{dispEv.Detail}' ({dispEv.LocalTime}) right before this event.";
        }
        else if (audEv != null)
        {
            verdict = $"Correlated with audio switch '{audEv.Detail}' ({audEv.LocalTime}) right before this event.";
            fixAct = "auto_heal_eq_apo";
            fixLbl = "Heal Audio & Equalizer APO";
        }
        else if (nearby.Count > 0)
        {
            verdict = $"{nearby.Count} UCC state change(s) occurred in the 90s leading up to this Windows event — inspect the timeline below.";
        }

        return new CrashCorrelationResult
        {
            EventTime = eventLocalTime.ToString("yyyy-MM-dd HH:mm:ss"),
            EventSummary = eventSummary,
            Verdict = verdict,
            SuggestedFixAction = fixAct,
            SuggestedFixLabel = fixLbl,
            PrecedingEvents = nearby
        };
    }

    public static void ClearAllForTest()
    {
        lock (LockObj)
        {
            Events.Clear();
            _loaded = true;
        }
    }

    private static FlightRecorderEvent CloneEvent(FlightRecorderEvent e) => new()
    {
        Id = e.Id, UnixSec = e.UnixSec, LocalTime = e.LocalTime,
        Category = e.Category, Action = e.Action, Detail = e.Detail, RiskTag = e.RiskTag
    };

    private static FlightRecorderEvent SanitizeEvent(FlightRecorderEvent e)
    {
        var c = CloneEvent(e);
        c.Detail = SubsystemFaultBus.SanitizeText(c.Detail);
        return c;
    }
}

/// <summary>
/// Unified Change &amp; Rollback Ledger ("Undo Anything" — ControlCenter\unified-change-ledger.json).
/// Tracks every mutating file, DLL, registry, GPU, audio, or config change UCC performs so the user
/// can inspect exact Before -&gt; After values and revert in 1 click without guesswork.
/// </summary>
public static class UnifiedChangeLedger
{
    private static readonly Lock LockObj = new();
    private static readonly List<ChangeLedgerEntry> Entries = new();
    private static bool _loaded;
    private static string FilePath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "unified-change-ledger.json");
    public static event Action<ChangeLedgerEntry>? OnChangeRecorded;

    private static void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            var loaded = JsonSerializer.Deserialize<List<ChangeLedgerEntry>>(File.ReadAllText(FilePath));
            if (loaded != null) Entries.AddRange(loaded.Take(200));
        }
        catch { }
    }

    private static void SaveLocked()
    {
        if (PcProfileManager.PortableIsolatedMode) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Entries.Take(200).ToList(), UccJson.Indented), new UTF8Encoding(false));
        }
        catch { }
    }

    public static ChangeLedgerEntry RecordChange(
        string feature,
        string target,
        string beforeValue,
        string afterValue,
        string revertAction = "",
        Dictionary<string, string>? revertParams = null)
    {
        var entry = new ChangeLedgerEntry
        {
            Id = Guid.NewGuid().ToString("N")[..10],
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Feature = string.IsNullOrWhiteSpace(feature) ? "System" : feature.Trim(),
            Target = ProcessRunner.SanitizeSingleLine(target, 180),
            BeforeValue = ProcessRunner.SanitizeSingleLine(beforeValue, 160),
            AfterValue = ProcessRunner.SanitizeSingleLine(afterValue, 160),
            RevertAction = revertAction ?? "",
            RevertParams = revertParams != null ? new Dictionary<string, string>(revertParams) : new Dictionary<string, string>(),
            Reverted = false
        };

        lock (LockObj)
        {
            EnsureLoadedLocked();
            Entries.Insert(0, entry);
            while (Entries.Count > 200) Entries.RemoveAt(Entries.Count - 1);
            SaveLocked();
        }
        try { OnChangeRecorded?.Invoke(Clone(entry)); } catch { }
        return entry;
    }

    public static ChangeLedgerEntry? FindById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (LockObj)
        {
            EnsureLoadedLocked();
            var e = Entries.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            return e == null ? null : Clone(e);
        }
    }

    public static void MarkReverted(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        lock (LockObj)
        {
            EnsureLoadedLocked();
            var e = Entries.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (e != null)
            {
                e.Reverted = true;
                e.RevertedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                SaveLocked();
            }
        }
        LiveEventBus.MarkLedgerEventUndone(id);
    }

    public static List<ChangeLedgerEntry> GetEntries(int maxCount = 80, bool sanitize = false)
    {
        lock (LockObj)
        {
            EnsureLoadedLocked();
            return Entries
                .Take(Math.Clamp(maxCount, 1, 200))
                .Select(e => sanitize ? Sanitize(e) : Clone(e))
                .ToList();
        }
    }

    public static void ClearAllForTest()
    {
        lock (LockObj)
        {
            Entries.Clear();
            _loaded = true;
        }
    }

    private static ChangeLedgerEntry Clone(ChangeLedgerEntry e) => new()
    {
        Id = e.Id, Timestamp = e.Timestamp, Feature = e.Feature, Target = e.Target,
        BeforeValue = e.BeforeValue, AfterValue = e.AfterValue,
        RevertAction = e.RevertAction, RevertParams = new Dictionary<string, string>(e.RevertParams),
        Reverted = e.Reverted, RevertedAt = e.RevertedAt
    };

    private static ChangeLedgerEntry Sanitize(ChangeLedgerEntry e)
    {
        var c = Clone(e);
        c.Target = SubsystemFaultBus.SanitizeText(c.Target);
        c.BeforeValue = SubsystemFaultBus.SanitizeText(c.BeforeValue);
        c.AfterValue = SubsystemFaultBus.SanitizeText(c.AfterValue);
        return c;
    }
}
