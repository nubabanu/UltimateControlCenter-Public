using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class GameLearningTests
{
    [Theory]
    [InlineData(1200, 1300, 55, 74, true, 1200)]
    [InlineData(1200, 1300, 55, null, false, 1200)]
    [InlineData(1200, 1300, 55, null, true, 0)]
    [InlineData(1200, 1300, null, 74, true, 0)]
    [InlineData(1200, 1300, 55, 0, true, 0)]
    [InlineData(1200, 3701, 55, 74, true, 0)]
    [InlineData(1200, 1100, 55, 74, true, 0)]
    public void StaleOrMissingNativeSensorsCannotApproveThermalChecks(long start,long now,int? edge,
        int? hotspot,bool required,long expected) =>
        Assert.Equal(expected,GameMetricsOverlayService.FreshGpuTick(start,now,edge,hotspot,required));

    private static GamePerfSession Run(string label="", bool fast=false) => new()
    {
        ReviewLabel=label, Label="Existing descriptive title", Source="live",
        GameKey="game", InstallKey="installation", OutputKey="screen", HardwareKey="machine",
        SettingsKey=fast?"new":"old", RecordedGoal=fast?"latency":"balanced", SessionKey=Guid.NewGuid().ToString("N"),
        WindowSize="1920 × 1080",OutputMode="1920 × 1080 @ 144 Hz", CaptureBackend="RTSS",
        EvidenceReadings=10,DurationSec=60,SampleSeconds=59,Frames=5900,AvgFps=fast?110:100,
        Low1Fps=fast?94:80, Low01Fps=fast?85:70,P50Ms=9,P90Ms=10,P95Ms=11,P99Ms=fast?11:12,P999Ms=15,
        Stutters=1, StuttersPerMin=1, StutterThresholdMs=22, StutterEvents=[new(7,38)]
    };

    private static JsonElement View(params GamePerfSession[] rows) =>
        JsonSerializer.SerializeToElement(GameLearning.Build(rows,"installation","machine","screen",98),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static string Status(params GamePerfSession[] rows) => View(rows).GetProperty("status").GetString()!;

    [Fact]
    public void FullPinnedHistoryKeepsEveryComparisonAndTheNewestReviewCandidate()
    {
        var record=new GamePerfRecord();
        var pinned=Enumerable.Range(0,25).Select(n=>Run(n%2==0?"A":"B")).ToArray();
        foreach(var run in pinned)GameMetricsOverlayService.MergeSession(record,run);
        var first=Run();
        var latest=Run();
        GameMetricsOverlayService.MergeSession(record,first);
        Assert.All(pinned,s=>Assert.Contains(s,record.Sessions));
        GameMetricsOverlayService.MergeSession(record,latest);
        Assert.All(pinned,s=>Assert.Contains(s,record.Sessions));
        Assert.DoesNotContain(first,record.Sessions);
        Assert.Same(latest,record.Sessions[^1]);
        Assert.Equal(26,record.Sessions.Count);
        Assert.Equal(27,record.TotalSessions);
        pinned[3].ReviewLabel="";
        GameMetricsOverlayService.MergeSession(record,Run());
        Assert.Equal(25,record.Sessions.Count);
        Assert.DoesNotContain(pinned[3],record.Sessions);
    }

    [Fact]
    public void SecondaryDisplayUsesGameOutputDuringPlaybackAndAfterExit()
    {
        var primary=new AvScreen("Monitor",144,500,true,1920,1080,true,"desk","screen","DISPLAY1");
        string desk=GameLearning.Output(primary);
        string tv=GameLearning.Output(primary with {Panel="TV",WindowsId="DISPLAY2"});
        var runs=new[]{Run("A"),Run("B",true),Run("A"),Run("B",true)};
        foreach(var s in runs)s.OutputKey=tv;
        string StatusFor(GameLearning.LiveDisplay? active)
        {
            var (key,source)=GameLearning.DisplayFor("game",active,runs[0],10000);
            return JsonSerializer.SerializeToElement(GameLearning.Build(runs,"installation","machine",key,98,source))
                .GetProperty("status").GetString()!;
        }
        Assert.Equal("suggestion",StatusFor(new("game",tv,9900)));
        Assert.Equal("suggestion",StatusFor(null));
        Assert.Equal("suggestion",StatusFor(new("other",desk,9900)));
        Assert.Equal("suggestion",StatusFor(new("game",desk,1000)));
        Assert.Equal("incompatible",StatusFor(new("game",desk,9900)));
        Assert.Equal("incompatible",StatusFor(new("game","Mixed",9900)));
        runs[0].OutputKey="Mixed";
        Assert.Empty(GameLearning.DisplayFor("game",null,runs[0],10000).Key);
    }

    [Fact]
    public void ConfirmedRepetitionRequiredForAdvice()
    {
        var a=Run("A");var b=Run("B",true);
        Assert.Equal("no-data",Status());
        Assert.Equal("needs-review",Status(Run()));
        Assert.Equal("baseline",Status(a));
        Assert.Equal("comparison",Status(b,a));
        Assert.Equal("comparison",Status(b,a,b,a));
        var result=View(b,a,Run("A"),Run("B",true));
        Assert.Equal("suggestion",result.GetProperty("status").GetString());
        Assert.Equal("latency",result.GetProperty("suggestedGoal").GetString());
        Assert.Equal(14,result.GetProperty("comparison").GetProperty("lowChange").GetDouble());
        Assert.Equal(a.SessionId,result.GetProperty("baseline").GetProperty("id").GetString());
        Assert.Equal(10,result.GetProperty("metrics").GetProperty("p90Ms").GetDouble());
        Assert.Equal(7,result.GetProperty("metrics").GetProperty("stutterEvents")[0].GetProperty("atSeconds").GetDouble());
        Assert.Equal("inconclusive",Status(Run("B"),a));
    }

    [Fact]
    public void MixedAndChangedContextsNeverSuggestAGoal()
    {
        var a=Run("A");
        foreach(Action<GamePerfSession> change in new Action<GamePerfSession>[]
        {
            s=>s.OutputKey="TV",s=>s.HardwareKey="friend",s=>s.InstallKey="patched",s=>s.Api="different",
            s=>s.WindowSize="Mixed",s=>s.OutputMode="",s=>s.CaptureBackend="RTSS + PresentMon",
            s=>s.SettingsKey="Mixed",s=>s.SampleSeconds=43,s=>s.EvidenceReadings=1,
            s=>s.Frames=700,s=>s.Source="capframex",s=>s.Low01Fps=0,s=>s.ReviewLabel="ignore"
        })
        {
            var b=Run("B",true);
            change(b);
            var view=View(b,a);
            Assert.Equal(JsonValueKind.Null,view.GetProperty("comparison").ValueKind);
            Assert.Equal(JsonValueKind.Null,view.GetProperty("suggestedGoal").ValueKind);
        }
        var slow=Run("A");var fast=Run("B",true);
        slow.HardwareKey=fast.HardwareKey="previous-device";
        Assert.Equal("incompatible",Status(fast,slow));
        fast=Run("B",true);fast.Low01Fps=56;
        Assert.Equal("inconclusive",Status(fast,a));
    }

    [Fact]
    public void SafetyOverridesEvenAcceptedAndIgnoredLabels()
    {
        var hot=Run("ignore");
        hot.PeakGpuHotSpot=100;
        Assert.Equal("blocked",Status(hot,Run("B",true),Run("A")));
        hot.PeakGpuHotSpot=50;
        hot.WheaDelta=1;
        Assert.Equal("blocked",Status(hot,Run("B",true),Run("A")));
    }

    [Fact]
    public void LabelsAreInstallationScopedAndFailedWritesRollBack()
    {
        var row=Run();
        var other=Run();
        other.GameKey="other";
        other.SessionId=row.SessionId;
        int writes=0;
        object? Set(string label,Action? writer=null) =>
            GameMetricsOverlayService.SetReviewLabel([row,other],"game",row.SessionId,label,98,writer??(()=>writes++));
        Assert.NotNull(Set("a"));
        Assert.Null(Set("A"));
        Assert.Equal("",other.ReviewLabel);
        Assert.Equal("A",row.ReviewLabel);
        Assert.NotNull(Set("B",()=>throw new IOException()));
        Assert.Equal("A",row.ReviewLabel);
        Assert.Null(Set("ignore"));
        Assert.Null(Set("clear"));
        Assert.Equal("",row.ReviewLabel);
        Assert.Equal("Existing descriptive title",row.Label);
        row.SampleSeconds=3;
        Assert.NotNull(Set("A"));
        Assert.Null(Set("ignore"));
        Assert.Equal(4,writes);
    }

    [Fact]
    public void MenuTimingAndGameplayCannotBeCompared()
    {
        var a=Run("A");var menu=Run("",true);
        Assert.Null(GameRunReport.Describe(menu,a).FpsChange);
        Assert.Equal("Gameplay unconfirmed",GameRunReport.Describe(menu,a).Assessment);
        menu.ReviewLabel="B";
        Assert.Equal(10d,GameRunReport.Describe(menu,a).FpsChange);
        menu.InstallKey="changed";
        Assert.Null(GameRunReport.Describe(menu,a).FpsChange);
    }

    [Fact]
    public void LongestStuttersRetainSampleOffsetsAcrossALongRun()
    {
        var f=new SessionFrames();
        for(int i=0;i<100;i++)f.Add(10);
        f.Add(120);
        for(int i=0;i<20000;i++)f.Add(10);
        for(int i=0;i<50;i++)f.Add(40);
        var stats=f.Read();
        Assert.Equal(10,stats.p90);
        Assert.Equal(51,stats.stutters);
        var events=f.Events(22,2.2);
        Assert.Equal(32,events.Length);
        Assert.Equal(1d,events[0].AtSeconds);
        Assert.Equal(120d,events[0].Ms);
        Assert.True(events.SequenceEqual(events.OrderBy(x=>x.AtSeconds)));
        f.Clear();
        Assert.Empty(f.Events(22,2.2));
    }

    [Fact]
    public void DisplayAndDriverChangesInvalidateLearning()
    {
        var desk=new AvScreen("Monitor",144,500,true,1920,1080,true,"panel","screen","DISPLAY1");
        Assert.NotEqual(GameLearning.Output(desk),GameLearning.Output(desk with {Hdr=false}));
        Assert.NotEqual(GameLearning.Output(desk),GameLearning.Output(desk with {Panel="other"}));
        Assert.Empty(GameLearning.Output(desk with {WindowsId="preview"}));
        HardwareTierProfile hw=new("GPU","AMD",16,true,"High","auto","High","CPU",12,1920,1080,144,144,138,460,false);
        Assert.NotEqual(GameLearning.Hardware(hw,[new("GPU","1",0)]),GameLearning.Hardware(hw,[new("GPU","2",0)]));
        Assert.Empty(GameLearning.Hardware(hw,[new("GPU","1",43)]));
    }
}
