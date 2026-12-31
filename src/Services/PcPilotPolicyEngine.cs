using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

/// <summary>
/// Configurable safety policy engine for PC Pilot &amp; Jarvis.
/// Supports Strict | Balanced (default) | FullControl | Custom presets + 9 per-rule toggles,
/// while preserving the non-overridable safety floor (anti-cheat refusal, CAPTCHA human pause,
/// secret-vault block, anti-brick validation, and Kill-Switch).
/// </summary>
public static class PcPilotPolicyEngine
{
    private static readonly string[] ProtectedAntiCheatTokens =
    {
        "vgc", "vgtray", "valorant-win64-shipping", "riotclientservices",
        "easyanticheat", "easyanticheat_eos", "beservice", "bedaisy", "beclient",
        "faceitclient", "faceitservice", "eaanticheat", "ricochet", "battleye",
        "xigncode", "gameguard", "nprotect", "blackcipher", "wellbia"
    };

    private static readonly Regex CaptchaRx = new(
        @"(?i)\b(captcha|recaptcha|hcaptcha|cloudflare\s+turnstile|turnstile|verify\s+you\s+are\s+human|are\s+you\s+a\s+robot|bot\s+check|human\s+verification|insan\s+oldugunuzu|insan\s+olduğunuzu|robot\s+değilim|bestätigen\s+sie,\s+dass\s+sie\s+ein\s+mensch|ich\s+bin\s+kein\s+roboter)\b",
        RegexOptions.Compiled);

    private static readonly Regex SensitivePrivacyWindowRx = new(
        @"(?i)\b(sign\s*in|log\s*in|password|passcode|pin\s+code|secret\s+key|two[- ]factor|2fa|otp|authenticator|online\s+banking|sparkasse|deutsche\s+bank|commerzbank|paypal|stripe\s+checkout|credit\s+card|checkout|password\s+manager|1password|bitwarden|keepass|lastpass|dashlane|vaultwarden|giriş\s+yap|şifre|bankacılık|anmelden|passwort|kasse|bezahlen)\b",
        RegexOptions.Compiled);

    private static readonly Regex SensitiveSubmitDeleteBuyRx = new(
        @"(?i)\b(submit|apply\s+now|apply|send|post|publish|pay\s+now|pay|buy\s+now|buy|purchase|place\s+order|checkout|confirm\s+order|delete|remove\s+account|erase|uninstall|transfer|wire|gönder|başvur|başvuruyu\s+gönder|satın\s+al|öde|sil|hesabı\s+sil|absenden|bewerben|jetzt\s+kaufen|kaufen|bezahlen|löschen|konto\s+löschen|bestellen)\b",
        RegexOptions.Compiled);

    private static readonly Regex InteractiveFormAppProcessRx = new(
        @"(?i)^(chrome|msedge|firefox|brave|opera|vivaldi|arc|waterfox|zen|outlook|olk|thunderbird|teams|ms-teams|slack|discord|telegram|whatsapp|signal|steam|steamwebhelper|epicgameslauncher|winstore\.app)$",
        RegexOptions.Compiled);

    private static readonly Regex InteractiveFormTitleRx = new(
        @"(?i)\b(chrome|edge|firefox|brave|gmail|outlook|mail|linkedin|indeed|stepstone|workday|greenhouse|lever|apply|application|checkout|cart|payment|billing|store|steam|epic\s+games|installer|setup|discord|slack|teams|whatsapp|telegram)\b",
        RegexOptions.Compiled);

    private static readonly Regex FormSubmitKeyRx = new(
        @"(?i)^((ctrl|control)\+)?(enter|return)$",
        RegexOptions.Compiled);

    public static void ApplyPreset(PcPilotConfig cfg, string? presetName)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        string norm = (presetName ?? "Balanced").Trim();

