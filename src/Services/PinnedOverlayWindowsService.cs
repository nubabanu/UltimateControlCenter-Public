using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace UltimateControlCenter.Services;

public sealed class GameNoteItem
{
    public string Id { get; set; } = "note_" + Guid.NewGuid().ToString("N")[..10];
    public string GameId { get; set; } = "global";
    public string GameName { get; set; } = "Global Quick Note";
    public string Heading { get; set; } = "Quest / Build Checklist";
    public string Content { get; set; } = "";
    public bool Pinned { get; set; }
    public int OpacityPct { get; set; } = 78;
    public int X { get; set; } = 36;
    public int Y { get; set; } = 140;
    public int Width { get; set; } = 340;
    public int Height { get; set; } = 230;
    public string UpdatedIso { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
}

public sealed class InGameTimerState
{
    public string Label { get; set; } = "Session / Boss Timer";
    public int DurationSec { get; set; } = 1500;
    public int RemainingSec { get; set; } = 1500;
    public bool Running { get; set; }
    public bool PinnedToOverlay { get; set; }
    public bool ChimeOnFinish { get; set; } = true;
    public int OpacityPct { get; set; } = 82;
    public int X { get; set; } = 36;
    public int Y { get; set; } = 68;
    public string CompletedAtIso { get; set; } = "";
}

public sealed class RadialMenuPreviewSlot
{
    public int Index { get; set; }
    public string Label { get; set; } = "";
    public string Binding { get; set; } = "";
}

/// <summary>
/// Manages Steam Shift+Tab-style Per-Game Rich Notes, TopMost Translucent Click-Through Pinned Windows,
/// In-Game Countdown Timer HUD, and On-Screen Controller Radial Menu HUD.
/// </summary>
public sealed class PinnedOverlayWindowsService : IDisposable
{
    private readonly ProcessRunner _runner;
    private readonly string _notesPath;
    private readonly Lock _lock = new();
    private List<GameNoteItem> _notes = new();
    private InGameTimerState _timer = new();
    private DateTime _timerLastTickUtc = DateTime.UtcNow;
    private bool _pinnedVisible = true;
    private bool _clickThroughLocked = true;
    private bool _headlessMode;
    private volatile bool _disposed;

    // Radial menu live state (driven by SteamParityService controller poller)
    private volatile bool _radialVisible;
    private volatile int _radialSelectedSector = -1;
    private string _radialProfileTitle = "Controller Radial Menu";
    private List<RadialMenuPreviewSlot> _radialSlots = new();

    // Dedicated STA overlay thread
    private Thread? _staThread;
    private Control? _invoker;
    private readonly Dictionary<string, PinnedCardForm> _noteForms = new(StringComparer.OrdinalIgnoreCase);
    private PinnedCardForm? _timerForm;
    private RadialOverlayForm? _radialForm;
    private System.Threading.Timer? _countdownTimer;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public PinnedOverlayWindowsService(ProcessRunner runner)
    {
        _runner = runner;
        string ccDir = Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter");
        Directory.CreateDirectory(ccDir);
        _notesPath = Path.Combine(ccDir, "game-notes-vault.json");
        LoadNotes();
        _countdownTimer = new System.Threading.Timer(_ => TickCountdown(), null, 1000, 1000);
    }

