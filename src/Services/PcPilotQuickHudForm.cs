using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace UltimateControlCenter.Services;

/// <summary>
/// Click-through, topmost, non-activating top-center pill indicator shown while a PC Pilot mission is active.
/// </summary>
public sealed class PcPilotActiveStripForm : Form
{
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly Label _statusLabel;

    public static int ComputeExStyleFlags()
        => WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= ComputeExStyleFlags();
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    public PcPilotActiveStripForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(20, 26, 38);
        Opacity = 0.92;
        Size = new Size(440, 32);

        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(255, 224, 130),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Text = "PC Pilot active — Press Ctrl+Alt+Esc to stop"
        };
        Controls.Add(_statusLabel);
        PositionTopCenter();
    }

    public void UpdateStatus(string text)
    {
        _statusLabel.Text = string.IsNullOrWhiteSpace(text)
            ? "PC Pilot active — Press Ctrl+Alt+Esc to stop"
            : text;
        PositionTopCenter();
    }

    private void PositionTopCenter()
    {
        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + 10);
    }
}

/// <summary>
/// Frameless global Quick-Command HUD (Ctrl+Alt+Space) with Playbook chips, Push-to-Talk Voice button,
/// live step ticker, embedded Tier-2 visual Approval Card, and red Kill-Switch button.
/// </summary>
public sealed class PcPilotQuickHudForm : Form
{
    private readonly PcPilotService _pilot;
    private readonly MobileRemoteAndVoiceAlertsService _voice;
    private readonly TextBox _goalBox;
    private readonly Label _tickerLabel;
    private readonly Panel _approvalPanel;
    private readonly Label _approvalText;
    private readonly PictureBox _approvalCropBox;
    private readonly Button _approveBtn;
    private readonly Button _denyBtn;
    private string _selectedPlaybook = "desktop";
    private string? _currentApprovalId;

    public PcPilotQuickHudForm(PcPilotService pilot, MobileRemoteAndVoiceAlertsService voice)
    {
        _pilot = pilot;
        _voice = voice;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.FromArgb(16, 20, 29);
        ForeColor = Color.WhiteSmoke;
        Size = new Size(640, 250);
        Padding = new Padding(14);
        KeyPreview = true;

        var titleBar = new Panel { Dock = DockStyle.Top, Height = 28 };
        var titleLbl = new Label
        {
            Text = "PC Pilot & Jarvis Quick HUD  •  Ctrl+Alt+Space",
            ForeColor = Color.FromArgb(150, 195, 255),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(0, 4)
        };
        var closeBtn = new Button
        {
            Text = "✕",
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.Silver,
            BackColor = Color.Transparent,
            Size = new Size(28, 24),
            Dock = DockStyle.Right
        };
        closeBtn.FlatAppearance.BorderSize = 0;
        closeBtn.Click += (_, _) => Hide();
        titleBar.Controls.Add(titleLbl);
        titleBar.Controls.Add(closeBtn);

        var chipFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 32,
            WrapContents = false,
            Padding = new Padding(0, 2, 0, 2)
        };
        foreach (var (id, label) in new[]
        {
            ("desktop", "Desktop"),
            ("job_draft", "Job Draft"),
            ("find_mod", "Find Mod"),
            ("visual_qa", "Visual QA")
        })
        {
            var chip = new Button
            {
                Text = label,
                Tag = id,
                FlatStyle = FlatStyle.Flat,
                AutoSize = true,
                Height = 26,
                Margin = new Padding(0, 0, 6, 0),
                BackColor = id == _selectedPlaybook ? Color.FromArgb(46, 98, 184) : Color.FromArgb(30, 38, 54),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
            };
            chip.FlatAppearance.BorderColor = Color.FromArgb(70, 95, 130);
            chip.Click += (_, _) =>
            {
                _selectedPlaybook = id;
                foreach (Control c in chipFlow.Controls)
                {
                    if (c is Button b)
                        b.BackColor = (string?)b.Tag == _selectedPlaybook
                            ? Color.FromArgb(46, 98, 184)
                            : Color.FromArgb(30, 38, 54);
                }
            };
            chipFlow.Controls.Add(chip);
        }

