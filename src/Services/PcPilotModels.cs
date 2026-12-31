using System.Text.Json;

namespace UltimateControlCenter.Services;

public enum PilotTier
{
    Auto,
    Confirm,
    Blocked,
    PauseHuman
}

public sealed class PcPilotConfig
{
    public bool Enabled { get; set; } = false;
    public string SafetyPreset { get; set; } = "Balanced"; // Strict | Balanced | FullControl | Custom
    public bool PrePerceptionPrivacyShield { get; set; } = true;
    public bool UseLocalPiiPlaceholders { get; set; } = true;
    public bool StrictDraftBeforeSubmit { get; set; } = true;
    public bool FailClosedUnlabeledVisionClicks { get; set; } = true;
    public bool FailClosedFormEnterSubmit { get; set; } = true;
    public bool AllowAutoFileDelete { get; set; } = false;
    public bool AllowAutoRegistryWrite { get; set; } = false;
    public bool AllowAutoPowerShell { get; set; } = false;
    public bool AllowElevatedRunAsPowerShell { get; set; } = false;
    public string PreferredProviderMode { get; set; } = "auto"; // auto | custom_gateway
    public string CustomGatewayUrl { get; set; } = "";
    public string CustomGatewayApiKey { get; set; } = "";
    public string CustomGatewayModel { get; set; } = "";
    public bool AllowCloudEdgeFallback { get; set; } = false;
    public int MaxStepsPerMission { get; set; } = 20;
    public bool CornerAbortEnabled { get; set; } = true;
    public bool AutoPauseWhileGaming { get; set; } = true;

    public PcPilotConfig Clone() => new()
    {
        Enabled = Enabled,
        SafetyPreset = SafetyPreset,
        PrePerceptionPrivacyShield = PrePerceptionPrivacyShield,
        UseLocalPiiPlaceholders = UseLocalPiiPlaceholders,
        StrictDraftBeforeSubmit = StrictDraftBeforeSubmit,
        FailClosedUnlabeledVisionClicks = FailClosedUnlabeledVisionClicks,
        FailClosedFormEnterSubmit = FailClosedFormEnterSubmit,
        AllowAutoFileDelete = AllowAutoFileDelete,
        AllowAutoRegistryWrite = AllowAutoRegistryWrite,
        AllowAutoPowerShell = AllowAutoPowerShell,
        AllowElevatedRunAsPowerShell = AllowElevatedRunAsPowerShell,
        PreferredProviderMode = PreferredProviderMode,
        CustomGatewayUrl = CustomGatewayUrl,
        CustomGatewayApiKey = CustomGatewayApiKey,
        CustomGatewayModel = CustomGatewayModel,
        AllowCloudEdgeFallback = AllowCloudEdgeFallback,
        MaxStepsPerMission = MaxStepsPerMission,
        CornerAbortEnabled = CornerAbortEnabled,
        AutoPauseWhileGaming = AutoPauseWhileGaming
    };
}

public sealed class PcPilotResumeProfile
{
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Location { get; set; } = "";
    public string LinkedInUrl { get; set; } = "";
    public string GitHubUrl { get; set; } = "";
    public string PortfolioUrl { get; set; } = "";
    public string SummaryText { get; set; } = "";
    public string RolePreferences { get; set; } = "";
}

public sealed class DesktopWindowInfo
{
    public long Hwnd { get; set; }
    public string Title { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public int ProcessId { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool IsForeground { get; set; }
}

public sealed class UiaElementNode
{
    public int Id { get; set; }
    public string ControlType { get; set; } = "";
    public string Name { get; set; } = "";
    public string AutomationId { get; set; } = "";
    public string Value { get; set; } = "";
    public bool IsPassword { get; set; }
    public bool IsEnabled { get; set; } = true;
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int CenterX => X + Math.Max(0, Width / 2);
    public int CenterY => Y + Math.Max(0, Height / 2);
}

public sealed class UiSnapshot
{
    public long Hwnd { get; set; }
    public string WindowTitle { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;
    public List<UiaElementNode> Elements { get; set; } = new();
}

public sealed class PilotAction
{
    public string Kind { get; set; } = ""; // ucc_tool | pilot_recycle_file | pilot_registry_set_hkcu | pilot_run_powershell | uia_click | vision_click | type_text | hotkey | scroll | focus_window | vision_fallback | wait | done
    public string Tool { get; set; } = "";
    public Dictionary<string, JsonElement> Args { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int ElementId { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public string Button { get; set; } = "left";
    public bool DoubleClick { get; set; }
    public string Text { get; set; } = "";
    public string Keys { get; set; } = "";
    public int ScrollDelta { get; set; }
    public long TargetHwnd { get; set; }
    public int WaitMs { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class PolicyDecision
{
    public PilotTier Tier { get; set; }
    public string Rule { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool IsNonOverridableFloor { get; set; }

    public static PolicyDecision Allow(string rule, string reason) => new()
    {
        Tier = PilotTier.Auto,
        Rule = rule,
        Reason = reason
    };

    public static PolicyDecision RequireConfirm(string rule, string reason) => new()
    {
        Tier = PilotTier.Confirm,
        Rule = rule,
        Reason = reason
    };

    public static PolicyDecision Block(string rule, string reason, bool floor = true) => new()
    {
        Tier = PilotTier.Blocked,
        Rule = rule,
        Reason = reason,
        IsNonOverridableFloor = floor
    };

    public static PolicyDecision PauseForHuman(string rule, string reason, bool floor = false) => new()
    {
        Tier = PilotTier.PauseHuman,
        Rule = rule,
        Reason = reason,
        IsNonOverridableFloor = floor
    };
}

public sealed class PilotApprovalRequest
{
    public string ApprovalId { get; set; } = "";
    public string RunId { get; set; } = "";
    public int StepNumber { get; set; }
    public string ActionKind { get; set; } = "";
    public string TargetSummary { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Rule { get; set; } = "";
    public string? CropPreviewDataUri { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class PilotAuditEntry
{
    public int Step { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Layer { get; set; } = "";
    public string ActionKind { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Tier { get; set; } = "";
    public string Provider { get; set; } = "";
    public bool Ok { get; set; }
    public string Detail { get; set; } = "";
}

public sealed class PilotMissionRun
{
    public string RunId { get; set; } = "";
    public string Goal { get; set; } = "";
    public string Source { get; set; } = "ui"; // ui | hud | voice | queue
    public string Playbook { get; set; } = "desktop"; // desktop | job_draft | find_mod | visual_qa
    public string Status { get; set; } = "running"; // running | waiting_approval | paused_human | paused_gaming | completed | killed | failed
    public string StatusMessage { get; set; } = "";
    public string ProviderUsed { get; set; } = "";
    public int StepsExecuted { get; set; }
    public DateTime StartedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAtUtc { get; set; }
    public List<PilotAuditEntry> Steps { get; set; } = new();
}

public sealed class PilotChoreItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Goal { get; set; } = "";
    public string Playbook { get; set; } = "desktop";
    public string Status { get; set; } = "queued"; // queued | running | completed | failed
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastRunAtUtc { get; set; }
    public string LastResult { get; set; } = "";
}
