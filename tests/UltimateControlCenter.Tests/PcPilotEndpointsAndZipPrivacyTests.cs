using System.IO.Compression;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class PcPilotEndpointsAndZipPrivacyTests
{
    [Theory]
    [InlineData(@"pc-pilot-runs\run-01\step-1.jpg", "step-1.jpg", true)]
    [InlineData(@"pc-pilot-runs\run-01\audit.jsonl", "audit.jsonl", true)]
    [InlineData(@"ControlCenter\pc-pilot-runs\run-01\step-1.jpg", "step-1.jpg", true)]
    [InlineData("pc-pilot-config.json", "pc-pilot-config.json", true)]
    [InlineData("pc-pilot-resume-profile.json", "pc-pilot-resume-profile.json", true)]
    [InlineData("pc-pilot-queue.json", "pc-pilot-queue.json", true)]
    [InlineData("UltimateControlCenter.runtimeconfig.json", "UltimateControlCenter.runtimeconfig.json", false)]
    [InlineData("UltimateControlCenter.deps.json", "UltimateControlCenter.deps.json", false)]
    public void IsExcludedFromPortableZip_StripsAllPcPilotDataWhilePreservingDotNetRuntimeJson(
        string relPath, string leaf, bool expectedExcluded)
    {
        Assert.Equal(expectedExcluded, UserCustomizationAndRulesService.IsExcludedFromPortableZip(relPath, leaf));
    }

    [Fact]
    public void StaticGuardrail_PcPilotEndpointsRegistersAll14ExplicitRoutes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string epSrc = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Endpoints", "PcPilotEndpoints.cs"));
        foreach (var route in new[]
        {
            "/api/pilot/status", "/api/pilot/config", "/api/pilot/resume-profile",
            "/api/pilot/missions/start", "/api/pilot/missions/kill", "/api/pilot/missions/approve",
            "/api/pilot/missions/deny", "/api/pilot/missions/history", "/api/pilot/queue",
            "/api/pilot/queue/add", "/api/pilot/queue/remove", "/api/pilot/queue/toggle",
            "/api/pilot/events",
            "/api/pilot/admin/install-task", "/api/pilot/admin/remove-task", "/api/pilot/admin/relaunch-elevated"
        })
        {
            Assert.Contains($"\"{route}\"", epSrc);
        }
        Assert.Contains("MapGet(\"/api/pilot/resume-profile\"", epSrc);
        Assert.Contains("MapPost(\"/api/pilot/resume-profile\"", epSrc);
    }
}