    public void Start(bool headlessMode)
    {
        _headlessMode = headlessMode;
        if (headlessMode) return;

        _staThread = new Thread(RunOverlayStaLoop)
        {
            IsBackground = true,
            Name = "UCC-PinnedNotesOverlay-STA"
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
    }

    private void LoadNotes()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_notesPath))
                {
                    var loaded = JsonSerializer.Deserialize<List<GameNoteItem>>(File.ReadAllText(_notesPath), JsonOpts);
                    if (loaded != null) _notes = loaded;
                }
            }
            catch { }

            if (_notes.Count == 0)
            {
                _notes.Add(new GameNoteItem
                {
                    Id = "note_welcome",
                    GameId = "global",
                    GameName = "Global Quick Note",
                    Heading = "In-Game Scratchpad & Checklist",
                    Content = "[ ] Pin notes to any 3D game with adjustable opacity\n[ ] Press Ctrl+Alt+N to toggle pinned notes\n[ ] Press Ctrl+Alt+Shift+N to unlock dragging",
                    Pinned = false,
                    OpacityPct = 78,
                    X = 36,
                    Y = 140,
                    Width = 340,
                    Height = 210
                });
                SaveNotesUnlocked();
            }
        }
    }

    private void SaveNotesUnlocked()
    {
        try
        {
            string tmp = _notesPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_notes, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _notesPath, overwrite: true);
        }
        catch { }
    }

    public object GetNotesAndTimerSnapshot(string? gameId = null, string? activeGameName = null)
    {
        lock (_lock)
        {
            IEnumerable<GameNoteItem> filtered = _notes;
            if (!string.IsNullOrWhiteSpace(gameId) && !gameId.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                filtered = _notes.Where(n =>
                    n.GameId.Equals(gameId, StringComparison.OrdinalIgnoreCase)
                    || n.GameId.Equals("global", StringComparison.OrdinalIgnoreCase));
            }

            return new
            {
                ok = true,
                pinnedVisible = _pinnedVisible,
                clickThroughLocked = _clickThroughLocked,
                activeGameName = activeGameName ?? "",
                pinnedCount = _notes.Count(n => n.Pinned),
                totalNotes = _notes.Count,
                notes = filtered.OrderByDescending(n => n.Pinned).ThenByDescending(n => n.UpdatedIso).ToList(),
                timer = new
                {
                    label = _timer.Label,
                    durationSec = _timer.DurationSec,
                    remainingSec = _timer.RemainingSec,
                    formatted = FormatDuration(_timer.RemainingSec),
                    running = _timer.Running,
                    pinnedToOverlay = _timer.PinnedToOverlay,
                    chimeOnFinish = _timer.ChimeOnFinish,
                    opacityPct = _timer.OpacityPct,
                    x = _timer.X,
                    y = _timer.Y,
                    completedAtIso = _timer.CompletedAtIso
                }
            };
        }
    }

    public GameNoteItem SaveOrUpdateNote(GameNoteItem incoming)
    {
        GameNoteItem target;
        lock (_lock)
        {
            string id = string.IsNullOrWhiteSpace(incoming.Id) ? "note_" + Guid.NewGuid().ToString("N")[..10] : incoming.Id.Trim();
            var existing = _notes.FirstOrDefault(n => n.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                existing = new GameNoteItem { Id = id };
                _notes.Insert(0, existing);
            }

            existing.GameId = string.IsNullOrWhiteSpace(incoming.GameId) ? "global" : incoming.GameId.Trim();
            existing.GameName = string.IsNullOrWhiteSpace(incoming.GameName) ? "Global Quick Note" : incoming.GameName.Trim();
            existing.Heading = string.IsNullOrWhiteSpace(incoming.Heading) ? "Note" : incoming.Heading.Trim();
            existing.Content = incoming.Content ?? "";
            existing.Pinned = incoming.Pinned;
            existing.OpacityPct = Math.Clamp(incoming.OpacityPct <= 0 ? 78 : incoming.OpacityPct, 25, 98);
            existing.X = Math.Max(0, incoming.X);
            existing.Y = Math.Max(0, incoming.Y);
            existing.Width = Math.Clamp(incoming.Width <= 0 ? 340 : incoming.Width, 220, 900);
            existing.Height = Math.Clamp(incoming.Height <= 0 ? 220 : incoming.Height, 120, 800);
            existing.UpdatedIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

            SaveNotesUnlocked();
            target = CloneNote(existing);
        }

        RequestUiSync();
        return target;
    }

    public bool DeleteNote(string id)
    {
        bool removed;
        lock (_lock)
        {
            removed = _notes.RemoveAll(n => n.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) SaveNotesUnlocked();
        }
        if (removed) RequestUiSync();
        return removed;
    }

    public object ToggleChecklistLine(string noteId, int lineIndex)
    {
        lock (_lock)
        {
            var n = _notes.FirstOrDefault(x => x.Id.Equals(noteId ?? "", StringComparison.OrdinalIgnoreCase));
            if (n == null) return new { ok = false, message = "Note not found." };
            var lines = (n.Content ?? "").Replace("\r\n", "\n").Split('\n');
            if (lineIndex >= 0 && lineIndex < lines.Length)
            {
                string ln = lines[lineIndex];
                if (ln.Contains("[ ]", StringComparison.Ordinal))
                    lines[lineIndex] = ln.Replace("[ ]", "[x]");
                else if (ln.Contains("[x]", StringComparison.OrdinalIgnoreCase))
                    lines[lineIndex] = ln.Replace("[x]", "[ ]").Replace("[X]", "[ ]");
                n.Content = string.Join("\n", lines);
                n.UpdatedIso = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                SaveNotesUnlocked();
            }
        }
        RequestUiSync();
        return GetNotesAndTimerSnapshot();
    }

    public object TogglePinnedNotesVisibility(bool? forceState = null)
    {
        bool next;
        lock (_lock)
        {
            _pinnedVisible = forceState ?? !_pinnedVisible;
            next = _pinnedVisible;
        }
        RequestUiSync();
        _runner.Log("In-Game Notes", $"Pinned Overlay Windows -> {(next ? "VISIBLE" : "HIDDEN")} (Ctrl+Alt+N)");
        return new { ok = true, pinnedVisible = next, clickThroughLocked = _clickThroughLocked, message = $"Pinned In-Game Notes & Timer {(next ? "shown" : "hidden")}." };
    }

    public object ToggleClickThroughLock(bool? forceLocked = null)
    {
        bool next;
        lock (_lock)
        {
            _clickThroughLocked = forceLocked ?? !_clickThroughLocked;
            next = _clickThroughLocked;
        }
        RequestUiSync();
        _runner.Log("In-Game Notes", $"Pinned Window Click-Through -> {(next ? "LOCKED (game receives mouse)" : "UNLOCKED (drag/move windows)")}");
        return new { ok = true, clickThroughLocked = next, message = next ? "Click-Through LOCKED — mouse clicks pass straight into your game." : "Click-Through UNLOCKED — drag pinned note windows anywhere on screen." };
    }

    public object ControlTimer(string action, int? durationSec = null, string? label = null, bool? pinned = null, bool? chime = null, int? opacityPct = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(label)) _timer.Label = label.Trim();
            if (pinned.HasValue) _timer.PinnedToOverlay = pinned.Value;
            if (chime.HasValue) _timer.ChimeOnFinish = chime.Value;
            if (opacityPct.HasValue) _timer.OpacityPct = Math.Clamp(opacityPct.Value, 25, 98);
            if (durationSec.HasValue && durationSec.Value > 0)
            {
                _timer.DurationSec = Math.Clamp(durationSec.Value, 5, 86400);
                if (action.Equals("set", StringComparison.OrdinalIgnoreCase) || action.Equals("start", StringComparison.OrdinalIgnoreCase) || action.Equals("reset", StringComparison.OrdinalIgnoreCase))
                    _timer.RemainingSec = _timer.DurationSec;
            }

            switch ((action ?? "").ToLowerInvariant())
            {
                case "start":
                    if (_timer.RemainingSec <= 0) _timer.RemainingSec = Math.Max(10, _timer.DurationSec);
                    _timer.Running = true;
                    _timer.CompletedAtIso = "";
                    _timerLastTickUtc = DateTime.UtcNow;
                    break;
                case "pause":
                    _timer.Running = false;
                    break;
                case "reset":
                    _timer.Running = false;
                    _timer.RemainingSec = _timer.DurationSec;
                    _timer.CompletedAtIso = "";
                    break;
                case "pin":
                    _timer.PinnedToOverlay = !_timer.PinnedToOverlay;
                    break;
            }
        }
        RequestUiSync();
        return GetNotesAndTimerSnapshot();
    }

    public void UpdateRadialMenuHud(bool visible, string profileTitle, List<RadialMenuPreviewSlot> slots, int selectedSector)
    {
        _radialVisible = visible;
        _radialSelectedSector = selectedSector;
        lock (_lock)
        {
            _radialProfileTitle = profileTitle;
            _radialSlots = slots;
        }
        RequestUiSync();
    }

    private void TickCountdown()
    {
        if (_disposed) return;
        bool finishedNow = false;
        bool shouldChime = false;
        string lbl = "";
        bool needsRepaint = false;

        lock (_lock)
        {
            if (!_timer.Running) return;
            var now = DateTime.UtcNow;
            int elapsed = Math.Max(1, (int)Math.Round((now - _timerLastTickUtc).TotalSeconds));
            _timerLastTickUtc = now;
            _timer.RemainingSec = Math.Max(0, _timer.RemainingSec - elapsed);
            needsRepaint = _timer.PinnedToOverlay && _pinnedVisible;
            if (_timer.RemainingSec == 0)
            {
                _timer.Running = false;
                _timer.CompletedAtIso = DateTime.Now.ToString("HH:mm:ss");
                finishedNow = true;
                shouldChime = _timer.ChimeOnFinish;
                lbl = _timer.Label;
            }
        }

        if (needsRepaint || finishedNow) RequestUiSync();
        if (finishedNow)
        {
            _runner.Log("In-Game Timer", $"Timer finished: {lbl}!");
            if (shouldChime && !_headlessMode)
                _ = Task.Run(PlayGentleTimerChime);
        }
    }

    private static void PlayGentleTimerChime()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            using var ac = dev.CreateAudioClient();
            var mix = ac.MixFormat;
            int sr = mix.SampleRate > 0 ? mix.SampleRate : 48000;
            int ch = Math.Max(1, mix.Channels);
            int bps = Math.Max(2, mix.BitsPerSample / 8);
            bool isFloat = bps == 4 && (mix.Encoding == WaveFormatEncoding.IeeeFloat || mix.Encoding == WaveFormatEncoding.Extensible);

            int frames = (int)(sr * 0.55);
            byte[] pcm = new byte[frames * ch * bps];
            for (int n = 0; n < frames; n++)
            {
                double t = (double)n / sr;
                double env = t < 0.02 ? (t / 0.02) : Math.Exp(-4.5 * (t - 0.02));
                double tone = 0.55 * Math.Sin(2.0 * Math.PI * 587.33 * t)
                            + (t >= 0.14 ? 0.55 * Math.Sin(2.0 * Math.PI * 880.0 * (t - 0.14)) : 0.0);
                double val = Math.Clamp(0.18 * env * tone, -0.95, 0.95);
                int off = n * ch * bps;
                if (isFloat)
                {
                    byte[] b = BitConverter.GetBytes((float)val);
                    Buffer.BlockCopy(b, 0, pcm, off, 4);
                    if (ch >= 2) Buffer.BlockCopy(b, 0, pcm, off + 4, 4);
                }
                else
                {
                    short sv = (short)Math.Clamp(val * 32767.0, -32767, 32767);
                    pcm[off] = (byte)(sv & 0xFF);
                    pcm[off + 1] = (byte)((sv >> 8) & 0xFF);
                    if (ch >= 2)
                    {
                        pcm[off + 2] = pcm[off];
                        pcm[off + 3] = pcm[off + 1];
                    }
                }
            }

            using var ms = new MemoryStream(pcm);
            using var raw = new RawSourceWaveStream(ms, mix);
