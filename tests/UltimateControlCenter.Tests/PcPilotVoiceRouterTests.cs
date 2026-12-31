using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class PcPilotVoiceRouterTests
{
    [Theory]
    [InlineData("Open Steam and install the mod for Elden Ring", true, false, "pilot_mission")]
    [InlineData("Apply to backend jobs on LinkedIn as draft", true, false, "pilot_mission")]
    [InlineData("Chrome'u aç ve masaüstünü düzenle", true, false, "pilot_mission")]
    [InlineData("Öffne OBS und starte die Aufnahme", true, false, "pilot_mission")]
    [InlineData("Open Discord and message my wife", true, true, "pilot_blocked_gaming")]
    [InlineData("What movie should we watch tonight?", true, false, "ai_chat")]
    [InlineData("Open Steam and install the mod", false, false, "ai_chat")]
    public void ClassifyVoiceIntent_RoutesDesktopActionsVsCasualQuestionsAndRespectsGaming(
        string transcript, bool pilotEnabled, bool isFullscreenGame, string expectedRoute)
    {
        string route = MobileRemoteAndVoiceAlertsService.ClassifyVoiceIntent(transcript, pilotEnabled, isFullscreenGame);
        Assert.Equal(expectedRoute, route);
    }
}
