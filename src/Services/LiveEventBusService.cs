using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace UltimateControlCenter.Services;

public sealed class LiveEventJumpTarget
{
    public string Tab { get; set; } = "";
    public string SubTab { get; set; } = "";
    public string Modal { get; set; } = ""; // game | film | tv | updates | hydra | ""
    public string ItemId { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class LiveEventUndoAction
{
    public string Kind { get; set; } = ""; // revert_ledger | undo_last_switch | custom_tweak_undo | api_post
    public string Label { get; set; } = "Undo";
    public string LedgerEntryId { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public Dictionary<string, object?>? Payload { get; set; }
}

public sealed class LiveAppEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public long Seq { get; set; }
    public string Timestamp { get; set; } = DateTime.Now.ToString("HH:mm:ss");
    public string FullTimestamp { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    public long UnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    // download_started | download_finished | action_applied | scene_autotune | hardware_audio_display | error_warning
    public string Category { get; set; } = "action_applied";
    public string Severity { get; set; } = "info"; // info | success | warn | error
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string BeforeValue { get; set; } = "";
    public string AfterValue { get; set; } = "";
    public List<string> Details { get; set; } = new();
    public List<string> RefreshTargets { get; set; } = new();
    public LiveEventJumpTarget? JumpTarget { get; set; }
    public LiveEventUndoAction? Undo { get; set; }
    public string Source { get; set; } = "UCC";
    public string SoundSlot { get; set; } = "";
    public bool SuppressPopup { get; set; } = false;
    public bool Undone { get; set; } = false;
}

/// <summary>
/// Static zero-friction event facade so any backend service can broadcast rich live events
/// (Download Started / Finished, Setting / Tweak Applied with Before -> After, Scenes / Auto-Tune,
/// Hardware / Audio / Display changes, and Errors) to every connected UI SSE stream, tray toast,
/// and the persistent "All Applied &amp; Events" history drawer.
/// </summary>
public static class LiveEventBus
{
    private static readonly Lock LockObj = new();
    private static readonly List<LiveAppEvent> History = new();
    private static readonly ConcurrentDictionary<Guid, Channel<LiveAppEvent>> Subscribers = new();
    private static readonly ConcurrentDictionary<string, long> RecentDedupe = new(StringComparer.OrdinalIgnoreCase);
    private static long _seqCounter;
    private static bool _loaded;
    private static string HistoryPath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "live-events-history.json");

    public static readonly JsonSerializerOptions CamelJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static event Action<LiveAppEvent>? EventPublished;

    private static void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            string? raw = AtomicJsonStore.ReadTextOrRecoverPrev(HistoryPath);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var loaded = JsonSerializer.Deserialize<List<LiveAppEvent>>(raw, CamelJsonOpts);
                if (loaded != null && loaded.Count > 0)
                {
                    History.AddRange(loaded.Take(250));
                    long maxSeq = loaded.Max(x => x.Seq);
                    if (maxSeq > _seqCounter) _seqCounter = maxSeq;
                }
            }
        }
        catch { }
    }

    private static void SaveHistoryAsync(List<LiveAppEvent> snapshot)
    {
        if (PcProfileManager.PortableIsolatedMode) return;
        _ = Task.Run(() =>
        {
            try
            {
                AtomicJsonStore.WriteJson(HistoryPath, snapshot, UccJson.WebIndented);
            }
            catch { }
        });
    }

    public static LiveAppEvent Emit(
        string category,
        string title,
        string summary = "",
        string severity = "info",
        string beforeValue = "",
        string afterValue = "",
        IEnumerable<string>? details = null,
        IEnumerable<string>? refreshTargets = null,
        LiveEventJumpTarget? jumpTarget = null,
        LiveEventUndoAction? undo = null,
        string source = "UCC",
        string soundSlot = "",
        bool suppressPopup = false)
    {
        string cleanCat = NormalizeCategory(category);
        string cleanTitle = ProcessRunner.SanitizeSingleLine(title, 140);
        string cleanSummary = ProcessRunner.SanitizeSingleLine(summary, 280);
        if (string.IsNullOrWhiteSpace(cleanTitle)) cleanTitle = "Action Completed";

        // Coalesce rapid duplicate emits within 750ms
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string dedupeKey = $"{cleanCat}|{cleanTitle}|{cleanSummary}|{afterValue}";
        if (RecentDedupe.TryGetValue(dedupeKey, out long prevMs) && (nowMs - prevMs) < 750)
        {
            lock (LockObj)
            {
                var existing = History.FirstOrDefault(x => x.Category == cleanCat && x.Title == cleanTitle);
                if (existing != null) return existing;
            }
        }
        RecentDedupe[dedupeKey] = nowMs;
        if (RecentDedupe.Count > 120)
        {
            foreach (var kv in RecentDedupe)
                if (nowMs - kv.Value > 5000) RecentDedupe.TryRemove(kv.Key, out _);
        }

        var ev = new LiveAppEvent
        {
            Id = "ev_" + Guid.NewGuid().ToString("N")[..10],
            Seq = Interlocked.Increment(ref _seqCounter),
            Timestamp = DateTime.Now.ToString("HH:mm:ss"),
            FullTimestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            UnixMs = nowMs,
            Category = cleanCat,
            Severity = NormalizeSeverity(severity, cleanCat),
            Title = cleanTitle,
            Summary = cleanSummary,
            BeforeValue = ProcessRunner.SanitizeSingleLine(beforeValue, 140),
            AfterValue = ProcessRunner.SanitizeSingleLine(afterValue, 140),
            Details = details?.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => ProcessRunner.SanitizeSingleLine(d, 200)).Take(12).ToList() ?? new(),
            RefreshTargets = refreshTargets?.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim().ToLowerInvariant()).Distinct().ToList() ?? new(),
            JumpTarget = jumpTarget,
            Undo = undo,
            Source = string.IsNullOrWhiteSpace(source) ? "UCC" : source.Trim(),
            SoundSlot = soundSlot ?? "",
            SuppressPopup = suppressPopup
        };

        List<LiveAppEvent> snapToSave;
        lock (LockObj)
        {
            EnsureLoadedLocked();
            History.Insert(0, ev);
            while (History.Count > 250) History.RemoveAt(History.Count - 1);
            snapToSave = History.Take(120).ToList();
        }
        SaveHistoryAsync(snapToSave);

        foreach (var kv in Subscribers)
        {
            kv.Value.Writer.TryWrite(ev);
        }

        try { EventPublished?.Invoke(ev); } catch { }
        return ev;
    }

    public static void MarkLedgerEventUndone(string ledgerEntryId)
    {
        if (string.IsNullOrWhiteSpace(ledgerEntryId)) return;
        List<LiveAppEvent>? snapToSave = null;
        lock (LockObj)
        {
            EnsureLoadedLocked();
            foreach (var ev in History.Where(e => e.Undo?.LedgerEntryId.Equals(ledgerEntryId, StringComparison.OrdinalIgnoreCase) == true))
                ev.Undone = true;
            snapToSave = History.Take(120).ToList();
        }
        if (snapToSave != null) SaveHistoryAsync(snapToSave);
    }

    public static List<LiveAppEvent> GetHistory(string? category = null, int limit = 120)
    {
        int take = Math.Clamp(limit, 1, 250);
        string cat = (category ?? "all").Trim().ToLowerInvariant();
        lock (LockObj)
        {
            EnsureLoadedLocked();
            IEnumerable<LiveAppEvent> q = History;
            if (cat != "all" && !string.IsNullOrWhiteSpace(cat))
            {
                if (cat == "downloads")
                    q = q.Where(e => e.Category is "download_started" or "download_finished");
                else
                    q = q.Where(e => e.Category.Equals(cat, StringComparison.OrdinalIgnoreCase));
            }
            return q.Take(take).ToList();
        }
    }

    public static List<LiveAppEvent> GetEventsSince(long sinceSeq, int maxCount = 50)
    {
        lock (LockObj)
        {
            EnsureLoadedLocked();
            return History
                .Where(e => e.Seq > sinceSeq)
                .OrderBy(e => e.Seq)
                .Take(Math.Clamp(maxCount, 1, 100))
                .ToList();
        }
    }

    public static long GetLatestSeq() => Interlocked.Read(ref _seqCounter);

    public static int ClearHistory()
    {
        int count;
        lock (LockObj)
        {
            EnsureLoadedLocked();
            count = History.Count;
            History.Clear();
        }
        SaveHistoryAsync(new List<LiveAppEvent>());
        return count;
    }

    public static (Guid Id, ChannelReader<LiveAppEvent> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var ch = Channel.CreateBounded<LiveAppEvent>(new BoundedChannelOptions(128)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        Subscribers[id] = ch;
        return (id, ch.Reader);
    }

    public static void Unsubscribe(Guid id)
    {
        if (Subscribers.TryRemove(id, out var ch))
        {
            ch.Writer.TryComplete();
        }
    }

    private static readonly Regex TvEpisodeHintRx = new(
        @"(?i)(S\d{1,2}[\s._-]*E\d{1,3}|\b\d{1,2}x\d{2,3}\b|\bSeason\s*\d+\b|\bComplete\s*Series\b|\bStaffel\s*\d+\b)",
        RegexOptions.Compiled);

    private static readonly HashSet<string> FilmOrVideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m2ts", ".avi", ".webm", ".mov", ".ts", ".wmv", ".mpg", ".srt", ".ass", ".ssa", ".vtt"
    };

    private static readonly HashSet<string> MusicAudioExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".flac", ".mp3", ".wav", ".m4a", ".ogg", ".opus", ".aac", ".wma"
    };

    private static readonly HashSet<string> GameInstallerExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".nsp", ".xci"
    };

    public static string InferDomainFromPath(string? path, string? nameHint = null)
    {
        if (string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(nameHint)) return "downloads";
        string p = (path ?? "").Replace('/', '\\').Trim();
        var prof = PcProfileManager.Current;

        if (!string.IsNullOrWhiteSpace(p))
        {
            if (!string.IsNullOrWhiteSpace(prof.PrimaryFilmDir) && p.StartsWith(prof.PrimaryFilmDir, StringComparison.OrdinalIgnoreCase)) return "films";
            if (prof.FilmRoots != null && prof.FilmRoots.Any(r => !string.IsNullOrWhiteSpace(r) && p.StartsWith(r, StringComparison.OrdinalIgnoreCase))) return "films";
            if (prof.SeriesRoots != null && prof.SeriesRoots.Any(r => !string.IsNullOrWhiteSpace(r) && p.StartsWith(r, StringComparison.OrdinalIgnoreCase))) return "tv";
            if (!string.IsNullOrWhiteSpace(prof.MusicLibraryDir) && p.StartsWith(prof.MusicLibraryDir, StringComparison.OrdinalIgnoreCase)) return "music";
            if (!string.IsNullOrWhiteSpace(prof.PrimaryGameVault) && p.StartsWith(prof.PrimaryGameVault, StringComparison.OrdinalIgnoreCase)) return "games";
            if (prof.ExtraGameVaults != null && prof.ExtraGameVaults.Any(r => !string.IsNullOrWhiteSpace(r) && p.StartsWith(r, StringComparison.OrdinalIgnoreCase))) return "games";

            if (p.Contains(@"\TV Series", StringComparison.OrdinalIgnoreCase) || p.Contains(@"\Series\", StringComparison.OrdinalIgnoreCase)) return "tv";
            if (p.Contains(@"\Movies", StringComparison.OrdinalIgnoreCase) || p.Contains(@"\Films", StringComparison.OrdinalIgnoreCase)) return "films";
            if (p.Contains(@"\Music", StringComparison.OrdinalIgnoreCase) || p.Contains(@"\OST", StringComparison.OrdinalIgnoreCase)) return "music";
            if (p.Contains(@"\Games\", StringComparison.OrdinalIgnoreCase)) return "games";
        }

        // Smart filename & extension inspection (crucial when qBittorrent/browser downloads directly into Downloads\!)
        string leaf = string.IsNullOrWhiteSpace(p) ? "" : Path.GetFileName(p.TrimEnd('\\'));
        string blob = $"{leaf} {nameHint ?? ""}".Trim();

        if (!string.IsNullOrWhiteSpace(blob) && TvEpisodeHintRx.IsMatch(blob))
            return "tv";

        string ext = string.IsNullOrWhiteSpace(p) ? "" : Path.GetExtension(p);
        if (!string.IsNullOrWhiteSpace(ext))
        {
            if (FilmOrVideoExts.Contains(ext)) return "films";
            if (MusicAudioExts.Contains(ext)) return "music";
            if (GameInstallerExts.Contains(ext)) return "games";
        }

        if (!string.IsNullOrWhiteSpace(blob) && Regex.IsMatch(blob, @"(?i)\b(fitgirl|dodi|elamigos|steamrip|ankergames|gog[\s._-]*rip|repack)\b"))
            return "games";

        // If path is a multi-file download folder inside Downloads\ (e.g. Downloads\Inception.2010.1080p or Downloads\Album.FLAC)
        if (!string.IsNullOrWhiteSpace(p) && !UniversalPlatformResolver.ShouldSkipSleepingStorage(p) && Directory.Exists(p))
        {
            try
            {
                var sampleFiles = Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories).Take(24).ToList();
                if (sampleFiles.Any(f => FilmOrVideoExts.Contains(Path.GetExtension(f)) && TvEpisodeHintRx.IsMatch(Path.GetFileName(f))))
                    return "tv";
                if (sampleFiles.Any(f => (Path.GetExtension(f).Equals(".mkv", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(f).Equals(".mp4", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(f).Equals(".avi", StringComparison.OrdinalIgnoreCase))))
                    return "films";
                if (sampleFiles.Count(f => MusicAudioExts.Contains(Path.GetExtension(f))) >= 1)
                    return "music";
                if (sampleFiles.Any(f => Path.GetExtension(f).Equals(".exe", StringComparison.OrdinalIgnoreCase) || GameInstallerExts.Contains(Path.GetExtension(f))))
                    return "games";
            }
            catch { }
        }

        return "downloads";
    }

    public static LiveEventJumpTarget BuildJumpForDomain(string domain, string label = "")
    {
        return (domain ?? "").ToLowerInvariant() switch
        {
            "films" or "film" or "movies" => new LiveEventJumpTarget { Tab = "tab-cinema", Label = string.IsNullOrEmpty(label) ? "Open Movies" : label },
            "tv" => new LiveEventJumpTarget { Tab = "tab-tvseries", Label = string.IsNullOrEmpty(label) ? "Open TV Series" : label },
            "music" => new LiveEventJumpTarget { Tab = "tab-music", Label = string.IsNullOrEmpty(label) ? "Open Music" : label },
            "games" or "game" => new LiveEventJumpTarget { Tab = "tab-games", Label = string.IsNullOrEmpty(label) ? "Open Games" : label },
            "ai" => new LiveEventJumpTarget { Tab = "tab-assistant", Label = string.IsNullOrEmpty(label) ? "Open AI Assistant" : label },
            "companions" => new LiveEventJumpTarget { Tab = "tab-setup", SubTab = "companions", Label = string.IsNullOrEmpty(label) ? "Open Companion Hub" : label },
            _ => new LiveEventJumpTarget { Tab = "tab-downloads", Label = string.IsNullOrEmpty(label) ? "Open Downloads" : label }
        };
    }

    public static string NormalizeCategory(string? raw)
    {
        return (raw ?? "").Trim().ToLowerInvariant() switch
        {
            "download_started" or "dl_start" => "download_started",
            "download_finished" or "dl_done" or "download_complete" => "download_finished",
            "scene_autotune" or "scene" or "autotune" => "scene_autotune",
            "hardware_audio_display" or "hardware" or "audio" or "display" => "hardware_audio_display",
            "path_healed" or "path_doctor" => "path_healed",
            "vram_unloaded" or "ai_vram" => "vram_unloaded",
            "storage_thermal" or "nvme_thermal" => "storage_thermal",
            "portable_sync" or "cross_pc_sync" or "blueprint" => "portable_sync",
            "error_warning" or "error" or "warn" => "error_warning",
            _ => "action_applied"
        };
    }

    private static string NormalizeSeverity(string? raw, string cat)
    {
        string s = (raw ?? "").Trim().ToLowerInvariant();
        if (s is "info" or "success" or "warn" or "error") return s;
        return cat switch
        {
            "download_finished" => "success",
            "error_warning" => "error",
            "storage_thermal" => "warn",
            "action_applied" or "scene_autotune" or "path_healed" or "vram_unloaded" or "portable_sync" => "success",
            _ => "info"
        };
    }
}

/// <summary>
/// DI-registered lifecycle host that bridges UnifiedChangeLedger, SubsystemFaultBus,
/// desktop minimized tray toasts, and optional event sound cues cleanly to LiveEventBus.
/// </summary>
public sealed class LiveEventBusService : IDisposable
{
    private readonly ProcessRunner _runner;
    private readonly AutoOptimizerAndNotificationsService _notif;
    private GameMetricsOverlayService? _overlay;
    private MediaBridgeAndDealsService? _mediaBridge;
    private Action<LiveAppEvent>? _trayToastCallback;
    private bool _wired;

    public LiveEventBusService(ProcessRunner runner, AutoOptimizerAndNotificationsService notif)
    {
        _runner = runner;
        _notif = notif;
    }

    public void AttachRuntimeBridges(
        GameMetricsOverlayService? overlay = null,
        MediaBridgeAndDealsService? mediaBridge = null)
    {
        _overlay = overlay;
        _mediaBridge = mediaBridge;
        if (_wired) return;
        _wired = true;

        UnifiedChangeLedger.OnChangeRecorded += HandleLedgerChangeRecorded;
        LiveEventBus.EventPublished += HandleEventPublishedForTrayAndSound;
    }

    public void AttachTrayToastCallback(Action<LiveAppEvent> callback) => _trayToastCallback = callback;

    private void HandleLedgerChangeRecorded(ChangeLedgerEntry entry)
    {
        string feat = entry.Feature ?? "System";
        string featLower = feat.ToLowerInvariant();
        string cat = (featLower.Contains("gpu") || featLower.Contains("audio") || featLower.Contains("mic")
                   || featLower.Contains("discord") || featLower.Contains("display") || featLower.Contains("keyboard")
                   || featLower.Contains("hardware"))
            ? "hardware_audio_display"
            : "action_applied";

        var refreshes = new List<string> { "ledger" };
        if (featLower.Contains("gpu") || featLower.Contains("power") || featLower.Contains("perf")) refreshes.AddRange(new[] { "dashboard", "perf" });
        if (featLower.Contains("audio") || featLower.Contains("mic") || featLower.Contains("discord")) refreshes.AddRange(new[] { "audio", "dashboard" });
        if (featLower.Contains("display") || featLower.Contains("hdr")) refreshes.AddRange(new[] { "dashboard", "hdr" });
        if (featLower.Contains("game") || featLower.Contains("preflight")) refreshes.Add("games");
        if (featLower.Contains("input") || featLower.Contains("keyboard") || featLower.Contains("device")) refreshes.Add("devices");

        LiveEventUndoAction? undo = !string.IsNullOrWhiteSpace(entry.RevertAction)
            ? new LiveEventUndoAction
            {
                Kind = "revert_ledger",
                Label = "Undo",
                LedgerEntryId = entry.Id
            }
            : null;

        LiveEventBus.Emit(
            category: cat,
            title: $"Applied: {feat}",
            summary: string.IsNullOrWhiteSpace(entry.Target) ? $"{entry.BeforeValue} -> {entry.AfterValue}" : entry.Target,
            severity: "success",
            beforeValue: entry.BeforeValue,
            afterValue: entry.AfterValue,
            refreshTargets: refreshes,
            undo: undo,
            source: feat);
    }

    private void HandleEventPublishedForTrayAndSound(LiveAppEvent ev)
    {
        if (ev.SuppressPopup) return;
        if (AutoOptimizerAndNotificationsService.IsGlobalSilenceActiveStatic) return;
        if (!_notif.IsPopupCategoryEnabled(ev.Category)) return;

        bool inGame = _overlay?.IsGameCurrentlyActive() == true;
        var pol = _notif.LoadNotifPolicy();

        // Optional Desktop Tray Toast ONLY when minimized & NEVER interrupting fullscreen games
        if (!inGame && pol.DesktopToastWhenMinimized && _trayToastCallback != null)
        {
            try { _trayToastCallback(ev); } catch { }
        }

        // Optional subtle event sound cue (auto-silenced while gaming!)
        if (!inGame && pol.PopupSoundEnabled && _mediaBridge != null && !string.IsNullOrWhiteSpace(ev.SoundSlot))
        {
            try { _mediaBridge.PlayConfiguredEventSound(ev.SoundSlot); } catch { }
        }
    }

    public object FireTestEvent(string kind = "applied")
    {
        string k = (kind ?? "applied").Trim().ToLowerInvariant();
        LiveAppEvent ev = k switch
        {
            "download_started" => LiveEventBus.Emit(
                category: "download_started",
                title: "Download Started: Sample 4K Remux",
                summary: "Built-in segmented downloader started (8 streams -> Movies folder)",
                severity: "info",
                details: new[] { "Engine: Built-In High-Speed Downloader", "Target: Movies Library (Auto-refresh armed)" },
                refreshTargets: new[] { "downloads" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-downloads", Label = "View Queue" },
                source: "Test Preview"),
            "download_finished" => LiveEventBus.Emit(
                category: "download_finished",
                title: "Download Finished: Sample Game Patch",
                summary: "Verified checksum, extracted cleanly, and refreshed Games Library automatically!",
                severity: "success",
                details: new[] { "Saved to Games Library", "Auto-refreshed Games, Quick Continue & Downloads Queue" },
                refreshTargets: new[] { "downloads", "games", "quickhub" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-games", Label = "Open Games" },
                source: "Test Preview",
                soundSlot: "download_complete"),
            _ => LiveEventBus.Emit(
                category: "action_applied",
                title: "Applied: Sample Performance & Audio Profile",
                summary: "Demonstrates rich Before -> After summary, step list & 1-click All Applied drawer.",
                severity: "success",
                beforeValue: "Balanced / Neutral EQ",
                afterValue: "Tuned GPU / 7.1 Atmos EQ",
                details: new[] { "GPU Profile: Tuned Performance", "Audio Matrix: 7.1 HeSuVi Spatial EQ", "Auto-refreshed Dashboard & Audio Mixer" },
                refreshTargets: new[] { "dashboard", "audio" },
                jumpTarget: new LiveEventJumpTarget { Tab = "tab-doctor", SubTab = "rollback", Label = "Popup Settings" },
                source: "Test Preview",
                soundSlot: "scene_switch")
        };
        return new { ok = true, @event = ev, message = $"Fired live test event '{ev.Title}'!" };
    }

    public void Dispose()
    {
        if (!_wired) return;
        _wired = false;
        UnifiedChangeLedger.OnChangeRecorded -= HandleLedgerChangeRecorded;
        LiveEventBus.EventPublished -= HandleEventPublishedForTrayAndSound;
    }
}