        var inputRow = new Panel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(0, 4, 0, 4) };
        _goalBox = new TextBox
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(26, 33, 47),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 10.5f),
            PlaceholderText = "Tell PC Pilot what to do (or click Mic to speak)..."
        };
        var runBtn = new Button
        {
            Text = "Run",
            Dock = DockStyle.Right,
            Width = 68,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(34, 139, 94),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold)
        };
        runBtn.FlatAppearance.BorderSize = 0;
        var micBtn = new Button
        {
            Text = "Mic",
            Dock = DockStyle.Right,
            Width = 56,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(88, 66, 166),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold)
        };
        micBtn.FlatAppearance.BorderSize = 0;
        var killBtn = new Button
        {
            Text = "KILL",
            Dock = DockStyle.Right,
            Width = 66,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(185, 38, 48),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9f, FontStyle.Bold)
        };
        killBtn.FlatAppearance.BorderSize = 0;

        runBtn.Click += (_, _) => LaunchGoal();
        micBtn.Click += (_, _) => _ = _voice.ToggleVoiceCopilotFromHotkeyOrChordAsync("pilot_hud");
        killBtn.Click += (_, _) => _pilot.TriggerKillSwitch("hud_button");
        _goalBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                LaunchGoal();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                Hide();
            }
        };

        inputRow.Controls.Add(_goalBox);
        inputRow.Controls.Add(runBtn);
        inputRow.Controls.Add(micBtn);
        inputRow.Controls.Add(killBtn);

        _tickerLabel = new Label
        {
            Dock = DockStyle.Top,
            Height = 28,
            ForeColor = Color.FromArgb(185, 200, 222),
            Font = new Font("Segoe UI", 9f),
            Text = "Ready — press Ctrl+Alt+Esc anytime to abort."
        };

        _approvalPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(35, 28, 22),
            Padding = new Padding(8),
            Visible = false
        };
        _approvalCropBox = new PictureBox
        {
            Dock = DockStyle.Left,
            Width = 100,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Black
        };
        _approvalText = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(255, 225, 160),
            Font = new Font("Segoe UI", 8.5f),
            Padding = new Padding(8, 0, 8, 0)
        };
        var approveBtns = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 110,
            FlowDirection = FlowDirection.TopDown
        };
        _approveBtn = new Button
        {
            Text = "Approve",
            Width = 96,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(34, 139, 94),
            ForeColor = Color.White
        };
        _denyBtn = new Button
        {
            Text = "Deny",
            Width = 96,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(165, 58, 45),
            ForeColor = Color.White
        };
        _approveBtn.Click += (_, _) => { if (_currentApprovalId != null) _pilot.ApprovePendingStep(_currentApprovalId); };
        _denyBtn.Click += (_, _) => { if (_currentApprovalId != null) _pilot.DenyPendingStep(_currentApprovalId); };
        approveBtns.Controls.Add(_approveBtn);
        approveBtns.Controls.Add(_denyBtn);
        _approvalPanel.Controls.Add(_approvalText);
        _approvalPanel.Controls.Add(_approvalCropBox);
        _approvalPanel.Controls.Add(approveBtns);

        Controls.Add(_approvalPanel);
        Controls.Add(_tickerLabel);
        Controls.Add(inputRow);
        Controls.Add(chipFlow);
        Controls.Add(titleBar);
    }

    public void FocusInputAndShow()
    {
        RefreshFromPilot();
        Show();
        Activate();
        _goalBox.Focus();
        _goalBox.SelectAll();
    }

    public void RefreshFromPilot()
    {
        var run = _pilot.CurrentActiveRun;
        var approval = _pilot.CurrentPendingApproval;

        if (run == null)
        {
            _tickerLabel.Text = _pilot.IsEnabled
                ? "Ready — press Ctrl+Alt+Esc anytime to abort."
                : "PC Pilot is OFF — enable it in AI Copilot -> PC Pilot.";
        }
        else
        {
            string lastStep = run.Steps.LastOrDefault()?.Summary ?? run.StatusMessage;
            _tickerLabel.Text = $"[{run.Status}] Step {run.StepsExecuted}: {lastStep}";
        }

        if (approval != null)
        {
            _currentApprovalId = approval.ApprovalId;
            _approvalText.Text = $"CONFIRM STEP {approval.StepNumber} ({approval.ActionKind})\nTarget: {approval.TargetSummary}\n{approval.Reason}";
            UpdateApprovalImage(approval.CropPreviewDataUri);
            _approvalPanel.Visible = true;
            Height = 310;
            if (!Visible) Show();
            BringToFront();
        }
        else
        {
            _currentApprovalId = null;
            _approvalPanel.Visible = false;
            Height = 200;
        }
    }

    private void UpdateApprovalImage(string? dataUri)
    {
        var prev = _approvalCropBox.Image;
        _approvalCropBox.Image = null;
        prev?.Dispose();
        if (string.IsNullOrWhiteSpace(dataUri)) return;
        try
        {
            int comma = dataUri.IndexOf(',');
            string b64 = comma >= 0 ? dataUri[(comma + 1)..] : dataUri;
            byte[] bytes = Convert.FromBase64String(b64);
            using var ms = new MemoryStream(bytes);
            _approvalCropBox.Image = new Bitmap(ms);
        }
        catch { }
    }

    private void LaunchGoal()
    {
        string goal = _goalBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(goal)) return;
        _goalBox.Clear();
        _tickerLabel.Text = $"Starting ({_selectedPlaybook}): {goal}";
        _ = Task.Run(() => _pilot.StartMissionAsync(goal, source: "hud", playbook: _selectedPlaybook));
    }
}