#pragma warning disable CS0618
            using var outDev = new WasapiOut(dev, AudioClientShareMode.Shared, false, 45);
#pragma warning restore CS0618
            outDev.Init(raw);
            outDev.Play();
            while (outDev.PlaybackState == PlaybackState.Playing)
                Thread.Sleep(30);
        }
        catch (Exception ex)
        {
            SubsystemFaultBus.Record("Audio & Chime", "PlayGentleTimerChime", ex, "warn",
                "In-game timer chime could not open the active WASAPI audio endpoint.", "auto_heal_eq_apo");
        }
    }

    private static GameNoteItem CloneNote(GameNoteItem s) => new()
    {
        Id = s.Id,
        GameId = s.GameId,
        GameName = s.GameName,
        Heading = s.Heading,
        Content = s.Content,
        Pinned = s.Pinned,
        OpacityPct = s.OpacityPct,
        X = s.X,
        Y = s.Y,
        Width = s.Width,
        Height = s.Height,
        UpdatedIso = s.UpdatedIso
    };

    private static string FormatDuration(int totalSec)
    {
        int s = Math.Max(0, totalSec);
        int h = s / 3600;
        int m = (s % 3600) / 60;
        int rem = s % 60;
        return h > 0 ? $"{h}:{m:D2}:{rem:D2}" : $"{m:D2}:{rem:D2}";
    }

    private void RequestUiSync()
    {
        if (_headlessMode || _disposed) return;
        var ctl = _invoker;
        if (ctl == null || !ctl.IsHandleCreated) return;
        try { ctl.BeginInvoke(new Action(SyncFormsOnSta)); } catch { }
    }

    private void RunOverlayStaLoop()
    {
        using var host = new Form
        {
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            WindowState = FormWindowState.Minimized,
            Opacity = 0
        };
        _ = host.Handle;
        _invoker = host;
        SyncFormsOnSta();
        try { Application.Run(); }
        finally
        {
            foreach (var f in _noteForms.Values) { try { f.Close(); f.Dispose(); } catch { } }
            _noteForms.Clear();
            try { _timerForm?.Close(); _timerForm?.Dispose(); } catch { }
            try { _radialForm?.Close(); _radialForm?.Dispose(); } catch { }
        }
    }

    private void SyncFormsOnSta()
    {
        if (_disposed) return;
        List<GameNoteItem> pinnedNotes;
        InGameTimerState timerSnap;
        bool vis, locked;
        string radTitle;
        List<RadialMenuPreviewSlot> radSlots;
        bool radVis = _radialVisible;
        int radSector = _radialSelectedSector;

        lock (_lock)
        {
            vis = _pinnedVisible;
            locked = _clickThroughLocked;
            pinnedNotes = _notes.Where(n => n.Pinned).Select(CloneNote).ToList();
            timerSnap = new InGameTimerState
            {
                Label = _timer.Label,
                DurationSec = _timer.DurationSec,
                RemainingSec = _timer.RemainingSec,
                Running = _timer.Running,
                PinnedToOverlay = _timer.PinnedToOverlay,
                OpacityPct = _timer.OpacityPct,
                X = _timer.X,
                Y = _timer.Y,
                CompletedAtIso = _timer.CompletedAtIso
            };
            radTitle = _radialProfileTitle;
            radSlots = _radialSlots.ToList();
        }

        // 1. Sync Pinned Note Cards
        var activeIds = new HashSet<string>(pinnedNotes.Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var staleId in _noteForms.Keys.Where(k => !activeIds.Contains(k)).ToList())
        {
            if (_noteForms.Remove(staleId, out var oldF))
            {
                try { oldF.Close(); oldF.Dispose(); } catch { }
            }
        }

        foreach (var n in pinnedNotes)
        {
            if (!_noteForms.TryGetValue(n.Id, out var form))
            {
                string capturedId = n.Id;
                form = new PinnedCardForm((nx, ny) =>
                {
                    lock (_lock)
                    {
                        var hit = _notes.FirstOrDefault(x => x.Id == capturedId);
                        if (hit != null) { hit.X = nx; hit.Y = ny; SaveNotesUnlocked(); }
                    }
                });
                _noteForms[n.Id] = form;
            }
            string header = $"{n.GameName} • {n.Heading}";
            string footer = locked ? "Click-Through ON (Ctrl+Alt+Shift+N to drag)" : "Drag Mode Unlocked (Ctrl+Alt+Shift+N to lock)";
            form.ApplyState(vis, locked, n.OpacityPct, n.X, n.Y, n.Width, n.Height, header, n.Content, footer, isTimer: false);
        }

        // 2. Sync Pinned Timer HUD
        if (timerSnap.PinnedToOverlay)
        {
            _timerForm ??= new PinnedCardForm((nx, ny) =>
            {
                lock (_lock) { _timer.X = nx; _timer.Y = ny; }
            });
            string status = timerSnap.Running ? "RUNNING" : (timerSnap.RemainingSec == 0 ? "DONE!" : "PAUSED");
            string body = $"{FormatDuration(timerSnap.RemainingSec)}   [{status}]";
            _timerForm.ApplyState(vis, locked, timerSnap.OpacityPct, timerSnap.X, timerSnap.Y, 275, 76, timerSnap.Label, body, "Ctrl+Alt+N Hide", isTimer: true);
        }
        else if (_timerForm != null)
        {
            try { _timerForm.Hide(); } catch { }
        }

        // 3. Sync On-Screen Controller Radial Menu HUD
        if (radVis && radSlots.Count > 0)
        {
            _radialForm ??= new RadialOverlayForm();
            _radialForm.ApplyRadialState(true, radTitle, radSlots, radSector);
        }
        else if (_radialForm != null)
        {
            _radialForm.ApplyRadialState(false, radTitle, radSlots, -1);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _countdownTimer?.Dispose(); } catch { }
        var ctl = _invoker;
        if (ctl != null && ctl.IsHandleCreated)
        {
            try { ctl.BeginInvoke(new Action(Application.ExitThread)); } catch { }
        }
    }

    private sealed class PinnedCardForm : Form
    {
        private readonly Action<int, int> _onMoved;
        private string _header = "";
        private string _body = "";
        private string _footer = "";
        private bool _clickThrough = true;
        private bool _isTimer;
        private bool _dragging;
        private Point _dragStart;

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public PinnedCardForm(Action<int, int> onMoved)
        {
            _onMoved = onMoved;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(12, 17, 27);
            ForeColor = Color.FromArgb(235, 242, 250);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // WS_EX_TOPMOST (0x08) | WS_EX_TOOLWINDOW (0x80) | WS_EX_LAYERED (0x80000) | WS_EX_NOACTIVATE (0x08000000)
                cp.ExStyle |= 0x00000008 | 0x00000080 | 0x00080000 | 0x08000000;
                if (_clickThrough) cp.ExStyle |= 0x00000020; // WS_EX_TRANSPARENT
                return cp;
            }
        }

        public void ApplyState(bool visible, bool clickThrough, int opacityPct, int x, int y, int w, int h, string header, string body, string footer, bool isTimer)
        {
            _header = header;
            _body = body;
            _footer = footer;
            _isTimer = isTimer;
            _clickThrough = clickThrough;

            if (!visible)
            {
                if (Visible) Hide();
                return;
            }

            if (!_dragging)
                Bounds = new Rectangle(x, y, w, h);
            Opacity = Math.Clamp(opacityPct, 25, 98) / 100.0;

            if (!Visible)
                ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE

            int ex = GetWindowLong(Handle, -20);
            int nextEx = clickThrough ? (ex | 0x20) : (ex & ~0x20);
            if (ex != nextEx) SetWindowLong(Handle, -20, nextEx);

            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (!_clickThrough && e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStart = e.Location;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging)
                Location = new Point(Left + e.X - _dragStart.X, Top + e.Y - _dragStart.Y);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                _onMoved(Left, Top);
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using var borderPen = new Pen(_clickThrough ? Color.FromArgb(140, 61, 174, 233) : Color.FromArgb(220, 246, 173, 85), 1.5f);
            g.DrawRectangle(borderPen, rect);

            using var titleFont = new Font("Segoe UI Semibold", 9.0f);
            using var bodyFont = new Font(_isTimer ? "Consolas" : "Segoe UI", _isTimer ? 14.5f : 9.2f, _isTimer ? FontStyle.Bold : FontStyle.Regular);
            using var footFont = new Font("Segoe UI", 7.4f);

            using var accentBrush = new SolidBrush(Color.FromArgb(95, 219, 250));
            using var textBrush = new SolidBrush(Color.FromArgb(236, 242, 248));
            using var mutedBrush = new SolidBrush(Color.FromArgb(145, 162, 182));

            g.DrawString(_header, titleFont, accentBrush, new RectangleF(10, 7, Width - 20, 18));
            g.DrawString(_body, bodyFont, textBrush, new RectangleF(10, 27, Width - 20, Height - 46));
            g.DrawString(_footer, footFont, mutedBrush, new RectangleF(10, Height - 18, Width - 20, 15));
        }
    }

    private sealed class RadialOverlayForm : Form
    {
        private string _title = "";
        private List<RadialMenuPreviewSlot> _slots = new();
        private int _selected = -1;

        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public RadialOverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(10, 15, 25);
            Opacity = 0.88;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000008 | 0x00000080 | 0x00080000 | 0x08000000 | 0x00000020;
                return cp;
            }
        }

        public void ApplyRadialState(bool visible, string title, List<RadialMenuPreviewSlot> slots, int selected)
        {
            if (!visible)
            {
                if (Visible) Hide();
                return;
            }
            _title = title;
            _slots = slots;
            _selected = selected;

            var scr = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            int sz = 360;
            Bounds = new Rectangle(scr.Left + (scr.Width - sz) / 2, scr.Top + (scr.Height - sz) / 2, sz, sz);
            if (!Visible) ShowWindow(Handle, 4);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float cx = Width / 2f, cy = Height / 2f;
            using var border = new Pen(Color.FromArgb(180, 61, 174, 233), 2f);
            g.DrawRectangle(border, 1, 1, Width - 3, Height - 3);

            int count = Math.Max(1, _slots.Count);
            using var fLbl = new Font("Segoe UI Semibold", 8.8f);
            using var fTitle = new Font("Segoe UI Bold", 9.5f);
            using var bSel = new SolidBrush(Color.FromArgb(190, 29, 153, 243));
            using var bNorm = new SolidBrush(Color.FromArgb(140, 24, 34, 52));
            using var bTxt = new SolidBrush(Color.White);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            for (int i = 0; i < count; i++)
            {
                double ang = (-Math.PI / 2.0) + (2.0 * Math.PI * i / count);
                float sx = cx + (float)(112 * Math.Cos(ang));
                float sy = cy + (float)(112 * Math.Sin(ang));
                var box = new RectangleF(sx - 48, sy - 24, 96, 48);
                g.FillRectangle(i == _selected ? bSel : bNorm, box);
                g.DrawRectangle(border, box.X, box.Y, box.Width, box.Height);
                string txt = string.IsNullOrWhiteSpace(_slots[i].Label) ? $"Slot {i + 1}" : _slots[i].Label;
                g.DrawString(txt, fLbl, bTxt, box, sf);
            }

            g.DrawString(_title, fTitle, bTxt, new RectangleF(cx - 75, cy - 22, 150, 44), sf);
        }
    }
}
