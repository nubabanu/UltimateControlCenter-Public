using System.Diagnostics;
using UltimateControlCenter.Services;
using Xunit;
using Watcher = UltimateControlCenter.Services.NativeAutomationWatchersService;

namespace UltimateControlCenter.Tests;

public class SessionWatcherTests
{
    private const string Image=@"C:\fixture\Half-Life\hl.exe";
    private static EqCinemaWatcherConfig Config() => new(){ Enabled=true, BoostActiveGameCpuAndTimer=true };
    private static Watcher.PassiveGameEntry HalfLife() =>
        new("hl","Half-Life",@"C:\fixture\Half-Life\",Image,"natural",true,false);
    private static ProcessTableSnapshot Snapshot(params string[] others) => new()
    {
        Stems=new HashSet<string>(others,StringComparer.OrdinalIgnoreCase) { "hl" },
        PidsByStem=new Dictionary<string,IReadOnlyList<int>> { ["hl"] = new[] { 105 } }
    };

    [Fact]
    public void ForegroundRequiresVerifiedPidAndExactExecutable()
    {
        var cfg=Config();
        var game=HalfLife();
        Assert.Empty(Watcher.SessionBlockReason(cfg,105,Image.ToUpperInvariant(),game,Snapshot()));
        Assert.Equal("unverified-process",Watcher.SessionBlockReason(cfg,205,Image,game,Snapshot()));
        Assert.Equal("unverified-process",Watcher.SessionBlockReason(cfg,105,Image,game,null));
        Assert.Equal("path-mismatch",Watcher.SessionBlockReason(cfg,105,@"C:\else\hl.exe",game,Snapshot()));
        Assert.Equal("outside-library",Watcher.SessionBlockReason(cfg,105,Image,null,Snapshot()));
        Assert.Equal("no-foreground-process",Watcher.SessionBlockReason(cfg,0,"",null,null));
        Assert.Equal("process-path-unavailable",Watcher.SessionBlockReason(cfg,105,"",null,null));
    }

    [Fact]
    public void TogglesAndAntiCheatStillTakePrecedence()
    {
        var cfg=Config();
        var game=HalfLife();
        Assert.Equal("active-anti-cheat",Watcher.SessionBlockReason(cfg,105,Image,game,Snapshot("EasyAntiCheat_EOS")));
        Assert.Equal("protected-or-excluded",Watcher.SessionBlockReason(cfg,105,Image,game with {Protected=true},Snapshot()));
        Assert.Equal("protected-or-excluded",Watcher.SessionBlockReason(cfg,105,Image,game with {GameName="Fortnite"},Snapshot()));
        cfg.BoostActiveGameCpuAndTimer=false;
        Assert.Equal("cpu-and-timer-disabled",Watcher.SessionBlockReason(cfg,105,Image,game,Snapshot()));
        cfg.Enabled=false;
        Assert.Equal("watcher-disabled",Watcher.SessionBlockReason(cfg,105,Image,game,Snapshot()));
    }

    [Fact]
    public void ManualResetToNormalSurvivesCapRetryButDoesNotFollowReusedPid()
    {
        var start=DateTime.UtcNow;
        var image=(105,start);
        Assert.True(GameSessionLease.MayBoost("responsive",ProcessPriorityClass.Normal,image,null));
        Assert.False(GameSessionLease.MayBoost("balanced",ProcessPriorityClass.Normal,image,null));
        Assert.False(GameSessionLease.MayBoost("responsive",ProcessPriorityClass.High,image,null));
        Assert.False(GameSessionLease.MayBoost("responsive",ProcessPriorityClass.Normal,image,image));
        Assert.True(GameSessionLease.MayBoost("responsive",ProcessPriorityClass.Normal,(105,start.AddMinutes(1)),image));
    }

    [Fact]
    public async Task WatcherRetriesFaultAndUnrelatedCancellationThenStopsWhenRequested()
    {
        using var cts=new CancellationTokenSource();
        int calls=0;
        var faults=new List<string>();
        await Watcher.RetryWatcherAsync(ct =>
        {
            if (++calls==1) throw new IOException();
            if (calls==2) throw new OperationCanceledException();
            cts.Cancel();
            return Task.FromCanceled(ct);
        },ex=>faults.Add(ex.GetType().Name),cts.Token,0);
        Assert.Equal(3,calls);
        Assert.Equal(new[]{nameof(IOException),nameof(OperationCanceledException)},faults);
    }
}