/// <summary>
/// Manages dynamic global hotkey registration (Ctrl+Alt+Space HUD, Ctrl+Alt+Esc Kill-Switch — registered ONLY
/// when PcPilotConfig.Enabled == true), top-left corner abort monitoring, Active-Control Strip, and Quick HUD.
/// </summary>
public sealed class PcPilotQuickHudController : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_SPACE = 0x20;
    private const uint VK_ESCAPE = 0x1B;
    private const int HOTKEY_PILOT_HUD = 0x7101;
    private const int HOTKEY_PILOT_KILL = 0x7102;

    private readonly PcPilotService _pilot;
    private readonly MobileRemoteAndVoiceAlertsService _voice;
    private readonly IDesktopInputActuator _actuator;
    private readonly bool _headlessOrIsolated;
    private readonly SynchronizationContext? _uiSync;
    private readonly HotkeyMessageWindow _hotkeyWindow;
    private readonly System.Windows.Forms.Timer _cornerTimer;
    private PcPilotQuickHudForm? _hudForm;
    private PcPilotActiveStripForm? _activeStrip;
    private bool _hudRegistered;
    private bool _killRegistered;
    private bool _disposed;

    public static bool ShouldRegisterHotkeys(bool pilotEnabled, bool headlessOrIsolated)
        => pilotEnabled && !headlessOrIsolated;

    public static bool IsCornerAbortPosition(int x, int y, int virtualLeft, int virtualTop)
        => x >= virtualLeft && x <= virtualLeft + 4 && y >= virtualTop && y <= virtualTop + 4;

    public PcPilotQuickHudController(
        PcPilotService pilot,
        MobileRemoteAndVoiceAlertsService voice,
        IDesktopInputActuator actuator,
        bool headlessOrIsolated)
    {
        _pilot = pilot;
        _voice = voice;
        _actuator = actuator;
        _headlessOrIsolated = headlessOrIsolated;
        _uiSync = SynchronizationContext.Current;

        _hotkeyWindow = new HotkeyMessageWindow(OnHotkeyPressed);
        _cornerTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _cornerTimer.Tick += OnCornerTimerTick;

        _pilot.OnEnabledChanged += HandleEnabledChanged;
        _pilot.OnActiveMissionChanged += HandleActiveMissionChanged;

        SyncHotkeysOnUiThread(_pilot.IsEnabled);
    }

    private void HandleEnabledChanged(bool enabled)
        => PostToUi(() => SyncHotkeysOnUiThread(enabled));

    private void HandleActiveMissionChanged(PilotMissionRun? run)
        => PostToUi(() => UpdateOverlayForRun(run));

    private void SyncHotkeysOnUiThread(bool enabled)
    {
        if (_disposed) return;
        bool want = ShouldRegisterHotkeys(enabled, _headlessOrIsolated);
        if (want)
        {
            if (!_hudRegistered)
                _hudRegistered = RegisterHotKey(_hotkeyWindow.Handle, HOTKEY_PILOT_HUD, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_SPACE);
            if (!_killRegistered)
                _killRegistered = RegisterHotKey(_hotkeyWindow.Handle, HOTKEY_PILOT_KILL, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_ESCAPE);

            var conflicts = new List<string>(2);
            if (!_hudRegistered) conflicts.Add("Ctrl+Alt+Space (HUD)");
            if (!_killRegistered) conflicts.Add("Ctrl+Alt+Esc (Kill-Switch)");
            string warn = conflicts.Count > 0
                ? $"Global hotkey conflict — could not register {string.Join(" & ", conflicts)} (already owned by another app). Use the red KILL button or top-left corner abort."
                : "";
            _pilot.ReportHotkeyRegistration(_hudRegistered, _killRegistered, warn);
        }
        else
        {
            if (_hudRegistered)
            {
                _ = UnregisterHotKey(_hotkeyWindow.Handle, HOTKEY_PILOT_HUD);
                _hudRegistered = false;
            }
            if (_killRegistered)
            {
                _ = UnregisterHotKey(_hotkeyWindow.Handle, HOTKEY_PILOT_KILL);
                _killRegistered = false;
            }
            _pilot.ReportHotkeyRegistration(false, false, "");
            _hudForm?.Hide();
            _activeStrip?.Hide();
            _cornerTimer.Stop();
        }
    }

    private void UpdateOverlayForRun(PilotMissionRun? run)
    {
        if (_disposed) return;
        if (run != null && run.Status is "running" or "waiting_approval")
        {
            _activeStrip ??= new PcPilotActiveStripForm();
            _activeStrip.UpdateStatus(run.Status == "waiting_approval"
                ? "PC Pilot waiting for approval — Press Ctrl+Alt+Esc to abort"
                : $"PC Pilot active (Step {run.StepsExecuted}) — Press Ctrl+Alt+Esc to stop");
            if (!_activeStrip.Visible) _activeStrip.Show();
            if (!_cornerTimer.Enabled) _cornerTimer.Start();
            if (run.Status == "waiting_approval")
            {
                _hudForm ??= new PcPilotQuickHudForm(_pilot, _voice);
                _hudForm.RefreshFromPilot();
            }
            else if (_hudForm?.Visible == true)
            {
                _hudForm.RefreshFromPilot();
            }
        }
        else
        {
            _cornerTimer.Stop();
            _activeStrip?.Hide();
            if (_hudForm?.Visible == true) _hudForm.RefreshFromPilot();
        }
    }

    private void OnCornerTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _pilot.CurrentActiveRun == null)
        {
            _cornerTimer.Stop();
            return;
        }
        if (!_pilot.GetConfigSnapshot().CornerAbortEnabled) return;
        var (cx, cy) = _actuator.GetCursorPosition();
        Rectangle vs = SystemInformation.VirtualScreen;
        if (IsCornerAbortPosition(cx, cy, vs.Left, vs.Top))
            _pilot.TriggerKillSwitch("top_left_corner");
    }

    private void OnHotkeyPressed(int id)
    {
        if (_disposed) return;
        if (id == HOTKEY_PILOT_KILL)
        {
            _pilot.TriggerKillSwitch("ctrl_alt_esc");
            return;
        }
        if (id == HOTKEY_PILOT_HUD)
        {
            _hudForm ??= new PcPilotQuickHudForm(_pilot, _voice);
            if (_hudForm.Visible) _hudForm.Hide();
            else _hudForm.FocusInputAndShow();
        }
    }

    private void PostToUi(Action action)
    {
        if (_disposed) return;
        if (_uiSync != null) _uiSync.Post(_ => { if (!_disposed) action(); }, null);
        else action();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pilot.OnEnabledChanged -= HandleEnabledChanged;
        _pilot.OnActiveMissionChanged -= HandleActiveMissionChanged;
        try { _cornerTimer.Stop(); _cornerTimer.Dispose(); } catch { }
        try
        {
            if (_hudRegistered)
                _ = UnregisterHotKey(_hotkeyWindow.Handle, HOTKEY_PILOT_HUD);
            if (_killRegistered)
                _ = UnregisterHotKey(_hotkeyWindow.Handle, HOTKEY_PILOT_KILL);
            _hudRegistered = false;
            _killRegistered = false;
        }
        catch { }
        try { _hotkeyWindow.DestroyHandle(); } catch { }
        try { _hudForm?.Dispose(); } catch { }
        try { _activeStrip?.Dispose(); } catch { }
    }

    private sealed class HotkeyMessageWindow : NativeWindow
    {
        private readonly Action<int> _onHotkey;
        public HotkeyMessageWindow(Action<int> onHotkey)
        {
            _onHotkey = onHotkey;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
                _onHotkey(m.WParam.ToInt32());
            base.WndProc(ref m);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