        if (norm.Equals("Strict", StringComparison.OrdinalIgnoreCase))
        {
            cfg.SafetyPreset = "Strict";
            cfg.PrePerceptionPrivacyShield = true;
            cfg.UseLocalPiiPlaceholders = true;
            cfg.StrictDraftBeforeSubmit = true;
            cfg.FailClosedUnlabeledVisionClicks = true;
            cfg.FailClosedFormEnterSubmit = true;
            cfg.AllowAutoFileDelete = false;
            cfg.AllowAutoRegistryWrite = false;
            cfg.AllowAutoPowerShell = false;
            cfg.AllowElevatedRunAsPowerShell = false;
        }
        else if (norm.Equals("FullControl", StringComparison.OrdinalIgnoreCase))
        {
            cfg.SafetyPreset = "FullControl";
            cfg.PrePerceptionPrivacyShield = false;
            cfg.UseLocalPiiPlaceholders = true;
            cfg.StrictDraftBeforeSubmit = false;
            cfg.FailClosedUnlabeledVisionClicks = false;
            cfg.FailClosedFormEnterSubmit = false;
            cfg.AllowAutoFileDelete = true;
            cfg.AllowAutoRegistryWrite = true;
            cfg.AllowAutoPowerShell = true;
            cfg.AllowElevatedRunAsPowerShell = true;
        }
        else if (norm.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            cfg.SafetyPreset = "Custom";
        }
        else
        {
            cfg.SafetyPreset = "Balanced";
            cfg.PrePerceptionPrivacyShield = true;
            cfg.UseLocalPiiPlaceholders = true;
            cfg.StrictDraftBeforeSubmit = true;
            cfg.FailClosedUnlabeledVisionClicks = true;
            cfg.FailClosedFormEnterSubmit = true;
            cfg.AllowAutoFileDelete = false;
            cfg.AllowAutoRegistryWrite = false;
            cfg.AllowAutoPowerShell = false;
            cfg.AllowElevatedRunAsPowerShell = false;
        }
    }

    public static bool IsProtectedAntiCheatProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        string stem = Path.GetFileNameWithoutExtension(processName.Trim()).ToLowerInvariant();
        foreach (string tok in ProtectedAntiCheatTokens)
        {
            if (stem.Contains(tok, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    public static bool ContainsCaptchaIndicator(UiSnapshot? snapshot, string? windowTitle)
    {
        if (!string.IsNullOrWhiteSpace(windowTitle) && CaptchaRx.IsMatch(windowTitle))
            return true;
        if (snapshot != null)
        {
            if (!string.IsNullOrWhiteSpace(snapshot.WindowTitle) && CaptchaRx.IsMatch(snapshot.WindowTitle))
                return true;
            foreach (var el in snapshot.Elements)
            {
                if ((!string.IsNullOrWhiteSpace(el.Name) && CaptchaRx.IsMatch(el.Name))
                    || (!string.IsNullOrWhiteSpace(el.AutomationId) && CaptchaRx.IsMatch(el.AutomationId)))
                    return true;
            }
        }
        return false;
    }

    public static PolicyDecision CheckPrePerceptionPrivacy(
        UiSnapshot? snapshot,
        string? windowTitle,
        string? processName,
        PcPilotConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        // Non-overridable floor: NEVER attempt to solve or bypass CAPTCHAs / anti-bot gates.
        if (ContainsCaptchaIndicator(snapshot, windowTitle))
        {
            return PolicyDecision.PauseForHuman(
                "non_overridable_captcha_floor",
                "CAPTCHA or anti-bot verification detected — paused so you can complete it directly.",
                floor: true);
        }

        if (!cfg.PrePerceptionPrivacyShield)
            return PolicyDecision.Allow("privacy_shield_disabled", "Pre-perception privacy shield toggled off by user.");

        if (snapshot != null && snapshot.Elements.Any(e => e.IsPassword))
        {
            return PolicyDecision.PauseForHuman(
                "pre_perception_password_field",
                "Password field detected locally — paused before sending screen context to any LLM.");
        }

        string effectiveTitle = !string.IsNullOrWhiteSpace(windowTitle) ? windowTitle : (snapshot?.WindowTitle ?? "");
        if (!string.IsNullOrWhiteSpace(effectiveTitle) && SensitivePrivacyWindowRx.IsMatch(effectiveTitle))
        {
            return PolicyDecision.PauseForHuman(
                "pre_perception_sensitive_window",
                $"Sensitive login/2FA/banking window ('{effectiveTitle}') detected locally — paused before LLM perception.");
        }

        if (!string.IsNullOrWhiteSpace(processName))
        {
            string stem = Path.GetFileNameWithoutExtension(processName.Trim()).ToLowerInvariant();
            if (stem is "1password" or "bitwarden" or "keepass" or "keepassxc" or "dashlane")
            {
                return PolicyDecision.PauseForHuman(
                    "pre_perception_password_manager",
                    $"Password manager ('{stem}') detected locally — paused before LLM perception.");
            }
        }

        return PolicyDecision.Allow("pre_perception_clear", "No password, banking, or CAPTCHA indicators detected.");
    }

    public static string SubstituteLocalPiiPlaceholders(string? input, PcPilotResumeProfile? profile)
    {
        if (string.IsNullOrEmpty(input) || profile == null) return input ?? "";

        string ReplaceCi(string text, string token, string value)
            => Regex.Replace(text, Regex.Escape(token), _ => value ?? "", RegexOptions.IgnoreCase);

        string res = input;
        res = ReplaceCi(res, "{{RESUME_NAME}}", profile.FullName);
        res = ReplaceCi(res, "{{RESUME_EMAIL}}", profile.Email);
        res = ReplaceCi(res, "{{RESUME_PHONE}}", profile.Phone);
        res = ReplaceCi(res, "{{RESUME_LOCATION}}", profile.Location);
        res = ReplaceCi(res, "{{RESUME_LINKEDIN}}", profile.LinkedInUrl);
        res = ReplaceCi(res, "{{RESUME_GITHUB}}", profile.GitHubUrl);
        res = ReplaceCi(res, "{{RESUME_PORTFOLIO}}", profile.PortfolioUrl);
        return res;
    }

    public static PolicyDecision ClassifyAction(
        PilotAction action,
        UiSnapshot? snapshot,
        string? windowTitle,
        string? processName,
        PcPilotConfig cfg,
        bool isToolMutating = true)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(cfg);

        string kind = (action.Kind ?? "").Trim().ToLowerInvariant();
        string effectiveProc = !string.IsNullOrWhiteSpace(processName) ? processName : (snapshot?.ProcessName ?? "");
        string effectiveTitle = !string.IsNullOrWhiteSpace(windowTitle) ? windowTitle : (snapshot?.WindowTitle ?? "");

        // Read-only terminal / observation actions always proceed unless blocked by CAPTCHA.
        if (kind is "done" or "wait" or "vision_fallback")
            return PolicyDecision.Allow("read_only_step", $"Control step '{kind}' requires no actuation.");

        // Non-overridable floor 1: Protected anti-cheat processes.
        if (IsInputActuationKind(kind) && IsProtectedAntiCheatProcess(effectiveProc))
        {
            return PolicyDecision.Block(
                "non_overridable_anticheat_floor",
                $"Refused: '{effectiveProc}' is a protected anti-cheat game window (account ban protection).",
                floor: true);
        }

        // Non-overridable floor 2: CAPTCHA / anti-bot gates.
        if (ContainsCaptchaIndicator(snapshot, effectiveTitle))
        {
            return PolicyDecision.PauseForHuman(
                "non_overridable_captcha_floor",
                "CAPTCHA or anti-bot gate detected — paused for direct human completion.",
                floor: true);
        }

        bool isStrict = cfg.SafetyPreset.Equals("Strict", StringComparison.OrdinalIgnoreCase);
        bool isFullControl = cfg.SafetyPreset.Equals("FullControl", StringComparison.OrdinalIgnoreCase);

        // Layer 1 built-in UCC ToolCatalog governance (never bypass Safe Gate!)
        if (kind == "ucc_tool")
        {
            string toolName = (action.Tool ?? "").Trim();
            if (toolName.Equals("run_os_powershell", StringComparison.OrdinalIgnoreCase))
            {
                return cfg.AllowAutoPowerShell
                    ? PolicyDecision.Allow("allow_auto_powershell", "UCC run_os_powershell allowed by configuration.")
                    : PolicyDecision.RequireConfirm("confirm_ucc_powershell", "Confirm running UCC OS PowerShell tool.");
            }
            if (!isToolMutating)
                return PolicyDecision.Allow("ucc_readonly_tool", $"Read-only UCC tool '{toolName}' requires no approval.");
            return isFullControl
                ? PolicyDecision.Allow("full_control_ucc_tool", $"FullControl preset allows mutating UCC tool '{toolName}'.")
                : PolicyDecision.RequireConfirm("confirm_mutating_ucc_tool", $"Confirm mutating UCC tool '{toolName}'.");
        }

        // Power-user Layer 1 tools
        if (kind == "pilot_recycle_file")
        {
            return cfg.AllowAutoFileDelete
                ? PolicyDecision.Allow("allow_auto_file_delete", "Recycle Bin deletion allowed by configuration.")
                : PolicyDecision.RequireConfirm("confirm_file_delete", "Confirm moving file/folder to Windows Recycle Bin.");
        }

        if (kind == "pilot_registry_set_hkcu")
        {
            return cfg.AllowAutoRegistryWrite
                ? PolicyDecision.Allow("allow_auto_registry_write", "HKCU registry write allowed by configuration.")
                : PolicyDecision.RequireConfirm("confirm_registry_write", "Confirm HKCU registry modification (backed up to Change Ledger).");
        }

        if (kind == "pilot_run_powershell")
        {
            bool elevated = action.Args.TryGetValue("elevated", out var el)
                && (el.ValueKind == JsonValueKind.True || (el.ValueKind == JsonValueKind.String && el.GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true));

            if (elevated)
            {
                if (!cfg.AllowElevatedRunAsPowerShell)
                {
                    return PolicyDecision.Block(
                        "elevated_powershell_disabled",
                        "Elevated UAC PowerShell is disabled in PC Pilot settings.",
                        floor: false);
                }
                return isFullControl
                    ? PolicyDecision.Allow("full_control_elevated_powershell", "Elevated PowerShell allowed (Windows UAC will still prompt).")
                    : PolicyDecision.RequireConfirm("confirm_elevated_powershell", "Confirm launching elevated PowerShell (Windows UAC prompt).");
            }

            return cfg.AllowAutoPowerShell
                ? PolicyDecision.Allow("allow_auto_powershell", "Guarded non-elevated PowerShell allowed by configuration.")
                : PolicyDecision.RequireConfirm("confirm_powershell", "Confirm running guarded PowerShell command.");
        }

        // Strict preset confirms every mutating desktop/tool action
        if (isStrict)
            return PolicyDecision.RequireConfirm("strict_preset", $"Strict preset requires approval before '{kind}'.");

        // Submit / Apply / Send / Buy / Delete protection on labeled UIA controls
        if (kind == "uia_click" && cfg.StrictDraftBeforeSubmit)
        {
            var target = snapshot?.Elements.FirstOrDefault(e => e.Id == action.ElementId);
            string label = $"{target?.Name} {target?.AutomationId} {action.Reason}".Trim();
            if (!string.IsNullOrWhiteSpace(label) && SensitiveSubmitDeleteBuyRx.IsMatch(label))
            {
                return PolicyDecision.RequireConfirm(
                    "strict_draft_before_submit",
                    $"Draft-Before-Submit paused before clicking '{(string.IsNullOrWhiteSpace(target?.Name) ? label : target!.Name)}'.");
            }
        }

        bool inFormOrBrowser = IsInteractiveFormContext(effectiveProc, effectiveTitle);

        // Unlabeled Vision clicks inside browsers / forms / mail / chat
        if (kind == "vision_click" && cfg.FailClosedUnlabeledVisionClicks && inFormOrBrowser)
        {
            return PolicyDecision.RequireConfirm(
                "fail_closed_unlabeled_vision_click",
                $"Confirm unlabeled Vision click at ({action.X}, {action.Y}) inside '{effectiveTitle}'.");
        }

        // Enter / Ctrl+Enter inside browsers / forms / mail / chat
        if (kind == "hotkey" && cfg.FailClosedFormEnterSubmit && inFormOrBrowser && FormSubmitKeyRx.IsMatch((action.Keys ?? "").Trim()))
        {
            return PolicyDecision.RequireConfirm(
                "fail_closed_form_enter_submit",
                $"Confirm sending '{action.Keys}' inside '{effectiveTitle}' (prevents unintended form/message submit).");
        }

        // Also guard explicit Submit/Buy/Delete intent on vision_click reason when StrictDraftBeforeSubmit is ON
        if (kind == "vision_click" && cfg.StrictDraftBeforeSubmit && !string.IsNullOrWhiteSpace(action.Reason) && SensitiveSubmitDeleteBuyRx.IsMatch(action.Reason))
        {
            return PolicyDecision.RequireConfirm(
                "strict_draft_before_submit",
                $"Draft-Before-Submit paused before Vision click: {action.Reason}");
        }

        return PolicyDecision.Allow("policy_approved", $"Allowed under '{cfg.SafetyPreset}' policy.");
    }

    private static bool IsInputActuationKind(string kind)
        => kind is "uia_click" or "vision_click" or "type_text" or "hotkey" or "scroll" or "focus_window";

    private static bool IsInteractiveFormContext(string? processName, string? windowTitle)
    {
        if (!string.IsNullOrWhiteSpace(processName))
        {
            string stem = Path.GetFileNameWithoutExtension(processName.Trim());
            if (InteractiveFormAppProcessRx.IsMatch(stem))
                return true;
        }
        return !string.IsNullOrWhiteSpace(windowTitle) && InteractiveFormTitleRx.IsMatch(windowTitle);
    }
}
