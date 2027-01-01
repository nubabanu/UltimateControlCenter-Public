using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class TuningHealthTests : IDisposable
{
    private readonly DirectoryInfo _root=Directory.CreateTempSubdirectory("ucc-synthetic-ram-");
    public void Dispose()=>_root.Delete(true);
    private static TuningHealth.Module[] Kit(int a=4800,int b=4800)=>
    [
        new(" b2 ","Acme","mk1 ","B","17179869184","34",b),
        new("a2","ACME","MK1","A","17179869184","34",a)
    ];
    private TuningHealth.Snapshot Read(TuningHealth.Module[] modules,bool isolated=false)=>
        TuningHealth.Inspect(modules," Desk ","Board",_root.FullName,isolated);
    private TuningHealth.Snapshot Edit(string key,int? rate,bool isolated=false)=>
        TuningHealth.Inspect(Kit(),"Desk","Board",_root.FullName,isolated,true,key,rate);

    [Fact]
    public async Task ForcedOverviewSupersedesBackgroundWorkAndTargetChangesRetireBoth()
    {
        var work=new PerformanceDriversService.OverviewWork();
        var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<object> Scan(bool force,long generation)
        {
            await finish.Task;
            return (force,generation);
        }
        var warm=work.Start(false,Scan);
        var forced=work.Start(true,Scan);
        Assert.NotSame(warm,forced);
        Assert.Same(forced,work.Start(true,Scan));
        work.Invalidate();
        var current=work.Start(true,Scan);
        Assert.NotSame(forced,current);
        finish.SetResult();
        var (_,oldId)=((bool,long))await warm;
        var (_,forcedId)=((bool,long))await forced;
        Assert.False(work.IsCurrent(oldId));
        Assert.False(work.IsCurrent(forcedId));
        var (requested,id)=((bool,long))await current;
        Assert.True(requested);
        Assert.True(work.IsCurrent(id));
    }

    [Fact]
    public void ReadOnlyInventoryRecoversTheSavedTargetWithoutWritingHistory()
    {
        var key=Read(Kit()).KitId;
        Assert.True(Edit(key,6000).Ok);
        var read=Read(Kit(5600,5600),isolated:true);
        Assert.Equal(6000,read.ReferenceMt);
        Assert.True(read.BelowReference);
        Assert.Equal(4800,Read(Kit(),isolated:true).PriorBestMt);
        var other=Kit();
        other[0]=other[0] with {Serial="another"};
        Assert.Null(Read(other,isolated:true).ReferenceMt);
    }

    [Fact]
    public void KitIdentityMatchesTheScriptAndNeverExposesSerialNumbers()
    {
        var modules=Kit();
        const string expected="c1ce82493994e210";
        Assert.Equal(expected,TuningHealth.KitId("desk",modules));
        Assert.Equal(expected,TuningHealth.KitId(" DESK ",Kit(5600,6000).Reverse().ToArray()));
        Assert.NotEqual(expected,TuningHealth.KitId("other",modules));
        modules[0]=modules[0] with {Serial="UNSHARED-TEST-SERIAL"};
        var snapshot=Read(modules);
        Assert.NotEqual(expected,snapshot.KitId);
        var json=JsonSerializer.Serialize(snapshot,UccJson.Web);
        Assert.DoesNotContain("UNSHARED-TEST-SERIAL",json);
        Assert.DoesNotContain("Desk",json);
        Assert.Equal(2,snapshot.Modules);
        Assert.Equal("Board",snapshot.Board);
        Assert.Contains("Acme",snapshot.Kit,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FirstReadingIsNeutralAndMinimumConfiguredRateSetsTheLocalHighWaterMark()
    {
        var first=Read(Kit(6000,4800));
        Assert.Equal(4800,first.CurrentMt);
        Assert.Null(first.ReferenceMt);
        Assert.False(first.BelowReference);
        Assert.True(first.BaselineSaved);
        Assert.Equal("4800",File.ReadAllText(Path.Combine(_root.FullName,"logs",$"ram-baseline-{first.KitId}.txt")));
        var raised=Read(Kit(6000,5600));
        Assert.Equal(4800,raised.PriorBestMt);
        Assert.Equal(5600,raised.BestMt);
        var lower=Read(Kit());
        Assert.Equal(5600,lower.ReferenceMt);
        Assert.Equal(5600,lower.BestMt);
        Assert.True(lower.BelowReference);
        Assert.DoesNotContain("BIOS",lower.Status);
        Assert.DoesNotContain("EXPO",lower.Status);
        var replaced=Kit();
        replaced[1]=replaced[1] with {Part="DIFFERENT"};
        Assert.Null(Read(replaced).ReferenceMt);
        Assert.Equal(5600,Read(Kit()).ReferenceMt);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(65535)]
    [InlineData(120000)]
    public void InvalidOrIncompleteDataCannotBecomeAReference(int invalid)
    {
        Assert.Null(Read([]).CurrentMt);
        var partial=Read(Kit(4800,invalid));
        Assert.Null(partial.CurrentMt);
        Assert.False(partial.BaselineSaved);
        Assert.False(Edit(partial.KitId,invalid).Ok);
        Assert.Empty(_root.GetFileSystemInfos());
    }

    [Fact]
    public void ComparisonOverrideHasStaleKitProtectionAndResetPreservesObservedPeak()
    {
        var initial=Read(Kit(6000,6000));
        Assert.False(Edit("outdated",5600).Ok);
        var saved=Edit(initial.KitId,4400);
        Assert.True(saved.Ok);
        Assert.Equal("4400",File.ReadAllText(Path.Combine(_root.FullName,$"ram-target-{initial.KitId}.txt")));
        Assert.Equal(4400,saved.ReferenceMt);
        Assert.Equal(6000,saved.BestMt);
        Assert.False(saved.BelowReference);
        Assert.False(Edit(initial.KitId,6200,true).Ok);
        Assert.Equal(4400,Read(Kit()).ReferenceMt);
        var cleared=Edit(initial.KitId,null);
        Assert.True(cleared.Ok);
        Assert.Null(cleared.TargetMt);
        Assert.Equal(6000,cleared.ReferenceMt);
        Assert.True(cleared.BelowReference);
    }

    [Fact]
    public void IsolatedChecksNeverCreateOrPromoteHistory()
    {
        var first=Read(Kit(),true);
        Assert.False(first.BaselineSaved);
        Assert.False(first.CanEditTarget);
        Assert.False(Edit(first.KitId,6000,true).Ok);
        Assert.Empty(_root.GetFileSystemInfos());
        Read(Kit());
        Assert.False(Read(Kit(6200,6200),true).BaselineSaved);
        Assert.Equal(4800,Read(Kit()).BestMt);
    }

    [Fact]
    public void CorruptHistoryRemainsUntouchedAndCannotTriggerADiagnosis()
    {
        var first=Read(Kit());
        string path=Path.Combine(_root.FullName,"logs",$"ram-baseline-{first.KitId}.txt");
        File.WriteAllText(path,"not a rate");
        var next=Read(Kit());
        Assert.False(next.BaselineSaved);
        Assert.False(next.BelowReference);
        Assert.Null(next.ReferenceMt);
        Assert.NotEmpty(next.Message);
        Assert.Equal("not a rate",File.ReadAllText(path));
    }

    [Fact]
    public void CorruptHistoryPreservesComparisonTargetAndAllowsEditAndReset()
    {
        var first=Read(Kit());
        string path=Path.Combine(_root.FullName,"logs",$"ram-baseline-{first.KitId}.txt");
        File.WriteAllText(path,"not a rate");
        File.WriteAllText(Path.Combine(_root.FullName,$"ram-target-{first.KitId}.txt"),"6000");
        var next=Read(Kit());
        Assert.False(next.BaselineSaved);
        Assert.Null(next.PriorBestMt);
        Assert.Equal(6000,next.ReferenceMt);
        Assert.True(next.BelowReference);
        Assert.True(next.CanEditTarget);
        Assert.Contains("history",next.Message,StringComparison.OrdinalIgnoreCase);
        var isolated=Read(Kit(),true);
        Assert.True(isolated.BelowReference);
        Assert.False(isolated.CanEditTarget);
        var edited=Edit(first.KitId,4400);
        Assert.True(edited.Ok);
        Assert.False(edited.BelowReference);
        Assert.Equal(4400,Read(Kit()).TargetMt);
        Assert.Contains("history",edited.Message,StringComparison.OrdinalIgnoreCase);
        Assert.True(Edit(first.KitId,null).Ok);
        Assert.Null(Read(Kit()).ReferenceMt);
        Assert.Equal("not a rate",File.ReadAllText(path));
    }

    [Fact]
    public void LogCountsUseOnlyMatchingProvidersAndTheLastTwentyFourHours()
    {
        var now=new DateTimeOffset(2026,1,1,12,0,0,TimeSpan.Zero);
        var logs=TuningHealth.Summarize([
            new("EventLog",6008,now.AddHours(-2)),
            new("eventlog",6008,now.AddDays(-1)),
            new("EventLog",6008,now.AddDays(-1).AddTicks(-1)),
            new("other",6008,now),
            new("Display",4101,now.AddMinutes(-3).ToOffset(TimeSpan.FromHours(2))),
            new("Display",4109,now),
            new("Microsoft-Windows-WHEA-Logger",17,now.AddHours(-1)),
            new("Microsoft-Windows-WHEA-Logger",18,now.AddMinutes(1))
        ],now);
        Assert.Equal(2,logs.Shutdown.Count);
        Assert.Equal(now.AddHours(-2),logs.Shutdown.LatestUtc);
        Assert.Equal(1,logs.Display.Count);
        Assert.Equal(now.AddMinutes(-3),logs.Display.LatestUtc);
        Assert.Equal(TimeSpan.Zero,logs.Display.LatestUtc?.Offset);
        Assert.Equal(1,logs.Whea.Count);
        Assert.Equal(now.AddHours(-1),logs.Whea.LatestUtc);
        Assert.Equal(0,TuningHealth.Summarize([],now).Whea.Count);
        Assert.Null(new TuningHealth.Events().Count);
    }
}
