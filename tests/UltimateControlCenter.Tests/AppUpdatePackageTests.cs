using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class AppUpdatePackageTests
{
    [Theory]
    [InlineData("12.0", true)]
    [InlineData("v12.0.0", true)]
    [InlineData("12.0.1", false)]
    [InlineData("12.0.0.1", false)]
    [InlineData("12.0-rc", false)]
    public void VersionComparisonMatchesOmittedZeros(string name, bool expected) =>
        Assert.Equal(expected, AppUpdatePackage.MatchesVersion(name, "12.0.0"));

    [Fact]
    public void VersionWithBuildDescriptionSurvivesReview()
    {
        const string output = "Name ID Version Available Source\n-----------\nSpecial K SpecialK.SpecialK 26.12.22.1 (Frosted K 9403a2b8) 26.12.24.7 winget\n1 upgrade available.";
        var row = Assert.Single(CompanionReview.Scan(true, false, 0, output, "", DateTime.UtcNow).Rows);
        Assert.Equal("SpecialK.SpecialK", row.Id);
        Assert.Equal("26.12.22.1 (Frosted K 9403a2b8)", row.Installed);
        Assert.Equal("26.12.24.7", row.Offered);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("null")]
    [InlineData("2001")]
    public void RejectedSettingsCannotEnableBackgroundWork(string limit)
    {
        var old = new GameUpdateAutomationConfig();
        using var doc = System.Text.Json.JsonDocument.Parse("{\"autoWatchDropFolder\":true,\"maxAutoPatchSizeGb\":" + limit + "}");
        Assert.False(UniversalGameUpdaterService.TryAutomationSettings(doc.RootElement,old,out var next));
        Assert.Same(old,next);
        Assert.False(old.AutoWatchDropFolder);
    }

    [Fact]
    public void SamePathReplacementNeedsNewApproval()
    {
        var offer = new UpdateCheckResult { LatestVersion = "11.0.0", LocalZipPath = "app.zip", ExpectedSha256 = "before" };
        string id = offer.OfferId;
        offer.ExpectedSha256 = "after";
        Assert.NotEqual(id, offer.OfferId);
        id = offer.OfferId;
        offer.LatestVersion = "11.0.1";
        Assert.NotEqual(id, offer.OfferId);
    }

    [Fact]
    public void RestartPreservesProfileAndOnlyCurrentPort()
    {
        string[] args = AppUpdatePackage.RestartArguments(["--profile", "My profile", "--port", "7654", "--minimized", "ucc://ignore"], Path.GetTempPath(), 4321);
        Assert.Contains(Path.GetFullPath("My profile"), args);
        Assert.Contains("--minimized", args);
        Assert.Contains("4321", args);
        Assert.DoesNotContain("7654", args);
        Assert.DoesNotContain("ucc://ignore", args);
    }

    [Theory]
    [InlineData("Canceled")]
    [InlineData("Error")]
    public void CorrectedDropAndManualRetryRemainEligible(string phase)
    {
        var job = new InPlaceUpgradeJobStatus { SourcePath = "app.zip", Phase = phase, SourceStamp = "before" };
        Assert.True(UniversalGameUpdaterService.AlreadyReviewed(job, "app.zip", "before", false));
        Assert.False(UniversalGameUpdaterService.AlreadyReviewed(job, "app.zip", "before", true));
        Assert.False(UniversalGameUpdaterService.AlreadyReviewed(job, "app.zip", "after", false));
    }
}
