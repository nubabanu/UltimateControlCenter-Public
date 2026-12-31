using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace UltimateControlCenter.Services;

/// <summary>
/// Core PC Pilot &amp; Jarvis mission orchestrator:
/// - 3-Layer pipeline: Layer 1 (64 UCC tools + 3 power tools) -&gt; Layer 2 (Native COM UIA) -&gt; Layer 3 (Set-of-Mark Vision + SendInput)
/// - Pre-perception privacy/CAPTCHA gate BEFORE any cloud screenshot/UIA upload
/// - Local {{RESUME_*}} PII substitution right before typing
/// - &lt;50ms Hardware Kill-Switch + modifier key release
/// - Tier-2 Approval Gate (TaskCompletionSource, 5-min timeout)
/// - Decoupled foreground-fullscreen game auto-pause + Background Chore Queue + SSE live stream
/// </summary>
public sealed class PcPilotService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };
    private static readonly JsonSerializerOptions CompactJsonOpts = new(JsonSerializerDefaults.Web);

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _missionGate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, Channel<string>> _sseClients = new();

    private readonly ProcessRunner _runner;
    private readonly IDesktopUiaProvider _uia;
    private readonly IDesktopInputActuator _actuator;
    private readonly IPilotLlmClient _llm;
    private readonly PcPilotPowerTools _powerTools;
    private readonly AiAssistantService? _aiAssistant;
    private readonly Func<bool> _isGamingResolver;
    private readonly string _storageDir;
    private readonly bool _testMode;

    private PcPilotConfig _config = new();
    private PcPilotResumeProfile _resumeProfile = new();
    private List<PilotChoreItem> _chores = new();
    private bool _choreQueueEnabled = false;
    private readonly List<PilotMissionRun> _recentRuns = new();

    private PilotMissionRun? _activeRun;
    private CancellationTokenSource? _activeCts;
    private volatile bool _killRequested;
    private string _killReason = "";
    private PilotApprovalRequest? _pendingApproval;
    private TaskCompletionSource<bool>? _pendingApprovalTcs;
    private CancellationTokenSource? _choreLoopCts;
    private bool _hudHotkeyRegistered;
    private bool _killHotkeyRegistered;
    private string _hotkeyConflictWarning = "";
    private volatile bool _disposed;

    public event Action<bool>? OnEnabledChanged;
    public event Action<PilotMissionRun?>? OnActiveMissionChanged;

    public PcPilotService(
        ProcessRunner runner,
        IDesktopUiaProvider uia,
        IDesktopInputActuator actuator,
        IPilotLlmClient llm,
        PcPilotPowerTools powerTools,
        AiAssistantService aiAssistant,
        GameMetricsOverlayService gameOverlay)
        : this(
            runner,
            uia,
            actuator,
            llm,
            powerTools,
            aiAssistant,
            () => gameOverlay.GetLiveSnapshot().IsGameActive || NativeAutomationWatchersService.IsForegroundWindowFullscreenOnAnyScreen(),
            Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter"),
            testMode: false)
    {
    }

    private PcPilotService(
        ProcessRunner runner,
        IDesktopUiaProvider uia,
        IDesktopInputActuator actuator,
        IPilotLlmClient llm,
        PcPilotPowerTools powerTools,
        AiAssistantService? aiAssistant,
        Func<bool> isGamingResolver,
        string storageDir,
        bool testMode)
    {
        _runner = runner;
        _uia = uia;
        _actuator = actuator;
        _llm = llm;
        _powerTools = powerTools;
        _aiAssistant = aiAssistant;
        _isGamingResolver = isGamingResolver;
        _storageDir = storageDir;
        _testMode = testMode;

        LoadStateFromDisk();

        if (!_testMode)
        {
            _choreLoopCts = new CancellationTokenSource();
            _ = Task.Run(() => RunChoreWorkerLoopAsync(_choreLoopCts.Token));
        }
    }

    internal static PcPilotService CreateForTests(
        IDesktopUiaProvider uia,
        IDesktopInputActuator actuator,
        IPilotLlmClient llm,
        Func<bool>? isGamingResolver = null)
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"ucc_pilot_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        return CreateForTestsWithDir(uia, actuator, llm, tmpDir, isGamingResolver);
    }

    internal static PcPilotService CreateForTestsWithDir(
        IDesktopUiaProvider uia,
        IDesktopInputActuator actuator,
        IPilotLlmClient llm,
        string storageDir,
        Func<bool>? isGamingResolver = null)
    {
        Directory.CreateDirectory(storageDir);
        var runner = new ProcessRunner();
        return new PcPilotService(
            runner,
            uia,
            actuator,
            llm,
            new PcPilotPowerTools(runner),
            aiAssistant: null,
            isGamingResolver ?? (() => false),
            storageDir,
            testMode: true);
    }

    internal void ReportHotkeyRegistration(bool hudRegistered, bool killSwitchRegistered, string? conflictNote = null)
    {
        lock (_stateLock)
        {
            _hudHotkeyRegistered = hudRegistered;
            _killHotkeyRegistered = killSwitchRegistered;
            _hotkeyConflictWarning = (conflictNote ?? "").Trim();
        }
        EmitSse("config_updated", new { hudRegistered, killSwitchRegistered, conflictWarning = _hotkeyConflictWarning });
    }

    public bool ShouldPauseForGaming()
        => GetConfigSnapshot().AutoPauseWhileGaming && IsFullscreenGameActive();

    private static PilotMissionRun CloneRunUnlocked(PilotMissionRun r) => new()
    {
        RunId = r.RunId,
        Goal = r.Goal,
        Source = r.Source,
        Playbook = r.Playbook,
        Status = r.Status,
        StatusMessage = r.StatusMessage,
        ProviderUsed = r.ProviderUsed,
        StepsExecuted = r.StepsExecuted,
        StartedAtUtc = r.StartedAtUtc,
        CompletedAtUtc = r.CompletedAtUtc,
        Steps = r.Steps.ToList()
    };

    internal void EnableForTests()
    {
        lock (_stateLock) _config.Enabled = true;
    }

    public bool IsEnabled
    {
        get { lock (_stateLock) return _config.Enabled; }
    }

    public PilotApprovalRequest? CurrentPendingApproval
    {
        get { lock (_stateLock) return _pendingApproval; }
    }

    public PilotMissionRun? CurrentActiveRun
    {
        get { lock (_stateLock) return _activeRun != null ? CloneRunUnlocked(_activeRun) : null; }
    }

    public PcPilotConfig GetConfigSnapshot()
    {
        lock (_stateLock) return _config.Clone();
    }

    public bool IsFullscreenGameActive()
    {
        try { return _isGamingResolver(); }
        catch { return false; }
    }

    public object GetStatusSnapshot()
    {
        PcPilotConfig cfg;
        PilotMissionRun? active;
        PilotApprovalRequest? pending;
        int runCount;
        int queuedChores;
        bool queueEnabled;
        bool hudReg;
        bool killReg;
        string conflictWarn;

        lock (_stateLock)
        {
            cfg = _config.Clone();
            active = _activeRun != null ? CloneRunUnlocked(_activeRun) : null;
            pending = _pendingApproval;
            runCount = _recentRuns.Count;
            queuedChores = _chores.Count(c => c.Status == "queued");
            queueEnabled = _choreQueueEnabled;
            hudReg = _hudHotkeyRegistered;
            killReg = _killHotkeyRegistered;
            conflictWarn = _hotkeyConflictWarning;
        }

        bool hasGatewayKey = !string.IsNullOrWhiteSpace(cfg.CustomGatewayApiKey);
        cfg.CustomGatewayApiKey = MaskSecret(cfg.CustomGatewayApiKey);
        var (isElevated, zeroUacTaskInstalled) = _testMode
            ? (false, false)
            : _powerTools.GetAdminModeStatus();

        return new
        {
            ok = true,
            enabled = cfg.Enabled,
            isElevated,
            zeroUacAdminTaskInstalled = zeroUacTaskInstalled,
            running = active != null && active.Status is "running" or "waiting_approval",
            fullscreenGameActive = IsFullscreenGameActive(),
            hasCustomGatewayApiKey = hasGatewayKey,
            config = cfg,
            activeRun = active,
            pendingApproval = pending,
            recentRunCount = runCount,
            choreQueueEnabled = queueEnabled,
            queuedChoreCount = queuedChores,
            hotkeys = new
            {
                hud = "Ctrl+Alt+Space",
                killSwitch = "Ctrl+Alt+Esc",
                voice = "Ctrl+Alt+V",
                registered = hudReg && killReg,
                hudRegistered = hudReg,
                killSwitchRegistered = killReg,
                conflictWarning = conflictWarn
            }
        };
    }

    public PcPilotConfig UpdateConfig(JsonElement patch)
    {
        bool prevEnabled;
        PcPilotConfig updated;

        lock (_stateLock)
        {
            prevEnabled = _config.Enabled;
            var cfg = _config.Clone();

            if (patch.ValueKind == JsonValueKind.Object)
            {
                if (TryGetBool(patch, "enabled", out bool en)) cfg.Enabled = en;
                if (TryGetString(patch, "safetyPreset", out string? preset) && !string.IsNullOrWhiteSpace(preset))
                    PcPilotPolicyEngine.ApplyPreset(cfg, preset);

                // Individual per-rule toggles (if provided after preset, apply cleanly)
                bool anyRuleOverride = false;
                if (TryGetBool(patch, "prePerceptionPrivacyShield", out bool b1)) { cfg.PrePerceptionPrivacyShield = b1; anyRuleOverride = true; }
                if (TryGetBool(patch, "useLocalPiiPlaceholders", out bool b2)) { cfg.UseLocalPiiPlaceholders = b2; anyRuleOverride = true; }
                if (TryGetBool(patch, "strictDraftBeforeSubmit", out bool b3)) { cfg.StrictDraftBeforeSubmit = b3; anyRuleOverride = true; }
                if (TryGetBool(patch, "failClosedUnlabeledVisionClicks", out bool b4)) { cfg.FailClosedUnlabeledVisionClicks = b4; anyRuleOverride = true; }
                if (TryGetBool(patch, "failClosedFormEnterSubmit", out bool b5)) { cfg.FailClosedFormEnterSubmit = b5; anyRuleOverride = true; }
                if (TryGetBool(patch, "allowAutoFileDelete", out bool b6)) { cfg.AllowAutoFileDelete = b6; anyRuleOverride = true; }
                if (TryGetBool(patch, "allowAutoRegistryWrite", out bool b7)) { cfg.AllowAutoRegistryWrite = b7; anyRuleOverride = true; }
                if (TryGetBool(patch, "allowAutoPowerShell", out bool b8)) { cfg.AllowAutoPowerShell = b8; anyRuleOverride = true; }
                if (TryGetBool(patch, "allowElevatedRunAsPowerShell", out bool b9)) { cfg.AllowElevatedRunAsPowerShell = b9; anyRuleOverride = true; }

                if (anyRuleOverride && !patch.TryGetProperty("safetyPreset", out _))
                    cfg.SafetyPreset = "Custom";

                if (TryGetString(patch, "preferredProviderMode", out string? mode) && !string.IsNullOrWhiteSpace(mode))
                    cfg.PreferredProviderMode = mode.Trim().ToLowerInvariant() == "custom_gateway" ? "custom_gateway" : "auto";
                if (TryGetString(patch, "customGatewayUrl", out string? gwUrl))
                    cfg.CustomGatewayUrl = (gwUrl ?? "").Trim();
                if (TryGetString(patch, "customGatewayModel", out string? gwModel))
                    cfg.CustomGatewayModel = (gwModel ?? "").Trim();
                if (TryGetBool(patch, "clearCustomGatewayApiKey", out bool clearKey) && clearKey)
                    cfg.CustomGatewayApiKey = "";
                else if (TryGetString(patch, "customGatewayApiKey", out string? gwKey)
                         && !string.IsNullOrWhiteSpace(gwKey)
                         && !gwKey.Trim().StartsWith("***", StringComparison.Ordinal))
                    cfg.CustomGatewayApiKey = gwKey.Trim();

                if (TryGetBool(patch, "allowCloudEdgeFallback", out bool fallback)) cfg.AllowCloudEdgeFallback = fallback;
                if (TryGetInt(patch, "maxStepsPerMission", out int maxSteps)) cfg.MaxStepsPerMission = Math.Clamp(maxSteps, 1, 60);
                if (TryGetBool(patch, "cornerAbortEnabled", out bool corner)) cfg.CornerAbortEnabled = corner;
                if (TryGetBool(patch, "autoPauseWhileGaming", out bool pauseGame)) cfg.AutoPauseWhileGaming = pauseGame;
            }

            _config = cfg;
            updated = cfg.Clone();
            SaveConfigUnlocked();
        }

        if (prevEnabled != updated.Enabled)
        {
            if (!updated.Enabled)
                TriggerKillSwitch("disabled");
            try { OnEnabledChanged?.Invoke(updated.Enabled); } catch { }
        }

        EmitSse("config_updated", new { enabled = updated.Enabled, safetyPreset = updated.SafetyPreset });
        updated.CustomGatewayApiKey = MaskSecret(updated.CustomGatewayApiKey);
        return updated;
    }

    public PcPilotResumeProfile GetResumeProfile()
    {
        lock (_stateLock)
        {
            return new PcPilotResumeProfile
            {
                FullName = _resumeProfile.FullName,
                Email = _resumeProfile.Email,
                Phone = _resumeProfile.Phone,
                Location = _resumeProfile.Location,
                LinkedInUrl = _resumeProfile.LinkedInUrl,
                GitHubUrl = _resumeProfile.GitHubUrl,
                PortfolioUrl = _resumeProfile.PortfolioUrl,
                SummaryText = _resumeProfile.SummaryText,
                RolePreferences = _resumeProfile.RolePreferences
            };
        }
    }

    public PcPilotResumeProfile UpdateResumeProfile(PcPilotResumeProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        lock (_stateLock)
        {
            _resumeProfile = new PcPilotResumeProfile
            {
                FullName = (profile.FullName ?? "").Trim(),
                Email = (profile.Email ?? "").Trim(),
                Phone = (profile.Phone ?? "").Trim(),
                Location = (profile.Location ?? "").Trim(),
                LinkedInUrl = (profile.LinkedInUrl ?? "").Trim(),
                GitHubUrl = (profile.GitHubUrl ?? "").Trim(),
                PortfolioUrl = (profile.PortfolioUrl ?? "").Trim(),
                SummaryText = (profile.SummaryText ?? "").Trim(),
                RolePreferences = (profile.RolePreferences ?? "").Trim()
            };
            SaveResumeProfileUnlocked();
            return GetResumeProfile();
        }
    }

    public IReadOnlyList<PilotMissionRun> GetRecentRuns(int limit = 20)
    {
        lock (_stateLock)
            return _recentRuns.Take(Math.Clamp(limit, 1, 50)).Select(CloneRunUnlocked).ToList();
    }

    public IReadOnlyList<PilotChoreItem> GetChoreQueue()
    {
        lock (_stateLock) return _chores.ToList();
    }

    public bool IsChoreQueueEnabled
    {
        get { lock (_stateLock) return _choreQueueEnabled; }
    }

    public PilotChoreItem AddChore(string goal, string playbook = "desktop")
    {
        var item = new PilotChoreItem
        {
            Goal = (goal ?? "").Trim(),
            Playbook = NormalizePlaybook(playbook),
            Status = "queued",
            CreatedAtUtc = DateTime.UtcNow
        };
        int count;
        lock (_stateLock)
        {
            _chores.Add(item);
            count = _chores.Count;
            SaveQueueUnlocked();
        }
        EmitSse("queue_updated", new { count });
        return item;
    }

    public bool RemoveChore(string choreId)
    {
        bool removed;
        int count;
        lock (_stateLock)
        {
            removed = _chores.RemoveAll(c => c.Id.Equals(choreId, StringComparison.OrdinalIgnoreCase)) > 0;
            count = _chores.Count;
            if (removed) SaveQueueUnlocked();
        }
        if (removed) EmitSse("queue_updated", new { count });
        return removed;
    }

    public bool SetChoreQueueEnabled(bool enabled)
    {
        lock (_stateLock)
        {
            _choreQueueEnabled = enabled;
            SaveQueueUnlocked();
        }
        EmitSse("queue_updated", new { enabled });
        return enabled;
    }

    public Task<(bool Ok, string Message)> InstallZeroUacAdminTaskAsync(CancellationToken ct = default)
        => _powerTools.InstallZeroUacAdminTaskAsync(ct);

    public Task<(bool Ok, string Message)> RemoveZeroUacAdminTaskAsync(CancellationToken ct = default)
        => _powerTools.RemoveZeroUacAdminTaskAsync(ct);

    public (bool Ok, string Message, bool WillExitCurrent) RelaunchElevated()
        => _powerTools.RelaunchUccElevated();

    public (bool Ok, string Message) TriggerKillSwitch(string reason = "hotkey")
    {
        CancellationTokenSource? ctsToCancel;
        TaskCompletionSource<bool>? pendingTcs;
        PilotMissionRun? run;

        lock (_stateLock)
        {
            _killRequested = true;
            _killReason = reason;
            ctsToCancel = _activeCts;
            pendingTcs = _pendingApprovalTcs;
            _pendingApproval = null;
            _pendingApprovalTcs = null;
            run = _activeRun;
        }

        try { ctsToCancel?.Cancel(); } catch { }
        try { pendingTcs?.TrySetCanceled(); } catch { }
        try { _actuator.ReleaseAllModifierKeys(); } catch { }

        EmitSse("kill_switch", new { reason, hadActiveRun = run != null });
        if (!_testMode)
            _runner.Log("PC Pilot", $"Kill-Switch triggered ({reason}) — modifiers released.");

        return (true, $"Kill-Switch activated ({reason}) — all automation aborted and modifier keys released.");
    }

    public (bool Ok, string Message) ApprovePendingStep(string approvalId)
        => ResolvePendingApproval(approvalId, approved: true);

    public (bool Ok, string Message) DenyPendingStep(string approvalId)
        => ResolvePendingApproval(approvalId, approved: false);

    private (bool Ok, string Message) ResolvePendingApproval(string approvalId, bool approved)
    {
        TaskCompletionSource<bool>? tcs;
        lock (_stateLock)
        {
            if (_pendingApproval == null || _pendingApprovalTcs == null)
                return (false, "No pending approval request.");
            if (!string.IsNullOrWhiteSpace(approvalId)
                && !_pendingApproval.ApprovalId.Equals(approvalId, StringComparison.OrdinalIgnoreCase))
                return (false, "Approval ID mismatch.");

            tcs = _pendingApprovalTcs;
            _pendingApproval = null;
            _pendingApprovalTcs = null;
        }

        tcs.TrySetResult(approved);
        EmitSse("approval_resolved", new { approvalId, approved });
        return (true, approved ? "Step approved — continuing mission." : "Step denied by user.");
    }

    public async Task<PilotMissionRun> StartMissionAsync(
        string goal,
        string source = "ui",
        string playbook = "desktop",
        CancellationToken externalCt = default)
    {
        string cleanGoal = (goal ?? "").Trim();
        string normSource = string.IsNullOrWhiteSpace(source) ? "ui" : source.Trim().ToLowerInvariant();
        string normPlaybook = NormalizePlaybook(playbook);

        var run = new PilotMissionRun
        {
            RunId = $"pilot-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..28],
            Goal = cleanGoal,
            Source = normSource,
            Playbook = normPlaybook,
            Status = "running",
            StartedAtUtc = DateTime.UtcNow
        };

        if (string.IsNullOrWhiteSpace(cleanGoal))
        {
            run.Status = "failed";
            run.StatusMessage = "Mission goal cannot be empty.";
            run.CompletedAtUtc = DateTime.UtcNow;
            return run;
        }

        PcPilotConfig cfg = GetConfigSnapshot();
        if (!cfg.Enabled)
        {
            run.Status = "failed";
            run.StatusMessage = "PC Pilot is disabled. Turn on 'Enable PC Pilot' first.";
            run.CompletedAtUtc = DateTime.UtcNow;
            return run;
        }

        // Decoupled fullscreen-game guard for unsolicited voice & background queue missions
        if (normSource is "voice" or "queue" && cfg.AutoPauseWhileGaming && IsFullscreenGameActive())
        {
            run.Status = "paused_gaming";
            run.StatusMessage = "Paused automatically while a fullscreen 3D game is active.";
            run.CompletedAtUtc = DateTime.UtcNow;
            RecordCompletedRun(run);
            EmitSse("mission_finished", run);
            return run;
        }

        if (!await _missionGate.WaitAsync(0, externalCt))
        {
            run.Status = "failed";
            run.StatusMessage = "Another PC Pilot mission is already running.";
            run.CompletedAtUtc = DateTime.UtcNow;
            return run;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        lock (_stateLock)
        {
            _killRequested = false;
            _killReason = "";
            _activeCts = linkedCts;
            _activeRun = run;
        }

        NotifyActiveRunChanged(run);
        EmitSse("mission_started", run);

        var historyTranscript = new List<string>(24);
        bool forceVisionNext = normPlaybook == "visual_qa";
        string systemPrompt = BuildSystemPrompt(normPlaybook, cfg);

        try
        {
            for (int step = 1; step <= cfg.MaxStepsPerMission; step++)
            {
                linkedCts.Token.ThrowIfCancellationRequested();

                if (normSource is "voice" or "queue" && cfg.AutoPauseWhileGaming && IsFullscreenGameActive())
                {
                    run.Status = "paused_gaming";
                    run.StatusMessage = "Paused mid-mission because a fullscreen game became active.";
                    break;
                }

                // 1. Capture live Windows UIA tree (Layer 2)
                UiSnapshot snap = _uia.CaptureForegroundSnapshot();

                // 2. Pre-Perception Privacy & CAPTCHA Shield — runs locally BEFORE any cloud screenshot/LLM call!
                PolicyDecision preCheck = PcPilotPolicyEngine.CheckPrePerceptionPrivacy(
                    snap, snap.WindowTitle, snap.ProcessName, cfg);
                if (preCheck.Tier is PilotTier.PauseHuman or PilotTier.Blocked)
                {
                    run.Status = preCheck.Tier == PilotTier.PauseHuman ? "paused_human" : "failed";
                    run.StatusMessage = preCheck.Reason;
                    RecordStep(run, new PilotAuditEntry
                    {
                        Step = step,
                        Layer = "Policy",
                        ActionKind = "pre_perception_gate",
                        Summary = preCheck.Rule,
                        Tier = preCheck.Tier.ToString(),
                        Ok = false,
                        Detail = preCheck.Reason
                    });
                    break;
                }

                // 3. Optional Set-of-Mark Vision screenshot ONLY when needed (<3 UIA controls or visual QA / fallback)
                string? imageDataUri = null;
                bool useVision = !_testMode && (forceVisionNext || snap.Elements.Count < 3);
                forceVisionNext = false;
                if (useVision)
                {
                    imageDataUri = TryCaptureSetOfMarkDataUri(snap);
                }

                // 4. Plan next single action via flexible per-PC LLM client (keep total prompt inside ucc_cloud_turbo 5k-char budget!)
                string compactTree = _uia.FormatCompactTree(snap, maxChars: 4000);
                int budget = cfg.PreferredProviderMode.Equals("custom_gateway", StringComparison.OrdinalIgnoreCase) ? 7500 : 4500;
                var (stepSysPrompt, userPrompt) = TrimPromptsForBudget(systemPrompt, cleanGoal, step, cfg.MaxStepsPerMission, compactTree, historyTranscript, budget);
                var llmRes = await _llm.CompleteStepAsync(stepSysPrompt, userPrompt, imageDataUri, cfg, linkedCts.Token);
                if (!llmRes.Ok)
                {
                    run.Status = "failed";
                    run.StatusMessage = llmRes.Error ?? "LLM planner failed.";
                    RecordStep(run, new PilotAuditEntry
                    {
                        Step = step,
                        Layer = "Planner",
                        ActionKind = "llm_error",
                        Summary = llmRes.ProviderUsed,
                        Tier = "Error",
                        Provider = llmRes.ProviderUsed,
                        Ok = false,
                        Detail = run.StatusMessage
                    });
                    break;
                }

                run.ProviderUsed = llmRes.ProviderUsed;
                var parsed = DesktopVisionAnnotator.ParsePilotActionResponse(llmRes.RawJson);
                if (!parsed.Ok || parsed.Action == null)
                {
                    // One automatic JSON format-repair retry
                    string repairPrompt = userPrompt + "\n\nIMPORTANT: Your previous response was NOT valid JSON. Reply with ONLY a single raw JSON object with a \"kind\" field.";
                    var retryRes = await _llm.CompleteStepAsync(systemPrompt, repairPrompt, null, cfg, linkedCts.Token);
                    parsed = DesktopVisionAnnotator.ParsePilotActionResponse(retryRes.RawJson);
                    if (!parsed.Ok || parsed.Action == null)
                    {
                        run.Status = "failed";
                        run.StatusMessage = $"Planner returned invalid action JSON: {parsed.Error}";
                        break;
                    }
                }

                PilotAction action = parsed.Action;
                linkedCts.Token.ThrowIfCancellationRequested();

                // 5. Policy classification (Preset + 9 toggles + non-overridable safety floor + ToolCatalog mutating flag)
                bool isToolMutating = action.Kind != "ucc_tool" || (_aiAssistant?.IsToolMutating(action.Tool) ?? true);
                PolicyDecision decision = PcPilotPolicyEngine.ClassifyAction(
                    action, snap, snap.WindowTitle, snap.ProcessName, cfg, isToolMutating);

                if (decision.Tier == PilotTier.Blocked)
                {
                    run.Status = "failed";
                    run.StatusMessage = decision.Reason;
                    RecordStep(run, new PilotAuditEntry
                    {
                        Step = step,
                        Layer = "Policy",
                        ActionKind = action.Kind,
                        Summary = action.Reason,
                        Tier = PilotTier.Blocked.ToString(),
                        Provider = run.ProviderUsed,
                        Ok = false,
                        Detail = decision.Reason
                    });
                    break;
                }

                if (decision.Tier == PilotTier.PauseHuman)
                {
                    run.Status = "paused_human";
                    run.StatusMessage = decision.Reason;
                    RecordStep(run, new PilotAuditEntry
                    {
                        Step = step,
                        Layer = "Policy",
                        ActionKind = action.Kind,
                        Summary = action.Reason,
                        Tier = PilotTier.PauseHuman.ToString(),
                        Provider = run.ProviderUsed,
                        Ok = false,
                        Detail = decision.Reason
                    });
                    break;
                }

                if (decision.Tier == PilotTier.Confirm)
                {
                    bool approved = await WaitForTier2ApprovalAsync(run, step, action, snap, decision, linkedCts.Token);
                    if (!approved)
                    {
                        run.Status = "paused_human";
                        run.StatusMessage = $"Step {step} ('{action.Kind}') was denied or timed out at Tier-2 approval.";
                        RecordStep(run, new PilotAuditEntry
                        {
                            Step = step,
                            Layer = "Approval",
                            ActionKind = action.Kind,
                            Summary = action.Reason,
                            Tier = PilotTier.Confirm.ToString(),
                            Provider = run.ProviderUsed,
                            Ok = false,
                            Detail = run.StatusMessage
                        });
                        break;
                    }
                }

                // 6. Execute approved action across Layers 1 / 2 / 3
                if (action.Kind == "done")
                {
                    run.StepsExecuted = step;
                    run.Status = "completed";
                    run.StatusMessage = string.IsNullOrWhiteSpace(action.Reason) ? "Mission completed." : action.Reason;
                    RecordStep(run, new PilotAuditEntry
                    {
                        Step = step,
                        Layer = "Planner",
                        ActionKind = "done",
                        Summary = run.StatusMessage,
                        Tier = decision.Tier.ToString(),
                        Provider = run.ProviderUsed,
                        Ok = true,
                        Detail = run.StatusMessage
                    });
                    break;
                }

                if (action.Kind == "vision_fallback")
                {
                    forceVisionNext = true;
                    historyTranscript.Add($"Step {step}: requested Set-of-Mark screenshot for next turn.");
                    continue;
                }

                var (execOk, execLayer, execDetail) = await ExecuteActionAsync(action, snap, cfg, linkedCts.Token);
                run.StepsExecuted = step;
                RecordStep(run, new PilotAuditEntry
                {
                    Step = step,
                    Layer = execLayer,
                    ActionKind = action.Kind,
                    Summary = string.IsNullOrWhiteSpace(action.Reason) ? action.Kind : action.Reason,
                    Tier = decision.Tier.ToString(),
                    Provider = run.ProviderUsed,
                    Ok = execOk,
                    Detail = execDetail
                });
                historyTranscript.Add($"Step {step} [{execLayer}/{action.Kind}] ok={execOk}: {ProcessRunner.SanitizeSingleLine(execDetail, 180)}");

                if (step == cfg.MaxStepsPerMission && run.Status == "running")
                {
                    run.Status = "completed";
                    run.StatusMessage = $"Reached max step budget ({cfg.MaxStepsPerMission}).";
                }
            }
        }
        catch (OperationCanceledException)
        {
            _actuator.ReleaseAllModifierKeys();
            run.Status = _killRequested ? "killed" : "failed";
            run.StatusMessage = _killRequested
                ? $"Aborted immediately by Kill-Switch ({_killReason})."
                : "Mission cancelled.";
        }
        catch (Exception ex)
        {
            _actuator.ReleaseAllModifierKeys();
            run.Status = "failed";
            run.StatusMessage = $"Mission error: {ex.Message}";
        }
        finally
        {
            PilotMissionRun snapshot;
            lock (_stateLock)
            {
                run.CompletedAtUtc = DateTime.UtcNow;
                snapshot = CloneRunUnlocked(run);
                _activeRun = null;
                _activeCts = null;
                _pendingApproval = null;
                _pendingApprovalTcs = null;
            }
            RecordCompletedRun(snapshot);
            NotifyActiveRunChanged(null);
            EmitSse("mission_finished", snapshot);
            try { if (!_disposed) _missionGate.Release(); } catch (ObjectDisposedException) { }
        }

        return run;
    }

    private async Task<bool> WaitForTier2ApprovalAsync(
        PilotMissionRun run,
        int step,
        PilotAction action,
        UiSnapshot snap,
        PolicyDecision decision,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? cropUri = null;
        if (!_testMode)
        {
            var (tx, ty) = ResolveTargetCoords(action, snap);
            if (tx >= 0 && ty >= 0)
                cropUri = TryCaptureTargetCropDataUri(tx, ty);
        }

        var req = new PilotApprovalRequest
        {
            ApprovalId = Guid.NewGuid().ToString("N")[..12],
            RunId = run.RunId,
            StepNumber = step,
            ActionKind = action.Kind,
            TargetSummary = BuildActionTargetSummary(action, snap),
            Reason = decision.Reason,
            Rule = decision.Rule,
            CropPreviewDataUri = cropUri,
            CreatedAtUtc = DateTime.UtcNow
        };

        lock (_stateLock)
        {
            run.Status = "waiting_approval";
            run.StatusMessage = decision.Reason;
            _pendingApproval = req;
            _pendingApprovalTcs = tcs;
        }

        NotifyActiveRunChanged(run);
        EmitSse("approval_required", req);

        using var reg = ct.Register(() => tcs.TrySetCanceled());
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(5));
        using var timeoutReg = timeoutCts.Token.Register(() => tcs.TrySetResult(false));

        bool approved = await tcs.Task;
        lock (_stateLock)
        {
            if (run.Status == "waiting_approval")
            {
                run.Status = "running";
                run.StatusMessage = approved ? "Approved — executing step..." : "Denied by user.";
            }
        }
        NotifyActiveRunChanged(run);
        return approved;
    }

    private async Task<(bool Ok, string Layer, string Detail)> ExecuteActionAsync(
        PilotAction action,
        UiSnapshot snap,
        PcPilotConfig cfg,
        CancellationToken ct)
    {
        switch (action.Kind)
        {
            case "wait":
                await Task.Delay(Math.Clamp(action.WaitMs, 100, 5000), ct);
                return (true, "Control", $"Waited {Math.Clamp(action.WaitMs, 100, 5000)}ms.");

            case "ucc_tool":
                if (_aiAssistant == null)
                    return (false, "Layer1", "AiAssistantService is not attached.");
                var toolRes = await _aiAssistant.ExecuteToolForPilotAsync(action.Tool, action.Args);
                return (toolRes.ok, "Layer1", toolRes.message);

            case "pilot_recycle_file":
            case "pilot_registry_set_hkcu":
            case "pilot_run_powershell":
                var pwr = await _powerTools.ExecutePowerToolAsync(action.Kind, action.Args, cfg, ct);
                return (pwr.Ok, "Layer1-Power", pwr.Message);

            case "uia_click":
                var target = snap.Elements.FirstOrDefault(e => e.Id == action.ElementId);
                if (target == null)
                    return (false, "Layer2-UIA", $"Element #{action.ElementId} not found in current UIA tree.");
                var clickRes = _actuator.ClickAbsolute(target.CenterX, target.CenterY, action.Button, action.DoubleClick, snap.ProcessName);
                return (clickRes.Ok, "Layer2-UIA", clickRes.Message);

            case "vision_click":
                var vClick = _actuator.ClickAbsolute(action.X, action.Y, action.Button, action.DoubleClick, snap.ProcessName);
                return (vClick.Ok, "Layer3-Vision", vClick.Message);

            case "type_text":
                string rawText = action.Text ?? "";
                string finalText = cfg.UseLocalPiiPlaceholders
                    ? PcPilotPolicyEngine.SubstituteLocalPiiPlaceholders(rawText, GetResumeProfile())
                    : rawText;
                var typeRes = _actuator.TypeUnicodeText(finalText, snap.ProcessName);
                return (typeRes.Ok, "Layer3-Input", typeRes.Message);

            case "hotkey":
                var hkRes = _actuator.SendHotkeyChord(action.Keys, snap.ProcessName);
                return (hkRes.Ok, "Layer3-Input", hkRes.Message);

            case "scroll":
                var scRes = _actuator.ScrollWheel(action.ScrollDelta == 0 ? -360 : action.ScrollDelta, snap.ProcessName);
                return (scRes.Ok, "Layer3-Input", scRes.Message);

            case "focus_window":
                var focRes = _actuator.FocusWindow(new IntPtr(action.TargetHwnd));
                return (focRes.Ok, "Layer2-Window", focRes.Message);

            default:
                return (false, "Unknown", $"Unsupported action kind '{action.Kind}'.");
        }
    }

    private string BuildSystemPrompt(string playbook, PcPilotConfig cfg)
    {
        var sb = new StringBuilder(1600);
        sb.AppendLine("You are Ultimate Control Center's PC Pilot & Jarvis desktop automation agent on Windows 11.");
        sb.AppendLine("Prefer Layer 1 structured tools (`ucc_tool`, `pilot_recycle_file`, `pilot_registry_set_hkcu`, `pilot_run_powershell`) before Layer 2 UIA (`uia_click`), and Layer 3 (`vision_click`, `type_text`, `hotkey`, `scroll`) last.");
        sb.AppendLine("NEVER attempt to solve CAPTCHAs or bypass anti-cheat windows.");
        if (cfg.UseLocalPiiPlaceholders)
            sb.AppendLine("For personal form details, emit placeholders {{RESUME_NAME}}, {{RESUME_EMAIL}}, {{RESUME_PHONE}}, {{RESUME_LOCATION}}, {{RESUME_LINKEDIN}}, {{RESUME_GITHUB}}, {{RESUME_PORTFOLIO}} in `type_text` — UCC substitutes them locally.");
        if (playbook == "job_draft")
            sb.AppendLine("PLAYBOOK: Job Draft — fill application fields cleanly and stop before final Submit.");
        else if (playbook == "find_mod")
            sb.AppendLine("PLAYBOOK: Find Mod — prefer UCC library/mod tools first, verify versions before downloading.");
        else if (playbook == "visual_qa")
            sb.AppendLine("PLAYBOOK: Visual QA — inspect the rendered UI for layout/DPI/clipping bugs and report findings in `done.reason`.");

        if (_aiAssistant != null)
        {
            var toolNames = _aiAssistant.GetPilotToolCatalog().Select(t => t.Name);
            sb.AppendLine("Available UCC tools: " + string.Join(", ", toolNames));
        }

        sb.AppendLine("Reply with STRICT JSON ONLY (one action per turn):");
        sb.AppendLine("{\"kind\":\"ucc_tool|pilot_recycle_file|pilot_registry_set_hkcu|pilot_run_powershell|uia_click|vision_click|type_text|hotkey|scroll|focus_window|vision_fallback|wait|done\",\"tool\":\"\",\"args\":{},\"elementId\":0,\"x\":0,\"y\":0,\"button\":\"left\",\"doubleClick\":false,\"text\":\"\",\"keys\":\"\",\"scrollDelta\":0,\"waitMs\":500,\"reason\":\"short explanation\"}");
        return sb.ToString();
    }

    internal static (string Sys, string User) TrimPromptsForBudget(
        string sysPrompt,
        string goal,
        int step,
        int maxSteps,
        string compactTree,
        List<string> history,
        int maxCombinedChars = 4500)
    {
        int cap = Math.Max(1200, maxCombinedChars);
        string sys = sysPrompt.Length > cap / 2 ? sysPrompt[..(cap / 2)] : sysPrompt;
        int userBudget = Math.Max(400, cap - sys.Length);

        var header = new StringBuilder(512);
        header.AppendLine($"GOAL: {goal}");
        header.AppendLine($"STEP: {step}/{maxSteps}");
        if (history.Count > 0)
        {
            header.AppendLine("RECENT STEPS:");
            foreach (string h in history.TakeLast(4))
            {
                string line = "- " + (h.Length > 120 ? h[..120] + "…" : h);
                if (header.Length + line.Length + 60 > userBudget / 2) break;
                header.AppendLine(line);
            }
        }
        header.AppendLine("ACTIVE UI TREE:");

        int treeBudget = Math.Max(80, userBudget - header.Length - 20);
        string tree = compactTree.Length > treeBudget
            ? compactTree[..treeBudget] + "\n...(trimmed)"
            : compactTree;
        string user = header.ToString() + tree;
        if (sys.Length + user.Length > cap)
            user = user[..Math.Max(1, cap - sys.Length)];
        return (sys, user);
    }

    private static (int X, int Y) ResolveTargetCoords(PilotAction action, UiSnapshot snap)
    {
        if (action.Kind == "vision_click") return (action.X, action.Y);
        if (action.Kind == "uia_click")
        {
            var el = snap.Elements.FirstOrDefault(e => e.Id == action.ElementId);
            if (el != null) return (el.CenterX, el.CenterY);
        }
        return (-1, -1);
    }

    private static string BuildActionTargetSummary(PilotAction action, UiSnapshot snap)
    {
        if (action.Kind == "uia_click")
        {
            var el = snap.Elements.FirstOrDefault(e => e.Id == action.ElementId);
            return el != null ? $"{el.ControlType} \"{el.Name}\" (#{el.Id})" : $"Element #{action.ElementId}";
        }
        if (action.Kind == "vision_click") return $"Screen ({action.X}, {action.Y})";
        if (action.Kind == "hotkey") return $"Hotkey {action.Keys}";
        if (action.Kind == "pilot_run_powershell")
            return action.Args.TryGetValue("command", out var c) ? ProcessRunner.SanitizeSingleLine(c.ToString(), 120) : "PowerShell command";
        if (action.Kind is "pilot_recycle_file" or "pilot_registry_set_hkcu")
            return action.Args.TryGetValue("path", out var p) ? ProcessRunner.SanitizeSingleLine(p.ToString(), 120) : action.Kind;
        return string.IsNullOrWhiteSpace(action.Reason) ? action.Kind : action.Reason;
    }

    private static string? TryCaptureSetOfMarkDataUri(UiSnapshot snap)
    {
        try
        {
            Rectangle? region = snap.WindowWidth >= 100 && snap.WindowHeight >= 80
                ? new Rectangle(snap.WindowX, snap.WindowY, snap.WindowWidth, snap.WindowHeight)
                : null;
            using var bmp = DesktopVisionAnnotator.CaptureDesktopBitmap(region);
            int ox = region?.Left ?? System.Windows.Forms.SystemInformation.VirtualScreen.Left;
            int oy = region?.Top ?? System.Windows.Forms.SystemInformation.VirtualScreen.Top;
            byte[] jpeg = DesktopVisionAnnotator.RenderSetOfMarkJpeg(bmp, snap.Elements, maxDimension: 1280, jpegQuality: 76, originX: ox, originY: oy);
            return $"data:image/jpeg;base64,{Convert.ToBase64String(jpeg)}";
        }
        catch { return null; }
    }

    private static string? TryCaptureTargetCropDataUri(int screenX, int screenY)
    {
        try
        {
            var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
            using var bmp = DesktopVisionAnnotator.CaptureDesktopBitmap(vs);
            byte[] jpeg = DesktopVisionAnnotator.CropTargetPreviewJpeg(bmp, screenX - vs.Left, screenY - vs.Top, cropSize: 260);
            return $"data:image/jpeg;base64,{Convert.ToBase64String(jpeg)}";
        }
        catch { return null; }
    }

    private void RecordStep(PilotMissionRun run, PilotAuditEntry entry)
    {
        lock (_stateLock)
        {
            run.Steps.Add(entry);
        }
        EmitSse("step", new { runId = run.RunId, entry });
        AppendAuditJsonl(run.RunId, entry);
    }

    private void AppendAuditJsonl(string runId, PilotAuditEntry entry)
    {
        try
        {
            string runDir = Path.Combine(_storageDir, "pc-pilot-runs", runId);
            Directory.CreateDirectory(runDir);
            string line = JsonSerializer.Serialize(entry, CompactJsonOpts) + Environment.NewLine;
            File.AppendAllText(Path.Combine(runDir, "audit.jsonl"), line, new UTF8Encoding(false));
        }
        catch { }
    }

    private void RecordCompletedRun(PilotMissionRun run)
    {
        lock (_stateLock)
        {
            _recentRuns.Insert(0, run);
            if (_recentRuns.Count > 30) _recentRuns.RemoveRange(30, _recentRuns.Count - 30);
        }
    }

    private void NotifyActiveRunChanged(PilotMissionRun? run)
    {
        try { OnActiveMissionChanged?.Invoke(run); } catch { }
    }

    private async Task RunChoreWorkerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
                if (!IsEnabled || !IsChoreQueueEnabled || IsFullscreenGameActive())
                    continue;
                if (_missionGate.CurrentCount == 0)
                    continue;

                PilotChoreItem? next = null;
                lock (_stateLock)
                {
                    next = _chores.FirstOrDefault(c => c.Status == "queued");
                    if (next != null)
                    {
                        next.Status = "running";
                        SaveQueueUnlocked();
                    }
                }
                if (next == null) continue;

                var run = await StartMissionAsync(next.Goal, source: "queue", playbook: next.Playbook, externalCt: ct);
                lock (_stateLock)
                {
                    next.LastRunAtUtc = DateTime.UtcNow;
                    next.LastResult = run.StatusMessage;
                    next.Status = run.Status == "paused_gaming" ? "queued" : (run.Status == "completed" ? "completed" : "failed");
                    SaveQueueUnlocked();
                }
                EmitSse("queue_updated", new { choreId = next.Id, status = next.Status });
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    public async IAsyncEnumerable<string> SubscribeEventsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        Guid id = Guid.NewGuid();
        var ch = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });
        _sseClients[id] = ch;
        try
        {
            yield return JsonSerializer.Serialize(new { type = "snapshot", data = GetStatusSnapshot() }, CompactJsonOpts);
            await foreach (string msg in ch.Reader.ReadAllAsync(ct))
                yield return msg;
        }
        finally
        {
            _sseClients.TryRemove(id, out _);
            ch.Writer.TryComplete();
        }
    }

    private void EmitSse(string type, object data)
    {
        if (_sseClients.IsEmpty) return;
        string json = JsonSerializer.Serialize(new { type, data }, CompactJsonOpts);
        foreach (var kv in _sseClients)
            kv.Value.Writer.TryWrite(json);
    }

    private string ConfigPath => Path.Combine(_storageDir, "pc-pilot-config.json");
    private string ResumePath => Path.Combine(_storageDir, "pc-pilot-resume-profile.json");
    private string QueuePath => Path.Combine(_storageDir, "pc-pilot-queue.json");

    private void LoadStateFromDisk()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<PcPilotConfig>(File.ReadAllText(ConfigPath), JsonOpts);
                if (loaded != null) _config = loaded;
            }
        }
        catch { }

        try
        {
            if (File.Exists(ResumePath))
            {
                var loaded = JsonSerializer.Deserialize<PcPilotResumeProfile>(File.ReadAllText(ResumePath), JsonOpts);
                if (loaded != null) _resumeProfile = loaded;
            }
        }
        catch { }

        try
        {
            if (File.Exists(QueuePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(QueuePath));
                if (doc.RootElement.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True)
                    _choreQueueEnabled = true;
                if (doc.RootElement.TryGetProperty("items", out var itemsEl))
                {
                    var list = JsonSerializer.Deserialize<List<PilotChoreItem>>(itemsEl.GetRawText(), JsonOpts);
                    if (list != null)
                    {
                        bool recovered = false;
                        foreach (var item in list)
                        {
                            if (item.Status.Equals("running", StringComparison.OrdinalIgnoreCase))
                            {
                                item.Status = "queued";
                                recovered = true;
                            }
                        }
                        _chores = list;
                        if (recovered) SaveQueueUnlocked();
                    }
                }
            }
        }
        catch { }
    }

    private void SaveConfigUnlocked()
    {
        try
        {
            Directory.CreateDirectory(_storageDir);
            AtomicJsonStore.WriteText(ConfigPath, JsonSerializer.Serialize(_config, JsonOpts));
        }
        catch { }
    }

    private void SaveResumeProfileUnlocked()
    {
        try
        {
            Directory.CreateDirectory(_storageDir);
            AtomicJsonStore.WriteText(ResumePath, JsonSerializer.Serialize(_resumeProfile, JsonOpts));
        }
        catch { }
    }

    private void SaveQueueUnlocked()
    {
        try
        {
            Directory.CreateDirectory(_storageDir);
            string json = JsonSerializer.Serialize(new { enabled = _choreQueueEnabled, items = _chores }, JsonOpts);
            AtomicJsonStore.WriteText(QueuePath, json);
        }
        catch { }
    }

    private static string NormalizePlaybook(string? pb) => (pb ?? "desktop").Trim().ToLowerInvariant() switch
    {
        "job_draft" or "job" => "job_draft",
        "find_mod" or "mod" => "find_mod",
        "visual_qa" or "qa" => "visual_qa",
        _ => "desktop"
    };

    private static string MaskSecret(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "";
        string k = key.Trim();
        return k.Length <= 4 ? "****" : "***" + k[^4..];
    }

    private static bool TryGetBool(JsonElement obj, string name, out bool value)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = el.GetBoolean();
            return true;
        }
        value = false;
        return false;
    }

    private static bool TryGetString(JsonElement obj, string name, out string? value)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString();
            return true;
        }
        value = null;
        return false;
    }

    private static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v))
        {
            value = v;
            return true;
        }
        value = 0;
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _choreLoopCts?.Cancel(); } catch { }
        try { _choreLoopCts?.Dispose(); } catch { }
        TriggerKillSwitch("dispose");
    }
}
