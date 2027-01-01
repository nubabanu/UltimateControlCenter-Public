using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class GpuRepairReceiptTests
{
    [Fact]
    public void ShaderRetryRequiresTheExactEarlierRepairAndValidCounts()
    {
        var root=Directory.CreateTempSubdirectory("ucc-retry-");
        try
        {
            var dir=root.CreateSubdirectory("Saved/Config/Windows").FullName;
            string file=Path.Combine(dir,"GameUserSettings.ini");
            File.WriteAllText(file,"FullscreenMode=0\nFrameRateLimit=0\n");
            List<string> Repair(out bool prior) =>
                SystemCrashAndSelfDoctorService.StabilizeUnrealDx12GameFilesCore("Test",null,dir,false,out prior,out _);
            Assert.NotEmpty(Repair(out bool original));
            Assert.False(original);
            Assert.False(GraphicsRepairReceipt.From(new {ok=true,deleted=1,skipped=1},true,true).Ok);
            Assert.Empty(Repair(out bool verified));
            Assert.True(verified);
            Assert.True(GraphicsRepairReceipt.From(new {ok=true,deleted=0,skipped=0},true,verified).Ok);
            Assert.False(GraphicsRepairReceipt.From(new {ok=true,deleted=-1,skipped=0},true,verified).Ok);
            File.AppendAllText(file,"UserSetting=1\n");
            Assert.Empty(Repair(out bool changed));
            Assert.False(changed);
            Assert.False(GraphicsRepairReceipt.From(new {ok=true,deleted=0,skipped=0},true,changed).Ok);
        }
        finally {root.Delete(true);}
    }

    [Fact]
    public void LockedBackupsAndFailedWritesDoNotMaskIndependentRepairs()
    {
        var root=Directory.CreateTempSubdirectory("ucc-write-");
        try
        {
            var dir=root.CreateSubdirectory("Saved/Config/Windows").FullName;
            string settings=Path.Combine(dir,"GameUserSettings.ini");
            string engine=Path.Combine(dir,"Engine.ini");
            File.WriteAllText(settings,"FullscreenMode=0\n");
            File.WriteAllText(engine,"r.Streaming.PoolSize=9000\n");
            List<string> Repair(out bool prior,out bool failed) =>
                SystemCrashAndSelfDoctorService.StabilizeUnrealDx12GameFilesCore("Test",null,dir,false,out prior,out failed);
            using (File.Open(engine,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Assert.Single(Repair(out _,out bool failed));
                Assert.True(failed);
                Assert.Empty(Repair(out bool prior,out failed));
                Assert.True(prior);
                Assert.True(failed);
            }
            using (File.Open(settings+".ucc_crash_fix_bak",FileMode.Open,FileAccess.Read,FileShare.None))
            {
                Assert.Single(Repair(out bool prior,out bool failed));
                Assert.False(prior);
                Assert.False(failed);
                Assert.Contains("PoolSize=4096",File.ReadAllText(engine));
            }
        }
        finally {root.Delete(true);}
    }

    private static ChangeLedgerEntry Change(string before = "Stock", string after = "Tuned") =>
        new() { Id = "profile-change", Feature = "GPU Profile", BeforeValue = before, AfterValue = after };

    [Theory]
    [InlineData("", "Tuned", "Tuned")]
    [InlineData("Unconfirmed", "Tuned", "Tuned")]
    [InlineData("Stock", "Unconfirmed", "Unconfirmed")]
    [InlineData("Stock", "Quiet", "Quiet ")]
    [InlineData("Stock", "Tuned", "Quiet")]
    [InlineData("Quiet", "Quiet", "Quiet")]
    public async Task UnknownOrStaleProfileNeverRunsAnyUndo(string before, string after, string current)
    {
        var result = await PerformanceBenchmarkLabService.RevertLedgerEntryAsync(Change(before, after), () => current,
            (_, _) => throw new InvalidOperationException(), () => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException());
        Assert.False(result.Ok);
    }

    [Theory]
    [InlineData(-1, "Stock", false)]
    [InlineData(0, "Unconfirmed", false)]
    [InlineData(0, "Quiet", false)]
    [InlineData(0, "Stock", true)]
    public async Task OnlySuccessfulMatchingReadbackMarksTheLedger(int exitCode, string afterAttempt, bool success)
    {
        string current = "Tuned";
        var marked = new List<string>();
        var result = await PerformanceBenchmarkLabService.RevertLedgerEntryAsync(Change(), () => current,
            (mode, expected) =>
            {
                Assert.Equal("Stock", mode);
                Assert.Equal("Tuned", expected);
                current = afterAttempt;
                return Task.FromResult(new ExecResult(exitCode, "", exitCode == 0 ? "" : "denied", 0));
            }, () => throw new InvalidOperationException(), marked.Add);
        Assert.Equal(success, result.Ok);
        if (success) Assert.Equal("profile-change", Assert.Single(marked));
        else Assert.Empty(marked);
        if (exitCode != 0) Assert.Contains("denied", result.Message);
    }

    [Fact]
    public async Task MissingUnrelatedOrRevertedChangesNeverConsumeTheOptimizerBackup()
    {
        var reverted = Change();
        reverted.Reverted = true;
        var unrelated = new ChangeLedgerEntry { Id = "other", Feature = "Display MPO" };
        foreach (var entry in new ChangeLedgerEntry?[] { null, reverted, unrelated })
        {
            var result = await PerformanceBenchmarkLabService.RevertLedgerEntryAsync(entry,
                () => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException(),
                () => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
            Assert.False(result.Ok);
        }
    }

    [Fact]
    public async Task FailedOptimizerUndoPreservesItsWarningAndReason()
    {
        var entry = new ChangeLedgerEntry { Id = "optimizer", Feature = "Optimizer", RevertAction = "undoOptimizer" };
        var result = await PerformanceBenchmarkLabService.RevertLedgerEntryAsync(entry,
            () => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException(),
            () => new { ok = false, message = "Backup missing" }, _ => throw new InvalidOperationException());
        Assert.False(GraphicsRepairReceipt.Completed(result));
        Assert.Equal("Backup missing", result.Message);
    }

    [Fact]
    public void IncompleteDiagnosticReceiptsCannotClearWarnings()
    {
        Assert.False(GraphicsRepairReceipt.Completed(null));
        Assert.False(GraphicsRepairReceipt.Completed(new { message = "Missing ok" }));
        Assert.False(GraphicsRepairReceipt.Completed(new { ok = "true" }));
        Assert.False(GraphicsRepairReceipt.Completed(new { ok = false }));
        Assert.False(GraphicsRepairReceipt.Completed(new { ok = true, partial = true }));
        Assert.False(GraphicsRepairReceipt.Completed(new { ok = true, pending = true }));
        Assert.False(GraphicsRepairReceipt.Completed(new { ok = true, isolatedDryRun = true }));
        Assert.True(GraphicsRepairReceipt.Completed(new { ok = true, message = "Restored" }));
    }

    [Fact]
    public void RepairRequiresBothTheGpuPreferenceAndCompleteShaderCleanup()
    {
        var success = new ExecResult(0, "", "", 0);
        var confirmed = GraphicsRepairReceipt.Profile("Quiet", success, "Quiet");
        var clean = GraphicsRepairReceipt.From(new { ok = true, deleted = 2, skipped = 0 }, shaderCleanup: true);
        Assert.True(GraphicsRepairReceipt.Combine(confirmed, clean).Ok);
        foreach (var gpu in new[]
        {
            GraphicsRepairReceipt.Profile("Quiet", null, "Tuned"),
            GraphicsRepairReceipt.Profile("Quiet", new ExecResult(-1, "", "refused", 0), "Quiet"),
            GraphicsRepairReceipt.Profile("Quiet", success, "Stock"),
            GraphicsRepairReceipt.Profile("Unconfirmed", success, "Unconfirmed")
        })
            Assert.False(GraphicsRepairReceipt.Combine(gpu, clean).Ok);

        foreach (var detail in new object[]
        {
            new { ok = false, deleted = 1, skipped = 0 },
            new { ok = true },
            new { ok = true, deleted = 0, skipped = 0 },
            new { ok = true, deleted = 2, skipped = 1 },
            new { ok = true, deleted = "invalid", skipped = 0 }
        })
            Assert.False(GraphicsRepairReceipt.Combine(confirmed,
                GraphicsRepairReceipt.From(detail, shaderCleanup: true)).Ok);
    }
}
