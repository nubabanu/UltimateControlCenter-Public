using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class AppUpdatePackageTests
{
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
        Assert.Contains("My profile", args);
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
