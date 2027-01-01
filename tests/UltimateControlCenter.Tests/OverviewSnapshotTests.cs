using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class OverviewSnapshotTests : IDisposable
{
    private readonly DirectoryInfo _root=Directory.CreateTempSubdirectory("ucc-overview-");
    private readonly Lock _gate=new();
    private string Cache=>Path.Combine(_root.FullName,"overview.json");
    public void Dispose()=>_root.Delete(true);

    [Fact]
    public async Task OverviewFlushDoesNotNeedTheReaderLockAndInvalidationRejectsPreparedData()
    {
        var work=new PerformanceDriversService.OverviewWork();
        long generation=(long)await work.Start(false,(_,id)=>Task.FromResult<object>(id));
        File.WriteAllText(Cache,"[2]");
        File.WriteAllText(Cache+".prev","[1]");
        bool Prepared()
        {
            var files=_root.GetFiles("*.tmp");
            if(files.Length!=2)return false;
            try { return files.Select(f=>File.ReadAllText(f.FullName)).Order().SequenceEqual(["[2]","[3]"]); }
            catch(IOException) { return false; } // The writer still has exclusive access.
        }
        bool ready;
        Task<bool> writer;
        lock (_gate)
        {
            writer=Task.Factory.StartNew(()=>AtomicJsonStore.TryWriteSnapshot(Cache,"[3]",_gate,()=>
            {
                Assert.True(_gate.IsHeldByCurrentThread);
                return work.IsCurrent(generation);
            }),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            ready=SpinWait.SpinUntil(Prepared,TimeSpan.FromSeconds(5));
            work.Invalidate();
        }
        Assert.False(await writer);
        Assert.True(ready,"The writer could not stage the snapshot and backup while a reader held the overview lock.");
        Assert.Equal("[2]",File.ReadAllText(Cache));
        Assert.Equal("[1]",File.ReadAllText(Cache+".prev"));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Fact]
    public void FailureAfterStagingLeavesThePrimaryAndBackupInPlace()
    {
        File.WriteAllText(Cache,"[2]");
        File.WriteAllText(Cache+".prev","[1]");
        bool RemoveStagedSnapshot()
        {
            Assert.True(_gate.IsHeldByCurrentThread);
            var files=_root.GetFiles("*.tmp");
            Assert.Equal(2,files.Length);
            files.Single(f=>File.ReadAllText(f.FullName)=="[3]").Delete();
            return true;
        }
        Assert.Throws<FileNotFoundException>(()=>AtomicJsonStore.TryWriteSnapshot(Cache,"[3]",_gate,RemoveStagedSnapshot));
        Assert.Equal("[2]",File.ReadAllText(Cache));
        Assert.Equal("[1]",File.ReadAllText(Cache+".prev"));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Fact]
    public void LockedBackupDoesNotPreventPublishingACurrentSnapshot()
    {
        File.WriteAllText(Cache,"[2]");
        File.WriteAllText(Cache+".prev","[1]");
        using (File.Open(Cache+".prev",FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            Assert.False(AtomicJsonStore.TryWriteSnapshot(Cache,"[3]",_gate,()=>false));
            Assert.Equal("[2]",File.ReadAllText(Cache));
            Assert.True(AtomicJsonStore.TryWriteSnapshot(Cache,"[4]",_gate,()=>true));
            Assert.Equal("[4]",File.ReadAllText(Cache));
            Assert.Equal("[1]",File.ReadAllText(Cache+".prev"));
        }
        Assert.True(AtomicJsonStore.TryWriteSnapshot(Cache,"[5]",_gate,()=>true));
        Assert.Equal("[4]",File.ReadAllText(Cache+".prev"));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Read)]
    public void LockedCacheReportsFailureAndPreservesSavedFiles(FileShare share)
    {
        File.WriteAllText(Cache,"[2]");
        File.WriteAllText(Cache+".prev","[1]");
        using (File.Open(Cache,FileMode.Open,FileAccess.Read,share))
        {
            var error=Record.Exception(()=>AtomicJsonStore.TryWriteSnapshot(Cache,"[3]",_gate,()=>true));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.Equal("[2]",File.ReadAllText(Cache));
        Assert.Equal("[1]",File.ReadAllText(Cache+".prev"));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Fact]
    public void OnlyCurrentValidDataReplacesTheCacheAndItsBackup()
    {
        Assert.True(AtomicJsonStore.TryWriteSnapshot(Cache,"[1]",_gate,()=>true));
        Assert.True(AtomicJsonStore.TryWriteSnapshot(Cache,"[2]",_gate,()=>true));
        Assert.False(AtomicJsonStore.TryWriteSnapshot(Cache,"[3]",_gate,()=>false));
        Assert.Throws<InvalidOperationException>(()=>AtomicJsonStore.TryWriteSnapshot(Cache,"[",_gate,()=>true));
        Assert.Equal("[2]",File.ReadAllText(Cache));
        Assert.Equal("[1]",File.ReadAllText(Cache+".prev"));
        Assert.True(AtomicJsonStore.TryWriteSnapshot(Cache,"[4]",_gate,()=>true));
        Assert.Equal("[4]",File.ReadAllText(Cache));
        Assert.Equal("[2]",File.ReadAllText(Cache+".prev"));
        File.WriteAllText(Cache,"[broken");
        Assert.True(AtomicJsonStore.TryWriteSnapshot(Cache,"[5]",_gate,()=>true));
        Assert.Equal("[5]",File.ReadAllText(Cache));
        Assert.Equal("[2]",File.ReadAllText(Cache+".prev"));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }
}
