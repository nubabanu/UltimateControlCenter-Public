using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class GpuProfileRecoveryTests
{
    [Fact]
    public void OnlyTheRequestedPlanAndSuccessfulCommandConfirmPowerChanges()
    {
        const string plan = "381b4222-f694-41f0-9685-ff5bb260df2e";
        Assert.True(PerformanceDriversService.PlanMatches(plan, plan.ToUpperInvariant(), 0));
        Assert.False(PerformanceDriversService.PlanMatches(plan, plan, 1));
        Assert.False(PerformanceDriversService.PlanMatches(plan, plan, null));
        Assert.False(PerformanceDriversService.PlanMatches(plan, "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", 0));
        Assert.False(PerformanceDriversService.PlanMatches("", "", 0));
        Assert.False(PerformanceDriversService.PlanMatches(new Guid().ToString(), new Guid().ToString(), 0));
    }

    [Fact]
    public void ActionsKeepTheActualDriverOrSceneReceipt()
    {
        var failed = OccasionsAndEncyclopediaService.StepReceipt(
            new ExecResult(-1, "", "Restore paused.", 0), "Switched");
        Assert.False(failed.Ok);
        Assert.Equal("Restore paused.", failed.Message);
        var saved = OccasionsAndEncyclopediaService.StepReceipt(
            new ExecResult(0, "Preference only.", "", 0), "Switched");
        Assert.True(saved.Ok);
        Assert.Equal("Preference only.", saved.Message);
        var partial = OccasionsAndEncyclopediaService.StepReceipt(
            new { ok=false, message="Stopped at the GPU step." }, "Activated");
        Assert.False(partial.Ok);
        Assert.Equal("Stopped at the GPU step.", partial.Message);
        Assert.False(OccasionsAndEncyclopediaService.StepReceipt(null, "Activated").Ok);
        Assert.False(OccasionsAndEncyclopediaService.StepReceipt(new { message="Done" }, "Activated").Ok);
        Assert.Equal("Confirmed", OccasionsAndEncyclopediaService.StepReceipt(true, "Confirmed").Message);
    }

    [Fact]
    public void MissingHistoryIsDifferentFromZeroEventsEvenWithFreshCoolReadings()
    {
        var live=new OverlayLiveSnapshot{SampledAtTick=5000,GpuTemp=42,GpuHotSpot=50};
        var clean=new TuningHealth.Snapshot{Whea=new(0),DisplayReset=new(0),UnexpectedShutdown=new(0)};
        Assert.Empty(HardwareAndTvService.TuningBlock(clean,live,5100));
        foreach (var missing in new[]
        {
            new TuningHealth.Snapshot(),
            clean with {Whea=new()},
            clean with {UnexpectedShutdown=new()},
            clean with {DisplayReset=new()}
        })
            Assert.Contains("history is unavailable",HardwareAndTvService.TuningBlock(missing,live,5100));
    }

    [Fact]
    public void SavingFailureAfterAnAppliedNvidiaLimitReportsTheActualChange()
    {
        var failed=HardwareAndTvService.SaveNvidiaPreference("Quiet",184,"Test NVIDIA",
            _=>throw new UnauthorizedAccessException("synthetic read-only directory"));
        Assert.False(failed.Ok);
        Assert.Contains("driver applied",failed.StdErr);
        Assert.Contains("184 W",failed.StdErr);
        Assert.Contains("preference could not be saved",failed.StdErr);
        Assert.DoesNotContain("unsupported",failed.StdErr,StringComparison.OrdinalIgnoreCase);
        string? saved=null;
        var success=HardwareAndTvService.SaveNvidiaPreference("Tuned",220,"Test NVIDIA",mode=>saved=mode);
        Assert.True(success.Ok);
        Assert.Equal("Tuned",saved);
        Assert.Contains("220 W",success.StdOut);
    }

    [Fact]
    public async Task HotGameExitRetriesQuietOnlyUntilSuccess()
    {
        var root=Directory.CreateTempSubdirectory("ucc-synthetic-quiet-");
        try
        {
            string marker=Path.Combine(root.FullName,"gpu-auto-elevated.flag");
            File.WriteAllText(marker,"Prior Quiet preference");
            var clean=new TuningHealth.Snapshot{Whea=new(0),DisplayReset=new(0),UnexpectedShutdown=new(0)};
            var live=new OverlayLiveSnapshot{SampledAtTick=5000,GpuTemp=81,GpuHotSpot=85};
            int calls=0;
            Task<ExecResult> Request(string mode)
            {
                Assert.Equal("Quiet",mode);
                Assert.True(File.Exists(marker));
                calls++;
                string block=HardwareAndTvService.TuningBlock(clean,live,5100);
                return Task.FromResult(new ExecResult(block.Length==0?0:-1,"",block,0));
            }
            var hot=await NativeAutomationWatchersService.RestoreQuietAsync(marker,Request);
            Assert.False(hot.Ok);
            Assert.Contains("cool GPU",hot.Combined);
            Assert.Equal("Prior Quiet preference",File.ReadAllText(marker));
            await Assert.ThrowsAsync<IOException>(()=>NativeAutomationWatchersService.RestoreQuietAsync(marker,
                _=>throw new IOException("Synthetic profile failure")));
            Assert.True(File.Exists(marker));
            live.GpuTemp=52;
            var cooled=await NativeAutomationWatchersService.RestoreQuietAsync(marker,Request);
            Assert.True(cooled.Ok);
            Assert.False(File.Exists(marker));
            Assert.False((await NativeAutomationWatchersService.RestoreQuietAsync(marker,Request)).Ok);
            Assert.Equal(2,calls);
        }
        finally {root.Delete(true);}
    }
}
