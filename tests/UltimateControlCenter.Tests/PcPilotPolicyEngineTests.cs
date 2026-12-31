using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class PcPilotPolicyEngineTests
{
    [Fact]
    public void DefaultConfig_IsOptInDisabled_Balanced_AndFailClosedOnCloudFallback()
    {
        var cfg = new PcPilotConfig();
        Assert.False(cfg.Enabled);
        Assert.Equal("Balanced", cfg.SafetyPreset);
        Assert.True(cfg.PrePerceptionPrivacyShield);
        Assert.True(cfg.UseLocalPiiPlaceholders);
        Assert.True(cfg.StrictDraftBeforeSubmit);
        Assert.True(cfg.FailClosedUnlabeledVisionClicks);
        Assert.True(cfg.FailClosedFormEnterSubmit);
        Assert.False(cfg.AllowAutoFileDelete);
        Assert.False(cfg.AllowAutoRegistryWrite);
        Assert.False(cfg.AllowAutoPowerShell);
        Assert.False(cfg.AllowElevatedRunAsPowerShell);
        Assert.False(cfg.AllowCloudEdgeFallback);
        Assert.Equal(20, cfg.MaxStepsPerMission);
    }

    [Theory]
    [InlineData("Submit Application")]
    [InlineData("Başvuruyu Gönder")]
    [InlineData("Jetzt Kaufen")]
    [InlineData("Delete Account")]
    public void ClassifyAction_BalancedMode_PausesAtTier2ForSubmitBuyDeleteInEnTrDe(string label)
    {
        var cfg = new PcPilotConfig();
        var snap = new UiSnapshot
        {
            WindowTitle = "Job Portal - Chrome",
            ProcessName = "chrome",
            Elements = { new UiaElementNode { Id = 1, Name = label, ControlType = "Button" } }
        };
        var act = new PilotAction { Kind = "uia_click", ElementId = 1 };

        var decision = PcPilotPolicyEngine.ClassifyAction(act, snap, snap.WindowTitle, snap.ProcessName, cfg);
        Assert.Equal(PilotTier.Confirm, decision.Tier);
    }

    [Fact]
    public void ClassifyAction_BalancedMode_PausesOnUnlabeledVisionClickAndFormEnter()
    {
        var cfg = new PcPilotConfig();
        var visionClick = new PilotAction { Kind = "vision_click", X = 420, Y = 510 };
        var d1 = PcPilotPolicyEngine.ClassifyAction(visionClick, null, "Apply - Chrome", "chrome", cfg);
        Assert.Equal(PilotTier.Confirm, d1.Tier);

        var enterKey = new PilotAction { Kind = "hotkey", Keys = "Enter" };
        var d2 = PcPilotPolicyEngine.ClassifyAction(enterKey, null, "Gmail - Microsoft Edge", "msedge", cfg);
        Assert.Equal(PilotTier.Confirm, d2.Tier);
    }

    [Fact]
    public void ApplyPreset_FullControl_AutoApprovesToggles_ButNeverDropsSafetyFloor()
    {
        var cfg = new PcPilotConfig();
        PcPilotPolicyEngine.ApplyPreset(cfg, "FullControl");

        Assert.Equal("FullControl", cfg.SafetyPreset);
        Assert.False(cfg.StrictDraftBeforeSubmit);
        Assert.True(cfg.AllowAutoFileDelete);
        Assert.True(cfg.AllowAutoRegistryWrite);
        Assert.True(cfg.AllowAutoPowerShell);
        Assert.True(cfg.AllowElevatedRunAsPowerShell);

        // Non-overridable floor 1: Anti-cheat game windows remain BLOCKED
        var click = new PilotAction { Kind = "vision_click", X = 100, Y = 100 };
        var acDecision = PcPilotPolicyEngine.ClassifyAction(click, null, "VALORANT", "VALORANT-Win64-Shipping", cfg);
        Assert.Equal(PilotTier.Blocked, acDecision.Tier);

        // Non-overridable floor 2: CAPTCHA always pauses for human
        var capSnap = new UiSnapshot
        {
            WindowTitle = "Just a moment... Verify you are human",
            ProcessName = "chrome",
            Elements = { new UiaElementNode { Id = 1, Name = "Cloudflare Turnstile", ControlType = "CheckBox" } }
        };
        var capDecision = PcPilotPolicyEngine.CheckPrePerceptionPrivacy(capSnap, capSnap.WindowTitle, "chrome", cfg);
        Assert.Equal(PilotTier.PauseHuman, capDecision.Tier);
    }

    [Fact]
    public void CheckPrePerceptionPrivacy_BlocksCloudUploadOnPasswordOrBankingWhenEnabled_AndAllowsWhenToggledOff()
    {
        var cfg = new PcPilotConfig { PrePerceptionPrivacyShield = true };
        var pwSnap = new UiSnapshot
        {
            WindowTitle = "Sign in - Example",
            ProcessName = "chrome",
            Elements = { new UiaElementNode { Id = 1, Name = "Password", ControlType = "Edit", IsPassword = true } }
        };
        var d1 = PcPilotPolicyEngine.CheckPrePerceptionPrivacy(pwSnap, pwSnap.WindowTitle, "chrome", cfg);
        Assert.Equal(PilotTier.PauseHuman, d1.Tier);

        cfg.PrePerceptionPrivacyShield = false;
        var d2 = PcPilotPolicyEngine.CheckPrePerceptionPrivacy(pwSnap, pwSnap.WindowTitle, "chrome", cfg);
        Assert.Equal(PilotTier.Auto, d2.Tier);
    }

    [Fact]
    public void SubstituteLocalPiiPlaceholders_ReplacesAllKnownTokensLocally()
    {
        var profile = new PcPilotResumeProfile
        {
            FullName = "Jane Doe",
            Email = "jane@example.org",
            Phone = "+49 170 0000000",
            Location = "Berlin, DE",
            LinkedInUrl = "https://linkedin.com/in/janedoe",
            GitHubUrl = "https://github.com/janedoe",
            PortfolioUrl = "https://janedoe.dev"
        };
        string raw = "Name={{RESUME_NAME}};Email={{RESUME_EMAIL}};Phone={{RESUME_PHONE}};Loc={{RESUME_LOCATION}};LI={{RESUME_LINKEDIN}};GH={{RESUME_GITHUB}};Web={{RESUME_PORTFOLIO}}";
        string expanded = PcPilotPolicyEngine.SubstituteLocalPiiPlaceholders(raw, profile);
        Assert.DoesNotContain("{{RESUME_", expanded);
        Assert.Contains("jane@example.org", expanded);
        Assert.Contains("https://github.com/janedoe", expanded);
    }
}
